using System;
using System.IO;
using System.Linq;
using System.Net;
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
        const string CommonsApi="https://commons.wikimedia.org/w/api.php?action=query&format=json&formatversion=2";
        const string CommonsInfo="&prop=imageinfo&iiprop=url%7Csize%7Cmime%7Csha1%7Cextmetadata&iiextmetadatafilter=Artist%7CAttribution%7CCredit%7CLicenseShortName%7CLicenseUrl%7CRestrictions";

        static string CommonsText(Map metadata,string name,int length){
            return FeedText(Str(Sub(metadata,name),"value"),length);
        }
        static bool PublicOrigin(string address,string host,out Uri uri){
            uri=null;
            return address.Length<=4096&&Uri.TryCreate(address,UriKind.Absolute,out uri)&&uri.Scheme=="https"&&
                uri.IsDefaultPort&&uri.UserInfo==""&&uri.IdnHost==host&&uri.Fragment=="";
        }

        static WebImage CommonsImage(Map page){
            var info=List(page,"imageinfo").Cast<object>().OfType<Map>().FirstOrDefault();
            var metadata=Sub(info,"extmetadata");
            string title=Str(page,"title"),revision=Str(info,"sha1"),media=Str(info,"mime");
            int width=Int(info,"width"),height=Int(info,"height"),size=Int(info,"size");
            if(!title.StartsWith("File:",StringComparison.OrdinalIgnoreCase)||title.Length>270||
               !Regex.IsMatch(revision,@"\A[a-z0-9]{20,64}\z",RegexOptions.IgnoreCase)||
               (media!="image/png"&&media!="image/jpeg")||size<1||size>WebImage.MaxBytes||
               width<1||height<1||width>10000||height>10000||(long)width*height>32000000)return null;
            Uri download,source,license;
            string author=CommonsText(metadata,"Artist",500),name=CommonsText(metadata,"LicenseShortName",100);
            string licenseAddress=CommonsText(metadata,"LicenseUrl",1000);
            if(licenseAddress.StartsWith("http://creativecommons.org/",StringComparison.OrdinalIgnoreCase))
                licenseAddress="https://"+licenseAddress.Substring(7);
            if(author==""||name==""||CommonsText(metadata,"Restrictions",100)!=""||
               !PublicOrigin(Str(info,"url"),"upload.wikimedia.org",out download)||!download.AbsolutePath.StartsWith("/wikipedia/commons/",StringComparison.Ordinal)||
               !PublicOrigin(Str(info,"descriptionurl"),"commons.wikimedia.org",out source)||
               !PublicOrigin(licenseAddress,"creativecommons.org",out license)||license.Query!=""||
               !Regex.IsMatch(license.AbsolutePath,@"\A/(?:licenses/by(?:-sa)?/[1-4]\.0|publicdomain/(?:zero|mark)/1\.0)/?\z"))return null;
            return new WebImage{Title=title,SourceId=title,Provider="Wikimedia Commons",Revision=revision,Source=source.AbsoluteUri,Author=author,
                Credit=CommonsText(metadata,"Credit",500),Attribution=CommonsText(metadata,"Attribution",500),License=name,
                LicenseUrl=license.AbsoluteUri,Media=media,Width=width,Height=height,DownloadUrl=download.AbsoluteUri};
        }

        async Task<Map> ReadCommons(string address,CancellationToken ct){
            using(var req=new HttpRequestMessage(HttpMethod.Get,address)){
                req.Headers.UserAgent.ParseAdd("QiyaoDesktop/0.20 (Wikimedia Commons image search)");
                using(var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                    if(!response.IsSuccessStatusCode)throw Error("Wikimedia Commons 图片服务返回 "+(int)response.StatusCode+"。");
                    var result=Decode(await Body(response,ct).ConfigureAwait(false));
                    if(result.ContainsKey("error"))throw Error("Wikimedia Commons 暂时无法处理此图片检索。");
                    return result;
                }
            }
        }
        async Task<object> SearchImages(Map args,CancellationToken ct){
            string query=Str(args,"query").Trim();
            string source=Str(args,"source");
            bool exact=source!="openverse"&&query.StartsWith("File:",StringComparison.OrdinalIgnoreCase)&&!query.Contains("|");
            Required(query,"公开图片检索词",exact?270:160);
            if(source=="openverse")return await SearchOpenverse(query,ct).ConfigureAwait(false);
            if(source!=""&&source!="commons")throw Error("不支持的图片检索来源。");
            string selector=exact?"&titles=":"&generator=search&gsrnamespace=6&gsrlimit=16&gsrsearch=";
            var result=await ReadCommons(CommonsApi+CommonsInfo+selector+Uri.EscapeDataString(query),ct).ConfigureAwait(false);
            var candidates=List(Sub(result,"query"),"pages").Cast<object>().OfType<Map>()
                .OrderBy(page=>Int(page,"index")).Select(CommonsImage).Where(image=>image!=null).Take(8)
                .Select(image=>image.Description()).ToArray();
            return candidates.Length>0||exact||source=="commons"?Obj("provider","Wikimedia Commons","results",candidates):
                await SearchOpenverse(query,ct).ConfigureAwait(false);
        }
        internal async Task<WebImage> FetchImage(string title,string revision,CancellationToken ct){
            bool openverse=title.StartsWith("Openverse:",StringComparison.Ordinal);
            if(title.Length>270||(!openverse&&!title.StartsWith("File:",StringComparison.OrdinalIgnoreCase))||title.Contains("|")||
               !Regex.IsMatch(revision,@"\A[a-z0-9]{20,64}\z",RegexOptions.IgnoreCase))throw Error("请选择图片搜索返回的来源与版本。");
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stopping.Token,ct)){
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                var token=timeout.Token;
                WebImage image;
                if(openverse)image=await GetOpenverseImage(title,token).ConfigureAwait(false);
                else{
                    var result=await ReadCommons(CommonsApi+CommonsInfo+"&titles="+Uri.EscapeDataString(title),token).ConfigureAwait(false);
                    image=List(Sub(result,"query"),"pages").Cast<object>().OfType<Map>().Select(CommonsImage)
                        .FirstOrDefault(item=>item!=null);
                }
                if(image==null||!String.Equals(image.Revision,revision,StringComparison.OrdinalIgnoreCase))
                    throw Error("图片来源、版本或许可已经变化，请重新搜索。");
                image.Bytes=await DownloadImage(image,token).ConfigureAwait(false);
                if(!openverse&&!MatchesCommonsRevision(image.Bytes,image.Revision))
                    throw Error("图片内容与来源版本不一致，请重新搜索。");
                WebImage.Validate(image.Bytes,image.Media,image.Width,image.Height);
                return image;
            }
        }
        async Task<byte[]> DownloadImage(WebImage image,CancellationToken token){
            using(var req=new HttpRequestMessage(HttpMethod.Get,image.DownloadUrl)){
                req.Headers.UserAgent.ParseAdd("QiyaoDesktop/0.20 (public image download)");
                using(var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false)){
                    if((int)response.StatusCode==429)throw Error("图片源暂时限流（HTTP 429），请稍后重试。");
                    if(!response.IsSuccessStatusCode)throw Error("图片服务器返回 HTTP "+(int)response.StatusCode+"。");
                    var type=response.Content.Headers.ContentType;
                    if(type==null||!String.Equals(type.MediaType,image.Media,StringComparison.OrdinalIgnoreCase))
                        throw Error("图片服务器返回了与来源记录不同的文件类型。");
                    if(response.Content.Headers.ContentLength>WebImage.MaxBytes)throw Error("下载图片超过 12 MB。");
                    using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using(var output=new MemoryStream()){
                        var buffer=new byte[32768];int count;
                        while((count=await input.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))>0){
                            if(output.Length+count>WebImage.MaxBytes)throw Error("下载图片超过 12 MB。");
                            output.Write(buffer,0,count);
                        }
                        return output.ToArray();
                    }
                }
            }
        }
        static bool MatchesCommonsRevision(byte[] bytes,string revision){
            byte[] digits;
            using(var hash=SHA1.Create())digits=hash.ComputeHash(bytes);
            if(String.Equals(BitConverter.ToString(digits).Replace("-",""),revision,StringComparison.OrdinalIgnoreCase))return true;
            // MediaWiki can represent the SHA-1 revision in base 36.
            var converted=new System.Text.StringBuilder();
            const string alphabet="0123456789abcdefghijklmnopqrstuvwxyz";
            int leading=0;
            while(leading<digits.Length){
                int remainder=0;
                for(int i=leading;i<digits.Length;i++){
                    int value=remainder*256+digits[i];
                    digits[i]=(byte)(value/36);remainder=value%36;
                }
                converted.Append(alphabet[remainder]);
                while(leading<digits.Length&&digits[leading]==0)leading++;
            }
            return String.Equals(new String(converted.ToString().Reverse().ToArray()),revision.TrimStart('0'),StringComparison.OrdinalIgnoreCase);
        }
    }
}
