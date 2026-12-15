using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Qiyao
{
    internal sealed partial class LocalOperations
    {
        internal sealed class RecordedMutation
        {
            internal object Receipt;
            internal byte[] Written, Replaced;
            internal IDictionary<string,RecordedMutation> Batch;
        }
        internal string ProjectFolder(string path,bool allowManagedTask=false)
        {
            path=ValidatePath(path);
            using(var dirs=new DirectoryLocks(path)){
                if(Inside(path,app)||(Inside(path,protectedStore)&&
                    (!allowManagedTask||!InManagedWorktrees(path)||validateManagedTask==null||!validateManagedTask(path))))
                    throw new IOException("请选择工作资料文件夹。");
            }
            return path;
        }
        internal string SelectedProject(string chat,string version)
        {
            var grant=For(chat);
            if(grant.Version!=version)throw new IOException("文件访问范围已变化，请重试。");
            return grant.Folder==null?null:ProjectFolder(grant.Folder,allowManagedTask:grant.TaskMain!=null);
        }
        internal static string ReviewPath(string root,string path){
            path=ValidatePath(path);
            if(!Inside(path,root)||path.Equals(root,StringComparison.OrdinalIgnoreCase)||
                path.Substring(root.TrimEnd('\\').Length+1).Split('\\').Any(part=>part.Equals(".git",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("此路径不在项目文件范围内。");
            return path;
        }
        internal bool ReadableAuditPath(string chat,string version,string root,string path){
            return String.Equals(SelectedProject(chat,version),root,StringComparison.OrdinalIgnoreCase)&&
                Inside(path,root)&&!ProtectedFile(path,Sandbox(chat),ManagedTaskFolder(For(chat)));
        }
        internal static byte[] ReviewBytes(string root,string path,int limit){
            path=ReviewPath(root,path);
            var parent=Path.GetDirectoryName(path);
            CheckReviewParents(root,parent,false);
            if(!Directory.Exists(parent))return null;
            using(var dirs=new DirectoryLocks(parent)){
                try{
                    var attributes=File.GetAttributes(path);
                    if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw new IOException("文件已变为目录或链接。");
                }catch(FileNotFoundException){return null;}
                catch(DirectoryNotFoundException){return null;}
                return ReadBytes(path,limit);
            }
        }
        internal static object ReadProjectRule(string root,string relative){
            var parts=(relative??"").Replace('\\','/').Split('/');
            if(!parts.Last().Equals("AGENTS.md",StringComparison.OrdinalIgnoreCase)||
                parts.Any(part=>part.Length==0||part=="."||part==".."||part.EndsWith(".")||part.EndsWith(" ")||
                    part.Any(Char.IsControl)||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                throw new IOException("项目规则必须使用工作树内的 AGENTS.md 相对路径。");
            string path=String.Join("/",parts),scope=parts.Length==1?".":String.Join("/",parts.Take(parts.Length-1));
            byte[] bytes=ReviewBytes(root,Path.Combine(root,path.Replace('/','\\')),16*1024);
            if(bytes==null)return new {rule=(object)null};
            int offset=bytes.Length>=3&&bytes[0]==0xef&&bytes[1]==0xbb&&bytes[2]==0xbf?3:0;
            string text;
            try{text=new UTF8Encoding(false,true).GetString(bytes,offset,bytes.Length-offset);}
            catch(DecoderFallbackException error){throw new IOException("项目规则必须是 UTF-8 文本："+path,error);}
            if(text.IndexOf('\0')>=0)throw new IOException("项目规则包含不支持的字符："+path);
            return new {rule=new {path,scope,text,bytes=bytes.Length,sha256=CodingFingerprint(bytes)}};
        }
        internal object AuthorizedProjectRule(string chat,string version,string expectedRoot,string relative){
            string root=SelectedProject(chat,version);
            if(root==null||!root.Equals(expectedRoot,StringComparison.OrdinalIgnoreCase))
                throw new IOException("项目规则的授权目录已变化，请重试。");
            string path=ReviewPath(root,Path.Combine(root,relative.Replace('/','\\')));
            if(ProtectedFile(path,null,ManagedTaskFolder(For(chat))))throw new IOException("项目规则超出授权文件范围。");
            return ReadProjectRule(root,relative);
        }
        internal static string ReviewFileFingerprint(string root,string relative){
            string path=ReviewPath(root,Path.Combine(root,relative.Replace('/','\\')));
            string parent=Path.GetDirectoryName(path);
            CheckReviewParents(root,parent,false);
            if(!Directory.Exists(parent))return "missing";
            using(var directories=new DirectoryLocks(parent)){
                try{File.GetAttributes(path);}
                catch(FileNotFoundException){return "missing";}
                using(var handle=OpenChecked(path,false,true,true))
                using(var stream=new FileStream(handle,FileAccess.Read))
                using(var hash=SHA256.Create())return Convert.ToBase64String(hash.ComputeHash(stream));
            }
        }
        internal static byte[] ReadOrdinaryBytes(string path,int limit){
            path=ValidatePath(path);
            using(var dirs=new DirectoryLocks(Path.GetDirectoryName(path)))return ReadBytes(path,limit);
        }
        internal static byte[] ReadBytes(string path,int limit){
            using(var handle=OpenChecked(path,false,true))
            using(var stream=new FileStream(handle,FileAccess.Read)){
                if(stream.Length>limit)throw new IOException("文件超过变更记录的大小上限。");
                var data=new byte[(int)stream.Length];
                int filled=0,n;
                while(filled<data.Length&&(n=stream.Read(data,filled,data.Length-filled))>0)filled+=n;
                if(filled!=data.Length||stream.ReadByte()!=-1)throw new IOException("文件在读取时已变化。");
                return data;
            }
        }
        internal static void CheckReviewParents(string root,string parent,bool create){
            using(var rootLock=new DirectoryLocks(root)){
                if(root.Equals(parent,StringComparison.OrdinalIgnoreCase))return;
                string current=root;
                foreach(string part in parent.Substring(root.TrimEnd('\\').Length+1).Split('\\')){
                    using(var parentLock=new DirectoryLocks(current)){
                        current=Path.Combine(current,part);
                        if(!Directory.Exists(current)){
                            if(!create)return;
                            Directory.CreateDirectory(current);
                        }
                        using(var childLock=new DirectoryLocks(current)){}
                    }
                }
            }
        }
    }
}
