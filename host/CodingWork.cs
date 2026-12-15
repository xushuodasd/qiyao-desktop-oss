using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal sealed partial class CodingWork
    {
        internal sealed class Job{
            public string Id {get;set;}
            public string Label {get;set;}
            public string Prompt {get;set;}
            public string[] Paths {get;set;}
            public string Status {get;set;}
            public string Report {get;set;}
            public int[] Checks {get;set;}
            public bool CompleteCheckHistory {get;set;}
            public string[] Applied {get;set;}
            public string TreeIdentity {get;set;}
        }
        internal sealed class Session{
            public string Id {get;set;}
            public string Chat {get;set;}
            public string Root {get;set;}
            public string Head {get;set;}
            public string RootIdentity {get;set;}
            public bool SiblingWorktrees {get;set;}
            public string WorktreeGroup {get;set;}
            public string PublicationNotice {get;set;}
            public Job[] Jobs {get;set;}
        }
        internal sealed class Selection{
            internal string Root,Signature,Description;
            internal LocalOperations.CodingChange[] Changes;
            internal Job[] Owners;
        }
        readonly LocalOperations local;
        readonly string data;
        static readonly StringComparer FileNames=StringComparer.OrdinalIgnoreCase;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        const int CheckpointLimit=8*1024*1024;
        const string CheckpointSummaryPrefix="{\"nativeReusedReceiptCount\":";
        static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=100000,RecursionLimit=20};}

        internal CodingWork(string dataDir,LocalOperations localOperations){
            local=localOperations;
            data=Path.Combine(dataDir,"coding-work");
        }
        static string Small(string value,string name,int length){
            string result=(value??"").Trim();
            if(result.Length==0||result.Length>length||result.IndexOf('\0')>=0)throw new IOException("请检查"+name+"。");
            return result;
        }
        static string Identifier(string id){
            if(!Regex.IsMatch(id??"",@"\A[a-f0-9]{32}\z"))throw new IOException("无效的子任务编号。");
            return id;
        }
        static string Relative(string raw,bool isFile){
            string rel=Small(raw,"项目相对路径",170).Replace('\\','/');
            if(!isFile&&rel==".")return rel;
            if(rel.Split('/').Any(part=>part.Length==0||part=="."||part==".."||part.Equals(".git",StringComparison.OrdinalIgnoreCase)||
                part.Any(Char.IsControl)||part.EndsWith(".")||part.EndsWith(" ")||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                throw new IOException("请使用工作树内的相对路径。");
            if(isFile&&!LocalOperations.TextFile(rel))throw new IOException("子任务支持可审查的文本和源代码。");
            return rel;
        }
        internal static Job[] Parse(string raw){
            var jobs=Json().Deserialize<Job[]>(Small(raw,"任务列表",18000));
            if(jobs==null||jobs.Length==0||jobs.Length>3||jobs.Any(job=>job==null))throw new IOException("请指定 1–3 个子任务。");
            foreach(var job in jobs){
                job.Id=Guid.NewGuid().ToString("N");
                job.Label=Small(job.Label,"任务名称",60);
                job.Prompt=Small(job.Prompt,"任务说明",1600);
                job.Status="running";
                job.Report="";
                job.Checks=new int[0];
                job.CompleteCheckHistory=true;
                job.Applied=new string[0];
                if(job.Paths==null||job.Paths.Length==0||job.Paths.Length>12)throw new IOException("每个子任务可选择 1–12 个文件。");
                job.Paths=job.Paths.Select(path=>Relative(path,true)).Distinct(FileNames).ToArray();
            }
            return jobs;
        }
        string Storage(Session run){return Path.Combine(data,Identifier(run.Id));}
        static string Tree(Session run,Job job){
            var root=run.Root.TrimEnd('\\');
            var group=run.WorktreeGroup;
            if(String.IsNullOrEmpty(group))
                group=run.SiblingWorktrees?Path.GetDirectoryName(root):
                    String.IsNullOrEmpty(GitDefaults.WorktreeRoot)?GitDefaults.LegacyGroup(root):GitDefaults.Group(root);
            return Path.Combine(group,Identifier(run.Id).Substring(0,12)+"-"+Identifier(job.Id).Substring(0,8));
        }
        static string NamePath(Job job,string file,string phase){
            int index=Array.FindIndex(job.Paths,path=>FileNames.Equals(path,file));
            if(index<0)throw new IOException("子任务未获准修改此文件。");
            return job.Id+"-"+index+"-"+phase+".bin";
        }
        static byte[] Snapshot(string path){
            if(!File.Exists(path))return null;
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(input.Length>512*1024)throw new IOException("工作树审查记录不完整。");
                var bytes=new byte[input.Length];
                int offset=0,count;
                while(offset<bytes.Length&&(count=input.Read(bytes,offset,bytes.Length-offset))>0)offset+=count;
                if(offset!=bytes.Length)throw new IOException("工作树审查记录不完整。");
                return bytes;
            }
        }
        static string Text(byte[] content){
            if(content==null)return null;
            using(var memory=new MemoryStream(content,false))
            using(var reader=new StreamReader(memory,Utf8,true))
                return reader.ReadToEnd();
        }
        byte[] Base(Session run,Job job,string path){return Snapshot(Path.Combine(Storage(run),NamePath(job,path,"base")));}
        byte[] Draft(Session run,Job job,string path){
            return job.Status=="running"?LocalOperations.CodingFileBytes(Tree(run,job),path):
                Snapshot(Path.Combine(Storage(run),NamePath(job,path,"draft")));
        }
        void Persist(Session run){
            WriteRecord(Path.Combine(Storage(run),"run.json"),run);
        }
        static void WriteRecord(string file,object value){
            WriteAtomic(file,Utf8.GetBytes(Json().Serialize(value)));
        }
        static void WriteAtomic(string file,byte[] bytes){
            string temporary=Path.Combine(Path.GetDirectoryName(file),Guid.NewGuid().ToString("N")+".tmp");
            try{
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(bytes,0,bytes.Length);
                    stream.Flush(true);
                }
                if(File.Exists(file))File.Replace(temporary,file,null);
                else File.Move(temporary,file);
            }finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        string CheckpointPath(Session run,Job job){return Path.Combine(Storage(run),Identifier(job.Id)+"-checkpoint.dpapi");}
        static byte[] CheckpointContext(Session run,Job job){return Utf8.GetBytes("qiyao-coding-child\n"+run.Chat+"\n"+run.Id+"\n"+job.Id);}
        bool CanResume(Session run,Job job){
            return run.SiblingWorktrees&&!String.IsNullOrEmpty(job.TreeIdentity)&&
                (job.Status=="running"||job.Status=="paused")&&File.Exists(CheckpointPath(run,job));
        }
        internal void SaveCheckpoint(Session run,Job job,string json,int? reusedReceiptCount=null){
            if(!run.SiblingWorktrees||job.Status!="running")throw new IOException("此子任务无法保存进度。");
            if(json==null||json.Length<2||json[0]!='{'||json[json.Length-1]!='}'||
                json.Length>CheckpointLimit||Utf8.GetByteCount(json)>CheckpointLimit||json.StartsWith(CheckpointSummaryPrefix,StringComparison.Ordinal))
                throw new IOException("子任务进度记录无效或超出存储限制。");
            if(reusedReceiptCount.HasValue){
                if(reusedReceiptCount.Value<0)throw new IOException("子任务检查回执复用次数无效。");
                // Store the count in the same authenticated write as the tool receipts.
                json=CheckpointSummaryPrefix+reusedReceiptCount.Value.ToString(CultureInfo.InvariantCulture)+
                    (json=="{}"?"}":","+json.Substring(1));
            }
            WriteAtomic(CheckpointPath(run,job),ProtectedData.Protect(Utf8.GetBytes(json),CheckpointContext(run,job),DataProtectionScope.CurrentUser));
        }
        string ReadCheckpoint(Session run,Job job,out int? reusedReceiptCount){
            var encrypted=LocalOperations.ReadOrdinaryBytes(CheckpointPath(run,job),CheckpointLimit+64*1024);
            var plaintext=ProtectedData.Unprotect(encrypted,CheckpointContext(run,job),DataProtectionScope.CurrentUser);
            if(plaintext.Length>CheckpointLimit+64)throw new IOException("子任务进度超出存储限制。");
            string json=Utf8.GetString(plaintext);
            reusedReceiptCount=null;
            if(!json.StartsWith(CheckpointSummaryPrefix,StringComparison.Ordinal))return json;
            int markerEnd=json.IndexOfAny(new[]{',','}'},CheckpointSummaryPrefix.Length),count;
            if(markerEnd<0||!Int32.TryParse(json.Substring(CheckpointSummaryPrefix.Length,markerEnd-CheckpointSummaryPrefix.Length),
                NumberStyles.None,CultureInfo.InvariantCulture,out count))
                throw new IOException("子任务检查回执复用次数无效。");
            reusedReceiptCount=count;
            return json[markerEnd]==','?"{"+json.Substring(markerEnd+1):"{}";
        }
        object CheckSummary(Session run,Job job){
            var exitCodes=job.Checks??new int[0];
            // Older releases kept only the first eight exit codes.
            int? executionCount=job.CompleteCheckHistory||(job.Checks!=null&&exitCodes.Length<8)?(int?)exitCodes.Length:null;
            int? reusedReceiptCount=job.CompleteCheckHistory?(int?)0:null;
            if(File.Exists(CheckpointPath(run,job))){
                try{ReadCheckpoint(run,job,out reusedReceiptCount);}
                catch(IOException){reusedReceiptCount=null;}
                catch(CryptographicException){reusedReceiptCount=null;}
                catch(UnauthorizedAccessException){reusedReceiptCount=null;}
                catch(ArgumentException){reusedReceiptCount=null;}
            }
            return new {executionCount,exitCodes,reusedReceiptCount};
        }
        internal string Resume(Session run,Job job,string root,CancellationToken stop){
            if(!String.Equals(root,run.Root,StringComparison.OrdinalIgnoreCase)||!CanResume(run,job))
                throw new IOException("请打开原任务工作树并选择具有已保存进度的子任务。");
            if(!CodingTaskGit.IsTask(root)||CodingGit.Head(root,stop)!=run.Head)
                throw new IOException("任务工作树或提交已变化，无法继续此子任务。");
            CheckCodingRoot(run);
            string child=Tree(run,job);
            if(LocalOperations.CodingRootIdentity(child)!=job.TreeIdentity||!CodingGit.MatchesDetachedChild(root,child,run.Head,stop))
                throw new IOException("子任务工作树或提交已变化，无法继续。");
            if(job.Status=="paused"&&job.Paths.Any(path=>LocalOperations.CodingFingerprint(Draft(run,job,path))!=
                LocalOperations.CodingFingerprint(LocalOperations.CodingFileBytes(child,path))))
                throw new IOException("暂停后子任务文件已变化，请核对工作树。");
            int? reusedReceiptCount;
            string json=ReadCheckpoint(run,job,out reusedReceiptCount);
            stop.ThrowIfCancellationRequested();
            // The previously paused job becomes writable only once the native owner is installed.
            var previousStatus=job.Status;
            job.Status="running";
            try{Persist(run);}catch{job.Status=previousStatus;throw;}
            return json;
        }
        internal Session Create(string chat,string root,string head,Job[] jobs,CancellationToken stop){
            if(CodingGit.Head(root,stop)!=head)throw new IOException("项目提交已变化，请重新确认。");
            var run=new Session{Id=Guid.NewGuid().ToString("N"),Chat=chat,Root=root,Head=head,
                RootIdentity=LocalOperations.CodingRootIdentity(root),SiblingWorktrees=CodingTaskGit.IsTask(root),Jobs=jobs};
            run.WorktreeGroup=run.SiblingWorktrees?CodingTaskGit.ChildGroup(root,stop):GitDefaults.Group(root);
            GitDefaults.EnsureManagedRoot(run.WorktreeGroup);
            string store=Storage(run);
            Directory.CreateDirectory(store);
            var prepared=new List<Job>();
            try{
                foreach(var job in jobs){
                    stop.ThrowIfCancellationRequested();
                    foreach(var file in job.Paths)LocalOperations.CodingFileBytes(root,file);
                    string child=Tree(run,job);
                    CodingGit.AddWorktree(root,child,head,run.SiblingWorktrees,stop);
                    prepared.Add(job);
                    job.TreeIdentity=LocalOperations.CodingRootIdentity(child);
                    foreach(var file in job.Paths){
                        var bytes=LocalOperations.CodingFileBytes(child,file);
                        if(bytes!=null){
                            Text(bytes);
                            File.WriteAllBytes(Path.Combine(store,NamePath(job,file,"base")),bytes);
                        }
                    }
                }
                Persist(run);
                return run;
            }catch{
                foreach(var job in prepared){
                    CodingGit.RemovePreparedChild(root,Tree(run,job),head);
                    foreach(var file in job.Paths)File.Delete(Path.Combine(store,NamePath(job,file,"base")));
                }
                Directory.Delete(store);
                throw;
            }
        }
        internal Session Load(string chat,string id){
            string record=Path.Combine(data,Identifier(id),"run.json");
            if(!File.Exists(record))throw new IOException("找不到这批子任务。");
            var run=Json().Deserialize<Session>(File.ReadAllText(record,Utf8));
            if(run==null||run.Id!=id||run.Chat!=chat)throw new IOException("当前对话无权访问该子任务。");
            return run;
        }
        internal static Job JobOf(Session run,string id){
            var job=run.Jobs.FirstOrDefault(candidate=>candidate.Id==id);
            if(job==null)throw new IOException("找不到这项子任务。");
            return job;
        }
        internal object FileOperation(Session run,Job job,string operation,Map args,Action beforeMutation=null){
            if(job.Status!="running")throw new IOException("子任务已结束。");
            bool writing=operation=="write"||operation=="edit";
            bool directory=operation=="list"||operation=="searchText";
            if(!writing&&!directory&&operation!="read"&&operation!="rule"&&operation!="readLines")throw new IOException("不支持该工作树操作。");
            object raw;
            string path=Relative(args.TryGetValue("path",out raw)?raw as string:"",!directory);
            if(operation=="rule"){
                int slash=path.LastIndexOf('/');
                if(slash>=0&&!job.Paths.Any(file=>file.StartsWith(path.Substring(0,slash+1),StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("项目规则不属于此子任务获准修改的目录。");
                return LocalOperations.ReadProjectRule(Tree(run,job),path);
            }
            if(writing&&!job.Paths.Contains(path,FileNames))throw new IOException("请使用批准的文件路径。");
            args["path"]=path;
            return local.RunCodingWorktree(Tree(run,job),operation,args,beforeMutation);
        }
        internal string CommandFolder(Session run,Job job){
            if(job.Status!="running")throw new IOException("子任务已结束。");
            return Tree(run,job);
        }
        internal object Finish(Session run,Job job,string status,string report){
            if(job.Status=="running"){
                if(status!="done"&&status!="failed"&&status!="cancelled"&&(status!="paused"||!CanResume(run,job)))
                    throw new IOException("不支持该子任务状态或没有已保存的进度。");
                foreach(var file in job.Paths){
                    var bytes=LocalOperations.CodingFileBytes(Tree(run,job),file);
                    string draft=Path.Combine(Storage(run),NamePath(job,file,"draft"));
                    if(bytes!=null)WriteAtomic(draft,bytes);
                    else File.Delete(draft);
                }
                string previousReport=job.Report;
                job.Status=status;
                job.Report=report.Length<=2500?report:report.Substring(0,2500);
                try{Persist(run);}catch{job.Status="running";job.Report=previousReport;throw;}
            }
            return new {status=job.Status,checks=job.Checks,checkSummary=CheckSummary(run,job),files=job.Paths.Where(file=>
                LocalOperations.CodingFingerprint(Base(run,job,file))!=LocalOperations.CodingFingerprint(Draft(run,job,file))).ToArray()};
        }
        internal void RecordCheck(Session run,Job job,int exitCode){
            var previous=job.Checks??new int[0];
            job.CompleteCheckHistory=job.CompleteCheckHistory||(job.Checks!=null&&previous.Length<8);
            job.Checks=previous.Concat(new[]{exitCode}).ToArray();
            Persist(run);
        }
        object Details(Session run,Job job,string file,string[] duplicates){
            var before=Base(run,job,file);
            var after=Draft(run,job,file);
            string original=LocalOperations.CodingFingerprint(before),draft=LocalOperations.CodingFingerprint(after);
            if(original==draft)return null;
            var target=LocalOperations.CodingFingerprint(LocalOperations.CodingFileBytes(run.Root,file));
            bool applied=(job.Applied??new string[0]).Contains(file,FileNames);
            return new {path=file,added=before==null,deleted=after==null,applied,
                conflict=target!=(applied?draft:original),overlap=duplicates.Contains(file,FileNames)};
        }
        internal object Review(Session run,string jobId,string path,bool active=false){
            RecoverPublication(run);
            if(path.Length>0){
                var job=JobOf(run,jobId);
                path=Relative(path,true);
                var before=Base(run,job,path);
                var after=Draft(run,job,path);
                return new {path,before=Text(before),after=Text(after)};
            }
            var duplicates=run.Jobs.SelectMany(job=>job.Paths.Where(file=>
                LocalOperations.CodingFingerprint(Base(run,job,file))!=
                LocalOperations.CodingFingerprint(Draft(run,job,file))))
                .GroupBy(file=>file,FileNames).Where(group=>group.Count()>1).Select(group=>group.Key).ToArray();
            return new {id=run.Id,root=run.Root,head=run.Head,publicationNotice=run.PublicationNotice,jobs=run.Jobs.Select(job=>new {
                id=job.Id,label=job.Label,report=job.Report,checks=job.Checks,status=job.Status=="running"&&!active?"interrupted":job.Status,
                resumable=!active&&CanResume(run,job),checkSummary=CheckSummary(run,job),
                files=job.Paths.Select(file=>Details(run,job,file,duplicates)).Where(value=>value!=null).ToArray()
            }).ToArray()};
        }
        internal Selection Select(Session run,string jobId,string path,bool undo){
            RecoverPublication(run);
            CheckCodingRoot(run);
            if(CodingGit.Head(run.Root,CancellationToken.None)!=run.Head)
                throw new IOException("原项目已切换提交，请切回发起任务时的版本再确认。");
            var jobs=jobId.Length>0?new[]{JobOf(run,jobId)}:run.Jobs;
            var changes=new List<LocalOperations.CodingChange>();
            var owners=new List<Job>();
            var fingerprints=new List<string>();
            var seen=new HashSet<string>(FileNames);
            foreach(var job in jobs.Where(candidate=>candidate.Status=="done")){
                if(path.Length>0&&!job.Paths.Contains(path,FileNames))throw new IOException("文件不在此次审查范围内。");
                foreach(var file in job.Paths.Where(file=>path.Length==0||FileNames.Equals(path,file))){
                    byte[] before=Base(run,job,file),after=Draft(run,job,file);
                    string original=LocalOperations.CodingFingerprint(before),draft=LocalOperations.CodingFingerprint(after);
                    if(original==draft)continue;
                    bool applied=(job.Applied??new string[0]).Contains(file,FileNames);
                    if(!undo&&!seen.Add(file))throw new IOException("多个子任务修改了同一文件，请逐项审查。"+file);
                    if(applied!=undo)continue;
                    string current=LocalOperations.CodingFingerprint(LocalOperations.CodingFileBytes(run.Root,file));
                    if(current!=(undo?draft:original))throw new IOException("工作目录已有其他修改，请先核对该文件。"+file);
                    changes.Add(new LocalOperations.CodingChange{Path=file,Expected=current,Replacement=undo?before:after});
                    owners.Add(job);
                    fingerprints.Add(job.Id+"\t"+file+"\t"+original+"\t"+draft);
                }
            }
            if(changes.Count==0)throw new IOException(undo?"没有可回退的文件。":"没有可应用的文件。");
            return new Selection{Root=run.Root,Description=run.Root+"\n\n"+String.Join("\n",changes.Select(change=>change.Path)),
                Signature=LocalOperations.CodingFingerprint(Utf8.GetBytes(String.Join("\n",fingerprints))),Changes=changes.ToArray(),Owners=owners.ToArray()};
        }
    }
}
