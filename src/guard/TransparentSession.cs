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
        internal const string Ready = "防护已就绪。";
        internal const string Running = "Claude Desktop 正在运行。";
        CancellationToken cancel;
        IProgress<string> progress;
        void Stage(string text)
        {
            cancel.ThrowIfCancellationRequested();
            if (progress != null) progress.Report(text);
        }


        Func<bool> takeLaunchRequest, takeCodex, takeAntigravity;
        Action antigravityAvailable;
        Action<DesktopHandoff.State> codexAvailable;
        int servicePid;
        FirewallWatch firewallWatch;
        StartupStamp stamp;
        bool quickProxy;
        string activeInterface;
        string[] available;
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
            return RunCommand(exe, args, timeout, nic, CancellationToken.None, null);
        }

        static string RunCommand(string exe, string args, int timeout, string nic, CancellationToken token, Action<int,string> report)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args) {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            };
            foreach (string key in info.EnvironmentVariables.Keys.Cast<string>().ToArray())
                if (TransparentJob.Excluded(key)) info.EnvironmentVariables.Remove(key);
            // A PowerShell 7 parent may pass incompatible modules to Windows PowerShell.
            if (exe == @"WindowsPowerShell\v1.0\powershell.exe")
                info.EnvironmentVariables["PSModulePath"] = Path.Combine(Path.GetDirectoryName(info.FileName), "Modules");
            if (nic != null) info.EnvironmentVariables["CG_INTERFACE"] = nic;
            using (var p = Process.Start(info))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                var timer = Stopwatch.StartNew();
                while (!p.WaitForExit(200))
                {
                    if (!token.IsCancellationRequested && timer.ElapsedMilliseconds < timeout) continue;
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    token.ThrowIfCancellationRequested();
                    if (report != null) report(-1, "");
                    throw new InvalidDataException("系统检查超时。");
                }
                if (nic != null && (p.ExitCode == 11 || p.ExitCode == 12)) throw new InvalidDataException("无法验证已注册的 Claude Desktop 安装包。");
                if (nic != null && p.ExitCode == 13) throw new InvalidDataException("Desktop 版本变更，正在重新加载防护。");
                if (nic != null && p.ExitCode == 21) throw new InvalidDataException("无法验证 Codex 桌面程序。");
                if (nic != null && p.ExitCode == 22) throw new InvalidDataException("找不到有效签名的 Claude Code。");
                if (nic != null && p.ExitCode == 24) throw new InvalidDataException("Antigravity 安装不完整或 Google 签名验证失败。");
                if (nic != null && p.ExitCode == 23) throw new InvalidDataException("附加程序已变化，正在重新检查。");
                if (nic != null && p.ExitCode == 2) throw new InvalidDataException("指定的配置网卡未连接。");
                if (nic != null && p.ExitCode == 5) throw new InvalidDataException("防火墙配置未启用或未使用本地规则，无法保证断网保护。");
                if (nic != null && p.ExitCode == 6) throw new InvalidDataException("存在旧版临时阻断规则，请先停止旧版守护。");
                if (nic != null && p.ExitCode == 4) throw new InvalidDataException("请先启动专用 ProxiFyre 服务。");
                if (report != null)
                {
                    bool complete = output.Wait(1000);
                    string raw = complete ? output.Result : "";
                    const string marker = "\nCG_TIMES:";
                    int split = raw.LastIndexOf(marker, StringComparison.Ordinal);
                    report(complete ? p.ExitCode : -2, split < 0 ? "" : raw.Substring(split + marker.Length));
                    if (!complete || p.ExitCode != 0) throw new InvalidDataException("出口请求失败。");
                    return (split < 0 ? raw : raw.Substring(0, split)).Trim();
                }
                if (p.ExitCode != 0 || !output.Wait(1000))
                    throw new InvalidDataException(nic == null ? "出口请求失败。" : "请检查配置网卡、旧版防火墙规则和 ProxiFyre 服务。");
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

        internal static TransparentSession TryPrepare(TransparentConfig cfg, out string[] inventory)
        {
            inventory = null;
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
                    if (saved[0] != session.stamp.Targets)
                    {
                        // Policy already matches. Audit the effective locks once for in-place upgrades.
                        // Missing coverage throws and falls through to the normal repair path.
                        string locks = Execute(@"WindowsPowerShell\v1.0\powershell.exe",
                            "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(
                            Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop'\n$ProgressPreference='SilentlyContinue'\n" + TransparentPolicy.Query)), 30000, "");
                        TransparentPolicy.VerifyAll(cfg, locks.Split(new[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries)
                            .Select(line => Encoding.Unicode.GetString(Convert.FromBase64String(line))).ToArray());
                    }
                    else
                    {
                        session.QuickLocks = true;
                        session.quickProxy = saved[1] == session.stamp.Proxy;
                    }
                }
                string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "ProxiFyre", "app-config.json");
                if (!String.Equals(session.policy, expected, StringComparison.OrdinalIgnoreCase)) return null;
                return session;
            }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
            catch (AggregateException) { return null; }
            finally
            {
                if (session.inventoryVerified) inventory = cfg.ExtraPaths;
            }
        }

        bool inventoryVerified;

        void Inspect(bool discover = false, bool skipFullAudit = false)
        {
            // Pass the user-supplied adapter name as data, never as PowerShell code.
            string script = DesktopUpdate.CheckRegistration(cfg.Desktop) + @"
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$up = @(Get-NetAdapter -Physical | Where-Object Status -eq 'Up' | ForEach-Object Name)
$up += @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object { $_.OperationalStatus -eq 'Up' -and $_.NetworkInterfaceType -eq 'Ppp' } | ForEach-Object Name)
$mask = foreach ($name in $env:CG_INTERFACE.Split(',')) { if ($up -contains $name) {'1'} else {'0'} }
if ($mask -notcontains '1') {exit 2}
$mask -join ''
$s=Get-CimInstance Win32_Service -Filter ""Name='ProxiFyreService'""
if ($s.State -ne 'Running' -or !$s.ProcessId) {exit 4}
$s.ProcessId
[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($s.PathName))
" + (skipFullAudit ? "" : TransparentPolicy.Query);
            Func<string> read = () => Execute(@"WindowsPowerShell\v1.0\powershell.exe",
                "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                skipFullAudit ? 25000 : 30000, String.Join(",", cfg.Interfaces));
            var state = Task.Run(read);
            var inventory = Task.Run(() => CodexPackage.ReadPaths(cfg));
            try { Task.WaitAll(state, inventory); }
            catch (AggregateException e) { throw e.Flatten().InnerExceptions[0]; }
            if (discover) CodexPackage.ApplyInventory(cfg, inventory.Result);
            else if (!inventory.Result.SequenceEqual(cfg.ExtraPaths, StringComparer.Ordinal))
                throw new InvalidDataException("附加程序已变化，正在重新检查。");
            inventoryVerified = true;
            string id = state.Result;
            var lines = id.Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 3 || lines[0].Length != cfg.Interfaces.Length || lines[0].Any(c => c != '0' && c != '1'))
                throw new InvalidDataException("无法核对网卡列表。");
            available = cfg.Interfaces.Where((name, i) => lines[0][i] == '1').ToArray();
            lines = lines.Skip(1).ToArray();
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
            // Command-line checks have no progress sink and must stay read-only.
            if (progress != null && CodeGate.Pending(cfg)) throw new InvalidDataException("发现新版 Claude Code，核验完成前暂不允许运行。");
            string missing = cfg.ExtraPaths.FirstOrDefault(p => !File.Exists(p));
            if (missing != null) throw new InvalidDataException(TransparentJob.TargetName(missing) + " 安装路径已变更，正在重新检查。");
            if (!ServiceRunning() || File.GetLastWriteTimeUtc(policy) != modified)
                throw new InvalidDataException("服务或规则已变化。");
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up &&
                n.Name.Equals(activeInterface, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("指定网卡已断开。");
            if (engine.HasExited || !TransparentPorts.Owned(engine.Id, cfg.Port))
                throw new InvalidDataException("Mihomo B 或监听端口失效。");
        }

        string[] ExitIP()
        {
            try
            {
                if (firewallWatch != null) firewallWatch.EnsureHealthy();
                DateTimeOffset before = DateTimeOffset.UtcNow;
                string response = Request("exit", "https://api.ipify.org", "--fail --include", 12);
                string ip = TransparentEnvironment.ReadTimedResponse(response,before,DateTimeOffset.UtcNow);
                string observed = TransparentConfig.CheckExpectedExitIP(ip);
                if (observed != cfg.ExpectedExitIP) throw new InvalidDataException("实际出口与预期不一致。");
                if (firewallWatch != null) firewallWatch.EnsureHealthy();
                string[] region = TransparentEnvironment.VerifyRegion(observed, url => Request("region", url, "--fail", 12));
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
            LoopbackPolicy.Verify(cfg);
            if (!current.available.Contains(activeInterface)) throw new InvalidDataException("当前网卡已断开。");
            if (current.stamp.Targets != stamp.Targets)
                throw new InvalidDataException("应用版本或文件已更改，正在重新核验防火墙。");
            if (current.servicePid != servicePid || current.modified != modified || current.policy != policy)
                throw new InvalidDataException("服务或策略已变化。");
            CheckListener(cfg.Port);
            TransparentEnvironment.CheckLocal(activeInterface);
            if (progress != null)
            {
                var latest = TransparentTray.LoadSettings();
                if (!latest.Interfaces.SequenceEqual(cfg.Interfaces) || latest.NodeKey != cfg.NodeKey || latest.MihomoJson != cfg.MihomoJson)
                    throw new InvalidDataException("节点或代理配置已更改，正在重新检查。");
            }
            if (current.stamp.Proxy != stamp.Proxy)
                throw new InvalidDataException("本地环境配置已变化，请重新检查。");
        }

        internal const string Paused = "防火墙异常，已暂停受保护的进程。请保持 Guard 运行或重新打开 Guard，防护检查通过后自动恢复。";

        void LaunchDesktop(Process engine, string path, bool automatic)
        {
            cancel.ThrowIfCancellationRequested();
            Monitor(engine);
            string name = TransparentJob.TargetName(path);
            string reason = automatic ? "handoff" : "explicit";
            GuardLog.Write(name + " launch requested: " + reason);
            int port = AppProxy.LaunchPort(cfg, path);
            CheckListener(port);
            Monitor(engine);
            cancel.ThrowIfCancellationRequested();
            Process started;
            try
            {
                started = Antigravity.Contains(path) ? TransparentJob.StartAntigravity(path, port) :
                    name == "Codex" ? TransparentJob.StartCodex(path, port) : TransparentJob.StartClaude(path, port);
            }
            catch (InvalidDataException ex)
            {
                if (name == "Claude Desktop") throw;
                throw new DesktopLaunchException(name, ex);
            }
            using (var child = started)
                GuardLog.Write(name + " launched by Guard: PID=" + child.Id + " loopback port=" + port + " reason=" + reason);
        }

        sealed class DesktopLaunchException : Exception
        {
            internal DesktopLaunchException(string name, Exception cause) : base(name + " 启动失败。" + cause.Message, cause) {}
        }
        internal const string Waiting = "等待 Claude Desktop 完全退出后重新启动。";
        internal const string Unknown = "无法确认 Claude Desktop 启动参数。";
        internal const string Checking = "正在核对 Claude Desktop 启动参数。";
        internal const string Prompt = "请保存工作并完全退出 ";
        internal static bool IsPrompt(string text) { return text.StartsWith(Prompt, StringComparison.Ordinal); }

        DesktopHandoff.State PollOptional(string name, DesktopHandoff handoff, Func<bool> take,
            Action launch, Action prompt, Action<DesktopHandoff.State> notify, DesktopHandoff.State? previous)
        {
            bool requested = take != null && take();
            DesktopHandoff.State current;
            try { current = handoff.Poll(requested, launch, prompt); }
            catch (DesktopLaunchException ex)
            {
                GuardLog.Write(ex.Message);
                Stage(ex.Message);
                current = DesktopHandoff.State.Idle;
            }
            if (previous != current) GuardLog.Write(name + " desktop state: " + current);
            if (notify != null && (requested || previous != current)) notify(current);
            return current;
        }

        void Supervise(Process engine)
        {
            var desktopPaths = new[] { cfg.Desktop };
            var codexPaths = cfg.ProtectCodex
                ? cfg.ExtraPaths.Where(p => TransparentJob.TargetName(p) == "Codex").ToArray()
                : new string[0];
            var desktop = new DesktopHandoff(desktopPaths, cfg.Port, false);
            var codex = new DesktopHandoff(codexPaths, cfg.Port, true);
            Action launchCodex = () => LaunchDesktop(engine, cfg.ExtraPaths[0], codex.Pending);
            Action launchClaude = () => LaunchDesktop(engine, cfg.Desktop, desktop.Pending);
            if (cfg.ProtectAntigravity && antigravityAvailable != null) antigravityAvailable();
            DesktopHandoff.State? previousCodex = null;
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
                var prompts = new System.Collections.Generic.List<string>();
                if (cfg.ProtectCodex)
                    previousCodex = PollOptional("Codex", codex, takeCodex, launchCodex,
                        () => prompts.Add("Codex"), codexAvailable, previousCodex);
                if (cfg.ProtectAntigravity && takeAntigravity != null && takeAntigravity())
                {
                    try { LaunchDesktop(engine, Antigravity.Desktop, false); }
                    catch (DesktopLaunchException ex) { GuardLog.Write(ex.Message); Stage(ex.Message); }
                    if (antigravityAvailable != null) antigravityAvailable();
                }
                bool requested = takeLaunchRequest != null && takeLaunchRequest();
                var state = desktop.Poll(requested, launchClaude, () => prompts.Add("Claude Desktop"));
                if (prompts.Count > 0)
                    Stage(Prompt + String.Join("、", prompts) + "。Guard 会在应用退出后通过专用代理重新启动。");
                string status = state == DesktopHandoff.State.Idle ? Ready :
                    state == DesktopHandoff.State.Running ? Running :
                    state == DesktopHandoff.State.Waiting ? Waiting :
                    state == DesktopHandoff.State.Unknown ? Unknown : Checking;
                if (previousStatus != status) GuardLog.Write("Claude desktop state: " + state);
                if (requested || previousStatus != status) Stage(status);
                previousStatus = status;
                cancel.WaitHandle.WaitOne(350);
            }
        }

        void StartCore(bool checkOnly)
        {
            GuardLog.Write("Network order=" + String.Join(",", cfg.Interfaces) + " available=" + String.Join(",", available));
            TryInOrder(available, name =>
            {
                activeInterface = name;
                Stage("正在检查网卡 " + name + "…");
                if (TryCore(checkOnly)) return true;
                GuardLog.Write("Proxy connectivity failed on " + name);
                return false;
            });
        }

        internal static void TryInOrder(string[] names, Func<string, bool> attempt)
        {
            foreach (var name in names)
                if (attempt(name)) return;
            throw new InvalidDataException("配置的网卡均无法通过专用代理联网。");
        }

        // Never log response bodies, headers, raw stderr, or the proxy configuration.
        internal static string ProbeDetails(int code, string metrics)
        {
            string reason;
            switch (code)
            {
                case 0: reason = "ok"; break;
                case -1: reason = "process-timeout"; break;
                case -2: reason = "output-timeout"; break;
                case 5: case 6: reason = "name-resolution"; break;
                case 7: reason = "local-connect"; break;
                case 22: reason = "http-error"; break;
                case 28: reason = "timeout"; break;
                case 35: reason = "tls-handshake"; break;
                case 52: reason = "empty-response"; break;
                case 55: reason = "send"; break;
                case 56: reason = "receive"; break;
                case 60: reason = "certificate"; break;
                case 97: reason = "proxy-handshake"; break;
                default: reason = "curl-error"; break;
            }
            string result = "curl=" + code + " result=" + reason;
            if (!System.Text.RegularExpressions.Regex.IsMatch(metrics, @"\A[0-9]{3}(?:,[0-9]{1,6}(?:\.[0-9]{1,9})?){4}\z"))
                return result + " timings=unavailable";
            var fields = metrics.Split(',');
            if (code == 28)
            {
                // curl reports cumulative milestones, not individual phase durations.
                Func<int, bool> reached = index => fields[index].Any(ch => ch >= '1' && ch <= '9');
                result += " lastCompleted=" + (fields[0] != "000" && reached(3) ? "first-byte" : reached(2) ? "tls" :
                    reached(1) ? "local-tcp" : "none");
            }
            return result + " http=" + fields[0] + " localTcpSec=" + fields[1] +
                " tlsSec=" + fields[2] + " firstByteSec=" + fields[3] + " totalSec=" + fields[4];
        }

        string Request(string purpose, string url, string flags, int seconds)
        {
            return RequestWithToken(purpose, url, flags, seconds, cancel);
        }

        string RequestWithToken(string purpose, string url, string flags, int seconds, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string summary = "Network " + purpose + " interface=" + activeInterface + " port=" + cfg.Port +
                " host=" + new Uri(url).Host + " limitSec=" + seconds;
            GuardLog.Write(summary + " start");
            var elapsed = Stopwatch.StartNew();
            string args = "-q --silent --noproxy \"\" --proxy socks5h://127.0.0.1:" + cfg.Port +
                " --max-time " + seconds + " " + flags +
                " --write-out \"\\nCG_TIMES:%{http_code},%{time_connect},%{time_appconnect},%{time_starttransfer},%{time_total}\" " + url;
            try
            {
                return RunCommand("curl.exe", args, seconds * 1000 + 2000, null, token,
                    (code, stats) => GuardLog.Write(summary + " " + ProbeDetails(code, stats) + " elapsedMs=" + elapsed.ElapsedMilliseconds));
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                GuardLog.Write(summary + " win32=" + e.NativeErrorCode);
                throw;
            }
        }

        bool ProxyReachable()
        {
            return FirstReachable(cancel, (url, token) => {
                RequestWithToken("probe", url, "--head --output NUL", 10, token);
            });
        }

        // Give a fast primary a head start. Drain both curl processes before changing adapters.
        internal static bool FirstReachable(CancellationToken stop, Action<string,CancellationToken> request)
        {
            using (var race = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                Func<string,bool> attempt = url => {
                    try
                    {
                        request(url, race.Token);
                        race.Cancel();
                        return true;
                    }
                    catch (InvalidDataException) { return false; }
                    catch (OperationCanceledException) { if (!race.IsCancellationRequested) throw; return false; }
                };
                stop.ThrowIfCancellationRequested();
                var first = Task.Run(() => attempt("https://www.microsoft.com/"));
                bool backup = false;
                try
                {
                    bool pending = Task.WaitAny(new Task[] { first }, 750) < 0;
                    if ((pending || !first.GetAwaiter().GetResult()) && !race.IsCancellationRequested)
                        backup = attempt("https://www.cloudflare.com/");
                }
                catch
                {
                    race.Cancel();
                    first.GetAwaiter().GetResult();
                    throw;
                }
                // A failed backup must not cancel a still viable primary.
                bool primary = first.GetAwaiter().GetResult();
                stop.ThrowIfCancellationRequested();
                return primary || backup;
            }
        }

        bool TryCore(bool checkOnly)
        {
            if (firewallWatch != null) firewallWatch.EnsureHealthy();
            var dir = Path.Combine(TransparentDesktop.Root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "config.yaml");
            try
            {
                File.WriteAllText(file, cfg.ForInterface(activeInterface), TransparentDesktop.Utf8);
                string args = "-d \"" + dir + "\" -f \"" + file + "\"";
                if (!quickProxy)
                {
                    using (var test = new TransparentJob())
                    using (var p = test.Start(cfg.Core, args + " -t", dir))
                        if (!p.WaitForExit(10000) || p.ExitCode != 0)
                            throw new InvalidDataException("Mihomo B 配置检查失败。");
                }
                using (var job = new TransparentJob())
                using (var engine = job.StartCore(cfg.Core, args, dir, cfg, activeInterface))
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
                    TransparentEnvironment.CheckLocal(activeInterface);
                    if (cfg.Interfaces.Length > 1)
                    {
                        Stage("正在通过 " + activeInterface + " 测试专用代理…");
                        if (!ProxyReachable()) return false;
                        Monitor(engine);
                    }
                    GuardLog.Write("Selected interface: " + activeInterface);
                    string[] region = null;
                    if (checkOnly || !ExitVerification.Matches(ExitVerification.Location, cfg.NodeKey, GuardConfig.Load(GuardPaths.DefaultConfig)))
                    {
                        Stage("正在联网验证节点出口 IP、地区和时钟…");
                        region = ExitIP();
                    }
                    else GuardLog.Write("Exit: cached verification, skipped IP and region queries.");
                    Monitor(engine);
                    cancel.ThrowIfCancellationRequested();
                    if (!checkOnly)
                    {
                        var current = StartupStamp.Current(cfg);
                        if (current.Targets != stamp.Targets || current.Proxy != stamp.Proxy)
                            throw new InvalidDataException("启动期间应用或配置发生变化，正在重新检查。");
                        if (region != null) ExitVerification.Save(ExitVerification.Location, cfg.NodeKey, region);
                        if (!quickProxy) stamp.Save(StartupStamp.Location);
                        CodeGate.Sync(cfg);
                        ClientPause.Restore(cfg);
                        Supervise(engine);
                    }
                    return true;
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
            Func<bool> takeCodex = null, Action<DesktopHandoff.State> codexAvailable = null, TransparentSession prepared = null,
            Func<bool> takeAntigravity = null, Action antigravityAvailable = null)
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
            session.takeAntigravity = takeAntigravity;
            session.antigravityAvailable = antigravityAvailable;
            session.codexAvailable = codexAvailable;
            try
            {
                if (prepared == null)
                {
                    session.Stage("检查配置网卡、防火墙和 ProxiFyre 服务…");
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
        }
    }
}
