using System;
using System.IO;
using Qiyao;

internal static class CodingTaskActivityChecks
{
    static void Check(bool ok,string detail)
    {
        if(!ok)throw new Exception("Coding task operation guard: "+detail);
    }
    static void Blocked(Action operation,string detail)
    {
        try{operation();}catch(IOException){return;}
        throw new Exception("Expected coding task operation to wait: "+detail);
    }
    internal static void Run()
    {
        var activity=new CodingTaskActivity();
        const string chat="coding";
        Func<string,string,bool> enter=(method,op)=>activity.Enter(chat,method,op,false);
        Func<bool> integrate=()=>enter("project.taskIntegrate","");
        // Hold the two Git panel reads from the packaged-client reproduction open.
        Check(!enter("project.git","")&&!enter("project.git",""),"status refreshes must not reserve the chat");
        Check(integrate(),"enter approval with both refreshes outstanding");
        foreach(string method in new[]{"project.git","project.gitDiff","project.read","preview.listFiles","preview.taskFile"})
            Check(!enter(method,""),"read during approval: "+method);
        Check(!enter("local.run","stat"),"file inspection during approval");
        Blocked(()=>enter("local.run","write"),"file write during integration");
        Blocked(()=>enter("preview.officeSave",""),"Office write during integration");
        Blocked(()=>integrate(),"duplicate integration");
        Check(activity.Enter("other","local.command","",false),"independent chat");
        activity.Leave("other");
        activity.Leave(chat);
        foreach(string method in new[]{"local.command","preview.command","preview.officeSave","project.gitIndex","coding.apply","coding.undo","workbook.write"}){
            Check(enter(method,""),"reserve active mutation: "+method);
            Blocked(()=>integrate(),"wait for "+method);
            activity.Leave(chat);
        }
        Check(enter("local.run","edit")&&enter("local.run","mkdir"),"count both pending approvals");
        activity.Leave(chat);
        Blocked(()=>integrate(),"pending file approval");
        activity.Leave(chat);
        Blocked(()=>activity.Enter(chat,"project.taskIntegrate","",true),"child still active");
        Check(integrate(),"ready after pending mutations finish");
        activity.Leave(chat);
        Console.WriteLine("PASS concurrent Git refresh, read-only previews, mutation/Office/child exclusion and duplicate integration");
    }
}
