using System;
using System.Diagnostics;
using System.IO;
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

        async void Start()
        {
            if (Busy) return;
            start.Enabled = false;
            var session = active = new CancellationTokenSource();
            var token = session.Token;
            try
            {
                if (TransparentDesktop.Admin()) throw new InvalidDataException("请以普通用户身份运行 ClaudeGuard。");
                var cfg = LoadSettings();
                string prompt = "即将检查代理和防火墙，通过后打开 Claude Desktop。继续吗？";
                if (!TransparentSession.HasService()) prompt += "\r\n需要管理员授权启动专用 ProxiFyre 服务。";
                if (MessageBox.Show(prompt,"ClaudeGuard",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    report("未启动",false);
                    return;
                }
                stop.Enabled = true;
                report("正在准备专用代理…", false);
                TransparentDesktop.EnsureGate(cfg);
                await EnsureService(cfg, token);
                token.ThrowIfCancellationRequested();
                IProgress<string> progress = new Progress<string>(delegate(string text) {
                    if (session == active && !token.IsCancellationRequested) report(text, false);
                });
                await Task.Run(delegate { TransparentSession.Run(cfg, false, token, progress); });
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
