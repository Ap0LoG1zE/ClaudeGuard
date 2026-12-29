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
        private readonly GuardEngine engine;
        private readonly NotifyIcon icon;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem statusItem;
        private readonly System.Windows.Forms.Timer uiTimer;
        private readonly SynchronizationContext ui;
        private readonly Icon iconGreen, iconRed, iconGray;
        private volatile bool quitting = false;
        private string lastKey = "";
        private bool hadFirst = false;
        private bool readyNotified = false;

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
            if (transparent != null) ui.Post(delegate { if (!quitting) transparent.Start(); },null);
        }

        public TrayContext(GuardConfig config, bool proxyMode, EventWaitHandle show)
        {
            cfg = config;
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            showWindow = show;
            if (!proxyMode) SanitizerRunner.EnsureDirs();
            iconGreen = MakeIcon(Color.FromArgb(34, 197, 94));
            iconRed = MakeIcon(Color.FromArgb(239, 68, 68));
            iconGray = MakeIcon(Color.FromArgb(148, 163, 184));
            menu = new ContextMenuStrip();
            statusItem = new ToolStripMenuItem("正在启动 ClaudeGuard...");
            statusItem.Enabled = false;
            menu.Items.Add(statusItem);
            if (!proxyMode) menu.Items.Add(new ToolStripSeparator());
            if (proxyMode) transparent = new TransparentTray(menu, ProxyStatus, ui);
            else
            {
                AddItem("立即检测出口与 TUN", delegate { engine.Wake(); });
                AddItem("查看详细状态", delegate { ShowDetails(); });
            }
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
            AddItem(proxyMode ? "退出 ClaudeGuard" : "退出 ClaudeGuard（保留直连封锁）", delegate { ExitGuard(true); });
            if (!SystemInformation.HighContrast)
            {
                new TrayMenuRenderer(menu, proxyMode ? statusItem : null);
                new TrayMenuRenderer((ToolStripDropDownMenu)tools.DropDown, null);
            }
            icon = new NotifyIcon();
            icon.Icon = iconGray;
            icon.Text = "ClaudeGuard 正在启动";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            if (proxyMode) ProxyStatus("正在启动后台防护…", false);
            else
            {
                icon.DoubleClick += delegate { ShowDetails(); };
                engine = new GuardEngine(cfg);
                engine.Start();
                Thread inbox = new Thread(delegate() { SanitizerRunner.InboxLoop(cfg, delegate { return quitting; }); });
                inbox.IsBackground = true;
                inbox.Name = "ClaudeGuard inbox";
                inbox.Start();
            }
            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 400;
            uiTimer.Tick += delegate {
                if (proxyMode && !quitting)
                {
                    if (launchClaude != null && launchClaude.WaitOne(0)) transparent.QueueShortcut(false);
                    if (launchCodex != null && launchCodex.WaitOne(0)) transparent.QueueShortcut(true);
                }
                if (showWindow.WaitOne(0))
                {
                    if (proxyMode) transparent.Start();
                    else ShowDetails();
                }
                if (!proxyMode) RefreshUi();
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

        private void ShowDetails()
        {
            GuardHealth h = engine.Last;
            string state;
            if (h.checkedAt.Length == 0) state = "正在检测";
            else if (h.egressPending) state = "正在验证出口";
            else if (engine.Blocked && h.healthy) state = "阻断规则清理未完成，临时规则仍生效";
            else if (engine.Blocked) state = "代理/TUN/出口异常，已阻断并暂停受保护程序";
            else if (h.healthy) state = h.warnings.Count > 0 ? "已防护（出口未验证）" : "已防护";
            else state = h.admin ? "异常，见日志" : "异常，未提升权限，阻断未生效";
            string fp = "不可用";
            if (h.fingerprint != null && h.fingerprint.available)
            {
                fp = h.fingerprint.total + "/100 (" + h.fingerprint.band + ")";
                if (h.fingerprint.hits.Count > 0) fp += " · " + string.Join("; ", h.fingerprint.hits.ToArray());
            }
            string msg = "状态: " + state +
                "\r\n管理员权限: " + h.admin +
                "\r\nTUN: " + h.tunDetail +
                "\r\n代理出口: " + h.proxy.ip + " / " + h.proxy.country + " / " + h.proxy.region +
                "\r\n直连采样(经 TUN): " + h.direct.ip + " / " + h.direct.country + " / " + h.direct.region +
                "\r\n系统时区: " + h.timezone + " (期望 " + h.timezoneExpected + ")" +
                "\r\n全局 IPv6: " + (h.globalIPv6.Count == 0 ? "无" : string.Join(",", h.globalIPv6.ToArray())) +
                "\r\n原因: " + (h.reasons.Count == 0 ? "无" : string.Join("; ", h.reasons.ToArray())) +
                "\r\n警告: " + (h.warnings.Count == 0 ? "无" : string.Join("; ", h.warnings.ToArray())) +
                "\r\nFuckClaude 指纹(静态复刻): " + fp +
                "\r\n直连封锁: " + (engine.DirectLockApplied ? "已启用（Claude 仅可走本地代理）" : "未启用/失败，见日志") +
                "\r\n安全上传区: " + SanitizerRunner.Cleaned +
                "\r\n日志: " + GuardPaths.LogFile;
            MessageBox.Show(msg, "ClaudeGuard 状态", MessageBoxButtons.OK, MessageBoxIcon.Information);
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

        private void RefreshUi()
        {
            GuardHealth h = engine.Last;
            string key;
            string text;
            Icon use;
            if (h.checkedAt.Length == 0) { key = "starting"; text = "ClaudeGuard: 正在检测"; use = iconGray; }
            else if (h.egressPending) { key = "checking"; text = "ClaudeGuard: 正在验证出口"; use = iconGray; }
            else if (engine.Blocked) { key = "blocked"; text = h.healthy ? "ClaudeGuard: 临时阻断规则清理失败 · 仍在限制出站" : "ClaudeGuard: 已阻断并暂停受保护程序 · " + (h.reasons.Count > 0 ? h.reasons[0] : "unhealthy"); use = iconRed; }
            else if (h.healthy && engine.Running) { key = "protected"; text = "ClaudeGuard: 已防护 · 可打开 Claude" + (h.warnings.Count > 0 ? " · 出口未验证" : " · " + h.proxy.country + "/" + h.proxy.region); use = iconGreen; }
            else if (!h.admin) { key = "unarmed"; text = "ClaudeGuard: 未受保护 · 需要管理员"; use = iconGray; }
            else { key = "unhealthy"; text = "ClaudeGuard: 未受保护 · 检查异常，见日志"; use = iconGray; }
            icon.Icon = use;
            icon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
            statusItem.Text = text.Length > 70 ? text.Substring(0, 70) : text;
            if (key != lastKey)
            {
                if (key == "protected" && !readyNotified)
                {
                    readyNotified = true;
                    if (h.warnings.Count > 0)
                        icon.ShowBalloonTip(5000, "ClaudeGuard 出口未验证", "本地检查通过，但出口验证暂无结果。请先确认网络出口，再打开 Claude Desktop。", ToolTipIcon.Warning);
                    else
                        icon.ShowBalloonTip(5000, "ClaudeGuard 环境正常", "环境检查通过，现在可以打开 Claude Desktop。", ToolTipIcon.Info);
                }
                else if (hadFirst)
                {
                    if (key == "blocked") icon.ShowBalloonTip(5000, "ClaudeGuard 已阻断 Claude 出站", "代理、TUN 或出口检查未通过，受保护的 Edge / Claude 程序已暂停。\r\n" + (h.reasons.Count > 0 ? h.reasons[0] : ""), ToolTipIcon.Warning);
                    else if (key == "protected") icon.ShowBalloonTip(3000, "ClaudeGuard 已恢复防护", h.warnings.Count > 0 ? "本地检查通过；出口验证暂无结果。受保护程序已恢复运行。" : "代理出口验证通过，已恢复防护，受保护程序已恢复运行。", ToolTipIcon.Info);
                    else if (key == "unarmed") icon.ShowBalloonTip(5000, "ClaudeGuard 未提升权限", "当前只能监测，无法写入防火墙阻断规则。", ToolTipIcon.Warning);
                }
                hadFirst = true;
                lastKey = key;
            }
        }

        private void ExitGuard(bool ask)
        {
            if (transparent == null && ask && MessageBox.Show("退出会停止代理健康监测并移除临时阻断规则。\r\n常驻直连封锁（ClaudeGuard-Lock-*）仍保留，Claude Desktop 仍只能经本地代理联网。\r\n如需一并解除，可在退出后运行 ClaudeGuard.exe --unlock-direct-lock。\r\n确定退出？", "ClaudeGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            quitting = true;
            uiTimer.Stop();
            if (transparent != null) transparent.Dispose();
            if (engine != null) engine.Stop(true);
            icon.Visible = false;
            icon.Dispose();
            ExitThread();
        }
    }
}
