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
        int codexRequested, agRequested;
        readonly ToolStripMenuItem agItem = new ToolStripMenuItem("启动 Antigravity");
        readonly ToolStripMenuItem codexItem = new ToolStripMenuItem("启动 Codex");

        void CodexStatus(string state) { ItemStatus(codexItem, state); }

        static void ItemStatus(ToolStripMenuItem item, string state)
        {
            item.Enabled = state.Length == 0;
            if (item.Enabled) state = "可启动";
            item.Tag = state;
            item.AccessibleDescription = state;
            item.ToolTipText = state;
            item.Invalidate();
        }

        internal string ReadyMessage()
        {
            string apps = start.Enabled ? (codexItem.Enabled ? "Claude Desktop 和 Codex" : "Claude Desktop")
                : codexItem.Enabled ? "Codex" : null;
            if (agItem.Enabled) apps = apps == null ? "Antigravity" : apps.Replace(" 和 ", "、") + " 和 Antigravity";
            return apps == null ? null : "环境和代理检查通过，现在可以启动 " + apps + "。";
        }

        void SetCodex(bool enabled)
        {
            CodexStatus(enabled ? "" : "运行中");
        }
        internal bool Busy { get { lock (sync) return active != null; } }

        internal TransparentTray(ContextMenuStrip menu, Action<string,bool> status, SynchronizationContext context = null)
        {
            report = status;
            ui = context ?? SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            start = new ToolStripMenuItem("启动 Claude Desktop");
            ItemStatus(start, "未就绪");
            start.Click += delegate { RequestStart(); };
            menu.Items.Add(start);
            CodexStatus("未就绪");
            codexItem.Click += delegate {
                if (!codexItem.Enabled) return;
                CodexStatus("启动中…");
                Interlocked.Exchange(ref codexRequested, 1);
            };
            menu.Items.Add(codexItem);
            ItemStatus(agItem, "未就绪");
            agItem.Click += delegate {
                if (!agItem.Enabled) return;
                ItemStatus(agItem, "启动中…");
                Interlocked.Exchange(ref agRequested, 1);
            };
            menu.Items.Add(agItem);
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
                ItemStatus(start, "检查中…");
                CodexStatus("检查中…");
                report("正在启动后台防护…", false);
                worker = Task.Run(delegate { RunLoop(cts); });
            }
        }

        void RunLoop(CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;
            var updates = new DesktopUpdate();
            string wfpAttempt = null;
            IProgress<string> progress = new UiProgress(ui, OnProgress);
            try
            {
                bool refreshRequired = false;
                while (!token.IsCancellationRequested)
                {
                    bool skipProbe = refreshRequired;
                    refreshRequired = false;
                    TransparentConfig running = null;
                    try
                    {
                        string source = ReadSettings();
                        TransparentConfig cfg = TransparentConfig.Parse(source);
                        if (TransparentDesktop.Admin()) throw new InvalidDataException("请以普通用户身份运行 ClaudeGuard。");
                        PostUi(delegate { ItemStatus(start, "检查中…"); CodexStatus("检查中…"); ItemStatus(agItem, "检查中…"); });
                        progress.Report("核对应用版本、配置网卡、服务和防火墙…");
                        var elapsed = Stopwatch.StartNew();
                        string[] inventory = null;
                        var prepared = skipProbe ? null : TransparentSession.TryPrepare(cfg, out inventory);
                        GuardLog.Write("Startup preflight verifiedInventory=" + (inventory != null) + " elapsedMs=" + elapsed.ElapsedMilliseconds);
                        token.ThrowIfCancellationRequested();
                        if (prepared != null && ReadSettings() != source) prepared = null;
                        if (prepared == null)
                        {
                            cfg = updates.Refresh(LoadSettings(), token, progress, out prepared, skipProbe, source, inventory);
                            EnsureService(cfg, token).GetAwaiter().GetResult();
                        }
                        else requestedServiceStart = false;
                        GuardLog.Write("Startup local " + (prepared == null ? "refresh" : prepared.QuickLocks ? "quick" : "full") +
                            " elapsedMs=" + elapsed.ElapsedMilliseconds);
                        if (!cfg.ProtectAntigravity)
                        {
                            Interlocked.Exchange(ref agRequested, 0);
                            PostUi(delegate { ItemStatus(agItem, cfg.AutoAntigravity ? "未安装" : "未启用"); });
                        }
                        if (!cfg.ProtectCodex)
                        {
                            Interlocked.Exchange(ref codexRequested, 0);
                            PostUi(delegate { CodexStatus(cfg.AutoCodex ? "未安装" : "未启用"); });
                        }
                        token.ThrowIfCancellationRequested();
                        progress.Report("正在核对 WFP 路径和程序包规则…");
                        LoopbackPolicy.Ensure(cfg, ref wfpAttempt);
                        token.ThrowIfCancellationRequested();
                        AppProxy.Sync(cfg);
                        running = cfg;
                        TransparentSession.Run(cfg, false, token, progress, TakeLaunchRequest,
                            () => Interlocked.Exchange(ref codexRequested, 0) != 0,
                            state => PostUi(delegate {
                                if (token.IsCancellationRequested) return;
                                if (state == DesktopHandoff.State.Waiting) CodexStatus("等待退出");
                                else if (state == DesktopHandoff.State.Checking) CodexStatus("检查中…");
                                else if (state == DesktopHandoff.State.Unknown) CodexStatus("未确认");
                                else SetCodex(state == DesktopHandoff.State.Idle);
                            }), prepared, () => Interlocked.Exchange(ref agRequested, 0) != 0,
                            () => PostUi(delegate {
                                if (!token.IsCancellationRequested) ItemStatus(agItem, "");
                            }));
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
                        // A disappearing CLI during a package update already invalidates
                        // the fast path. Go straight to discovery once, then back off on errors.
                        if (!skipProbe && running != null && (!File.Exists(running.Desktop) ||
                            Array.Exists(running.ExtraPaths, path => !File.Exists(path)) || CodeGate.RefreshNeeded(running)))
                        {
                            refreshRequired = true;
                            GuardLog.Write("Refresh: " + e.Message);
                            PostUi(delegate { start.Enabled = false; report("正在同步应用更新…", false); });
                            continue;
                        }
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
            if (text == TransparentSession.Paused || TransparentSession.IsPrompt(text) || text.StartsWith("Codex 启动失败。") || text.StartsWith("Antigravity 启动失败。"))
            {
                report(text, false);
                return;
            }
            bool ready = text == TransparentSession.Ready;
            bool running = text == TransparentSession.Running;
            if (running)
            {
                Interlocked.Exchange(ref launchRequested, 0);
                Interlocked.Exchange(ref launching, 1);
            }
            else if (ready)
            {
                Interlocked.Exchange(ref launching, 0);
            }
            string state = running ? "运行中" : text == TransparentSession.Waiting ? "等待退出" :
                text == TransparentSession.Unknown ? "未确认" : "检查中…";
            if (ready) state = Volatile.Read(ref launchRequested) == 0 && Volatile.Read(ref launching) == 0 ? "" : "启动中…";
            ItemStatus(start, state);
            report(text, false);
        }

        // Consumed only by Supervise after successful checks. Failed startup clears both requests.
        internal void QueueAntigravity()
        {
            string state = agItem.Tag as string;
            if (state == "未安装" || state == "未启用")
            {
                report("请先安装并启用 Antigravity 防护。", true);
                return;
            }
            Interlocked.Exchange(ref agRequested, 1);
        }

        internal void QueueShortcut(bool codex)
        {
            if (codex)
            {
                string state = codexItem.Tag as string;
                if (state == "未安装" || state == "未启用")
                {
                    report("请先安装并启用 Codex 防护。", true);
                    return;
                }
                Interlocked.Exchange(ref codexRequested, 1);
            }
            else Interlocked.Exchange(ref launchRequested, 1);
        }

        void RequestStart()
        {
            if (!start.Enabled) return;
            if (Interlocked.CompareExchange(ref launchRequested, 1, 0) != 0) return;
            ItemStatus(start, "启动中…");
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
            Interlocked.Exchange(ref agRequested, 0);
            PostUi(delegate { if (!agItem.IsDisposed) ItemStatus(agItem, "未就绪"); if (!codexItem.IsDisposed) CodexStatus("未就绪"); if (!start.IsDisposed) ItemStatus(start, "未就绪"); });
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
