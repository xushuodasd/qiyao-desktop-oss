using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        const int MaxImageBytes=640*1024;
        const string ImagePrefix="data:image/jpeg;base64,";
        static readonly Regex ImageId=new Regex(@"\A[0-9a-f]{64}\z",RegexOptions.CultureInvariant);
        string ImageFolder { get { return Path.Combine(Path.GetDirectoryName(settingsPath),"chat-images"); } }

        object StoreChatImage(Map args)
        {
            string url=Str(args,"dataUrl");
            if(!url.StartsWith(ImagePrefix,StringComparison.Ordinal)||url.Length>ImagePrefix.Length+4*((MaxImageBytes+2)/3))
                throw Error("图片格式无效或压缩后仍超过大小限制。");
            byte[] bytes;
            try { bytes=Convert.FromBase64String(url.Substring(ImagePrefix.Length)); }
            catch(FormatException) { throw Error("无法读取图片内容。"); }
            if(bytes.Length<8||bytes.Length>MaxImageBytes||bytes[0]!=255||bytes[1]!=216||bytes[2]!=255||
                bytes[bytes.Length-2]!=255||bytes[bytes.Length-1]!=217)throw Error("图片格式无效。");
            string id;
            using(var sha=SHA256.Create())id=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
            Directory.CreateDirectory(ImageFolder);
            var target=Path.Combine(ImageFolder,id+".jpg");
            if(!File.Exists(target)){
                var tmp=Path.Combine(ImageFolder,Guid.NewGuid().ToString("N")+".tmp");
                try{
                    File.WriteAllBytes(tmp,bytes);
                    try{File.Move(tmp,target);}
                    catch(IOException){if(!File.Exists(target))throw;}
                }finally{if(File.Exists(tmp))File.Delete(tmp);}
            }
            return Obj("id",id);
        }

        string LoadChatImage(string id)
        {
            if(!ImageId.IsMatch(id))throw Error("图片引用无效。");
            var file=new FileInfo(Path.Combine(ImageFolder,id+".jpg"));
            if(!file.Exists||file.Length>MaxImageBytes)throw Error("本机图片已移除，请重新添加。");
            return ImagePrefix+Convert.ToBase64String(File.ReadAllBytes(file.FullName));
        }

        object UserContent(Map message,bool vision,ref int imageCount)
        {
            var content=Get(message,"content") as IList;
            if(!vision)throw Error("当前模型未启用图片输入。请在模型设置中选择支持图片的模型。");
            if(content.Count==0||content.Count>5)throw Error("一条消息最多可包含 4 张图片。");
            var parts=new List<Map>();
            foreach(var item in content){
                var part=item as Map;
                if(Str(part,"type")=="text")parts.Add(Obj("type","text","text",Required(Str(part,"text"),"消息内容",300000)));
                else if(Str(part,"type")=="image"){
                    if(++imageCount>4)throw Error("本次请求最多可发送 4 张图片。");
                    parts.Add(Obj("type","image_url","image_url",Obj("url",LoadChatImage(Str(part,"id")))));
                }else throw Error("消息包含不支持的媒体类型。");
            }
            return parts;
        }
    }
}
