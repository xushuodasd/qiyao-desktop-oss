using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using Qiyao;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static class CodingWorkChecks
{
    static readonly CancellationToken Running=CancellationToken.None;
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    const string First="Write-Output 'first'\n",Second="Write-Output 'second'\n";
    static void Check(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    static void Refused(Action action){
        try{action();}catch(IOException){return;}
        throw new InvalidOperationException("Expected the coding-work operation to be refused.");
    }
    static string Git(string executable,string root,string arguments){
        var info=new ProcessStartInfo(executable,arguments){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        using(var p=Process.Start(info)){
            string response=p.StandardOutput.ReadToEnd();
            string error=p.StandardError.ReadToEnd();
            if(!p.WaitForExit(20000)||p.ExitCode!=0)throw new IOException(error);
            return response;
        }
    }
    static void Write(CodingWork work,CodingWork.Session run,CodingWork.Job job,string path,string text){
        work.FileOperation(run,job,"write",new Map{{"path",path},{"text",text}});
    }
    static void ScopedRules(CodingWork work,string root,string data)
    {
        var jobs=CodingWork.Parse("[{\"label\":\"left\",\"prompt\":\"left\",\"paths\":[\"left/task.ps1\"]},"+
            "{\"label\":\"right\",\"prompt\":\"right\",\"paths\":[\"right/task.ps1\"]}]");
        var run=work.Create("rule-fixture",root,CodingGit.Head(root,Running),jobs,Running);
        string left=Json.Serialize(work.FileOperation(run,jobs[0],"rule",new Map{{"path","left/AGENTS.md"}}));
        string right=Json.Serialize(work.FileOperation(run,jobs[1],"rule",new Map{{"path","right/AGENTS.md"}}));
        string global=Json.Serialize(work.FileOperation(run,jobs[1],"rule",new Map{{"path","AGENTS.md"}}));
        Check(left.Contains("left rule")&&left.Contains("\"scope\":\"left\"")&&
            right.Contains("right rule")&&global.Contains("root rule")&&global.Contains("\"scope\":\".\"")&&global.Contains("\"sha256\":"),
            "Project rules must return their own worktree bytes, scoped path and version.");
        Refused(()=>work.FileOperation(run,jobs[0],"rule",new Map{{"path","right/AGENTS.md"}}));
        Refused(()=>work.FileOperation(run,jobs[0],"rule",new Map{{"path","../AGENTS.md"}}));
        Refused(()=>LocalOperations.ReadProjectRule(root,"left/../AGENTS.md"));
        Refused(()=>LocalOperations.ReadProjectRule(root,"left/task.ps1"));
        Check(Json.Serialize(LocalOperations.ReadProjectRule(root,"absent/AGENTS.md"))=="{\"rule\":null}",
            "An absent rule must be distinguishable from an invalid path.");
        string outside=Path.Combine(data,"outside-rules"),junction=Path.Combine(root,"rule-link");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside,"AGENTS.md"),"outside rule");
        var link=new ProcessStartInfo("cmd.exe","/d /c mklink /J \""+junction+"\" \""+outside+"\""){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        using(var process=Process.Start(link)){
            Check(process.WaitForExit(10000)&&process.ExitCode==0,"Cannot create rule junction fixture.");
        }
        try{Refused(()=>LocalOperations.ReadProjectRule(root,"rule-link/AGENTS.md"));}
        finally{Directory.Delete(junction);}
        Console.WriteLine("PASS native AGENTS.md scope, worktree separation, absence, traversal and junction refusal");
    }
    internal static void Run(string data){
        string git=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Git\cmd\git.exe");
        if(!File.Exists(git)){Console.WriteLine("Coding worktrees skipped: Git for Windows is unavailable.");return;}
        string root=Path.Combine(data,"repository"),store=Path.Combine(data,"store");
        Directory.CreateDirectory(root);Directory.CreateDirectory(store);
        Git(git,root,"init -q");
        File.WriteAllText(Path.Combine(root,"first.ps1"),"old first\n");
        File.WriteAllText(Path.Combine(root,"second.ps1"),"old second\n");
        File.WriteAllText(Path.Combine(root,"personal.txt"),"committed\n");
        File.WriteAllText(Path.Combine(root,"AGENTS.md"),"root rule\n");
        foreach(string directory in new[]{"left","right"}){
            string path=Path.Combine(root,directory);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path,"AGENTS.md"),directory+" rule\n");
            File.WriteAllText(Path.Combine(path,"task.ps1"),"");
        }
        Git(git,root,"add .");
        Git(git,root,"-c user.email=fixture@example.invalid -c user.name=Fixture commit -qm fixture");
        File.WriteAllText(Path.Combine(root,"personal.txt"),"user change\n");
        Git(git,root,"add personal.txt");
        string staged=Git(git,root,"diff --cached --name-only");

        var work=new CodingWork(store,new LocalOperations(store,Path.Combine(data,"app")));
        ScopedRules(work,root,data);
        var jobs=CodingWork.Parse("[{\"label\":\"first\",\"prompt\":\"test first\",\"paths\":[\"first.ps1\",\"created.txt\"]},{\"label\":\"second\",\"prompt\":\"test second\",\"paths\":[\"second.ps1\"]}]");
        var run=work.Create("chat-fixture",root,CodingGit.Head(root,Running),jobs,Running);
        Check(work.CommandFolder(run,jobs[0])!=work.CommandFolder(run,jobs[1]),"Jobs need separate Git worktrees");
        Refused(()=>Write(work,run,jobs[0],"second.ps1","forbidden"));
        Refused(()=>Write(work,run,jobs[0],"../first.ps1","forbidden"));
        Refused(()=>Write(work,run,jobs[0],".git/config","forbidden"));
        Refused(()=>work.Load("unrelated-chat",run.Id));
        Write(work,run,jobs[0],"first.ps1",First);
        Write(work,run,jobs[0],"created.txt","new\n");
        Write(work,run,jobs[1],"second.ps1",Second);
        Check(File.ReadAllText(Path.Combine(root,"first.ps1"))=="old first\n","Worktree mutation escaped to main directory");
        Check(File.ReadAllText(Path.Combine(work.CommandFolder(run,jobs[1]),"first.ps1"))=="old first\n","Parallel worktree mutations leaked");
        object result=ProjectCommand.Run(work.CommandFolder(run,jobs[0]),@"Get-Content -LiteralPath .\first.ps1 -Raw",Running);
        var output=Json.Deserialize<Map>(Json.Serialize(result));
        Check((int)output["exitCode"]==0&&((string)output["stdout"]).Trim()==First.Trim(),
            "Real PowerShell command must read the edited file in the worktree. " + output["stderr"]);
        work.RecordCheck(run,jobs[0],(int)output["exitCode"]);
        using(var stop=new CancellationTokenSource()){
            stop.CancelAfter(200);
            try{ProjectCommand.Run(work.CommandFolder(run,jobs[1]),"Start-Sleep -Seconds 30",stop.Token);throw new Exception("Expected cancellation");}
            catch(OperationCanceledException){}
        }
        string firstTree=work.CommandFolder(run,jobs[0]);
        work.Finish(run,jobs[0],"done","first complete");
        work.Finish(run,jobs[1],"done","second complete");
        File.WriteAllText(Path.Combine(firstTree,"first.ps1"),"external worktree change\n");
        var persisted=work.Load("chat-fixture",run.Id);
        string review=Json.Serialize(work.Review(persisted,jobs[0].Id,"first.ps1"));
        Check(review.Contains("old first")&&review.Contains("Write-Output")&&!review.Contains("external worktree change"),"Review draft must remain immutable");
        Check(persisted.Jobs[0].Checks.SequenceEqual(new[]{0}),"Real check receipt must persist");
        var apply=work.Select(persisted,"","",false);
        Check(apply.Changes.Length==3,"Expected two modifies and one new file");
        work.Publish(persisted,apply,false);
        Check(File.ReadAllText(Path.Combine(root,"first.ps1"))==First&&File.ReadAllText(Path.Combine(root,"second.ps1"))==Second,"Expected worktree changes in main after explicit apply");
        Check(File.ReadAllText(Path.Combine(root,"personal.txt"))=="user change\n"&&Git(git,root,"diff --cached --name-only")==staged,"Existing staged edits were not preserved");
        var undoOne=work.Select(persisted,jobs[0].Id,"first.ps1",true);
        work.Publish(persisted,undoOne,true);
        Check(File.ReadAllText(Path.Combine(root,"first.ps1"))=="old first\n","Could not undo one file");
        var undoAll=work.Select(persisted,"","",true);
        work.Publish(persisted,undoAll,true);
        Check(!File.Exists(Path.Combine(root,"created.txt"))&&File.ReadAllText(Path.Combine(root,"second.ps1"))=="old second\n","Could not undo all changes");

        File.WriteAllText(Path.Combine(root,"first.ps1"),"concurrent main change\n");
        Refused(()=>work.Select(persisted,jobs[0].Id,"first.ps1",false));
        Check(File.ReadAllText(Path.Combine(root,"first.ps1"))=="concurrent main change\n","External main changes were not preserved");
        File.WriteAllText(Path.Combine(root,"created.txt"),"new\n");
        Refused(()=>work.Select(persisted,jobs[0].Id,"created.txt",true));
        Check(File.Exists(Path.Combine(root,"created.txt")),"An identical user-owned file must not be treated as an applied draft");
        var overlapping=CodingWork.Parse("[{\"label\":\"A\",\"prompt\":\"edit\",\"paths\":[\"second.ps1\"]},{\"label\":\"B\",\"prompt\":\"edit\",\"paths\":[\"second.ps1\"]}]");
        var two=work.Create("chat-fixture",root,run.Head,overlapping,Running);
        Write(work,two,overlapping[0],"second.ps1",First);
        Write(work,two,overlapping[1],"second.ps1",Second);
        work.Finish(two,overlapping[0],"done","");
        work.Finish(two,overlapping[1],"done","");
        Check(Json.Serialize(work.Review(two,"","")).Contains("\"overlap\":true"),"Overlapping paths need explicit conflict display");
        Refused(()=>work.Select(two,"","",false));
        var interrupted=CodingWork.Parse("[{\"label\":\"interrupted\",\"prompt\":\"draft\",\"paths\":[\"draft.txt\"]}]");
        var stopped=work.Create("chat-fixture",root,run.Head,interrupted,Running);
        Write(work,stopped,interrupted[0],"draft.txt","draft survives stop\n");
        work.Finish(stopped,interrupted[0],"cancelled","interrupted");
        var reopened=work.Load("chat-fixture",stopped.Id);
        Check(Json.Serialize(work.Review(reopened,interrupted[0].Id,"draft.txt")).Contains("draft survives stop"),"Cancelled edits must remain available for review");
        Refused(()=>work.Select(reopened,"","",false));
        var publications=CodingWork.Parse("[{\"label\":\"recover\",\"prompt\":\"verify disk journal\",\"paths\":[\"second.ps1\",\"recovered.txt\"]}]");
        var recovering=work.Create("chat-fixture",root,run.Head,publications,Running);
        var publicationJob=publications[0];
        Write(work,recovering,publicationJob,"second.ps1",Second);
        Write(work,recovering,publicationJob,"recovered.txt","recovered creation\n");
        work.Finish(recovering,publicationJob,"done","ready");
        var recoveryPlan=work.Select(recovering,"","",false);
        var journal=work.BeginPublication(recovering,recoveryPlan,false);
        // Simulate an abrupt exit after replacing the file, before the receipt or subsequent files.
        Refused(()=>work.PublishStep(recovering,journal,recoveryPlan.Changes[0],0,null,()=>{throw new IOException("crashed after write");}));
        Check(File.ReadAllText(Path.Combine(root,"second.ps1"))==Second&&!File.Exists(Path.Combine(root,"recovered.txt")),"Crash fixture must have only one target write");
        var recovered=work.Load("chat-fixture",recovering.Id);
        string reviewRecovered=Json.Serialize(work.Review(recovered,"",""));
        Check(recovered.Jobs[0].Applied.SequenceEqual(new[]{"second.ps1"})&&reviewRecovered.Contains("已确认 1 个文件"),"Interrupted replacement must be verified, and pending files must stay untouched");
        work.Publish(recovered,work.Select(recovered,"","",true),true);
        Check(File.ReadAllText(Path.Combine(root,"second.ps1"))=="old second\n","Recovered edit must have a usable undo");
        recoveryPlan=work.Select(recovered,publicationJob.Id,"recovered.txt",false);
        journal=work.BeginPublication(recovered,recoveryPlan,false);
        Refused(()=>work.PublishStep(recovered,journal,recoveryPlan.Changes[0],0,null,()=>{throw new IOException("crashed after new file move");}));
        var newRecovered=work.Load("chat-fixture",recovering.Id);
        work.Review(newRecovered,"","");
        Check(newRecovered.Jobs[0].Applied.SequenceEqual(new[]{"recovered.txt"}),"Interrupted new file must be matched to its consumed staging file");
        work.Publish(newRecovered,work.Select(newRecovered,"","",true),true);
        Check(!File.Exists(Path.Combine(root,"recovered.txt")),"Recovered creation must have a usable undo");

        var conflictPlan=work.Select(newRecovered,publicationJob.Id,"second.ps1",false);
        var conflictJournal=work.BeginPublication(newRecovered,conflictPlan,false);
        Refused(()=>work.PublishStep(newRecovered,conflictJournal,conflictPlan.Changes[0],0,()=>{
            var stagedUser=Path.Combine(root,"user-replacement.tmp");
            File.WriteAllText(stagedUser,"external during application\n");
            File.Replace(stagedUser,Path.Combine(root,"second.ps1"),null);
        }));
        var conflicted=work.Load("chat-fixture",recovering.Id);
        string conflictNotice=Json.Serialize(work.Review(conflicted,"",""));
        Check(File.ReadAllText(Path.Combine(root,"second.ps1"))=="external during application\n",
            "Failed in-flight replacement must restore the actual displaced user data");
        Check(conflicted.Jobs[0].Applied.Length==0&&conflictNotice.Contains(".displaced"),"Uncertain replacement must expose its retained copy without granting undo");
        Console.WriteLine("PASS real Git coding worktrees, scoped writes, PowerShell test/cancel, immutable review, apply, conflict protection and rollback");
        Console.WriteLine("PASS durable before-write journal, crash recovery of replacements and creations, no pending replay, and in-flight conflict restoration");
    }
}
