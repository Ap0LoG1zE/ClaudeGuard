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
        private const int RetryDelayMs = 5000;
        readonly Action<string,bool> report;
        readonly ToolStripMenuItem start;
        readonly SynchronizationContext ui;
        readonly object sync = new object();
        CancellationTokenSource active;
        Task worker;
        int launchRequested;
        int launching;
        int codexRequested;
        readonly ToolStripMenuItem codexItem = new ToolStripMenuItem("启动 Codex");

        void CodexStatus(string state)
        {
            codexItem.Enabled = state.Length == 0;
            codexItem.Tag = state;
            codexItem.AccessibleDescription = state;
            codexItem.ToolTipText = state;
            codexItem.Invalidate();
        }

        void SetCodex(bool enabled)
        {
            CodexStatus(enabled ? "" : "已接管");
        }
        internal bool Busy { get { lock (sync) return active != null; } }

        internal TransparentTray(ContextMenuStrip menu, Action<string,bool> status, SynchronizationContext context = null)
        {
            report = status;
            ui = context ?? SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            start = new ToolStripMenuItem("启动 Claude Desktop");
            start.Enabled = false;
            start.Click += delegate { RequestStart(); };
            menu.Items.Add(start);
            CodexStatus("未就绪");
            codexItem.Click += delegate {
                if (!codexItem.Enabled) return;
                CodexStatus("启动中…");
                Interlocked.Exchange(ref codexRequested, 1);
            };
            menu.Items.Add(codexItem);
        }

        // Loading is read-only. Only a verified package upgrade can migrate the Desktop field.
        static string ReadSettings()
        {
            string path = Path.Combine(TransparentDesktop.Root, "settings.json");
            if (!File.Exists(path)) throw new InvalidDataException("找不到配置文件 " + path);
            return TransparentDesktop.Read(path);
        }

        internal static TransparentConfig LoadSettings() { return TransparentConfig.Parse(ReadSettings()); }

        bool requestedServiceStart;

        async Task EnsureService(TransparentConfig cfg, CancellationToken token)
        {
            if (TransparentSession.HasService()) { requestedServiceStart = false; return; }
            if (requestedServiceStart) throw new InvalidDataException("请启动专用 ProxiFyre 服务，防护将自动重试。");
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "ProxiFyre", "app-config.json");
            if (!File.Exists(path) || !TransparentDesktop.Equal(StrictJson.Parse(TransparentDesktop.Read(path)),
                StrictJson.Parse(TransparentDesktop.Rules(cfg))))
                throw new InvalidDataException("服务规则与 settings.json 不匹配，请重新生成并加载专用规则。");

            requestedServiceStart = true;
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
            requestedServiceStart = false;
        }

        internal void Start()
        {
            lock (sync)
            {
                if (active != null) return;
                var cts = new CancellationTokenSource();
                active = cts;
                start.Enabled = false;
                report("正在启动后台防护…", false);
                worker = Task.Run(delegate { RunLoop(cts); });
            }
        }

        void RunLoop(CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;
            var updates = new DesktopUpdate();
            IProgress<string> progress = new UiProgress(ui, OnProgress);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        string source = ReadSettings();
                        TransparentConfig cfg = TransparentConfig.Parse(source);
                        if (TransparentDesktop.Admin()) throw new InvalidDataException("请以普通用户身份运行 ClaudeGuard。");
                        PostUi(delegate { CodexStatus("检查中…"); });
                        progress.Report("核对应用版本、物理网卡、服务和防火墙…");
                        var elapsed = Stopwatch.StartNew();
                        var prepared = TransparentSession.TryPrepare(cfg);
                        token.ThrowIfCancellationRequested();
                        if (prepared != null && ReadSettings() != source) prepared = null;
                        if (prepared == null)
                        {
                            cfg = updates.Refresh(LoadSettings(), token, progress);
                            EnsureService(cfg, token).GetAwaiter().GetResult();
                        }
                        else requestedServiceStart = false;
                        GuardLog.Write("Startup local " + (prepared == null ? "refresh" : prepared.QuickLocks ? "quick" : "full") +
                            " elapsedMs=" + elapsed.ElapsedMilliseconds);
                        if (!cfg.ProtectCodex)
                            PostUi(delegate { CodexStatus(cfg.AutoCodex ? "未安装" : "未启用"); });
                        token.ThrowIfCancellationRequested();
                        TransparentSession.Run(cfg, false, token, progress, TakeLaunchRequest,
                            () => Interlocked.Exchange(ref codexRequested, 0) != 0,
                            enabled => PostUi(delegate { if (!token.IsCancellationRequested) SetCodex(enabled); }), prepared);
                        if (token.IsCancellationRequested) break;
                        ClearLaunchState();
                        PostUi(delegate { start.Enabled = false; report("后台防护已停止，正在重试…", false); });
                    }
                    catch (OperationCanceledException)
                    {
                        if (token.IsCancellationRequested) break;
                        ClearLaunchState();
                        PostUi(delegate { start.Enabled = false; report("后台防护已取消，正在重试…", false); });
                    }
                    catch (InvalidDataException e)
                    {
                        ClearLaunchState();
                        string message = e.Message;
                        GuardLog.Write("Protection: " + message);
                        PostUi(delegate { start.Enabled = false; report(message, true); });
                    }
                    catch (Exception)
                    {
                        ClearLaunchState();
                        PostUi(delegate { start.Enabled = false; report("后台防护启动失败，请检查 settings.json、程序路径和服务权限。", true); });
                    }
                    if (token.WaitHandle.WaitOne(RetryDelayMs)) break;
                }
            }
            finally
            {
                ClearLaunchState();
                lock (sync)
                {
                    if (active == cts)
                    {
                        active = null;
                        worker = null;
                    }
                }
                cts.Dispose();
            }
        }

        void OnProgress(string text)
        {
            bool ready = text == TransparentSession.Ready;
            bool attached = text == TransparentSession.Attached;
            if (attached)
            {
                Interlocked.Exchange(ref launchRequested, 0);
                Interlocked.Exchange(ref launching, 1);
            }
            else if (ready)
            {
                Interlocked.Exchange(ref launching, 0);
            }
            start.Enabled = ready && Volatile.Read(ref launchRequested) == 0 && Volatile.Read(ref launching) == 0;
            report(text, false);
        }

        void RequestStart()
        {
            if (!start.Enabled) return;
            if (Interlocked.CompareExchange(ref launchRequested, 1, 0) != 0) return;
            start.Enabled = false;
            report("正在请求启动 Claude Desktop…", false);
        }

        bool TakeLaunchRequest()
        {
            bool take = Interlocked.Exchange(ref launchRequested, 0) != 0;
            if (take) Interlocked.Exchange(ref launching, 1);
            return take;
        }

        void ClearLaunchState()
        {
            Interlocked.Exchange(ref launchRequested, 0);
            Interlocked.Exchange(ref launching, 0);
            Interlocked.Exchange(ref codexRequested, 0);
            PostUi(delegate { if (!codexItem.IsDisposed) CodexStatus("未就绪"); });
        }

        void PostUi(Action action)
        {
            ui.Post(delegate { action(); }, null);
        }

        internal void Dispose()
        {
            CancellationTokenSource cts;
            Task task;
            lock (sync)
            {
                cts = active;
                task = worker;
            }
            if (cts != null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            if (task != null)
            {
                try { task.Wait(); } catch (AggregateException) { } catch (ObjectDisposedException) { }
            }
        }

        sealed class UiProgress : IProgress<string>
        {
            readonly SynchronizationContext ui;
            readonly Action<string> handler;
            internal UiProgress(SynchronizationContext context, Action<string> action)
            {
                ui = context;
                handler = action;
            }
            public void Report(string value)
            {
                ui.Post(delegate { handler(value); }, null);
            }
        }
    }
}
