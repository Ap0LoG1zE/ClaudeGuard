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

        public TrayContext(GuardConfig config)
        {
            cfg = config;
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            SanitizerRunner.EnsureDirs();
            iconGreen = MakeIcon(Color.FromArgb(34, 197, 94));
            iconRed = MakeIcon(Color.FromArgb(239, 68, 68));
            iconGray = MakeIcon(Color.FromArgb(148, 163, 184));
            menu = new ContextMenuStrip();
            statusItem = new ToolStripMenuItem("正在启动 ClaudeGuard...");
            statusItem.Enabled = false;
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            AddItem("立即检测出口与 TUN", delegate { engine.Wake(); });
            AddItem("查看详细状态", delegate { ShowDetails(); });
            menu.Items.Add(new ToolStripSeparator());
            AddItem("清理文件后用于上传...", delegate { ChooseFiles(); });
            AddItem("打开安全上传区（cleaned）", delegate { OpenFolder(SanitizerRunner.Cleaned); });
            AddItem("打开收件箱（拖入自动清理）", delegate { OpenFolder(SanitizerRunner.Inbox); });
            AddItem("打开隔离区（未安全清理）", delegate { OpenFolder(SanitizerRunner.Quarantine); });
            menu.Items.Add(new ToolStripSeparator());
            AddItem("打开运行日志", delegate { OpenLog(); });
            AddItem("解除拦截并退出", delegate { ExitGuard(true); });
            icon = new NotifyIcon();
            icon.Icon = iconGray;
            icon.Text = "ClaudeGuard 正在启动";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            icon.DoubleClick += delegate { ShowDetails(); };
            engine = new GuardEngine(cfg);
            engine.Start();
            Thread inbox = new Thread(delegate() { SanitizerRunner.InboxLoop(cfg, delegate { return quitting; }); });
            inbox.IsBackground = true;
            inbox.Name = "ClaudeGuard inbox";
            inbox.Start();
            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 400;
            uiTimer.Tick += delegate { RefreshUi(); };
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
                            g.Clear(Color.Transparent);
                            g.DrawImage(src, 0, 0, 32, 32);
                            using (SolidBrush b = new SolidBrush(color)) g.FillEllipse(b, 20, 20, 12, 12);
                            using (Pen p = new Pen(Color.White, 1.5f)) g.DrawEllipse(p, 20, 20, 12, 12);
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
            string state = h.checkedAt.Length == 0 ? "正在检测" : (h.healthy ? (h.warnings.Count > 0 ? "已防护（出口未验证）" : "已防护") : (engine.Blocked ? "代理/TUN 异常，已阻断 Claude 出站" : "异常，未提升权限，阻断未生效"));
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

        private void RefreshUi()
        {
            GuardHealth h = engine.Last;
            string key;
            string text;
            Icon use;
            if (h.checkedAt.Length == 0) { key = "starting"; text = "ClaudeGuard: 正在检测"; use = iconGray; }
            else if (h.healthy && engine.Running) { key = "protected"; text = "ClaudeGuard: 已防护 · 可打开 Claude" + (h.warnings.Count > 0 ? " · 出口未验证" : " · " + h.proxy.country + "/" + h.proxy.region); use = iconGreen; }
            else if (engine.Blocked) { key = "blocked"; text = "ClaudeGuard: 已阻断 Claude 出站 · " + (h.reasons.Count > 0 ? h.reasons[0] : "unhealthy"); use = iconRed; }
            else { key = "unarmed"; text = "ClaudeGuard: 未受保护 · 需要管理员"; use = iconGray; }
            icon.Icon = use;
            icon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
            statusItem.Text = text.Length > 70 ? text.Substring(0, 70) : text;
            if (key != lastKey)
            {
                if (key == "protected" && !readyNotified)
                {
                    readyNotified = true;
                    icon.ShowBalloonTip(5000, "ClaudeGuard 环境正常", "环境检查通过，现在可以打开 Claude Desktop。不会自动启动。", ToolTipIcon.Info);
                }
                else if (hadFirst)
                {
                    if (key == "blocked") icon.ShowBalloonTip(5000, "ClaudeGuard 已阻断 Claude 出站", "代理或 TUN 健康检查失败，Edge / Claude 相关程序已临时禁止出网。\r\n" + (h.reasons.Count > 0 ? h.reasons[0] : ""), ToolTipIcon.Warning);
                    else if (key == "protected") icon.ShowBalloonTip(3000, "ClaudeGuard 已恢复防护", h.warnings.Count > 0 ? "本地检查通过；出口验证暂无结果。" : "代理出口验证通过，已解除临时阻断。", ToolTipIcon.Info);
                    else if (key == "unarmed") icon.ShowBalloonTip(5000, "ClaudeGuard 未提升权限", "当前只能监测，无法写入防火墙阻断规则。", ToolTipIcon.Warning);
                }
                hadFirst = true;
                lastKey = key;
            }
        }

        private void ExitGuard(bool ask)
        {
            if (ask && MessageBox.Show("退出会解除 ClaudeGuard 当前设置的防火墙阻断规则，并停止代理健康监测。\r\n确定退出？", "ClaudeGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            quitting = true;
            uiTimer.Stop();
            engine.Stop(true);
            icon.Visible = false;
            icon.Dispose();
            ExitThread();
        }
    }
}
