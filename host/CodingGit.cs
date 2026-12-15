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
    internal static class CodingGit
    {
        internal static IEnumerable<string> WithoutHooks(){
            yield return "-c";
            yield return "core.hooksPath=NUL";
            // Newer Git also allows hooks defined as commands in configuration.
            foreach(string name in new[]{"reference-transaction","post-index-change","post-checkout","pre-auto-gc",
                "pre-commit","pre-merge-commit","prepare-commit-msg","commit-msg","post-commit","post-merge","post-rewrite"}){
                yield return "-c";
                yield return "hook."+name+".enabled=false";
            }
        }
        internal static string Executable(){
            var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs")};
            string git=roots.Select(root=>Path.Combine(root,@"Git\cmd\git.exe")).FirstOrDefault(File.Exists);
            if(git==null)throw new IOException("未找到 Git for Windows。");
            return git;
        }
        internal static string Quote(string value){
            return "\""+Regex.Replace(value,@"(\\*)(""|$)",m=>m.Groups[1].Value+m.Groups[1].Value+(m.Groups[2].Length==0?"":"\\\""))+"\"";
        }
        static async Task<string> Capture(StreamReader reader){
            var result=new StringBuilder();var buffer=new char[4096];int count;
            while((count=await reader.ReadAsync(buffer,0,buffer.Length).ConfigureAwait(false))!=0)
                if(result.Length<128000)result.Append(buffer,0,Math.Min(count,128000-result.Length));
            return result.ToString();
        }
        static string Run(string root,CancellationToken stop,bool configQuery,params string[] args){
            return Run(root,stop,configQuery,null,args);
        }
        static string Run(string root,CancellationToken stop,bool configQuery,Dictionary<string,string> environment,params string[] args){
            stop.ThrowIfCancellationRequested();
            var prefix=new[]{"--no-pager","--literal-pathspecs","-c","core.fsmonitor=false",
                "-c","core.symlinks=false","-c","submodule.recurse=false","-c","core.quotePath=false","-c","maintenance.auto=false","-c","gc.auto=0"};
            var info=new ProcessStartInfo(Executable(),String.Join(" ",prefix.Concat(WithoutHooks()).Concat(args).Select(Quote))){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            foreach(string key in info.EnvironmentVariables.Keys.Cast<string>().Where(key=>key.StartsWith("GIT_",StringComparison.OrdinalIgnoreCase)).ToArray())
                info.EnvironmentVariables.Remove(key);
            info.EnvironmentVariables["GIT_CONFIG_NOSYSTEM"]="1";
            info.EnvironmentVariables["GIT_CONFIG_GLOBAL"]="NUL";
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"]="0";
            info.EnvironmentVariables["GIT_NO_LAZY_FETCH"]="1";
            if(environment!=null)foreach(var variable in environment)info.EnvironmentVariables[variable.Key]=variable.Value;
            using(var job=ProjectCommand.CreateProcessJob())
            using(var process=new Process{StartInfo=info}){
                process.Start();
                if(!process.HasExited)ProjectCommand.AssignToJob(job,process);
                var output=Capture(process.StandardOutput);var error=Capture(process.StandardError);
                var timer=Stopwatch.StartNew();
                while(!process.WaitForExit(100)){
                    stop.ThrowIfCancellationRequested();
                    if(timer.ElapsedMilliseconds>30000)throw new IOException("Git 工作树操作超时。");
                }
                var text=output.GetAwaiter().GetResult();var problem=error.GetAwaiter().GetResult();
                if(process.ExitCode!=0&&!(configQuery&&process.ExitCode==1))
                    throw new IOException(String.IsNullOrWhiteSpace(problem)?"Git 操作失败。":problem.Trim());
                if(text.Length>=128000)throw new IOException("Git 返回数据过多。");
                return text;
            }
        }
        static bool SamePath(string first,string second){return String.Equals(Path.GetFullPath(first),Path.GetFullPath(second),StringComparison.OrdinalIgnoreCase);}
        internal static string Head(string root,CancellationToken stop){
            using(var guard=new LocalOperations.DirectoryLocks(root)){
                string marker=Path.Combine(root,".git");
                var attributes=File.GetAttributes(marker);
                if((attributes&(FileAttributes.ReparsePoint|FileAttributes.System))!=0)
                    throw new IOException("项目 Git 元数据包含链接。");
                if(!SamePath(root,Run(root,stop,false,"rev-parse","--show-toplevel").Trim()))
                    throw new IOException("请选择 Git 项目的根目录。");
                string git=Path.GetFullPath(Run(root,stop,false,"rev-parse","--absolute-git-dir").Trim());
                string common=Path.GetFullPath(Run(root,stop,false,"rev-parse","--path-format=absolute","--git-common-dir").Trim());
                using(var gitGuard=new LocalOperations.DirectoryLocks(git))
                using(var commonGuard=new LocalOperations.DirectoryLocks(common)){
                    if((attributes&FileAttributes.Directory)!=0){
                        if(!SamePath(marker,git)||!SamePath(marker,common))throw new IOException("Git 元数据超出项目目录。");
                    }else{
                        var project=Path.GetDirectoryName(common);
                        string registered=new UTF8Encoding(false,true).GetString(LocalOperations.CodingFileBytes(git,"gitdir")).Trim();
                        if(!SamePath(Path.GetDirectoryName(git),Path.Combine(common,"worktrees"))||
                           !String.Equals(".git",Path.GetFileName(common),StringComparison.OrdinalIgnoreCase)||
                           !SamePath(marker,registered)||!SamePath(project,Run(project,stop,false,"rev-parse","--show-toplevel").Trim()))
                            throw new IOException("Git 工作树登记不匹配。");
                    }
                }
                return Run(root,stop,false,"rev-parse","--verify","HEAD^{commit}").Trim();
            }
        }
        internal static bool MatchesDetachedChild(string task,string child,string head,CancellationToken stop){
            const string Common="--git-common-dir";
            return Head(child,stop)==head&&String.IsNullOrWhiteSpace(Run(child,stop,false,"branch","--show-current"))&&
                SamePath(Run(task,stop,false,"rev-parse","--path-format=absolute",Common).Trim(),
                    Run(child,stop,false,"rev-parse","--path-format=absolute",Common).Trim());
        }
        internal static void AddWorktree(string root,string destination,string head,bool fromTask,CancellationToken stop){
            string parent=Path.GetDirectoryName(destination);
            using(var ancestor=new LocalOperations.DirectoryLocks(Path.GetDirectoryName(parent))){
                Directory.CreateDirectory(parent);
                using(var group=new LocalOperations.DirectoryLocks(parent)){
                    if(Directory.Exists(destination)||File.Exists(destination))throw new IOException("子任务工作树位置已存在。");
                    bool registered=false;
                    try{
                        Run(root,stop,false,"-c","worktree.useRelativePaths=false","worktree","add","--no-checkout","--detach","--",destination,head);
                        registered=true;
                        if(!MatchesDetachedChild(root,destination,head,stop))
                            throw new IOException("子任务工作树登记不匹配。");
                        using(var child=new LocalOperations.DirectoryLocks(destination))
                            CheckoutWorktree(destination,head,fromTask?root:null,stop);
                    }catch{
                        if(Directory.Exists(destination)&&(File.GetAttributes(destination)&FileAttributes.ReparsePoint)==0){
                            if(registered||File.Exists(Path.Combine(destination,".git"))&&MatchesDetachedChild(root,destination,head,CancellationToken.None))
                                Run(root,CancellationToken.None,false,"worktree","remove","--force","--",destination);
                            else if(!Directory.EnumerateFileSystemEntries(destination).Any())Directory.Delete(destination);
                        }
                        throw;
                    }
                }
            }
        }
        internal static void RemovePreparedChild(string root,string destination,string head){
            using(var group=new LocalOperations.DirectoryLocks(Path.GetDirectoryName(destination))){
                if(!MatchesDetachedChild(root,destination,head,CancellationToken.None))
                    throw new IOException("无法清理未完成的子任务，工作树登记已变化。");
                Run(root,CancellationToken.None,false,"worktree","remove","--force","--",destination);
            }
        }
        static void CheckRequiredFilters(string destination,CancellationToken stop){
            // gitdir and onbranch includes must be resolved against the registered child.
            string configured=Run(destination,stop,true,"config","--includes","--name-only","--null","--get-regexp",@"^filter\..*\.required$");
            foreach(string key in configured.Split('\0').Where(name=>name.Length!=0).Distinct(StringComparer.Ordinal)){
                if(Run(destination,stop,true,"config","--includes","--type=bool","--get",key).Trim()=="true")
                    throw new IOException("工作树要求外部 Git 过滤器（"+key+"），无法在准备阶段检出。");
            }
        }
        internal static void CheckoutWorktree(string destination,string head,string lineEndingSource,CancellationToken stop){
            CheckRequiredFilters(destination,stop);
            string admin=Path.GetFullPath(Run(destination,stop,false,"rev-parse","--absolute-git-dir").Trim());
            string common=Path.GetFullPath(Run(destination,stop,false,"rev-parse","--path-format=absolute","--git-common-dir").Trim());
            string attributes=Run(destination,stop,true,"config","--includes","--path","--get","core.attributesFile").TrimEnd('\r','\n');
            var settings=new List<string>();
            if(lineEndingSource!=null)settings.AddRange(CodingTaskGit.CheckoutLineEndings(lineEndingSource,stop));
            else foreach(string key in new[]{"core.autocrlf","core.eol"}){
                string value=Run(destination,stop,true,"config","--includes","--get",key).TrimEnd('\r','\n');
                if(value.Length!=0){settings.Add("-c");settings.Add(key+"="+value);}
            }
            if(attributes.Length!=0){settings.Add("-c");settings.Add("core.attributesFile="+attributes);}
            settings.AddRange(new[]{"--work-tree",destination,"read-tree","--reset","-u","--no-sparse-checkout","--no-recurse-submodules",head});

            // Use the child's index and the project's objects. A separate config keeps the
            // checkout independent of includes that change after the read-only inspection.
            // Keep the temporary config outside the deeply nested worktree admin directory.
            string isolated=Path.Combine(common,"qiyao-checkout-"+Guid.NewGuid().ToString("N"));
            string refs=Path.Combine(isolated,"refs"),info=Path.Combine(isolated,"info");
            string config=Path.Combine(isolated,"config"),copy=Path.Combine(info,"attributes");
            string repoAttributes=Path.Combine(common,"info","attributes");
            using(var repository=new LocalOperations.DirectoryLocks(common))
            using(var directory=new LocalOperations.DirectoryLocks(admin)){
                Directory.CreateDirectory(refs);
                Directory.CreateDirectory(info);
                try{
                    File.WriteAllText(config,head.Length==64?"[core]\nrepositoryFormatVersion=1\n[extensions]\nobjectFormat=sha256\n":
                        "[core]\nrepositoryFormatVersion=0\n",new UTF8Encoding(false));
                    if(File.Exists(repoAttributes))File.WriteAllBytes(copy,LocalOperations.ReadOrdinaryBytes(repoAttributes,512*1024));
                    Run(destination,stop,false,new Dictionary<string,string>{
                        {"GIT_DIR",admin},{"GIT_COMMON_DIR",isolated},{"GIT_OBJECT_DIRECTORY",Path.Combine(common,"objects")}
                    },settings.ToArray());
                }finally{
                    File.Delete(copy);
                    File.Delete(config);
                    Directory.Delete(info);
                    Directory.Delete(refs);
                    Directory.Delete(isolated);
                }
            }
        }
    }
}
