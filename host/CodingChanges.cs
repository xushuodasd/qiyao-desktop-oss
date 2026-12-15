using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Qiyao
{
    internal sealed partial class LocalOperations
    {
        internal sealed class CodingChange{
            internal string Path,Expected;
            internal byte[] Replacement;
        }
        internal static string CodingFingerprint(byte[] bytes){
            if(bytes==null)return "";
            using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        internal static string CodingRootIdentity(string root){
            Info info;
            using(var dirs=new DirectoryLocks(root))
            using(var directory=OpenChecked(root,true,false))
                if(GetFileInformationByHandle(directory,out info))return info.Volume.ToString("x8")+info.IndexHigh.ToString("x8")+info.IndexLow.ToString("x8");
            throw new IOException("无法核对 Git 项目目录。");
        }
        static string CodingTarget(string root,string relative){
            string destination=ValidatePath(Path.Combine(root,relative.Replace('/','\\')));
            if(!Inside(destination,root)||String.Equals(destination,root,StringComparison.OrdinalIgnoreCase))
                throw new IOException("文件不在项目目录内。");
            return destination;
        }
        internal static string CodingPublicationArtifact(string root,string relative,string token,string suffix){
            if(!Regex.IsMatch(token,@"\A[a-f0-9]{32}\z")||(suffix!="tmp"&&suffix!="recovery"&&suffix!="displaced"))
                throw new IOException("工作树恢复记录无效。");
            return Path.Combine(Path.GetDirectoryName(CodingTarget(root,relative)),".qiyao-coding-"+token+"."+suffix);
        }
        internal static string CodingArtifactHash(string path,int limit=512*1024){
            return CodingFingerprint(CodingFileBytes(Path.GetDirectoryName(path),Path.GetFileName(path),limit));
        }
        internal static void RemoveCodingArtifact(string path,string expected,int limit=512*1024){
            string directory=Path.GetDirectoryName(path);
            using(var dirs=new DirectoryLocks(directory))
                if(expected.Length!=0&&CodingArtifactHash(path,limit)==expected)File.Delete(path);
        }
        static void WriteCodingStage(string path,byte[] bytes){
            Info identity=default(Info);
            bool identified=false;
            try{
                using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    identified=GetFileInformationByHandle(stream.SafeFileHandle,out identity);
                    if(!identified)throw new IOException("无法核对应用暂存文件。");
                    stream.Write(bytes,0,bytes.Length);
                    stream.Flush(true);
                }
            }catch{
                if(identified){
                    try{
                        using(var checkedFile=OpenChecked(path,false,false,allowRename:true)){
                            Info current;
                            if(GetFileInformationByHandle(checkedFile,out current)&&current.Volume==identity.Volume&&
                                current.IndexHigh==identity.IndexHigh&&current.IndexLow==identity.IndexLow)File.Delete(path);
                        }
                    }catch(IOException){}
                    catch(UnauthorizedAccessException){}
                }
                throw;
            }
        }
        internal static void PublishCodingFile(string root,CodingChange change,string token,Action prepared,Action completed,int limit=512*1024,
            string recoverySource=null){
            string destination=CodingTarget(root,change.Path);
            string directory=Path.GetDirectoryName(destination);
            using(var dirs=new DirectoryLocks(directory)){
                if(CodingFingerprint(CodingFileBytes(root,change.Path,limit))!=change.Expected)
                    throw new IOException("项目文件已变化。"+change.Path);
                string staged=recoverySource??CodingPublicationArtifact(root,change.Path,token,"tmp");
                string backup=CodingPublicationArtifact(root,change.Path,token,"recovery");
                if(recoverySource!=null){
                    if(change.Replacement==null||!String.Equals(Path.GetDirectoryName(recoverySource),directory,StringComparison.OrdinalIgnoreCase)||
                        CodingArtifactHash(recoverySource,limit)!=CodingFingerprint(change.Replacement))
                        throw new IOException("无法核对待恢复的原文件。"+change.Path);
                }else if(change.Replacement!=null)WriteCodingStage(staged,change.Replacement);
                prepared();
                if(change.Expected==""){
                    File.Move(staged,destination);
                }else{
                    using(var safe=OpenChecked(destination,false,true,true,true)){
                        if(change.Replacement==null)File.Move(destination,backup);
                        else File.Replace(staged,destination,backup);
                    }
                    if(CodingArtifactHash(backup,limit)!=change.Expected){
                        string displaced=CodingPublicationArtifact(root,change.Path,token,"displaced");
                        if(change.Replacement==null){
                            File.Move(backup,destination);
                        }else if(CodingFingerprint(CodingFileBytes(root,change.Path,limit))==CodingFingerprint(change.Replacement)){
                            using(var safe=OpenChecked(destination,false,true,true,true))
                                File.Replace(backup,destination,displaced);
                        }
                        throw new IOException("应用时文件被另一个程序替换，已保留冲突文件。"+change.Path);
                    }
                }
                completed();
            }
        }
    }
}
