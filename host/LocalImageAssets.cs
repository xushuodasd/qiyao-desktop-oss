using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal sealed partial class LocalOperations
    {
        static object ReadImageReceipt(string path,string root){
            string extension=Path.GetExtension(path).ToLowerInvariant();
            if(extension!=".jpg"&&extension!=".jpeg"&&extension!=".png")throw new IOException("只核对 JPEG 或 PNG 图片。");
            string relative=path.Substring(root.TrimEnd('\\').Length+1).Replace('\\','/');
            string credits=ValidatePath(path+".credit.json");
            Map receipt;
            using(var handle=OpenChecked(credits,false,true))
            using(var stream=new FileStream(handle,FileAccess.Read)){
                if(stream.Length>16*1024)throw new IOException("图片署名记录过大。");
                using(var reader=new StreamReader(stream,Encoding.UTF8)){
                    try{receipt=new JavaScriptSerializer{MaxJsonLength=16*1024,RecursionLimit=16}.Deserialize<Map>(reader.ReadToEnd());}
                    catch(ArgumentException){throw new IOException("图片署名记录无法读取。");}
                }
            }
            if(receipt==null||!String.Equals(relative,Arg(receipt,"path"),StringComparison.OrdinalIgnoreCase))
                throw new IOException("图片署名与文件路径不匹配。");
            object value;
            var source=receipt.TryGetValue("source",out value)?value as Map:null;
            if(source==null||Arg(source,"author")==""||Arg(source,"license")==""||Arg(source,"licenseUrl")==""||Arg(source,"source")=="")
                throw new IOException("图片署名记录缺少作者、许可或来源。");
            using(var handle=OpenChecked(path,false,true,true))
            using(var stream=new FileStream(handle,FileAccess.Read))
            using(var hash=SHA256.Create()){
                if(stream.Length>WebImage.MaxBytes)throw new IOException("图片超过核对大小上限。");
                string actual=BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","");
                if(!String.Equals(actual,Arg(receipt,"sha256"),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("图片内容和下载回执不匹配。");
            }
            return receipt;
        }

        static bool ExistingContent(string path,byte[] bytes){
            try{
                using(var handle=OpenChecked(path,false,true))
                using(var stream=new FileStream(handle,FileAccess.Read)){
                    if(stream.Length!=bytes.Length)return false;
                    var buffer=new byte[32768];int offset=0,count;
                    while((count=stream.Read(buffer,0,buffer.Length))>0){
                        for(int i=0;i<count;i++)if(buffer[i]!=bytes[offset+i])return false;
                        offset+=count;
                    }
                    return offset==bytes.Length;
                }
            }catch(IOException){if(!File.Exists(path)&&!Directory.Exists(path))return false;throw;}
        }

        static void CreateAsset(string path,byte[] bytes){
            string temporary=Path.Combine(Path.GetDirectoryName(path),".qiyao-"+Guid.NewGuid().ToString("N")+".tmp");
            try{
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                File.Move(temporary,path);
            }finally{if(File.Exists(temporary))File.Delete(temporary);}
        }

        static object SaveImage(string path,string root,WebImage image,bool review,Func<string,string,bool> confirm,Action beforeMutation){
            string extension=Path.GetExtension(path).ToLowerInvariant();
            if(image.Media=="image/png"?extension!=".png":extension!=".jpg"&&extension!=".jpeg")
                throw new IOException("目标文件扩展名应与来源图片格式一致。");
            string relative=path.Substring(root.TrimEnd('\\').Length+1).Replace('\\','/');
            string credits=ValidatePath(path+".credit.json");
            string hash=WebImage.Hash(image.Bytes);
            var metadata=new JavaScriptSerializer().Serialize(new {path=relative,sha256=hash,source=image.Description()});
            var encoded=new UTF8Encoding(false).GetBytes(metadata+"\n");
            bool hasFile=ExistingContent(path,image.Bytes),hasCredits=ExistingContent(credits,encoded);
            if((!hasFile&&File.Exists(path))||(!hasCredits&&File.Exists(credits)))
                throw new IOException("目标已有不同内容，请为图片选择另一个文件名。");
            if(!hasFile||!hasCredits){
                if(review&&!confirm("保存图片与署名",path+"\n"+credits+"\n\n"+image.Author+" · "+image.License))
                    throw new OperationCanceledException();
                if(beforeMutation!=null)beforeMutation();
                // Record provenance first so a crash can leave a recoverable record, never an uncredited image.
                if(!hasCredits)CreateAsset(credits,encoded);
                if(!hasFile)CreateAsset(path,image.Bytes);
            }
            return new {path,name=Path.GetFileName(path),relativePath=relative,url=new Uri(path).AbsoluteUri,
                change=hasFile?null:"created",reused=hasFile&&hasCredits,creditsPath=credits,source=image.Description(),sha256=hash};
        }
    }
}
