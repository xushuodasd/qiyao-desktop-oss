using System;
using System.IO;
using System.Security.Cryptography;

namespace Qiyao
{
    internal sealed partial class LocalOperations
    {
        // An Office tab may overwrite only a document inside its original chat grant.
        // A wider preview grant still permits editing a copy via the Save dialog.
        internal string OfficePath(string chat,string version,string name)
        {
            Grant grant=For(chat);
            if(grant.Version!=version)throw new IOException("文件访问授权已变化，请重新打开文档。");
            string root=grant.Folder??Sandbox(chat);
            name=name.Replace('/','\\');
            string path=ValidatePath(Path.IsPathRooted(name)?name:Path.Combine(root,name));
            return Inside(path,root)?path:null;
        }

        internal void PublishOffice(string chat,string version,string path,Action publish)
        {
            lock(grantLock){
                if(OfficePath(chat,version,path)==null)throw new IOException("文档所在文件夹已变化，请重新打开或另存为。");
                publish();
            }
        }

        internal static bool IsOfficeDestination(string path,string dataDir,string appDir)
        {
            path=ValidatePath(path);
            return !Inside(path,dataDir)&&!Inside(path,appDir);
        }

        static string OfficeRevision(Stream stream)
        {
            if(stream.Length>40L*1024*1024)throw new IOException("Office 文件超过 40 MB。");
            using(var hash=SHA256.Create())return Convert.ToBase64String(hash.ComputeHash(stream));
        }

        internal static string OfficeRevision(byte[] data)
        {
            using(var stream=new MemoryStream(data,false))return OfficeRevision(stream);
        }

        internal static string OfficeRevision(string path)
        {
            path=ValidatePath(path);
            using(var dirs=new DirectoryLocks(Path.GetDirectoryName(path))){
                if(!File.Exists(path))return null;
                using(var handle=OpenChecked(path,false,true,true))
                using(var input=new FileStream(handle,FileAccess.Read))return OfficeRevision(input);
            }
        }

        internal static void SaveOffice(string path,byte[] data,string revision,Action<Action> publish)
        {
            publish(()=>SaveOfficeContents(path,data,revision));
        }
        static void SaveOfficeContents(string path,byte[] data,string revision)
        {
            path=ValidatePath(path);
            string folder=Path.GetDirectoryName(path),temp=Path.Combine(folder,".qiyao-"+Guid.NewGuid().ToString("N")+".tmp");
            string backup=temp+Path.GetExtension(path);
            using(var dirs=new DirectoryLocks(folder)){
                try{
                    using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        stream.Write(data,0,data.Length);stream.Flush(true);
                    }
                    if(revision==null){File.Move(temp,path);return;}
                    if(!File.Exists(path))throw new IOException("原文档已移动或删除，请另存为。");
                    using(var handle=OpenChecked(path,false,true,true,true))
                    using(var current=new FileStream(handle,FileAccess.Read)){
                        if(OfficeRevision(current)!=revision)throw new IOException("原文档已在其他程序中修改，请另存为。");
                        try{File.Replace(temp,path,backup);}
                        catch(Exception error){
                            if(!(error is IOException||error is UnauthorizedAccessException))throw;
                            if(File.Exists(backup))throw new IOException("无法确认覆盖结果。被替换的文档保留在："+backup,error);
                            throw;
                        }
                    }
                    try{
                        using(var handle=OpenChecked(backup,false,true,true))
                        using(var displaced=new FileStream(handle,FileAccess.Read)){
                            if(OfficeRevision(displaced)!=revision)throw new IOException("另一程序在保存时替换了文档。");
                        }
                    }catch(Exception error){
                        if(!(error is IOException||error is UnauthorizedAccessException))throw;
                        throw new IOException("已写入七曜的修改。保存期间被替换的文档保留在："+backup,error);
                    }
                    try{File.Delete(backup);}catch(IOException){}catch(UnauthorizedAccessException){}
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
        }
    }
}
