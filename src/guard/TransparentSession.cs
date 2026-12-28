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
        internal const string Ready = "Desktop 已启动，正在监测服务、监听端口和代理出口。";
        CancellationToken cancel;
        IProgress<string> progress;
        void Stage(string text)
        {
            cancel.ThrowIfCancellationRequested();
            if (progress != null) progress.Report(text);
        }


        Func<CancellationToken, Task<bool>> confirm;
        int servicePid;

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

        static string Execute(string exe, string args, int timeout, string nic)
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
                if (nic != null && p.ExitCode == 2) throw new InvalidDataException("指定的物理网卡未连接。");
                if (nic != null && p.ExitCode == 5) throw new InvalidDataException("防火墙配置未启用或未使用本地规则，无法保证断网保护。");
                if (nic != null && p.ExitCode == 6) throw new InvalidDataException("存在旧版临时阻断规则，请先停止旧版守护。");
                if (nic != null && p.ExitCode == 4) throw new InvalidDataException("请先启动专用 ProxiFyre 服务。");
                if (p.ExitCode != 0 || !output.Wait(1000))
                    throw new InvalidDataException(nic == null ? "出口请求失败。" : "请检查物理网卡、旧版防火墙规则和 ProxiFyre 服务。");
                return output.Result.Trim();
            }
        }

        void Inspect()
        {
            // Pass the user-supplied adapter name as data, never as PowerShell code.
            const string script = @"
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
if (@(Get-NetAdapter -Physical | Where-Object { $_.Status -eq 'Up' -and $_.Name -eq $env:CG_INTERFACE }).Count -ne 1) {exit 2}
$s=Get-CimInstance Win32_Service -Filter ""Name='ProxiFyreService'""
if ($s.State -ne 'Running' -or !$s.ProcessId) {exit 4}
$s.ProcessId
[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($s.PathName))
" + TransparentPolicy.Query;
            string id = Execute(@"WindowsPowerShell\v1.0\powershell.exe",
                "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                25000, cfg.InterfaceName);
            var lines = id.Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2) throw new InvalidDataException("无法核对服务和防火墙状态。");
            TransparentPolicy.Verify(cfg.Desktop, lines.Skip(2).Select(line => Encoding.Unicode.GetString(Convert.FromBase64String(line))).ToArray());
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
            if (!ServiceRunning() || File.GetLastWriteTimeUtc(policy) != modified)
                throw new InvalidDataException("服务或规则已变化。");
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up &&
                n.Name.Equals(cfg.InterfaceName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("指定网卡已断开。");
            if (engine.HasExited || !TransparentPorts.Owned(engine.Id, cfg.Port))
                throw new InvalidDataException("Mihomo B 或监听端口失效。");
        }

        void ExitIP()
        {
            string args = "-q --silent --fail --max-time 8 --proxy socks5h://127.0.0.1:" + cfg.Port + " ";
            DateTimeOffset before = DateTimeOffset.UtcNow;
            string response = Execute("curl.exe",args + "--include https://api.ipify.org",11000,null);
            string ip = TransparentEnvironment.ReadTimedResponse(response,before,DateTimeOffset.UtcNow);
            string observed = TransparentConfig.CheckExpectedExitIP(ip);
            if (observed != cfg.ExpectedExitIP) throw new InvalidDataException("实际出口与预期不一致。");
            TransparentEnvironment.VerifyRegion(observed, url => Execute("curl.exe",args + url,11000,null));
            TransparentEnvironment.CheckLocal();
        }

        bool Approved(Process engine)
        {
            if (confirm == null) return true; // Explicit command-line start only.
            Stage("检查通过，等待确认启动 Claude Desktop");
            using (var pending = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                try
                {
                    var result = confirm(pending.Token);
                    while (!result.IsCompleted)
                    {
                        cancel.ThrowIfCancellationRequested();
                        Monitor(engine);
                        cancel.WaitHandle.WaitOne(250);
                    }
                    return result.GetAwaiter().GetResult();
                }
                finally { pending.Cancel(); }
            }
        }

        void Recheck()
        {
            // A fresh snapshot must not replace the session's pinned service identity or policy.
            var current = new TransparentSession(cfg);
            current.Inspect();
            if (current.servicePid != servicePid || current.modified != modified || current.policy != policy)
                throw new InvalidDataException("服务或策略已变化。");
            ExitIP();
        }

        void Launch(Process engine)
        {
            using (var job = new TransparentJob())
            using (var app = job.Start(TransparentDesktop.Gate, "--cg-desktop \"" + cfg.Desktop + "\" " +
                cfg.Port + " launch", Path.GetDirectoryName(cfg.Desktop)))
            {
                Thread.Sleep(700);
                if (!job.Active) throw new InvalidDataException("Desktop 启动后立即退出。");
                Stage(Ready);
                var timer = Stopwatch.StartNew();
                Task check = null;
                while (job.Active)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (check != null && check.IsCompleted)
                    {
                        check.GetAwaiter().GetResult();
                        check = null;
                        timer.Restart();
                    }
                    if (check == null && timer.Elapsed.TotalSeconds >= 30)
                        check = Task.Run((Action)Recheck);
                    Monitor(engine);
                    cancel.WaitHandle.WaitOne(500);
                }
            }
        }

        void StartCore(bool checkOnly)
        {
            var dir = Path.Combine(TransparentDesktop.Root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "config.yaml");
            try
            {
                File.WriteAllText(file, cfg.MihomoJson, TransparentDesktop.Utf8);
                string args = "-d \"" + dir + "\" -f \"" + file + "\"";
                using (var test = new TransparentJob())
                using (var p = test.Start(cfg.Core, args + " -t", dir))
                    if (!p.WaitForExit(10000) || p.ExitCode != 0)
                        throw new InvalidDataException("Mihomo B 配置检查失败。");
                using (var job = new TransparentJob())
                using (var engine = job.Start(cfg.Core, args, dir))
                {
                    for (int i = 0; i < 60 && !engine.HasExited && !TransparentPorts.Owned(engine.Id, cfg.Port); i++)
                        Thread.Sleep(150);
                    Monitor(engine);
                    File.Delete(file);
                    Stage("正在核对出口、时钟、时区和浏览器环境…");
                    ExitIP();
                    Monitor(engine);
                    cancel.ThrowIfCancellationRequested();
                    if (!checkOnly)
                    {
                        if (!Approved(engine)) return;
                        Stage("正在复核代理和环境…");
                        Recheck();
                        Monitor(engine);
                        cancel.ThrowIfCancellationRequested();
                        Launch(engine);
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

        internal static void Run(TransparentConfig cfg, bool checkOnly, CancellationToken token = default(CancellationToken), IProgress<string> progress = null, Func<CancellationToken, Task<bool>> confirm = null)
        {
            if (cfg.ExpectedExitIP == null) throw new InvalidDataException("请先确认出口地址。");
            if (TransparentDesktop.Admin()) throw new InvalidDataException("请使用普通用户运行。");
            if (!File.Exists(TransparentDesktop.Gate))
                throw new InvalidDataException("请先执行 prepare。");
            if (!File.Exists(cfg.Desktop) || !File.Exists(cfg.Core))
                throw new InvalidDataException("请检查 Desktop 与 Mihomo B 安装路径。");
            if (Process.GetProcessesByName("Claude").Length != 0 ||
                Process.GetProcessesByName("ClaudeGuard").Length > 1 ||
                Process.GetProcessesByName("DesktopGate").Length != 0)
                throw new InvalidDataException("请先退出已有 Desktop 和 Guard 会话。");
            var session = new TransparentSession(cfg) { cancel = token, progress = progress, confirm = confirm };
            try
            {
                using (var gate = File.OpenRead(TransparentDesktop.Gate))
                {
                    if (gate.Length != new FileInfo(TransparentDesktop.Self).Length ||
                        !File.ReadAllBytes(TransparentDesktop.Gate).SequenceEqual(File.ReadAllBytes(TransparentDesktop.Self)))
                        throw new InvalidDataException("请重新执行 prepare。");
                    session.Stage("检查物理网卡、防火墙和 ProxiFyre 服务…");
                    session.Inspect();

                    session.Stage("正在探测 DesktopGate 子进程 TCP / UDP…");
                    TransparentProbe.Verify(TransparentDesktop.Gate, cfg.Port);
                    session.Stage("正在启动独立 Mihomo 并核对监听端口…");
                    session.StartCore(checkOnly);
                }
            }
            catch (InvalidDataException) { throw; }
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
