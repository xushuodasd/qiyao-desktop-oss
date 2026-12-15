using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;

namespace Qiyao
{
    internal sealed class WebImage
    {
        internal const int MaxBytes = 12 * 1024 * 1024;
        internal string Title { get; set; }
        internal string SourceId { get; set; }
        internal string Provider { get; set; }
        internal string Revision { get; set; }
        internal string Source { get; set; }
        internal string Author { get; set; }
        internal string Credit { get; set; }
        internal string License { get; set; }
        internal string LicenseUrl { get; set; }
        internal string Attribution { get; set; }
        internal string Media { get; set; }
        internal string DownloadUrl { get; set; }
        internal int Width { get; set; }
        internal int Height { get; set; }
        internal byte[] Bytes { get; set; }

        internal object Description(){
            return new {title=Title, sourceId=SourceId, provider=Provider, revision=Revision, source=Source, author=Author, credit=Credit,
                license=License, licenseUrl=LicenseUrl, attribution=Attribution, media=Media, width=Width, height=Height};
        }
        internal static string Hash(byte[] bytes){
            using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        internal static void Validate(byte[] bytes,string media,int width,int height){
            if(bytes.Length==0||bytes.Length>MaxBytes||(media!="image/jpeg"&&media!="image/png"))
                throw new InvalidDataException("下载结果不是支持的图片。");
            try{
                using(var stream=new MemoryStream(bytes,false))
                using(var image=Image.FromStream(stream,false,true)){
                    if(image.Width!=width||image.Height!=height||
                       image.RawFormat.Guid!=(media=="image/png"?ImageFormat.Png.Guid:ImageFormat.Jpeg.Guid))
                        throw new InvalidDataException("图片实际格式或尺寸与来源记录不一致。");
                }
            }catch(ArgumentException){throw new InvalidDataException("下载结果无法作为图片打开。");}
        }
    }
}
