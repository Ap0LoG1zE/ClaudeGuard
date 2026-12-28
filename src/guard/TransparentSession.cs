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
        CancellationToken cancel;
        IProgress<string> progress;
        void Stage(string text)
        {
            cancel.ThrowIfCancellationRequested();
            if (progress != null) progress.Report(text);
        }


        Func<bool> takeLaunchRequest, takeCodex;
        Action<bool> codexAvailable;
        int servicePid;
        FirewallWatch firewallWatch;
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
                25000, cfg.InterfaceName);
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
            if (!File.Exists(cfg.Desktop) || cfg.ExtraPaths.Any(p => !File.Exists(p))) throw new InvalidDataException("Desktop 安装路径已变更，正在重新检查。");
            if (!ServiceRunning() || File.GetLastWriteTimeUtc(policy) != modified)
                throw new InvalidDataException("服务或规则已变化。");
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up &&
                n.Name.Equals(cfg.InterfaceName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("指定网卡已断开。");
            if (engine.HasExited || !TransparentPorts.Owned(engine.Id, cfg.Port))
                throw new InvalidDataException("Mihomo B 或监听端口失效。");
        }

        void ExitIP(bool checkRegion = true)
        {
            if (firewallWatch != null) firewallWatch.EnsureHealthy();
            string args = "-q --silent --fail --max-time 8 --proxy socks5h://127.0.0.1:" + cfg.Port + " ";
            DateTimeOffset before = DateTimeOffset.UtcNow;
            string response = Execute("curl.exe",args + "--include https://api.ipify.org",11000,null);
            string ip = TransparentEnvironment.ReadTimedResponse(response,before,DateTimeOffset.UtcNow);
            string observed = TransparentConfig.CheckExpectedExitIP(ip);
            if (observed != cfg.ExpectedExitIP) throw new InvalidDataException("实际出口与预期不一致。");
            if (firewallWatch != null) firewallWatch.EnsureHealthy();
            if (checkRegion) TransparentEnvironment.VerifyRegion(observed, url => Execute("curl.exe",args + url,11000,null));
            if (firewallWatch != null) firewallWatch.EnsureHealthy();
            TransparentEnvironment.CheckLocal(cfg.InterfaceName);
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
            ExitIP();
        }

        void Supervise(Process engine)
        {
            using (var job = new TransparentJob())
            using (var codex = cfg.ProtectCodex ? new TransparentJob() : null)
            {
                bool? previousCodex = null;
                var timer = Stopwatch.StartNew();
                Task check = null;
                bool? previous = null;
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
                    job.Capture(cfg.Desktop);
                    for (int i = 0; i < cfg.ExtraPaths.Length; i++)
                    {
                        var owner = cfg.ProtectCodex && (i < 2 ||
                            Path.GetFileName(cfg.ExtraPaths[i]).Equals("Codex.exe", StringComparison.OrdinalIgnoreCase)) ? codex : job;
                        owner.Capture(cfg.ExtraPaths[i]);
                    }
                    if (codex != null)
                    {
                        if (takeCodex != null && takeCodex() && !codex.Active)
                        {
                            cancel.ThrowIfCancellationRequested();
                            firewallWatch.EnsureHealthy();
                            string gui = cfg.ExtraPaths[0];
                            using (codex.StartWithProxy(gui, "--proxy-server=http://127.0.0.1:" + cfg.Port,
                                Path.GetDirectoryName(gui), cfg.Port)) { }
                            previousCodex = null;
                        }
                        bool canStart = !codex.Active;
                        if (codexAvailable != null && previousCodex != canStart) codexAvailable(canStart);
                        previousCodex = canStart;
                    }
                    if (takeLaunchRequest != null && takeLaunchRequest() && !job.Active)
                    {
                        cancel.ThrowIfCancellationRequested();
                        firewallWatch.EnsureHealthy();
                        using (job.StartWithProxy(cfg.Desktop, "--proxy-server=socks5://127.0.0.1:" + cfg.Port,
                            Path.GetDirectoryName(cfg.Desktop), cfg.ProtectClaudeCode ? cfg.Port : 0)) { }
                        previous = null;
                    }
                    bool active = job.Active;
                    if (!previous.HasValue) GuardLog.Write("Startup: initial process capture completed.");
                    if (previous != active) Stage(active ? Attached : Ready);
                    previous = active;
                    cancel.WaitHandle.WaitOne(350);
                }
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
                    Stage("正在核对出口、时钟、时区和浏览器环境…");
                    ExitIP(!quickProxy);
                    Monitor(engine);
                    cancel.ThrowIfCancellationRequested();
                    if (!checkOnly)
                    {
                        var current = StartupStamp.Current(cfg);
                        if (current.Targets != stamp.Targets || current.Proxy != stamp.Proxy)
                            throw new InvalidDataException("启动期间应用或配置发生变化，正在重新检查。");
                        if (!quickProxy) stamp.Save(StartupStamp.Location);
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
            Func<bool> takeCodex = null, Action<bool> codexAvailable = null, TransparentSession prepared = null)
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
                    watch.Start();
                    session.Stage("正在启动独立 Mihomo 并核对监听端口…");
                    session.StartCore(checkOnly);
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

        }
    }
}
