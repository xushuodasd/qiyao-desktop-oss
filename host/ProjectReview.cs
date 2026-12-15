using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qiyao
{
    internal sealed class ProjectReview
    {
        internal const int FileLimit=2*1024*1024;
        const string Unavailable="!";
        const int CommandLimit=32*1024*1024, JournalLimit=36*1024*1024;
        readonly string storage,dataDir,appDir;
        readonly object gate=new object();
        readonly HashSet<string> activeRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        static readonly HashSet<string> Ignored=new HashSet<string>(new[]{".git","node_modules",".venv","__pycache__","obj","bin",".cache",".next"},Paths);

        public sealed class Change
        {
            public string Path {get;set;}
            public string Before {get;set;}
            public string After {get;set;}
            public bool Conflict {get;set;}
            public bool Restored {get;set;}
            public bool CommandObserved {get;set;}
            public string Related {get;set;}
        }
        public sealed class Journal
        {
            public string Chat {get;set;}
            public string Root {get;set;}
            public string RootIdentity {get;set;}
            public bool Pending {get;set;}
            public bool Incomplete {get;set;}
            public List<Change> Files {get;set;}
        }
        internal ProjectReview(string data,string app){
            dataDir=data;
            appDir=app;
            storage=Path.Combine(data,"project-reviews");
        }
        static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=55*1024*1024};}
        string JournalPath(string task){
            if(!Regex.IsMatch(task??"", @"\A[a-zA-Z0-9-]{1,80}\z"))throw new IOException("项目任务编号无效。");
            return Path.Combine(storage,task+".review");
        }
        Journal Load(string task,string chat,string root=null){
            string path=JournalPath(task);
            if(!File.Exists(path))return root==null?null:new Journal{Chat=chat,Root=root,RootIdentity=LocalOperations.CodingRootIdentity(root),Files=new List<Change>()};
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
            var saved=Json().Deserialize<Journal>(Encoding.UTF8.GetString(bytes));
            if(saved.Chat!=chat||(root!=null&&!Paths.Equals(saved.Root,root)))throw new IOException("请先打开任务原来的项目目录。");
            if(root!=null&&saved.RootIdentity!=LocalOperations.CodingRootIdentity(root))
                throw new IOException("项目目录已被替换，无法安全恢复任务变更。");
            return saved;
        }
        void Save(string task,Journal journal){
            Directory.CreateDirectory(storage);
            string path=JournalPath(task),temp=path+"."+Guid.NewGuid().ToString("N");
            string content=Json().Serialize(journal);
            if(content.Length>JournalLimit)throw new IOException("单次任务的项目变更记录已达到上限。");
            var bytes=ProtectedData.Protect(Encoding.UTF8.GetBytes(content),null,DataProtectionScope.CurrentUser);
            try{
                File.WriteAllBytes(temp,bytes);
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        static string Snapshot(string root,string path){
            var data=LocalOperations.ReviewBytes(root,path,FileLimit);
            return data==null?null:Convert.ToBase64String(data);
        }
        static string Relative(string root,string file){return file.Substring(root.TrimEnd('\\').Length+1);}
        static string Absolute(string root,string name){return LocalOperations.ReviewPath(root,Path.Combine(root,name));}
        static Dictionary<string,string> SnapshotFiles(string root,IEnumerable<string> paths){
            var result=new Dictionary<string,string>(Paths);
            foreach(string path in paths){
                string full=LocalOperations.ReviewPath(root,path);
                result[Relative(root,full)]=Snapshot(root,full);
            }
            return result;
        }
        Dictionary<string,string> ProjectSnapshot(string root,IEnumerable<string> previous=null){
            var paths=Scan(root);
            if(previous!=null)paths=paths.Concat(previous).Distinct(Paths);
            var snapshot=new Dictionary<string,string>(Paths);
            long size=0;
            foreach(string path in paths){
                if(snapshot.Count>=6000)throw new IOException("项目文件过多，无法跟踪此次 PowerShell 命令。请选择较小的项目目录。");
                string full=Path.Combine(root,path);
                if(Excluded(root,full))continue;
                full=LocalOperations.ReviewPath(root,full);
                FileAttributes attributes;
                try{attributes=File.GetAttributes(full);}
                catch(FileNotFoundException){continue;}
                catch(DirectoryNotFoundException){continue;}
                var data=(attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.System))!=0||new FileInfo(full).Length>FileLimit
                    ?Unavailable:Snapshot(root,full);
                size+=data==null?0:data.Length;
                if(size>CommandLimit)throw new IOException("项目的命令变更记录超过 32 MiB。请选择较小的项目目录。");
                snapshot[path]=data;
            }
            return snapshot;
        }
        bool Excluded(string root,string path){
            return LocalOperations.Inside(path,appDir)||
                (!LocalOperations.Inside(root,dataDir)&&LocalOperations.Inside(path,dataDir));
        }
        IEnumerable<string> Scan(string root){
            var folders=new Queue<string>();folders.Enqueue(root);
            int visited=0;
            while(folders.Count>0){
                string folder=folders.Dequeue();
                using(var hold=new LocalOperations.DirectoryLocks(folder)){
                    foreach(var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos()){
                        if(++visited>12000)throw new IOException("项目目录过大，无法在命令前记录变更。");
                        var attributes=entry.Attributes;
                        if(Ignored.Contains(entry.Name)||Excluded(root,entry.FullName))continue;
                        if((attributes&FileAttributes.Directory)!=0){
                            if((attributes&(FileAttributes.ReparsePoint|FileAttributes.System))==0)folders.Enqueue(entry.FullName);
                        }else yield return Relative(root,entry.FullName);
                    }
                }
            }
        }
        void Enter(string root){
            if(!activeRoots.Add(root))throw new IOException("同一项目还有操作在运行，请等待结束后重试。");
        }
        Journal Start(string task,string chat,string root){
            var journal=Load(task,chat,root);
            journal.Incomplete|=journal.Pending;
            journal.Pending=true;
            Save(task,journal);
            return journal;
        }
        void Finish(string task,Journal journal,Dictionary<string,string> before,Dictionary<string,string> after,
            string[] renamed=null,bool commandObserved=false,Dictionary<string,string> expected=null){
            string original=null,takenFrom=null;
            if(renamed!=null){
                takenFrom=Relative(journal.Root,renamed[0]);
                var prior=journal.Files.Find(file=>Paths.Equals(file.Path,takenFrom));
                original=prior!=null&&prior.Before==null&&prior.Related!=null?prior.Related:takenFrom;
            }
            foreach(var name in before.Keys.Union(after.Keys,Paths)){
                string old,current,produced;
                before.TryGetValue(name,out old);after.TryGetValue(name,out current);
                bool drift=expected!=null&&expected.TryGetValue(name,out produced)&&current!=produced;
                if(old==current&&!drift)continue;
                if(old==Unavailable||current==Unavailable){journal.Incomplete=true;continue;}
                var entry=journal.Files.Find(file=>Paths.Equals(file.Path,name));
                if(entry==null||entry.Restored){
                    if(entry!=null)journal.Files.Remove(entry);
                    entry=new Change{Path=name,Before=old};journal.Files.Add(entry);
                }else if(entry.After!=old)entry.Conflict=true;
                entry.Conflict|=drift;
                entry.CommandObserved|=commandObserved;
                entry.After=current;
                if(entry.Before==current&&!entry.Conflict)journal.Files.Remove(entry);
            }
            if(renamed!=null){
                string name=Relative(journal.Root,renamed[1]);
                string source,target;
                before.TryGetValue(takenFrom,out source);after.TryGetValue(name,out target);
                if(source!=null&&source==target){
                    var left=journal.Files.Find(file=>Paths.Equals(file.Path,original));
                    var right=journal.Files.Find(file=>Paths.Equals(file.Path,name));
                    if(left!=null&&right!=null&&left.After==null){
                        left.Related=right.Path;right.Related=left.Path;
                    }
                }
            }
            journal.Pending=false;Save(task,journal);
        }
        internal object Record(string task,string chat,string root,string[] paths,Func<object> action,bool batchWrite=false){
            lock(gate){
                Enter(root);
                try{
                    var before=SnapshotFiles(root,paths);
                    var journal=Start(task,chat,root);
                    object result=null;
                    bool completed=false;
                    try{
                        result=action();completed=true;
                        var mutation=result as LocalOperations.RecordedMutation;
                        return mutation==null?result:mutation.Receipt;
                    }finally{
                        Dictionary<string,string> expected=null;
                        var mutation=result as LocalOperations.RecordedMutation;
                        var batch=mutation==null?null:mutation.Batch;
                        if(mutation!=null){
                            expected=new Dictionary<string,string>(Paths);
                            if(batch!=null){
                                foreach(string path in paths){
                                    var edited=batch[path];
                                    var name=Relative(root,path);
                                    before[name]=Convert.ToBase64String(edited.Replaced);
                                    expected[name]=Convert.ToBase64String(edited.Written);
                                }
                            }else if(paths.Length==2){
                                expected[Relative(root,paths[0])]=null;
                                expected[Relative(root,paths[1])]=before[Relative(root,paths[0])];
                            }else{
                                var name=Relative(root,paths[0]);
                                before[name]=mutation.Replaced==null?null:Convert.ToBase64String(mutation.Replaced);
                                expected[name]=Convert.ToBase64String(mutation.Written);
                            }
                        }
                        Finish(task,journal,before,SnapshotFiles(root,paths),!batchWrite&&batch==null&&paths.Length==2?paths:null,
                            commandObserved:!completed,expected:expected);
                    }
                }finally{activeRoots.Remove(root);}
            }
        }
        internal async Task<object> Command(string task,string chat,string root,Func<Task<object>> run,bool requireSnapshot=false){
            lock(gate)Enter(root);
            try{
                Dictionary<string,string> before=null;
                try{before=await Task.Run(()=>ProjectSnapshot(root));}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
                if(requireSnapshot&&before==null)throw new IOException("无法记录归档前的项目差异，请先核对项目范围。");
                Journal journal;
                lock(gate){
                    journal=Start(task,chat,root);
                    if(before==null){
                        journal.Incomplete=true;
                        Save(task,journal);
                    }
                }
                object result=null;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo failure=null;
                try{result=await run();}
                catch(Exception error){failure=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);}
                Dictionary<string,string> after=null;
                if(before!=null){
                    try{after=await Task.Run(()=>ProjectSnapshot(root,before.Keys));}
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                }
                lock(gate){
                    if(after!=null)Finish(task,journal,before,after,commandObserved:true);
                    else{
                        journal.Pending=false;journal.Incomplete=true;Save(task,journal);
                    }
                }
                if(failure!=null)failure.Throw();
                return result;
            }finally{lock(gate)activeRoots.Remove(root);}
        }
        static string Text(string data){
            if(data==null)return null;
            try{
                using(var stream=new MemoryStream(Convert.FromBase64String(data)))
                using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true)){
                    string value=reader.ReadToEnd();
                    return value.Contains("\0")||value.Length>180000?null:value;
                }
            }catch(DecoderFallbackException){return null;}
        }
        internal object Read(string task,string chat,string path){
            lock(gate){
                var journal=Load(task,chat);
                if(journal==null)return null;
                if(path.Length>0){
                    var entry=journal.Files.Find(file=>Paths.Equals(file.Path,path));
                    if(entry==null)throw new IOException("这次任务没有修改该文件。");
                    string before=Text(entry.Before),after=Text(entry.After);
                    return new {path=entry.Path,before,after,binary=(entry.Before!=null&&before==null)||(entry.After!=null&&after==null)};
                }
                return new {root=journal.Root,pending=journal.Pending,incomplete=journal.Incomplete,
                    files=journal.Files.Select(file=>new {path=file.Path,status=file.Before==null?"added":file.After==null?"deleted":"modified",
                        conflict=file.Conflict,restored=file.Restored,related=file.Related,commandObserved=file.CommandObserved}).ToArray()};
            }
        }
        internal void Forget(string task,string chat){
            lock(gate){
                var journal=Load(task,chat);
                if(journal==null)return;
                if(activeRoots.Contains(journal.Root))throw new IOException("项目仍在运行，请先等待或停止任务。");
                File.Delete(JournalPath(task));
            }
        }
        List<Change> Select(Journal journal,string path){
            if(journal==null)throw new IOException("找不到此任务的项目变更。");
            var selected=path.Length==0?null:journal.Files.Find(file=>Paths.Equals(file.Path,path));
            var entries=journal.Files.Where(file=>!file.Restored&&(path.Length==0||Paths.Equals(file.Path,path)||
                (selected!=null&&Paths.Equals(file.Path,selected.Related)&&Paths.Equals(file.Related,selected.Path)))).ToList();
            if(entries.Count==0)throw new IOException("目前没有可回退的文件。");
            if(journal.Pending||journal.Incomplete)throw new IOException("任务有未完成核对的命令。请先确认当前项目状态。");
            if(entries.Any(file=>file.Conflict))throw new IOException("有文件在任务期间从外部发生变化，请先手动核对。");
            if(path.Length==0&&entries.Any(file=>file.CommandObserved))
                throw new IOException("有文件在 PowerShell 运行期间发生变化，请逐个核对并确认回退。");
            return entries;
        }
        internal string[] RevertPaths(string task,string chat,string root,string path){
            lock(gate){
                if(activeRoots.Contains(root))throw new IOException("项目仍在运行，请先等待或停止任务。");
                return Select(Load(task,chat,root),path).Select(file=>file.Path).ToArray();
            }
        }
        static void Put(string root,string relative,string expected,string next){
            string path=Absolute(root,relative),parent=Path.GetDirectoryName(path);
            LocalOperations.CheckReviewParents(root,parent,next!=null);
            var change=new LocalOperations.CodingChange{
                Path=relative,
                Expected=LocalOperations.CodingFingerprint(expected==null?null:Convert.FromBase64String(expected)),
                Replacement=next==null?null:Convert.FromBase64String(next)
            };
            var token=Guid.NewGuid().ToString("N");
            LocalOperations.PublishCodingFile(root,change,token,()=>{},()=>{},FileLimit);
            try{
                var backup=LocalOperations.CodingPublicationArtifact(root,relative,token,"recovery");
                LocalOperations.RemoveCodingArtifact(backup,change.Expected,FileLimit);
            }catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
        internal object Revert(string task,string chat,string root,string path,string[] confirmed){
            lock(gate){
                Enter(root);
                try{
                    var journal=Load(task,chat,root);
                    var entries=Select(journal,path);
                    if(!entries.Select(file=>file.Path).SequenceEqual(confirmed,Paths))throw new IOException("变更列表已变化，请重新确认。");
                    foreach(var file in entries){
                        if(Snapshot(root,Absolute(root,file.Path))!=file.After)throw new IOException(file.Path+" 已在任务结束后变化，回退已停止。");
                    }
                    var applied=new List<Change>();
                    try{
                        foreach(var file in entries){Put(root,file.Path,file.After,file.Before);applied.Add(file);file.Restored=true;}
                        Save(task,journal);
                    }catch{
                        var failed=new List<string>();
                        foreach(var file in applied.AsEnumerable().Reverse()){
                            try{Put(root,file.Path,file.Before,file.After);file.Restored=false;}
                            catch{failed.Add(file.Path);}
                        }
                        if(failed.Count>0)throw new IOException("撤销部分回退失败，请核对以下文件："+String.Join("、",failed));
                        throw;
                    }
                    return new {restored=applied.Count};
                }finally{activeRoots.Remove(root);}
            }
        }
    }
}
