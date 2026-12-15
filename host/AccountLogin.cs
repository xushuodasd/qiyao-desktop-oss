using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Qiyao
{
    internal sealed class AccountLogin : Form
    {
        private readonly bool darkChrome;
        private readonly Color canvas;
        private readonly Color ink;
        private readonly Color muted;
        private readonly Color primaryFill;
        private readonly Color primaryInk;
        private readonly Color accent;
        private readonly Color notice;
        private readonly Color outline;

        private readonly DesktopAccount account;
        private readonly uint activateMessage;
        private readonly DesktopWindowPlacement startingPlacement;
        private readonly Screen launchScreen;
        private readonly Font bodyFont = new Font("Microsoft YaHei UI", 11f);
        private readonly Font headingFont = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold);
        private readonly Icon windowIcon;
        private readonly Image brandImage;
        private readonly Button signIn, cancel;
        private readonly Label status;
        private CancellationTokenSource attempt;
        private bool busy, closeAfterAttempt;

        internal bool SignedIn { get; private set; }
        internal DesktopWindowPlacement Placement { get; private set; }

        internal AccountLogin(DesktopAccount account, bool restore, string message, uint activateMessage,
            DesktopWindowPlacement startingPlacement)
        {
            this.account = account;
            this.activateMessage = activateMessage;
            this.startingPlacement = startingPlacement;
            darkChrome = PreferDarkChrome();
            if (darkChrome)
            {
                canvas = Color.FromArgb(33, 33, 33);
                ink = Color.FromArgb(244, 244, 244);
                muted = Color.FromArgb(168, 168, 168);
                primaryFill = Color.FromArgb(236, 236, 236);
                primaryInk = Color.FromArgb(24, 24, 24);
                accent = Color.FromArgb(138, 180, 248);
                notice = Color.FromArgb(242, 139, 130);
                outline = Color.FromArgb(90, 90, 90);
            }
            else
            {
                canvas = Color.FromArgb(252, 252, 252);
                ink = Color.FromArgb(24, 24, 24);
                muted = Color.FromArgb(110, 110, 110);
                primaryFill = Color.FromArgb(33, 33, 33);
                primaryInk = Color.FromArgb(255, 255, 255);
                accent = Color.FromArgb(26, 115, 232);
                notice = Color.FromArgb(185, 28, 28);
                outline = Color.FromArgb(180, 180, 180);
            }

            Text = "七曜";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            launchScreen = DesktopWindowPlacement.LaunchScreen(startingPlacement);
            Location = launchScreen.WorkingArea.Location;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            Font = bodyFont;
            BackColor = WindowCanvas;
            DoubleBuffered = true;
            windowIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (windowIcon != null) Icon = windowIcon;
            brandImage = LoadBrand(windowIcon, darkChrome);
            Image chromeBrand = brandImage;
            if (chromeBrand == null && windowIcon != null) chromeBrand = windowIcon.ToBitmap();

            var chrome = new LoginChrome(this, WindowCanvas, ink, muted, chromeBrand) { Dock = DockStyle.Top };

            var surface = new LoginCanvas(WindowCanvas) {
                Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMargin = new Size(16, 16), BackColor = WindowCanvas,
            };
            var content = new TableLayoutPanel {
                ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = WindowCanvas,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows,
            };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
            if (brandImage != null)
            {
                content.Controls.Add(new PictureBox {
                    Image = brandImage, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(56, 56),
                    Anchor = AnchorStyles.None, Margin = new Padding(0, 0, 0, 28), TabStop = false,
                    BackColor = Color.Transparent,
                });
            }
            var heading = Copy("登录七曜", ink, new Padding(0, 0, 0, 36));
            heading.Font = headingFont;
            content.Controls.Add(heading);

            signIn = new LoginPillButton("继续登录", primaryFill, primaryInk, true, false, outline, accent) {
                Name = "accountSignIn", Size = new Size(300, 48), Anchor = AnchorStyles.None, Margin = Padding.Empty,
            };
            cancel = new LoginPillButton("取消登录", Color.Transparent, ink, false, true, outline, accent) {
                Name = "accountCancelSignIn", Size = new Size(300, 48), Anchor = AnchorStyles.None,
                Margin = new Padding(0, 12, 0, 0), Visible = false,
            };
            status = Copy("", muted, new Padding(0, 16, 0, 0));
            status.Name = "accountSignInStatus";
            status.AccessibleRole = AccessibleRole.StatusBar;
            status.Visible = false;

            content.Controls.Add(signIn);
            content.Controls.Add(cancel);
            content.Controls.Add(status);
            surface.Controls.Add(content);
            surface.Layout += delegate { CenterContent(surface, content); };
            content.SizeChanged += delegate { CenterContent(surface, content); };
            Controls.Add(surface);
            Controls.Add(chrome);

            SetStatus(message, true);
            AcceptButton = signIn;
            ActiveControl = signIn;
            signIn.Click += async delegate { await SignInAsync(); };
            cancel.Click += delegate { CancelAttempt(); };
            if (restore) Shown += async delegate { await RestoreAsync(message); };
        }

        private Color WindowCanvas { get { return SystemInformation.HighContrast ? SystemColors.Window : canvas; } }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return parameters;
            }
        }

        private static bool PreferDarkChrome()
        {
            if (SystemInformation.HighContrast) return false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object value = key == null ? null : key.GetValue("AppsUseLightTheme");
                    if (value is int) return (int)value == 0;
                }
            }
            catch (System.Security.SecurityException) { }
            catch (IOException) { }
            return false;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (SystemInformation.HighContrast) return;
            int round = 2;
            DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            DesktopWindowPlacement.ApplyLogin(this, launchScreen.WorkingArea);
        }

        protected override void WndProc(ref Message m)
        {
            if (activateMessage != 0 && m.Msg == activateMessage)
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                return;
            }
            const int hitTest = 0x84;
            if (m.Msg == hitTest && WindowState != FormWindowState.Maximized)
            {
                base.WndProc(ref m);
                if ((int)m.Result == 1)
                {
                    Point point = PointToClient(Cursor.Position);
                    int grip = Math.Max(6, (int)Math.Round(8f * DeviceDpi / 96f));
                    bool left = point.X <= grip, right = point.X >= ClientSize.Width - grip;
                    bool top = point.Y <= grip, bottom = point.Y >= ClientSize.Height - grip;
                    if (top && left) m.Result = (IntPtr)13;
                    else if (top && right) m.Result = (IntPtr)14;
                    else if (bottom && left) m.Result = (IntPtr)16;
                    else if (bottom && right) m.Result = (IntPtr)17;
                    else if (left) m.Result = (IntPtr)10;
                    else if (right) m.Result = (IntPtr)11;
                    else if (top) m.Result = (IntPtr)12;
                    else if (bottom) m.Result = (IntPtr)15;
                }
                return;
            }
            base.WndProc(ref m);
        }

        private void ToggleMaximized()
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Escape && attempt != null)
            {
                CancelAttempt();
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (attempt != null)
            {
                closeAfterAttempt = e.CloseReason == CloseReason.UserClosing;
                e.Cancel = closeAfterAttempt;
                CancelAttempt();
            }
            base.OnFormClosing(e);
        }

        private static Label Copy(string value, Color color, Padding margin)
        {
            return new Label {
                Text = value, AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(320, 0),
                TextAlign = ContentAlignment.MiddleCenter, Margin = margin, UseMnemonic = false,
                BackColor = Color.Transparent,
                ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : color,
            };
        }

        private static Image LoadBrand(Icon windowIcon, bool darkChrome)
        {
            string name = darkChrome ? "brand-mark-dark.png" : "brand-mark-light.png";
            foreach (string candidate in new[] {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web", name),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web", "brand.png"),
            })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    using (var image = Image.FromFile(candidate))
                        return new Bitmap(image);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
            }
            return windowIcon == null ? null : windowIcon.ToBitmap();
        }

        private static void CenterContent(Panel canvas, Control content)
        {
            var scroll = canvas.AutoScrollPosition;
            int x = Math.Max(canvas.AutoScrollMargin.Width, (canvas.ClientSize.Width - content.Width) / 2) + scroll.X;
            int y = Math.Max(canvas.AutoScrollMargin.Height, (canvas.ClientSize.Height - content.Height) / 2) + scroll.Y;
            var location = new Point(x, y);
            if (content.Location != location) content.Location = location;
        }

        private void SetStatus(string value, bool isError = false)
        {
            status.Text = value ?? "";
            status.Visible = status.Text.Length > 0;
            status.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : isError ? notice : muted;
        }

        private void SetBusy(bool value, bool canCancel)
        {
            busy = value;
            signIn.Enabled = !value;
            cancel.Visible = value && canCancel;
            cancel.Enabled = cancel.Visible;
        }

        private async Task RestoreAsync(string message)
        {
            SetBusy(true, false);
            SetStatus("正在确认本机账号…");
            try
            {
                var session = await account.RestoreAsync();
                if (IsDisposed) return;
                if (session != null) CompleteLogin();
                else SetStatus(account.Current == null ? message : "暂时无法在线确认，请检查网络。", true);
            }
            catch (Exception error)
            {
                if (!IsDisposed) SetStatus(error.Message, true);
            }
            finally
            {
                if (!IsDisposed)
                {
                    SetBusy(false, false);
                    ActiveControl = signIn;
                }
            }
        }

        private async Task SignInAsync()
        {
            if (busy) return;

            bool success = false;
            using (var cancellation = new CancellationTokenSource())
            {
                attempt = cancellation;
                SetBusy(true, true);
                SetStatus("请在浏览器完成授权。等待返回七曜…");
                try
                {
                    await account.SignInAsync(account.Address, cancellation.Token);
                    if (cancellation.IsCancellationRequested)
                    {
                        // Sign-in may already have saved a new device while this continuation waited for the UI.
                        var revoked = await account.SignOutAsync();
                        if (!IsDisposed) SetStatus(revoked ? "已取消登录。" : "已取消登录。联网后可在 OS 上确认设备撤销状态。");
                    }
                    else success = true;
                }
                catch (OperationCanceledException)
                {
                    if (!IsDisposed)
                        SetStatus(cancellation.IsCancellationRequested ? "已取消登录。" : "等待登录超时，请重试。",
                            !cancellation.IsCancellationRequested);
                }
                catch (Exception error)
                {
                    if (!IsDisposed) SetStatus(error.Message, true);
                }
                finally { attempt = null; }
            }
            if (IsDisposed) return;
            SetBusy(false, false);
            if (closeAfterAttempt) Close();
            else if (success) CompleteLogin();
            else signIn.Focus();
        }

        private void CancelAttempt()
        {
            if (attempt == null || attempt.IsCancellationRequested) return;
            cancel.Enabled = false;
            SetStatus("正在取消登录…");
            attempt.Cancel();
        }

        private void CompleteLogin()
        {
            Placement = DesktopWindowPlacement.Capture(this);
            SignedIn = true;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                if (brandImage != null) brandImage.Dispose();
                if (windowIcon != null) windowIcon.Dispose();
                headingFont.Dispose();
                bodyFont.Dispose();
            }
        }

        private sealed class LoginChrome : Panel
        {
            private readonly AccountLogin host;
            private readonly Color ink;
            private readonly Color muted;
            private readonly Button minimize, maximize, close;
            private readonly Label title;
            private Point dragOrigin;
            private bool dragging;

            internal LoginChrome(AccountLogin host, Color fill, Color ink, Color muted, Image brand)
            {
                this.host = host;
                this.ink = ink;
                this.muted = muted;
                Dock = DockStyle.Top;
                BackColor = fill;
                DoubleBuffered = true;
                Padding = new Padding(Scale(12), 0, Scale(4), 0);

                if (brand != null)
                {
                    Controls.Add(new PictureBox {
                        Image = new Bitmap(brand), SizeMode = PictureBoxSizeMode.Zoom,
                        Size = new Size(Scale(16), Scale(16)), Location = new Point(Scale(14), Scale(12)),
                        BackColor = Color.Transparent, TabStop = false,
                    });
                }

                title = new Label {
                    Text = "七曜", AutoSize = true, ForeColor = ink, BackColor = Color.Transparent,
                    Font = new Font("Microsoft YaHei UI", 9.5f), Location = new Point(Scale(38), Scale(10)),
                    UseMnemonic = false,
                };
                Controls.Add(title);

                close = ChromeButton("关闭", "close");
                maximize = ChromeButton("最大化", "maximize");
                minimize = ChromeButton("最小化", "minimize");
                close.Click += delegate { host.Close(); };
                maximize.Click += delegate { host.ToggleMaximized(); };
                minimize.Click += delegate { host.WindowState = FormWindowState.Minimized; };
                Controls.Add(close);
                Controls.Add(maximize);
                Controls.Add(minimize);
                Height = Scale(40);
                LayoutButtons();
                MouseDoubleClick += delegate { host.ToggleMaximized(); };
                title.MouseDoubleClick += delegate { host.ToggleMaximized(); };
                MouseDown += BeginDrag;
                MouseMove += DragMove;
                MouseUp += delegate { dragging = false; };
                title.MouseDown += BeginDrag;
                title.MouseMove += DragMove;
                title.MouseUp += delegate { dragging = false; };
                host.Resize += delegate {
                    maximize.AccessibleName = maximize.Text = host.WindowState == FormWindowState.Maximized ? "向下还原" : "最大化";
                    LayoutButtons();
                    Invalidate();
                };
            }

            private Button ChromeButton(string label, string key)
            {
                var button = new ChromeGlyph(key, ink, muted, BackColor) {
                    AccessibleName = label, Text = label, Size = new Size(Scale(46), Scale(40)),
                    TabStop = false, Cursor = Cursors.Hand,
                };
                return button;
            }

            private void LayoutButtons()
            {
                if (close == null || maximize == null || minimize == null) return;
                close.Location = new Point(Width - close.Width - Scale(2), 0);
                maximize.Location = new Point(close.Left - maximize.Width, 0);
                minimize.Location = new Point(maximize.Left - minimize.Width, 0);
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                LayoutButtons();
            }

            private void BeginDrag(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || host.WindowState == FormWindowState.Maximized) return;
                dragging = true;
                dragOrigin = e.Location;
                if (sender != this) dragOrigin = PointToClient(((Control)sender).PointToScreen(e.Location));
            }

            private void DragMove(object sender, MouseEventArgs e)
            {
                if (!dragging || e.Button != MouseButtons.Left) return;
                Point origin = sender == this ? e.Location : PointToClient(((Control)sender).PointToScreen(e.Location));
                host.Location = new Point(host.Left + origin.X - dragOrigin.X, host.Top + origin.Y - dragOrigin.Y);
            }

            private int Scale(int value)
            {
                return (int)Math.Round(value * (DeviceDpi <= 0 ? 1f : DeviceDpi / 96f));
            }

            private sealed class ChromeGlyph : Button
            {
                private readonly string key;
                private readonly Color ink;
                private readonly Color fill;

                internal ChromeGlyph(string key, Color ink, Color muted, Color fill)
                {
                    this.key = key;
                    this.ink = ink;
                    this.fill = fill;
                    FlatStyle = FlatStyle.Flat;
                    FlatAppearance.BorderSize = 0;
                    BackColor = fill;
                    ForeColor = ink;
                    UseMnemonic = false;
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    var g = e.Graphics;
                    bool hover = ClientRectangle.Contains(PointToClient(MousePosition));
                    bool closing = hover && key == "close";
                    g.Clear(closing ? Color.FromArgb(196, 43, 28) : hover ? ControlPaint.Light(fill, .18f) : fill);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    float unit = g.DpiX / 96f;
                    g.TranslateTransform((Width - 16 * unit) / 2, (Height - 16 * unit) / 2);
                    g.ScaleTransform(unit, unit);
                    using (var pen = new Pen(closing ? Color.White : ink, 1.25f))
                    {
                        if (key == "close")
                        {
                            g.DrawLine(pen, 3, 3, 13, 13);
                            g.DrawLine(pen, 13, 3, 3, 13);
                        }
                        else if (key == "minimize") g.DrawLine(pen, 2, 8, 14, 8);
                        else
                        {
                            var owner = FindForm();
                            if (owner != null && owner.WindowState == FormWindowState.Maximized)
                            {
                                g.DrawRectangle(pen, 2, 5, 9, 9);
                                g.DrawLines(pen, new[] {
                                    new Point(5, 4), new Point(5, 2), new Point(14, 2), new Point(14, 11), new Point(12, 11),
                                });
                            }
                            else g.DrawRectangle(pen, 3, 3, 10, 10);
                        }
                    }
                }

                protected override void OnMouseMove(MouseEventArgs e)
                {
                    base.OnMouseMove(e);
                    Invalidate();
                }

                protected override void OnMouseLeave(EventArgs e)
                {
                    base.OnMouseLeave(e);
                    Invalidate();
                }
            }
        }

        private sealed class LoginCanvas : Panel
        {
            private readonly Color fill;

            internal LoginCanvas(Color fill)
            {
                this.fill = fill;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(SystemInformation.HighContrast ? SystemColors.Window : fill);
            }
        }

        private sealed class LoginPillButton : Button
        {
            private readonly bool primary;
            private readonly bool outlined;
            private readonly Color border;
            private readonly Color focus;

            internal LoginPillButton(string label, Color fill, Color ink, bool primary, bool outlined,
                Color border, Color focus)
            {
                Text = AccessibleName = label;
                BackColor = fill;
                ForeColor = ink;
                this.primary = primary;
                this.outlined = outlined;
                this.border = border;
                this.focus = focus;
                FlatStyle = SystemInformation.HighContrast ? FlatStyle.System : FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                UseMnemonic = false;
                Cursor = Cursors.Hand;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (SystemInformation.HighContrast)
                {
                    base.OnPaint(e);
                    return;
                }

                var g = e.Graphics;
                g.Clear(Parent == null ? SystemColors.Control : Parent.BackColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int diameter = Math.Max(2, Height - 1);
                using (var path = new GraphicsPath())
                {
                    path.AddArc(0, 0, diameter, diameter, 180, 90);
                    path.AddArc(Width - diameter - 1, 0, diameter, diameter, 270, 90);
                    path.AddArc(Width - diameter - 1, Height - diameter - 1, diameter, diameter, 0, 90);
                    path.AddArc(0, Height - diameter - 1, diameter, diameter, 90, 90);
                    path.CloseFigure();

                    bool hover = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
                    if (outlined)
                    {
                        Color edge = !Enabled ? ControlPaint.Light(border, .35f)
                            : hover ? ControlPaint.Dark(border, .12f) : border;
                        using (var pen = new Pen(edge, 1.5f)) g.DrawPath(pen, path);
                    }
                    else
                    {
                        Color fill = !Enabled ? ControlPaint.Light(BackColor, .18f)
                            : hover ? ControlPaint.Light(BackColor, .08f) : BackColor;
                        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                    }

                    if (Focused && ShowFocusCues)
                        using (var pen = new Pen(primary ? Color.FromArgb(160, 160, 160) : focus, 2f))
                            g.DrawPath(pen, path);
                }

                Color text = Enabled ? ForeColor : Color.FromArgb(120, 120, 120);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                Invalidate();
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                Invalidate();
            }
        }

        internal static void PrepareWorkspace(string root, string target, Func<bool> confirmImport)
        {
            if (Directory.Exists(target)) return;
            string claimed = Path.Combine(root, "legacy-workspace-account.txt");
            string workspaceName = Path.GetFileName(target);
            bool alreadyClaimed = File.Exists(claimed);
            bool import = alreadyClaimed
                ? String.Equals(File.ReadAllText(claimed).Trim(), workspaceName, StringComparison.Ordinal)
                : (File.Exists(Path.Combine(root, "workspace.json")) || File.Exists(Path.Combine(root, "workspace.json.bak"))) && confirmImport();
            if (!import)
            {
                Directory.CreateDirectory(target);
                return;
            }

            string parent = Path.GetDirectoryName(target);
            Directory.CreateDirectory(parent);
            string staging = Path.Combine(parent, ".import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                foreach (string name in new[] { "workspace.json", "workspace.json.bak", "connections.v1.dpapi" })
                {
                    string source = Path.Combine(root, name);
                    if (File.Exists(source) && (File.GetAttributes(source) & FileAttributes.ReparsePoint) == 0)
                        File.Copy(source, Path.Combine(staging, name));
                }
                foreach (string folder in new[] { "资料库", "chat-images", "chat-pdfs", "scheduled-runs" })
                    CopyFolder(Path.Combine(root, folder), Path.Combine(staging, folder));
                CopyCataloguedLibrary(root, staging);
                if (!alreadyClaimed)
                {
                    using (var marker = new FileStream(claimed, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] identity = Encoding.ASCII.GetBytes(workspaceName);
                        marker.Write(identity, 0, identity.Length);
                        marker.Flush(true);
                    }
                }
                Directory.Move(staging, target);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }

        private static void CopyCataloguedLibrary(string root, string staging)
        {
            string marker = Path.Combine(root, "library-root.txt");
            if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(marker).Length > 4096) return;
            string source = File.ReadAllText(marker).Trim();
            if (!Path.IsPathRooted(source) || !Directory.Exists(source)) return;
            source = Path.GetFullPath(source);
            string rootPrefix = root.TrimEnd('\\') + "\\";
            string sourcePrefix = source.TrimEnd('\\') + "\\";
            if (sourcePrefix.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) ||
                rootPrefix.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase)) return;
            var reader = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 96 };
            IList catalog = null;
            foreach (string name in new[] { "workspace.json", "workspace.json.bak" })
            {
                string workspace = Path.Combine(staging, name);
                if (!File.Exists(workspace) || new FileInfo(workspace).Length > reader.MaxJsonLength) continue;
                try
                {
                    var parsed = reader.Deserialize<Dictionary<string, object>>(File.ReadAllText(workspace));
                    object documents;
                    if (parsed != null && parsed.TryGetValue("documents", out documents)) catalog = documents as IList;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                if (catalog != null) break;
            }
            if (catalog == null) return;
            string destination = Path.Combine(staging, "资料库");
            foreach (object item in catalog)
            {
                var entry = item as IDictionary<string, object>;
                if (entry == null) continue;
                string relative = DesktopAccount.Field(entry, "relativePath").Replace('/', '\\');
                if (relative.Length == 0 || Path.IsPathRooted(relative)) continue;
                bool ordinary = true;
                foreach (string part in relative.Split('\\'))
                    if (part.Length == 0 || part == "." || part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)) ordinary = false;
                if (!ordinary) continue;
                string file = Path.Combine(source, relative);
                if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                var parent = new FileInfo(file).Directory;
                while (parent != null && ordinary)
                {
                    ordinary = (parent.Attributes & FileAttributes.ReparsePoint) == 0;
                    parent = parent.Parent;
                }
                if (!ordinary) continue;
                var target = Path.Combine(destination, relative);
                if (File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
        }

        private static void CopyFolder(string source, string destination)
        {
            if (!Directory.Exists(source) || (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) return;
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                    File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            foreach (string directory in Directory.GetDirectories(source))
                CopyFolder(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    internal sealed class DesktopWindowPlacement
    {
        private readonly Rectangle normalBounds;
        private readonly bool maximized;

        private DesktopWindowPlacement(Rectangle normalBounds, bool maximized)
        {
            this.normalBounds = normalBounds;
            this.maximized = maximized;
        }

        internal static DesktopWindowPlacement Capture(Form form)
        {
            return new DesktopWindowPlacement(form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds,
                form.WindowState == FormWindowState.Maximized);
        }

        internal static Screen LaunchScreen(DesktopWindowPlacement placement)
        {
            return placement == null ? Screen.FromPoint(Cursor.Position) : Screen.FromRectangle(placement.normalBounds);
        }

        internal static void Apply(Form form, Rectangle area, DesktopWindowPlacement placement)
        {
            form.MinimumSize = new Size(Math.Min(500, area.Width), Math.Min(420, area.Height));
            if (placement == null)
            {
                int defaultWidth = Math.Max(form.MinimumSize.Width, (int)Math.Round(area.Width * 0.75));
                int defaultHeight = Math.Max(form.MinimumSize.Height, (int)Math.Round(area.Height * 0.82));
                form.Bounds = new Rectangle(area.Left + (area.Width - defaultWidth) / 2,
                    area.Top + (area.Height - defaultHeight) / 2, defaultWidth, defaultHeight);
                return;
            }

            var bounds = placement.normalBounds;
            int width = Math.Min(area.Width, Math.Max(form.MinimumSize.Width, bounds.Width));
            int height = Math.Min(area.Height, Math.Max(form.MinimumSize.Height, bounds.Height));
            form.Bounds = new Rectangle(Math.Max(area.Left, Math.Min(bounds.Left, area.Right - width)),
                Math.Max(area.Top, Math.Min(bounds.Top, area.Bottom - height)), width, height);
            if (placement.maximized) form.WindowState = FormWindowState.Maximized;
        }

        // Compact login frame: width ≈ φ⁻² of the shorter screen edge, height = width × φ.
        internal static void ApplyLogin(Form form, Rectangle area)
        {
            const double phi = 1.6180339887;
            int shorter = Math.Min(area.Width, area.Height);
            int width = (int)Math.Round(shorter / (phi * phi));
            width = Math.Max(360, Math.Min(480, Math.Min(width, area.Width - 24)));
            int height = (int)Math.Round(width * phi);
            height = Math.Max(520, Math.Min(height, Math.Min((int)Math.Round(area.Height * 0.72), area.Height - 24)));
            form.MinimumSize = new Size(Math.Min(360, area.Width), Math.Min(520, area.Height));
            form.Bounds = new Rectangle(area.Left + (area.Width - width) / 2,
                area.Top + (area.Height - height) / 2, width, height);
        }
    }
}
