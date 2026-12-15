using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Qiyao
{
    internal sealed class AutomationProcess : IDisposable
    {
        readonly Process process;
        readonly SafeFileHandle job;
        readonly StreamWriter input;
        int stopped;
        internal bool Alive {
            get {
                if(Volatile.Read(ref stopped)!=0)return false;
                try{return !process.HasExited;}catch(InvalidOperationException){return false;}
            }
        }

        internal AutomationProcess(string executable,string arguments){
            if(!File.Exists(executable))throw new InvalidOperationException("此版本未附带所需的自动化组件。");
            var start=new ProcessStartInfo(executable,arguments){UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=Path.GetDirectoryName(executable),RedirectStandardInput=true,RedirectStandardOutput=true,
                RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            start.EnvironmentVariables.Remove("NODE_OPTIONS");
            start.EnvironmentVariables.Remove("NODE_PATH");
            job=ProjectCommand.CreateProcessJob();
            process=new Process{StartInfo=start};
            try{
                process.Start();
                ProjectCommand.AssignToJob(job,process);
                input=new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false));
                process.ErrorDataReceived+=delegate{};
                process.BeginErrorReadLine();
            }catch{job.Dispose();process.Dispose();throw;}
        }

        internal async Task<Dictionary<string,object>> Send(object request,CancellationToken cancellation){
            var response=await Exchange(request,true,cancellation).ConfigureAwait(false);
            if(Object.Equals(response["ok"],true))return (Dictionary<string,object>)response["result"];
            throw new InvalidOperationException(Convert.ToString(response["error"]));
        }

        internal async Task<Dictionary<string,object>> Exchange(object request,bool expectReply,CancellationToken cancellation,int timeoutMs=26000){
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation)){
                timeout.CancelAfter(timeoutMs);
                using(timeout.Token.Register(Dispose)){
                    try{
                        timeout.Token.ThrowIfCancellationRequested();
                        if(!Alive)throw new IOException("自动化窗口已停止，请重新打开或授权。");
                        var json=new JavaScriptSerializer{MaxJsonLength=2*1024*1024,RecursionLimit=30};
                        await input.WriteLineAsync(json.Serialize(request)).ConfigureAwait(false);
                        await input.FlushAsync().ConfigureAwait(false);
                        if(!expectReply)return null;
                        var line=await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        if(line==null)throw new IOException("自动化组件已断开。");
                        return json.Deserialize<Dictionary<string,object>>(line);
                    }catch(Exception){
                        cancellation.ThrowIfCancellationRequested();
                        if(timeout.IsCancellationRequested)throw new TimeoutException("窗口操作超时，已停止。");
                        throw;
                    }
                }
            }
        }

        public void Dispose(){
            if(Interlocked.Exchange(ref stopped,1)!=0)return;
            job.Dispose();
            // Disposing the Process while an asynchronous pipe read is pending would race cancellation.
            process.Exited+=delegate{process.Dispose();};
            process.EnableRaisingEvents=true;
        }
    }
}
