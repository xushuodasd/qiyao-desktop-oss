using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Qiyao
{
    internal static class ProjectCommand
    {
        internal const string HostExecutionDisclosure = "此操作以你的 Windows 账号运行，可访问工作树外的文件和网络。";

        // A Windows job ties build/test subprocesses to the request lifetime.
        [StructLayout(LayoutKind.Sequential)]
        struct Limits {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinWorking, MaxWorking;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern SafeFileHandle CreateJobObject(IntPtr security,string name);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits limits,uint size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);

        internal static SafeFileHandle CreateProcessJob(){
            var job=CreateJobObject(IntPtr.Zero,null);
            var limits=new Limits{Flags=0x2000};
            if(!job.IsInvalid&&SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf(typeof(Limits))))return job;
            int error=Marshal.GetLastWin32Error();job.Dispose();throw new Win32Exception(error);
        }
        internal static void AssignToJob(SafeFileHandle job,Process process){
            if(AssignProcessToJobObject(job,process.Handle))return;
            int error=Marshal.GetLastWin32Error();
            if(!process.HasExited)process.Kill();throw new Win32Exception(error);
        }

        static async Task<string> Capture(StreamReader reader) {
            var text=new StringBuilder();
            char[] chunk=new char[2048];
            bool cut=false;
            int count;
            while((count=await reader.ReadAsync(chunk,0,chunk.Length).ConfigureAwait(false))>0){
                int keep=Math.Min(count,12000-text.Length);
                text.Append(chunk,0,keep);
                if(keep<count)cut=true;
            }
            return text.ToString()+(cut?"\n[输出已截断]":"");
        }

        internal sealed class Result {
            public int exitCode {get;set;}
            public bool timedOut {get;set;}
            public string stdout {get;set;}
            public string stderr {get;set;}
        }
        internal static object Run(string folder,string command,CancellationToken stop) {
            return Run(folder,command,stop,TimeSpan.FromMinutes(1));
        }
        // Signal the bootstrap only after Windows has attached the process to its job.
        internal static Result Run(string folder,string command,CancellationToken stop,TimeSpan timeout,
            Action<SafeFileHandle,Process> whileRunning=null) {
            stop.ThrowIfCancellationRequested();
            string gateName=@"Local\Qiyao-Command-"+Guid.NewGuid().ToString("N");
            string bootstrap="$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); "+
                "$ErrorActionPreference='Stop'; $gate=[Threading.EventWaitHandle]::OpenExisting('"+gateName+"'); if (!$gate.WaitOne(10000)) {exit 125}; $gate.Dispose(); $source=$env:QIYAO_APPROVED_COMMAND; [Environment]::SetEnvironmentVariable('QIYAO_APPROVED_COMMAND',$null); "+
                "try { & ([ScriptBlock]::Create($source)); if ($null -ne $LASTEXITCODE) {exit $LASTEXITCODE} } catch { [Console]::Error.WriteLine($_); exit 1 }";
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoLogo -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap))){
                WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            info.EnvironmentVariables["QIYAO_APPROVED_COMMAND"]=command;
            using(var gate=new EventWaitHandle(false,EventResetMode.ManualReset,gateName))
            using(var job=CreateProcessJob())
            using(var proc=new Process{StartInfo=info}){
                proc.Start();
                AssignToJob(job,proc);
                var output=Capture(proc.StandardOutput);
                var errors=Capture(proc.StandardError);
                var elapsed=Stopwatch.StartNew();
                proc.StandardInput.Close();
                gate.Set();
                bool timedOut=false;
                if(whileRunning!=null)whileRunning(job,proc);
                else while(!proc.WaitForExit(100)){
                    stop.ThrowIfCancellationRequested();
                    if(elapsed.Elapsed>=timeout){timedOut=true;break;}
                }
                job.Dispose();
                proc.WaitForExit();
                stop.ThrowIfCancellationRequested();
                return new Result{exitCode=proc.ExitCode,timedOut=timedOut,stdout=output.GetAwaiter().GetResult(),stderr=errors.GetAwaiter().GetResult()};
            }
        }
    }
}
