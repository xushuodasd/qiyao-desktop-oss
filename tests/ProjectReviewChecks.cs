using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class ProjectReviewChecks
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static void Blocked(Action action,string message){
        try{action();}
        catch(IOException){return;}
        throw new Exception(message);
    }
    internal static void Run(string directory){
        string data=Path.Combine(directory,"review-data"),root=Path.Combine(directory,"project"),app=Path.Combine(directory,"app");
        Directory.CreateDirectory(data);Directory.CreateDirectory(root);
        string a=Path.Combine(root,"a.txt"),b=Path.Combine(root,"b.txt"),created=Path.Combine(root,"new.txt");
        var initial=new byte[]{0xef,0xbb,0xbf,0x61,0x0d,0x0a};
        File.WriteAllBytes(a,initial);File.WriteAllText(b,"already dirty");
        var review=new ProjectReview(data,app);
        review.Record("task1","chat1",root,new[]{a},()=>{File.WriteAllText(a,"changed a");return null;});
        review.Command("task1","chat1",root,()=>{
            File.Delete(b);File.WriteAllText(created,"first output");return Task.FromResult<object>(null);
        }).GetAwaiter().GetResult();
        var fresh=new ProjectReview(data,app);
        var json=new JavaScriptSerializer();
        string recorded=json.Serialize(fresh.Read("task1","chat1",""));
        Check(recorded.Contains("modified")&&recorded.Contains("deleted")&&recorded.Contains("added"),"Include modifications, deletions and new files after restart");
        string view=json.Serialize(fresh.Read("task1","chat1","a.txt"));
        Check(view.Contains("a\\r\\n")&&view.Contains("changed a"),"Produce actual text before and after");
        Check(recorded.Contains("\"commandObserved\":true"),"Label changes observed during PowerShell");
        Blocked(()=>fresh.RevertPaths("task1","chat1",root,""),"Whole rollback must not silently include command-observed changes");
        var possible=fresh.RevertPaths("task1","chat1",root,"a.txt");
        File.AppendAllText(a,"later edit");
        Blocked(()=>fresh.Revert("task1","chat1",root,"a.txt",possible),"An externally edited file must block rollback");
        Check(File.ReadAllText(a)=="changed alater edit"&&!File.Exists(b)&&File.Exists(created),"Conflict must not partially roll back other files");
        File.WriteAllText(a,"changed a");
        fresh.Revert("task1","chat1",root,"a.txt",fresh.RevertPaths("task1","chat1",root,"a.txt"));
        Check(File.ReadAllBytes(a).SequenceEqual(initial),"Restore file byte for byte, including BOM and CRLF");
        Check(!File.Exists(b)&&File.Exists(created),"Single-file rollback must not change other project files");
        foreach(string path in new[]{"b.txt","new.txt"})
            fresh.Revert("task1","chat1",root,path,fresh.RevertPaths("task1","chat1",root,path));
        Check(File.ReadAllText(b)=="already dirty"&&!File.Exists(created)&&File.ReadAllBytes(a).SequenceEqual(initial),"Reviewed file rollbacks leave the original project state");

        fresh.Record("task2","chat1",root,new[]{a},()=>{File.WriteAllText(a,"new change");return null;});
        File.WriteAllText(a,"manual edit during task");
        fresh.Record("task2","chat1",root,new[]{a},()=>{File.WriteAllText(a,"combined");return null;});
        Check(json.Serialize(fresh.Read("task2","chat1","")).Contains("\"conflict\":true"),"Detect edits between two agent writes");
        Blocked(()=>fresh.RevertPaths("task2","chat1",root,"a.txt"),"A conflicted edit must not be offered for automatic rollback");

        fresh.Record("task3","chat1",root,new[]{a},()=>{
            var old=File.ReadAllBytes(a);
            File.WriteAllText(a,"simulated edit after replace");
            return new LocalOperations.RecordedMutation{Receipt="success",Written=Encoding.UTF8.GetBytes("agent output"),Replaced=old};
        });
        Blocked(()=>fresh.RevertPaths("task3","chat1",root,"a.txt"),"Bytes saved after the agent write must be protected");
        Blocked(()=>fresh.Forget("task3","another-chat"),"A different chat must not delete the journal");
        fresh.Forget("task3","chat1");
        Check(fresh.Read("task3","chat1","")==null,"Delete the owning chat's encrypted journal");

        var ignore=Path.Combine(root,".gitignore");
        File.WriteAllText(ignore,"a.txt");
        fresh.Command("task4","chat1",root,()=>{
            File.WriteAllText(ignore,"b.txt");return Task.FromResult<object>(null);
        }).GetAwaiter().GetResult();
        string ignoreChange=json.Serialize(fresh.Read("task4","chat1",""));
        Check(ignoreChange.Contains(".gitignore")&&!ignoreChange.Contains("\"path\":\"a.txt\"")&&!ignoreChange.Contains("\"path\":\"b.txt\""),
            "Ignore rule changes do not look like created or deleted files");

        fresh.Record("task5","chat1",root,new[]{a,b},()=>{
            File.WriteAllText(a,"tracked a");File.WriteAllText(b,"tracked b");return null;
        });
        var entire=fresh.RevertPaths("task5","chat1",root,"");
        File.AppendAllText(b,"external");
        Blocked(()=>fresh.Revert("task5","chat1",root,"",entire),"Conflict during whole rollback must prevent all changes");
        Check(File.ReadAllText(a)=="tracked a","No partial rollback when a later file conflicts");
        File.WriteAllText(b,"tracked b");
        fresh.Revert("task5","chat1",root,"",entire);
        Check(File.ReadAllText(a)=="simulated edit after replace"&&File.ReadAllText(b)=="already dirty","Restore all verified edits");
        CheckProjectPatch(directory);
        CheckGit(directory);
        Console.WriteLine("PASS project review persistence, exact rollback, command changes and external-edit protection");
    }
    static Map Edit(string path,string before,string after){return new Map{{"path",path},{"before",before},{"after",after}};}
    static Map Patch(params Map[] edits){return new Map{{"edits",edits}};}
    static void CheckProjectPatch(string directory){
        const string chat="patchchat",task="patchtask";
        string root=Path.Combine(directory,"patch-project"),data=Path.Combine(directory,"patch-data"),app=Path.Combine(directory,"patch-app");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root,"src"));
        string a=Path.Combine(root,"a.txt"),b=Path.Combine(root,"src","b.js"),outside=Path.Combine(directory,"external.txt");
        var originalA=new byte[]{0xef,0xbb,0xbf,0x61,0x0d,0x0a};
        File.WriteAllBytes(a,originalA);
        File.WriteAllText(b,"const message='old';\n",new UnicodeEncoding(false,true));
        var originalB=File.ReadAllBytes(b);
        File.WriteAllText(outside,"private");
        var local=new LocalOperations(data,app);
        var json=new JavaScriptSerializer();
        Func<string> version=()=> (string)((Map)json.DeserializeObject(json.Serialize(local.Status(chat))))["version"];
        var edits=Patch(Edit("a.txt","a\r\n","甲\r\n"),Edit("src/b.js","'old'","'new'"),Edit("src/b.js","message","greeting"));
        Blocked(()=>local.Run(chat,version(),"previewPatch",edits,(title,body)=>false),"A project must be selected");
        local.Folder(chat,root);
        local.Mode(chat,"full");
        int approvals=0;
        Func<string,string,bool> confirm=(title,body)=>{
            approvals++;
            Check(title=="批量修改文件"&&body.Contains("a.txt")&&body.Contains(@"src\b.js")&&body.Contains("+ 'new'"),
                "One approval identifies both targets and exact replacement excerpts");
            return true;
        };
        var preview=(Map)json.DeserializeObject(json.Serialize(local.Run(chat,version(),"previewPatch",edits,confirm)));
        Check(((string)preview["previewId"]).Length==64&&((object[])preview["files"]).Length==2&&approvals==0,
            "A read-only preview lists every target without approval");
        edits["previewId"]=preview["previewId"];
        AssertPatchUntouched(a,b,originalA,originalB,"Preview leaves both original files intact");
        Blocked(()=>local.Run(chat,version(),"applyPatch",Patch(Edit("a.txt","a","b"),Edit("src/b.js","missing","x")),confirm),
            "Reject the whole batch if a later match is missing");
        Blocked(()=>local.Run(chat,version(),"applyPatch",Patch(Edit("a.txt","a","b"),Edit("../external.txt","private","x")),confirm),
            "Reject traversal before approval even under full access");
        Blocked(()=>local.Run(chat,version(),"applyPatch",Patch(Edit("a.txt","a","b"),Edit(outside,"private","x")),confirm),
            "Reject absolute paths");
        Directory.CreateDirectory(Path.Combine(root,".git"));
        File.WriteAllText(Path.Combine(root,".git","HEAD.txt"),"internal");
        Blocked(()=>local.Run(chat,version(),"applyPatch",Patch(Edit(".git/HEAD.txt","internal","blocked")),confirm),
            "Reject Git administrative files");
        Check(approvals==0&&File.ReadAllText(outside)=="private","Invalid targets and matches never prompt or touch outside files");
        AssertPatchUntouched(a,b,originalA,originalB,"A malformed batch must not change an earlier file");

        var rejected=local.RunAsync(chat,version(),"applyPatch",edits,(title,body)=>Task.FromResult(false));
        try{rejected.GetAwaiter().GetResult();throw new Exception("Expected rejection to cancel the batch.");}
        catch(OperationCanceledException){}
        AssertPatchUntouched(a,b,originalA,originalB,"Declined confirmation leaves both files unchanged");

        File.AppendAllText(b,"manual",new UnicodeEncoding(false,false));
        Blocked(()=>local.Run(chat,version(),"applyPatch",edits,confirm),"Preview ID expires after an edit outside the target span");
        Check(approvals==0,"Stale previews fail before approval");
        File.WriteAllBytes(b,originalB);

        var decision=new TaskCompletionSource<bool>();
        var pending=local.RunAsync(chat,version(),"applyPatch",edits,(title,body)=>decision.Task);
        Check(!pending.IsCompleted,"The batch waits for one asynchronous approval");
        File.AppendAllText(b,"manual",new UnicodeEncoding(false,false));
        decision.SetResult(true);
        Blocked(()=>pending.GetAwaiter().GetResult(),"Later-file changes during approval must stop every write");
        Check(File.ReadAllBytes(a).SequenceEqual(originalA)&&File.ReadAllText(b).EndsWith("manual"),"Preserve external edits and all unaffected files");
        File.WriteAllBytes(b,originalB);

        pending=local.RunAsync(chat,version(),"applyPatch",edits,(title,body)=>{
            local.Mode(chat,"review");
            return Task.FromResult(true);
        });
        Blocked(()=>pending.GetAwaiter().GetResult(),"Grant changes during approval stop the entire batch");
        AssertPatchUntouched(a,b,originalA,originalB,"A stale grant preserves both files");

        int publications=0;
        try{
            local.Run(chat,version(),"applyPatch",edits,confirm,beforeMutation:()=>{
                if(++publications==2)throw new OperationCanceledException();
            });
            throw new Exception("Expected cancellation during publication.");
        }catch(OperationCanceledException){}
        Check(publications==2,"The cancellation was injected after one successful write");
        AssertPatchUntouched(a,b,originalA,originalB,"Cancellation rolls back already published replacements byte for byte");

        var review=new ProjectReview(data,app);
        Func<string[],Func<object>,object> recorder=(paths,write)=>review.Record(task,chat,root,paths,write,batchWrite:true);
        publications=0;
        Blocked(()=>local.Run(chat,version(),"applyPatch",edits,confirm,
            beforeMutation:()=>{if(++publications==2)File.AppendAllText(b,"external",new UnicodeEncoding(false,false));},
            record:recorder),"A mid-publication conflict rolls the batch back");
        Check(File.ReadAllBytes(a).SequenceEqual(originalA)&&File.ReadAllText(b).EndsWith("external"),
            "Publication rollback restores the earlier file while preserving concurrent edits");
        string failed=json.Serialize(review.Read(task,chat,""));
        Check(!failed.Contains("\"path\":\"a.txt\""),"Rolled-back writes do not appear in the project review");
        File.WriteAllBytes(b,originalB);
        review.Forget(task,chat);

        Blocked(()=>local.Run(chat,version(),"applyPatch",edits,confirm,record:(paths,write)=>{
            write();
            throw new IOException("simulated recorder failure");
        }),"If recording fails after writes, rollback the entire batch");
        AssertPatchUntouched(a,b,originalA,originalB,"A recording failure preserves both original files");

        string result=json.Serialize(local.Run(chat,version(),"applyPatch",edits,confirm,record:recorder));
        var actualB=File.ReadAllBytes(b);
        Check(result.Contains("\"applied\":true")&&result.Contains("a.txt")&&result.Contains("b.js")&&approvals==4,
            "A successful batch returns both file receipts and requires one approval, including in review mode");
        Check(File.ReadAllText(a)=="甲\r\n"&&File.ReadAllBytes(a).Take(3).SequenceEqual(originalA.Take(3))&&
            File.ReadAllText(b)=="const greeting='new';\n"&&actualB.Take(2).SequenceEqual(originalB.Take(2)),
            "Preserve both files' BOMs and line endings, and apply same-file edits in input order");
        var changes=review.RevertPaths(task,chat,root,"");
        Check(changes.Length==2&&review.Read(task,chat,"")!=null,"Both edited files appear in review without rename ambiguity");
        review.Revert(task,chat,root,"",changes);
        AssertPatchUntouched(a,b,originalA,originalB,"Project review can roll back the successful batch");
        Check(!Directory.EnumerateFiles(root,".qiyao-coding-*",SearchOption.AllDirectories).Any(),"Successful recovery leaves no transactional temp files");
        Console.WriteLine("PASS batch patch preview, approval, scope, version, conflict, atomic rollback and file encoding");
    }
    static void AssertPatchUntouched(string a,string b,byte[] originalA,byte[] originalB,string message){
        Check(File.ReadAllBytes(a).SequenceEqual(originalA)&&File.ReadAllBytes(b).SequenceEqual(originalB),message);
    }
    static string Git(string executable,string directory,string arguments){
        var start=new ProcessStartInfo(executable,"-c core.hooksPath=NUL "+arguments){
            WorkingDirectory=directory,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
        using(var process=Process.Start(start)){
            var output=process.StandardOutput.ReadToEnd();
            var error=process.StandardError.ReadToEnd();
            process.WaitForExit();
            if(process.ExitCode!=0)throw new Exception(error);
            return output.Trim();
        }
    }
    static void CheckGit(string directory){
        string git=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
            .Select(folder=>Path.Combine(Environment.GetFolderPath(folder),@"Git\cmd\git.exe"))
            .Concat(new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Programs\Git\cmd\git.exe")})
            .FirstOrDefault(File.Exists);
        if(git==null){Console.WriteLine("SKIP Git checks (Git for Windows unavailable)");return;}
        var repo=Path.Combine(directory,"git-review");
        Directory.CreateDirectory(repo);
        Git(git,repo,"init -q -b main");
        Git(git,repo,"config user.name QiyaoTest");
        Git(git,repo,"config user.email test@example.test");
        File.WriteAllText(Path.Combine(repo,"a.txt"),"initial a");
        Git(git,repo,"add a.txt");
        var initial=ProjectGit.ReviewCommit(repo);
        Check(initial.Files.SequenceEqual(new[]{"a.txt"})&&initial.Branch=="main","Confirm exact staged paths on an unborn branch");
        string seeded=ProjectGit.Commit(repo,"seed",initial);
        Check(Git(git,repo,"rev-parse HEAD")==seeded,"Create the initial commit on the approved branch");
        File.WriteAllText(Path.Combine(repo,"a.txt"),"reviewed on disk");
        var stage=ProjectGit.IndexReview(repo,"a.txt",true);
        File.WriteAllText(Path.Combine(repo,"a.txt"),"later on disk");
        Blocked(()=>ProjectGit.SetStaged(repo,stage,true),"Staging must verify content even if the porcelain status was unchanged");
        File.WriteAllText(Path.Combine(repo,"a.txt"),"staged a");
        Git(git,repo,"add a.txt");
        var reviewed=ProjectGit.ReviewCommit(repo);
        File.WriteAllText(Path.Combine(repo,"b.txt"),"not approved");
        Git(git,repo,"add b.txt");
        Blocked(()=>ProjectGit.Commit(repo,"unsafe",reviewed),"A newly staged file requires another confirmation");
        Git(git,repo,"restore --staged -- b.txt");
        Git(git,repo,"switch -q -c other");
        Blocked(()=>ProjectGit.Commit(repo,"unsafe",reviewed),"Switching to a branch at the same commit requires another confirmation");
        Git(git,repo,"switch -q main");
        File.WriteAllText(Path.Combine(repo,"a.txt"),"unstaged work");
        string committed=ProjectGit.Commit(repo,"approved",reviewed);
        Check(Git(git,repo,"show "+committed+":a.txt")=="staged a"&&File.ReadAllText(Path.Combine(repo,"a.txt"))=="unstaged work",
            "Commit the approved staged content without changing working files");
        Check(Git(git,repo,"status --porcelain").Contains("?? b.txt"),"Preserve another untracked file");
        var patchLocal=new LocalOperations(Path.Combine(directory,"git-patch-data"),Path.Combine(directory,"git-patch-app"));
        patchLocal.Folder("gitpatch",repo);
        var serializer=new JavaScriptSerializer();
        var grant=(Map)serializer.DeserializeObject(serializer.Serialize(patchLocal.Status("gitpatch")));
        patchLocal.Run("gitpatch",(string)grant["version"],"applyPatch",
            Patch(Edit("a.txt","unstaged work","revised a"),Edit("b.txt","not approved","revised b")),(title,body)=>true);
        Check(Git(git,repo,"rev-parse HEAD")==committed&&Git(git,repo,"diff --cached --name-only")==""&&
            Git(git,repo,"status --porcelain").Contains("?? b.txt"),"Applying a batch preserves HEAD and existing index state");
        var target=ProjectGit.Destination(repo);
        ProjectGit.AddWorktree(repo,target);
        Check(ProjectGit.Existing(repo,target)==target&&ProjectGit.Status(target)!=null,"Recognize a registered and reciprocal linked worktree");
        Blocked(()=>ProjectGit.Existing(repo,directory),"Reject an unregistered directory");
        Console.WriteLine("PASS exact staged commit, branch pinning and registered worktree");
    }
}
