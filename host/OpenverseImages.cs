using System;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        const string OpenverseApi="https://api.openverse.org/v1/images/";

        static WebImage OpenverseImage(Map row){
            Guid id;
            if(Str(row,"source")!="flickr"||Flag(row,"mature")||!Guid.TryParseExact(Str(row,"id"),"D",out id))return null;
            string author=FeedText(Str(row,"creator"),500),title=FeedText(Str(row,"title"),260);
            string license=Str(row,"license"),version=Str(row,"license_version");
            if(author==""||title==""||!Regex.IsMatch(version,@"\A[1-4]\.0\z")||
               (license!="by"&&license!="by-sa"&&license!="cc0"&&license!="pdm"))return null;
            Uri source,download;
            string address=Str(row,"foreign_landing_url");
            if(!PublicOrigin(address,"www.flickr.com",out source)&&!PublicOrigin(address,"flickr.com",out source))return null;
            var photo=Regex.Match(source.AbsolutePath,@"\A/photos/[^/]+/(?<id>\d+)/?\z");
            if(!photo.Success||!PublicOrigin(Str(row,"url"),"live.staticflickr.com",out download)||download.Query!=""||
               !Regex.IsMatch(download.AbsolutePath,@"\A/\d+/"+photo.Groups["id"].Value+@"_[a-zA-Z0-9_]+\.jpe?g\z",RegexOptions.IgnoreCase))return null;
            int width=Int(row,"width"),height=Int(row,"height"),size=Int(row,"filesize");
            if(width<1||height<1||width>10000||height>10000||(long)width*height>32000000||size>WebImage.MaxBytes)return null;
            string licenseUrl=license=="cc0"||license=="pdm"?
                "https://creativecommons.org/publicdomain/"+(license=="cc0"?"zero":"mark")+"/1.0/":
                "https://creativecommons.org/licenses/"+license+"/"+version+"/";
            return new WebImage{Title=title,SourceId="Openverse:"+id.ToString("D"),Provider="Openverse · Flickr",
                Revision=WebImage.Hash(Utf8.GetBytes(String.Join("\n",download.AbsoluteUri,licenseUrl,author,title,width.ToString(),height.ToString()))),
                Source=source.GetLeftPart(UriPartial.Path),Author=author,License=license=="pdm"?"Public Domain Mark 1.0":license=="cc0"?"CC0 1.0":"CC "+license.ToUpperInvariant()+" "+version,
                LicenseUrl=licenseUrl,Attribution=FeedText(Str(row,"attribution"),500),Width=width,Height=height,
                Media="image/jpeg",DownloadUrl=download.AbsoluteUri};
        }
        async Task<object> SearchOpenverse(string query,CancellationToken token){
            string url=OpenverseApi+"?source=flickr&license=by,by-sa,cc0,pdm&page_size=16&q="+Uri.EscapeDataString(query);
            var result=await Json(HttpMethod.Get,url,null,null,token).ConfigureAwait(false);
            var candidates=List(result,"results").OfType<Map>().Select(OpenverseImage).Where(image=>image!=null)
                .Take(8).Select(image=>image.Description()).ToArray();
            return Obj("provider","Openverse","results",candidates);
        }
        async Task<WebImage> GetOpenverseImage(string sourceId,CancellationToken token){
            Guid id;
            if(!Guid.TryParseExact(sourceId.Substring("Openverse:".Length),"D",out id))throw Error("无效的 Openverse 图片编号。");
            var result=await Json(HttpMethod.Get,OpenverseApi+id.ToString("D")+"/",null,null,token).ConfigureAwait(false);
            var image=OpenverseImage(result);
            return image!=null&&image.SourceId=="Openverse:"+id.ToString("D")?image:null;
        }
    }
}
