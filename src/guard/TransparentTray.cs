using System;
using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ClaudeGuard
{
    internal sealed class TransparentTray
    {
        readonly Action<string,bool> report;
        readonly ToolStripMenuItem start, stop;
        CancellationTokenSource active;

        internal bool Busy { get { return active != null; } }

        internal TransparentTray(ContextMenuStrip menu, Action<string,bool> status)
        {
            report = status;
            start = new ToolStripMenuItem("启动 Claude Desktop");
            stop = new ToolStripMenuItem("停止") { Enabled = false,
                ToolTipText = "关闭本次启动的 Desktop、受管子进程和独立 Mihomo" };
            start.Click += delegate { Start(); };
            stop.Click += delegate { RequestStop(); };
            menu.Items.Add(start);
            menu.Items.Add(stop);
        }

        // Read on every start. The tray never creates, edits or auto-pins settings.
        internal static TransparentConfig LoadSettings()
        {
            string path = Path.Combine(TransparentDesktop.Root, "settings.json");
            if (!File.Exists(path)) throw new InvalidDataException("找不到 %LOCALAPPDATA%\\ClaudeGuard\\Transparent\\settings.json。");
            return TransparentConfig.Parse(TransparentDesktop.Read(path));
        }

        static async Task EnsureService(TransparentConfig cfg, CancellationToken token)
        {
            if (TransparentSession.HasService()) return;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "ProxiFyre", "app-config.json");
            if (!File.Exists(path) || !TransparentDesktop.Equal(StrictJson.Parse(TransparentDesktop.Read(path)),
                StrictJson.Parse(TransparentDesktop.Rules(cfg))))
                throw new InvalidDataException("服务规则与 settings.json 不匹配，请重新生成并加载专用规则。");

            using (var command = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"sc.exe"),
                "start ProxiFyreService") { UseShellExecute=true, Verb="runas", WindowStyle=ProcessWindowStyle.Hidden }))
            {
                await Task.Run(delegate { command.WaitForExit(); });
                if (command.ExitCode != 0 && command.ExitCode != 1056)
                    throw new InvalidDataException("专用服务启动失败，请检查 ProxiFyre 和驱动。");
            }
            for (int i = 0; i < 40 && !TransparentSession.HasService(); i++)
                await Task.Delay(250, token);
            if (!TransparentSession.HasService()) throw new InvalidDataException("ProxiFyre 服务未就绪。");
        }

        Form confirmation;
        Task<bool> Confirm(SynchronizationContext ui, CancellationToken token)
        {
            var answer = new TaskCompletionSource<bool>();
            ui.Post(delegate
            {
                if (token.IsCancellationRequested) { answer.TrySetResult(false); return; }
                var form = confirmation = new Form {
                    Text = "ClaudeGuard · 防护已就绪", ClientSize = new Size(440,160),
                    FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
                    MaximizeBox = false, MinimizeBox = false, TopMost = true, AutoScaleMode = AutoScaleMode.Dpi,
                    Font = SystemFonts.MessageBoxFont, Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath)
                };
                var yes = new Button { Text = "启动 Claude", Bounds = new Rectangle(178,108,126,34) };
                var no = new Button { Text = "暂不启动", Bounds = new Rectangle(314,108,104,34) };
                form.Controls.Add(new Label { Text = "代理、防火墙、出口和环境检查已通过。\r\n现在启动 Claude Desktop 吗？\r\n选择暂不启动将关闭本次独立代理。", Bounds = new Rectangle(22,18,400,84) });
                form.Controls.AddRange(new Control[] { yes,no });
                form.CancelButton = no;
                form.ActiveControl = no;
                bool accepted = false;
                yes.Click += delegate { accepted = true; form.Close(); };
                no.Click += delegate { form.Close(); };
                var registration = token.Register(() => ui.Post(delegate { if (!form.IsDisposed) form.Close(); },null));
                form.FormClosed += delegate {
                    registration.Dispose();
                    confirmation = null;
                    answer.TrySetResult(accepted && !token.IsCancellationRequested);
                };
                form.Show();
                form.Activate();
            },null);
            return answer.Task;
        }

        internal async void Start()
        {
            if (Busy)
            {
                if (confirmation != null) confirmation.Activate();
                return;
            }
            var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            start.Enabled = false;
            var session = active = new CancellationTokenSource();
            var token = session.Token;
            try
            {
                if (TransparentDesktop.Admin()) throw new InvalidDataException("请以普通用户身份运行 ClaudeGuard。");
                var cfg = LoadSettings();
                stop.Enabled = true;
                report("正在准备专用代理…", false);
                TransparentDesktop.EnsureGate(cfg);
                await EnsureService(cfg, token);
                token.ThrowIfCancellationRequested();
                IProgress<string> progress = new Progress<string>(delegate(string text) {
                    if (session == active && !token.IsCancellationRequested) report(text, false);
                });
                await Task.Run(delegate { TransparentSession.Run(cfg, false, token, progress, ct => Confirm(ui,ct)); });
                report("已停止", false);
            }
            catch (OperationCanceledException) { report("已停止", false); }
            catch (InvalidDataException e) { report(e.Message, true); }
            catch (Exception) { report("启动失败，请检查 settings.json、程序路径和服务权限。", true); }
            finally
            {
                active = null;
                session.Dispose();
                stop.Enabled = false;
                start.Enabled = true;
            }
        }

        internal bool RequestStop()
        {
            if (!Busy || active.IsCancellationRequested) return true;
            var session = active;
            if (MessageBox.Show("停止将关闭本次启动的 Claude Desktop、受管子进程和独立 Mihomo。未保存的内容可能丢失。确定停止？",
                "ClaudeGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return false;
            if (active == session)
            {
                stop.Enabled = false;
                report("正在停止…", false);
                session.Cancel();
            }
            return true;
        }
    }
}
