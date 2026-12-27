using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ClaudeGuard
{
    internal sealed class TransparentWindow : Form
    {
        readonly TransparentEditor editor = new TransparentEditor();
        readonly Label status = new Label();
        readonly Button stop;
        readonly FlowLayoutPanel actions;
        readonly Action<string,bool> tray;
        readonly string settings = Path.Combine(TransparentDesktop.Root, "settings.json");
        CancellationTokenSource cancellation;
        string original;
        bool unreadable;
        internal bool Busy { get { return cancellation != null; } }
        internal bool Running { get; private set; }
        internal bool ClosingTray;

        static string FindDesktop()
        {
            const string repo = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            using (var packages = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(repo))
            {
                if (packages != null)
                    foreach (string name in packages.GetSubKeyNames())
                    {
                        if (!name.StartsWith("Claude_",StringComparison.OrdinalIgnoreCase) ||
                            !name.EndsWith("__pzs8sxrjxfjjc",StringComparison.OrdinalIgnoreCase)) continue;
                        using (var package = packages.OpenSubKey(name))
                        {
                            string dir = package == null ? null : package.GetValue("PackageRootFolder") as string;
                            if (String.IsNullOrEmpty(dir)) continue;
                            string file = Path.Combine(dir,"app","Claude.exe");
                            if (File.Exists(file)) return file;
                        }
                    }
            }
            string classic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs","Claude","Claude.exe");
            return File.Exists(classic) ? classic : null;
        }

        internal TransparentWindow(Action<string,bool> update)
        {
            tray = update;
            Text = "ClaudeGuard  ·  Desktop 透明代理";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(246,247,249);
            ClientSize = new Size(810,620);
            MinimumSize = new Size(740,540);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(18,12,18,12) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach (int n in new[] {38,32,0,54,48})
                body.RowStyles.Add(n == 0 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.Absolute,n));
            var title = new Label { Text = "Claude Desktop   /   透明代理", Font = new Font(Font.FontFamily,14,FontStyle.Bold),
                Dock = DockStyle.Fill, ForeColor = Color.FromArgb(24,38,56), TextAlign = ContentAlignment.MiddleLeft };
            body.Controls.Add(title,0,0);
            body.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "实验功能   ·   需独立 Mihomo 和 ProxiFyre 服务。请使用测试账户。节点凭据以明文保存在当前用户目录。",
                ForeColor = Color.FromArgb(104,77,36) },0,1);
            editor.DetectExitRequested += delegate { Act("detect"); };
            editor.Dock = DockStyle.Fill;
            editor.BackColor = Color.White;
            body.Controls.Add(editor,0,2);
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            body.Controls.Add(status,0,3);
            var bottom = new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=2, RowCount=1, Margin=Padding.Empty };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,94));
            actions = new FlowLayoutPanel { Dock=DockStyle.Fill, WrapContents=false, Margin=Padding.Empty, AutoScroll=true };
            actions.Controls.Add(Make("保存配置", delegate { Act("save"); }));
            actions.Controls.Add(Make("生成规则", delegate { Act("prepare"); }));
            actions.Controls.Add(Make("配置目录", delegate {
                try { Directory.CreateDirectory(TransparentDesktop.Root); Process.Start("explorer.exe", "\"" + TransparentDesktop.Root + "\""); }
                catch { Report("无法打开配置目录。", true); }
            }));
            actions.Controls.Add(Make("联网检查", delegate { Act("check"); }));
            var launch = Make("启动 Desktop", delegate { Act("start"); });
            launch.Width = 136;
            launch.BackColor = Color.FromArgb(30,86,157);
            launch.ForeColor = Color.White;
            actions.Controls.Add(launch);
            stop = Make("停止", delegate { RequestStop(); });
            stop.Enabled = false;
            bottom.Controls.Add(actions,0,0);
            bottom.Controls.Add(stop,1,0);
            body.Controls.Add(bottom,0,4);
            Controls.Add(body);
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (!ClosingTray && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.TaskManagerClosing)) { e.Cancel = true; Hide(); }
            };
            try
            {
                if (File.Exists(settings))
                {
                    original = TransparentDesktop.Read(settings);
                    editor.LoadJson(original);
                }
                string detected = null;
                try { detected = FindDesktop(); } catch { }
                var data = StrictJson.Parse(original ?? editor.ToJson()) as System.Collections.Generic.Dictionary<string,object>;
                var localCore = Path.Combine(TransparentDesktop.Root, "Mihomo-B", "mihomo.exe");
                bool changed = false;
                if (detected != null && data.ContainsKey("desktop") && !File.Exists(data["desktop"] as string))
                {
                    data["desktop"] = detected;
                    changed = true;
                }
                if (File.Exists(localCore) && data.ContainsKey("core") && !File.Exists(data["core"] as string))
                {
                    data["core"] = localCore;
                    changed = true;
                }
                if (changed)
                {
                    editor.LoadJson(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(data));
                    Report("已自动补全本机程序路径。请核对后保存。首次使用需生成规则并加载专用服务。",false);
                    return;
                }
                Report("填写配置后生成规则，将 app-config.json 加载到专用服务，再执行联网检查。关闭窗口会保留托盘。", false);
            }
            catch
            {
                unreadable = true;
                Report("无法读取已有配置。请从配置目录备份并修复 settings.json，再重启程序。不会覆盖原文件。", true);
            }
        }

        Button Make(string text, EventHandler click)
        {
            var button = new Button { Text=text, Size=new Size(94,36), FlatStyle=FlatStyle.Flat,
                BackColor=Color.White, ForeColor=Color.FromArgb(36,59,86), Margin=new Padding(3,4,5,0) };
            button.FlatAppearance.BorderColor = Color.FromArgb(191,202,216);
            button.Click += click;
            return button;
        }

        void Report(string text, bool error)
        {
            status.ForeColor = error ? Color.Firebrick : Color.FromArgb(34,70,98);
            status.Text = text;
            tray(text, error);
        }

        void Save(string json)
        {
            Directory.CreateDirectory(TransparentDesktop.Root);
            if (unreadable || (File.Exists(settings) ? TransparentDesktop.Read(settings) : null) != original)
                throw new InvalidDataException("配置文件无法读取或已被其他程序修改。请备份并重新打开 ClaudeGuard。");
            if (original == json) return;
            string tmp = settings + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp,json,TransparentDesktop.Utf8);
                if (original == null) File.Move(tmp,settings);
                else File.Replace(tmp,settings,null);
                original = json;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        internal async void StartService() { await EnsureService(); }

        async Task<bool> EnsureService()
        {
            if (Busy) return false;
            if (TransparentSession.HasService()) { Report("专用服务已运行。",false); return true; }
            try
            {
                var cfg = TransparentConfig.Parse(editor.ToJson());
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "ProxiFyre", "app-config.json");
                if (!File.Exists(path) || !TransparentDesktop.Equal(StrictJson.Parse(TransparentDesktop.Read(path)),
                    StrictJson.Parse(TransparentDesktop.Rules(cfg))))
                    throw new InvalidDataException("服务规则未匹配。请生成规则并手动加载到专用 ProxiFyre 目录。");
                if (MessageBox.Show(this, "将请求管理员权限启动系统服务 ProxiFyreService。不会启动 Desktop。请确认这是专用服务。",
                    "启动透明代理服务",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
                actions.Enabled = editor.Enabled = false;
                cancellation = new CancellationTokenSource();
                using (var command = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"sc.exe"),
                    "start ProxiFyreService") { UseShellExecute=true, Verb="runas", WindowStyle=ProcessWindowStyle.Hidden }))
                {
                    await Task.Run(delegate { command.WaitForExit(); });
                    if (command.ExitCode != 0 && command.ExitCode != 1056)
                        throw new InvalidDataException("服务启动失败，请检查系统服务和驱动状态。");
                }
                for (int i = 0; i < 40 && !TransparentSession.HasService(); i++)
                    await Task.Delay(250, cancellation.Token);
                if (!TransparentSession.HasService()) throw new InvalidDataException("服务未就绪，请检查驱动及服务状态。");
                Report("专用服务已运行。",false);
                return !cancellation.IsCancellationRequested;
            }
            catch (InvalidDataException e) { Report(e.Message,true); }
            catch { Report("服务启动已取消或失败。",true); }
            finally
            {
                if (cancellation != null) cancellation.Dispose();
                cancellation = null;
                editor.Enabled = actions.Enabled = true;
            }
            return false;
        }

        internal bool RequestStop()
        {
            if (!Busy || cancellation.IsCancellationRequested) return true;
            if (Running && MessageBox.Show(this,"将关闭受管 Desktop 及其子进程，未保存的内容可能丢失。确定停止？",
                "ClaudeGuard",MessageBoxButtons.YesNo,MessageBoxIcon.Warning) != DialogResult.Yes) return false;
            stop.Enabled = false;
            cancellation.Cancel();
            Report("正在停止，请等待本次检查结束…",false);
            return true;
        }

        internal async void Act(string action)
        {
            if (Busy) return;
            if (action == "start" && MessageBox.Show(this, "检查通过后将打开真实 Claude Desktop。仅验证代理时请选择“联网检查”。继续启动吗？",
                "确认启动 Desktop",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                if (TransparentDesktop.Admin()) throw new InvalidDataException("请退出后以普通用户身份启动。");
                string json = editor.ToJson();
                if (action == "detect")
                {
                    cancellation = new CancellationTokenSource();
                    var ct = cancellation.Token;
                    actions.Enabled = editor.Enabled = false;
                    stop.Enabled = true;
                    Report("正通过独立 Mihomo 检测出口，不会启动 Desktop…",false);
                    string ip = await Task.Run(delegate { return TransparentSession.Discover(json,ct); });
                    editor.SetExitIp(ip);
                    Report("已填入实测出口。请与节点提供方核对后再保存，不会自动覆盖预期值。",false);
                    return;
                }
                var cfg = TransparentConfig.Parse(json);
                Save(json);
                if (action == "save") { Report("配置已保存，离线校验通过。尚未验证网络。",false); return; }
                if (action == "prepare")
                {
                    TransparentDesktop.Prepare(cfg);
                    Report("规则已生成。请从配置目录仅复制 app-config.json 到专用 ProxiFyre 目录，再重新加载服务。",false);
                    return;
                }
                if (!await EnsureService()) return;
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                actions.Enabled = editor.Enabled = false;
                stop.Enabled = true;
                Report("正在检查程序路径、网卡和服务…",false);
                IProgress<string> progress = new Progress<string>(delegate(string message) {
                    if (!Busy || token.IsCancellationRequested) return;
                    Running = message == TransparentSession.Ready;
                    Report(message,false);
                });
                await Task.Run(delegate { TransparentSession.Run(cfg, action == "check", token, progress); });
                Report(action == "check" ? "TCP、UDP 和出口检查通过。尚未验证 Desktop 实际业务流量。" : "受管 Desktop 会话已结束。",false);
            }
            catch (OperationCanceledException) { Report("已停止。",false); }
            catch (InvalidDataException e) { Report(e.Message,true); }
            catch { Report("操作失败。请核对配置格式、程序路径和文件权限。",true); }
            finally
            {
                if (cancellation != null) cancellation.Dispose();
                cancellation = null;
                Running = stop.Enabled = false;
                editor.Enabled = actions.Enabled = true;
            }
        }
    }
}
