using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Qiyao
{
    internal sealed partial class CodingWork
    {
        internal sealed class PublicationStep
        {
            public string Path {get;set;}
            public string Job {get;set;}
            public string Token {get;set;}
            public string Before {get;set;}
            public string After {get;set;}
            public string Phase {get;set;}
        }
        internal sealed class Publication
        {
            public string RootIdentity {get;set;}
            public bool Undo {get;set;}
            public PublicationStep[] Steps {get;set;}
        }

        static string CheckCodingRoot(Session run){
            string identity=LocalOperations.CodingRootIdentity(run.Root);
            if(!String.IsNullOrEmpty(run.RootIdentity)&&run.RootIdentity!=identity)
                throw new IOException("原项目目录已被替换，请恢复原目录后再处理子任务改动。");
            return identity;
        }
        string PublicationPath(Session run){return Path.Combine(Storage(run),"publication.json");}
        void SavePublication(Session run,Publication record){WriteRecord(PublicationPath(run),record);}

        internal Publication BeginPublication(Session run,Selection selected,bool undo){
            if(File.Exists(PublicationPath(run)))throw new IOException("请先恢复上次的工作树应用记录。");
            var record=new Publication{
                RootIdentity=CheckCodingRoot(run),Undo=undo,
                Steps=selected.Changes.Select((change,index)=>new PublicationStep{
                    Path=change.Path,Job=selected.Owners[index].Id,Token=Guid.NewGuid().ToString("N"),
                    Before=change.Expected,After=LocalOperations.CodingFingerprint(change.Replacement),Phase="pending"
                }).ToArray()
            };
            SavePublication(run,record);
            return record;
        }
        internal void PublishStep(Session run,Publication record,LocalOperations.CodingChange change,int index,Action beforeMove=null,Action afterMove=null){
            var step=record.Steps[index];
            LocalOperations.PublishCodingFile(run.Root,change,step.Token,()=>{
                step.Phase="prepared";
                SavePublication(run,record);
                if(beforeMove!=null)beforeMove();
            },()=>{
                if(afterMove!=null)afterMove();
                step.Phase="done";
                SavePublication(run,record);
            });
        }
        internal void Publish(Session run,Selection selected,bool undo){
            var record=BeginPublication(run,selected,undo);
            Exception error=null;
            try{
                for(int i=0;i<selected.Changes.Length;i++){
                    CheckCodingRoot(run);
                    PublishStep(run,record,selected.Changes[i],i);
                }
            }catch(Exception problem){error=problem;}
            RecoverPublication(run);
            if(error!=null)throw new IOException(error.Message+" "+(run.PublicationNotice??""),error);
        }
        // After an interruption, verify receipts and retain uncertain copies. This never rewrites a target file.
        void RecoverPublication(Session run){
            string filename=PublicationPath(run);
            if(!File.Exists(filename))return;
            var record=Json().Deserialize<Publication>(File.ReadAllText(filename,Utf8));
            if(record==null||record.Steps==null||record.RootIdentity!=CheckCodingRoot(run))
                throw new IOException("上次应用记录属于不同的项目目录，请核对后重试。");
            var unresolved=new List<string>();
            int confirmed=0;
            foreach(var step in record.Steps){
                var job=JobOf(run,step.Job);
                if(!job.Paths.Contains(step.Path,FileNames))throw new IOException("工作树恢复记录无效。");
                string staged=LocalOperations.CodingPublicationArtifact(run.Root,step.Path,step.Token,"tmp");
                string backup=LocalOperations.CodingPublicationArtifact(run.Root,step.Path,step.Token,"recovery");
                string displaced=LocalOperations.CodingPublicationArtifact(run.Root,step.Path,step.Token,"displaced");
                if(step.Phase=="prepared"){
                    try{
                        string actual=LocalOperations.CodingFingerprint(LocalOperations.CodingFileBytes(run.Root,step.Path));
                        string backupHash=LocalOperations.CodingArtifactHash(backup);
                        string stagedHash=LocalOperations.CodingArtifactHash(staged);
                        // Missing staging file proves a new file move. A replacement or deletion also needs the exact displaced original.
                        if(actual==step.After&&stagedHash==""&&(step.Before==""||backupHash==step.Before))
                            step.Phase="done";
                        else if(actual==step.Before&&backupHash==""&&!File.Exists(displaced))
                            step.Phase="skipped";
                        else step.Phase="unknown";
                    }catch(IOException){step.Phase="unknown";}
                    catch(UnauthorizedAccessException){step.Phase="unknown";}
                }
                if(step.Phase=="done"){
                    var owned=job.Applied??new string[0];
                    if(record.Undo)job.Applied=owned.Where(file=>!FileNames.Equals(file,step.Path)).ToArray();
                    else if(!owned.Contains(step.Path,FileNames))job.Applied=owned.Concat(new[]{step.Path}).ToArray();
                    confirmed++;
                }else if(step.Phase=="unknown"){
                    string copies=String.Join("、",new[]{backup,displaced,staged}.Where(File.Exists));
                    unresolved.Add(step.Path+(copies.Length==0?"":"（保留文件 "+copies+"）"));
                }
            }
            // Making resolved phases durable first makes recovery idempotent if cleanup itself is interrupted.
            SavePublication(run,record);
            run.PublicationNotice=confirmed==record.Steps.Length?null:
                "已确认 "+confirmed+" 个文件。其余文件未应用或需核对。"+(unresolved.Count==0?"":" 请核对 "+String.Join("、",unresolved)+"。");
            Persist(run);
            foreach(var step in record.Steps.Where(candidate=>candidate.Phase!="unknown")){
                try{
                    LocalOperations.RemoveCodingArtifact(LocalOperations.CodingPublicationArtifact(run.Root,step.Path,step.Token,"tmp"),step.After);
                    if(step.Phase=="done")
                        LocalOperations.RemoveCodingArtifact(LocalOperations.CodingPublicationArtifact(run.Root,step.Path,step.Token,"recovery"),step.Before);
                }catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
            File.Delete(filename);
        }
    }
}
