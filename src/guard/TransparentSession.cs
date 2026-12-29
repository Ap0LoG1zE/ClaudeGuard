using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace ClaudeGuard
{
    internal sealed class TransparentSession
    {
        readonly TransparentConfig cfg;
        internal const string Ready = "防护已就绪，现在可以启动 Claude Desktop。";
        internal const string Attached = "已接管 Claude Desktop，防护运行中。";
        internal const string ExternalDesktop = "等待 Claude Desktop 完全退出后自动重启。";
        CancellationToken cancel;
        IProgress<string> progress;
        void Stage(string text)
        {
            cancel.ThrowIfCancellationRequested();
            if (progress != null) progress.Report(text);
        }


        Func<bool> takeLaunchRequest, takeCodex;
        Action<bool,bool> codexAvailable;
        int servicePid;
        FirewallWatch firewallWatch;
        ClientJobs clientJobs;
        StartupStamp stamp;
        bool quickProxy;
        internal bool QuickLocks { get; private set; }

        // A normal user can query SCM even when the LocalSystem process denies SYNCHRONIZE.
        [DllImport("advapi32.dll", CharSet=CharSet.Unicode)]
        static extern IntPtr OpenSCManager(string machine, string database, uint access);
        [DllImport("advapi32.dll", CharSet=CharSet.Unicode)]
        static extern IntPtr OpenService(IntPtr manager, string name, uint access);
        [DllImport("advapi32.dll")]
        static extern bool QueryServiceStatusEx(IntPtr service, int level, [Out] uint[] status, int bytes, out int needed);
        [DllImport("advapi32.dll")]
        static extern bool CloseServiceHandle(IntPtr handle);

        internal static bool HasService()
        {
            return QueryServicePid() > 0;
        }

        bool ServiceRunning() { return servicePid > 0 && QueryServicePid() == servicePid; }

        static int QueryServicePid()
        {
            IntPtr manager = OpenSCManager(null, null, 1); // SC_MANAGER_CONNECT
            if (manager == IntPtr.Zero) return 0;
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenService(manager, "ProxiFyreService", 4); // SERVICE_QUERY_STATUS
                int needed;
                var status = new uint[9]; // SERVICE_STATUS_PROCESS
                return handle != IntPtr.Zero && QueryServiceStatusEx(handle, 0, status, 36, out needed)
                    && status[1] == 4 ? (int)status[7] : 0;
            }
            finally
            {
                if (handle != IntPtr.Zero) CloseServiceHandle(handle);
                CloseServiceHandle(manager);
            }
        }
        string policy;
        DateTime modified;

        TransparentSession(TransparentConfig config) { cfg = config; }

        internal static string Execute(string exe, string args, int timeout, string nic)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args) {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            };
            foreach (string key in info.EnvironmentVariables.Keys.Cast<string>().ToArray())
                if (TransparentJob.Excluded(key)) info.EnvironmentVariables.Remove(key);
            if (nic != null) info.EnvironmentVariables["CG_INTERFACE"] = nic;
            using (var p = Process.Start(info))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(timeout))
                {
                    p.Kill();
                    throw new InvalidDataException("系统检查超时。");
                }
                if (nic != null && (p.ExitCode == 11 || p.ExitCode == 12)) throw new InvalidDataException("无法验证已注册的 Claude Desktop 安装包。");
                if (nic != null && p.ExitCode == 13) throw new InvalidDataException("Desktop 版本变更，正在重新加载防护。");
                if (nic != null && p.ExitCode == 21) throw new InvalidDataException("无法验证 Codex 桌面程序。");
                if (nic != null && p.ExitCode == 22) throw new InvalidDataException("找不到有效签名的 Claude Code。");
                if (nic != null && p.ExitCode == 23) throw new InvalidDataException("附加程序已变化，正在重新检查。");
                if (nic != null && p.ExitCode == 2) throw new InvalidDataException("指定的物理网卡未连接。");
                if (nic != null && p.ExitCode == 5) throw new InvalidDataException("防火墙配置未启用或未使用本地规则，无法保证断网保护。");
                if (nic != null && p.ExitCode == 6) throw new InvalidDataException("存在旧版临时阻断规则，请先停止旧版守护。");
                if (nic != null && p.ExitCode == 4) throw new InvalidDataException("请先启动专用 ProxiFyre 服务。");
                if (p.ExitCode != 0 || !output.Wait(1000))
                    throw new InvalidDataException(nic == null ? "出口请求失败。" : "请检查物理网卡、旧版防火墙规则和 ProxiFyre 服务。");
                return output.Result.Trim();
            }
        }

        // Same startup only: no persisted health result, and no fast path during provisioning.
        // One full, post-migration audit pins the service and checks every required lock.
        internal static TransparentSession VerifyMigration(TransparentConfig cfg)
        {
            var session = new TransparentSession(cfg);
            session.Inspect();
            return session;
        }

        internal static TransparentSession TryPrepare(TransparentConfig cfg)
        {
            if (!DesktopUpdate.IsManaged(cfg.Desktop) || !File.Exists(cfg.Desktop) ||
                File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ClaudeGuard.initial")) ||
                !HasService()) return null;
            var session = new TransparentSession(cfg);
            try
            {
                var saved = StartupStamp.Load(StartupStamp.Location);
                session.Inspect(true, saved != null);
                if (saved != null)
                {
                    // A version/path change must go through rule synchronization before startup.
                    if (saved[0] != session.stamp.Targets) return null;
                    session.QuickLocks = true;
                    session.quickProxy = saved[1] == session.stamp.Proxy;
                }
                string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "ProxiFyre", "app-config.json");
                if (!String.Equals(session.policy, expected, StringComparison.OrdinalIgnoreCase)) return null;
                return session;
            }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
            catch (AggregateException) { return null; }
        }

        void Inspect(bool discover = false, bool skipFullAudit = false)
        {
            // Pass the user-supplied adapter name as data, never as PowerShell code.
            string script = DesktopUpdate.CheckRegistration(cfg.Desktop) + (discover ? "" : CodexPackage.Check(cfg)) + @"
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
if (@(Get-NetAdapter -Physical | Where-Object { $_.Status -eq 'Up' -and $_.Name -eq $env:CG_INTERFACE }).Count -ne 1) {exit 2}
$s=Get-CimInstance Win32_Service -Filter ""Name='ProxiFyreService'""
if ($s.State -ne 'Running' -or !$s.ProcessId) {exit 4}
$s.ProcessId
[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($s.PathName))
" + (skipFullAudit ? "" : TransparentPolicy.Query);
            Func<string> read = () => Execute(@"WindowsPowerShell\v1.0\powershell.exe",
                "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                skipFullAudit ? 25000 : 30000, cfg.InterfaceName);
            string id;
            if (discover)
            {
                // Independent read-only queries. Verify coverage against this exact inventory below.
                var state = Task.Run(read);
                var inventory = Task.Run(() => CodexPackage.Discover(cfg));
                Task.WaitAll(state, inventory);
                id = state.Result;
            }
            else id = read();
            var lines = id.Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2) throw new InvalidDataException("无法核对服务和防火墙状态。");
            stamp = StartupStamp.Current(cfg);
            if (!skipFullAudit) TransparentPolicy.VerifyAll(cfg, lines.Skip(2).Select(line => Encoding.Unicode.GetString(Convert.FromBase64String(line))).ToArray());
            servicePid = Int32.Parse(lines[0]);
            if (!ServiceRunning()) throw new InvalidDataException("无法确认 ProxiFyre 服务状态。");
            string command = Encoding.Unicode.GetString(Convert.FromBase64String(lines[1])).Trim();
            string exe = command.StartsWith("\"") ? command.Split('"')[1] : command.Split(' ')[0];
            if (!Path.IsPathRooted(exe)) throw new InvalidDataException("无法确认服务路径。");
            var version = FileVersionInfo.GetVersionInfo(exe);
            if (!Path.GetFileName(exe).Equals("ProxiFyre.exe", StringComparison.OrdinalIgnoreCase) ||
                new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart) < new Version(2,13,1))
                throw new InvalidDataException("无法确认 ProxiFyre 2.13.1 或更新版本。");
            policy = Path.Combine(Path.GetDirectoryName(exe), "app-config.json");
            modified = File.GetLastWriteTimeUtc(policy);
            if (!TransparentDesktop.Equal(StrictJson.Parse(TransparentDesktop.Read(policy)),
                                          StrictJson.Parse(TransparentDesktop.Rules(cfg))))
                throw new InvalidDataException("服务策略与生成的规则不一致。");
        }

        void Monitor(Process engine)
        {
            if (firewallWatch != null) firewallWatch.EnsureHealthy();
            if (!File.Exists(cfg.Desktop)) throw new InvalidDataException("Claude Desktop 安装路径已变更，正在重新检查。");
            string missing = cfg.ExtraPaths.FirstOrDefault(p => !File.Exists(p));
            if (missing != null) throw new InvalidDataException(TransparentJob.TargetName(missing) + " 安装路径已变更，正在重新检查。");
            if (!ServiceRunning() || File.GetLastWriteTimeUtc(policy) != modified)
                throw new InvalidDataException("服务或规则已变化。");
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up &&
                n.Name.Equals(cfg.InterfaceName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("指定网卡已断开。");
            if (engine.HasExited || !TransparentPorts.Owned(engine.Id, cfg.Port))
                throw new InvalidDataException("Mihomo B 或监听端口失效。");
        }

        string[] ExitIP()
        {
            try
            {
                if (firewallWatch != null) firewallWatch.EnsureHealthy();
                string args = "-q --silent --fail --max-time 8 --proxy socks5h://127.0.0.1:" + cfg.Port + " ";
                DateTimeOffset before = DateTimeOffset.UtcNow;
                string response = Execute("curl.exe",args + "--include https://api.ipify.org",11000,null);
                string ip = TransparentEnvironment.ReadTimedResponse(response,before,DateTimeOffset.UtcNow);
                string observed = TransparentConfig.CheckExpectedExitIP(ip);
                if (observed != cfg.ExpectedExitIP) throw new InvalidDataException("实际出口与预期不一致。");
                if (firewallWatch != null) firewallWatch.EnsureHealthy();
                string[] region = TransparentEnvironment.VerifyRegion(observed, url => Execute("curl.exe",args + url,11000,null));
                if (firewallWatch != null) firewallWatch.EnsureHealthy();
                return region;
            }
            catch
            {
                // Never retain a failed explicit verification.
                try { File.Delete(ExitVerification.Location); }
                catch (IOException) { GuardLog.Write("Exit: cannot remove stale cache."); }
                catch (UnauthorizedAccessException) { GuardLog.Write("Exit: cache access denied."); }
                StartupStamp.InvalidateProxy();
                throw;
            }
        }

        internal static void CheckListener(int port)
        {
            // SOCKS5 method negotiation ends before any destination is supplied.
            using (var socket = new System.Net.Sockets.TcpClient())
            {
                socket.ReceiveTimeout = socket.SendTimeout = 1500;
                if (!socket.ConnectAsync(System.Net.IPAddress.Loopback, port).Wait(1500))
                    throw new InvalidDataException("本机专用代理连接超时。");
                using (var stream = socket.GetStream())
                {
                    stream.Write(new byte[] { 5, 1, 0 }, 0, 3);
                    if (stream.ReadByte() != 5 || stream.ReadByte() != 0)
                        throw new InvalidDataException("本机专用代理握手失败。");
                }
            }
        }

        void Recheck()
        {
            // A fresh snapshot must not replace the session's pinned service identity or policy.
            var current = new TransparentSession(cfg);
            current.Inspect(false, true);
            if (current.stamp.Targets != stamp.Targets)
                throw new InvalidDataException("应用版本或文件已更改，正在重新核验防火墙。");
            if (current.servicePid != servicePid || current.modified != modified || current.policy != policy)
                throw new InvalidDataException("服务或策略已变化。");
            CheckListener(cfg.Port);
            TransparentEnvironment.CheckLocal(cfg.InterfaceName);
            if (progress != null)
            {
                var latest = TransparentTray.LoadSettings();
                if (latest.NodeKey != cfg.NodeKey || latest.MihomoJson != cfg.MihomoJson)
                    throw new InvalidDataException("节点或代理配置已更改，正在重新检查。");
            }
            if (current.stamp.Proxy != stamp.Proxy)
                throw new InvalidDataException("本地环境配置已变化，请重新检查。");
        }

        internal const string CodexWaiting = "检测到手动启动的 Codex。请保存工作并完全退出 Codex，Guard 将通过专用代理自动重新启动。";
        internal const string ClaudeWaiting = "检测到手动启动的 Claude Desktop。请保存工作并完全退出 Claude，Guard 将通过专用代理自动重新启动。";
        internal const string Paused = "防火墙异常，已暂停受保护的进程。请保持 Guard 运行或重新打开 Guard，防护检查通过后自动恢复。";
        internal const string BothWaiting = "请保存工作并完全退出手动启动的 Codex 和 Claude Desktop。每个应用退出后，Guard 将分别通过专用代理重新启动。";

        internal static bool IsHandoff(string text)
        {
            return text == CodexWaiting || text == ClaudeWaiting || text == BothWaiting;
        }

        // One state per GUI. Ignore transient single-instance helpers and require
        // two quiet polling intervals so a process handoff isn't mistaken for exit.
        internal sealed class DesktopRequest
        {
            long seen = -1, gone = -1;
            internal bool Pending { get; private set; }

            internal bool Poll(bool request, bool external, bool active, long now)
            {
                if (active)
                {
                    Pending = false;
                    seen = gone = -1;
                    return false;
                }
                if (external)
                {
                    gone = -1;
                    if (seen < 0) seen = now;
                    if (request || now - seen >= 700) Pending = true;
                    return false;
                }
                seen = -1;
                if (!Pending) return request;
                if (gone < 0) gone = now;
                if (now - gone < 700) return false;
                Pending = false;
                gone = -1;
                return true;
            }
        }

        void Supervise(Process engine)
        {
            ClientJobs jobs = clientJobs;
            // GUI and auxiliary jobs survive session retries in the tray-owned ClientJobs.
            // Only an exact role/path/port match returns the same instance and native handles.
            TransparentJob job = jobs.Acquire(ClientJobs.Role.Desktop, cfg.Desktop, cfg.Port);
            TransparentJob codex = cfg.ProtectCodex ? jobs.Acquire(ClientJobs.Role.Codex, cfg.ExtraPaths[0], cfg.Port) : null;
            string[] codexCliPaths = cfg.ExtraPaths.Where(p => TransparentJob.TargetName(p) == "Codex CLI").ToArray();
            string[] claudeCodePaths = cfg.ExtraPaths.Where(p => TransparentJob.TargetName(p) == "Claude Code").ToArray();
            TransparentJob codexCli = codexCliPaths.Length == 0 ? null : jobs.Acquire(ClientJobs.Role.CodexCli, codexCliPaths, cfg.Port);
            TransparentJob claudeCode = claudeCodePaths.Length == 0 ? null : jobs.Acquire(ClientJobs.Role.ClaudeCode, claudeCodePaths, cfg.Port);
            TransparentJob[] managed = { job, codex, codexCli, claudeCode };
            bool? previousCodex = null, previousExternal = null;
            var launch = new DesktopRequest();
            var desktopLaunch = new DesktopRequest();
            var uptime = Stopwatch.StartNew();
            var timer = Stopwatch.StartNew();
            Task check = null;
            string previousStatus = null;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                Monitor(engine);
                if (check != null && check.IsCompleted)
                {
                    check.GetAwaiter().GetResult();
                    check = null;
                    timer.Restart();
                }
                if (check == null && timer.Elapsed.TotalSeconds >= 30)
                    check = Task.Run((Action)Recheck);
                for (int i = 0; i < cfg.ExtraPaths.Length; i++)
                {
                    string name = TransparentJob.TargetName(cfg.ExtraPaths[i]);
                    // GUI programs are managed only through StartWithProxy; manually started GUI
                    // instances are never captured into a kill-on-close job or reported attached.
                    if (name == "Claude Code" && claudeCode != null) claudeCode.Capture(cfg.ExtraPaths[i], managed);
                    else if (name == "Codex CLI" && codexCli != null) codexCli.Capture(cfg.ExtraPaths[i], managed);
                }
                bool notifyCodex = false, detecting = false;
                if (codex != null)
                {
                    string gui = cfg.ExtraPaths[0];
                    bool outside = cfg.ExtraPaths.Any(p => TransparentJob.TargetName(p) == "Codex" && codex.ObserveExternal(p));
                    detecting = outside && !codex.Active;
                    bool request = takeCodex != null && takeCodex();
                    bool waiting = launch.Pending;
                    if (launch.Poll(request, outside, codex.Active, uptime.ElapsedMilliseconds))
                    {
                        cancel.ThrowIfCancellationRequested();
                        Monitor(engine);
                        int port = AppProxy.LaunchPort(cfg, gui);
                        CheckListener(port);
                        Monitor(engine);
                        cancel.ThrowIfCancellationRequested();
                        using (var child = codex.StartCodex(gui, port))
                            GuardLog.Write("Codex launched by Guard: PID=" + child.Id + " loopback port=" + port);
                        previousCodex = null;
                    }
                    notifyCodex = !waiting && launch.Pending;
                    if (request || waiting != launch.Pending) previousCodex = null;
                    bool canStart = !codex.Active && !launch.Pending;
                    if (codexAvailable != null && (previousCodex != canStart || previousExternal != launch.Pending))
                        codexAvailable(canStart, launch.Pending);
                    previousExternal = launch.Pending;
                    previousCodex = canStart;
                }
                bool externalDesktop = job.ObserveExternal(cfg.Desktop);
                bool wasPending = desktopLaunch.Pending;
                if (desktopLaunch.Poll(takeLaunchRequest != null && takeLaunchRequest(), externalDesktop, job.Active, uptime.ElapsedMilliseconds))
                {
                    cancel.ThrowIfCancellationRequested();
                    Monitor(engine);
                    int port = AppProxy.LaunchPort(cfg, cfg.Desktop);
                    CheckListener(port);
                    Monitor(engine);
                    cancel.ThrowIfCancellationRequested();
                    using (var child = job.StartClaude(cfg.Desktop, port))
                        GuardLog.Write("Claude Desktop launched by Guard: PID=" + child.Id + " loopback port=" + port);
                    previousStatus = null;
                }
                // External desktop processes are observed only. Only a root started by this
                // job through StartWithProxy may report Attached.
                bool notifyClaude = !wasPending && desktopLaunch.Pending;
                if (notifyCodex || notifyClaude)
                    Stage(notifyCodex && notifyClaude ? BothWaiting : notifyCodex ? CodexWaiting : ClaudeWaiting);
                string status = desktopLaunch.Pending ? ExternalDesktop : job.Active ? Attached : Ready;
                if (status != Ready || ((!detecting || launch.Pending) && !externalDesktop))
                {
                    if (previousStatus == null) GuardLog.Write("Startup: initial process capture completed.");
                    if (previousStatus != status) Stage(status);
                    previousStatus = status;
                }
                cancel.WaitHandle.WaitOne(350);
            }
        }

        void StartCore(bool checkOnly)
        {
            if (firewallWatch != null) firewallWatch.EnsureHealthy();
            var dir = Path.Combine(TransparentDesktop.Root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "config.yaml");
            try
            {
                File.WriteAllText(file, cfg.MihomoJson, TransparentDesktop.Utf8);
                string args = "-d \"" + dir + "\" -f \"" + file + "\"";
                if (!quickProxy)
                {
                    using (var test = new TransparentJob())
                    using (var p = test.Start(cfg.Core, args + " -t", dir))
                        if (!p.WaitForExit(10000) || p.ExitCode != 0)
                            throw new InvalidDataException("Mihomo B 配置检查失败。");
                }
                using (var job = new TransparentJob())
                using (var engine = job.Start(cfg.Core, args, dir))
                {
                    for (int i = 0; i < 60 && !engine.HasExited && !TransparentPorts.Owned(engine.Id, cfg.Port); i++)
                    {
                        if (firewallWatch != null) firewallWatch.EnsureHealthy();
                        Thread.Sleep(150);
                    }
                    Monitor(engine);
                    File.Delete(file);
                    CheckListener(cfg.Port);
                    Stage("正在核对本地防护、时区和浏览器环境…");
                    TransparentEnvironment.CheckLocal(cfg.InterfaceName);
                    string[] region = null;
                    if (checkOnly || !ExitVerification.Matches(ExitVerification.Location, cfg.NodeKey, GuardConfig.Load(GuardPaths.DefaultConfig)))
                    {
                        Stage("正在联网验证节点出口 IP、地区和时钟…");
                        region = ExitIP();
                    }
                    else GuardLog.Write("Exit: previously verified node, local checks only.");
                    Monitor(engine);
                    cancel.ThrowIfCancellationRequested();
                    if (!checkOnly)
                    {
                        var current = StartupStamp.Current(cfg);
                        if (current.Targets != stamp.Targets || current.Proxy != stamp.Proxy)
                            throw new InvalidDataException("启动期间应用或配置发生变化，正在重新检查。");
                        if (region != null) ExitVerification.Save(ExitVerification.Location, cfg.NodeKey, region);
                        if (!quickProxy) stamp.Save(StartupStamp.Location);
                        ClientPause.Restore(cfg);
                        Supervise(engine);
                    }
                }
            }
            finally
            {
                File.Delete(file);
                // Windows can retain the database mapping briefly after Job termination.
                for (int i = 0; i < 30 && Directory.Exists(dir); i++)
                {
                    try { Directory.Delete(dir, true); break; }
                    catch (IOException) { Thread.Sleep(100); }
                    catch (UnauthorizedAccessException) { Thread.Sleep(100); }
                }
            }
        }

        internal static void Run(TransparentConfig cfg, bool checkOnly, CancellationToken token = default(CancellationToken), IProgress<string> progress = null, Func<bool> takeLaunchRequest = null,
            Func<bool> takeCodex = null, Action<bool,bool> codexAvailable = null, TransparentSession prepared = null, ClientJobs jobs = null)
        {
            if (cfg.ExpectedExitIP == null) throw new InvalidDataException("请先确认出口地址。");
            if (TransparentDesktop.Admin()) throw new InvalidDataException("请使用普通用户运行。");
            if (!File.Exists(cfg.Desktop)) throw new InvalidDataException("找不到 Claude Desktop 主程序。");
            if (!File.Exists(cfg.Core)) throw new InvalidDataException("找不到专用 Mihomo B 主程序。");
            if (prepared != null && (!Object.ReferenceEquals(cfg, prepared.cfg) || prepared.firewallWatch != null))
                throw new InvalidDataException("启动配置已变化。");
            var session = prepared ?? new TransparentSession(cfg);
            session.cancel = token;
            session.progress = progress;
            session.takeLaunchRequest = takeLaunchRequest;
            session.takeCodex = takeCodex;
            session.codexAvailable = codexAvailable;
            bool ownsJobs = jobs == null;
            if (ownsJobs) jobs = new ClientJobs();
            session.clientJobs = jobs;
            try
            {
                if (prepared == null)
                {
                    session.Stage("检查物理网卡、防火墙和 ProxiFyre 服务…");
                    session.Inspect();
                }
                using (var watch = new FirewallWatch(cfg))
                {
                    session.firewallWatch = watch;
                    try
                    {
                        watch.Start();
                        session.Stage("正在启动独立 Mihomo 并核对监听端口…");
                        session.StartCore(checkOnly);
                    }
                    finally
                    {
                        if (!checkOnly && watch.Unhealthy && ClientPause.Pause(cfg) > 0 && progress != null)
                            progress.Report(Paused);
                    }
                }
            }
            catch (InvalidDataException)
            {
                if (!checkOnly && session.firewallWatch != null && session.firewallWatch.Unhealthy)
                    StartupStamp.Invalidate();
                throw;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                var native = error as System.ComponentModel.Win32Exception;
                throw new InvalidDataException("会话检查未完成：" + error.GetType().Name +
                    (native == null ? "" : " (" + native.NativeErrorCode + ")"));
            }
            finally { if (ownsJobs) jobs.Dispose(); }
        }
    }
}
