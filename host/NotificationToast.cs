using System;
using System.Drawing;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Qiyao
{
    internal sealed class NotificationToast : Form
    {
        static readonly Color Ink = Color.FromArgb(43, 40, 51);
        static readonly Color Muted = Color.FromArgb(95, 90, 107);
        static readonly Color Card = Color.FromArgb(255, 255, 255);
        static readonly Color Rule = Color.FromArgb(223, 219, 230);
        static NotificationToast current;
        readonly Font titleFont = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
        readonly Font bodyFont = new Font("Microsoft YaHei UI", 9.5f);
        readonly Timer autoClose = new Timer();
        Action activate;

        private NotificationToast(Form owner, string title, string body, Action activate)
        {
            if (title == null) title = "";
            if (body == null) body = "";
            this.activate = activate;
            Text = AccessibleName = title;
            AccessibleDescription = body;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = SystemInformation.HighContrast ? SystemColors.Window : Card;
            Font = bodyFont;

            Screen screen = owner == null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(owner);
            using (Graphics g = Graphics.FromHwnd(owner == null ? IntPtr.Zero : owner.Handle))
            {
                Func<int, int> px = n => (int)Math.Round(n * g.DpiX / 96);
                int pad = px(18);
                int width = Math.Min(px(380), Math.Max(px(220), screen.WorkingArea.Width - px(32)));
                int inner = width - 2 * pad;
                TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                int titleHeight = TextRenderer.MeasureText(g, title, titleFont, new Size(inner, int.MaxValue), flags).Height;
                var heading = new Label
                {
                    Text = title, Font = titleFont, UseMnemonic = false, AutoSize = false,
                    BackColor = BackColor,
                    ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Ink,
                    Bounds = new Rectangle(pad, pad, inner, titleHeight)
                };
                Controls.Add(heading);
                int measured = TextRenderer.MeasureText(g, body, bodyFont, new Size(inner - px(2), int.MaxValue), flags).Height;
                int bodyHeight = Math.Min(measured + px(2), px(64));
                var copy = new TextBox
                {
                    Text = body.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                    Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
                    BackColor = BackColor, TabStop = false,
                    ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Muted,
                    ScrollBars = measured + px(2) > bodyHeight ? ScrollBars.Vertical : ScrollBars.None,
                    Bounds = new Rectangle(pad, pad + titleHeight + px(6), inner, bodyHeight)
                };
                Controls.Add(copy);
                heading.Click += delegate { ActivateAndClose(); };
                copy.Click += delegate { ActivateAndClose(); };
                Click += delegate { ActivateAndClose(); };
                ClientSize = new Size(width, pad + titleHeight + px(6) + bodyHeight + pad);
                Location = new Point(
                    Math.Max(screen.WorkingArea.X, screen.WorkingArea.Right - Width - px(16)),
                    Math.Max(screen.WorkingArea.Y, screen.WorkingArea.Bottom - Height - px(16)));
            }
            autoClose.Interval = 6000;
            autoClose.Tick += delegate { autoClose.Stop(); Close(); };
        }

        internal static void Show(Form owner, string title, string body, bool sound, Action activate)
        {
            Dismiss();
            if (sound)
            {
                try { SystemSounds.Asterisk.Play(); }
                catch (Exception) { }
            }
            var toast = new NotificationToast(owner, title, body, activate);
            current = toast;
            toast.Show();
        }

        internal static void Dismiss()
        {
            NotificationToast toast = current;
            current = null;
            if (toast != null && !toast.IsDisposed)
            {
                try { toast.Close(); }
                catch (Exception) { }
            }
        }

        void ActivateAndClose()
        {
            Action callback = activate;
            activate = null;
            autoClose.Stop();
            Close();
            if (callback != null)
            {
                try { callback(); }
                catch (Exception) { }
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x00000080;
                return p;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            autoClose.Start();
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = 2;
                DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            }
            catch (Exception) { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : Rule))
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                autoClose.Dispose();
                titleFont.Dispose();
                bodyFont.Dispose();
                if (current == this) current = null;
            }
        }
    }
}
