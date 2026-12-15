using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class FeishuReportsChecks
{
    const string Meeting="https://example.feishu.cn/docx/Meeting1234";
    const string Report="https://example.feishu.cn/docx/Weekly1234";
    const string ReportText="本周完成验收\n下周确认发布窗口";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static readonly CancellationToken Ct=CancellationToken.None;
    static void Check(bool condition,string text){if(!condition)throw new InvalidOperationException(text);}
    static Map AsMap(object value){return (Map)value;}
    static Map M(params object[] values){
        var result=new Map();
        for(int i=0;i<values.Length;i+=2)result.Add((string)values[i],values[i+1]);
        return result;
    }
    static void Reject(Action action,string text){
        try{action();}catch(InvalidOperationException error){Check(error.Message.Contains(text),"Unexpected error: "+error.Message);return;}
        throw new InvalidOperationException("Expected rejection: "+text);
    }
    static HttpResponseMessage Response(object body,HttpStatusCode code=HttpStatusCode.OK){
        return new HttpResponseMessage(code){Content=new StringContent(Json.Serialize(body),Encoding.UTF8,"application/json")};
    }

    sealed class Upstream:HttpMessageHandler
    {
        internal string Region="open.feishu.cn",Token="fixture-tenant",Existing="已有周报";
        internal int Calls,Posted,Revision=8;
        internal bool ReplyLost;
        internal readonly List<string> Sent=new List<string>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            Calls++;
            Check(request.RequestUri.Host==Region&&request.RequestUri.Scheme=="https","Only selected official API domain receives traffic");
            var path=request.RequestUri.AbsolutePath;
            if(path.EndsWith("/tenant_access_token/internal")){
                var credentials=Json.Deserialize<Map>(await request.Content.ReadAsStringAsync());
                Check((string)credentials["app_id"]=="cli_fixture"&&(string)credentials["app_secret"]=="fixture-key","App credential envelope");
                return Response(M("code",0,"tenant_access_token",Token));
            }
            Check(request.Headers.Authorization!=null&&request.Headers.Authorization.Parameter==Token,"Tenant bearer");
            if(path.EndsWith("/raw_content")){
                var value=path.Contains("Meeting1234")?"会议材料：验收已经完成。":Existing;
                return Response(M("code",0,"data",M("content",value)));
            }
            if(path.EndsWith("/children")){
                Check(path=="/open-apis/docx/v1/documents/Weekly1234/blocks/Weekly1234/children"&&request.Method==HttpMethod.Post,"Writes target only the requested document root");
                Check(request.RequestUri.Query.Contains("document_revision_id="+Revision+"&client_token="),"Write is revision-pinned with a client token");
                string clientToken=request.RequestUri.Query.Split('=').Last();
                Guid parsed;
                Check(Guid.TryParseExact(clientToken,"D",out parsed)&&clientToken[14]=='4'&&"89ab".Contains(clientToken[19]),"Client token is a valid UUID");
                var body=Json.Deserialize<Map>(await request.Content.ReadAsStringAsync());
                Check((int)body["index"]==-1,"Append without replacing existing content");
                Sent.Clear();
                foreach(Map child in (IList)body["children"]){
                    Check((int)child["block_type"]==2,"Plain text block");
                    var element=AsMap(((IList)AsMap(child["text"])["elements"])[0]);
                    Sent.Add((string)AsMap(element["text_run"])["content"]);
                }
                Existing+="\n"+String.Join("\n",Sent);
                Posted++;Revision++;
                if(ReplyLost)return Response(M("status","connection lost"),HttpStatusCode.BadGateway);
                return Response(M("code",0,"data",M("document_revision_id",Revision,"children",Sent.Select((v,i)=>M("block_id","report-"+i)).ToArray())));
            }
            Check(path.EndsWith("/Meeting1234")||path.EndsWith("/Weekly1234"),"Only known document metadata is accepted");
            return Response(M("code",0,"data",M("document",M("title",path.EndsWith("/Meeting1234")?"测试会议":"测试周报","revision_id",Revision))));
        }
    }

    static void Configure(NetworkServices api,string region="feishu",bool clear=false){
        var patch=clear?M("clearSecret",true):M("appId","cli_fixture","secret","fixture-key","region",region);
        api.DispatchAsync("config.set",M("feishu",patch)).GetAwaiter().GetResult();
    }
    static NetworkServices.FeishuReport Prepare(NetworkServices api,Action gate,string text=ReportText){
        return api.PrepareFeishuReport(Report,text,gate,Ct).GetAwaiter().GetResult();
    }
    static Map Commit(NetworkServices api,NetworkServices.FeishuReport draft,Action gate){
        return AsMap(api.CommitFeishuReport(draft,gate,()=>{},Ct).GetAwaiter().GetResult());
    }

    internal static void Run(string root){
        var service=new Upstream();
        using(var api=new NetworkServices(root,service)){
            Configure(api);
            bool enabled=true;
            Action gate=()=>{if(!enabled)throw new InvalidOperationException("扩展已关闭");};
            int initial=service.Calls;
            Reject(()=>api.ReadMeetingDocument("https://example.feishu.cn.evil.test/docx/Meeting1234",gate,Ct).GetAwaiter().GetResult(),"不一致");
            Reject(()=>api.ReadMeetingDocument("https://example.feishu.cn/wiki/Meeting1234",gate,Ct).GetAwaiter().GetResult(),"/docx/");
            Reject(()=>Prepare(api,gate,"正文\u202E倒置"),"控制字符");
            enabled=false;
            Reject(()=>Prepare(api,gate),"扩展已关闭");
            Check(service.Calls==initial,"Neither forbidden targets nor disabled extension reach the network");
            enabled=true;
            var meeting=AsMap(api.ReadMeetingDocument(Meeting+"?from=copy#section",gate,Ct).GetAwaiter().GetResult());
            Check((string)meeting["url"]==Meeting&&(string)meeting["text"]=="会议材料：验收已经完成。","Canonical meeting link and read content");
            var draft=Prepare(api,gate,"本周完成验收\r\n\r\n下周确认发布窗口");
            Check(draft.ApprovalBody().Contains(Report)&&draft.ApprovalBody().EndsWith(ReportText)&&service.Posted==0,"Target and exact normalized planned text in approval; no pre-confirmation write");

            enabled=false;
            Reject(()=>Commit(api,draft,gate),"扩展已关闭");
            enabled=true;
            Configure(api,clear:true);
            Reject(()=>Commit(api,draft,gate),"连接已变化");
            Check(service.Posted==0,"Disabled or cleared credentials block an in-flight approval");
            Configure(api);
            var written=Commit(api,draft,gate);
            Check((string)written["status"]=="appended"&&(string)written["url"]==Report&&service.Posted==1&&String.Join("\n",service.Sent)==ReportText,"Exact append with clickable receipt");
            Check((string)Commit(api,Prepare(api,gate),gate)["status"]=="already_present"&&service.Posted==1,"Retry of an identical report never sends a second append");
            service.ReplyLost=true;
            var uncertain=Prepare(api,gate,"下次联调待确认");
            Reject(()=>Commit(api,uncertain,gate),"结果未知");
            Check((string)Commit(api,Prepare(api,gate,"下次联调待确认"),gate)["status"]=="already_present"&&service.Posted==2,"A lost response does not replay an already committed append");

            Configure(api,"lark");
            service.Region="open.larksuite.com";
            Reject(()=>api.ReadMeetingDocument(Meeting,gate,Ct).GetAwaiter().GetResult(),"不一致");
            var lark=AsMap(api.ReadMeetingDocument("https://example.larksuite.com/docx/Meeting1234",gate,Ct).GetAwaiter().GetResult());
            Check((string)lark["title"]=="测试会议","Lark routes only through its explicitly selected domain");
        }
        Console.WriteLine("PASS Feishu/Lark meeting read, exact append, revocation, uncertain retry and region isolation");
    }
}
