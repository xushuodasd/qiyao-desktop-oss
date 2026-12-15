using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Qiyao;

internal static class AutomationProcessChecks
{
    static readonly string Exe=Assembly.GetExecutingAssembly().Location;

    internal static int Worker(string[] args){
        if(args[0]=="--automation-probe-child"){Thread.Sleep(30000);return 0;}
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        var json=new JavaScriptSerializer();
        var request=json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(Console.ReadLine());
        if(args[0]=="--automation-probe-echo"){
            Console.WriteLine(json.Serialize(new {ok=true,result=new {echo=request["text"]}}));return 0;
        }
        using(var child=Process.Start(new ProcessStartInfo(Exe,"--automation-probe-child"){UseShellExecute=false,CreateNoWindow=true})){
            File.WriteAllText((string)request["marker"],child.Id.ToString());
            Thread.Sleep(30000);
        }
        return 0;
    }

    internal static void Run(string folder){
        using(var echo=new AutomationProcess(Exe,"--automation-probe-echo")){
            if(!Object.Equals(echo.Send(new {text="自动化检查"},CancellationToken.None).GetAwaiter().GetResult()["echo"],"自动化检查"))
                throw new Exception("Automation worker must preserve UTF-8.");
        }
        string marker=Path.Combine(folder,"automation-worker-ready.txt");
        using(var stop=new CancellationTokenSource())
        using(var hold=new AutomationProcess(Exe,"--automation-probe-hold")){
            var request=hold.Send(new {marker},stop.Token);
            if(!SpinWait.SpinUntil(()=>File.Exists(marker)&&new FileInfo(marker).Length>0,5000))throw new Exception("Automation worker did not start.");
            int childId=Int32.Parse(File.ReadAllText(marker));
            stop.Cancel();
            if(!SpinWait.SpinUntil(()=>request.IsCompleted,5000)||!request.IsCanceled||hold.Alive)
                throw new Exception("Stopping must cancel the active worker call.");
            try{
                using(var child=Process.GetProcessById(childId))if(!child.WaitForExit(5000))throw new Exception("Stopping must also stop child processes.");
            }catch(ArgumentException){}
        }
        Console.WriteLine("PASS: automation UTF-8 messages and cancellation of the worker and its child processes");
    }
}
