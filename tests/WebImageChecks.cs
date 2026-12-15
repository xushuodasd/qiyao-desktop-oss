using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class WebImageChecks
{
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);}

    sealed class Commons:HttpMessageHandler
    {
        const string OpenverseId="46f6844b-a3e0-4c96-8d01-da5e116ddafe";
        internal byte[] Bytes,Jpeg;
        internal string Revision;
        internal bool Corrupt,ForeignHost,Flickr,ChangedLicense;
        internal int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            HttpContent content;
            if(request.RequestUri.Host=="commons.wikimedia.org"){
                Check(request.RequestUri.Query.Contains("generator=search")||request.RequestUri.Query.Contains("titles=File%3A"),"Expected a bounded Commons query");
                var info=new {url="https://"+(ForeignHost?"untrusted.invalid":"upload.wikimedia.org")+"/wikipedia/commons/steppe.png",
                    descriptionurl="https://commons.wikimedia.org/wiki/File:Steppe.png",sha1=Revision,mime="image/png",size=Bytes.Length,width=2,height=3,
                    extmetadata=new {Artist=new {value="<b>Fixture Author</b>"},LicenseShortName=new {value="CC BY 4.0"},
                        LicenseUrl=new {value="https://creativecommons.org/licenses/by/4.0/"}}};
                content=new StringContent(Json.Serialize(new {query=new {pages=new[]{new {title="File:Steppe.png",imageinfo=new[]{info}}}}}));
            }else if(request.RequestUri.Host=="api.openverse.org"){
                if(!Flickr)content=new StringContent("{\"results\":[]}");
                else{
                    var info=new {source="flickr",id=OpenverseId,foreign_landing_url="https://www.flickr.com/photos/fixture/54321/",
                        url="https://live.staticflickr.com/1234/54321_abcdef_o.jpg",width=2,height=3,creator="Fixture Flickr",title="Steppe",
                        license=ChangedLicense?"by-sa":"by",license_version="4.0"};
                    content=new StringContent(Json.Serialize(request.RequestUri.Query!=""?(object)new {results=new[]{info}}:info));
                }
            }else if(request.RequestUri.Host=="live.staticflickr.com"){
                content=new ByteArrayContent(Jpeg);
                content.Headers.ContentType=new MediaTypeHeaderValue("image/jpeg");
            }else{
                Check(request.RequestUri.Host=="upload.wikimedia.org","Only the Wikimedia upload host may receive image downloads");
                Downloads++;
                content=new ByteArrayContent(Corrupt?new byte[]{1,2,3}:Bytes);
                content.Headers.ContentType=new MediaTypeHeaderValue("image/png");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=content});
        }
    }

    internal static void Run(string directory){
        var fixture=new Commons();
        using(var image=new Bitmap(2,3))
        using(var stream=new MemoryStream()){
            image.SetPixel(0,0,Color.DarkGreen);image.Save(stream,ImageFormat.Png);fixture.Bytes=stream.ToArray();
            stream.SetLength(0);image.Save(stream,ImageFormat.Jpeg);fixture.Jpeg=stream.ToArray();
        }
        using(var hash=SHA1.Create())fixture.Revision=BitConverter.ToString(hash.ComputeHash(fixture.Bytes)).Replace("-","").ToLowerInvariant();
        string data=Path.Combine(directory,"data"),project=Path.Combine(directory,"project");
        Directory.CreateDirectory(project);
        var fs=new LocalOperations(data,Path.Combine(directory,"app"));
        var args=new Map{{"query","Inner Mongolia steppe"},{"requestId","image-check"}};
        using(var api=new NetworkServices(data,fixture)){
            Func<Map> search=()=> (Map)api.DispatchAsync("web.image.search",args).GetAwaiter().GetResult();
            Func<WebImage> fetch=()=>api.FetchImage("File:Steppe.png",fixture.Revision,CancellationToken.None).GetAwaiter().GetResult();
            Check(((IList)search()["results"]).Count==1,"Search returns a licensed image");
            args["query"]="File:Steppe.png";
            Check(((IList)search()["results"]).Count==1,"Known Wikimedia filenames can be looked up exactly");
            args["query"]="Inner Mongolia steppe";
            var image=fetch();
            Check(image.Author=="Fixture Author"&&image.Width==2,"Attribution and original dimensions");
            fixture.ForeignHost=true;
            Check(((IList)search()["results"]).Count==0&&fixture.Downloads==1,"Search discards an off-provider URL");
            fixture.Flickr=true;
            var sources=(IList)search()["results"];
            Check(sources.Count==1,"Openverse fallback");
            var fallback=Json.Deserialize<Map>(Json.Serialize(sources[0]));
            Func<WebImage> fetchFallback=()=>api.FetchImage((string)fallback["sourceId"],(string)fallback["revision"],CancellationToken.None).GetAwaiter().GetResult();
            Check(fetchFallback().Media=="image/jpeg","Openverse resolves and downloads the exact source image");
            fixture.ChangedLicense=true;
            try{fetchFallback();throw new Exception("Expected changed source metadata to be rejected");}
            catch(InvalidOperationException ex){Check(ex.Message.Contains("许可已经变化"),"Fallback validates source and license at download");}
            fixture.ForeignHost=false;
            args["source"]="openverse";
            Check((string)search()["provider"]=="Openverse","A different provider can be selected even when Wikimedia has candidates");
            args.Remove("source");
            fixture.Corrupt=true;
            try{fetch();throw new Exception("Expected corrupt image data to be rejected");}
            catch(InvalidOperationException ex){Check(ex.Message.Contains("版本不一致"),"Download checked against the advertised revision");}

            fs.Folder("image",project);
            string version=(string)Json.Deserialize<Map>(Json.Serialize(fs.Status("image")))["version"];
            var save=new Map{{"path","steppe.png"},{"image",image}};
            try{fs.Run("image",version,"saveImage",save,(a,b)=>false,null,true);throw new Exception("Expected a denied save");}
            catch(OperationCanceledException){}
            string path=Path.Combine(project,"steppe.png"),credits=path+".credit.json";
            Check(!File.Exists(path)&&!File.Exists(credits),"Denial leaves no files");
            fs.Run("image",version,"saveImage",save,(a,b)=>true,null,true);
            Check(WebImage.Hash(File.ReadAllBytes(path))==WebImage.Hash(fixture.Bytes)&&File.ReadAllText(credits).Contains("Fixture Author"),"Verified bytes and attribution saved");
            var receipt=Json.Deserialize<Map>(Json.Serialize(fs.Run("image",version,"saveImage",save,(a,b)=>false,null,true)));
            Check(Equals(receipt["reused"],true),"Exact retry returns existing image and credits without rewriting");
            var verified=Json.Deserialize<Map>(Json.Serialize(fs.Run("image",version,"imageReceipt",new Map{{"path","steppe.png"}},(a,b)=>false)));
            Check(Equals(verified["sha256"],WebImage.Hash(image.Bytes)),"Delivery can verify the saved download receipt");
            File.WriteAllBytes(path,new byte[]{99});
            try{fs.Run("image",version,"imageReceipt",new Map{{"path","steppe.png"}},(a,b)=>false);throw new Exception("Expected altered image to fail verification");}
            catch(IOException){}
            try{fs.Run("image",version,"saveImage",save,(a,b)=>true,null,true);throw new Exception("Expected a name collision");}
            catch(IOException){}
            Check(File.ReadAllBytes(path)[0]==99,"Existing different file is preserved");
        }
        Check(PreviewFile.ImagePath("images/%E8%8D%89%E5%8E%9F.jpg")==Path.Combine("images","草原.jpg"),"Relative image paths preserve Unicode");
        foreach(string name in new[]{"../other.jpg","%2e%2e/other.jpg","images/%5Csecret.png","local.js","image%3Apart.png","%252e%252e/image.png"})
            Check(PreviewFile.ImagePath(name)==null,"Blocked preview image path: "+name);
    }
}
