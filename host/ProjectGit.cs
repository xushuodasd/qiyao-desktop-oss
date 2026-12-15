using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Qiyao
{
    internal static class ProjectGit
    {
        sealed class Output{
            internal int Code;
            internal string Text,Error;
            internal string Require(){
                if(Code!=0)throw new IOException(String.IsNullOrWhiteSpace(Error)?"Git 操作失败。":Error.Trim());
                return Text;
            }
        }
        internal sealed class FileState{
            public string path {get;set;}
            public string previous {get;set;}
            public string index {get;set;}
            public string worktree {get;set;}
            internal string ReviewStamp;
        }
        internal sealed class CommitReview{
            internal string Head,Index,Reference,Branch;
            internal string[] Files;
        }
        sealed class Metadata{
            internal string GitDir,CommonDir;
        }
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        sealed class Checkout{
            public string path {get;set;}
            public string branch {get;set;}
            public string head {get;set;}
        }
        static string GitExe(){
            return new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Git\cmd\git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),@"Git\cmd\git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Programs\Git\cmd\git.exe")}
                .FirstOrDefault(File.Exists);
        }
        static string Quoted(string value){
            return "\""+Regex.Replace(value,@"(\\*)(""|$)",
                match=>match.Groups[1].Value+match.Groups[1].Value+(match.Groups[2].Length==0?"":"\\\""))+"\"";
        }
        static async Task<string> Capture(StreamReader reader,int limit){
            var text=new StringBuilder();var buffer=new char[4096];int n;
            while((n=await reader.ReadAsync(buffer,0,buffer.Length).ConfigureAwait(false))>0){
                int count=Math.Min(n,limit-text.Length);
                if(count>0)text.Append(buffer,0,count);
            }
            return text.Length==limit?text.ToString()+"\u0001":text.ToString();
        }
        static Output Execute(string root,params string[] args){return ExecuteWith(root,null,false,args);}
        static Output ExecuteWith(string root,string index,bool global,params string[] args){
            var exe=GitExe();if(exe==null)throw new IOException("未找到 Git for Windows。");
            var overrides=new List<string>();
            bool workingDiff=args[0]=="diff"&&!args.TakeWhile(arg=>arg!="--").Contains("--cached");
            // Keep checkout normalization without enabling system or global helpers.
            if(args[0]=="status"||args[0]=="add"||workingDiff)
                overrides.AddRange(CodingTaskGit.CheckoutLineEndings(root,CancellationToken.None));
            var readWithFilters=args[0]=="status"||args[0]=="diff";
            if(readWithFilters){
                var configured=Execute(root,"config","--name-only","--null","--get-regexp",@"^filter\..*\.(clean|process|smudge|required)$");
                if(configured.Code>1)configured.Require();
                foreach(string key in configured.Text.Split('\0').Where(x=>x.Length>0)){
                    if(!Regex.IsMatch(key,@"\Afilter\.[-.a-zA-Z0-9_]{1,100}\.(clean|process|smudge|required)\z"))
                        throw new IOException("项目的 Git 过滤器无法在只读模式下安全读取。");
                    overrides.Add("-c");overrides.Add(key+(key.EndsWith(".required",StringComparison.Ordinal)?"=false":"="));
                }
            }
            var prefix=new[]{"--no-pager","--literal-pathspecs","-c","core.fsmonitor=false","-c","submodule.recurse=false",
                "-c","core.quotePath=false","-c","color.ui=false","-c","commit.gpgSign=false"};
            var info=new ProcessStartInfo(exe,String.Join(" ",prefix.Concat(CodingGit.WithoutHooks()).Concat(overrides).Concat(args).Select(Quoted))){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            foreach(string key in info.EnvironmentVariables.Keys.Cast<string>().Where(k=>k.StartsWith("GIT_",StringComparison.OrdinalIgnoreCase)).ToArray())
                info.EnvironmentVariables.Remove(key);
            info.EnvironmentVariables["GIT_CONFIG_NOSYSTEM"]="1";
            if(!global)info.EnvironmentVariables["GIT_CONFIG_GLOBAL"]="NUL";
            if(index!=null)info.EnvironmentVariables["GIT_INDEX_FILE"]=index;
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"]="0";
            info.EnvironmentVariables["GIT_NO_LAZY_FETCH"]="1";
            info.EnvironmentVariables["GIT_OPTIONAL_LOCKS"]="0";
            using(var process=new Process{StartInfo=info}){
                process.Start();
                var text=Capture(process.StandardOutput,2*1024*1024);
                var error=Capture(process.StandardError,10000);
                if(!process.WaitForExit(20000)){
                    process.Kill();throw new IOException("Git 操作超时。");
                }
                Task.WaitAll(text,error);
                if(text.Result.EndsWith("\u0001",StringComparison.Ordinal))throw new IOException("Git 输出超出可显示范围。");
                return new Output{Code=process.ExitCode,Text=text.Result,Error=error.Result};
            }
        }
        static string Root(string folder){
            if(GitExe()==null)return null;
            var reply=Execute(folder,"rev-parse","--show-toplevel");
            return reply.Code==0?FullPath(folder,reply.Text):null;
        }
        static string FullPath(string directory,string value){
            return Path.GetFullPath(Path.Combine(directory,value.Trim().Replace('/','\\'))).TrimEnd('\\');
        }
        static string Marker(string path){
            return new UTF8Encoding(false,true).GetString(LocalOperations.ReadOrdinaryBytes(path,8192)).Trim();
        }
        static Metadata RequireMetadata(string root){
            string marker=Path.Combine(root,".git");
            using(var rootGuard=new LocalOperations.DirectoryLocks(root)){
                var attributes=File.GetAttributes(marker);
                if((attributes&(FileAttributes.ReparsePoint|FileAttributes.System))!=0)
                    throw new IOException("Git 元数据目录包含链接或系统文件。");
                var git=FullPath(root,Execute(root,"rev-parse","--absolute-git-dir").Require());
                var common=FullPath(root,Execute(root,"rev-parse","--path-format=absolute","--git-common-dir").Require());
                using(var gitGuard=new LocalOperations.DirectoryLocks(git))
                using(var commonGuard=new LocalOperations.DirectoryLocks(common)){
                    if((attributes&FileAttributes.Directory)!=0){
                        if(!Paths.Equals(git,marker)||!Paths.Equals(common,marker))
                            throw new IOException("Git 元数据超出当前目录。");
                    }else{
                        string pointer=Marker(marker);
                        string home=Path.GetDirectoryName(common);
                        bool valid=pointer.StartsWith("gitdir: ",StringComparison.Ordinal)&&
                            Paths.Equals(FullPath(root,pointer.Substring(8)),git)&&
                            Paths.Equals(Path.GetFileName(common),".git")&&
                            Paths.Equals(Path.GetDirectoryName(git),Path.Combine(common,"worktrees"))&&
                            Paths.Equals(FullPath(git,Marker(Path.Combine(git,"gitdir"))),marker)&&
                            Paths.Equals(FullPath(git,Marker(Path.Combine(git,"commondir"))),common)&&
                            Paths.Equals(Root(home),home);
                        if(!valid)throw new IOException("Git 工作树的登记位置与当前目录不一致。");
                        var trees=Checkouts(home);
                        if(trees.Count==0||!Paths.Equals(trees[0].path,home)||!trees.Any(tree=>Paths.Equals(tree.path,root)))
                            throw new IOException("当前目录不属于已登记的 Git 工作树。");
                    }
                }
                return new Metadata{GitDir=git,CommonDir=common};
            }
        }
        static string RequireRoot(string folder){
            var repo=Root(folder);
            if(!Paths.Equals(repo,folder))
                throw new IOException("请先选择 Git 仓库的根目录。");
            RequireMetadata(repo);
            return repo;
        }
        internal static List<FileState> FileStates(string folder,bool includeSubmodules=false){
            var files=new List<FileState>();
            var rows=Execute(folder,"status","--porcelain=v1","-z","--untracked-files=all",includeSubmodules?"--ignore-submodules=dirty":"--ignore-submodules=all").Require()
                .Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<rows.Length;i++){
                string row=rows[i];
                if(row.Length<4)continue;
                var file=new FileState{path=row.Substring(3),index=row[0].ToString(),worktree=row[1].ToString()};
                if((row[0]=='R'||row[0]=='C'||row[1]=='R'||row[1]=='C')&&i+1<rows.Length)file.previous=rows[++i];
                files.Add(file);
            }
            return files;
        }
        static List<Checkout> Checkouts(string folder){
            var worktrees=new List<Checkout>();
            Checkout current=null;
            foreach(string line in Execute(folder,"worktree","list","--porcelain","-z").Require().Split('\0')){
                if(line.StartsWith("worktree ",StringComparison.Ordinal)){
                    current=new Checkout{path=FullPath(folder,line.Substring(9))};
                    worktrees.Add(current);
                }else if(current!=null&&line.StartsWith("HEAD ",StringComparison.Ordinal))current.head=line.Substring(5);
                else if(current!=null&&line.StartsWith("branch refs/heads/",StringComparison.Ordinal))current.branch=line.Substring(18);
            }
            return worktrees;
        }
        internal static string[] RegisteredWorktrees(string directory){
            return Checkouts(RequireRoot(directory)).Select(tree=>tree.path).ToArray();
        }
        internal static object Status(string directory){
            if(GitExe()==null)return new {available=false,root=directory,error="未找到 Git for Windows。"};
            var repo=Root(directory);
            if(repo==null)return new {available=false,root=directory,error="此工作文件夹不是 Git 仓库。"};
            if(!Paths.Equals(repo,directory))return new {available=false,root=repo,error="请选择 Git 仓库的根目录。"};
            RequireMetadata(repo);
            var branch=Execute(repo,"branch","--show-current").Require().Trim();
            var head=Execute(repo,"rev-parse","--short","HEAD");
            var files=FileStates(repo);
            return new {available=true,root=repo,branch,head=head.Code==0?head.Text.Trim():"",files=files.Take(180),total=files.Count,
                staged=files.Count(file=>file.index!=" "&&file.index!="?"),worktrees=Checkouts(repo)};
        }
        internal static object Diff(string directory,string path,bool staged){
            var repo=RequireRoot(directory);
            var file=FileStates(repo).Find(item=>item.path==path);
            if(file==null)throw new IOException("Git 变更列表已更新，请刷新。");
            LocalOperations.ReviewPath(repo,Path.Combine(repo,path.Replace('/','\\')));
            var args=new List<string>{"diff","--no-ext-diff","--no-textconv","--no-color","--no-renames","--ignore-submodules=dirty"};
            if(staged)args.Add("--cached");
            args.Add("--");args.Add(path);
            if(file.previous!=null){
                LocalOperations.ReviewPath(repo,Path.Combine(repo,file.previous.Replace('/','\\')));
                args.Add(file.previous);
            }
            var diff=Execute(repo,args.ToArray()).Require();
            return new {diff=diff.Length>180000?diff.Substring(0,180000):diff,truncated=diff.Length>180000};
        }
        internal static FileState IndexReview(string directory,string path,bool stage){
            var repo=RequireRoot(directory);
            string full=LocalOperations.ReviewPath(repo,Path.Combine(repo,path.Replace('/','\\')));
            if(stage&&Directory.Exists(full))throw new IOException("此路径已变为目录，请分别暂存文件。");
            LocalOperations.CheckReviewParents(repo,Path.GetDirectoryName(full),false);
            var file=FileStates(repo).Find(item=>item.path==path);
            if(file==null||(stage?file.worktree==" ":file.index==" "||file.index=="?"))
                throw new IOException("文件的 Git 状态已变化，请刷新。");
            file.ReviewStamp=Head(repo)+"\n"+IndexDiff(repo);
            if(stage){
                file.ReviewStamp+="\n"+LocalOperations.CodingFingerprint(LocalOperations.ReviewBytes(repo,full,32*1024*1024));
                if(file.previous!=null){
                    string previous=LocalOperations.ReviewPath(repo,Path.Combine(repo,file.previous.Replace('/','\\')));
                    file.ReviewStamp+="\n"+LocalOperations.CodingFingerprint(LocalOperations.ReviewBytes(repo,previous,32*1024*1024));
                }
            }
            return file;
        }
        internal static void SetStaged(string directory,FileState selection,bool stage){
            var file=IndexReview(directory,selection.path,stage);
            if(file.index!=selection.index||file.worktree!=selection.worktree||file.previous!=selection.previous||file.ReviewStamp!=selection.ReviewStamp)
                throw new IOException("文件的 Git 状态已变化，请重新确认。");
            var paths=new List<string>{file.path};
            if(file.previous!=null){
                LocalOperations.ReviewPath(directory,Path.Combine(directory,file.previous.Replace('/','\\')));
                paths.Add(file.previous);
            }
            var command=stage?new[]{"add","--"}:Head(directory).Length>0?new[]{"restore","--staged","--"}:
                new[]{"rm","--cached","--force","--quiet","--"};
            Execute(directory,command.Concat(paths).ToArray()).Require();
        }
        internal static string CheckoutHead(string root){return Head(RequireRoot(root));}
        static string Head(string root){
            var result=Execute(root,"rev-parse","--verify","HEAD");
            return result.Code==0?result.Text.Trim():"";
        }
        internal static string WorktreeCommit(string folder){
            var commit=Head(RequireRoot(folder));
            if(commit.Length==0)throw new IOException("仓库有首次提交后才能创建工作树。");
            return commit;
        }
        static string HeadReference(string root){
            var result=Execute(root,"symbolic-ref","--quiet","HEAD");
            var reference=result.Code==0?result.Text.Trim():"";
            if(!reference.StartsWith("refs/heads/",StringComparison.Ordinal))
                throw new IOException("请先在 Git 中切换到分支再提交。");
            return reference;
        }
        static string IndexDiff(string root,string index=null){
            return ExecuteWith(root,index,false,"diff","--cached","--raw","-z","--no-abbrev","--no-renames","--no-ext-diff").Require();
        }
        static string[] StagedPaths(string diff){
            var fields=diff.Split('\0');
            if(fields.Length%2!=1||fields.Last().Length!=0)throw new IOException("无法核对 Git 暂存区。");
            var paths=new List<string>();
            for(int i=0;i<fields.Length-1;i+=2){
                var header=fields[i];
                var path=fields[i+1];
                if(header.EndsWith(" U",StringComparison.Ordinal))throw new IOException("解决 Git 冲突后再提交。");
                if(!header.StartsWith(":",StringComparison.Ordinal)||path.Length==0)
                    throw new IOException("无法核对 Git 暂存区。");
                paths.Add(path);
            }
            return paths.ToArray();
        }
        internal static CommitReview ReviewCommit(string directory){
            var repo=RequireRoot(directory);
            string gitDir=RequireMetadata(repo).GitDir;
            if(new[]{"MERGE_HEAD","CHERRY_PICK_HEAD","REVERT_HEAD","rebase-merge","rebase-apply"}.Any(mark=>
                File.Exists(Path.Combine(gitDir,mark))||Directory.Exists(Path.Combine(gitDir,mark))))
                throw new IOException("请先在 Git 中完成当前合并或变基。");
            var reference=HeadReference(repo);
            var head=Head(repo);
            var diff=IndexDiff(repo);
            if(HeadReference(repo)!=reference||Head(repo)!=head)throw new IOException("当前分支已变化，请刷新。");
            var staged=StagedPaths(diff);
            if(staged.Length==0)throw new IOException("请先暂存要提交的文件。");
            return new CommitReview{Head=head,Index=diff,Files=staged,Reference=reference,Branch=reference.Substring("refs/heads/".Length)};
        }
        internal static string Commit(string directory,string message,CommitReview reviewed){
            var root=RequireRoot(directory);
            var latest=ReviewCommit(root);
            if(latest.Head!=reviewed.Head||latest.Index!=reviewed.Index||latest.Reference!=reviewed.Reference)
                throw new IOException("分支或暂存内容已变化，请重新确认。");
            var gitDir=RequireMetadata(root).GitDir;
            string source=FullPath(root,Execute(root,"rev-parse","--path-format=absolute","--git-path","index").Require());
            if(!Paths.Equals(source,Path.Combine(gitDir,"index")))throw new IOException("Git 暂存区超出当前目录。");
            string temp=Path.Combine(Path.GetTempPath(),"qiyao-index-"+Guid.NewGuid().ToString("N"));
            try{
                var index=LocalOperations.ReadOrdinaryBytes(source,32*1024*1024);
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))output.Write(index,0,index.Length);
                if(Head(root)!=reviewed.Head||HeadReference(root)!=reviewed.Reference||IndexDiff(root,temp)!=reviewed.Index)
                    throw new IOException("分支或暂存内容已变化，请重新确认。");
                var nameResult=ExecuteWith(root,null,true,"config","--get","user.name");
                var emailResult=ExecuteWith(root,null,true,"config","--get","user.email");
                string name=nameResult.Code==0?nameResult.Text.Trim():"";
                string email=emailResult.Code==0?emailResult.Text.Trim():"";
                if(name.Length==0)name=GitDefaults.AuthorName;
                if(email.Length==0)email=GitDefaults.AuthorEmail;
                if(name.Length==0||email.Length==0)throw new IOException("请先在 Git 中设置 user.name 和 user.email。");
                string tree=ExecuteWith(root,temp,false,"write-tree").Require().Trim();
                var args=new List<string>{"-c","user.name="+name,"-c","user.email="+email,"commit-tree",tree};
                if(reviewed.Head.Length>0){args.Add("-p");args.Add(reviewed.Head);}
                args.Add("-m");args.Add(message);
                string commit=Execute(root,args.ToArray()).Require().Trim();
                if(HeadReference(root)!=reviewed.Reference)throw new IOException("当前分支已变化，请重新确认。");
                string old=reviewed.Head.Length==0?new string('0',commit.Length):reviewed.Head;
                Execute(root,"update-ref","-m","commit: "+message,reviewed.Reference,commit,old).Require();
                return commit;
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal static string Destination(string directory){
            var repo=RequireRoot(directory);
            if(Execute(repo,"rev-parse","--verify","HEAD").Code!=0)throw new IOException("仓库有首次提交后才能创建工作树。");
            var home=Checkouts(repo).First().path;
            var group=GitDefaults.Group(home);
            return Path.Combine(group,DateTime.Now.ToString("yyyyMMdd-")+Guid.NewGuid().ToString("N").Substring(0,8));
        }
        internal static void AddWorktree(string directory,string target,string expectedHead=null){
            var root=RequireRoot(directory);
            var commit=WorktreeCommit(root);
            if(expectedHead!=null&&commit!=expectedHead)throw new IOException("当前提交已变化，请重新确认创建工作树。");
            var parent=Path.GetDirectoryName(target);
            GitDefaults.EnsureManagedRoot(parent);
            using(var ancestor=new LocalOperations.DirectoryLocks(Path.GetDirectoryName(parent))){
                Directory.CreateDirectory(parent);
                using(var guard=new LocalOperations.DirectoryLocks(parent)){
                    if(Directory.Exists(target)||File.Exists(target))throw new IOException("工作树目标已存在。");
                    Execute(root,"-c","worktree.useRelativePaths=false","worktree","add","-b","qiyao/task-"+Path.GetFileName(target),target,commit).Require();
                }
            }
        }
        internal static string Existing(string directory,string target){
            var root=RequireRoot(directory);
            var path=Checkouts(root).Find(entry=>String.Equals(entry.path,target,StringComparison.OrdinalIgnoreCase));
            if(path==null)throw new IOException("Git 工作树已变化，请刷新后重试。");
            if(!Paths.Equals(RequireMetadata(root).CommonDir,RequireMetadata(path.path).CommonDir))
                throw new IOException("所选目录属于其他 Git 仓库。");
            return path.path;
        }
    }
}
