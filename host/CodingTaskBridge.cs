using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal static partial class CodingTaskGit
    {
        internal static bool SharesRepository(string left,string right)
        {
            var stop = CancellationToken.None;
            return Same(Repository(left,stop),Repository(right,stop));
        }
        internal static string SelectedRepositoryIdentity(string root,CancellationToken stop)
        {
            return LocalOperations.CodingRootIdentity(Repository(root,stop));
        }
        internal static string SuggestedCheck(string root)
        {
            // Read only files tracked in the starting commit. The task can't introduce its own recommendation.
            string baseline=ReadTask(root,CancellationToken.None).Base;
            var files = ReadGit(root, CancellationToken.None, "ls-tree", "--name-only", baseline)
                .Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
            if (files.Contains("package.json"))
            {
                var result = Git(root, CancellationToken.None, false, "show", baseline+":package.json");
                if (result.Code == 0)
                {
                    var manifest = new JavaScriptSerializer().Deserialize<Map>(result.Output);
                    object scripts, test;
                    if (manifest != null && manifest.TryGetValue("scripts", out scripts) && scripts is Map &&
                        ((Map)scripts).TryGetValue("test", out test) && !String.IsNullOrWhiteSpace(test as string) &&
                        ((string)test).IndexOf("no test specified", StringComparison.OrdinalIgnoreCase) < 0)
                        return "npm.cmd test";
                }
            }
            if (files.Contains("Cargo.toml")) return "cargo test";
            if (files.Contains("go.mod")) return "go test ./...";
            if (files.Contains("pytest.ini")) return "python -m pytest";
            return "";
        }
    }

    internal sealed partial class NativeBridge
    {
        sealed class TaskBinding
        {
            public string Project {get;set;}
            public string Main {get;set;}
            public string Root {get;set;}
            public string Identity {get;set;}
            public string ProjectIdentity {get;set;}
            public string RepositoryIdentity {get;set;}
            public string Commit {get;set;}
            public string TargetRef {get;set;}
            public string SuggestedCheck {get;set;}
            public string ApprovedCheck {get;set;}
            public string Environment {get;set;}
        }
        sealed class TaskPreparationApproval
        {
            internal CoreWebView2 Core;
            internal string Request, Version;
            internal CancellationToken Stop;
        }
        readonly HashSet<string> codingChats = new HashSet<string>();
        readonly CodingTaskActivity taskActivity=new CodingTaskActivity();
        readonly Dictionary<string,TaskBinding> taskBindings = new Dictionary<string,TaskBinding>();

        string BindingFile(string chat)
        {
            if (!Regex.IsMatch(chat, @"\A[a-zA-Z0-9_-]{1,100}\z")) throw new IOException("对话编号无效。");
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                string key = BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(chat))).Replace("-", "");
                return Path.Combine(dataDir, "coding-task-bindings", key + ".json");
            }
        }
        TaskBinding SavedBinding(string chat)
        {
            TaskBinding binding;
            if (taskBindings.TryGetValue(chat, out binding)) return binding;
            string file = BindingFile(chat);
            if (File.Exists(file))
            {
                binding = new JavaScriptSerializer().Deserialize<TaskBinding>(File.ReadAllText(file, Utf8));
                if (binding == null || String.IsNullOrWhiteSpace(binding.Main) || String.IsNullOrWhiteSpace(binding.Root) ||
                    binding.Environment!=null&&binding.Environment!="local"&&binding.Environment!="worktree")
                    throw new IOException("无法读取此对话保存的任务工作树。");
            }
            taskBindings[chat] = binding;
            return binding;
        }
        TaskBinding SavedTask(string chat)
        {
            var binding=SavedBinding(chat);
            return binding==null||binding.Environment==null?binding:null;
        }
        TaskBinding SavedProjectSelection(string chat)
        {
            var binding=SavedBinding(chat);
            return binding==null||binding.Environment==null?null:binding;
        }
        bool PendingIndependentProject(string chat)
        {
            var selection=SavedProjectSelection(chat);
            return selection!=null&&selection.Environment=="worktree";
        }
        void SaveTask(string chat, TaskBinding binding)
        {
            string file = BindingFile(chat);
            if (binding == null) File.Delete(file);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string temp = file + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(temp, new JavaScriptSerializer().Serialize(binding), Utf8);
                    if (File.Exists(file)) File.Replace(temp, file, null);
                    else File.Move(temp, file);
                }
                finally { File.Delete(temp); }
            }
            taskBindings[chat] = binding;
        }
        void CheckTaskOwner(string chat,string root)
        {
            string current=BindingFile(chat), directory=Path.GetDirectoryName(current);
            if(!Directory.Exists(directory))return;
            foreach(string file in Directory.GetFiles(directory,"*.json"))
            {
                if(SameFolder(file,current))continue;
                var other=new JavaScriptSerializer().Deserialize<TaskBinding>(File.ReadAllText(file,Utf8));
                if(other!=null&&other.Environment==null&&SameFolder(other.Root,root))throw new IOException("此工作树已有对应的编程对话，请从该对话恢复或选择项目开始新任务。");
            }
        }
        static string GitAncestor(string folder)
        {
            for (var current = String.IsNullOrEmpty(folder) ? null : new DirectoryInfo(folder); current != null; current = current.Parent)
            {
                try { File.GetAttributes(Path.Combine(current.FullName, ".git")); return current.FullName; }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return null;
        }
        static bool SameFolder(string first, string second)
        {
            return String.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }
        static bool IsBoundFolder(TaskBinding saved,string folder)
        {
            return saved!=null&&(SameFolder(folder,saved.Project)||SameFolder(folder,saved.Main)||SameFolder(folder,saved.Root));
        }
        static bool HasProjectIdentity(TaskBinding saved)
        {
            return !String.IsNullOrEmpty(saved.ProjectIdentity)||!String.IsNullOrEmpty(saved.RepositoryIdentity);
        }
        static void RequireProjectIdentity(TaskBinding saved,string projectIdentity,string repositoryIdentity)
        {
            if (HasProjectIdentity(saved)&&(saved.ProjectIdentity!=projectIdentity||saved.RepositoryIdentity!=repositoryIdentity))
                throw new IOException("原项目目录或 Git 仓库已被替换，请重新选择项目。");
        }
        static string ApprovalProjectName(string folder)
        {
            return String.IsNullOrEmpty(folder)?null:Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
        }
        static string CodingApprovalFileList(string[] files,out bool moreFiles)
        {
            var preview=files.Take(3).Where(path=>path.Length<=64)
                .Select(path=>Regex.Replace(path,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]","�")).ToArray();
            moreFiles=files.Length>preview.Length;
            return files.Length+" 个文件"+(preview.Length==0?"":"（"+String.Join("、",preview)+(moreFiles?" 等":"")+"）");
        }
        static string[] ApprovalDetailFiles(string[] files,bool moreFiles)
        {
            // Keep the optional full list within the WebView event JSON limit.
            return moreFiles&&files.Sum(path=>(long)path.Length+4)<=256000?files:null;
        }
        object CodingScope(string chat,string[] acceptedDocuments=null)
        {
            if (!codingChats.Contains(chat)) return local.Status(chat);
            var selected=SavedProjectSelection(chat);
            if(selected!=null)return local.Status(chat,needsTask:selected.Environment=="worktree",
                projectEnvironment:selected.Environment,projectFolder:selected.Root);
            var saved = SavedTask(chat);
            string targetRef=saved==null?null:saved.TargetRef??CodingTaskGit.LegacyTargetRef;
            return local.Status(chat, saved == null ? null : saved.Main, saved == null ? null : saved.Root,
                saved == null ? null : saved.Commit, saved == null ? null : saved.ApprovedCheck ?? saved.SuggestedCheck,
                !local.HasTaskGrant(chat) && (saved != null || GitAncestor(local.GrantedFolder(chat)) != null),
                saved==null?null:saved.Project??saved.Main,
                targetRef,targetRef==null?null:CodingTaskGit.TargetBranch(targetRef),acceptedDocuments,
                saved==null?null:"worktree",saved==null?null:saved.Project??saved.Main);
        }
        void RequireTaskScope(string chat,string method,string operation)
        {
            if (!codingChats.Contains(chat)) return;
            var selected=SavedProjectSelection(chat);
            if(selected!=null)
            {
                if(!SameFolder(local.GrantedFolder(chat),selected.Root))throw new IOException("请先从编程对话恢复项目目录。");
                if(selected.ProjectIdentity!=LocalOperations.CodingRootIdentity(selected.Root))
                    throw new IOException("原项目目录已被替换，请重新选择项目。");
                if(selected.Environment=="local")return;
                if(method=="project.read"||method=="project.diagnostics"||method=="project.spec"&&operation=="validate"||method=="project.worktree"||
                    method=="local.openHtml"||method=="preview.taskFile"||method=="preview.listFiles"||
                    method=="automation.browser"&&(operation=="preview"||operation=="snapshot"||operation=="close")||
                    method=="local.run"&&(operation=="list"||operation=="find"||operation=="read"||operation=="stat"||
                        operation=="searchText"||operation=="readLines"||operation=="workbookList"||operation=="workbookRead"||
                        operation=="imageReceipt"||operation=="previewPatch"))return;
                throw new IOException("当前任务选择了独立工作树，写入或运行前请先创建任务工作树。");
            }
            if (!local.HasTaskGrant(chat) && (SavedTask(chat) != null || GitAncestor(local.GrantedFolder(chat)) != null))
                throw new IOException("请先在编程对话中打开或恢复独立任务工作树。");
        }
        bool EnterTaskOperation(string chat,string method,string operation="")
        {
            if(chat.Length==0)return false;
            if(method=="project.read"||method=="project.diagnostics"||method=="project.uiAudit"||method=="project.spec"||method=="project.gitIndex"||method=="project.gitCommit"||
                method=="project.revert"||method=="project.worktree"||method=="local.run"||method=="local.command"||
                method=="local.openHtml"||method=="preview.taskFile"||method=="preview.listFiles"||method=="preview.command"||
                method=="preview.officeSave"||
                method=="workbook.write"||method=="web.image.save"||method.StartsWith("automation.")||
                (method.StartsWith("coding.")&&method!="coding.review"))
                RequireTaskScope(chat,method,operation);
            return taskActivity.Enter(chat,method,operation,activeCoding.Values.Any(x=>x.Run.Chat==chat));
        }

        async Task<TaskBinding> ReviewProjectSelection(string folder,string environment,CancellationToken stop)
        {
            string repository=GitAncestor(folder);
            if(repository!=null&&!SameFolder(repository,folder))throw new IOException("请选择 Git 项目根目录："+repository);
            if(repository==null&&environment=="worktree")throw new IOException("独立工作树需要 Git 项目。可以选择在原目录工作。");
            string projectIdentity=LocalOperations.CodingRootIdentity(folder);
            string repositoryIdentity=repository==null?"":await Task.Run(()=>CodingTaskGit.SelectedRepositoryIdentity(folder,stop),stop);
            return new TaskBinding {Main=folder,Project=folder,Root=folder,Environment=environment,
                ProjectIdentity=projectIdentity,RepositoryIdentity=repositoryIdentity};
        }
        async Task RestoreProjectSelection(string chat,TaskBinding saved,CancellationToken stop,string version)
        {
            string folder=local.ProjectFolder(saved.Root);
            using(var directory=new LocalOperations.DirectoryLocks(folder))
            {
                var checkedProject=await ReviewProjectSelection(folder,saved.Environment,stop);
                RequireProjectIdentity(saved,checkedProject.ProjectIdentity,checkedProject.RepositoryIdentity);
                stop.ThrowIfCancellationRequested();
                if(version!=null)local.CurrentFolder(chat,version);
                if(!SameFolder(local.GrantedFolder(chat),folder))local.Folder(chat,folder);
            }
        }
        async Task<object> SelectCodingFolder(string chat,string folder,string environment,bool alreadyChosen,TaskPreparationApproval preparation=null)
        {
            codingChats.Add(chat);
            if(environment!="local"&&environment!="worktree")throw new IOException("未知的编程任务环境。");
            folder=local.ProjectFolder(folder.Replace('/','\\'),allowManagedTask:true);
            var stop=preparation==null?CancellationToken.None:preparation.Stop;
            var task=SavedTask(chat);
            if(task!=null&&String.IsNullOrEmpty(task.Commit)&&IsBoundFolder(task,folder))
                return await RestoreCodingTask(chat,task,stop,preparation==null?null:preparation.Version);
            if(await Task.Run(()=>CodingTaskGit.IsTask(folder),stop))
                return await BindCodingFolder(chat,folder,alreadyChosen,preparation);
            folder=local.ProjectFolder(folder);
            using(var directory=new LocalOperations.DirectoryLocks(folder))
            {
                var selected=await ReviewProjectSelection(folder,environment,stop);
                var previous=SavedProjectSelection(chat);
                if(IsBoundFolder(previous,folder))
                    RequireProjectIdentity(previous,selected.ProjectIdentity,selected.RepositoryIdentity);
                else if(!alreadyChosen)
                {
                    const string title="使用项目目录？";
                    string detail=folder+"\n\n授权本对话读取该项目。"+(environment=="worktree"?
                        "需要执行改动时会申请创建独立工作树。":"修改原目录时遵守本对话的文件审批规则。");
                    bool confirmed=preparation!=null&&preparation.Request.Length>0?
                        await RequestFileApproval(preparation.Core,chat,preparation.Request,title,detail,
                            actionSummary:"授权本对话使用此项目目录。",presentation:new {kind="prepare",project=ApprovalProjectName(folder)}):
                        ConfirmProject(title,detail,"使用目录",false);
                    if(!confirmed)return new {denied=true};
                }
                stop.ThrowIfCancellationRequested();
                if(preparation!=null)local.CurrentFolder(chat,preparation.Version);
                SaveTask(chat,selected);
                if(!SameFolder(local.GrantedFolder(chat),folder)||local.HasTaskGrant(chat)||!IsBoundFolder(previous,folder)||previous.Environment!=environment)
                    local.Folder(chat,folder);
            }
            return CodingScope(chat);
        }

        async Task<object> BindCodingFolder(string chat,string folder,bool alreadyChosen,TaskPreparationApproval preparation=null,
            bool reuseDeliveredProject=false)
        {
            codingChats.Add(chat);
            folder = local.ProjectFolder(folder,allowManagedTask:true);
            var saved = SavedTask(chat);
            bool known=IsBoundFolder(saved,folder);
            if (local.HasTaskGrant(chat) && known)
                return CodingScope(chat);
            var stop=preparation==null?CancellationToken.None:preparation.Stop;
            bool inChat=preparation!=null&&preparation.Request.Length>0;
            string repository = GitAncestor(folder);
            if (repository == null)
            {
                if(known)throw new IOException("已保存的项目目录不再属于原 Git 仓库，请恢复任务工作树或选择其他项目。");
                if (!alreadyChosen && !ConfirmProject("使用项目目录？", folder, "使用目录", false)) return new {denied=true};
                if(preparation!=null)local.CurrentFolder(chat,preparation.Version);
                if (saved != null) SaveTask(chat, null);
                local.Folder(chat, folder);
                return CodingScope(chat);
            }
            if (!SameFolder(repository, folder)) throw new IOException("请选择 Git 项目根目录：" + repository);
            bool managed = await Task.Run(() => CodingTaskGit.IsTask(folder),stop);
            bool pending=saved!=null&&String.IsNullOrEmpty(saved.Commit);
            if (pending&&(known||(!managed&&Directory.Exists(saved.Root)&&
                await Task.Run(()=>CodingTaskGit.SharesRepository(folder,saved.Root),stop))))
                return await RestoreCodingTask(chat,saved,stop,preparation==null?null:preparation.Version);
            string target=folder;
            if (managed)
            {
                if (reuseDeliveredProject||IsBoundFolder(saved,target))
                    throw new IOException("此任务已经合入。请选择项目目录开始新任务。");
                CheckTaskOwner(chat,target);
            }
            var start=managed?null:await Task.Run(()=>CodingTaskGit.ReviewStart(folder,stop),stop);
            var selection=SavedProjectSelection(chat);
            if(start!=null&&IsBoundFolder(selection,folder))
                RequireProjectIdentity(selection,start.ProjectIdentity,start.RepositoryIdentity);
            string projectPath=managed?local.ProjectFolder(await Task.Run(()=>CodingTaskGit.MainRoot(target),stop)):folder;
            var reviewedTask=managed?await Task.Run(()=>CodingTaskGit.Registration(target,projectPath,stop),stop):null;
            bool trustedProject=false;
            if (reuseDeliveredProject)
            {
                RequireProjectIdentity(saved,start.ProjectIdentity,start.RepositoryIdentity);
                trustedProject=HasProjectIdentity(saved)||await Task.Run(()=>
                    CodingTaskGit.HasDeliveryReceipt(saved.Root,projectPath,saved.Commit,start,stop),stop);
            }
            string targetRef=managed?reviewedTask.TargetRef:start.TargetRef;
            string branch=CodingTaskGit.TargetBranch(targetRef);
            string title=managed?"恢复独立任务工作树？":"创建独立编程任务？";
            string body="项目\n"+projectPath+"\n目标分支\n本地 "+branch+
                (managed?"\n任务工作树\n"+target:"\n从该分支创建独立任务工作树。")+
                "\n\n本对话在任务目录中修改文件、运行命令及应用子任务结果。完成后可检查并合入目标分支。";
            if (!alreadyChosen&&!trustedProject)
            {
                string summary=managed?"将已登记的独立任务工作树绑定到本对话。":
                    "授权本对话使用此 Git 项目，从本地 "+branch+" 创建独立编程任务。";
                if (start!=null)body+="\n\n基线提交\n"+start.Head+ProjectCommand.HostExecutionDisclosure;
                stop.ThrowIfCancellationRequested();
                bool accepted=inChat?await RequestFileApproval(preparation.Core,chat,preparation.Request,title,body,actionSummary:summary,
                    presentation:new {kind="prepare",project=ApprovalProjectName(projectPath),targetBranch=branch}):
                    ConfirmProject(title,body,managed?"恢复任务":"创建任务",false);
                if (!accepted)return new {denied=true};
            }
            stop.ThrowIfCancellationRequested();
            if(preparation!=null)local.CurrentFolder(chat,preparation.Version);
            if (!managed) target=await Task.Run(()=>CodingTaskGit.Start(folder,start,stop),stop);
            local.ProjectFolder(target,allowManagedTask:true);
            var registration=await Task.Run(()=>CodingTaskGit.Registration(target,projectPath,stop),stop);
            if (reviewedTask!=null&&(registration.Identity!=reviewedTask.Identity||!SameFolder(registration.Main,reviewedTask.Main)||
                registration.ProjectIdentity!=reviewedTask.ProjectIdentity||registration.RepositoryIdentity!=reviewedTask.RepositoryIdentity))
                throw new IOException("待确认的任务工作树已变化，请重新发起审批。");
            if (registration.TargetRef!=targetRef||
                (start!=null&&(registration.ProjectIdentity!=start.ProjectIdentity||registration.RepositoryIdentity!=start.RepositoryIdentity)))
                throw new IOException("项目目录、目标分支或 Git 仓库已变化，请核对后重试。");
            string main=local.ProjectFolder(registration.Main);
            string suggested = "";
            try { suggested = await Task.Run(() => CodingTaskGit.SuggestedCheck(target),stop); }
            catch (IOException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            if (managed) CheckTaskOwner(chat,target);
            stop.ThrowIfCancellationRequested();
            if(preparation!=null)local.CurrentFolder(chat,preparation.Version);
            var binding = new TaskBinding {Main=main, Project=projectPath, Root=target, Identity=registration.Identity,
                ProjectIdentity=registration.ProjectIdentity, RepositoryIdentity=registration.RepositoryIdentity,
                TargetRef=registration.TargetRef,SuggestedCheck=suggested};
            SaveTask(chat, binding);
            local.Folder(chat,target,main,projectPath);
            return CodingScope(chat);
        }
        async Task<object> RestoreCodingTask(string chat,TaskBinding saved,CancellationToken stop,string version)
        {
            string target = local.ProjectFolder(saved.Root,allowManagedTask:true);
            string projectPath=local.ProjectFolder(saved.Project??saved.Main);
            using (var worktree = new LocalOperations.DirectoryLocks(target))
            using (var project = new LocalOperations.DirectoryLocks(projectPath))
            {
                var registration=await Task.Run(()=>CodingTaskGit.Registration(target,projectPath,stop),stop);
                if ((!String.IsNullOrEmpty(saved.Identity) && saved.Identity != registration.Identity) ||
                    (saved.TargetRef!=null&&saved.TargetRef!=registration.TargetRef))
                    throw new IOException("原任务工作树或 Git 仓库已被替换，请核对项目目录。");
                RequireProjectIdentity(saved,registration.ProjectIdentity,registration.RepositoryIdentity);
                string main = local.ProjectFolder(registration.Main);
                CheckTaskOwner(chat,target);
                stop.ThrowIfCancellationRequested();
                if(version!=null)local.CurrentFolder(chat,version);
                if (saved.Identity!=registration.Identity||!HasProjectIdentity(saved)||!SameFolder(saved.Main,main)||
                    saved.TargetRef!=registration.TargetRef)
                    SaveTask(chat,new TaskBinding {Main=main, Project=projectPath, Root=target, Identity=registration.Identity,
                        ProjectIdentity=registration.ProjectIdentity, RepositoryIdentity=registration.RepositoryIdentity,
                        TargetRef=registration.TargetRef,SuggestedCheck=saved.SuggestedCheck,ApprovedCheck=saved.ApprovedCheck});
                local.Folder(chat,target,main,projectPath);
            }
            return CodingScope(chat);
        }
        async Task<object> PrepareCodingTask(Map args,CoreWebView2 core)
        {
            string chat = Field(args,"chat"), version=Field(args,"version");
            local.CurrentFolder(chat,version);
            codingChats.Add(chat);
            var saved = SavedTask(chat);
            var selection=SavedProjectSelection(chat);
            string environment=Field(args,"environment");
            if(environment.Length>0&&environment!="local"&&environment!="worktree")throw new IOException("未知的编程任务环境。");
            object requestedRestore, requestSelection;
            bool restoreOnly=args.TryGetValue("restoreOnly",out requestedRestore)&&Object.Equals(requestedRestore,true);
            bool selectOnly=args.TryGetValue("selectOnly",out requestSelection)&&Object.Equals(requestSelection,true);
            if((restoreOnly||selectOnly)&&selection==null&&saved!=null&&!String.IsNullOrEmpty(saved.Commit))return CodingScope(chat);
            if(restoreOnly&&saved==null&&selection==null)return CodingScope(chat);
            string path=restoreOnly?"":Field(args,"path").Replace('/','\\');
            var bound=saved??selection;
            if (bound!=null&&!String.IsNullOrWhiteSpace(path)&&!IsBoundFolder(bound,LocalOperations.ValidatePath(path)))
                throw new IOException("此对话已绑定其他 Git 项目，请从项目面板选择要切换的项目。");
            if (local.HasTaskGrant(chat)) return CodingScope(chat);
            string folder=bound==null?local.GrantedFolder(chat)??path:bound.Project??bound.Main;
            if(String.IsNullOrWhiteSpace(folder))return CodingScope(chat);
            bool inChat=Field(args,"approval")=="chat";
            string request=inChat?Bounded(Field(args,"requestId"),128):"";
            if(inChat&&(request.Length==0||commands.ContainsKey(request)))
                throw new IOException("当前请求已有本机操作正在执行，或请求编号无效。");
            using(var stop=new CancellationTokenSource())
            {
                if(inChat)commands.Add(request,stop);
                try{
                    if (saved!=null&&String.IsNullOrEmpty(saved.Commit))return await RestoreCodingTask(chat,saved,stop.Token,version);
                    var approval=new TaskPreparationApproval {
                        Core=core,Request=request,Version=version,Stop=stop.Token
                    };
                    if(selection!=null)
                    {
                        if(selection.Environment=="worktree"&&!restoreOnly&&!selectOnly)
                            return await BindCodingFolder(chat,folder,false,approval);
                        await RestoreProjectSelection(chat,selection,stop.Token,version);
                        return CodingScope(chat);
                    }
                    if(saved==null&&environment.Length>0)
                        return await SelectCodingFolder(chat,folder,environment,false,approval);
                    return await BindCodingFolder(chat,folder,false,approval,reuseDeliveredProject:saved!=null);
                }catch(OperationCanceledException){return new {denied=true};}
                finally{if(inChat)commands.Remove(request);}
            }
        }
        Task<bool> ApproveCodingCandidate(CoreWebView2 core,string chat,string request,string project,string command,
            CodingTaskGit.CandidateReview candidate,CodingTaskAcceptance acceptance,bool inChat,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            string branch=CodingTaskGit.TargetBranch(candidate.TargetRef);
            bool hooksChanged=candidate.Diff!=null;
            string title=hooksChanged?"确认合入 Git Hook 改变后的候选？":"核对验收条件并合入候选？";
            string body="项目\n"+project+"\n目标分支\n本地 "+branch+"\n基线提交\n"+candidate.Baseline+
                "\n已通过检查的候选提交\n"+candidate.Commit+"\n已通过的检查命令\n"+command+
                acceptance.ApprovalText();
            string explanation=(hooksChanged?"Git Hook 改变了待合入内容。请核对候选差异。":"项目检查已通过。请核对已确认的验收项。")+
                "合入时可能运行 Git 引用 Hook。"+ProjectCommand.HostExecutionDisclosure;
            if(!inChat)
                return Task.FromResult(ConfirmProject(title,explanation+"\n\n"+body+
                    (hooksChanged?"\n\n候选差异\n"+candidate.Diff:""),"合入候选",true));
            bool moreFiles;
            string scope=CodingApprovalFileList(candidate.Files,out moreFiles);
            return RequestFileApproval(core,chat,request,title,explanation+"\n\n"+body,
                actionSummary:(hooksChanged?"Git Hook 改变了待合入内容。":"请核对已确认的验收项。")+
                    "候选已通过检查，确认后合入本地 "+branch+"，涉及 "+scope+"。",
                presentation:new {kind="merge",project=ApprovalProjectName(project),targetBranch=branch,command,
                    candidateCommit=candidate.Commit,candidateDiff=candidate.Diff,
                    requiredDocuments=acceptance.Documents,acceptanceChecks=acceptance.Checks,hostExecution=true},hostExecution:true);
        }

        async Task<object> IntegrateCodingTask(Map args, CoreWebView2 core)
        {
            string chat = Field(args,"chat"), version = Field(args,"version");
            bool inChat = Field(args,"approval") == "chat";
            string id = inChat ? Bounded(Field(args,"requestId"),128) : "integrate:" + chat;
            if(id.Length==0||commands.ContainsKey(id))
                return new {notExecuted=true,error="当前请求已有本机操作正在执行，或请求编号无效。"};
            bool started = false;
            using (var cancel = new CancellationTokenSource())
            {
                commands.Add(id, cancel);
                try
                {
                    object acceptanceValue;
                    args.TryGetValue("acceptance",out acceptanceValue);
                    var acceptance=CodingTaskAcceptance.Read(acceptanceValue);
                    string command = Bounded(Field(args,"command"), 4096).Trim();
                    if (command.Length == 0 || Regex.IsMatch(command, @"[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]"))
                        throw new IOException("请提供一行可核对的项目检查命令。");
                    var saved = SavedTask(chat);
                    if (saved == null || !local.HasTaskGrant(chat) || !SameFolder(local.SelectedProject(chat,version), saved.Root) ||
                        !SameFolder(saved.Root, Field(args,"expectedRoot"))) throw new IOException("任务工作树已变化，请重新打开任务。");
                    var target=await Task.Run(()=>CodingTaskGit.InRegisteredTask(saved.Root,saved.Identity,cancel.Token,()=>{
                        var snapshot=CodingTaskGit.ReviewDelivery(saved.Root,cancel.Token);
                        string audited=Field(args,"uiSourceVersion");
                        if(audited.Length>0&&audited!=ProjectUiAudit.Version(saved.Root,cancel.Token))
                            throw new IOException("项目内容已改变，请重新运行前端验收再合入。");
                        snapshot.UiAudited=audited.Length>0;
                        CodingTaskGit.RequireReviewedDocuments(saved.Root,snapshot,acceptance,cancel.Token);
                        return new {Main=CodingTaskGit.MainRoot(saved.Root),Review=snapshot};
                    }),cancel.Token);
                    string main=local.ProjectFolder(target.Main);
                    var review=target.Review;
                    cancel.Token.ThrowIfCancellationRequested();
                    if (review.TargetRef!=(saved.TargetRef??CodingTaskGit.LegacyTargetRef))
                        throw new IOException("保存的任务目标分支已变化，请核对工作树。");
                    string branch=CodingTaskGit.TargetBranch(review.TargetRef);
                    string title="运行检查并合入本地 "+branch+"？", action="允许本次运行并合入";
                    string project=saved.Project??saved.Main;
                    string body="项目\n"+project+"\n目标分支\n本地 "+branch+"\n基线提交\n"+review.MainHead+
                        "\n任务工作树\n"+saved.Root;
                    if(review.LegacyTarget)body+="\n\n旧任务没有记录目标分支。本次只审批合入上述本地分支。";
                    body+="\n\n变更文件（"+review.Files.Length+"）\n"+String.Join("\n",review.Files.Take(30))+
                        (review.Files.Length>30?"\n另有 "+(review.Files.Length-30)+" 个文件。":"");
                    body+="\n\n合入候选上的 PowerShell 检查\n" + command +
                        "\n\n如果目标分支没有检出，七曜将临时创建对应的工作树。" +
                        "\n\n七曜将提交任务、运行项目配置的 Git Hook 和工具，并验证合入候选。"+
                        ProjectCommand.HostExecutionDisclosure+"验收通过后可更新本地 "+branch+"。";
                    body+=acceptance.ApprovalText();
                    if(acceptance.Checks.Length>0)body+="\n\n检查通过后还需要核对验收条件。";
                    bool approved;
                    if(inChat){
                        bool moreFiles;
                        string scope=CodingApprovalFileList(review.Files,out moreFiles);
                        var files=ApprovalDetailFiles(review.Files,moreFiles);
                        approved=await RequestFileApproval(core,chat,id,title,body,
                            actionSummary:"运行项目检查，检查通过后"+(acceptance.Checks.Length==0?"":"核对验收条件并")+"合入本地 "+branch+"，涉及 "+scope+"。",
                            presentation:new {kind="merge",project=ApprovalProjectName(project),targetBranch=branch,command,files,
                                reviewForFullList=moreFiles&&files==null,requiredDocuments=acceptance.Documents,
                                acceptanceChecks=acceptance.Checks,hostExecution=true},hostExecution:true);
                    }else approved=ConfirmProject(title,body,action,true);
                    if (!approved) return new {denied=true};
                    cancel.Token.ThrowIfCancellationRequested();
                    if (!local.HasTaskGrant(chat)||!SameFolder(local.SelectedProject(chat,version),saved.Root))
                        throw new IOException("任务工作树已变化，请重新打开任务。");
                    if(review!=null)
                        await Task.Run(()=>CodingTaskGit.InRegisteredTask(saved.Root,saved.Identity,cancel.Token,()=>{
                            CodingTaskGit.RequireDeliveryReview(saved.Root,review,cancel.Token);
                            return true;
                        }),cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                    saved.ApprovedCheck=command;
                    SaveTask(chat,saved);
                    started = true;
                    // Git runs in the worker. Post only the decision UI to the desktop thread.
                    var dispatcher=TaskScheduler.FromCurrentSynchronizationContext();
                    Func<CodingTaskGit.CandidateReview,bool> approveCandidate=candidate=>
                        Task.Factory.StartNew(()=>ApproveCodingCandidate(core,chat,id,project,command,candidate,acceptance,inChat,cancel.Token),
                            cancel.Token,TaskCreationOptions.DenyChildAttach,dispatcher).Unwrap().GetAwaiter().GetResult();
                    string commit=await Task.Run(()=>CodingTaskGit.InRegisteredTask(saved.Root,saved.Identity,cancel.Token,
                        ()=>CodingTaskGit.Integrate(saved.Root,command,cancel.Token,review,approveCandidate,acceptance)),cancel.Token);
                    SaveTask(chat,new TaskBinding {Main=main,Project=saved.Project??saved.Main,Root=saved.Root,
                        Identity=saved.Identity,ProjectIdentity=saved.ProjectIdentity,RepositoryIdentity=saved.RepositoryIdentity,
                        TargetRef=review.TargetRef,Commit=commit,SuggestedCheck=saved.SuggestedCheck});
                    local.Folder(chat, null);
                    return CodingScope(chat,acceptance.Documents);
                }
                catch (CodingTaskAcceptance.Missing missing)
                { return new {notExecuted=true,acceptanceMissing=missing.Documents,acceptancePhase=started?"candidate":"review",error=missing.Message}; }
                catch (CodingTaskGit.CandidateReviewDeclined){return new {denied=true};}
                catch (OperationCanceledException){
                    if(!inChat||started)throw;
                    return new {denied=true};
                }
                catch (Exception error){
                    if(!inChat||started||!(error is IOException||error is ArgumentException||
                        error is InvalidOperationException||error is UnauthorizedAccessException))throw;
                    return new {notExecuted=true,error=error.Message};
                }
                finally { commands.Remove(id); }
            }
        }
        async Task<object> ChooseTaskFolder(Map args)
        {
            string chat=Field(args,"chat");
            string action=Field(args,"action"),environment=Field(args,"environment");
            if (action == "reset")
            {
                if (SavedBinding(chat) != null) SaveTask(chat, null);
                local.Folder(chat,null);
                return CodingScope(chat);
            }
            if(action=="environment")
            {
                var selection=SavedProjectSelection(chat);
                if(selection!=null)return await SelectCodingFolder(chat,selection.Root,environment,true);
                if(SavedTask(chat)!=null)throw new IOException("已创建的工作树继续用于当前任务。");
                return CodingScope(chat);
            }
            string chosen;
            if (modalOpen) throw new IOException("请先处理当前确认窗口。");
            modalOpen=true;
            try {
                using (var picker=new FolderBrowserDialog {Description="选择此对话可以访问的文件夹", ShowNewFolderButton=true}) {
                    if (picker.ShowDialog(form)!=DialogResult.OK) return CodingScope(chat);
                    chosen=picker.SelectedPath;
                }
            } finally {modalOpen=false;}
            if (codingChats.Contains(chat)) return await SelectCodingFolder(chat,chosen,environment.Length==0?"local":environment,true);
            local.Folder(chat,chosen);
            return local.Status(chat);
        }
    }
}
