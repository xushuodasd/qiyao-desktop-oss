using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        sealed class ActiveCoding : IDisposable{
            internal CodingWork.Session Run;
            internal string Request,Version,OnlyJob;
            internal readonly CancellationTokenSource Stop=new CancellationTokenSource();
            public void Dispose(){Stop.Dispose();}
        }
        readonly Dictionary<string,ActiveCoding> activeCoding=new Dictionary<string,ActiveCoding>();
        readonly HashSet<string> openingCoding=new HashSet<string>();
        readonly HashSet<string> codingPublishing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly CodingWork codingWork;

        void CancelCoding(string request){
            foreach(var owner in activeCoding.Values.ToArray()){
                if(request!=null&&owner.Request!=request)continue;
                owner.Stop.Cancel();
                if(request==null)owner.Dispose();
            }
            if(request==null)activeCoding.Clear();
        }
        ActiveCoding CodingOwner(Map args){
            ActiveCoding owner;
            if(!activeCoding.TryGetValue(Field(args,"run"),out owner)||owner.Run.Chat!=Field(args,"chat")||owner.Request!=Field(args,"requestId"))
                throw new IOException("此子任务已停止或不属于当前请求。");
            return owner;
        }
        async Task<object> OpenCoding(Map args,bool resume){
            string chat=Field(args,"chat");
            if(activeCoding.Values.Any(owner=>owner.Run.Chat==chat)||!openingCoding.Add(chat))
                throw new IOException("这个对话仍有子任务正在运行。");
            try{return resume?await CodingResume(args):await CodingStart(args);}
            finally{openingCoding.Remove(chat);}
        }
        async Task<object> CodingStart(Map args){
            string chat=Field(args,"chat"),version=Field(args,"version"),request=Bounded(Field(args,"requestId"),128);
            if(version.Length==0||request.Length==0)throw new IOException("缺少当前对话的工作目录授权。");
            var jobs=CodingWork.Parse(Field(args,"jobs"));
            string root=local.CurrentFolder(chat,version);
            var binding=SavedTask(chat);
            if(!local.HasTaskGrant(chat)||binding==null||!String.IsNullOrEmpty(binding.Commit)||!SameFolder(root,binding.Root))
                throw new IOException("请先选择 Git 项目并创建独立编程任务，再分派子任务。");
            using(var stop=new CancellationTokenSource()){
                if(commands.ContainsKey(request)||activeCoding.Values.Any(owner=>owner.Request==request))
                    throw new IOException("请求已在执行。");
                commands.Add(request,stop);
                try{
                    var run=await Task.Run(()=>CodingTaskGit.InRegisteredTask(root,binding.Identity,stop.Token,()=>{
                        local.CurrentFolder(chat,version);
                        string head=CodingGit.Head(root,stop.Token);
                        return codingWork.Create(chat,root,head,jobs,stop.Token);
                    }),stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    local.CurrentFolder(chat,version);
                    activeCoding.Add(run.Id,new ActiveCoding{Run=run,Request=request,Version=version});
                    return new {id=run.Id,jobs=run.Jobs.Select(job=>new{id=job.Id,label=job.Label,prompt=job.Prompt,paths=job.Paths}).ToArray()};
                }finally{commands.Remove(request);}
            }
        }
        async Task<object> CodingResume(Map args){
            string chat=Field(args,"chat"),version=Field(args,"version"),request=Bounded(Field(args,"requestId"),128);
            if(version.Length==0||request.Length==0||!local.HasTaskGrant(chat))
                throw new IOException("请先恢复对应的独立编程任务。");
            string root=local.CurrentFolder(chat,version);
            var binding=SavedTask(chat);
            var run=codingWork.Load(chat,Field(args,"run"));
            var job=CodingWork.JobOf(run,Field(args,"job"));
            if(binding==null||!SameFolder(root,binding.Root)||!SameFolder(root,run.Root))
                throw new IOException("此批次属于另一个工作目录，请使用原任务工作树。");
            if(commands.ContainsKey(request)||activeCoding.Values.Any(owner=>owner.Request==request))
                throw new IOException("请求已在执行。");
            string key=LocalOperations.CodingRootIdentity(root);
            if(!codingPublishing.Add(key))throw new IOException("此项目正在处理另一批改动，请稍后继续。");
            using(var stop=new CancellationTokenSource()){
                commands.Add(request,stop);
                try{
                    string checkpoint=await Task.Run(()=>CodingTaskGit.InRegisteredTask(root,binding.Identity,stop.Token,
                        ()=>codingWork.Resume(run,job,root,stop.Token)),stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    local.CurrentFolder(chat,version);
                    activeCoding.Add(run.Id,new ActiveCoding{Run=run,Request=request,Version=version,OnlyJob=job.Id});
                    return new {id=run.Id,job=new{id=job.Id,label=job.Label,prompt=job.Prompt,paths=job.Paths},checkpoint};
                }finally{commands.Remove(request);codingPublishing.Remove(key);}
            }
        }
        async Task<object> CodingCommand(Map args,CoreWebView2 core,ActiveCoding owner,CodingWork.Job job,Action beforeDispatch){
            string command=Bounded(Field(args,"command"),4096);
            if(String.IsNullOrWhiteSpace(command)||Regex.IsMatch(command,@"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f\u202a-\u202e\u2066-\u2069]"))
                throw new IOException("命令为空或含有无法显示的字符。");
            string folder=codingWork.CommandFolder(owner.Run,job);
            local.CommandFolder(owner.Run.Chat,owner.Version);
            using(var directory=new LocalOperations.DirectoryLocks(folder))
            using(var stop=CancellationTokenSource.CreateLinkedTokenSource(owner.Stop.Token)){
                string body=job.Label+"\n"+folder+"\n\nPowerShell\n"+command+
                    "\n\n"+ProjectCommand.HostExecutionDisclosure+"输出会返回当前模型。";
                bool accepted=await RequestFileApproval(core,owner.Run.Chat,owner.Request,"运行子任务检查？",body,"确认运行",
                    hostExecution:true);
                if(!accepted)return new {denied=true};
                stop.Token.ThrowIfCancellationRequested();
                local.CommandFolder(owner.Run.Chat,owner.Version);
                beforeDispatch();
                var output=await Task.Run(()=>ProjectCommand.Run(folder,command,stop.Token));
                var code=(int)output.GetType().GetProperty("exitCode").GetValue(output,null);
                codingWork.RecordCheck(owner.Run,job,code);
                return output;
            }
        }
        async Task<object> CodingAction(string method,Map args,CoreWebView2 core){
            if(method=="coding.start"||method=="coding.resume")return await OpenCoding(args,method=="coding.resume");
            string chat=Field(args,"chat"),runId=Field(args,"run"),jobId=Field(args,"job"),path=Field(args,"path");
            if(method=="coding.review"){
                var run=codingWork.Load(chat,runId);
                string key=LocalOperations.CodingRootIdentity(run.Root);
                if(!codingPublishing.Add(key))throw new IOException("此项目正在处理另一批改动，请稍后重新打开。");
                bool active=activeCoding.ContainsKey(runId);
                try{return await Task.Run(()=>codingWork.Review(run,jobId,path,active));}
                finally{codingPublishing.Remove(key);}
            }
            if(method=="coding.apply"||method=="coding.undo"){
                if(activeCoding.ContainsKey(runId))throw new IOException("请等待子任务结束后再应用改动。");
                var run=codingWork.Load(chat,runId);
                string key=LocalOperations.CodingRootIdentity(run.Root);
                if(!codingPublishing.Add(key))throw new IOException("此项目正在处理另一批改动。");
                string request=Bounded(Field(args,"requestId"),128);
                bool started=false;
                using(var stop=new CancellationTokenSource()){
                    bool registered=false;
                    try{
                        bool undo=method=="coding.undo";
                        bool inChat=!undo&&Field(args,"approval")=="chat";
                        if(inChat&&request.Length==0)throw new InvalidDataException("缺少当前对话的请求编号。");
                        if(request.Length>0){
                            if(commands.ContainsKey(request))throw new IOException("当前请求已有本机操作正在执行。");
                            commands.Add(request,stop);
                            registered=true;
                        }
                        string version=Field(args,"version");
                        if(!local.HasTaskGrant(chat))throw new IOException("请先恢复对应的独立编程任务。旧批次可审查差异，请在任务工作树中重新应用所需改动。");
                        if(version.Length==0||!String.Equals(local.CurrentFolder(chat,version),run.Root,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("此批次属于另一个工作目录。请返回原任务；旧版直接针对主目录的批次可审查差异，在新任务中重新实施。");
                        var selected=await Task.Run(()=>codingWork.Select(run,jobId,path,undo),stop.Token);
                        stop.Token.ThrowIfCancellationRequested();
                        string summary=null;
                        object presentation=null;
                        if(inChat){
                            var paths=selected.Changes.Select(change=>change.Path).ToArray();
                            bool moreFiles;
                            string scope=CodingApprovalFileList(paths,out moreFiles);
                            summary="将已完成子任务的改动应用到当前编程任务工作树，涉及 "+scope+"。";
                            var task=SavedTask(chat);
                            var files=ApprovalDetailFiles(paths,moreFiles);
                            presentation=new {kind="apply",project=ApprovalProjectName(task==null?null:task.Project??task.Main),files,
                                reviewForFullList=moreFiles&&files==null};
                        }
                        if(!await RequestFileApproval(core,chat,registered?request:"coding-review-"+run.Id,
                            undo?"回退这些子任务改动？":"应用这些子任务改动？",selected.Description,undo?"确认回退":"确认应用",
                            actionSummary:summary,presentation:presentation))
                            return new {denied=true};
                        stop.Token.ThrowIfCancellationRequested();
                        local.CurrentFolder(chat,version);
                        var current=await Task.Run(()=>codingWork.Select(run,jobId,path,undo),stop.Token);
                        if(current.Signature!=selected.Signature)throw new IOException("待确认的变更已变化。");
                        local.CurrentFolder(chat,version);
                        stop.Token.ThrowIfCancellationRequested();
                        started=true;
                        await Task.Run(()=>codingWork.Publish(run,current,undo),stop.Token);
                        return new {applied=current.Changes.Length};
                    }catch(OperationCanceledException){
                        if(started)throw;
                        return new {denied=true};
                    }catch(Exception error){
                        if(request.Length==0||started||!(error is IOException||error is ArgumentException||
                            error is UnauthorizedAccessException||error is InvalidOperationException))throw;
                        return new {notExecuted=true,error=error.Message};
                    }finally{
                        if(registered)commands.Remove(request);
                        codingPublishing.Remove(key);
                    }
                }
            }
            var owner=CodingOwner(args);
            if(method=="coding.close"){
                activeCoding.Remove(owner.Run.Id);
                owner.Stop.Cancel();
                owner.Dispose();
                return true;
            }
            var job=CodingWork.JobOf(owner.Run,jobId);
            if(owner.OnlyJob!=null&&owner.OnlyJob!=job.Id)throw new IOException("此请求只允许继续所选子任务。");
            if(method=="coding.finish"){
                return codingWork.Finish(owner.Run,job,Field(args,"status"),Field(args,"report"));
            }
            string operation=Field(args,"operation");
            bool mayMutate=method=="coding.check"||(method=="coding.file"&&(operation=="write"||operation=="edit"));
            bool dispatched=false;
            try{
                owner.Stop.Token.ThrowIfCancellationRequested();
                local.CurrentFolder(owner.Run.Chat,owner.Version);
                if(method=="coding.checkpoint"){
                    object rawCount;
                    args.TryGetValue("reusedReceiptCount",out rawCount);
                    if(rawCount!=null&&!(rawCount is int))throw new IOException("子任务检查回执复用次数无效。");
                    codingWork.SaveCheckpoint(owner.Run,job,Field(args,"checkpoint"),(int?)rawCount);
                    return true;
                }
                if(method=="coding.check")return await CodingCommand(args,core,owner,job,()=>dispatched=true);
                if(method!="coding.file")throw new IOException("不支持该子任务操作。");
                object parameters;
                var input=args.TryGetValue("parameters",out parameters)?parameters as Map:null;
                if(input==null)throw new IOException("缺少子任务文件参数。");
                if(operation=="searchText"||operation=="readLines")
                    return await Task.Run(()=>codingWork.FileOperation(owner.Run,job,operation,input),owner.Stop.Token);
                return codingWork.FileOperation(owner.Run,job,operation,input,()=>dispatched=true);
            }catch(Exception error){
                if(!mayMutate||dispatched||!(error is IOException||error is UnauthorizedAccessException||
                    error is ArgumentException||error is InvalidOperationException||error is OperationCanceledException))throw;
                return new {notExecuted=true,error=error.Message};
            }
        }
    }
}
