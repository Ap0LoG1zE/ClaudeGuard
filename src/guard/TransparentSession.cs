using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeGuard
{
    internal sealed class TransparentSession
    {
        readonly TransparentConfig cfg;
        Process service;
        string policy;
        DateTime modified;

        TransparentSession(TransparentConfig config) { cfg = config; }

        static string Execute(string exe, string args, int timeout, string nic)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args) {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            };
            if (nic != null) info.EnvironmentVariables["CG_INTERFACE"] = nic;
            using (var p = Process.Start(info))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(timeout))
                {
                    p.Kill();
                    throw new InvalidDataException("系统检查超时。");
                }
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
if (@(Get-NetAdapter -Physical | Where-Object { $_.Status -eq 'Up' -and $_.Name -eq $env:CG_INTERFACE }).Count -ne 1) {exit 2}
if (Get-NetFirewallRule -PolicyStore ActiveStore -Enabled True | Where-Object { $_.DisplayName -match '^ClaudeGuard-(Lock|Block)-' }) {exit 3}
$s=Get-CimInstance Win32_Service -Filter ""Name='ProxiFyreService'""
if ($s.State -ne 'Running' -or !$s.ProcessId) {exit 4}
$s.ProcessId
[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($s.PathName))";
            string id = Execute(@"WindowsPowerShell\v1.0\powershell.exe",
                "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                25000, cfg.InterfaceName);
            var lines = id.Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            service = Process.GetProcessById(Int32.Parse(lines[0]));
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
            if (service.HasExited || File.GetLastWriteTimeUtc(policy) != modified)
                throw new InvalidDataException("服务或规则已变化。");
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up &&
                n.Name.Equals(cfg.InterfaceName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("指定网卡已断开。");
            if (engine.HasExited || !TransparentPorts.Owned(engine.Id, cfg.Port))
                throw new InvalidDataException("Mihomo B 或监听端口失效。");
        }

        void ExitIP()
        {
            var ip = Execute("curl.exe", "-q --silent --fail --max-time 8 --proxy socks5h://127.0.0.1:" +
                cfg.Port + " https://api.ipify.org", 11000, null);
            if (ip != cfg.ExpectedExitIP) throw new InvalidDataException("实际出口与预期不一致。");
        }

        void Launch(Process engine)
        {
            using (var job = new TransparentJob())
            using (var app = job.Start(TransparentDesktop.Gate, "--cg-desktop \"" + cfg.Desktop + "\" " +
                cfg.Port + " launch", Path.GetDirectoryName(cfg.Desktop)))
            {
                Thread.Sleep(700);
                if (!job.Active) throw new InvalidDataException("Desktop 启动后立即退出。");
                var timer = Stopwatch.StartNew();
                Task check = null;
                while (job.Active)
                {
                    if (check != null && check.IsCompleted)
                    {
                        check.GetAwaiter().GetResult();
                        check = null;
                        timer.Restart();
                    }
                    if (check == null && timer.Elapsed.TotalSeconds >= 30)
                        check = Task.Run((Action)ExitIP);
                    Monitor(engine);
                    Thread.Sleep(500);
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
                    ExitIP();
                    Monitor(engine);
                    if (!checkOnly) Launch(engine);
                }
            }
            finally
            {
                File.Delete(file);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        internal static void Run(TransparentConfig cfg, bool checkOnly)
        {
            if (!File.Exists(TransparentDesktop.Gate))
                throw new InvalidDataException("请先执行 prepare。");
            if (!File.Exists(cfg.Desktop) || !File.Exists(cfg.Core))
                throw new InvalidDataException("请检查 Desktop 与 Mihomo B 安装路径。");
            if (Process.GetProcessesByName("Claude").Length != 0 ||
                Process.GetProcessesByName("ClaudeGuard").Length > 1 ||
                Process.GetProcessesByName("DesktopGate").Length != 0)
                throw new InvalidDataException("请先退出已有 Desktop 和 Guard 会话。");
            foreach (string key in Environment.GetEnvironmentVariables().Keys)
                if (key.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase) ||
                    new[] {"NODE_OPTIONS","NODE_USE_ENV_PROXY","MIHOMO_CONFIG","CLASH_HOME_DIR"}.Contains(key.ToUpperInvariant()))
                    Environment.SetEnvironmentVariable(key, null);

            var session = new TransparentSession(cfg);
            try
            {
                using (var gate = File.OpenRead(TransparentDesktop.Gate))
                {
                    if (gate.Length != new FileInfo(TransparentDesktop.Self).Length ||
                        !File.ReadAllBytes(TransparentDesktop.Gate).SequenceEqual(File.ReadAllBytes(TransparentDesktop.Self)))
                        throw new InvalidDataException("请重新执行 prepare。");
                    session.Inspect();
                    TransparentProbe.Verify(TransparentDesktop.Gate, cfg.Port);
                    session.StartCore(checkOnly);
                }
            }
            finally { if (session.service != null) session.service.Dispose(); }
        }
    }
}
