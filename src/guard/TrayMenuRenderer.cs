using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ClaudeGuard
{
    internal sealed class TrayMenuRenderer : ToolStripRenderer
    {
        static readonly Color Surface = Color.FromArgb(41, 41, 41);
        static readonly Color Text = Color.FromArgb(241, 241, 241);
        readonly float scale;
        int Px(int value) { return (int)Math.Round(value * scale); }

        internal TrayMenuRenderer(ContextMenuStrip menu)
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            menu.ShowCheckMargin = menu.ShowImageMargin = false;
            menu.BackColor = Surface;
            menu.ForeColor = Text;
            menu.Renderer = this;
            var font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
            menu.Font = font;
            menu.Disposed += delegate { font.Dispose(); };
            menu.Padding = new Padding(1, Px(9), 1, Px(9));
            foreach (ToolStripItem item in menu.Items)
            {
                if (item is ToolStripSeparator)
                {
                    item.Margin = new Padding(0, Px(4), 0, Px(4));
                    continue;
                }
                item.Padding = new Padding(Px(18), Px(7), Px(18), Px(7));
            }
            menu.SizeChanged += delegate { Shape(menu); };
            menu.Opened += delegate { Shape(menu); };
        }

        static GraphicsPath Round(Rectangle rect, int radius)
        {
            int d = Math.Min(2 * radius, Math.Min(rect.Width, rect.Height));
            var path = new GraphicsPath();
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        void Shape(ContextMenuStrip menu)
        {
            if (menu.Width <= 2 || menu.Height <= 2) return;
            using (var path = Round(menu.ClientRectangle, Px(10)))
                menu.Region = new Region(path);
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Surface);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var box = e.ToolStrip.ClientRectangle;
            box.Width--; box.Height--;
            if (box.Width <= 0 || box.Height <= 0) return;
            using (var path = Round(box, Px(10)))
            using (var pen = new Pen(Color.FromArgb(57, 57, 57)))
                e.Graphics.DrawPath(pen, path);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !e.Item.Selected) return;
            var box = new Rectangle(0, 0, e.ToolStrip.ClientSize.Width, e.Item.Height);
            box.Inflate(-Px(6), -1);
            if (box.Width <= 0 || box.Height <= 0) return;
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(box, Px(6)))
            using (var brush = new SolidBrush(e.Item.Pressed ? Color.FromArgb(54,54,54) : Color.FromArgb(65,65,65)))
                e.Graphics.FillPath(brush, path);
            e.Graphics.Restore(state);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            int inset = Px(22);
            var box = new Rectangle(inset, 0, Math.Max(1, e.ToolStrip.ClientSize.Width - 2 * inset), e.Item.Height);
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, box,
                e.Item.Enabled ? Text : Color.FromArgb(169, 169, 169),
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(Color.FromArgb(82, 82, 82)))
                e.Graphics.DrawLine(pen, 0, y, e.Item.Width, y);
        }
    }
}
