using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        internal const string FeishuAgentExtension = "feishu-docx";
        const int MeetingTextLimit = 32000;
        const int DraftTextLimit = 8000;

        internal sealed class FeishuReport
        {
            internal readonly string Id,Url,Title,Text,CredentialTag;
            internal readonly int Revision;
            internal readonly bool AlreadyPresent;

            internal FeishuReport(string id,string url,string title,string text,string credentialTag,int revision,bool alreadyPresent){
                Id=id;Url=url;Title=title;Text=text;CredentialTag=credentialTag;Revision=revision;AlreadyPresent=alreadyPresent;
            }

            internal string ApprovalBody(){
                return "追加到文档末尾 · 版本 "+Revision.ToString(CultureInfo.InvariantCulture)+"\n"+Title+"\n"+Url+"\n\n"+Text;
            }

            internal Map Receipt(int revision,bool alreadyPresent){
                return Obj("status",alreadyPresent?"already_present":"appended","documentId",Id,"title",Title,"url",Url,"revision",revision);
            }
        }

        static string FeishuRegion(Map config){return Str(config,"region")=="lark"?"lark":"feishu";}
        static string FeishuApiFor(string region){return region=="lark"?"https://open.larksuite.com/open-apis/":FeishuApi;}

        Map FeishuCredentials(){
            lock(configLock)return Sub(ReadSettings(),"feishu");
        }
        internal bool HasFeishuCredentials(){
            var config=FeishuCredentials();
            return Str(config,"appId").Length>0&&Str(config,"secret").Length>0;
        }

        static Tuple<string,string> FeishuTarget(string input,string region){
            Uri uri;
            if(input==null||input.Length>2048||!Uri.TryCreate(input.Trim(),UriKind.Absolute,out uri)||
                uri.Scheme!=Uri.UriSchemeHttps||!uri.IsDefaultPort||uri.UserInfo!="")
                throw Error("请提供新版飞书或 Lark 文档的 HTTPS /docx/ 链接。");
            string suffix=region=="lark"?"larksuite.com":"feishu.cn";
            if(uri.IdnHost!=suffix&&!uri.IdnHost.EndsWith("."+suffix,StringComparison.OrdinalIgnoreCase))
                throw Error("文档链接与已配置的飞书或 Lark 区域不一致。");
            var match=Regex.Match(uri.AbsolutePath,@"\A/docx/([A-Za-z0-9]{8,128})/?\z");
            if(!match.Success)throw Error("请提供新版文档的 /docx/ 链接。可从知识库页面复制对应的文档链接。");
            return Tuple.Create(match.Groups[1].Value,uri.GetLeftPart(UriPartial.Authority)+"/docx/"+match.Groups[1].Value);
        }

        static string FeishuDraftText(string raw){
            var text=Required(raw,"周报正文",DraftTextLimit).Replace("\r\n","\n").Replace('\r','\n');
            if(Regex.IsMatch(text,@"[\x00-\x08\x0B-\x1F\x7F-\x9F\u200E\u200F\u2028-\u202E\u2066-\u2069]"))
                throw Error("周报正文含有不支持的控制字符。");
            var paragraphs=text.Split('\n').Where(line=>!String.IsNullOrWhiteSpace(line)).ToArray();
            if(paragraphs.Length<1||paragraphs.Length>50)throw Error("周报可包含 1 至 50 个非空段落。");
            return String.Join("\n",paragraphs);
        }

        static string FeishuHash(params string[] values){
            using(var hash=SHA256.Create())return Convert.ToBase64String(hash.ComputeHash(Utf8.GetBytes(Codec().Serialize(values))));
        }
        static string FeishuCredentialTag(Map config){
            return FeishuHash(FeishuRegion(config),Str(config,"appId"),Str(config,"secret"));
        }
        void CheckFeishuConnection(string tag,Action ensureEnabled){
            ensureEnabled();
            if(FeishuCredentialTag(FeishuCredentials())!=tag)throw Error("飞书连接已变化，请重新核对目标文档。");
        }

        async Task<Map> GetFeishuReportData(string url,string token,CancellationToken ct){
            var envelope=await Json(HttpMethod.Get,url,null,token,ct).ConfigureAwait(false);
            CheckFeishu(envelope);
            return Sub(envelope,"data");
        }
        static string FeishuPlainContent(Map data){
            var content=Get(data,"content") as string;
            if(content==null)throw Error("飞书未返回文档纯文本。");
            return content;
        }

        internal async Task<object> ReadMeetingDocument(string input,Action ensureEnabled,CancellationToken ct){
            ensureEnabled();
            var credentials=FeishuCredentials();
            string region=FeishuRegion(credentials);
            string tag=FeishuCredentialTag(credentials);
            var target=FeishuTarget(input,region);
            string apiBase=FeishuApiFor(region),url=apiBase+"docx/v1/documents/"+target.Item1;
            string token=await FeishuToken(credentials,ct,apiBase).ConfigureAwait(false);
            CheckFeishuConnection(tag,ensureEnabled);
            var document=Sub(await GetFeishuReportData(url,token,ct).ConfigureAwait(false),"document");
            CheckFeishuConnection(tag,ensureEnabled);
            var content=FeishuPlainContent(await GetFeishuReportData(url+"/raw_content",token,ct).ConfigureAwait(false));
            CheckFeishuConnection(tag,ensureEnabled);
            var truncated=content.Length>MeetingTextLimit;
            if(truncated)content=content.Substring(0,Char.IsHighSurrogate(content[MeetingTextLimit-1])?MeetingTextLimit-1:MeetingTextLimit);
            return Obj("url",target.Item2,"title",Str(document,"title"),"text",content,"truncated",truncated);
        }

        internal async Task<FeishuReport> PrepareFeishuReport(string input,string draft,Action ensureEnabled,CancellationToken ct){
            ensureEnabled();
            var credentials=FeishuCredentials();
            string region=FeishuRegion(credentials),text=FeishuDraftText(draft);
            string tag=FeishuCredentialTag(credentials);
            var target=FeishuTarget(input,region);
            string apiBase=FeishuApiFor(region),url=apiBase+"docx/v1/documents/"+target.Item1;
            string token=await FeishuToken(credentials,ct,apiBase).ConfigureAwait(false);
            CheckFeishuConnection(tag,ensureEnabled);
            var document=Sub(await GetFeishuReportData(url,token,ct).ConfigureAwait(false),"document");
            var revision=Int(document,"revision_id");
            if(revision<1)throw Error("飞书未返回可核对的文档版本。");
            CheckFeishuConnection(tag,ensureEnabled);
            var original=FeishuPlainContent(await GetFeishuReportData(url+"/raw_content",token,ct).ConfigureAwait(false));
            CheckFeishuConnection(tag,ensureEnabled);
            original=original.Replace("\r\n","\n").Replace('\r','\n');
            var present=("\n"+original+"\n").IndexOf("\n"+text+"\n",StringComparison.Ordinal)>=0;
            var title=Regex.Replace(Str(document,"title"),@"[\p{Cc}\p{Cf}\u2028\u2029]+"," ").Trim();
            if(title.Length>200)title=title.Substring(0,200);
            return new FeishuReport(target.Item1,target.Item2,title,text,tag,revision,present);
        }

        internal async Task<object> CommitFeishuReport(FeishuReport report,Action ensureEnabled,Action beforeSend,CancellationToken ct){
            ensureEnabled();
            var credentials=FeishuCredentials();
            if(FeishuCredentialTag(credentials)!=report.CredentialTag)throw Error("飞书连接已变化，请重新核对目标文档。");
            if(report.AlreadyPresent)return report.Receipt(report.Revision,true);
            string apiBase=FeishuApiFor(FeishuRegion(credentials));
            string token=await FeishuToken(credentials,ct,apiBase).ConfigureAwait(false);
            string fingerprint=FeishuHash(report.CredentialTag,report.Id,report.Revision.ToString(CultureInfo.InvariantCulture),report.Text);
            var tokenBytes=Convert.FromBase64String(fingerprint).Take(16).ToArray();
            tokenBytes[7]=(byte)((tokenBytes[7]&0x0f)|0x40);
            tokenBytes[8]=(byte)((tokenBytes[8]&0x3f)|0x80);
            var clientToken=new Guid(tokenBytes).ToString("D");
            string url=apiBase+"docx/v1/documents/"+report.Id+"/blocks/"+report.Id+"/children?document_revision_id="+
                report.Revision.ToString(CultureInfo.InvariantCulture)+"&client_token="+clientToken;
            var children=report.Text.Split('\n').Select(line=>Obj("block_type",2,"text",Obj("elements",
                new[]{Obj("text_run",Obj("content",line))}))).ToArray();
            Map response;
            CheckFeishuConnection(report.CredentialTag,ensureEnabled);
            ct.ThrowIfCancellationRequested();
            beforeSend();
            try{
                response=await Json(HttpMethod.Post,url,Obj("index",-1,"children",children),token,ct).ConfigureAwait(false);
            }catch(RemoteHttpException ex){
                if(ex.Status==409||ex.Status==412)throw Error("目标飞书文档已变化，请重新读取后确认。");
                if(ex.Status>=400&&ex.Status<500&&ex.Status!=408)throw;
                throw Error("飞书写回结果未知，请打开目标文档检查后再重试。");
            }catch(Exception){
                throw Error("飞书写回结果未知，请打开目标文档检查后再重试。");
            }
            CheckFeishu(response);
            var data=Sub(response,"data");
            int revision=Int(data,"document_revision_id");
            if(revision<=report.Revision||List(data,"children").Count!=children.Length)
                throw Error("飞书响应未能确认所写内容，请打开目标文档核对。");
            return report.Receipt(revision,false);
        }
    }
}
