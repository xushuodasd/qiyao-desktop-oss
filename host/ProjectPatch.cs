using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal sealed partial class LocalOperations
    {
        const int ProjectPatchLimit=12, PatchFragmentLimit=16000, PatchResultLimit=512*1024;
        sealed class PatchExcerpt
        {
            public string before {get;set;}
            public string after {get;set;}
            public bool truncated {get;set;}
        }
        sealed class PatchFile
        {
            internal string Path, Relative, Text, Token, Expected, Produced;
            internal byte[] Original, Replacement;
            internal Encoding Encoding;
            internal Info Identity;
            internal bool Prepared, Published;
            internal readonly List<PatchExcerpt> Excerpts=new List<PatchExcerpt>();
        }
        internal sealed class ProjectPatchRolledBack:IOException
        {
            internal ProjectPatchRolledBack(string message,Exception error):base(message,error){}
        }

        static byte[] EncodePatch(string text,Encoding encoding){
            var strict=Encoding.GetEncoding(encoding.CodePage,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
            byte[] body=strict.GetBytes(text),preamble=encoding.GetPreamble();
            if(preamble.Length==0)return body;
            var bytes=new byte[preamble.Length+body.Length];
            Buffer.BlockCopy(preamble,0,bytes,0,preamble.Length);
            Buffer.BlockCopy(body,0,bytes,preamble.Length,body.Length);
            return bytes;
        }
        static bool PatchInput(string input){
            return input.Length>0&&input.Length<=250&&!Path.IsPathRooted(input)&&
                input.Split('\\').All(part=>part.Length>0&&part!="."&&part!="..");
        }
        List<PatchFile> BuildProjectPatch(string root,string sandbox,string managedTask,Map args){
            object raw;
            var edits=args.TryGetValue("edits",out raw)?raw as IList:null;
            if(edits==null||edits.Count<1||edits.Count>ProjectPatchLimit)throw new IOException("请提供 1 至 12 处精确文本替换。");
            var files=new Dictionary<string,PatchFile>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in edits){
                var edit=item as Map;
                object oldValue,newValue;
                if(edit==null||edit.Count!=3||!edit.TryGetValue("before",out oldValue)||!(oldValue is string)||
                    !edit.TryGetValue("after",out newValue)||!(newValue is string))
                    throw new IOException("每处替换必须提供 path、before 和 after 文本字段。");
                string input=Arg(edit,"path").Replace('/','\\'),before=(string)oldValue,after=(string)newValue;
                if(!PatchInput(input))throw new IOException("批量修改需要项目相对文件路径。");
                if(before.Length<1||before.Length>PatchFragmentLimit||after.Length>PatchFragmentLimit||before==after)
                    throw new IOException("每处替换的旧文本不能为空，新旧文本必须不同且最多 16000 字符。");
                if(after.IndexOf('\0')>=0)throw new IOException("批量修改不支持 NUL 字符。");
                string path=ReviewPath(root,Path.Combine(root,input));
                if(ProtectedFile(path,sandbox,managedTask)||!TextFile(path))throw new IOException("不支持修改此项目文件。"+input);
                PatchFile file;
                if(!files.TryGetValue(path,out file)){
                    using(var directories=new DirectoryLocks(Path.GetDirectoryName(path))){
                        if((File.GetAttributes(path)&FileAttributes.ReadOnly)!=0)throw new IOException("文件为只读。"+input);
                        var identity=FileIdentity(path);
                        var original=ReadBytes(path,PatchResultLimit);
                        Encoding encoding;
                        string text=DecodeText(new MemoryStream(original),out encoding);
                        if(text.IndexOf('\0')>=0||!EncodePatch(text,encoding).SequenceEqual(original))
                            throw new IOException("无法无损读取文件编码。"+input);
                        if(!UnchangedFile(path,identity))throw new IOException("读取时文件已变化。"+input);
                        file=new PatchFile{Path=path,Relative=path.Substring(root.TrimEnd('\\').Length+1),Text=text,
                            Identity=identity,Original=original,Encoding=encoding,Token=Guid.NewGuid().ToString("N")};
                        ValidatePath(CodingPublicationArtifact(root,file.Relative,file.Token,"displaced"));
                        files.Add(path,file);
                    }
                }
                int pos=file.Text.IndexOf(before,StringComparison.Ordinal);
                if(pos<0||file.Text.IndexOf(before,pos+1,StringComparison.Ordinal)>=0)
                    throw new IOException("旧文本必须在当前文件中精确且唯一匹配。"+input);
                file.Text=file.Text.Substring(0,pos)+after+file.Text.Substring(pos+before.Length);
                const int excerpt=200;
                file.Excerpts.Add(new PatchExcerpt{before=before.Substring(0,Math.Min(before.Length,excerpt)),after=after.Substring(0,Math.Min(after.Length,excerpt)),
                    truncated=before.Length>excerpt||after.Length>excerpt});
            }
            var sorted=files.Values.OrderBy(file=>file.Relative,StringComparer.OrdinalIgnoreCase).ToList();
            foreach(var file in sorted){
                file.Replacement=EncodePatch(file.Text,file.Encoding);
                if(file.Replacement.Length>PatchResultLimit)throw new IOException("修改后的文件超过 512 KB。"+file.Relative);
                file.Expected=CodingFingerprint(file.Original);
                file.Produced=CodingFingerprint(file.Replacement);
                if(file.Expected==file.Produced)throw new IOException("该文件的多处替换相互抵消。"+file.Relative);
            }
            return sorted;
        }
        static string ProjectPatchSummary(string root,List<PatchFile> files){
            var body=new StringBuilder();
            body.Append(files.Count).Append(" 个文件");
            if(files.Count<=2)body.Append(" · ").Append(String.Join("、",files.Select(file=>PatchLabel(Path.GetFileName(file.Path)))));
            else body.Append(" · ").Append(files.Sum(file=>file.Excerpts.Count)).Append(" 处替换");
            body.AppendLine();
            body.AppendLine(PatchLabel(root));
            foreach(var file in files){
                body.AppendLine().AppendLine(PatchLabel(file.Relative));
                foreach(var edit in file.Excerpts){
                    AppendPatchLines(body,"- ",edit.before);
                    AppendPatchLines(body,"+ ",edit.after);
                    if(edit.truncated)body.AppendLine("以上为截取片段");
                }
            }
            return body.ToString();
        }
        static void AppendPatchLines(StringBuilder body,string prefix,string text){
            foreach(string line in text.Replace("\r\n","\n").Split('\n'))body.Append(prefix).AppendLine(PatchLabel(line));
        }
        static string PatchLabel(string text){
            var label=new StringBuilder(text.Length);
            foreach(char character in text){
                if(Char.IsControl(character)||Char.GetUnicodeCategory(character)==UnicodeCategory.Format||
                    character=='\u2028'||character=='\u2029')
                    label.Append("\\u").Append(((int)character).ToString("x4",CultureInfo.InvariantCulture));
                else label.Append(character);
            }
            return label.ToString();
        }
        static void CleanPatchArtifact(string root,PatchFile file,string token,string suffix,string expected){
            try{RemoveCodingArtifact(CodingPublicationArtifact(root,file.Relative,token,suffix),expected,PatchResultLimit);}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
        static void RestoreProjectPatch(string root,PatchFile file){
            string backup=CodingPublicationArtifact(root,file.Relative,file.Token,"recovery");
            string staged=CodingPublicationArtifact(root,file.Relative,file.Token,"tmp");
            if(!file.Published){
                if(!file.Prepared||File.Exists(staged))return;
                if(CodingArtifactHash(backup,PatchResultLimit)!=file.Expected){
                    if(CodingFingerprint(CodingFileBytes(root,file.Relative,PatchResultLimit))!=file.Produced)return;
                    throw new IOException("无法确认批量替换的原文件。"+file.Relative);
                }
            }
            string token=Guid.NewGuid().ToString("N");
            PublishCodingFile(root,new CodingChange{Path=file.Relative,Expected=file.Produced,Replacement=file.Original},
                token,()=>{},()=>{},PatchResultLimit,backup);
            CleanPatchArtifact(root,file,token,"recovery",file.Produced);
        }
        static void RollBackProjectPatch(string root,List<PatchFile> attempted,HashSet<PatchFile> retained,Exception error){
            for(int index=attempted.Count-1;index>=0;index--){
                var file=attempted[index];
                try{RestoreProjectPatch(root,file);}
                catch(IOException){retained.Add(file);}
                catch(UnauthorizedAccessException){retained.Add(file);}
            }
            if(retained.Count!=0)throw new IOException("部分替换无法安全回退，已保留恢复副本，请核对 "+
                String.Join("、",retained.Select(file=>file.Relative))+"。"+error.Message,error);
            if(!(error is OperationCanceledException))
                throw new ProjectPatchRolledBack("批量修改没有留下写入。"+error.Message,error);
        }
        async Task<object> RunProjectPatch(string chat,Grant grant,string operation,Map args,Func<string,string,bool> confirm,
            Func<string,string,Task<bool>> inlineConfirm,Action beforeMutation,Func<string[],Func<object>,object> record){
            string root=grant.Folder;
            if(root==null)throw new IOException("请先选择项目目录。");
            string rootIdentity=CodingRootIdentity(root);
            var files=BuildProjectPatch(root,Sandbox(chat),ManagedTaskFolder(grant),args);
            string previewId=CodingFingerprint(Encoding.UTF8.GetBytes(String.Join("\n",files.Select(file=>
                file.Relative.ToUpperInvariant()+"\n"+file.Expected+file.Produced))));
            if(operation=="previewPatch")return new {previewId,files=files.Select(file=>new {path=file.Relative.Replace('\\','/'),edits=file.Excerpts}).ToArray()};
            object supplied;
            if(args.TryGetValue("previewId",out supplied)&&!String.Equals(supplied as string,previewId,StringComparison.Ordinal))
                throw new IOException("项目内容或替换已变化，请重新预检批量修改。");
            const string title="批量修改文件";
            string summary=ProjectPatchSummary(root,files);
            bool allowed=inlineConfirm==null?confirm(title,summary):await inlineConfirm(title,summary);
            if(!allowed)throw new OperationCanceledException("用户取消了批量修改。");

            var locks=new List<DirectoryLocks>();
            var attempted=new List<PatchFile>();
            var retained=new HashSet<PatchFile>();
            bool rollbackAttempted=false;
            try{
                if(!grant.CodingChild&&For(chat).Version!=grant.Version)throw new IOException("文件访问范围已变化，请重试。");
                locks.Add(new DirectoryLocks(root));
                if(CodingRootIdentity(root)!=rootIdentity)throw new IOException("项目目录在等待确认时已变化，请重试。");
                foreach(string parent in files.Select(file=>Path.GetDirectoryName(file.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
                    locks.Add(new DirectoryLocks(parent));
                foreach(var file in files){
                    if(!UnchangedFile(file.Path,file.Identity)||CodingFingerprint(CodingFileBytes(root,file.Relative,PatchResultLimit))!=file.Expected)
                        throw new IOException("文件在等待确认期间已变化。"+file.Relative);
                    using(var writable=OpenChecked(file.Path,false,true,true,true)){
                        if((File.GetAttributes(file.Path)&FileAttributes.ReadOnly)!=0)
                            throw new IOException("文件为只读。"+file.Relative);
                    }
                }
                Func<object> publish=()=>{
                    try{
                        foreach(var file in files){
                            if(beforeMutation!=null)beforeMutation();
                            attempted.Add(file);
                            PublishCodingFile(root,new CodingChange{Path=file.Relative,Expected=file.Expected,Replacement=file.Replacement},
                                file.Token,()=>{
                                    if(!UnchangedFile(file.Path,file.Identity))throw new IOException("正在应用的文件已变化。"+file.Relative);
                                    file.Prepared=true;
                                },()=>{file.Published=true;},PatchResultLimit);
                        }
                        foreach(var file in files)
                            if(CodingFingerprint(CodingFileBytes(root,file.Relative,PatchResultLimit))!=file.Produced)
                                throw new IOException("批量写入时文件发生变化。"+file.Relative);
                    }catch(Exception error){
                        rollbackAttempted=true;
                        if(attempted.Count!=0)RollBackProjectPatch(root,attempted,retained,error);
                        throw;
                    }
                    var receipt=new {applied=true,files=files.Select(file=>Receipt(file.Path,"modified")).ToArray()};
                    if(record==null)return receipt;
                    return new RecordedMutation{Receipt=receipt,Batch=files.ToDictionary(file=>file.Path,
                        file=>new RecordedMutation{Written=file.Replacement,Replaced=file.Original},StringComparer.OrdinalIgnoreCase)};
                };
                return record==null?publish():record(files.Select(file=>file.Path).ToArray(),publish);
            }catch(Exception error){
                if(!rollbackAttempted&&attempted.Count!=0)RollBackProjectPatch(root,attempted,retained,error);
                throw;
            }finally{
                foreach(var file in attempted.Where(file=>!retained.Contains(file))){
                    CleanPatchArtifact(root,file,file.Token,"tmp",file.Produced);
                    CleanPatchArtifact(root,file,file.Token,"recovery",file.Expected);
                }
                foreach(var held in locks)held.Dispose();
            }
        }
    }
}
