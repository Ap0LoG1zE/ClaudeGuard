using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ClaudeGuard
{
    public class TrayContext : ApplicationContext
    {
        private readonly GuardConfig cfg;
        private readonly NotifyIcon icon;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem statusItem;
        private readonly System.Windows.Forms.Timer uiTimer;
        private readonly SynchronizationContext ui;
        private readonly Icon iconGreen, iconRed, iconGray;
        private volatile bool quitting = false;
        private bool proxyReadyNotified = false;
        private readonly TransparentTray transparent;
        private readonly EventWaitHandle showWindow;

        private void ProxyStatus(string text, bool error)
        {
            if (quitting) return;
            if (text.StartsWith("Codex 启动失败。"))
            {
                icon.ShowBalloonTip(10000, "ClaudeGuard · Codex", text, ToolTipIcon.Warning);
                return;
            }
            if (TransparentSession.IsPrompt(text))
            {
                proxyReadyNotified = true;
                icon.ShowBalloonTip(10000, "ClaudeGuard · 切换专用代理", text, ToolTipIcon.Warning);
                return;
            }
            if (text == TransparentSession.Paused)
            {
                icon.ShowBalloonTip(10000, "ClaudeGuard · 客户端已暂停", text, ToolTipIcon.Warning);
                return;
            }
            statusItem.ToolTipText = text;
            statusItem.AccessibleDescription = text;
            statusItem.Text = error ? "防护异常" : text == TransparentSession.Ready ? "防护已就绪" :
                text == TransparentSession.Running ? "防护中" : text == TransparentSession.Waiting ? "等待退出" :
                text == TransparentSession.Unknown ? "未确认" : "正在检查…";
            icon.Text = "ClaudeGuard · " + (text.Length > 44 ? text.Substring(0, 44) + "…" : text);
            bool ready = !error && text == TransparentSession.Ready;
            bool running = !error && text == TransparentSession.Running;
            icon.Icon = error ? iconRed : (ready || running ? iconGreen : iconGray);
            if (error) proxyReadyNotified = false;

            if ((ready || running) && !proxyReadyNotified)
            {
                proxyReadyNotified = true;
                string message = transparent.ReadyMessage();
                if (message != null) icon.ShowBalloonTip(5000, "ClaudeGuard 环境正常", message, ToolTipIcon.Info);
            }
        }

        EventWaitHandle launchClaude, launchCodex;
        internal void SetLaunchEvents(EventWaitHandle claude, EventWaitHandle codex)
        {
            launchClaude = claude;
            launchCodex = codex;
        }

        internal void QueueStartup()
        {
            ui.Post(delegate { if (!quitting) transparent.Start(); },null);
        }

        public TrayContext(GuardConfig config, EventWaitHandle show)
        {
            cfg = config;
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            showWindow = show;
            iconGreen = MakeIcon(Color.FromArgb(34, 197, 94));
            iconRed = MakeIcon(Color.FromArgb(239, 68, 68));
            iconGray = MakeIcon(Color.FromArgb(148, 163, 184));
            menu = new ContextMenuStrip();
            statusItem = new ToolStripMenuItem("正在启动 ClaudeGuard...");
            statusItem.Enabled = false;
            menu.Items.Add(statusItem);
            transparent = new TransparentTray(menu, ProxyStatus, ui);
            menu.Items.Add(new ToolStripSeparator());
            var tools = new ToolStripMenuItem("上传工具");
            menu.Items.Add(tools);
            tools.DropDownItems.Add("清理文件…", null, delegate { ChooseFiles(); });
            tools.DropDownItems.Add("清理文件夹…", null, delegate { ChooseFolder(); });
            tools.DropDownItems.Add(new ToolStripSeparator());
            tools.DropDownItems.Add("打开安全上传区", null, delegate { OpenFolder(SanitizerRunner.Cleaned); });
            tools.DropDownItems.Add("打开收件箱", null, delegate { OpenFolder(SanitizerRunner.Inbox); });
            tools.DropDownItems.Add("打开隔离区", null, delegate { OpenFolder(SanitizerRunner.Quarantine); });
            AddItem("运行日志", delegate { OpenLog(); });
            menu.Items.Add(new ToolStripSeparator());
            AddItem("退出 ClaudeGuard", delegate { ExitGuard(); });
            if (!SystemInformation.HighContrast)
            {
                new TrayMenuRenderer(menu, statusItem);
                new TrayMenuRenderer((ToolStripDropDownMenu)tools.DropDown, null);
            }
            icon = new NotifyIcon();
            icon.Icon = iconGray;
            icon.Text = "ClaudeGuard 正在启动";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            ProxyStatus("正在启动后台防护…", false);
            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 400;
            uiTimer.Tick += delegate {
                if (!quitting)
                {
                    if (launchClaude != null && launchClaude.WaitOne(0)) transparent.QueueShortcut(false);
                    if (launchCodex != null && launchCodex.WaitOne(0)) transparent.QueueShortcut(true);
                }
                if (!quitting && showWindow.WaitOne(0)) transparent.Start();
            };
            uiTimer.Start();
        }

        private static Icon LoadTrayGlyph()
        {
            string preferred = "ClaudeGuard.Resources.claude-tray-dark.ico";
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
                int light = (v is int) ? (int)v : 0;
                if (light != 0) preferred = "ClaudeGuard.Resources.claude-tray-light.ico";
            }
            catch { }
            string[] names = preferred.IndexOf("-light.ico") >= 0
                ? new string[] { preferred, "ClaudeGuard.Resources.claude-tray-dark.ico" }
                : new string[] { preferred, "ClaudeGuard.Resources.claude-tray-light.ico" };
            foreach (string name in names)
            {
                try
                {
                    using (Stream s = typeof(TrayContext).Assembly.GetManifestResourceStream(name))
                    {
                        if (s != null) return new Icon(s, 32, 32);
                    }
                }
                catch { }
            }
            return null;
        }

        private Icon MakeIcon(Color color)
        {
            try
            {
                Icon appIcon = LoadTrayGlyph();
                if (appIcon == null) appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null)
                {
                    using (appIcon)
                    using (Bitmap src = appIcon.ToBitmap())
                    using (Bitmap iconBmp = new Bitmap(32, 32))
                    {
                        using (Graphics g = Graphics.FromImage(iconBmp))
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.Clear(Color.Transparent);
                            g.DrawImage(src, 0, 0, 32, 32);
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.FillEllipse(Brushes.Transparent, 18.5f, 18.5f, 13.5f, 13.5f);
                            g.CompositingMode = CompositingMode.SourceOver;
                            RectangleF dot = new RectangleF(20f, 20f, 10f, 10f);
                            using (LinearGradientBrush b = new LinearGradientBrush(dot, Lighten(color, 0.38), Darken(color, 0.18), 55f))
                                g.FillEllipse(b, dot);
                            using (SolidBrush hl = new SolidBrush(Color.FromArgb(95, 255, 255, 255)))
                                g.FillEllipse(hl, 22.2f, 21.3f, 4.1f, 2.6f);
                            using (Pen p = new Pen(Color.FromArgb(45, 0, 0, 0), 1f))
                                g.DrawEllipse(p, dot);
                        }
                        return Icon.FromHandle(iconBmp.GetHicon());
                    }
                }
            }
            catch { }
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(color)) g.FillEllipse(b, 3, 3, 26, 26);
                using (Pen p = new Pen(Color.FromArgb(35, 35, 35), 2f)) g.DrawEllipse(p, 3, 3, 26, 26);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private static Color Lighten(Color c, double f)
        {
            return Color.FromArgb(c.A,
                (int)(c.R + (255 - c.R) * f),
                (int)(c.G + (255 - c.G) * f),
                (int)(c.B + (255 - c.B) * f));
        }

        private static Color Darken(Color c, double f)
        {
            return Color.FromArgb(c.A, (int)(c.R * (1 - f)), (int)(c.G * (1 - f)), (int)(c.B * (1 - f)));
        }

        private void AddItem(string text, EventHandler handler)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.Click += handler;
            menu.Items.Add(item);
        }

        private void OpenFolder(string path)
        {
            Directory.CreateDirectory(path);
            try { System.Diagnostics.Process.Start("explorer.exe", SanitizerRunner.Quote(path)); } catch (Exception ex) { GuardLog.Write("open folder: " + ex.Message); }
        }

        private void OpenLog()
        {
            try
            {
                if (File.Exists(GuardPaths.LogFile)) System.Diagnostics.Process.Start("explorer.exe", "/select," + SanitizerRunner.Quote(GuardPaths.LogFile));
                else OpenFolder(Path.GetDirectoryName(GuardPaths.LogFile));
            }
            catch { OpenFolder(GuardPaths.AppData); }
        }

        private void ChooseFiles()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要清理元数据后上传给 Claude 的文件";
                dlg.Multiselect = true;
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog() != DialogResult.OK) return;
                string[] files = dlg.FileNames;
                Thread t = new Thread(delegate()
                {
                    string msg;
                    try { msg = SanitizerRunner.RunManual(cfg, files); }
                    catch (Exception ex) { msg = "清理失败: " + ex.Message; }
                    ui.Post(delegate { MessageBox.Show(msg, "ClaudeGuard 元数据清理", MessageBoxButtons.OK, MessageBoxIcon.Information); OpenFolder(SanitizerRunner.Cleaned); }, null);
                });
                t.IsBackground = true;
                t.Start();
            }
        }

        private void ChooseFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择要清理元数据后上传给 Claude 的文件夹";
                dlg.ShowNewFolderButton = false;
                if (dlg.ShowDialog() != DialogResult.OK) return;
                string folder = dlg.SelectedPath;
                Thread t = new Thread(delegate()
                {
                    string msg;
                    try { msg = SanitizerRunner.RunManual(cfg, new string[] { folder }); }
                    catch (Exception ex) { msg = "清理失败: " + ex.Message; }
                    ui.Post(delegate { MessageBox.Show(msg, "ClaudeGuard 元数据清理", MessageBoxButtons.OK, MessageBoxIcon.Information); OpenFolder(SanitizerRunner.Cleaned); }, null);
                });
                t.IsBackground = true;
                t.Start();
            }
        }

        private void ExitGuard()
        {
            quitting = true;
            uiTimer.Stop();
            transparent.Dispose();
            icon.Visible = false;
            icon.Dispose();
            ExitThread();
        }
    }
}
