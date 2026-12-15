using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Microsoft.Web.WebView2.Core;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal static class ProjectUiAudit
    {
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr buffer,ref int bytes,bool sort,int family,int table,uint reserved);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool IsProcessInJob(IntPtr process,SafeFileHandle job,out bool member);

        internal static Uri Endpoint(string value){
            Uri uri;
            if(value.Length>2000||!Regex.IsMatch(value,@"\Ahttp://(?:127\.0\.0\.1|localhost):[0-9]{1,5}(?:/|\z)",RegexOptions.IgnoreCase)||
                !Uri.TryCreate(value,UriKind.Absolute,out uri)||uri.Port<1024||uri.Port>65535||uri.UserInfo.Length!=0||
                value.Contains("\\")||InvalidText(value))throw new IOException("验收入口须为 http://127.0.0.1:端口/路径，端口范围 1024–65535。");
            return new UriBuilder(uri){Host="127.0.0.1"}.Uri;
        }
        internal static bool InvalidText(string value){
            return Regex.IsMatch(value,@"[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]");
        }
        internal static Map[] Steps(object raw){
            var rows=raw as IList;
            if(rows==null||rows.Count>12)throw new IOException("请提供最多 12 个验收步骤。");
            var actions=new[]{"click","fill","press","selectFile","assertVisible","assertText","assertMotion","assertFocused","assertNoOverlap","reload"};
            var result=new List<Map>();
            foreach(object row in rows){
                var step=row as Map;
                if(step==null||step.Keys.Any(key=>key!="action"&&key!="selector"&&key!="value"&&key!="viewport")||
                    step.Any(field=>!(field.Value is string)||InvalidText((string)field.Value)))throw new IOException("验收步骤格式无效。");
                string action=step.ContainsKey("action")?(string)step["action"]:"";
                string selector=step.ContainsKey("selector")?(string)step["selector"]:"";
                string value=step.ContainsKey("value")?(string)step["value"]:"";
                if(!actions.Contains(action)||selector.Length>256||value.Length>512||
                    (action!="reload"&&String.IsNullOrWhiteSpace(selector))||
                    (step.ContainsKey("viewport")&&!new[]{"desktop","mobile"}.Contains((string)step["viewport"]))||
                    ((action=="assertText"||action=="press"||action=="assertNoOverlap")&&String.IsNullOrWhiteSpace(value))||
                    (action=="assertNoOverlap"&&value.Length>256)||
                    (action=="fill"&&!step.ContainsKey("value")))throw new IOException("验收动作或选择器无效。");
                if(action=="selectFile")ValidateFixtureName(value);
                result.Add(step);
            }
            return result.ToArray();
        }

        static void ValidateFixtureName(string relative){
            if(relative.Length==0||relative.Length>220||relative.Contains("\\")||relative.Contains(":")||InvalidText(relative)||
                relative.Split('/').Any(part=>part.Length==0||part.StartsWith(".",StringComparison.Ordinal)||
                    Regex.IsMatch(part,@"credential|password|passwd|private[-_ ]?key|secret|token|api[-_ ]?key|service[-_ ]?account|oauth|^id_(rsa|ed25519)|^(config|settings|appsettings|launchSettings|package|package-lock|composer|tsconfig)(\.|$)",RegexOptions.IgnoreCase))||
                !Regex.IsMatch(relative,@"\.(csv|tsv|txt|json|xml|xlsx|pdf|png|jpe?g|gif|webp)\z",RegexOptions.IgnoreCase))
                throw new IOException("请选择项目内的普通测试数据文件，使用 / 分隔的相对路径；管理、配置、凭据文件不可用于页面验收。");
        }
        internal static string[] FixturePaths(Map[] steps){
            return steps.Where(s=>Object.Equals(s["action"],"selectFile")).Select(s=>(string)s["value"]).Distinct().ToArray();
        }
        internal static Map ReadFixtures(string root,Map[] steps,Func<string,bool> permitted){
            var snapshots=new Map();
            int total=0;
            foreach(string relative in FixturePaths(steps)){
                ValidateFixtureName(relative);
                string path=LocalOperations.ReviewPath(root,Path.Combine(root,relative.Replace('/','\\')));
                if(!permitted(path))throw new IOException("测试文件超出当前项目的可读范围。");
                using(var dirs=new LocalOperations.DirectoryLocks(Path.GetDirectoryName(path))){
                    if((File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                        throw new IOException("只允许选择普通测试文件。");
                    byte[] bytes=LocalOperations.ReadBytes(path,256*1024);
                    total+=bytes.Length;
                    if(total>768*1024)throw new IOException("同次验收的测试文件总计不得超过 768 KB。");
                    if(Regex.IsMatch(relative,@"\.(csv|tsv|txt|json|xml)\z",RegexOptions.IgnoreCase)){
                        using(var reader=new StreamReader(new MemoryStream(bytes),Encoding.UTF8,true)){
                            if(Regex.IsMatch(reader.ReadToEnd(),@"-----BEGIN [\w ]*PRIVATE KEY-----|\b(password|passwd|client_secret|clientSecret|private_key|privateKey|api[_-]?key|access_token|refresh_token|secret_access_key)\b[ ""']*(?:[:=,;\t]|\r?$)",RegexOptions.IgnoreCase|RegexOptions.Multiline))
                                throw new IOException("测试文件含凭据字段，请先创建脱敏样本。");
                        }
                    }
                    snapshots.Add(relative,Convert.ToBase64String(bytes));
                }
            }
            return snapshots;
        }

        // Windows MIB_TCPTABLE_OWNER_PID (AF_INET, TCP_TABLE_OWNER_PID_LISTENER).
        // Only accept a unique loopback listener, and pin its process to the job that started this checkout.
        static int Listener(int port){
            int size=0;
            for(int attempt=0;attempt<5;attempt++){
                IntPtr table=size==0?IntPtr.Zero:Marshal.AllocHGlobal(size);
                try{
                    var status=GetExtendedTcpTable(table,ref size,false,2,3,0);
                    if(status==122)continue;
                    if(status!=0)throw new Win32Exception((int)status);
                    int count=Marshal.ReadInt32(table),pid=0;
                    for(int i=0;i<count;i++){
                        int offset=4+i*24;
                        int listenerPort=unchecked((ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(table,offset+8)));
                        if(listenerPort!=port)continue;
                        if(Marshal.ReadInt32(table,offset+4)!=0x0100007f||pid!=0)
                            throw new IOException("请选择独立端口，并将项目服务绑定到 127.0.0.1。");
                        pid=Marshal.ReadInt32(table,offset+20);
                    }
                    return pid;
                }finally{if(table!=IntPtr.Zero)Marshal.FreeHGlobal(table);}
            }
            throw new IOException("无法确认项目服务的监听进程。");
        }
        static Process WaitForServer(int port,SafeFileHandle job,Process launcher,CancellationToken stop){
            var timer=Stopwatch.StartNew();
            while(timer.Elapsed<TimeSpan.FromSeconds(35)){
                stop.ThrowIfCancellationRequested();
                int pid=Listener(port);
                if(pid!=0){
                    var server=Process.GetProcessById(pid);
                    try{
                        bool member;
                        if(!IsProcessInJob(server.Handle,job,out member))throw new Win32Exception();
                        if(!member||server.HasExited)throw new IOException("端口不属于本次从已授权目录启动的项目服务。");
                        return server;
                    }catch{server.Dispose();throw;}
                }
                if(launcher.HasExited)throw new IOException("启动命令已经退出，尚未监听目标端口。请核对项目启动命令。");
                stop.WaitHandle.WaitOne(100);
            }
            throw new IOException("项目服务未在 35 秒内监听指定端口。请核对命令、依赖和端口。");
        }
        internal static Map Run(string runtime,string root,string command,Uri url,Map[] steps,string artifacts,CancellationToken stop,Map fixtures){
            if(Listener(url.Port)!=0)throw new IOException("端口已被占用，请选择空闲端口，并同步修改启动命令和验收地址。");
            Map receipt=null;
            ProjectCommand.Run(root,command,stop,TimeSpan.FromMinutes(3),(job,launcher)=>{
                using(var server=WaitForServer(url.Port,job,launcher,stop))
                using(var active=CancellationTokenSource.CreateLinkedTokenSource(stop))
                using(var worker=new AutomationProcess(Path.Combine(runtime,"node.exe"),"project-ui-audit.cjs")){
                    try{
                        server.Exited+=delegate{try{active.Cancel();}catch(ObjectDisposedException){}};
                        server.EnableRaisingEvents=true;
                        if(server.HasExited)throw new IOException("项目服务已停止。");
                        receipt=worker.Exchange(new {url=url.AbsoluteUri,steps,artifactDir=artifacts,fixtures},true,active.Token,110000).GetAwaiter().GetResult();
                        active.Token.ThrowIfCancellationRequested();
                    }catch(OperationCanceledException){
                        stop.ThrowIfCancellationRequested();throw new IOException("验收期间项目服务已退出，请修复后重试。");
                    }finally{server.EnableRaisingEvents=false;}
                }
            });
            if(receipt==null||!Object.Equals(receipt["ok"],true))
                throw new IOException(receipt!=null&&receipt.ContainsKey("error")?Convert.ToString(receipt["error"]):"没有收到验收结果。");
            return receipt;
        }

        internal static string Version(string root,CancellationToken stop){
            if(!File.Exists(Path.Combine(root,".git"))&&!Directory.Exists(Path.Combine(root,".git")))return "";
            var stamp=new StringBuilder(ProjectGit.CheckoutHead(root));
            foreach(var file in ProjectGit.FileStates(root,true).OrderBy(f=>f.path,StringComparer.Ordinal)){
                stop.ThrowIfCancellationRequested();
                stamp.Append('\0').Append(file.path).Append('\0').Append(file.previous).Append('\0');
                stamp.Append(LocalOperations.ReviewFileFingerprint(root,file.path));
            }
            return LocalOperations.CodingFingerprint(Encoding.UTF8.GetBytes(stamp.ToString()));
        }
    }

    internal sealed partial class NativeBridge
    {
        async Task<object> VerifyUiAuditVersion(Map args){
            string chat=Field(args,"chat"),version=Field(args,"version"),root=local.SelectedProject(chat,version);
            if(String.IsNullOrEmpty(root)||!SameFolder(root,Field(args,"expectedRoot")))
                throw new IOException("验收项目已变化。");
            string expected=Field(args,"sourceVersion");
            if(!Regex.IsMatch(expected,@"\A[0-9a-f]{64}\z"))return new {matches=false};
            return new {matches=expected==await Task.Run(()=>ProjectUiAudit.Version(root,CancellationToken.None))};
        }
        string UiAuditFolder(string chat,string auditId){
            if(!Regex.IsMatch(chat,@"\A[a-zA-Z0-9_-]{1,100}\z")||!Regex.IsMatch(auditId,@"\A[a-f0-9]{32}\z"))
                throw new IOException("验收记录无效。");
            return Path.Combine(dataDir,"project-ui-audits",chat,auditId);
        }
        async Task<object> OpenUiAuditImage(Map args){
            string name=Field(args,"name"),dir=UiAuditFolder(Field(args,"chat"),Field(args,"auditId"));
            if(!Regex.IsMatch(name,@"\A(?:desktop|mobile)(?:-reduced)?\.png\z"))throw new IOException("截图名称无效。");
            return preview.Register(await Task.Run(()=>{
                var bytes=LocalOperations.ReadOrdinaryBytes(Path.Combine(dir,name),16*1024*1024);
                using(var image=new MemoryStream(bytes,false))return PreviewFile.Read(name,image);
            }));
        }
        async Task<object> RunProjectUiAudit(Map args,CoreWebView2 core){
            string chat=Field(args,"chat"),version=Field(args,"version"),id=Bounded(Field(args,"requestId"),128);
            string command=Bounded(Field(args,"command"),4096).Trim(),root=local.SelectedProject(chat,version);
            if(id.Length==0||commands.ContainsKey(id)||String.IsNullOrEmpty(root)||!SameFolder(root,Field(args,"expectedRoot")))
                throw new IOException("请核对当前编程对话的项目目录，待其他操作完成后重试。");
            if(command.Length==0||ProjectUiAudit.InvalidText(command))throw new IOException("请提供一行可核对的项目启动命令。");
            var url=ProjectUiAudit.Endpoint(Field(args,"url"));
            var steps=ProjectUiAudit.Steps(args.ContainsKey("steps")?args["steps"]:null);
            var selectedFiles=ProjectUiAudit.FixturePaths(steps);
            string runId=Guid.NewGuid().ToString("N"),artifacts=UiAuditFolder(chat,runId);
            string summary="在 "+ApprovalProjectName(root)+" 启动项目并验收 "+url.AbsoluteUri+"；桌面、手机各运行两次交互。";
            string body=ProjectCommand.HostExecutionDisclosure+"\n\n项目目录\n"+root+"\n\nPowerShell 启动命令\n"+command+
                "\n\n验收地址\n"+url.AbsoluteUri+"\n\n各视口使用正常和减少动态效果设置。仅使用测试数据，表单提交可能写入项目后端。"+
                (selectedFiles.Length>0?"\n\n将交给本机受测页面的测试文件（项目相对路径）\n"+String.Join("\n",selectedFiles):"")+
                "\n\n验收步骤\n"+new JavaScriptSerializer().Serialize(steps)+"\n\n截图保存在本机，检测结果会交给当前模型。";
            using(var cancel=new CancellationTokenSource()){
                commands.Add(id,cancel);
                try{
                    if(!await RequestFileApproval(core,chat,id,"运行项目前端验收？",body,actionSummary:summary,
                        presentation:new {kind="projectUiAudit",project=ApprovalProjectName(root),command,selectedFiles},hostExecution:true))return new {denied=true};
                    cancel.Token.ThrowIfCancellationRequested();
                    if(!SameFolder(root,local.SelectedProject(chat,version)))throw new IOException("验收项目已变化。");
                    return await Task.Run(()=>{
                        using(var directories=new LocalOperations.DirectoryLocks(root)){
                            var fixtures=ProjectUiAudit.ReadFixtures(root,steps,path=>local.ReadableAuditPath(chat,version,root,path));
                            string source=ProjectUiAudit.Version(root,cancel.Token);
                            Directory.CreateDirectory(artifacts);
                            var result=ProjectUiAudit.Run(Path.Combine(Path.GetDirectoryName(webDir),"automation"),root,command,url,steps,artifacts,cancel.Token,fixtures);
                            result["auditId"]=runId;result["root"]=root;result["url"]=url.AbsoluteUri;result["artifactDir"]=artifacts;result["sourceVersion"]=source;
                            if(source.Length!=0&&source!=ProjectUiAudit.Version(root,cancel.Token)){
                                result["passed"]=false;result["error"]="验收期间项目源码已变化，请在稳定版本重新验收。";
                            }
                            return result;
                        }
                    },cancel.Token);
                }finally{commands.Remove(id);}
            }
        }
    }
}
