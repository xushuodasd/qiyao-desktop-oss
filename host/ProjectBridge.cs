using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        readonly ProjectReview project;

        Func<string[],Func<object>,object> ProjectRecorder(Dictionary<string,object> args)
        {
            string task=Field(args,"reviewTask");
            if(task.Length==0)return null;
            string operation=Field(args,"operation");
            if(operation!="write"&&operation!="edit"&&operation!="rename"&&operation!="applyPatch")return null;
            string chat=Field(args,"chat"),version=Field(args,"version");
            var root=local.SelectedProject(chat,version);
            if(root==null)return null;
            return (paths,write)=>{
                local.SelectedProject(chat,version);
                if(Array.Exists(paths,path=>!LocalOperations.Inside(path,root)))
                    return ((LocalOperations.RecordedMutation)write()).Receipt;
                return project.Record(task,chat,root,paths,write,batchWrite:operation=="applyPatch");
            };
        }

        async Task<object> ProjectAction(string method,Dictionary<string,object> args){
            string chat=Field(args,"chat"),version=Field(args,"version"),path=Bounded(Field(args,"path"),250);
            string root=local.CurrentFolder(chat,version),task=Field(args,"task");
            string expectedRoot=Field(args,"expectedRoot");
            if(expectedRoot.Length>0&&!String.Equals(root,expectedRoot,StringComparison.OrdinalIgnoreCase))
                throw new IOException("项目目录已变化，请刷新 Git 面板。");
            if(method=="project.spec")return await ProjectSpec(args,chat,version,task);
            if(method=="project.read"){
                if(local.SelectedProject(chat,version)==null)throw new IOException("请先选择项目目录。");
                string operation=Field(args,"operation");
                if(operation!="list"&&operation!="find"&&operation!="read"&&operation!="rule"&&operation!="searchText"&&operation!="readLines")
                    throw new IOException("项目只读工具仅支持目录、查找和读取。");
                object raw;
                var parameters=args.TryGetValue("parameters",out raw)?raw as Dictionary<string,object>:null;
                if(parameters==null)throw new InvalidDataException("缺少工具参数。");
                string relative=Bounded(Field(parameters,"path"),250).Trim().Replace('/','\\');
                if(relative.Length==0||Path.IsPathRooted(relative))throw new IOException("请输入项目相对路径。");
                if(operation=="rule")return await Task.Run(()=>local.AuthorizedProjectRule(chat,version,root,relative));
                if(relative!=".")LocalOperations.ReviewPath(root,Path.Combine(root,relative));
                parameters["path"]=relative;
                return await Task.Run(()=>local.Run(chat,version,operation,parameters,(title,body)=>false,scopeOnly:true));
            }
            if(method=="project.git")return await Task.Run(()=>ProjectGit.Status(root));
            if(method=="project.gitDiff")return await Task.Run(()=>ProjectGit.Diff(root,path,Field(args,"side")=="staged"));
            if(modalOpen)throw new InvalidOperationException("请先处理当前确认窗口。");
            if(method=="project.gitIndex"){
                bool staged=Field(args,"action")=="stage";
                if(!staged&&Field(args,"action")!="unstage")throw new InvalidDataException("未知的暂存操作。");
                var file=await Task.Run(()=>ProjectGit.IndexReview(root,path,staged));
                var action=staged?"暂存文件":"取消暂存";
                if(!ConfirmProject(action+"？",root+"\n\n"+file.path+
                    (staged?"\n\n暂存此文件的完整当前内容。Git 可能运行仓库配置的过滤器。"+ProjectCommand.HostExecutionDisclosure:
                        "\n\n把该文件的暂存状态恢复到当前提交。"),action,staged))return new {denied=true};
                local.CurrentFolder(chat,version);
                await Task.Run(()=>ProjectGit.SetStaged(root,file,staged));
                return new {done=true};
            }
            if(method=="project.gitCommit"){
                if(local.HasTaskGrant(chat))throw new IOException("请从编程对话运行检查并合入，七曜会使用项目的 Git hooks 创建任务提交。");
                string message=Bounded(Field(args,"message").Trim(),500);
                if(message.Length==0||System.Text.RegularExpressions.Regex.IsMatch(message,@"[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]"))
                    throw new InvalidDataException("请输入可见字符组成的单行提交说明。");
                var reviewed=await Task.Run(()=>ProjectGit.ReviewCommit(root));
                if(!ConfirmProject("创建本地提交？",root+"\n分支 "+reviewed.Branch+"\n\n"+message+"\n\n共 "+reviewed.Files.Length+" 个暂存文件\n"+
                    String.Join("\n",System.Linq.Enumerable.Take(reviewed.Files,16))+(reviewed.Files.Length>16?"\n…":""),"创建提交",false))
                    return new {denied=true};
                local.CurrentFolder(chat,version);
                string commit=await Task.Run(()=>ProjectGit.Commit(root,message,reviewed));
                return new {commit};
            }
            if(method=="project.attach"){
                var selected=SavedProjectSelection(chat);
                string environment=Field(args,"environment");
                return await SelectCodingFolder(chat,path,environment.Length>0?environment:selected==null?"local":selected.Environment,false);
            }
            if(method=="project.revert"){
                var files=await Task.Run(()=>project.RevertPaths(task,chat,root,path));
                if(!ConfirmProject("回退项目变更？",root+"\n\n将工作区文件恢复到本次任务修改前。可在 Git 面板中管理暂存区。\n\n"+
                    String.Join("\n",System.Linq.Enumerable.Take(files,16))+(files.Length>16?"\n…":"")+"\n\n共 "+files.Length+" 个文件","回退",true))
                    return new {denied=true};
                local.CurrentFolder(chat,version);
                return await Task.Run(()=>project.Revert(task,chat,root,path,files));
            }
            string next=Bounded(Field(args,"newChat"),80);
            Guid nextId;
            if(next==chat||!Guid.TryParse(next,out nextId))throw new InvalidDataException("新对话编号无效。");
            if(local.HasTaskGrant(chat)){
                if(path.Length!=0&&!SameFolder(path,SavedTask(chat).Main))
                    throw new IOException("请从原编程对话恢复已有任务，或从 main 创建新任务。");
                if(SavedBinding(next)!=null||local.GrantedFolder(next)!=null)throw new IOException("目标对话已经绑定工作目录。");
                EnterTaskOperation(next,"project.taskPrepare");
                try{
                    var saved=SavedTask(chat);
                    var bound=await BindCodingFolder(next,saved.Project??saved.Main,false);
                    string nextRoot=local.GrantedFolder(next);
                    return nextRoot==null?bound:new {root=nextRoot,chat=next} as object;
                }finally{taskActivity.Leave(next);}
            }
            if(SavedBinding(next)!=null||local.GrantedFolder(next)!=null)throw new IOException("目标对话已经绑定工作目录。");
            EnterTaskOperation(next,"project.taskPrepare");
            try{
                object scope;
                if(path.Length==0)scope=await BindCodingFolder(next,root,false);
                else{
                    var target=await Task.Run(()=>ProjectGit.Existing(root,path));
                    if(!ConfirmProject("打开 Git 工作树？",target+"\n\n在新编程对话中授权此目录。","打开工作树",false))
                        return new {denied=true};
                    local.CurrentFolder(chat,version);
                    scope=await SelectCodingFolder(next,target,"local",true);
                }
                string nextRoot=local.GrantedFolder(next);
                return nextRoot==null?scope:new {root=nextRoot,chat=next,environment=SavedTask(next)==null?"local":"worktree"} as object;
            }finally{taskActivity.Leave(next);}
        }
        bool ConfirmProject(string title,string body,string action,bool danger){
            if(modalOpen)throw new InvalidOperationException("请先处理当前确认窗口。");
            modalOpen=true;
            try{return WorkspaceDialog.Present(form,title,body,action,danger);}
            finally{modalOpen=false;}
        }

        async Task<object> ProjectSpec(Dictionary<string,object> args,string chat,string version,string task){
            string root=local.SelectedProject(chat,version);
            if(root==null)throw new IOException("请先选择包含 OpenSpec 的项目目录。");
            string operation=Field(args,"operation"),change=Field(args,"change"),id=Bounded(Field(args,"requestId"),128);
            if((operation!="validate"&&operation!="archive")||id.Length==0||commands.ContainsKey(id)||
                !System.Text.RegularExpressions.Regex.IsMatch(change,@"\A[a-z0-9][a-z0-9-]{0,79}\z"))
                throw new InvalidDataException("OpenSpec 请求无效。");
            bool archive=operation=="archive";
            string expectedFingerprint=Field(args,"expectedFingerprint");
            if(archive&&!System.Text.RegularExpressions.Regex.IsMatch(expectedFingerprint,@"\A[a-f0-9]{64}\z"))
                throw new InvalidDataException("请先完成当前项目规格校验。");
            Guid reviewId;
            if(archive&&(!Guid.TryParse(task,out reviewId)||!ConfirmProject("归档已验收的规格？",root+"\n\n"+change+
                "\n\nOpenSpec 会更新正式规格，并移动本次变更目录。可在项目变更中核对。","归档规格",true)))return new {denied=true};
            local.SelectedProject(chat,version);
            var runtime=Path.Combine(Path.GetDirectoryName(webDir),"automation");
            using(var cancel=new CancellationTokenSource()){
                commands.Add(id,cancel);
                try{
                    Func<Task<object>> run=async()=>{
                        if(!String.Equals(root,local.SelectedProject(chat,version),StringComparison.OrdinalIgnoreCase))throw new IOException("项目目录已变化。");
                        using(var worker=new AutomationProcess(Path.Combine(runtime,"node.exe"),"openspec/worker.cjs"))
                            return await worker.Send(new {operation,root,change,expectedFingerprint},cancel.Token);
                    };
                    return archive?await project.Command(task,chat,root,run,true):await run();
                }finally{commands.Remove(id);}
            }
        }

    }
}
