using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Qiyao
{
    internal sealed class WorkspaceDialog : Form
    {
        readonly Font headingFont = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
        readonly Font bodyFont = new Font("Microsoft YaHei UI", 10f);
        static readonly Color Ink = Color.FromArgb(43, 40, 51);
        static readonly Color Muted = Color.FromArgb(95, 90, 107);
        static readonly Color Card = Color.FromArgb(255, 255, 255);
        static readonly Color Rule = Color.FromArgb(223, 219, 230);
        static readonly Color Danger = Color.FromArgb(160, 56, 70);
        static readonly Color Quiet = Color.FromArgb(244, 242, 247);

        internal static bool Present(Form owner, string title, string message, string action, bool danger, bool single = false)
        {
            bool scrim = owner != null && !owner.IsDisposed && !SystemInformation.HighContrast;
            using (var shade = scrim ? DialogScrim.ShowFor(owner) : null)
            using (var dialog = new WorkspaceDialog(owner, title, message, action, danger, single))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }

        private WorkspaceDialog(Form owner, string title, string message, string action, bool danger, bool single)
        {
            Text = AccessibleName = title;
            AccessibleDescription = message;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = SystemInformation.HighContrast ? SystemColors.Window : Card;
            Font = bodyFont;
            var screen = owner == null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(owner);
            using (var g = Graphics.FromHwnd(owner == null ? IntPtr.Zero : owner.Handle))
            {
                Func<int,int> px = n => (int)Math.Round(n * g.DpiX / 96);
                int width = Math.Min(px(440), screen.WorkingArea.Width - px(24)), pad = px(28);
                int inner = width - 2 * pad, y = pad;
                var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
                int headingHeight = TextRenderer.MeasureText(g,title,headingFont,new Size(inner,int.MaxValue),flags).Height + px(2);
                var heading = new Label {Text=title, Font=headingFont, ForeColor=SystemInformation.HighContrast?SystemColors.WindowText:Ink,
                    UseMnemonic=false, Bounds=new Rectangle(pad,y,inner,headingHeight)};
                Controls.Add(heading);
                y += headingHeight + px(12);
                int measured = TextRenderer.MeasureText(g,message,bodyFont,new Size(inner-px(4),int.MaxValue),flags).Height + px(7);
                int height = Math.Min(measured, Math.Max(px(54), Math.Min(px(300), screen.WorkingArea.Height/2)));
                var copy = new TextBox { Text=message.Replace("\r\n","\n").Replace("\n","\r\n"), Multiline=true,
                    AccessibleName="操作说明", ReadOnly=true, BorderStyle=BorderStyle.None, BackColor=BackColor,
                    ForeColor=SystemInformation.HighContrast?SystemColors.WindowText:Muted,
                    TabStop=measured>height, ScrollBars=measured>height?ScrollBars.Vertical:ScrollBars.None,
                    Bounds=new Rectangle(pad,y,inner,height)};
                Controls.Add(copy);
                y += height + px(26);
                var primary = new DialogButton(action, danger?Danger:Ink, Color.White, true, danger?Danger:Ink);
                int buttonWidth = Math.Max(px(88),TextRenderer.MeasureText(g,action,bodyFont).Width+px(34));
                primary.SetBounds(width-pad-buttonWidth,y,buttonWidth,px(38));
                primary.DialogResult=DialogResult.OK;
                Controls.Add(primary);
                if(single){AcceptButton=CancelButton=primary;ActiveControl=primary;}
                else{
                    var cancel = new DialogButton("取消", Quiet, Color.FromArgb(61,57,71), false, Color.FromArgb(226,222,233));
                    cancel.SetBounds(primary.Left-px(10)-px(78),y,px(78),px(38));
                    cancel.DialogResult=DialogResult.Cancel;cancel.TabIndex=0;primary.TabIndex=1;
                    Controls.Add(cancel);CancelButton=AcceptButton=cancel;ActiveControl=cancel;
                }
                ClientSize=new Size(width,y+primary.Height+px(24));
            }
        }

        sealed class DialogScrim : Form
        {
            DialogScrim()
            {
                FormBorderStyle=FormBorderStyle.None;
                ShowInTaskbar=false;
                StartPosition=FormStartPosition.Manual;
                BackColor=Color.Black;
                Opacity=0.24;
                TabStop=false;
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get { var p=base.CreateParams; p.ExStyle|=0x08000000; return p; }
            }
            internal static DialogScrim ShowFor(Form owner)
            {
                var scrim=new DialogScrim();
                scrim.Owner=owner;
                scrim.Bounds=owner.Bounds;
                scrim.Show();
                return scrim;
            }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round=2;
            DwmSetWindowAttribute(Handle,33,ref round,sizeof(int));
        }
        protected override CreateParams CreateParams {
            get {var p=base.CreateParams;p.ClassStyle|=0x20000;return p;}
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using(var pen=new Pen(SystemInformation.HighContrast?SystemColors.WindowText:Rule))
                e.Graphics.DrawRectangle(pen,0,0,ClientSize.Width-1,ClientSize.Height-1);
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if(disposing){headingFont.Dispose();bodyFont.Dispose();}
        }

        internal sealed class DialogButton : Button
        {
            readonly bool accent;
            readonly Color edge;
            internal DialogButton(string label, Color fill, Color ink, bool primary, Color border)
            {
                Text=AccessibleName=label;BackColor=fill;ForeColor=ink;accent=primary;edge=border;
                FlatStyle=SystemInformation.HighContrast?FlatStyle.System:FlatStyle.Flat;
                FlatAppearance.BorderSize=0;UseMnemonic=false;Cursor=Cursors.Hand;
            }
            protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Invalidate();}
            protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Invalidate();}
            protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);Invalidate();}
            protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Invalidate();}
            protected override void OnPaint(PaintEventArgs e)
            {
                if(SystemInformation.HighContrast){base.OnPaint(e);return;}
                var g=e.Graphics;g.Clear(Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
                int radius=Math.Min(Height/2,(int)Math.Round(10*g.DpiX/96));
                using(var path=new GraphicsPath()){
                    path.AddArc(0,0,radius,radius,180,90);path.AddArc(Width-radius-1,0,radius,radius,270,90);
                    path.AddArc(Width-radius-1,Height-radius-1,radius,radius,0,90);path.AddArc(0,Height-radius-1,radius,radius,90,90);path.CloseFigure();
                    bool inside=ClientRectangle.Contains(PointToClient(MousePosition));
                    bool pressed=inside&&(MouseButtons&MouseButtons.Left)!=0;
                    float shift=pressed ? 0.16f : (inside ? 0.08f : 0f);
                    Color fill = !Enabled ? ControlPaint.Light(BackColor, .52f) : shift>0?ControlPaint.Dark(BackColor, shift):BackColor;
                    using(var brush=new SolidBrush(fill))g.FillPath(brush,path);
                    using(var pen=new Pen(!Enabled?ControlPaint.Light(edge,.5f):edge))g.DrawPath(pen,path);
                    if(Focused&&ShowFocusCues)using(var pen=new Pen(accent?Color.White:Color.FromArgb(118,109,128),2))g.DrawPath(pen,path);
                }
                TextRenderer.DrawText(g,Text,Font,ClientRectangle,Enabled ? ForeColor : Color.FromArgb(69, 66, 79),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
            }
        }
    }
}
