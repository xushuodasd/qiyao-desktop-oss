using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Qiyao
{
    internal static partial class CodingTaskGit
    {
        const string LocalRefPrefix = "refs/heads/";
        internal const string LegacyTargetRef = LocalRefPrefix + "main";

        internal static string TargetBranch(string targetRef)
        {
            if (String.IsNullOrEmpty(targetRef) || !targetRef.StartsWith(LocalRefPrefix, StringComparison.Ordinal))
                throw new IOException("编程任务的目标分支无效。");
            string branch = targetRef.Substring(LocalRefPrefix.Length);
            if (!GitDefaults.ValidBranch(branch)) throw new IOException("编程任务的目标分支无效。");
            return branch;
        }
        const string Marker = "qiyao-coding-task";
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        sealed class TaskInfo
        {
            internal string Anchor, Main, Root, Branch, Base, Admin, Repository, TargetRef;
            internal bool LegacyTarget;
        }

        static string Full(string path) { return Path.GetFullPath(path).TrimEnd('\\', '/'); }
        static bool Same(string left, string right)
        {
            return String.Equals(Full(left), Full(right), StringComparison.OrdinalIgnoreCase);
        }
        static string Group(string main) { return GitDefaults.Group(main); }
        static string Admin(string root, CancellationToken stop)
        {
            return Full(ReadGit(root, stop, "rev-parse", "--absolute-git-dir").Trim());
        }
        static string Repository(string root, CancellationToken stop)
        {
            return Full(ReadGit(root, stop, "rev-parse", "--path-format=absolute", "--git-common-dir").Trim());
        }
        static string Branch(string root, CancellationToken stop)
        {
            return ReadGit(root, stop, "symbolic-ref", "--quiet", "HEAD").Trim();
        }
        static string Head(string root, CancellationToken stop)
        {
            return ReadGit(root, stop, "rev-parse", "--verify", "HEAD^{commit}").Trim();
        }
        static bool Clean(string root, CancellationToken stop, bool includeUntracked = true)
        {
            return ReadGit(root, stop, "status", "--porcelain=v1", "-z", includeUntracked ? "--untracked-files=normal" : "--untracked-files=no",
                "--ignore-submodules=none").Length == 0;
        }
        static void RequireIdle(string root, CancellationToken stop)
        {
            string admin = Admin(root, stop);
            foreach (string name in new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "BISECT_START", "sequencer", "rebase-apply", "rebase-merge" })
                if (File.Exists(Path.Combine(admin, name)) || Directory.Exists(Path.Combine(admin, name)))
                    throw new IOException("项目还有未结束的 Git 操作，请先完成或取消。");
        }
        static string CheckTarget(string checkout, string targetRef, CancellationToken stop)
        {
            if (Branch(checkout, stop) != targetRef)
                throw new IOException("目标检出已切换分支，请恢复本地 " + TargetBranch(targetRef) + " 后重试。");
            RequireIdle(checkout, stop);
            if (!Clean(checkout, stop))
                throw new IOException("本地 " + TargetBranch(targetRef) + " 有未提交或未跟踪的改动，请先处理。");
            return Head(checkout, stop);
        }
        static bool Ancestor(string root, string older, string newer, CancellationToken stop)
        {
            var test = Git(root, stop, false, "merge-base", "--is-ancestor", older, newer);
            if (test.Code == 1) return false;
            test.Require();
            return true;
        }

        static string CheckedOutTarget(string selected, string targetRef, CancellationToken stop)
        {
            string checkout = null;
            foreach (string field in ReadGit(selected, stop, "worktree", "list", "--porcelain", "-z").Split('\0'))
            {
                if (field.StartsWith("worktree ", StringComparison.Ordinal)) checkout = field.Substring(9);
                if (field == "branch " + targetRef && checkout != null) return Full(checkout);
            }
            return null;
        }
        static string TargetTip(string repository, string targetRef, CancellationToken stop)
        {
            var result = Git(repository, stop, false, "rev-parse", "--verify", targetRef + "^{commit}");
            if (result.Code != 0) throw new IOException("此项目需要已提交的本地 " + TargetBranch(targetRef) + " 分支。");
            return result.Output.Trim();
        }
        static string TaskTargetTip(TaskInfo task, CancellationToken stop)
        {
            string tip = TargetTip(task.Anchor, task.TargetRef, stop);
            // Legacy registrations never stored a target. The previous publisher updated main.
            if (task.LegacyTarget && !Ancestor(task.Anchor, task.Base, tip, stop))
                throw new IOException("旧任务的起点不在本地 main 上。原工作树已保留，请核对后另建任务。");
            return tip;
        }

        internal sealed class TaskStartReview
        {
            internal string Main, Head, Repository, ProjectIdentity, MainIdentity, RepositoryIdentity, TargetRef;
        }
        internal static TaskStartReview ReviewStart(string root,CancellationToken stop)
        {
            return ReviewStart(root,GitDefaults.MainRef,stop);
        }
        static TaskStartReview ReviewStart(string root,string targetRef,CancellationToken stop)
        {
            string selected=Full(root);
            CodingGit.Head(selected,stop);
            string main=CheckedOutTarget(selected,targetRef,stop)??selected;
            string repository=Repository(selected,stop);
            if(!Same(repository,Repository(main,stop)))throw new IOException("本地目标分支与项目不属于同一个 Git 仓库。");
            return new TaskStartReview {Main=main,Head=TargetTip(main,targetRef,stop),Repository=repository,TargetRef=targetRef,
                ProjectIdentity=LocalOperations.CodingRootIdentity(root),MainIdentity=LocalOperations.CodingRootIdentity(main),
                RepositoryIdentity=LocalOperations.CodingRootIdentity(repository)};
        }
        internal static string Start(string root,TaskStartReview approved=null,CancellationToken stop=default(CancellationToken))
        {
            if (approved==null) approved=ReviewStart(root,stop);
            using(var projectLock=new LocalOperations.DirectoryLocks(root))
            using(var mainLock=new LocalOperations.DirectoryLocks(approved.Main))
            using(var gitLock=new LocalOperations.DirectoryLocks(approved.Repository))
            {
                var current=ReviewStart(root,approved.TargetRef,stop);
                if(!Same(current.Main,approved.Main)||!Same(current.Repository,approved.Repository)||
                    current.Head!=approved.Head||current.ProjectIdentity!=approved.ProjectIdentity||
                    current.MainIdentity!=approved.MainIdentity||current.RepositoryIdentity!=approved.RepositoryIdentity)
                    throw new IOException("项目目录或本地目标分支已变化，请核对后重试。");
                return StartWorktree(approved.Main,approved.Head,approved.TargetRef,stop);
            }
        }
        static string StartWorktree(string main,string head,string targetRef,CancellationToken stop)
        {
            string id = Guid.NewGuid().ToString("N");
            string branch = "qiyao/task-" + id;
            string group = Group(main);
            string task = LocalOperations.ValidatePath(Path.Combine(group, "task-" + id));
            GitDefaults.EnsureManagedRoot(group);
            using (var parent = new LocalOperations.DirectoryLocks(Path.GetDirectoryName(group)))
            {
                Directory.CreateDirectory(group);
                using (var directory = new LocalOperations.DirectoryLocks(group))
                {
                    try
                    {
                        ReadGit(main, stop, "-c", "worktree.useRelativePaths=false",
                            "worktree", "add", "--no-checkout", "-b", branch, "--", task, head);
                        using (var checkout = new LocalOperations.DirectoryLocks(task))
                        {
                            if (CodingGit.Head(task,stop)!=head||!Same(Repository(task,stop),Repository(main,stop)))
                                throw new IOException("任务工作树登记不匹配。");
                            CodingGit.CheckoutWorktree(task,head,task,stop);
                            string marker = Path.Combine(Admin(task, stop), Marker);
                            using (var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            using (var writer = new StreamWriter(file, Utf8))
                            {
                                writer.WriteLine(main);
                                writer.WriteLine(head);
                                writer.WriteLine(targetRef);
                                writer.WriteLine(task);
                            }
                        }
                        stop.ThrowIfCancellationRequested();
                    }
                    catch
                    {
                        var cleanup=CancellationToken.None;
                        if (File.Exists(Path.Combine(task,".git"))&&
                            (File.GetAttributes(task)&FileAttributes.ReparsePoint)==0&&
                            Same(Repository(task,cleanup),Repository(main,cleanup))&&Branch(task,cleanup)=="refs/heads/"+branch)
                            ReadGit(main,cleanup,"worktree","remove","--force","--",task);
                        if (Git(main,cleanup,false,"show-ref","--verify","--quiet","refs/heads/"+branch).Code==0)
                            ReadGit(main,cleanup,"update-ref","-d","refs/heads/"+branch,head);
                        throw;
                    }
                }
            }
            return task;
        }

        static TaskInfo ReadTask(string folder, CancellationToken stop)
        {
            string root = Full(folder);
            string name = Path.GetFileName(root);
            if (!Regex.IsMatch(name, @"\Atask-[0-9a-f]{32}\z") || !File.Exists(Path.Combine(root, ".git")))
                throw new IOException("请选择七曜创建的编程任务工作树。");
            CodingGit.Head(root, stop);
            string admin = Admin(root, stop);
            string[] marker = File.ReadAllLines(Path.Combine(admin, Marker), Utf8);
            if (marker.Length < 2 || marker.Length > 4 || !Regex.IsMatch(marker[1], @"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z"))
                throw new IOException("编程任务登记无效。");
            string main = Full(marker[0]);
            string branch = "refs/heads/qiyao/" + name;
            bool legacyTarget = marker.Length == 2;
            string targetRef = legacyTarget ? LegacyTargetRef : marker[2];
            TargetBranch(targetRef);
            string repository = Repository(root, stop);
            string group = Path.GetDirectoryName(root);
            bool sameRecordedPath = marker.Length == 4 ? Same(marker[3], root) :
                Same(GitDefaults.LegacyGroup(main), group) || GitDefaults.IsRegisteredGroupName(main, Path.GetFileName(group));
            if (targetRef == branch || !sameRecordedPath || Branch(root, stop) != branch ||
                !Same(repository, Repository(main, stop)) || !LinkedAt(root, admin, repository))
                throw new IOException("任务目录、登记和分支不一致，请恢复原任务工作树。");
            return new TaskInfo { Anchor = main, Root = root, Branch = branch, Base = marker[1], Admin = admin,
                Repository = repository, TargetRef = targetRef, LegacyTarget = legacyTarget };
        }

        static bool LinkedAt(string root, string admin, string repository)
        {
            if (!Same(Path.GetDirectoryName(admin), Path.Combine(repository, "worktrees"))) return false;
            string gitFile = File.ReadAllText(Path.Combine(admin, "gitdir"), Utf8).TrimEnd('\r', '\n');
            return gitFile.Length != 0 && Same(Path.Combine(admin, gitFile), Path.Combine(root, ".git"));
        }

        internal static string ChildGroup(string taskRoot, CancellationToken stop)
        {
            return Group(ReadTask(taskRoot, stop).Anchor);
        }

        static string PrepareDeliveryGroup(TaskInfo task)
        {
            string group = Group(task.Anchor);
            GitDefaults.EnsureManagedRoot(group);
            using (var directory = new LocalOperations.DirectoryLocks(Path.GetDirectoryName(group)))
                Directory.CreateDirectory(group);
            return group;
        }

        internal static bool IsTask(string folder)
        {
            if (String.IsNullOrWhiteSpace(folder)) return false;
            try { ReadTask(folder, CancellationToken.None); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (DecoderFallbackException) { return false; }
        }
        internal static string MainRoot(string taskRoot)
        {
            var task = ReadTask(taskRoot, CancellationToken.None);
            return CheckedOutTarget(task.Anchor, task.TargetRef, CancellationToken.None) ?? task.Anchor;
        }

        internal sealed class TaskRegistration
        {
            internal string Main, Identity, ProjectIdentity, RepositoryIdentity, TargetRef;
        }
        static string TaskIdentity(TaskInfo task,string repositoryIdentity)
        {
            return task.Base+":"+LocalOperations.CodingRootIdentity(task.Root)+":"+
                LocalOperations.CodingRootIdentity(task.Admin)+":"+repositoryIdentity+(task.LegacyTarget?"":":"+task.TargetRef);
        }
        internal static T InRegisteredTask<T>(string root,string identity,CancellationToken stop,Func<T> action)
        {
            using (var checkout=new LocalOperations.DirectoryLocks(root))
            {
                var selected=ReadTask(root,stop);
                using (var repository=new LocalOperations.DirectoryLocks(selected.Repository))
                using (var admin=new LocalOperations.DirectoryLocks(selected.Admin))
                {
                    var task=ReadTask(root,stop);
                    if (!Same(task.Repository,selected.Repository)||!Same(task.Admin,selected.Admin)||
                        TaskIdentity(task,LocalOperations.CodingRootIdentity(task.Repository))!=identity)
                        throw new IOException("原任务工作树或 Git 仓库已被替换，请核对项目目录。");
                    return action();
                }
            }
        }
        internal static TaskRegistration Registration(string root,string project,CancellationToken stop=default(CancellationToken))
        {
            var task = ReadTask(root, stop);
            CodingGit.Head(project,stop);
            if (!Same(task.Repository,Repository(project,stop)))
                throw new IOException("保存的任务与原项目不一致。");
            string main = null;
            bool registered = false;
            string entries = ReadGit(task.Anchor, stop, "worktree", "list", "--porcelain", "-z");
            foreach (string record in entries.Split(new[] { "\0\0" }, StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = record.Split('\0');
                if (!fields[0].StartsWith("worktree ", StringComparison.Ordinal)) continue;
                string folder = fields[0].Substring(9);
                if (fields.Contains("branch " + task.TargetRef)) main = Full(folder);
                if (Same(folder, task.Root) && fields.Contains("branch " + task.Branch) &&
                    !fields.Any(field => field.StartsWith("prunable", StringComparison.Ordinal))) registered = true;
            }
            if (!registered) throw new IOException("Git 未登记原任务工作树，请恢复原任务工作树。");
            string repositoryIdentity=LocalOperations.CodingRootIdentity(task.Repository);
            return new TaskRegistration {Main=main??task.Anchor,Identity=TaskIdentity(task,repositoryIdentity),
                ProjectIdentity=LocalOperations.CodingRootIdentity(project),RepositoryIdentity=repositoryIdentity,TargetRef=task.TargetRef};
        }

        internal static bool HasDeliveryReceipt(string root,string project,string commit,TaskStartReview start,CancellationToken stop)
        {
            if (!Regex.IsMatch(commit??"", @"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z")||!Directory.Exists(root)) return false;
            try
            {
                var registration=Registration(root,project,stop);
                if (registration.ProjectIdentity!=start.ProjectIdentity||registration.RepositoryIdentity!=start.RepositoryIdentity)
                    return false;
                var task=ReadTask(root,stop);
                string[] receipt=Utf8.GetString(LocalOperations.ReadOrdinaryBytes(Path.Combine(task.Admin,Marker+".candidate"),512))
                    .TrimEnd('\r','\n').Replace("\r\n","\n").Split('\n');
                if (!MatchesReceiptTarget(task,receipt)||receipt[1]!=commit||receipt[0]!=Head(root,stop)||
                    !Ancestor(project,commit,TaskTargetTip(task,stop),stop)) return false;
                string[] parents=ReadGit(project,stop,"show","-s","--format=%P",commit).Trim().Split(' ');
                return parents.Length==2&&parents[1]==receipt[0]&&Ancestor(project,task.Base,receipt[0],stop);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static bool MatchesReceiptTarget(TaskInfo task,string[] receipt)
        {
            return receipt.Length == 3 ? receipt[2] == task.TargetRef : receipt.Length == 2 && task.LegacyTarget;
        }

        static string HookDirectory(string folder, CancellationToken stop)
        {
            return Git(folder, stop, true, "rev-parse", "--path-format=absolute", "--git-path", "hooks").Require().Trim();
        }
        static void RequireInstalledHooks(TaskInfo task, string isolated, CancellationToken stop)
        {
            string target = HookDirectory(isolated, stop);
            foreach (string owner in Same(task.Main, task.Anchor) ? new[] { task.Main } : new[] { task.Main, task.Anchor })
            {
                string actual = HookDirectory(owner, stop);
                if (Same(actual, target)) continue;
                foreach (string hook in new[] { "pre-merge-commit", "pre-commit", "prepare-commit-msg", "commit-msg", "post-commit", "post-merge", "reference-transaction" })
                    if (File.Exists(Path.Combine(actual, hook)) && !File.Exists(Path.Combine(target, hook)))
                        throw new IOException("隔离工作树缺少已安装的 Git hook " + hook +
                            "。请将 hook 及其依赖加入版本控制，或将 core.hooksPath 设为各工作树可访问的绝对路径。");
            }
        }

        static void ValidateCandidate(string root, string command, CancellationToken stop)
        {
            var result = ProjectCommand.Run(root, command, stop, TimeSpan.FromMinutes(15));
            if (result.timedOut || result.exitCode != 0)
            {
                string detail = String.IsNullOrWhiteSpace(result.stderr) ? result.stdout : result.stderr;
                string reason = result.timedOut ? "检查超时" : "检查退出码 " + result.exitCode;
                throw new IOException(reason + "，改动保留在任务工作树。\n" + detail);
            }
        }

        internal sealed class DeliveryReview
        {
            internal string MainHead, TaskHead, TaskSignature, TargetRef;
            internal bool LegacyTarget;
            internal bool UiAudited;
            internal string[] Files;
        }
        static DeliveryReview ReadDeliveryReview(TaskInfo task,CancellationToken stop)
        {
            RequireIdle(task.Root,stop);
            string mainHead=TaskTargetTip(task,stop);
            string taskHead=Head(task.Root,stop);
            if(!Ancestor(task.Root,task.Base,taskHead,stop))throw new IOException("任务分支已偏离登记的起始提交。");
            string committed=ReadGit(task.Root,stop,"diff","--name-only","-z","--no-renames","--no-ext-diff","--no-textconv",task.Base,taskHead);
            string index=ReadGit(task.Root,stop,"diff","--cached","--raw","-z","--no-abbrev","--no-renames","--no-ext-diff","--no-textconv");
            var states=ProjectGit.FileStates(task.Root,true);
            var files=committed.Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries)
                .Concat(states.SelectMany(file=>new[]{file.path,file.previous}).Where(path=>path!=null))
                .Distinct(StringComparer.Ordinal).OrderBy(path=>path,StringComparer.Ordinal).ToArray();
            var signature=new StringBuilder(taskHead).Append('\0').Append(index).Append('\0');
            foreach(var state in states.OrderBy(file=>file.path,StringComparer.Ordinal)){
                stop.ThrowIfCancellationRequested();
                signature.Append(state.path).Append('\0').Append(state.previous).Append('\0').Append(state.index).Append(state.worktree).Append('\0');
                signature.Append(LocalOperations.ReviewFileFingerprint(task.Root,state.path)).Append('\0');
                if(state.previous!=null)signature.Append(LocalOperations.ReviewFileFingerprint(task.Root,state.previous)).Append('\0');
            }
            RequireDisplayablePaths(files);
            return new DeliveryReview{MainHead=mainHead,TaskHead=taskHead,TaskSignature=signature.ToString(),Files=files,
                TargetRef=task.TargetRef,LegacyTarget=task.LegacyTarget};
        }
        internal static DeliveryReview ReviewDelivery(string taskRoot,CancellationToken stop)
        {
            var review=ReadDeliveryReview(ReadTask(taskRoot,stop),stop);
            if(review.Files.Length==0)throw new IOException("此任务没有待合入的改动。");
            return review;
        }
        static void RequireDeliveryReview(TaskInfo task,DeliveryReview approved,CancellationToken stop)
        {
            var current=ReadDeliveryReview(task,stop);
            if(current.TargetRef!=approved.TargetRef||current.LegacyTarget!=approved.LegacyTarget||
                current.MainHead!=approved.MainHead||current.TaskSignature!=approved.TaskSignature)
                throw new IOException("待确认的任务或本地目标分支已变化，请核对后重新发起审批。");
        }
        internal static void RequireDeliveryReview(string taskRoot,DeliveryReview approved,CancellationToken stop)
        {
            RequireDeliveryReview(ReadTask(taskRoot,stop),approved,stop);
        }

        internal sealed class CandidateReview
        {
            internal readonly string TargetRef, Baseline, Commit, Diff;
            internal readonly string[] Files;

            internal CandidateReview(string targetRef, string baseline, string commit, string diff, string[] files)
            {
                TargetRef=targetRef; Baseline=baseline; Commit=commit; Diff=diff; Files=files;
            }
        }

        internal sealed class CandidateReviewDeclined : OperationCanceledException { }

        static void RequireDisplayablePaths(string[] files)
        {
            // A path cannot change the apparent approval or command.
            if(files.Any(path=>Regex.IsMatch(path,@"[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]")))
                throw new IOException("任务有含不可显示字符的路径，请在 Git 面板核对后重试。");
        }

        static string Tree(string root, string commit, CancellationToken stop)
        {
            return ReadGit(root, stop, "rev-parse", "--verify", commit + "^{tree}").Trim();
        }

        static string StageApprovedTree(TaskInfo task, DeliveryReview review, CancellationToken stop)
        {
            string index=Path.Combine(task.Admin,"index");
            // Keep the scratch name short inside a linked worktree's deep Git directory.
            string temporary=Path.Combine(task.Admin,"qi-"+Path.GetRandomFileName());
            bool ownsTemporary=false;
            using(var gate=new FileStream(index+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose))
            {
                try
                {
                    using(var source=File.OpenRead(index))
                    using(var snapshot=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        ownsTemporary=true;
                        source.CopyTo(snapshot);
                    }
                    var stage=GitInfo(task.Root,false,"add","--all","--",".");
                    stage.EnvironmentVariables["GIT_INDEX_FILE"]=temporary;
                    RunGit(stage,stop).Require();
                    var write=GitInfo(task.Root,false,"write-tree");
                    write.EnvironmentVariables["GIT_INDEX_FILE"]=temporary;
                    string tree=RunGit(write,stop).Require().Trim();
                    RequireDeliveryReview(task,review,stop);
                    stop.ThrowIfCancellationRequested();
                    File.Replace(temporary,index,null);
                    return tree;
                }
                finally
                {
                    if(ownsTemporary)
                    {
                        File.Delete(temporary);
                        File.Delete(temporary+".lock");
                    }
                }
            }
        }

        sealed class ApprovedTaskEffect
        {
            internal readonly string Parent, Tree;
            internal ApprovedTaskEffect(string parent, string tree)
            {
                Parent=parent; Tree=tree;
            }

            internal static ApprovedTaskEffect Read(string file)
            {
                if(!File.Exists(file))return null;
                string[] lines=Utf8.GetString(LocalOperations.ReadOrdinaryBytes(file,256))
                    .TrimEnd('\r','\n').Split('\n');
                if(lines.Length!=2||lines.Any(line=>!Regex.IsMatch(line,@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z")))
                    throw new IOException("任务的 Hook 审批记录无效。原工作树已保留，请核对后重试。");
                return new ApprovedTaskEffect(lines[0],lines[1]);
            }

            internal void Save(string file)
            {
                string temporary=Path.Combine(Path.GetDirectoryName(file),"qr-"+Path.GetRandomFileName());
                bool ownsTemporary=false;
                try
                {
                    byte[] content=Utf8.GetBytes(Parent+"\n"+Tree+"\n");
                    using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        ownsTemporary=true;
                        stream.Write(content,0,content.Length);
                        stream.Flush(true);
                    }
                    File.Move(temporary,file);
                }
                finally { if(ownsTemporary)File.Delete(temporary); }
            }

            internal static void Clear(string file)
            {
                try { File.Delete(file); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }

        static string ExpectedMergeTree(string candidate, string mainHead, string taskHead,
            ApprovedTaskEffect reviewedEffect, CancellationToken stop)
        {
            string reviewedHead=taskHead;
            if (reviewedEffect!=null)
            {
                // The approved staged tree persists across retries.
                var reviewedCommit=Git(candidate,stop,false,"-c","commit.gpgSign=false","commit-tree",reviewedEffect.Tree,
                    "-p",reviewedEffect.Parent,"-m","Qiyao reviewed task tree");
                if (reviewedCommit.Code!=0) return null; // The comparison object may have been pruned.
                reviewedHead=reviewedCommit.Output.Trim();
            }
            var merge=Git(candidate,stop,false,"merge-tree","--write-tree",mainHead,reviewedHead);
            if (merge.Code!=0) return null; // Conflict, or an older Git without merge-tree --write-tree.
            string tree=merge.Output.Trim();
            return Regex.IsMatch(tree,@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z")?tree:null;
        }

        static CandidateReview ReadCandidateReview(TaskInfo task, string candidate, string baseline, string commit, CancellationToken stop)
        {
            string[] files=ReadGit(candidate,stop,"diff","--name-only","-z","--no-renames","--no-ext-diff","--no-textconv",
                "--ignore-submodules=none",baseline,commit).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
            RequireDisplayablePaths(files);
            string statistics=ReadGit(candidate,stop,"diff","--numstat","-z","--no-renames","--no-ext-diff","--no-textconv",
                "--ignore-submodules=none",baseline,commit);
            if(statistics.Split('\0').Any(line=>line.StartsWith("-\t-\t",StringComparison.Ordinal)))
                throw new IOException("候选包含二进制差异，审批窗口无法完整展示。请先核对并调整 Hook 生成的二进制改动。");
            const string request="候选差异超出审批窗口可完整展示的范围，请先将 Hook 生成的改动纳入任务，在 Git 面板核对后再合入。";
            string diff;
            try
            {
                diff=ReadGit(candidate,stop,"diff","--patch","--full-index","--no-renames","--no-ext-diff","--no-textconv",
                    "--no-color","--src-prefix=a/","--dst-prefix=b/","--submodule=short","--ignore-submodules=none",baseline,commit);
            }
            catch(IOException error){throw new IOException(request,error);}
            if(diff.Length>28000)throw new IOException(request);
            if(Regex.IsMatch(diff,@"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f\u202a-\u202e\u2066-\u2069\ufffd]"))
                throw new IOException("候选差异包含无法在审批中可靠展示的字符，请先在 Git 面板核对并纳入任务。");
            if(diff.Length==0)diff="候选提交与目标基线的文件树一致。";
            return new CandidateReview(task.TargetRef,baseline,commit,diff,files);
        }

        static void RequireVerifiedCandidate(TaskInfo task, string candidate, string mainHead, string taskHead,
            string tip, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var registered=ReadTask(task.Root,stop);
            if(registered.TargetRef!=task.TargetRef||registered.LegacyTarget!=task.LegacyTarget||
                registered.Base!=task.Base||!Same(registered.Admin,task.Admin)||
                Head(candidate,stop)!=tip||!Clean(candidate,stop,false)||Head(task.Root,stop)!=taskHead||!Clean(task.Root,stop))
                throw new IOException("验收期间候选或任务内容发生变化，请在任务工作树核对后重试。");
            if(CheckTarget(task.Main,task.TargetRef,stop)!=mainHead)
                throw new IOException("目标分支已更新，请重新验收。");
        }

        internal static string Integrate(string taskRoot, string checkCommand, CancellationToken stop,
            DeliveryReview approved=null, Func<CandidateReview,bool> approveCandidate=null, CodingTaskAcceptance acceptance=null)
        {
            stop.ThrowIfCancellationRequested();
            if (String.IsNullOrWhiteSpace(checkCommand)) throw new IOException("请提供实际的项目检查命令。");
            var task = ReadTask(taskRoot, stop);
            using (var gate = new FileStream(Path.Combine(task.Admin, Marker + ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None))
            {
                approved=approved??ReadDeliveryReview(task,stop);
                RequireDeliveryReview(task,approved,stop);
                RequireReviewedDocuments(task.Root,approved,acceptance,stop);
                task.Main = CheckedOutTarget(task.Anchor, task.TargetRef, stop);
                if (task.Main != null) return IntegrateInCheckout(task, checkCommand, stop, approved, approveCandidate, acceptance);
                TaskTargetTip(task, stop);
                string group = PrepareDeliveryGroup(task);
                string temporary = Path.Combine(group, "main-" + Guid.NewGuid().ToString("N"));
                using (var directory = new LocalOperations.DirectoryLocks(group))
                {
                    // Git declines the add if another worktree checked out the target since discovery.
                    ReadGit(task.Anchor, stop, "-c", "worktree.useRelativePaths=false",
                        "worktree", "add", "--", temporary, TargetBranch(task.TargetRef));
                    task.Main = temporary;
                    try { return IntegrateInCheckout(task, checkCommand, stop, approved, approveCandidate, acceptance); }
                    finally
                    {
                        if (Same(Path.GetDirectoryName(temporary), group) && Directory.Exists(temporary) &&
                            (File.GetAttributes(temporary) & FileAttributes.ReparsePoint) == 0)
                            Git(task.Anchor, CancellationToken.None, false, "worktree", "remove", "--", temporary);
                    }
                }
            }
        }

        static string IntegrateInCheckout(TaskInfo task, string checkCommand, CancellationToken stop, DeliveryReview approved,
            Func<CandidateReview,bool> approveCandidate,CodingTaskAcceptance acceptance)
        {
            using (var target = new LocalOperations.DirectoryLocks(task.Main))
            {
                if (!Same(Repository(task.Main,stop),task.Repository))
                    throw new IOException("本地目标分支的目录已被替换，请核对后重试。");
                return IntegrateInLockedTarget(task,checkCommand,stop,approved,approveCandidate,acceptance);
            }
        }

        static string IntegrateInLockedTarget(TaskInfo task, string checkCommand, CancellationToken stop, DeliveryReview approved,
            Func<CandidateReview,bool> approveCandidate,CodingTaskAcceptance acceptance)
        {
            RequireIdle(task.Root, stop);
            string mainHead = CheckTarget(task.Main, task.TargetRef, stop);
            if(approved.MainHead!=mainHead)
                throw new IOException("本地目标分支已变化，请核对后重新发起审批。");
            string previousTaskHead=Head(task.Root,stop);
            string effectFile=Path.Combine(task.Admin,Marker+".hook-review");
            var reviewedEffect=ApprovedTaskEffect.Read(effectFile);
            if (previousTaskHead!=approved.TaskHead)
                throw new IOException("任务提交已变化，请核对后重新发起审批。");
            if (!Ancestor(task.Root,task.Base,previousTaskHead,stop))
                throw new IOException("任务分支已偏离登记的起始提交。");
            bool staged=!Clean(task.Root,stop);
            string uiAuditedTree=approved.UiAudited&&!staged?Tree(task.Root,previousTaskHead,stop):null;
            if (staged)
            {
                RequireInstalledHooks(task, task.Root, stop);
                string stagedTaskTree=StageApprovedTree(task,approved,stop);
                if(approved.UiAudited)uiAuditedTree=stagedTaskTree;
                if (reviewedEffect==null)
                {
                    // A commit hook can change the staged tree even if Git returns an error or the app stops.
                    reviewedEffect=new ApprovedTaskEffect(previousTaskHead,stagedTaskTree);
                    reviewedEffect.Save(effectFile);
                }
                Git(task.Root, stop, true, "commit", "-m", "Complete " + task.Branch.Substring(11)).Require();
            }
            else RequireDeliveryReview(task,approved,stop);
            string taskHead = Head(task.Root, stop);
            if (staged ? ReadGit(task.Root,stop,"show","-s","--format=%P",taskHead).Trim()!=previousTaskHead :
                taskHead!=previousTaskHead)
                throw new IOException("任务提交或其父提交已变化，请核对后重新发起审批。");
            if (!Clean(task.Root, stop)) throw new IOException("任务提交后仍有改动，请核对后重试。");
            if (reviewedEffect!=null&&Tree(task.Root,taskHead,stop)==reviewedEffect.Tree)
            {
                ApprovedTaskEffect.Clear(effectFile);
                reviewedEffect=null;
            }
            string receipt = Path.Combine(task.Admin, Marker + ".candidate");
            if (File.Exists(receipt) && Ancestor(task.Main, taskHead, mainHead, stop))
            {
                string[] previous = File.ReadAllLines(receipt, Utf8);
                if (MatchesReceiptTarget(task,previous) && previous[0] == taskHead &&
                    Regex.IsMatch(previous[1], @"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z") &&
                    Git(task.Main, stop, false, "cat-file", "-e", previous[1] + "^{commit}").Code == 0 &&
                    Ancestor(task.Main, previous[1], mainHead, stop))
                {
                    RequireCandidateDocuments(task.Main,ReadGit(task.Main,stop,"rev-parse",previous[1]+"^1").Trim(),previous[1],acceptance,stop);
                    ApprovedTaskEffect.Clear(effectFile);
                    return previous[1];
                }
            }
            if (Ancestor(task.Main, taskHead, mainHead, stop))
                throw new IOException("此任务没有待合入的提交。");

            string group = PrepareDeliveryGroup(task);
            string candidate = Path.Combine(group, "validation-" + Guid.NewGuid().ToString("N"));
            using (var directory = new LocalOperations.DirectoryLocks(group))
            {
                ReadGit(task.Main, stop, "-c", "worktree.useRelativePaths=false",
                    "worktree", "add", "--detach", "--", candidate, mainHead);
                try
                {
                    using (var checkout = new LocalOperations.DirectoryLocks(candidate))
                    {
                        RequireInstalledHooks(task, candidate, stop);
                        string expectedTree=ExpectedMergeTree(candidate,mainHead,taskHead,reviewedEffect,stop);
                        string message="Merge "+task.Branch.Substring(11)+" into "+TargetBranch(task.TargetRef);
                        Git(candidate,stop,true,"merge","--no-ff","--commit","--no-edit","-m",message,taskHead).Require();
                        RequireInstalledHooks(task,candidate,stop);
                        string stagedTree=ReadGit(candidate,stop,"write-tree").Trim();
                        if(stagedTree!=Tree(candidate,Head(candidate,stop),stop))
                        {
                            // Git can leave a merge hook's staged changes out of the first commit.
                            // Keep them in the tested candidate without invoking any hook twice.
                            ReadGit(candidate,stop,"commit","--amend","--no-edit","--cleanup=verbatim","--no-verify","--no-post-rewrite");
                        }
                        string tip = Head(candidate, stop);
                        string parents = ReadGit(candidate, stop, "show", "-s", "--format=%P", tip).Trim();
                        if (parents != mainHead + " " + taskHead || !Clean(candidate, stop))
                            throw new IOException("候选提交的父提交或工作区内容发生变化。");
                        RequireCandidateDocuments(candidate,mainHead,tip,acceptance,stop);
                        ValidateCandidate(candidate, checkCommand, stop);
                        RequireVerifiedCandidate(task,candidate,mainHead,taskHead,tip,stop);
                        if(uiAuditedTree!=null&&uiAuditedTree!=Tree(candidate,tip,stop))
                            throw new IOException("本地目标分支或 Git Hook 改变了待合入版本。运行页截图属于先前验收的任务工作树。请先把候选差异同步到任务目录，重新验收后再合入。");
                        bool hooksChanged=Tree(candidate,tip,stop)!=expectedTree;
                        bool manualChecks=acceptance!=null&&acceptance.Checks.Length>0;
                        if (hooksChanged||manualChecks)
                        {
                            if (approveCandidate==null)
                                throw new IOException(hooksChanged?"Git Hook 改变了验收候选。请核对实际差异并重新审批。":
                                    "候选已通过检查，仍需确认已约定的验收项。");
                            var reviewed=hooksChanged?ReadCandidateReview(task,candidate,mainHead,tip,stop):
                                new CandidateReview(task.TargetRef,mainHead,tip,null,approved.Files);
                            if (!approveCandidate(reviewed))throw new CandidateReviewDeclined();
                            RequireVerifiedCandidate(task,candidate,mainHead,taskHead,tip,stop);
                        }
                        // This receipt is usable only if its tested commit reached the registered ref.
                        File.WriteAllLines(receipt, new[] { taskHead, tip, task.TargetRef }, Utf8);
                        PublishTarget(task.Main, task.TargetRef, candidate, mainHead, tip, stop);
                        ApprovedTaskEffect.Clear(effectFile);
                        return tip;
                    }
                }
                finally
                {
                    // Only the freshly allocated validation worktree is disposable.
                    if (Same(Path.GetDirectoryName(candidate), group) && Directory.Exists(candidate) &&
                        (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) == 0)
                        Git(task.Main, CancellationToken.None, false, "worktree", "remove", "--force", "--", candidate);
                }
            }
        }
    }
}
