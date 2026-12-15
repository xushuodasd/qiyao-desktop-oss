using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Qiyao
{
    internal sealed class TitleBar : MenuStrip
    {
        private readonly Action<string> command;
        private readonly Font menuFont = new Font("Microsoft YaHei UI", 9.5f);
        private readonly ToolStripButton previous, next, maximize, sidebar;
        // Match the workspace surface and navigation ink, hover and selection colors.
        private static readonly Color Surface = Color.FromArgb(252, 251, 253);
        private static readonly Color Ink = Color.FromArgb(41, 40, 50);
        private static readonly Color HoverFill = Color.FromArgb(234, 231, 239);
        private static readonly Color PressedFill = Color.FromArgb(231, 227, 239);
        private static readonly Color Edge = Color.FromArgb(226, 223, 231);
        private static readonly Color MistSurface = Color.FromArgb(236, 235, 201);
        private static readonly Color MistHover = Color.FromArgb(224, 231, 213);
        private static readonly Color MistPressed = Color.FromArgb(215, 224, 204);
        private static readonly Color DarkSurface = Color.FromArgb(29, 32, 39);
        private static readonly Color DarkInk = Color.FromArgb(233, 231, 239);
        private static readonly Color DarkHover = Color.FromArgb(45, 49, 59);
        private static readonly Color DarkPressed = Color.FromArgb(53, 58, 69);
        private static readonly Color DarkEdge = Color.FromArgb(50, 53, 61);
        private bool mist;
        private bool dark;

        internal void SetTheme(string theme)
        {
            mist=theme=="mist";
            dark=theme=="dark";
            BackColor=dark?DarkSurface:(mist?MistSurface:Surface);
            ForeColor=dark?DarkInk:Ink;
            Renderer=new ToolStripProfessionalRenderer(new BarColors(mist,dark)) { RoundedEdges=false };
            foreach(ToolStripItem item in Items){
                var menu=item as ToolStripMenuItem;
                if(menu==null)continue;
                menu.ForeColor=dark?DarkInk:Ink;
                foreach(ToolStripItem entry in menu.DropDownItems)entry.ForeColor=dark?DarkInk:Ink;
                menu.DropDown.Renderer=Renderer;
                menu.DropDown.BackColor=BackColor;
                menu.DropDown.ForeColor=dark?DarkInk:Ink;
            }
            Invalidate();
        }

        internal TitleBar(Action<string> command)
        {
            this.command = command;
            Dock = DockStyle.Top;
            GripStyle = ToolStripGripStyle.Hidden;
            AutoSize = false;
            BackColor = Surface;
            ForeColor = Ink;
            Font = menuFont;
            ShowItemToolTips = true;
            Renderer = new ToolStripProfessionalRenderer(new BarColors(false,false)) { RoundedEdges = false };
            AccessibleName = "窗口标题栏";
            sidebar = AddIcon("sidebar", "收起侧栏", false);
            previous = AddIcon("back", "后退", false);
            next = AddIcon("forward", "前进", false);
            previous.Enabled = next.Enabled = false;
            AddMenu("文件", "新建任务", "new", "设置", "settings", "退出七曜", "exit");
            AddMenu("编辑", "撤销", "undo", "剪切", "cut", "复制", "copy", "粘贴", "paste", "全选", "selectAll");
            AddMenu("视图", "切换侧栏", "sidebar", "搜索命令", "palette", "资料库", "docs");
            AddMenu("帮助", "快捷键", "shortcuts", "关于七曜", "about");
            AddIcon("close", "关闭", true);
            maximize = AddIcon("maximize", "最大化", true);
            AddIcon("minimize", "最小化", true);
            ApplyScale();
        }

        private ToolStripButton AddIcon(string key, string label, bool right)
        {
            var button = new Glyph(key) {
                Name = key, AccessibleName = label, ToolTipText = label,
                Alignment = right ? ToolStripItemAlignment.Right : ToolStripItemAlignment.Left,
                AutoSize = false, Margin = Padding.Empty, Overflow = ToolStripItemOverflow.Never
            };
            button.Click += delegate { command(key); };
            Items.Add(button);
            return button;
        }

        private void AddMenu(string title, params string[] entries)
        {
            var menu = new ToolStripMenuItem(title) { ForeColor = Ink };
            menu.DropDown.Renderer = Renderer;
            menu.DropDown.BackColor = Surface;
            menu.DropDown.ForeColor = Ink;
            for (int i = 0; i < entries.Length; i += 2)
            {
                string key = entries[i + 1];
                var item = new ToolStripMenuItem(entries[i]) { ForeColor = Ink };
                item.Click += delegate { command(key); };
                menu.DropDownItems.Add(item);
            }
            Items.Add(menu);
        }

        internal void ApplyScale()
        {
            using (var graphics = CreateGraphics())
            {
                float scale = graphics.DpiX / 96f;
                Height = (int)Math.Round(35 * scale);
                Padding = new Padding((int)(6 * scale), 0, 0, 0);
                foreach (ToolStripItem item in Items)
                    if (item is Glyph)
                        item.Size = new Size((int)Math.Round((item.Alignment == ToolStripItemAlignment.Right ? 46 : 30) * scale), Height);
            }
        }

        internal void Navigation(bool back, bool forward, bool rail)
        {
            previous.Enabled = back;
            next.Enabled = forward;
            sidebar.ToolTipText = sidebar.AccessibleName = rail ? "收起侧栏" : "展开侧栏";
        }

        internal void SetMaximized(bool value)
        {
            maximize.ToolTipText = maximize.AccessibleName = value ? "向下还原" : "最大化";
            ((Glyph)maximize).Restored = value;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) menuFont.Dispose();
        }

        protected override void WndProc(ref Message m)
        {
            const int hitTest = 0x84;
            if (m.Msg == hitTest && GetItemAt(PointToClient(Cursor.Position)) == null)
            {
                m.Result = new IntPtr(-1); // Let the form hit-test the draggable space.
                return;
            }
            base.WndProc(ref m);
        }

        private sealed class Glyph : ToolStripButton
        {
            private readonly string key;
            internal bool Restored;
            internal Glyph(string key) { this.key = key; }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var state = g.Save();
                bool highlighted = Enabled && (Selected || Pressed);
                bool closing = highlighted && key == "close";
                var bar=Owner as TitleBar;
                bool useMist=bar!=null&&bar.mist;
                bool useDark=bar!=null&&bar.dark;
                if (highlighted) g.Clear(closing ? Color.FromArgb(178, 47, 60) :
                    Pressed ? (useDark?DarkPressed:(useMist?MistPressed:PressedFill)) : (useDark?DarkHover:(useMist?MistHover:HoverFill)));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float unit = g.DpiX / 96f;
                g.TranslateTransform((Width - 16 * unit) / 2, (Height - 16 * unit) / 2);
                g.ScaleTransform(unit, unit);
                using (var p = new Pen(closing ? Color.White : Enabled ? (useDark?DarkInk:Ink) : (useDark?Color.FromArgb(122, 126, 138):Color.FromArgb(151, 147, 159)), 1.25f))
                {
                    switch (key)
                    {
                        case "sidebar": g.DrawRectangle(p, 1, 2, 14, 12); g.DrawLine(p, 6, 2, 6, 14); break;
                        case "back": g.DrawLines(p,new[]{new Point(10,3),new Point(5,8),new Point(10,13)}); break;
                        case "forward": g.DrawLines(p,new[]{new Point(6,3),new Point(11,8),new Point(6,13)}); break;
                        case "close": g.DrawLine(p,3,3,13,13); g.DrawLine(p,13,3,3,13); break;
                        case "minimize": g.DrawLine(p,2,8,14,8); break;
                        case "maximize":
                            if (Restored) {g.DrawRectangle(p,2,5,9,9); g.DrawLines(p,new[]{new Point(5,4),new Point(5,2),new Point(14,2),new Point(14,11),new Point(12,11)});}
                            else g.DrawRectangle(p,3,3,10,10);
                            break;
                    }
                }
                g.Restore(state);
            }
        }

        private sealed class BarColors : ProfessionalColorTable
        {
            readonly Color background,hover,pressed,edge;
            internal BarColors(bool mist,bool dark)
            {
                if(dark){background=DarkSurface;hover=DarkHover;pressed=DarkPressed;edge=DarkEdge;return;}
                background=mist?MistSurface:Surface;
                hover=mist?MistHover:HoverFill;
                pressed=mist?MistPressed:PressedFill;
                edge=Edge;
            }
            public override Color MenuStripGradientBegin { get { return background; } }
            public override Color MenuStripGradientEnd { get { return background; } }
            public override Color ToolStripDropDownBackground { get { return background; } }
            public override Color ImageMarginGradientBegin { get { return background; } }
            public override Color ImageMarginGradientMiddle { get { return background; } }
            public override Color ImageMarginGradientEnd { get { return background; } }
            public override Color MenuItemSelected { get { return hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return MenuItemSelected; } }
            public override Color MenuItemSelectedGradientEnd { get { return MenuItemSelected; } }
            public override Color MenuItemPressedGradientBegin { get { return pressed; } }
            public override Color MenuItemPressedGradientMiddle { get { return pressed; } }
            public override Color MenuItemPressedGradientEnd { get { return pressed; } }
            public override Color MenuItemBorder { get { return MenuItemSelected; } }
            public override Color MenuBorder { get { return edge; } }
        }
    }
}
