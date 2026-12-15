using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        private const int MessageLimit = 80 * 1024 * 1024;
        private const string AutostartValueName = "QiyaoDesktop";
        private const string AutostartRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly DesktopForm form;
        private readonly Services services;
        private readonly WebView2 shell;
        private readonly string dataDir, webDir, protectedDataDirectory;
        private bool modalOpen;
        readonly LocalOperations local;
        readonly AutomationHost automation;
        readonly PreviewHost preview;
        readonly CloudWorkbench cloud;
        readonly Dictionary<string,CancellationTokenSource> commands=new Dictionary<string,CancellationTokenSource>();
        readonly HashSet<string> automationChats=new HashSet<string>();

        internal NativeBridge(DesktopForm form, Services services, string dataDir, string webDir,WebView2 shell, DesktopAccount account)
        {
            this.form = form;
            this.services = services;
            this.shell = shell;
            this.dataDir = dataDir;
            this.webDir = webDir;
            protectedDataDirectory = account == null ? dataDir : account.DataDirectory;
            GitDefaults.ProtectProgramDirectory(Path.GetDirectoryName(webDir));
            cloud = new CloudWorkbench(account);
            services.AttachOfficialModels(cloud);
            local = new LocalOperations(dataDir, Path.GetDirectoryName(webDir), protectedDataDirectory, CodingTaskGit.IsTask);
            codingWork = new CodingWork(dataDir,local);
            project = new ProjectReview(dataDir,Path.GetDirectoryName(webDir));
            automation=new AutomationHost(Path.GetDirectoryName(webDir),local);
            preview=new PreviewHost(form,shell,dataDir,webDir);
            shell.CoreWebView2.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){
                if(!e.Cancel){CancelWorkbookApprovals(null);preview.Reset();}
            };
            form.Disposed+=delegate{
                cloud.Dispose();
                CancelWorkbookApprovals(null);
                CancelCoding(null);
                foreach(var command in new List<CancellationTokenSource>(commands.Values))command.Cancel();
                automation.Dispose();
            };
        }

        private static string Field(IDictionary<string, object> source, string key)
        {
            object value;
            return source.TryGetValue(key, out value) && value is string ? (string)value : "";
        }

        private static string Bounded(string value, int max)
        {
            if (value.Length > max) throw new InvalidDataException("文本超出长度限制。");
            return value;
        }

        internal async Task ProcessAsync(string content, CoreWebView2 core)
        {
            if (content.Length > MessageLimit) return;
            var json = new JavaScriptSerializer { MaxJsonLength = MessageLimit, RecursionLimit = 160 };
            Dictionary<string, object> message;
            try { message = json.Deserialize<Dictionary<string, object>>(content); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            if (message == null) return;
            object requestId, rawArgs;
            if (!message.TryGetValue("id", out requestId) || !(requestId is string || requestId is int || requestId is long) ||
                Convert.ToString(requestId).Length > 128) return;
            var args = message.TryGetValue("args", out rawArgs) ? rawArgs as Dictionary<string, object> : null;
            if (args == null) args = new Dictionary<string, object>();
            string method = Field(message, "method");
            string taskChat=Field(args,"chat");
            bool taskOperation=false;
            object response;
            try
            {
                if(taskChat.Length>0 && (Object.Equals(args.ContainsKey("coding") ? args["coding"] : null,true) ||
                    method.StartsWith("coding.") || method.StartsWith("project."))) codingChats.Add(taskChat);
                taskOperation=EnterTaskOperation(taskChat,method,Field(args,"operation"));
                object result;
                if(method=="ai.cancel"){
                    CancellationTokenSource running;
                    if(commands.TryGetValue(Field(args,"requestId"),out running))running.Cancel();
                    CancelWorkbookApprovals(Field(args,"requestId"));
                    CancelCoding(Field(args,"requestId"));
                }
                switch (method)
                {
                    case "account.status":
                        result = form.AccountStatus(); break;
                    case "account.devices":
                    case "account.switch":
                    case "account.signOut":
                        if (modalOpen) throw new InvalidOperationException("请先处理当前确认窗口。");
                        modalOpen = true;
                        try { result = await form.AccountCommandAsync(method); }
                        finally { modalOpen = false; }
                        break;
                    case "cloud.session":
                    case "cloud.pilot":
                    case "cloud.openPilot":
                    case "cloud.tasks":
                    case "cloud.submit":
                    case "cloud.cancel":
                    case "cloud.releases":
                    case "cloud.package":
                    case "cloud.models":
                    case "cloud.openBilling":
                        result = await cloud.CallAsync(method, args); break;
                    case "coding.start":
                    case "coding.resume":
                    case "coding.checkpoint":
                    case "coding.file":
                    case "coding.check":
                    case "coding.finish":
                    case "coding.close":
                    case "coding.review":
                    case "coding.apply":
                    case "coding.undo":
                        result=await CodingAction(method,args,core);break;
                    case "project.review":
                        result=await Task.Run(()=>project.Read(Field(args,"task"),Field(args,"chat"),Field(args,"path")));break;
                    case "project.taskPrepare":
                        result=await PrepareCodingTask(args,core);break;
                    case "project.taskIntegrate":
                        result=await IntegrateCodingTask(args,core);break;
                    case "project.forget":
                        await Task.Run(()=>project.Forget(Field(args,"task"),Field(args,"chat")));result=true;break;
                    case "project.diagnostics":
                        result=await ReadProjectDiagnostics(args);break;
                    case "project.uiAudit":
                        result=await RunProjectUiAudit(args,core);break;
                    case "project.uiAuditVersion":
                        result=await VerifyUiAuditVersion(args);break;
                    case "preview.uiAuditImage":
                        result=await OpenUiAuditImage(args);break;
                    case "project.read":
                    case "project.spec":
                    case "project.git":
                    case "project.gitDiff":
                    case "project.gitIndex":
                    case "project.gitCommit":
                    case "project.attach":
                    case "project.worktree":
                    case "project.revert":
                        result=await ProjectAction(method,args);break;
                    case "preview.layout":
                        result=await preview.Layout(args);break;
                    case "preview.history":
                        result=preview.History(Field(args,"id"),Field(args,"action"));break;
                    case "preview.closeWeb":
                        preview.CloseWeb(Field(args,"id"));result=true;break;
                    case "preview.release":
                        preview.Release(Field(args,"id"));result=true;break;
                    case "schedule.run.preview":
                        result=preview.Register(await Task.Run(()=>services.ScheduleArtifact(args)));break;
                    case "preview.pickFile":
                        result=await PickPreviewFile();break;
                    case "preview.officeDraft":
                        string draftKind=Field(args,"kind");
                        if(draftKind!="docx"&&draftKind!="pptx")throw new InvalidDataException("请选择 Word 或 PowerPoint 格式。");
                        string draftName=Bounded(Field(args,"name"),220);
                        foreach(char invalid in Path.GetInvalidFileNameChars())draftName=draftName.Replace(invalid,'_');
                        if(!String.Equals(Path.GetExtension(draftName),"."+draftKind,StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("文档名称与预览格式不符。");
                        var draft=await Task.Run(()=>{
                            using(var bytes=new MemoryStream(ArtifactBytes(args,draftKind),false))return PreviewFile.Read(draftName,bytes,true);
                        });
                        result=preview.Register(draft);break;
                    case "preview.chatPdf":
                        result=await PreviewChatPdfAsync(args);break;
                    case "file.keepPdf":
                        await KeepChatPdfAsync(Field(args,"id"));result=true;break;
                    case "file.discardPdf":
                        DiscardChatPdf(Field(args,"id"));result=true;break;
                    case "preview.listFiles":
                        result=local.Run(Field(args,"chat"),Field(args,"version"),"list",
                            new Dictionary<string,object>{{"path",Bounded(Field(args,"path"),250)}},(title,body)=>false,null,true);
                        break;
                    case "preview.command":
                        result=await RunCommandAsync(args,true);break;
                    case "preview.cancelCommand":
                        CancellationTokenSource terminal;
                        if(commands.TryGetValue("panel:"+Field(args,"requestId"),out terminal))terminal.Cancel();
                        result=true;break;
                    case "preview.taskFile":
                        string name=Bounded(Field(args,"path"),250);
                        string previewChat=Field(args,"chat"),previewVersion=Field(args,"version");
                        var input=(FileStream)local.Run(previewChat,previewVersion,"panelPreview",
                            new Dictionary<string,object>{{"path",name}},(title,body)=>false,null,
                            args.ContainsKey("scoped")&&Object.Equals(args["scoped"],true));
                        string previewName=local.WorkbookPreviewName(previewChat,name);
                        var file=await Task.Run(()=>{using(input)return PreviewFile.Read(previewName,input,true);});
                        string editable=file.OfficeFormat==null||PendingIndependentProject(previewChat)?null:local.OfficePath(previewChat,previewVersion,name);
                        result=preview.Register(file,relative=>OpenPreviewImage(previewChat,previewVersion,name,relative),editable,
                            publish=>{
                                EnterTaskOperation(previewChat,"preview.officeSave");
                                try{local.PublishOffice(previewChat,previewVersion,editable,publish);}
                                finally{taskActivity.Leave(previewChat);}
                            });break;
                    case "web.openResult":
                        Uri source;
                        if(!Uri.TryCreate(Bounded(Field(args,"url"),4096),UriKind.Absolute,out source)||
                            (source.Scheme!="https"&&source.Scheme!="http")||source.UserInfo!="")
                            throw new InvalidDataException("来源网址无效。");
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(source.AbsoluteUri){UseShellExecute=true});
                        result=true;break;
                    case "web.image.save":
                        result=await SaveWebImageAsync(args,core);break;
                    case "mcp.agent.tools":
                        result=await Task.Run(()=>services.McpAgentTools());break;
                    case "mcp.agent.discover":
                        result=await Task.Run(()=>services.DescribeMcpAgentTools(args,CancellationToken.None));break;
                    case "mcp.agent.grant":
                        result=await GrantAgentMcpTool(args);break;
                    case "mcp.agent.revoke":
                        result=await Task.Run(()=>services.RevokeMcpAgentTool(args));break;
                    case "mcp.agent.call":
                        result=await RunAgentMcpTool(args,core);break;
                    case "feishu.agent.status":
                    case "feishu.agent.read":
                    case "feishu.agent.append":
                        result=await RunFeishuAgentAsync(method,args,core);break;
                    case "workflow.http":
                        result=await WorkflowRequestAsync(args);break;
                    case "local.command":
                        result=await RunCommandAsync(args);break;
                    case "automation.browser":
                    case "automation.desktop":
                        result=await RunAutomationAsync(args,method=="automation.browser");break;
                    case "local.status":
                        result=CodingScope(Field(args,"chat"));break;
                    case "file.releaseWorkbook":
                        local.ReleaseWorkbook(Field(args,"chat"),Field(args,"reference"));result=true;break;
                    case "workbook.write":
                        result=await RunWorkbookOperation(args,core,true);break;
                    case "workbook.approval.respond":
                        result=DecideWorkbook(args);break;
                    case "local.run":
                        if(Field(args,"operation")=="workbookRead"||Field(args,"operation")=="workbookList")
                            result=await RunWorkbookOperation(args,core,false);
                        else result=await RunLocalAsync(args,core);
                        break;
                    case "local.folder":
                        result=await ChooseTaskFolder(args);break;
                    case "local.mode":
                    case "local.openHtml":
                    case "local.reveal":
                        if(modalOpen)throw new InvalidOperationException("请先处理当前确认窗口。");
                        modalOpen=true;
                        try{result=LocalAction(method,args);}finally{modalOpen=false;}
                        break;
                    case "native.theme":
                        form.SetTheme(Field(args,"theme"));result=true;break;
                    case "native.zoom":
                        {
                            object rawFactor;
                            string factorText = args.TryGetValue("factor", out rawFactor) && rawFactor != null
                                ? Convert.ToString(rawFactor, System.Globalization.CultureInfo.InvariantCulture) : "";
                            double factor;
                            if (!Double.TryParse(factorText, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out factor) ||
                                Double.IsNaN(factor) || Double.IsInfinity(factor))
                                throw new InvalidDataException("无效的界面缩放比例。");
                            if (factor < 0.75) factor = 0.75;
                            if (factor > 2.0) factor = 2.0;
                            form.SetZoom(factor);
                            result = true;
                            break;
                        }
                    case "native.navigation":
                        form.NavigationState(args.ContainsKey("back") && Object.Equals(args["back"], true),
                            args.ContainsKey("forward") && Object.Equals(args["forward"], true),
                            args.ContainsKey("rail") && Object.Equals(args["rail"], true));
                        result = true;
                        break;
                    case "native.schedule.state":
                        form.ScheduleState(args.ContainsKey("enabled") && Object.Equals(args["enabled"],true));result=true;break;
                    case "native.schedule.foreground":
                        result=form.Visible;break;
                    case "skill.contentGuide":
                        string packageId = Field(args, "id");
                        if (!System.Text.RegularExpressions.Regex.IsMatch(packageId, @"\A[a-z][a-z0-9-]{1,79}\z"))
                            throw new InvalidOperationException("无效的扩展编号。");
                        result = await Task.Run(() => File.ReadAllText(Path.Combine(webDir, "extensions", "curated", "guides", packageId + ".md"), Encoding.UTF8));
                        break;
                    case "skill.weeklyGuide":
                        result = await Task.Run(() => File.ReadAllText(Path.Combine(webDir, "extensions", "internal-comms", "3p-updates.md"), Encoding.UTF8));
                        break;
                    case "expert.profile":
                        string expertId = Field(args, "id");
                        if (!System.Text.RegularExpressions.Regex.IsMatch(expertId, @"\Aexpert-[a-z0-9][a-z0-9_-]{1,119}\z"))
                            throw new InvalidOperationException("无效的专家编号。");
                        string profilePath = Path.Combine(webDir, "experts", "profiles", expertId.Substring(7) + ".txt");
                        result = await Task.Run(() => File.ReadAllText(profilePath, Encoding.UTF8));
                        break;
                    case "diagnostics.info":
                        {
                            string runtime = "";
                            try { runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription; }
                            catch (Exception) { runtime = ""; }
                            if (String.IsNullOrEmpty(runtime)) runtime = Convert.ToString(Environment.Version);
                            string webView2 = "";
                            try {
                                if (shell.CoreWebView2 != null) webView2 = shell.CoreWebView2.Environment.BrowserVersionString;
                            }
                            catch (System.Runtime.InteropServices.COMException) { webView2 = ""; }
                            catch (InvalidOperationException) { webView2 = ""; }
                            string workspaceFile = Path.Combine(services.Root, "workspace.json");
                            string logFile = Path.Combine(services.Root, "logs", "qiyao.log");
                            string configFile = Path.Combine(services.Root, "connections.v1.dpapi");
                            result = new {
                                version = Services.Version,
                                runtime = runtime,
                                os = Environment.OSVersion.VersionString,
                                os64 = Environment.Is64BitOperatingSystem,
                                process64 = Environment.Is64BitProcess,
                                webView2 = webView2,
                                culture = System.Globalization.CultureInfo.CurrentUICulture.Name,
                                timezone = TimeZoneInfo.Local.Id,
                                appDir = AppDomain.CurrentDomain.BaseDirectory,
                                dataDir = services.Root,
                                logsDir = Path.Combine(services.Root, "logs"),
                                configFile = configFile,
                                configExists = File.Exists(configFile),
                                workspaceBytes = File.Exists(workspaceFile) ? new FileInfo(workspaceFile).Length : 0L,
                                logBytes = File.Exists(logFile) ? new FileInfo(logFile).Length : 0L
                            };
                            break;
                        }
                    case "diagnostics.openFolder":
                        {
                            string target = Field(args, "target");
                            string folder;
                            if (target == "data") folder = services.Root;
                            else if (target == "logs") { folder = Path.Combine(services.Root, "logs"); Directory.CreateDirectory(folder); }
                            else if (target == "app") folder = AppDomain.CurrentDomain.BaseDirectory;
                            else throw new InvalidDataException("无效的目录。");
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                                Convert.ToChar(34) + folder + Convert.ToChar(34)) { UseShellExecute = false });
                            result = true;
                            break;
                        }
                    case "storage.info":
                        result = StorageInfo(); break;
                    case "storage.clearCache":
                        result = ClearCache(); break;
                    case "git.defaults.get":
                        result = GitDefaults.Public(); break;
                    case "git.defaults.set":
                        result = GitDefaults.Save(dataDir, args); break;
                    case "git.worktrees.info":
                        result = GitWorktreeInfo(); break;
                    case "git.worktrees.clean":
                        result = GitWorktreeClean(args); break;
                    case "update.check":
                        result = CheckUpdate(Field(args, "channel"));
                        break;
                    case "native.ping":
                        result = "pong";
                        break;
                    case "native.smoke.done":
                        form.ReportSmoke(args);
                        return;
                    case "native.close.ready":
                        form.CompleteFlush(Field(args, "token"), Bounded(Field(args, "error"), 2000));
                        return;
                    case "library.reveal":
                        {
                            string folder = services.LibraryFolder();
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                                Convert.ToChar(34) + folder + Convert.ToChar(34)) { UseShellExecute = false });
                            result = true;
                            break;
                        }
                    case "library.importFiles":
                    case "library.importFolder":
                        if (modalOpen) throw new InvalidOperationException("请先完成当前窗口中的选择。");
                        modalOpen = true;
                        Dictionary<string, object> importArgs = null;
                        try
                        {
                            if (method == "library.importFiles")
                            {
                                using (var dialog = new OpenFileDialog())
                                {
                                    dialog.Title = "放入资料库";
                                    dialog.Filter = "资料 (*.txt;*.md;*.pdf;*.doc;*.docx;*.html;*.csv;*.json;*.xlsx;*.pptx)|*.txt;*.md;*.pdf;*.doc;*.docx;*.html;*.htm;*.csv;*.tsv;*.json;*.xls;*.xlsx;*.ppt;*.pptx";
                                    dialog.Multiselect = true;
                                    dialog.CheckFileExists = true;
                                    dialog.RestoreDirectory = true;
                                    if (dialog.ShowDialog(form) == DialogResult.OK)
                                    {
                                        importArgs = new Dictionary<string, object>();
                                        importArgs["paths"] = dialog.FileNames;
                                    }
                                }
                            }
                            else
                            {
                                using (var picker = new FolderBrowserDialog { Description = "选择要放入资料库的文件夹", ShowNewFolderButton = false })
                                {
                                    if (picker.ShowDialog(form) == DialogResult.OK)
                                    {
                                        importArgs = new Dictionary<string, object>();
                                        importArgs["folder"] = picker.SelectedPath;
                                    }
                                }
                            }
                        }
                        finally { modalOpen = false; }
                        result = importArgs == null ? null : await services.DispatchAsync("library.import", importArgs);
                        break;
                    case "library.pick":
                        if (modalOpen) throw new InvalidOperationException("请先完成当前窗口中的选择。");
                        modalOpen = true;
                        try
                        {
                            using (var picker = new FolderBrowserDialog { Description = "选择资料库文件夹", ShowNewFolderButton = true })
                            {
                                result = picker.ShowDialog(form) == DialogResult.OK ? picker.SelectedPath : null;
                            }
                        }
                        finally { modalOpen = false; }
                        break;
                    case "file.open":
                    case "file.pickWorkbook":
                    case "file.save":
                    case "native.confirm":
                        if (modalOpen) throw new InvalidOperationException("请先完成当前窗口中的选择。");
                        modalOpen = true;
                        try
                        {
                            if (method == "file.open") result = Field(args,"kind")=="pdf" ? await PickChatPdfAsync() : await OpenFileAsync(args);
                            else if (method == "file.pickWorkbook") result = PickWorkbook(Field(args,"chat"));
                            else if (method == "file.save") result = await SaveFileAsync(args);
                            else
                            {
                                string title = Bounded(Field(args, "title"), 180);
                                string body = Bounded(Field(args, "message"), 5000);
                                string action = Bounded(Field(args, "action"), 32);
                                result = WorkspaceDialog.Present(form, String.IsNullOrWhiteSpace(title) ? "确认操作" : title, body,
                                    String.IsNullOrWhiteSpace(action) ? "继续" : action, args.ContainsKey("danger") && Object.Equals(args["danger"], true));
                            }
                        }
                        finally { modalOpen = false; }
                        break;
                    case "native.notify":
                        {
                            string noticeTitle = Bounded(Field(args, "title"), 300);
                            string noticeBody = Bounded(Field(args, "body"), 600);
                            bool sound = !args.ContainsKey("sound") || !Object.Equals(args["sound"], false);
                            form.Notify(noticeTitle, noticeBody, sound);
                            result = true;
                            break;
                        }
                    case "native.tray":
                        form.SetCloseToTray(args.ContainsKey("closeToTray") && Object.Equals(args["closeToTray"], true));
                        result = true;
                        break;
                    case "native.microphone":
                        form.SetMicrophone(args.ContainsKey("enabled") && Object.Equals(args["enabled"], true));
                        result = true;
                        break;
                    case "native.autostart.get":
                        result = AutostartInfo(); break;
                    case "native.autostart.set":
                        result = SetAutostart(Object.Equals(args.ContainsKey("enabled") ? args["enabled"] : null, true) ||
                            String.Equals(Field(args, "enabled"), "true", StringComparison.OrdinalIgnoreCase));
                        break;
                    default:
                        if (method.Length == 0 || method.Length > 100) throw new InvalidOperationException("无法识别操作。");
                        string modelScope = method == "ai.chat" && args.ContainsKey("officialModel") ? cloud.ModelScope : null;
                        IProgress<string> progress = new Progress<string>(part => {
                            if ((modelScope == null || modelScope == cloud.ModelScope) && !form.IsDisposed && !form.Disposing && DesktopForm.IsTrustedPage(core.Source))
                                core.PostWebMessageAsJson(json.Serialize(new { @event="ai-delta", requestId=Field(args,"requestId"), text=part }));
                        });
                        IProgress<string> phase=new Progress<string>(stage=>{
                            if((modelScope == null || modelScope == cloud.ModelScope)&&!form.IsDisposed&&!form.Disposing&&DesktopForm.IsTrustedPage(core.Source))
                                core.PostWebMessageAsJson(json.Serialize(new { @event="ai-phase", requestId=Field(args,"requestId"), stage }));
                        });
                        result = await Task.Run(() => services.DispatchAsync(method, args, progress.Report,phase.Report));
                        break;
                }
                response = new { id = requestId, ok = true, result = result };
            }
            catch (Exception error)
            {
                string problem = error is OperationCanceledException ? "操作已取消或请求超时。" : error.Message;
                if (!(error is OperationCanceledException)) DiagnosticsLog.Write(services.Root, method + "：" + error.GetType().Name);
                var modelError = error as ModelRequestException;
                response = modelError == null ? (object)new { id = requestId, ok = false, error = problem } :
                    new { id = requestId, ok = false, error = problem, code = modelError.Code, status = modelError.Status,
                        traceId = modelError.TraceId, retryAfterSeconds = modelError.RetryAfterSeconds };
            }
            finally { if(taskOperation)taskActivity.Leave(taskChat); }
            if (form.IsDisposed || form.Disposing || !DesktopForm.IsTrustedPage(core.Source)) return;
            try { core.PostWebMessageAsJson(json.Serialize(response)); }
            catch (InvalidOperationException)
            {
                if (!form.IsDisposed && !form.Disposing && DesktopForm.IsTrustedPage(core.Source))
                    core.PostWebMessageAsJson(json.Serialize(new { id = requestId, ok = false, error = "结果过大或界面已重新加载。" }));
            }
        }

        async Task<object> WorkflowRequestAsync(Dictionary<string,object> args){
            string id=Bounded(Field(args,"requestId"),128),method=Field(args,"method").ToUpperInvariant();
            var uri=WorkflowHttp.Endpoint(Field(args,"url"));
            if(string.IsNullOrEmpty(id)||commands.ContainsKey(id))throw new InvalidDataException("请求编号无效。");
            if(method!="GET"&&method!="HEAD"){
                if(!form.Visible)return new { foregroundRequired=true };
                if(modalOpen)throw new InvalidOperationException("请先处理当前窗口。");
                modalOpen=true;
                try{
                    if(!WorkspaceDialog.Present(form,"发送工作流请求？",method+" "+uri.AbsoluteUri+"\n\n该请求可能修改远端数据。","发送",true))throw new OperationCanceledException();
                }finally{modalOpen=false;}
            }
            object raw;var headers=args.TryGetValue("headers",out raw)?raw as Dictionary<string,object>:null;
            int ms;if(!args.TryGetValue("timeoutMs",out raw)||!int.TryParse(Convert.ToString(raw),out ms))ms=30000;
            ms=Math.Min(60000,Math.Max(1000,ms));
            using(var cancel=new CancellationTokenSource(ms)){
                commands.Add(id,cancel);
                try{return await WorkflowHttp.Send(uri,method,headers,Field(args,"body"),(ms+999)/1000,cancel.Token);}
                finally{commands.Remove(id);}
            }
        }

        async Task<object> RunCommandAsync(Dictionary<string,object> args,bool fromPanel=false){
            string chat=Field(args,"chat"),version=Field(args,"version"),id=Bounded(Field(args,"requestId"),128);
            if(fromPanel&&id.Length>0)id="panel:"+id;
            string command=Bounded(Field(args,"command"),4096);
            command=command.Replace("\r\n","\n").Replace('\r','\n');
            if(System.Text.RegularExpressions.Regex.IsMatch(command,@"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f\u202a-\u202e\u2066-\u2069]"))
                throw new InvalidDataException("命令含有无法显示的控制字符。");
            if(string.IsNullOrWhiteSpace(command)||string.IsNullOrEmpty(id)||commands.ContainsKey(id)||modalOpen)
                throw new InvalidOperationException("命令为空或另一项操作正在等待确认。");
            string folder=fromPanel?local.CurrentFolder(chat,version):local.CommandFolder(chat,version);
            modalOpen=true;
            bool approved;
            try{
                string disclosure=ProjectCommand.HostExecutionDisclosure;
                if(!fromPanel)disclosure+="输出会返回当前模型。";
                approved=WorkspaceDialog.Present(form,"运行本机命令？",disclosure+"\n\n目录\n"+folder+"\n\nPowerShell\n"+command,"允许本次运行",true);
            }finally{modalOpen=false;}
            if(!approved)return new {denied=true};
            if(fromPanel)local.CurrentFolder(chat,version);else local.CommandFolder(chat,version);
            using(var cancel=new CancellationTokenSource()){
                commands.Add(id,cancel);
                try{
                    Func<Task<object>> execute=()=>{
                        cancel.Token.ThrowIfCancellationRequested();
                        if(fromPanel)local.CurrentFolder(chat,version);else local.CommandFolder(chat,version);
                        return Task.Run(()=>ProjectCommand.Run(folder,command,cancel.Token));
                    };
                    string task=fromPanel?"":Field(args,"reviewTask");
                    return task.Length==0||local.SelectedProject(chat,version)==null
                        ?await execute():await project.Command(task,chat,folder,execute);
                }
                finally{commands.Remove(id);}
            }
        }

        async Task<object> RunAutomationAsync(Dictionary<string,object> args,bool browser){
            string id=Bounded(Field(args,"requestId"),128),chat=Bounded(Field(args,"chat"),100);
            if(id.Length==0||chat.Length==0||commands.ContainsKey(id)||!automationChats.Add(chat))
                throw new InvalidOperationException("该对话已有窗口操作正在运行。");
            using(var stop=new CancellationTokenSource()){
                commands.Add(id,stop);
                bool actionDispatched=false;
                try{
                    Func<string,string,string,bool> approve=(title,body,action)=>{
                        stop.Token.ThrowIfCancellationRequested();
                        if(modalOpen)throw new InvalidOperationException("请先处理当前确认窗口。");
                        modalOpen=true;
                        try{return WorkspaceDialog.Present(form,title,body,action,true);}finally{modalOpen=false;}
                    };
                    Action dispatch=()=>actionDispatched=true;
                    if(browser)return await automation.Browser(args,approve,dispatch,stop.Token);
                    return await automation.Desktop(args,requested=>{
                        if(modalOpen)throw new InvalidOperationException("请先处理当前确认窗口。");
                        modalOpen=true;
                        try{return AutomationHost.ChooseDesktopWindow(form,requested,stop.Token);}finally{modalOpen=false;}
                    },approve,dispatch,stop.Token);
                }catch(Exception error){
                    if(actionDispatched||error is OperationCanceledException)throw;
                    return new {notExecuted=true,error=error.Message};
                }finally{automationChats.Remove(chat);commands.Remove(id);}
            }
        }

        FileStream OpenPreviewImage(string chat,string version,string source,string relative){
            string folder=local.CurrentFolder(chat,version);
            string document=Path.IsPathRooted(source)?source:Path.Combine(folder,source);
            string path=Path.Combine(Path.GetDirectoryName(document),relative);
            return (FileStream)local.Run(chat,version,"panelPreview",new Dictionary<string,object>{{"path",path}},(a,b)=>false,null,true);
        }

        async Task<object> SaveWebImageAsync(Dictionary<string,object> args,CoreWebView2 core){
            string chat=Field(args,"chat"),version=Field(args,"version"),id=Bounded(Field(args,"requestId"),128);
            string path=Bounded(Field(args,"path"),250),title=Bounded(Field(args,"title"),270),revision=Bounded(Field(args,"revision"),64);
            if(id.Length==0||commands.ContainsKey(id))return new {notExecuted=true,error="该对话已有本机操作正在执行。"};
            bool started=false;
            using(var stop=new CancellationTokenSource()){
                commands.Add(id,stop);
                try{
                    if(version.Length==0)throw new IOException("缺少文件访问授权。");
                    local.CurrentFolder(chat,version);
                    var image=await services.FetchImage(title,revision,stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    string approvalTitle=null,approvalBody=null;
                    var parameters=new Dictionary<string,object>{{"path",path},{"image",image}};
                    Action beforeWrite=()=>{stop.Token.ThrowIfCancellationRequested();local.CurrentFolder(chat,version);started=true;};
                    try{
                        return local.Run(chat,version,"saveImage",parameters,(label,body)=>{approvalTitle=label;approvalBody=body;return false;},beforeWrite,true);
                    }catch(OperationCanceledException){if(approvalTitle==null)throw;}
                    if(!await RequestFileApproval(core,chat,id,approvalTitle,approvalBody))return new {denied=true};
                    return local.Run(chat,version,"saveImage",parameters,(label,body)=>true,beforeWrite,true);
                }catch(OperationCanceledException){
                    return stop.IsCancellationRequested?new {denied=true} as object:new {notExecuted=true,error="图片服务超时，请稍后重试。"};
                }catch(Exception error){
                    if(started)throw;
                    return new {notExecuted=true,error=error.Message};
                }finally{commands.Remove(id);}
            }
        }

        object LocalAction(string method,Dictionary<string,object> args)
        {
            string chat=Field(args,"chat");
            if(method=="local.openHtml"){
                return local.Run(chat,Field(args,"version"),"openHtml",args,(a,b)=>false);
            }
            if(method=="local.reveal"){
                string folder=local.CurrentFolder(chat);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),Convert.ToChar(34)+folder+Convert.ToChar(34)){UseShellExecute=false});
            }else{
                string mode=Field(args,"mode");
                string detail=local.HasTaskGrant(chat)?"本次对话可以直接修改任务工作树中的文件。":"本次对话可以读取本机其他文件夹，并直接创建或覆盖支持的文本文件。";
                if(mode!="full"||WorkspaceDialog.Present(form,"允许完全访问？",detail+"运行本机命令会单独显示命令供你确认。读取的内容可能发送给当前模型。关闭客户端后授权失效。","允许完全访问",true))
                    local.Mode(chat,mode);
            }
            return CodingScope(chat);
        }

        private const int StorageFileLimit = 200000;
        private const double StorageSecondsLimit = 5.0;

        private sealed class SizeScan
        {
            internal long Bytes;
            internal int Files;
            internal bool Partial;
            internal bool Stopped;
            internal readonly Stopwatch Clock = Stopwatch.StartNew();

            internal bool Expired()
            {
                if (Stopped) return true;
                if (Files >= StorageFileLimit || Clock.Elapsed.TotalSeconds >= StorageSecondsLimit)
                {
                    Stopped = true;
                    Partial = true;
                    return true;
                }
                return false;
            }
        }

        private static long FileBytes(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? info.Length : 0L;
            }
            catch (Exception) { return 0L; }
        }

        private static void MeasureDirectory(string path, SizeScan scan)
        {
            if (String.IsNullOrEmpty(path) || !Directory.Exists(path) || scan.Expired()) return;
            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count > 0)
            {
                if (scan.Expired()) return;
                string current = pending.Pop();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(current))
                    {
                        if (scan.Expired()) return;
                        try { scan.Bytes += new FileInfo(file).Length; }
                        catch (Exception) { scan.Partial = true; }
                        scan.Files++;
                    }
                }
                catch (Exception) { scan.Partial = true; }
                try
                {
                    foreach (string child in Directory.EnumerateDirectories(current))
                    {
                        if (scan.Expired()) return;
                        pending.Push(child);
                    }
                }
                catch (Exception) { scan.Partial = true; }
            }
        }

        private static long TakeDirectoryBytes(string path, SizeScan scan)
        {
            long start = scan.Bytes;
            MeasureDirectory(path, scan);
            return scan.Bytes - start;
        }

        private static string BindingRoot(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 1024 * 1024) return null;
                var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 32 };
                var map = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                object value;
                if (map == null || !map.TryGetValue("Root", out value)) return null;
                string root = value as string;
                return String.IsNullOrEmpty(root) ? null : root;
            }
            catch (Exception) { return null; }
        }

        private static string GitFolder(string path)
        {
            return Path.GetFullPath(path).TrimEnd('\\', '/');
        }

        private List<string> GitMains(out HashSet<string> roots, out bool partial)
        {
            var mains = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            partial = false;
            string directory = Path.Combine(services.Root, "coding-task-bindings");
            try
            {
                if (!Directory.Exists(directory)) return mains;
                foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Length > 1024 * 1024) { partial = true; continue; }
                        var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 32 };
                        var binding = serializer.Deserialize<TaskBinding>(File.ReadAllText(file, Utf8));
                        if (binding == null) continue;
                        if (!String.IsNullOrWhiteSpace(binding.Root)) roots.Add(GitFolder(binding.Root));
                        if (!String.IsNullOrWhiteSpace(binding.Main))
                        {
                            string main = GitFolder(binding.Main);
                            if (seen.Add(main)) mains.Add(main);
                        }
                    }
                    catch (Exception) { partial = true; }
                }
            }
            catch (Exception) { partial = true; }
            return mains;
        }

        private HashSet<string> GitWorktreeGroups(out HashSet<string> roots, out bool partial)
        {
            var mains = GitMains(out roots, out partial);
            var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in new List<string>(roots))
                if (CodingTaskGit.IsTask(root)) groups.Add(GitFolder(Path.GetDirectoryName(root)));
            foreach (string main in mains)
            {
                try
                {
                    if (Directory.Exists(main))
                        foreach (string path in ProjectGit.RegisteredWorktrees(main)) roots.Add(GitFolder(path));
                    groups.Add(GitFolder(GitDefaults.LegacyGroup(main)));
                    groups.Add(GitFolder(GitDefaults.ManagedGroup(main)));
                    groups.Add(GitFolder(GitDefaults.Group(main)));
                }
                catch (Exception) { partial = true; }
            }
            return groups;
        }

        private object GitWorktreeInfo()
        {
            HashSet<string> roots;
            bool partial;
            var groups = GitWorktreeGroups(out roots, out partial);
            var found = new List<string>();
            foreach (string group in groups)
            {
                try
                {
                    if (!Directory.Exists(group)) continue;
                    using (var directory = new LocalOperations.DirectoryLocks(group))
                    {
                        foreach (string child in Directory.EnumerateDirectories(group))
                        {
                            string full = GitFolder(child);
                            if (!roots.Contains(full) && GitDefaults.IsEmptyWorktreeDirectory(full)) found.Add(full);
                        }
                    }
                }
                catch (Exception) { partial = true; }
            }
            int count = found.Count;
            var paths = new List<string>();
            for (int i = 0; i < count && i < 200; i++) paths.Add(found[i]);
            if (count > paths.Count) partial = true;
            return new { paths = paths.ToArray(), count = count, partial = partial };
        }

        private object GitWorktreeClean(Dictionary<string, object> args)
        {
            object raw;
            var items = args != null && args.TryGetValue("paths", out raw) ? raw as IList : null;
            if (items == null) throw new InvalidDataException("缺少要清理的工作树。");
            if (items.Count > 200) throw new InvalidDataException("一次最多清理 200 个工作树。");
            HashSet<string> roots;
            bool partial;
            var groups = GitWorktreeGroups(out roots, out partial);
            if (partial) throw new InvalidDataException("任务登记信息不完整，暂不能清理。");
            var targets = new List<string>();
            foreach (object item in items)
            {
                string given = item as string;
                if (String.IsNullOrWhiteSpace(given)) throw new InvalidDataException("工作树路径无效。");
                string full, parent;
                try
                {
                    full = GitFolder(given);
                    parent = Path.GetDirectoryName(full);
                }
                catch (Exception) { throw new InvalidDataException("工作树路径无效。"); }
                if (parent == null || !groups.Contains(GitFolder(parent)) || roots.Contains(full))
                    throw new InvalidDataException("只能清理已登记项目组目录下未登记的工作树。");
                if (!GitDefaults.IsEmptyWorktreeDirectory(full))
                    throw new InvalidDataException("只能清理七曜留下的空工作树目录。");
                targets.Add(full);
            }
            int deleted = 0, failed = 0;
            foreach (string target in targets)
            {
                try
                {
                    using (var directory = new LocalOperations.DirectoryLocks(Path.GetDirectoryName(target)))
                    {
                        if (!GitDefaults.IsEmptyWorktreeDirectory(target))
                            throw new IOException("工作树目录已变化。");
                        Directory.Delete(target);
                        deleted++;
                    }
                }
                catch (Exception) { failed++; }
            }
            return new { deleted = deleted, failed = failed };
        }

        private static object AutostartInfo()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutostartRunKey, false))
                {
                    return new { enabled = key != null && key.GetValue(AutostartValueName) != null };
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("无法修改开机自启，请检查系统权限。", error);
            }
        }

        private static object SetAutostart(bool enabled)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AutostartRunKey))
                {
                    if (enabled)
                        key.SetValue(AutostartValueName,
                            Convert.ToChar(34) + Application.ExecutablePath + Convert.ToChar(34),
                            Microsoft.Win32.RegistryValueKind.String);
                    else
                        key.DeleteValue(AutostartValueName, false);
                }
                return new { enabled = enabled };
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("无法修改开机自启，请检查系统权限。", error);
            }
        }

        private object StorageInfo()
        {
            string workspaceDir = services.Root;
            string webViewDir = Path.Combine(dataDir, "WebView");
            var logScan = new SizeScan();
            var webScan = new SizeScan();
            var treeScan = new SizeScan();
            long logBytes = TakeDirectoryBytes(Path.Combine(workspaceDir, "logs"), logScan);
            long webViewBytes = TakeDirectoryBytes(webViewDir, webScan);
            int count = 0;
            long bytes = 0;
            bool bindingsPartial = false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string bindingDir = Path.Combine(dataDir, "coding-task-bindings");
            try
            {
                if (Directory.Exists(bindingDir))
                {
                    foreach (string file in Directory.EnumerateFiles(bindingDir, "*.json"))
                    {
                        string root = BindingRoot(file);
                        if (root == null || !seen.Add(root) || !Directory.Exists(root)) continue;
                        bytes += TakeDirectoryBytes(root, treeScan);
                        count++;
                    }
                }
            }
            catch (Exception) { bindingsPartial = true; }
            bool partial = logScan.Partial || webScan.Partial || treeScan.Partial || bindingsPartial;
            return new
            {
                workspaceDir = workspaceDir,
                webViewDir = webViewDir,
                workspaceBytes = FileBytes(Path.Combine(workspaceDir, "workspace.json")),
                configBytes = FileBytes(Path.Combine(workspaceDir, "connections.v1.dpapi")),
                ledgerBytes = FileBytes(Path.Combine(workspaceDir, "official-usage.v1.json")),
                logBytes = logBytes,
                webViewBytes = webViewBytes,
                taskWorktrees = new { count = count, bytes = bytes, partial = partial }
            };
        }

        private object ClearCache()
        {
            string root = Path.Combine(dataDir, "WebView", "EBWebView", "Default");
            string[] names = new string[] {
                "Cache", "Code Cache", "GPUCache", "DawnCache", "GrShaderCache", "ShaderCache",
                Path.Combine("Service Worker", "CacheStorage"), Path.Combine("Service Worker", "ScriptCache")
            };
            var before = new SizeScan();
            long beforeBytes = 0;
            for (int i = 0; i < names.Length; i++)
                beforeBytes += TakeDirectoryBytes(Path.Combine(root, names[i]), before);
            int failed = 0;
            for (int i = 0; i < names.Length; i++)
            {
                string target = Path.Combine(root, names[i]);
                if (!Directory.Exists(target)) continue;
                try { Directory.Delete(target, true); }
                catch (Exception) { failed++; }
            }
            var after = new SizeScan();
            long afterBytes = 0;
            for (int i = 0; i < names.Length; i++)
                afterBytes += TakeDirectoryBytes(Path.Combine(root, names[i]), after);
            long freed = beforeBytes - afterBytes;
            if (freed < 0) freed = 0;
            return new { freedBytes = freed, failed = failed };
        }

        private static bool IsAllowedFile(string path, bool backup)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (backup) return ext == ".json";
            switch (ext)
            {
                case ".txt": case ".md": case ".csv": case ".tsv": case ".log": case ".json": return true;
                default: return false;
            }
        }

        private static object CheckUpdate(string channel)
        {
            if (channel != "stable" && channel != "beta") throw new InvalidDataException("更新通道无效。");
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update.json");
            if (!File.Exists(path)) return new { configured = false, current = Services.Version };
            if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException("更新清单过大。");
            Dictionary<string, object> manifest;
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                manifest = new JavaScriptSerializer { MaxJsonLength = 512 * 1024, RecursionLimit = 32 }
                    .Deserialize<Dictionary<string, object>>(text);
            }
            catch (Exception) { throw new InvalidDataException("更新清单格式无效。"); }
            if (manifest == null) throw new InvalidDataException("更新清单格式无效。");
            object channelsValue;
            IDictionary<string, object> entry = null;
            if (manifest.TryGetValue("channels", out channelsValue))
            {
                var channels = channelsValue as IDictionary<string, object>;
                if (channels == null) throw new InvalidDataException("更新清单格式无效。");
                object selected;
                if (channels.TryGetValue(channel, out selected))
                {
                    entry = selected as IDictionary<string, object>;
                    if (entry == null) throw new InvalidDataException("更新清单格式无效。");
                }
            }
            else if (channel == "stable") entry = manifest;
            if (entry == null) return new { configured = false, current = Services.Version };
            string version = UpdateText(entry, "version");
            if (version.Length > 40 || !System.Text.RegularExpressions.Regex.IsMatch(version,
                @"\A[vV]?\d+(?:\.\d+){0,3}(?:[-+][0-9A-Za-z.-]{1,40})?\z"))
                throw new InvalidDataException("更新清单格式无效。");
            string notes = UpdateText(entry, "notes");
            string publishedAt = UpdateText(entry, "publishedAt");
            if (notes.Length > 4000 || publishedAt.Length > 40) throw new InvalidDataException("更新清单格式无效。");
            string url = UpdateText(entry, "url");
            string releasesUrl = UpdateText(manifest, "releasesUrl");
            ValidateUpdateUrl(url);
            ValidateUpdateUrl(releasesUrl);
            return new
            {
                configured = true, current = Services.Version, version = version, notes = notes,
                url = url, publishedAt = publishedAt, releasesUrl = releasesUrl
            };
        }

        private static string UpdateText(IDictionary<string, object> source, string key)
        {
            object value;
            return source.TryGetValue(key, out value) && value is string ? (string)value : "";
        }

        private static void ValidateUpdateUrl(string value)
        {
            if (String.IsNullOrEmpty(value)) return;
            Uri uri;
            if (value.Length > 4096 || !Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || !String.IsNullOrEmpty(uri.UserInfo))
                throw new InvalidDataException("更新地址无效。");
        }

        async Task<object> PickPreviewFile(){
            if(modalOpen)throw new InvalidOperationException("请先完成当前窗口中的选择。");
            string path;
            modalOpen=true;
            try{
                using(var dialog=new OpenFileDialog{Title="在右侧打开文件",Filter="所有文件 (*.*)|*.*",CheckFileExists=true,RestoreDirectory=true}){
                    if(dialog.ShowDialog(form)!=DialogResult.OK)return null;
                    path=dialog.FileName;
                }
            }finally{modalOpen=false;}
            if (Within(path, protectedDataDirectory) && !Within(path, dataDir))
                throw new InvalidOperationException("此文件不在当前七曜工作区。");
            var file=await Task.Run(()=>{using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))return PreviewFile.Read(path,stream,true);});
            string editable=file.OfficeFormat!=null&&LocalOperations.IsOfficeDestination(path,protectedDataDirectory,Path.GetDirectoryName(webDir))?path:null;
            return preview.Register(file,source:editable);
        }

        object PickWorkbook(string chat){
            using(var pick=new OpenFileDialog{Title="选择要在聊天中读取的工作簿",Filter="Excel 工作簿 (*.xlsx)|*.xlsx",CheckFileExists=true,RestoreDirectory=true}){
                return pick.ShowDialog(form)==DialogResult.OK?local.AttachWorkbook(chat,pick.FileName):null;
            }
        }

        private static bool Within(string file, string directory)
        {
            string root = Path.GetFullPath(directory).TrimEnd('\u005c', '/') + Path.DirectorySeparatorChar;
            return Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        private async Task<object> OpenFileAsync(Dictionary<string, object> args)
        {
            bool backup = Field(args, "kind") == "backup";
            bool workflow = Field(args, "kind") == "workflow";
            bool dlc = Field(args, "kind") == "dlc";
            string path;
            using (var pick = new OpenFileDialog())
            {
                pick.Title = dlc ? "打开本地 DLC" : workflow ? "导入工作流" : backup ? "导入七曜备份" : "选择要交给七曜的文本文件";
                pick.Filter = dlc ? "七曜套件 (*.qydlc)|*.qydlc" : workflow ? "七曜工作流 (*.json)|*.json" : backup ? "七曜备份 (*.json)|*.json" : "文本资料 (*.txt;*.md;*.csv;*.tsv;*.log;*.json)|*.txt;*.md;*.csv;*.tsv;*.log;*.json";
                pick.RestoreDirectory = true;
                pick.CheckFileExists = true;
                pick.Multiselect = false;
                if (pick.ShowDialog(form) != DialogResult.OK) return null;
                path = pick.FileName;
            }
            if (dlc ? !String.Equals(Path.GetExtension(path), ".qydlc", StringComparison.OrdinalIgnoreCase) : !IsAllowedFile(path, backup || workflow))
                throw new InvalidDataException(dlc ? "请选择 .qydlc 套件。" : "请选择支持的文本格式。");
            if (Within(path, protectedDataDirectory)) throw new InvalidOperationException("应用内部数据请通过工作区备份导出。");
            int limit = (backup ? 24 : dlc ? 12 : 4) * 1024 * 1024;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, true))
            {
                if (stream.Length > limit) throw new InvalidDataException(dlc ? "DLC 套件超过 12 MiB。" : backup ? "备份超过 24 MiB。" : "单份文本资料最多 4 MiB。");
                using (var reader = new StreamReader(stream, Utf8, true))
                {
                    string text;
                    try { text = await reader.ReadToEndAsync(); }
                    catch (DecoderFallbackException) { throw new InvalidDataException("请将文件保存为 UTF-8 或带 BOM 的 Unicode 文本。"); }
                    if (text.IndexOf('\0') >= 0) throw new InvalidDataException("文件内容不是可读文本。");
                    return new { name = Path.GetFileName(path), text = text };
                }
            }
        }

        static byte[] ArtifactBytes(Dictionary<string,object> args,string kind)
        {
            var data=Convert.FromBase64String(Bounded(Field(args,"base64"),16*1024*1024));
            if(data.Length<8||(kind=="png"?data[0]!=0x89||data[1]!=0x50||data[2]!=0x4e||data[3]!=0x47:
                data[0]!=0x50||data[1]!=0x4b))throw new InvalidDataException("文件内容与导出格式不符。");
            return data;
        }

        private async Task<object> SaveFileAsync(Dictionary<string, object> args)
        {
            bool backup = Field(args, "kind") == "backup";
            string kind = Field(args, "kind");
            bool office = kind == "docx" || kind == "pptx";
            string mediaType = kind == "jpg" ? "image/jpeg" : kind == "webp" ? "image/webp" : kind == "wav" ? "audio/wav" : "";
            bool binary = office || kind == "png" || mediaType.Length > 0;
            bool artifact = binary || kind == "html" || kind == "tsx";
            string text = Field(args, "text");
            byte[] payload = mediaType.Length > 0 ? NetworkServices.ValidateOfficialMedia(mediaType, Field(args, "base64")) :
                binary ? ArtifactBytes(args,kind) : null;
            if(office)await Task.Run(()=>{
                using(var input=new MemoryStream(payload,false))PreviewFile.Read("导出."+kind,input,true);
            });
            if (Utf8.GetByteCount(text) > (backup ? 24 : 8) * 1024 * 1024)
                throw new InvalidDataException(backup ? "备份超过 24 MiB。" : "导出文本超过 8 MiB。");
            string filename = Bounded(Field(args, "name"), 220);
            if (String.IsNullOrWhiteSpace(filename)) filename = backup ? "七曜备份.json" : "七曜导出.txt";
            foreach (char invalid in Path.GetInvalidFileNameChars()) filename = filename.Replace(invalid, '_');
            string path;
            using (var pick = new SaveFileDialog())
            {
                pick.Title = kind == "workflow" ? "导出工作流" : backup ? "导出七曜备份" : artifact ? "保存作品" : "导出文本";
                pick.Filter = kind == "workflow" ? "七曜工作流 (*.json)|*.json" : backup ? "七曜备份 (*.json)|*.json" : "文本文件|*.txt;*.md;*.csv;*.tsv;*.log;*.json";
                if (artifact) pick.Filter = kind.ToUpperInvariant() + " 文件|*." + kind;
                pick.DefaultExt = artifact ? kind : (backup || kind == "workflow") ? "json" : "txt";
                pick.FileName = filename;
                pick.RestoreDirectory = true;
                pick.OverwritePrompt = true;
                pick.AddExtension = true;
                if (pick.ShowDialog(form) != DialogResult.OK) return null;
                path = Path.GetFullPath(pick.FileName);
            }
            if (artifact ? !String.Equals(Path.GetExtension(path), "." + kind, StringComparison.OrdinalIgnoreCase) : !IsAllowedFile(path, backup || kind == "workflow")) throw new InvalidDataException("请选择支持的文件扩展名。");
            if (Within(path, protectedDataDirectory) || Within(path, webDir)) throw new InvalidOperationException("请选择应用内部数据和界面资源以外的保存位置。");
            if(office){
                if(!LocalOperations.IsOfficeDestination(path,protectedDataDirectory,Path.GetDirectoryName(webDir)))
                    throw new InvalidOperationException("请选择应用目录以外的保存位置。");
                string revision=LocalOperations.OfficeRevision(path);
                await Task.Run(()=>LocalOperations.SaveOffice(path,payload,revision,replace=>replace()));
                return new { name = Path.GetFileName(path) };
            }
            await Task.Run(delegate
            {
                string temp = Path.Combine(Path.GetDirectoryName(path), ".qiyao-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] bytes = payload ?? Utf8.GetBytes(text);
                        f.Write(bytes, 0, bytes.Length);
                        f.Flush(true);
                    }
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            });
            return new { name = Path.GetFileName(path) };
        }
    }
}
