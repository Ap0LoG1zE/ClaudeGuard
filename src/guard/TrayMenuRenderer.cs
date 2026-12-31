using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ClaudeGuard
{
    internal sealed class TrayMenuRenderer : ToolStripRenderer
    {
        static readonly Color Background = Color.FromArgb(41, 41, 41);
        static readonly Color Primary = Color.FromArgb(242, 242, 242);
        static readonly Color Secondary = Color.FromArgb(175, 175, 175);
        readonly ToolStripItem header;
        readonly float scale;

        int Px(int units) { return (int)Math.Round(units * scale); }

        internal TrayMenuRenderer(ToolStripDropDownMenu menu, ToolStripItem status)
        {
            header = status;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            bool main = menu is ContextMenuStrip;
            menu.ShowImageMargin = menu.ShowCheckMargin = false;
            menu.Renderer = this;
            menu.DropShadowEnabled = false;
            new MenuShadow(menu, Px(14), Px(8));
            menu.BackColor = Background;
            menu.ForeColor = Primary;
            var font = new Font("Segoe UI", (float)Math.Floor(13f * scale), FontStyle.Regular, GraphicsUnit.Pixel);
            menu.Font = font;
            menu.Disposed += delegate { font.Dispose(); };
            menu.Padding = new Padding(1, Px(10), 1, Px(10));
            menu.MinimumSize = new Size(Px(main ? 284 : 196), 0);
            foreach (ToolStripItem item in menu.Items)
            {
                item.AutoSize = false;
                item.Size = new Size(menu.MinimumSize.Width - 2, Px(item is ToolStripSeparator ? 17 : 28));
                item.Padding = Padding.Empty;
                item.Margin = new Padding(0, item == menu.Items[0] ? Px(8) : 0,
                    0, item == menu.Items[menu.Items.Count - 1] ? Px(8) : 0);
            }
            menu.SizeChanged += delegate { Clip(menu); };
            menu.Opening += delegate { Clip(menu); };
        }

        internal static GraphicsPath Rounded(Rectangle rect, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            var path = new GraphicsPath();
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        void Clip(ToolStrip menu)
        {
            if (menu.Width < 3 || menu.Height < 3) return;
            using (var shape = Rounded(menu.ClientRectangle, Px(8))) menu.Region = new Region(shape);
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Background);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var bounds = e.ToolStrip.ClientRectangle;
            bounds.Width--; bounds.Height--;
            if (bounds.Width < 2 || bounds.Height < 2) return;
            using (var shape = Rounded(bounds, Px(8)))
            using (var pen = new Pen(Color.FromArgb(56, 56, 56))) e.Graphics.DrawPath(pen, shape);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var box = new Rectangle(0, 0, e.ToolStrip.ClientSize.Width, e.Item.Height);
            box.Inflate(-Px(7), 0);
            if (box.Width < 1 || box.Height < 1) return;
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = Rounded(box, Px(6)))
            using (var fill = new SolidBrush(e.Item.Pressed ? Color.FromArgb(55,55,55) : Color.FromArgb(62,62,62)))
                e.Graphics.FillPath(fill, shape);
            e.Graphics.Restore(state);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var rect = new Rectangle(Px(20), 0, e.ToolStrip.ClientSize.Width - Px(40), e.Item.Height);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            if (e.Item == header)
            {
                TextRenderer.DrawText(e.Graphics, "ClaudeGuard", e.TextFont, rect, Secondary, flags);
                Color color = e.Text == "防护异常" ? Color.FromArgb(255, 161, 146) : Secondary;
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, rect, color, flags | TextFormatFlags.Right);
                return;
            }
            string state = e.Item.Tag as string;
            if (!String.IsNullOrEmpty(state))
                TextRenderer.DrawText(e.Graphics, state, e.TextFont, rect, Secondary, flags | TextFormatFlags.Right);
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, rect, e.Item.Enabled ? Primary : Secondary, flags);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            int x = e.Item.Owner.ClientSize.Width - Px(22), y = e.Item.Height / 2;
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Secondary, 1.5f * scale))
                e.Graphics.DrawLines(pen, new[] { new Point(x-Px(4), y-Px(4)), new Point(x,y), new Point(x-Px(4),y+Px(4)) });
            e.Graphics.Restore(state);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(Color.FromArgb(80,80,80)))
                e.Graphics.DrawLine(pen, 0, y, e.ToolStrip.Width, y);
        }
    }
}
