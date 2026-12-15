using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Qiyao
{
    internal static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool smoke = Array.IndexOf(args, "--smoke-test") >= 0;
            string defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qiyao-OSS");
            string directory = defaultDir;
            try
            {
                int index = Array.IndexOf(args, "--data-dir");
                if (index >= 0)
                {
                    if (index + 1 >= args.Length) throw new ArgumentException("缺少数据目录。");
                    directory = Path.GetFullPath(args[index + 1]);
                }
                else if (smoke) directory = Path.Combine(Path.GetTempPath(), "Qiyao-smoke-" + Guid.NewGuid().ToString("N"));
                directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
                if (smoke && String.Equals(directory, defaultDir, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("验证需要独立的数据目录。");
                Directory.CreateDirectory(directory);
                string digest;
                using (var sha = SHA256.Create())
                    digest = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(directory.ToUpperInvariant()))).Replace("-", "");
                uint activate = RegisterWindowMessage("Qiyao.Activate." + digest);
                bool created;
                using (var singleton = new Mutex(true, @"Local\Qiyao-" + digest, out created))
                {
                    if (!created)
                    {
                        if (!smoke) PostMessage(new IntPtr(0xffff), activate, IntPtr.Zero, IntPtr.Zero);
                        return smoke ? 3 : 0;
                    }
                    try
                    {
                        if (smoke)
                        {
                            using (var form = new DesktopForm(directory, true, activate, null))
                            {
                                Application.Run(form);
                                return form.ExitCode;
                            }
                        }
                        using (var account = new DesktopAccount(directory))
                        {
                            bool restore = true;
                            string message = null;
                            DesktopWindowPlacement placement = null;
                            while (true)
                            {
                                using (var login = new AccountLogin(account, restore, message, activate, placement))
                                {
                                    Application.Run(login);
                                    if (!login.SignedIn) return 0;
                                    // Login uses a compact custom frame; open the workspace at the normal app size.
                                    placement = null;
                                }
                                string workspace = account.WorkspaceDirectory();
                                AccountLogin.PrepareWorkspace(directory, workspace, () =>
                                    WorkspaceDialog.Present(null, "导入旧版七曜工作区",
                                        "将旧版工作区和其中已登记的资料复制到「" + account.Current.DisplayName + "」的本机工作区吗？",
                                        "导入旧版资料", true));
                                using (var form = new DesktopForm(workspace, false, activate, account, placement))
                                {
                                    Application.Run(form);
                                    if (!form.AccountChange) return form.ExitCode;
                                    restore = false;
                                    message = form.AccountMessage;
                                    placement = form.AccountPlacement;
                                    if (form.AccountSignOut)
                                    {
                                        try
                                        {
                                            if (!Task.Run(() => account.SignOutAsync()).GetAwaiter().GetResult())
                                                message = "本机已退出。联网后可在 OS 上确认设备撤销状态。";
                                        }
                                        catch (Exception error)
                                        {
                                            message = "本机登录凭证未能清除：" + error.Message;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    finally { singleton.ReleaseMutex(); }
                }
            }
            catch (Exception error)
            {
                if (smoke) WriteSmokeResult(directory, false, error.Message, null);
                else WorkspaceDialog.Present(null, "七曜未能启动", error.Message, "关闭", false, true);
                return 1;
            }
        }

        internal static void WriteSmokeResult(string directory, bool ok, string issue, object info)
        {
            var json = new JavaScriptSerializer();
            try
            {
                var value = new { ok = ok, error = issue, info = info, at = DateTime.UtcNow.ToString("o") };
                File.WriteAllText(Path.Combine(directory, "desktop-smoke.json"), json.Serialize(value), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class DesktopForm : Form
    {
        internal const string OriginHost = "qiyao.example";
        internal const string StartUrl = "https://" + OriginHost + "/index.html";
        private const int SizeMessage = 0x0005;
        private const int WindowPositionChangedMessage = 0x0047;
        private const int SizeRestored = 0, SizeMinimized = 1, SizeMaximized = 2;
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsZoomed(IntPtr window);

        internal int ExitCode { get; private set; }
        private readonly string dataDir;
        private readonly string webDir;
        private readonly bool smoke;
        private readonly uint activateMessage;
        private readonly Services services;
        private readonly DesktopAccount account;
        private readonly System.Windows.Forms.Timer accountCheck = new System.Windows.Forms.Timer();
        internal bool AccountChange { get; private set; }
        internal bool AccountSignOut { get; private set; }
        internal string AccountMessage { get; private set; }
        internal DesktopWindowPlacement AccountPlacement { get; private set; }
        private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer();
        private NotifyIcon tray;
        private bool hasSchedules, exitRequested, closeToTray;
        private bool allowMicrophone;
        private readonly System.Windows.Forms.Timer notificationHide = new System.Windows.Forms.Timer();
        private WebView2 browser;
        private TitleBar titleBar;
        private bool customChrome;
        private bool windowSizeWasNonNormal;
        private bool processingWindowPosition;
        private bool preserveNativeRestoreBounds;
        private DateTime lastAutoRecovery = DateTime.MinValue;
        private bool closing, finished, starting, allowClose, pageReady;
        private TaskCompletionSource<string> pendingFlush;
        private string flushToken;
        private readonly Screen launchScreen;
        private readonly DesktopWindowPlacement startingPlacement;

        internal DesktopForm(string dataDir, bool smoke, uint activateMessage, DesktopAccount account,
            DesktopWindowPlacement startingPlacement = null)
        {
            this.dataDir = dataDir;
            this.smoke = smoke;
            this.activateMessage = activateMessage;
            this.account = account;
            this.startingPlacement = startingPlacement;
            webDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web");
            if (!File.Exists(Path.Combine(webDir, "index.html")))
                throw new FileNotFoundException("未找到 web/index.html。请将完整发布包解压到同一文件夹。");
            services = new Services(dataDir, account == null ? null : account.DataDirectory);
            DiagnosticsLog.Write(services.Root, "启动 七曜 " + Services.Version);
            Text = "七曜";
            customChrome = true;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = Color.FromArgb(249, 249, 251);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.Manual;
            launchScreen = DesktopWindowPlacement.LaunchScreen(startingPlacement);
            Location = launchScreen.WorkingArea.Location;
            if (smoke) { ShowInTaskbar = false; Opacity = 0; }
            clock.Interval = 60000;
            clock.Tick += delegate
            {
                var current = browser;
                if (current == null || current.IsDisposed || current.CoreWebView2 == null) return;
                try { if (IsTrustedPage(current.CoreWebView2.Source)) current.CoreWebView2.PostWebMessageAsJson("{\"event\":\"clock\"}"); }
                catch (InvalidOperationException) { }
                catch (COMException) { }
            };
            watchdog.Interval = 45000;
            watchdog.Tick += delegate { FinishSmoke(false, "桌面启动验证超时。", null); };
            notificationHide.Interval = 8000;
            notificationHide.Tick += delegate
            {
                notificationHide.Stop();
                if (tray != null && Visible && !closeToTray) tray.Visible = false;
            };
            ExitCode = smoke ? 1 : 0;
            FormClosing += BeforeClosing;
            accountCheck.Interval = 60000;
            accountCheck.Tick += async delegate {
                accountCheck.Stop();
                if (closing || AccountChange || account == null) return;
                try
                {
                    if (await account.VerifyAsync(true) == null && !IsDisposed && !closing)
                        ReturnToLogin(false, "设备会话需要重新验证。");
                    else if (!IsDisposed && !closing && !AccountChange)
                        PublishAccountStatus();
                }
                catch (Exception error)
                {
                    if (!IsDisposed && !closing) ReturnToLogin(false, error.Message);
                }
                finally { if (!IsDisposed && !closing && !AccountChange) accountCheck.Start(); }
            };
            Shown += async delegate {
                if (smoke) watchdog.Start();
                if (account != null) accountCheck.Start();
                await StartBrowserAsync();
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            DesktopWindowPlacement.Apply(this, launchScreen.WorkingArea, startingPlacement);
        }

        internal static bool IsTrustedPage(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                uri.IsDefaultPort && uri.UserInfo.Length == 0 && String.Equals(uri.IdnHost, OriginHost, StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath == "/index.html";
        }

        static bool IsTrustedOrigin(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                String.Equals(uri.IdnHost, OriginHost, StringComparison.OrdinalIgnoreCase);
        }

        static bool LibraryFrame(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) return false;
            if (uri.Scheme == "blob") return true;
            return uri.Scheme == "about" && (uri.AbsolutePath == "blank" || uri.AbsolutePath == "srcdoc");
        }

        protected override void WndProc(ref Message m)
        {
            if (customChrome && m.Msg == 0x83 && m.WParam != IntPtr.Zero)
            {
                // Use the system's sizing frame but reclaim the caption for our menu strip.
                int left = Marshal.ReadInt32(m.LParam), top = Marshal.ReadInt32(m.LParam, 4);
                base.WndProc(ref m);
                int frame = Marshal.ReadInt32(m.LParam) - left;
                Marshal.WriteInt32(m.LParam, 4, top + (IsZoomed(m.HWnd) ? frame : 1));
                m.Result = IntPtr.Zero;
                return;
            }
            if (customChrome && m.Msg == 0x84 && titleBar != null && !titleBar.IsDisposed)
            {
                long coords = m.LParam.ToInt64();
                Point p = PointToClient(new Point((short)coords, (short)(coords >> 16)));
                if (titleBar.Bounds.Contains(p))
                {
                    m.Result = new IntPtr(p.Y < 3 && WindowState == FormWindowState.Normal ? 12 : 2);
                    return;
                }
            }
            if (activateMessage != 0 && m.Msg == activateMessage)
            {
                ShowWorkspace();
                return;
            }
            if (m.Msg == WindowPositionChangedMessage)
            {
                bool wasProcessing = processingWindowPosition;
                bool wasPreserving = preserveNativeRestoreBounds;
                processingWindowPosition = true;
                preserveNativeRestoreBounds = false;
                try { base.WndProc(ref m); }
                finally
                {
                    processingWindowPosition = wasProcessing;
                    preserveNativeRestoreBounds = wasPreserving;
                }
                return;
            }
            if (m.Msg == SizeMessage)
            {
                int sizeState = m.WParam.ToInt32();
                bool restoring = sizeState == SizeRestored && windowSizeWasNonNormal;
                if (sizeState == SizeRestored || sizeState == SizeMinimized || sizeState == SizeMaximized)
                    windowSizeWasNonNormal = sizeState != SizeRestored;
                base.WndProc(ref m);
                // Defer the guard until native resize callbacks have installed the new bounds.
                if (restoring && processingWindowPosition) preserveNativeRestoreBounds = true;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == 0x2e0 && titleBar != null && !titleBar.IsDisposed) titleBar.ApplyScale();
        }

        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            // Windows has already restored the outer bounds. WinForms then replays its saved
            // client size using a standard caption, which this window replaces with a menu strip.
            if (preserveNativeRestoreBounds && WindowState == FormWindowState.Normal && specified == BoundsSpecified.All)
            {
                preserveNativeRestoreBounds = false;
                base.SetBoundsCore(Left, Top, Width, Height, specified);
            }
            else
                base.SetBoundsCore(x, y, width, height, specified);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (account != null && account.TakeWorkspaceActivationRequest()) Activate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (titleBar != null && !titleBar.IsDisposed) titleBar.SetMaximized(WindowState == FormWindowState.Maximized);
        }

        internal void NavigationState(bool back, bool forward, bool rail)
        {
            if (titleBar != null) titleBar.Navigation(back, forward, rail);
        }

        internal void ScheduleState(bool enabled) { hasSchedules = enabled; }

        private void ShowWorkspace()
        {
            if (tray != null) tray.Visible = false;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        private void EnsureTray()
        {
            if (tray != null) return;
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开七曜", null, delegate { ShowWorkspace(); });
            menu.Items.Add("退出七曜", null, delegate { exitRequested = true; Close(); });
            tray = new NotifyIcon { Icon = Icon, Text = "七曜", ContextMenuStrip = menu };
            tray.DoubleClick += delegate { ShowWorkspace(); };
            tray.BalloonTipClicked += delegate { ShowWorkspace(); };
        }

        private void HideToTray()
        {
            EnsureTray();
            tray.Visible = true;
            Hide();
        }

        internal void SetCloseToTray(bool enabled) { closeToTray = enabled; }
        internal void SetMicrophone(bool enabled) { allowMicrophone = enabled; }

        internal void Notify(string title, string body, bool sound)
        {
            if (smoke) return;
            EnsureTray();
            if (tray != null)
            {
                tray.Visible = true;
                notificationHide.Stop();
                notificationHide.Start();
            }
            NotificationToast.Show(this, title, body, sound, ShowWorkspace);
        }

        private void WindowCommand(string key)
        {
            switch (key)
            {
                case "close": Close(); return;
                case "exit": exitRequested = true; Close(); return;
                case "minimize": WindowState = FormWindowState.Minimized; return;
                case "maximize": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; return;
                case "about":
                    WorkspaceDialog.Present(this, "关于七曜", "桌面版  " + Services.Version, "关闭", false, true); return;
            }
            if (!pageReady || browser == null || browser.IsDisposed || browser.CoreWebView2 == null ||
                !IsTrustedPage(browser.CoreWebView2.Source)) return;
            browser.Focus();
            switch (key)
            {
                case "undo": SendKeys.Send("^z"); return;
                case "cut": SendKeys.Send("^x"); return;
                case "copy": SendKeys.Send("^c"); return;
                case "paste": SendKeys.Send("^v"); return;
                case "selectAll": SendKeys.Send("^a"); return;
            }
            browser.CoreWebView2.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(new { @event = "window-command", command = key }));
        }

        internal object AccountStatus()
        {
            var session = account == null ? null : account.Current;
            return session == null ? null : new { displayName = session.DisplayName, orgName = session.OrgName, offline = session.Offline };
        }

        private void PublishAccountStatus()
        {
            var view = browser;
            if (view == null || view.IsDisposed) return;
            try
            {
                var core = view.CoreWebView2;
                if (core != null && IsTrustedPage(core.Source))
                    core.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(new { @event = "account-status", account = AccountStatus() }));
            }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }

        internal async Task<bool> AccountCommandAsync(string command)
        {
            if (account == null || account.Current == null || closing || AccountChange || pendingFlush != null)
                return false;
            switch (command)
            {
                case "account.signOut":
                    if (WorkspaceDialog.Present(this, "退出当前账号", "本机工作区将关闭，后台定时任务会停止。", "退出账号", true))
                        ReturnToLogin(true, "已退出账号。");
                    return true;
                case "account.switch":
                    if (WorkspaceDialog.Present(this, "切换七曜账号", "当前工作区与定时任务将关闭。在浏览器选择「使用其他账号」。", "切换账号", true))
                        ReturnToLogin(true, "请在浏览器选择要登录的账号。");
                    return true;
                case "account.devices":
                    await ShowDevicesAsync();
                    return true;
                default:
                    throw new ArgumentException("未知的账号操作。", "command");
            }
        }

        private void ReturnToLogin(bool signOut, string message)
        {
            AccountChange = true;
            AccountSignOut = signOut;
            AccountMessage = message;
            AccountPlacement = DesktopWindowPlacement.Capture(this);
            exitRequested = true;
            accountCheck.Stop();
            if (!signOut) Hide();
            Close();
        }

        private async Task ShowDevicesAsync()
        {
            try
            {
                await AccountDevices.ShowAsync(this, account);
            }
            catch (Exception error)
            {
                if (!IsDisposed) WorkspaceDialog.Present(this, "设备管理", error.Message, "关闭", false, true);
            }
        }

        private async void BeforeClosing(object sender, FormClosingEventArgs e)
        {
            if (!smoke && !allowClose && !exitRequested && pendingFlush == null && pageReady && (hasSchedules || closeToTray) && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            clock.Stop();
            watchdog.Stop();
            if (smoke || allowClose || !pageReady || browser == null || browser.IsDisposed || browser.CoreWebView2 == null)
            {
                closing = true;
                return;
            }
            e.Cancel = true;
            if (pendingFlush != null) return;
            var view = browser;
            pendingFlush = new TaskCompletionSource<string>();
            var completion = pendingFlush.Task;
            flushToken = Guid.NewGuid().ToString("N");
            view.Enabled = false;
            string issue;
            try
            {
                string script = "(async()=>{let error='';try{window.QyStudio?.holdSchedules(true);await window.QyApp?.flush();await window.QyStudio?.flush();await window.qy?.flush();if(window.QyPreview?.hasEdits())error='右侧有尚未保存的 Office 文档。';else if(window.QyApp?.busy()||window.QyStudio?.busy()||window.QySettings?.busy()||window.QyConnectors?.busy())error='有任务仍在执行，退出可能中断任务。'}catch(e){error=String(e.message||e)}chrome.webview.postMessage({id:'host-close',method:'native.close.ready',args:{token:'" + flushToken + "',error}})})()";
                var send = view.CoreWebView2.ExecuteScriptAsync(script);
                if (await Task.WhenAny(send, Task.Delay(5000)) != send) throw new TimeoutException("等待界面响应超时。");
                await send;
                issue = await Task.WhenAny(completion, Task.Delay(7000)) == completion ? await completion : "保存状态尚未确认。";
            }
            catch (Exception failure) { issue = failure.Message; }
            finally { pendingFlush = null; flushToken = null; if (!view.IsDisposed) view.Enabled = true; }
            if (!String.IsNullOrEmpty(issue) && (!AccountChange || AccountSignOut))
            {
                if (!Visible) ShowWorkspace();
                bool exit = WorkspaceDialog.Present(this, "仍要退出七曜？", "最近的修改可能尚未保存。\n\n" + issue, "仍然退出", true);
                if (!exit) {
                    exitRequested = false;
                    AccountChange = AccountSignOut = false;
                    if (account != null) accountCheck.Start();
                    if (!view.IsDisposed) await view.CoreWebView2.ExecuteScriptAsync("window.QyStudio?.holdSchedules(false)");
                    clock.Start(); return;
                }
            }
            allowClose = true;
            BeginInvoke(new Action(Close));
        }

        internal void CompleteFlush(string token, string issue)
        {
            var pending = pendingFlush;
            if (pending != null && token == flushToken) pending.TrySetResult(issue);
        }

        private async Task StartBrowserAsync()
        {
            if (starting || closing) return;
            starting = true;
            pageReady = false;
            clock.Stop();
            try
            {
                var children = new Control[Controls.Count];
                Controls.CopyTo(children, 0);
                Controls.Clear();
                browser = null;
                foreach (var child in children) child.Dispose();
                titleBar = new TitleBar(WindowCommand);
                Controls.Add(titleBar);
                MainMenuStrip = titleBar;
                titleBar.SetMaximized(WindowState == FormWindowState.Maximized);
                var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(dataDir, "WebView"));
                if (closing) return;
                var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
                browser = view;
                Controls.Add(view);
                view.BringToFront();
                await view.EnsureCoreWebView2Async(environment);
                if (closing || view != browser) return;
                var core = view.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsWebMessageEnabled = true;
                core.SetVirtualHostNameToFolderMapping(OriginHost, webDir, CoreWebView2HostResourceAccessKind.Deny);
                core.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e) { e.Cancel = !IsTrustedPage(e.Uri); };
                core.FrameNavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e) { e.Cancel = !LibraryFrame(e.Uri); };
                core.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
                core.LaunchingExternalUriScheme += delegate(object sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e) { e.Cancel = true; };
                core.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs e) { e.State = e.PermissionKind == CoreWebView2PermissionKind.Microphone && allowMicrophone && IsTrustedOrigin(e.Uri) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny; };
                core.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) { e.Cancel = true; };
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
                core.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs e)
                {
                    Uri uri;
                    if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out uri)) return;
                    if (uri.Scheme == "data" || uri.Scheme == "blob" || uri.Scheme == "about") return;
                    if (uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.IdnHost == OriginHost) return;
                    e.Response = environment.CreateWebResourceResponse(null, 403, "Blocked", "Content-Length: 0");
                };
                var bridge = new NativeBridge(this, services, dataDir, webDir,view,account);
                core.WebMessageReceived += async delegate(object sender, CoreWebView2WebMessageReceivedEventArgs e)
                {
                    if (closing || browser != view || !IsTrustedPage(e.Source) || !IsTrustedPage(core.Source)) return;
                    try { await bridge.ProcessAsync(e.WebMessageAsJson, core); }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                    catch (COMException) { }
                };
                core.ProcessFailed += delegate(object sender, CoreWebView2ProcessFailedEventArgs e)
                {
                    if (closing || view != browser) return;
                    if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited &&
                        e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
                    BeginInvoke(new Action(async delegate
                    {
                        if (closing || browser != view) return;
                        if (smoke || DateTime.UtcNow - lastAutoRecovery < TimeSpan.FromSeconds(30))
                            StartupFailure("桌面渲染进程已退出，请重新加载。");
                        else { lastAutoRecovery = DateTime.UtcNow; await StartBrowserAsync(); }
                    }));
                };
                core.NavigationCompleted += async delegate(object sender, CoreWebView2NavigationCompletedEventArgs e)
                {
                    if (closing || view != browser) return;
                    if (!e.IsSuccess)
                    {
                        if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                            StartupFailure("界面加载失败：" + e.WebErrorStatus.ToString());
                        return;
                    }
                    if (!IsTrustedPage(core.Source)) return;
                    pageReady = true;
                    clock.Start();
                    if (!smoke) return;
                    const string script = @"(async()=>{for(let i=0;i<200&&!window.QY_APP_READY;i++)await new Promise(r=>setTimeout(r,100));const id='host-smoke-ping';chrome.webview.addEventListener('message',function got(e){if(!e.data||e.data.id!==id)return;chrome.webview.removeEventListener('message',got);chrome.webview.postMessage({id:'host-smoke-done',method:'native.smoke.done',args:{pong:e.data.result==='pong',title:document.title,controls:document.querySelectorAll('button,input,textarea').length,ready:document.readyState,appReady:!!window.QY_APP_READY&&!!document.querySelector('#qy-prompt')}})});chrome.webview.postMessage({id,method:'native.ping',args:{}})})()";
                    try { await core.ExecuteScriptAsync(script); }
                    catch (Exception error) { FinishSmoke(false, error.Message, null); }
                };
                core.Navigate(StartUrl);
            }
            catch (Exception error)
            {
                if (!closing) StartupFailure("请确认 Microsoft Edge WebView2 Runtime 已安装，并检查数据目录是否可写。\n\n" + error.Message);
            }
            finally { starting = false; }
        }

        private void StartupFailure(string detail)
        {
            clock.Stop();
            pageReady = false;
            if (smoke) { FinishSmoke(false, detail, null); return; }
            if (browser != null) browser.Visible = false;
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(32), FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = BackColor };
            panel.Controls.Add(new Label { Text = "七曜暂时无法打开", Font = new Font("Microsoft YaHei UI", 16), AutoSize = true });
            panel.Controls.Add(new Label { Text = detail, MaximumSize = new Size(700, 0), AutoSize = true, Margin = new Padding(3, 12, 3, 12) });
            var retry = new Button { Text = "重新加载", AutoSize = true };
            retry.Click += async delegate { await StartBrowserAsync(); };
            panel.Controls.Add(retry);
            Controls.Add(panel);
            panel.BringToFront();
        }

        internal void SetTheme(string theme) { if(titleBar!=null)titleBar.SetTheme(theme); }

        internal void SetZoom(double factor)
        {
            var view = browser;
            if (view == null || view.IsDisposed) return;
            try { view.ZoomFactor = factor; }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            catch (COMException) { }
        }

        internal void ReportSmoke(IDictionary<string, object> data)
        {
            if (!smoke || finished) return;
            object pong, controls, title, appReady;
            Rectangle area = launchScreen.WorkingArea;
            data["window"] = new { x = Left, y = Top, width = Width, height = Height };
            data["workArea"] = new { x = area.X, y = area.Y, width = area.Width, height = area.Height };
            bool titleReady = titleBar != null && browser != null && titleBar.Top == 0 &&
                titleBar.Width == ClientSize.Width && browser.Top == titleBar.Bottom;
            data["titleBarReady"] = titleReady;
            data["titleBarColor"] = titleBar==null?"":ColorTranslator.ToHtml(titleBar.BackColor);
            bool success = data.TryGetValue("pong", out pong) && Object.Equals(pong, true) &&
                data.TryGetValue("title", out title) && Convert.ToString(title).Contains("七曜") &&
                data.TryGetValue("controls", out controls) && Convert.ToInt32(controls) > 0 &&
                data.TryGetValue("appReady", out appReady) && Object.Equals(appReady, true) && titleReady;
            string issue = success ? CheckSmokeWindowRestore() : "未找到产品界面或原生桥回应。";
            FinishSmoke(issue == null, issue, data);
        }

        private string CheckSmokeWindowRestore()
        {
            Rectangle original = Bounds;
            int width = Math.Max(MinimumSize.Width, original.Width - 48);
            int height = Math.Max(MinimumSize.Height, original.Height - 40);
            var resized = new Rectangle(original.X + (original.Width - width) / 2,
                original.Y + (original.Height - height) / 2, width, height);
            foreach (Rectangle bounds in new[] { original, resized })
            {
                Bounds = bounds;
                Rectangle before = Bounds;
                Rectangle beforeClient = RectangleToScreen(ClientRectangle);
                WindowCommand("maximize");
                if (WindowState != FormWindowState.Maximized) return "自检未能最大化工作台。";
                WindowCommand("maximize");
                if (WindowState != FormWindowState.Normal || Bounds != before)
                    return "工作台恢复后的窗口范围不同：" + before + " → " + Bounds;
                Rectangle restoredClient = RectangleToScreen(ClientRectangle);
                if (restoredClient != beforeClient)
                    return "工作台恢复后的客户区范围不同：" + beforeClient + " → " + restoredClient;
            }
            return null;
        }

        private void FinishSmoke(bool success, string issue, object info)
        {
            if (!smoke || finished) return;
            finished = true;
            ExitCode = success ? 0 : 1;
            watchdog.Stop();
            Program.WriteSmokeResult(dataDir, success, issue, info);
            BeginInvoke(new Action(Close));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closing = true;
                watchdog.Dispose();
                clock.Dispose();
                accountCheck.Dispose();
                NotificationToast.Dismiss();
                if (tray != null)
                {
                    var pendingTray = tray;
                    tray = null;
                    pendingTray.Visible = false;
                    var menu = pendingTray.ContextMenuStrip;
                    pendingTray.Dispose();
                    if (menu != null) menu.Dispose();
                }
                notificationHide.Dispose();
                var disposable = (object)services as IDisposable;
                if (disposable != null) disposable.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
