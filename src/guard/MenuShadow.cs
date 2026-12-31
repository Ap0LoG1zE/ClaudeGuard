using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ClaudeGuard
{
    // A click-through layered popup immediately behind the menu keeps its hit area unchanged.
    internal sealed class MenuShadow : NativeWindow
    {
        readonly ToolStripDropDownMenu menu;
        readonly int spread, radius;
        Size rendered;
        const int Layered = 0x80000, Transparent = 0x20, NoActivate = 0x08000000,
            ToolWindow = 0x80, Topmost = 8;
        internal MenuShadow(ToolStripDropDownMenu owner, int spread, int radius)
        {
            menu = owner;
            this.spread = spread;
            this.radius = radius;
            menu.Opened += delegate { Update(); };
            menu.LocationChanged += delegate { if (Handle != IntPtr.Zero) Update(); };
            menu.SizeChanged += delegate { if (Handle != IntPtr.Zero) Update(); };
            menu.VisibleChanged += delegate { if (!menu.Visible) Release(); };
            menu.HandleDestroyed += delegate { Release(); };
            menu.Disposed += delegate { Release(); };
        }

        void Release()
        {
            if (Handle != IntPtr.Zero) DestroyHandle();
            rendered = Size.Empty;
        }

        internal static Bitmap Draw(Size size, int pad, int corner)
        {
            var bitmap = new Bitmap(size.Width + 2 * pad, size.Height + 2 * pad, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                // Popup animations can reorder topmost windows. Keep the entire menu face transparent.
                using (var face = TrayMenuRenderer.Rounded(new Rectangle(pad, pad, size.Width, size.Height), corner))
                    g.SetClip(face, CombineMode.Exclude);
                for (int i = pad; i > 0; i--)
                {
                    var box = new Rectangle(pad-i, pad-i, size.Width+2*i, size.Height+2*i);
                    double t = (i - 0.5) / pad;
                    int alpha = (int)Math.Round(450.0 / pad * (1-t) * (1-t));
                    using (var brush = new SolidBrush(Color.FromArgb(Math.Min(alpha,255), Color.Black)))
                    using (var path = TrayMenuRenderer.Rounded(box, corner+i))
                        g.FillPath(brush, path);
                }
            }
            return bitmap;
        }

        void Update()
        {
            if (!menu.Visible || !menu.IsHandleCreated || menu.Width < 2 || menu.Height < 2) return;
            try
            {
                if (Handle == IntPtr.Zero)
                    CreateHandle(new CreateParams { Style = unchecked((int)0x80000000),
                        ExStyle = Layered | Transparent | NoActivate | ToolWindow | Topmost });
                Point pos = new Point(menu.Left-spread, menu.Top-spread);
                if (rendered != menu.Size)
                {
                    using (var bitmap = Draw(menu.Size, spread, radius))
                        if (!Upload(bitmap, pos)) { Release(); return; }
                    rendered = menu.Size;
                }
                // Activating the shadow dismisses the real NotifyIcon menu immediately.
                const uint SWP_NOSIZE = 0x01, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
                if (!SetWindowPos(Handle, menu.Handle, pos.X, pos.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW)) Release();
            }
            catch (System.ComponentModel.Win32Exception) { Release(); }
        }

        bool Upload(Bitmap bitmap, Point pos)
        {
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            IntPtr image = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                image = bitmap.GetHbitmap(Color.FromArgb(0));
                previous = SelectObject(dc, image);
                if (previous == IntPtr.Zero) return false;
                Size size = bitmap.Size;
                Point origin = Point.Empty;
                uint blend = 0x01ff0000; // AC_SRC_OVER, full opacity, per-pixel alpha
                return UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref size, dc, ref origin, 0, ref blend, 2);
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(dc, previous);
                if (image != IntPtr.Zero) DeleteObject(image);
                DeleteDC(dc);
            }
        }

        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr target,
            ref Point pos, ref Size size, IntPtr source, ref Point origin, uint key, ref uint blend, uint flags);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr image);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr image);
    }
}
