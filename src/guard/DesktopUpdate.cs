using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    // Only the registered package can authorize a migration. Custom installs stay pinned.
    internal sealed class DesktopUpdate
    {
        static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        static readonly Regex Package = new Regex(@"\A" + Regex.Escape(Path.Combine(Programs, "WindowsApps")) +
            @"\\Claude_([0-9]{1,5}(?:\.[0-9]{1,5}){3})_x64__pzs8sxrjxfjjc\\app\\Claude\.exe\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        string attempted;

        static Version PackageVersion(string path)
        {
            var match = Package.Match(path ?? "");
            Version v;
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out v) ||
                v.Major > 65535 || v.Minor > 65535 || v.Build > 65535 || v.Revision > 65535) return null;
            return v;
        }

        internal static bool IsManaged(string path) { return PackageVersion(path) != null; }

        internal static bool IsUpgrade(string oldPath, string newPath)
        {
            var before = PackageVersion(oldPath);
            var after = PackageVersion(newPath);
            return before != null && after != null && after > before;
        }

        internal static string Rewrite(string settingsJson, string newPath)
        {
            var previous = TransparentConfig.Parse(settingsJson);
            if (!IsUpgrade(previous.Desktop, newPath)) throw new InvalidDataException("Desktop 版本不符合升级条件。");
            var data = (Dictionary<string,object>)StrictJson.Parse(settingsJson);
            data["desktop"] = newPath;
            string result = new JavaScriptSerializer().Serialize(data);
            var next = TransparentConfig.Parse(result);
            if (next.Desktop != newPath || next.MihomoJson != previous.MihomoJson ||
                next.Core != previous.Core || next.ExpectedExitIP != previous.ExpectedExitIP)
                throw new InvalidDataException("配置复核失败。");
            return result;
        }

        const string Discover = @"
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$pkgs=@(Get-AppxPackage -Name Claude -PackageTypeFilter Main | Where-Object {
    $_.PackageFamilyName -eq 'Claude_pzs8sxrjxfjjc' -and !$_.IsDevelopmentMode -and
    $_.Status -eq 'Ok' -and $_.Architecture -eq 'X64' -and $_.Publisher -like 'CN=""Anthropic, PBC"",*'
})
if ($pkgs.Count -ne 1) {exit 11}
$registered=[IO.Path]::Combine($pkgs[0].InstallLocation,'app\Claude.exe')
if (![IO.File]::Exists($registered)) {exit 12}
";
        static string Encode(string value) { return Convert.ToBase64String(Encoding.Unicode.GetBytes(value)); }
        const string Shell = @"WindowsPowerShell\v1.0\powershell.exe";
        const string Options = "-NoProfile -NonInteractive -EncodedCommand ";
        // Runs before every elevated command. Only the trusted Windows PowerShell
        // home is used for module discovery; user-writable module paths are never
        // consulted and module auto-loading is disabled before explicit imports.
        const string ModuleGuard = @"
$env:PSModulePath=[IO.Path]::Combine($PSHOME,'Modules')
$PSModuleAutoLoadingPreference='None'
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
foreach($m in 'Microsoft.PowerShell.Management','Microsoft.PowerShell.Utility','Microsoft.PowerShell.Security','CimCmdlets','NetSecurity','Appx'){
Import-Module -Name ([IO.Path]::Combine($PSHOME,'Modules\'+$m+'\'+$m+'.psd1')) -ErrorAction Stop
}
[IO.Directory]::SetCurrentDirectory($PSHOME)
Set-Location -LiteralPath $PSHOME
";

        internal static string Registered()
        {
            string output = TransparentSession.Execute(Shell, Options + Encode(Discover +
                "[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($registered))"), 15000, "");
            var path = Encoding.Unicode.GetString(Convert.FromBase64String(output));
            if (!IsManaged(path)) throw new InvalidDataException("无法核对 Desktop 安装位置。");
            return path;
        }

        static string BuildDiscoveryScript(TransparentConfig cfg, bool inventory, bool includeLocks)
        {
            StringBuilder script = new StringBuilder();
            script.Append(Discover);
            if (inventory) script.Append(CodexPackage.DiscoveryInventory(cfg));
            script.Append("('CG-REG:'+[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($registered)))\r\n");
            if (inventory)
                script.Append("('CG-EXTRA:'+[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes(($extra -join '|'))))\r\n");
            else
                script.Append("'CG-EXTRA:'\r\n");
            if (includeLocks)
            {
                script.Append("'CG-LOCKS-BEGIN'\r\n");
                script.Append(TransparentPolicy.Query);
                script.Append("\r\n'CG-LOCKS-END'\r\n");
            }
            return script.ToString();
        }

        static void ParseDiscoveryResult(string output, bool expectLocks, out string registered,
            out string extraEncoded, out string[] lockPaths)
        {
            string[] lines = (output ?? "").Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2 || !lines[0].StartsWith("CG-REG:", StringComparison.Ordinal) ||
                !lines[1].StartsWith("CG-EXTRA:", StringComparison.Ordinal))
                throw new InvalidDataException("无法核对 Desktop 安装位置。");
            try
            {
                registered = Encoding.Unicode.GetString(Convert.FromBase64String(lines[0].Substring(7)));
            }
            catch (Exception)
            {
                throw new InvalidDataException("无法核对 Desktop 安装位置。");
            }
            extraEncoded = lines[1].Substring(9);
            lockPaths = null;
            int cursor = 2;
            if (cursor < lines.Length && lines[cursor] == "CG-LOCKS-BEGIN")
            {
                int end = cursor + 1;
                while (end < lines.Length && lines[end] != "CG-LOCKS-END") end++;
                if (end >= lines.Length) throw new InvalidDataException("无法核对 Windows 常驻防火墙规则。");
                List<string> locked = new List<string>();
                for (int i = cursor + 1; i < end; i++)
                {
                    try
                    {
                        locked.Add(Encoding.Unicode.GetString(Convert.FromBase64String(lines[i])));
                    }
                    catch (Exception)
                    {
                        throw new InvalidDataException("无法核对 Windows 常驻防火墙规则。");
                    }
                }
                lockPaths = locked.ToArray();
                cursor = end + 1;
            }
            if (cursor != lines.Length || (expectLocks && lockPaths == null))
                throw new InvalidDataException("无法核对 Windows 常驻防火墙规则。");
        }

        internal static string CheckRegistration(string path)
        {
            if (!IsManaged(path)) return "";
            return Discover + "if ($registered -ne [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" +
                Encode(path) + "'))) {exit 13}\r\n";
        }

        // Only the service policy is read as administrator. Never pass credentials,
        // user-writable script paths or an executable selected by settings to UAC.
        const string LocateService = @"
$service=Get-CimInstance Win32_Service -Filter ""Name='ProxiFyreService'""
$dir=[IO.Path]::Combine([Environment]::GetFolderPath('ProgramFiles'),'ProxiFyre')
if ($service.PathName.Trim('""') -ne [IO.Path]::Combine($dir,'ProxiFyre.exe')) {exit 14}
$file=[IO.Path]::Combine($dir,'app-config.json')
";
        const string CheckService = LocateService + @"
if ((Get-Item -LiteralPath $file).Attributes -band [IO.FileAttributes]::ReparsePoint) {exit 15}
if ((Get-FileHash -LiteralPath $file).Hash -ne $expected) {exit 16}
";
        // Independent of the proxy and of process polling. Keep existing locks
        // throughout an upgrade and never remove someone else's firewall rule.
        const string InstallLocks = @"
$targets=[IO.Directory]::GetFiles([IO.Path]::GetDirectoryName($registered),'*.exe','AllDirectories')
if ($targets -notcontains $registered) {exit 17}
$targets=@($targets)+@($extra)
function Read-GuardLocks {
    & {
" + TransparentPolicy.Query + @"
    } | ForEach-Object { [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($_)) }
}
$covered=@(Read-GuardLocks)
$sha=[Security.Cryptography.SHA1]::Create()
foreach ($target in $targets) {
    if ($covered -contains $target) {continue}
    $key=[Text.Encoding]::UTF8.GetBytes('direct-lock:'+$target.ToLowerInvariant())
    $name='ClaudeGuard-Lock-'+[BitConverter]::ToString($sha.ComputeHash($key),0,5).Replace('-','')
    New-NetFirewallRule -PolicyStore PersistentStore -DisplayName $name -Program $target -Direction Outbound -Profile Any -Protocol Any -RemoteAddress Any -Action Block -Enabled True | Out-Null
}
$covered=@(Read-GuardLocks)
foreach ($target in $targets) {if ($covered -notcontains $target) {exit 18}}
";
        const string SwapPolicy = @"
if ((Get-FileHash -LiteralPath $file).Hash -ne $expected) {exit 16}
$backup=$file+'.'+[Guid]::NewGuid().ToString('N')
$tmp=$backup+'.tmp'
try {
    [IO.File]::WriteAllBytes($tmp,$replacement)
    Stop-Service ProxiFyreService
    if ((Get-FileHash -LiteralPath $file).Hash -ne $expected) {throw 'changed'}
    [IO.File]::Replace($tmp,$file,$backup)
    Start-Service ProxiFyreService
    (Get-Service ProxiFyreService).WaitForStatus('Running',[TimeSpan]::FromSeconds(15))
} catch {
    if ([IO.File]::Exists($backup)) {
        Stop-Service ProxiFyreService -ErrorAction SilentlyContinue
        [IO.File]::Replace($backup,$file,$tmp)
    }
    Start-Service ProxiFyreService
    exit 19
} finally { [IO.File]::Delete($tmp) }
[IO.File]::Delete($backup)
exit 0
";
        // Pass only compressed policy data, never node credentials or a script file.
        internal static string ServicePayload(TransparentConfig cfg)
        {
            var bytes = TransparentDesktop.Utf8.GetBytes(TransparentDesktop.Rules(cfg));
            using (var buffer = new MemoryStream())
            {
                using (var zip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionMode.Compress, true))
                    zip.Write(bytes, 0, bytes.Length);
                return "$buf=[IO.MemoryStream]::new()\n$gz=[IO.Compression.GZipStream]::new([IO.MemoryStream]::new([Convert]::FromBase64String('" +
                    Convert.ToBase64String(buffer.ToArray()) + "')),[IO.Compression.CompressionMode]::Decompress)\n" +
                    "$gz.CopyTo($buf)\n$gz.Dispose()\n$replacement=$buf.ToArray()\n$buf.Dispose()\n";
            }
        }

        internal static string InitialScript(TransparentConfig cfg)
        {
            if (!IsManaged(cfg.Desktop)) throw new InvalidDataException("请先安装正式版 Claude Desktop。");
            return CheckRegistration(cfg.Desktop) + CodexPackage.Check(cfg) + ServicePayload(cfg) + LocateService + @"
if ($service.State -ne 'Stopped' -or (Test-Path -LiteralPath $file)) {exit 15}
if ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint) {exit 15}
" + InstallLocks + @"
$tmp=$file+'.'+[Guid]::NewGuid().ToString('N')
try {
    [IO.File]::WriteAllBytes($tmp,$replacement)
    [IO.File]::Move($tmp,$file)
} finally { [IO.File]::Delete($tmp) }
Start-Service ProxiFyreService
(Get-Service ProxiFyreService).WaitForStatus('Running',[TimeSpan]::FromSeconds(15))
exit 0
";
        }

        // Recovery never writes or replaces app-config.json. It only proves that
        // the interrupted initialization is still byte-for-byte the same file,
        // then starts the dedicated service; locks are checked by the caller.
        internal static string RecoveryScript(TransparentConfig cfg, byte[] existingPolicy)
        {
            if (!IsManaged(cfg.Desktop)) throw new InvalidDataException("Desktop 安装位置不受支持。");
            if (existingPolicy == null || existingPolicy.Length == 0) throw new InvalidDataException("缺少待恢复的专用代理规则。");
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(existingPolicy)).Replace("-", "");
            return CheckRegistration(cfg.Desktop) + CodexPackage.Check(cfg) + "$expected='" + hash + "'\r\n" + CheckService + @"
if ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint) {exit 15}
$svc=Get-Service ProxiFyreService
if ($svc.Status -eq 'StartPending') { $svc.WaitForStatus('Running',[TimeSpan]::FromSeconds(15)); $svc.Refresh() }
if ($svc.Status -eq 'Stopped') {
    Start-Service ProxiFyreService
    $svc.WaitForStatus('Running',[TimeSpan]::FromSeconds(15))
}
if ($svc.Status -ne 'Running') {exit 20}
exit 0
";
        }

        internal static void FinishRecovery(string policy, string marker, byte[] verified)
        {
            if (!SameBytes(File.ReadAllBytes(policy), verified))
                throw new InvalidDataException("恢复期间专用代理规则已变化，未清理初始化标记。");
            File.Delete(marker);
        }

        static bool SameBytes(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }

        internal static string Script(TransparentConfig cfg, byte[] original)
        {
            if (!IsManaged(cfg.Desktop)) throw new InvalidDataException("Desktop 安装位置不受支持。");
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(original)).Replace("-", "");
            return CheckRegistration(cfg.Desktop) + CodexPackage.Check(cfg) + "$expected='" + hash + "'\r\n" +
                ServicePayload(cfg) + CheckService + InstallLocks + SwapPolicy;
        }

        void Synchronize(TransparentConfig next, byte[] original)
        {
            string identity = TransparentDesktop.Rules(next);
            if (attempted == identity)
                throw new InvalidDataException("更新未授权或同步失败，请检查运行日志并重启 Guard。");
            attempted = identity;
            Elevate(original == null ? LockScript(next) : Script(next, original));
        }

        internal static string LockScript(TransparentConfig cfg)
        {
            if (!IsManaged(cfg.Desktop)) throw new InvalidDataException("仅支持已注册的 Claude Desktop。");
            return CheckRegistration(cfg.Desktop) + CodexPackage.Check(cfg) + InstallLocks + "exit 0";
        }

        static string[] ReadLocks(TransparentConfig cfg)
        {
            string covered = TransparentSession.Execute(Shell, Options + Encode(CheckRegistration(cfg.Desktop) +
                CodexPackage.Check(cfg) + "$ErrorActionPreference='Stop'\r\n" + TransparentPolicy.Query), 30000, "");
            return Array.ConvertAll(covered.Split(new[] {'\r','\n'}, StringSplitOptions.RemoveEmptyEntries),
                line => Encoding.Unicode.GetString(Convert.FromBase64String(line)));
        }

        static void VerifyLocks(TransparentConfig cfg)
        {
            TransparentPolicy.VerifyAll(cfg, ReadLocks(cfg));
        }

        // Failure to query Windows is not evidence that a rule is missing.
        // Only a successful inventory can trigger a repair.
        internal static bool RepairLocks(TransparentConfig cfg, Func<string[]> read, Action install)
        {
            var existing = read();
            try { TransparentPolicy.VerifyAll(cfg, existing); }
            catch (InvalidDataException)
            {
                install();
                TransparentPolicy.VerifyAll(cfg, read());
                return true;
            }
            return false;
        }

        internal static string CheckLocks(TransparentConfig cfg, bool install)
        {
            if (!IsManaged(cfg.Desktop) || !String.Equals(cfg.Desktop, Registered(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请先同步 Claude Desktop 的安装路径。");
            if (install) RepairLocks(cfg, () => ReadLocks(cfg), () => Elevate(LockScript(cfg)));
            else VerifyLocks(cfg);
            return "已核实常驻出站封锁。Claude Desktop 已覆盖，Codex " +
                (cfg.ProtectCodex ? "已覆盖" : "未选择") + "，Claude Code " +
                (cfg.ProtectClaudeCode ? "已覆盖" : "未选择") + "，Antigravity " +
                (cfg.ProtectAntigravity ? "已覆盖" : "未选择") + "。未启动代理或目标程序。";
        }

        static void Elevate(string script)
        {
            string command = Options + Encode(ModuleGuard + script);
            if (command.Length > 31000) throw new InvalidDataException("附加程序版本过多，未修改系统。");
            string home = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0");
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, Shell),
                command) {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = home
            };
            try
            {
                using (var process = Process.Start(info))
                {
                    process.WaitForExit();
                    if (process.ExitCode != 0)
                        throw new InvalidDataException("新版防护规则同步失败，代码 " + process.ExitCode + "。");
                }
            }
            catch (Win32Exception) { throw new InvalidDataException("新版防护未获授权，请重启 Guard 重试。"); }
        }

        static void Save(string file, string text, string expected)
        {
            string tmp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream, TransparentDesktop.Utf8)) writer.Write(text);
                if (expected != null && TransparentDesktop.Read(file) != expected)
                    throw new InvalidDataException("配置已变更，正在重新读取。");
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
            }
            finally { File.Delete(tmp); }
        }

        // A migration may replace only our own single-proxy policy. Other apps,
        // endpoints, exclusion lists and transport settings are never overwritten.
        internal static bool Owned(TransparentConfig current, object policy)
        {
            try
            {
                var root = (Dictionary<string, object>)policy;
                var proxy = (Dictionary<string, object>)((object[])root["proxies"])[0];
                var apps = (object[])proxy["appNames"];
                string desktop = (string)apps[0];
                if (!String.Equals(desktop, current.Desktop, StringComparison.OrdinalIgnoreCase) &&
                    !IsUpgrade(desktop, current.Desktop)) return false;
                string[] paths = apps.Cast<string>().Skip(1).ToArray();
                if (!CodexPackage.ValidPaths(paths)) return false;
                var expected = (Dictionary<string, object>)StrictJson.Parse(
                    TransparentDesktop.RulesFor(current, paths, desktop));
                // A changed local port must migrate ProxiFyre together with the WFP allowlist.
                string oldEndpoint = (string)proxy["socks5ProxyEndpoint"];
                var match = Regex.Match(oldEndpoint, @"\A127\.0\.0\.1:([1-9][0-9]{3,4})\z");
                int previous;
                if (!match.Success || !Int32.TryParse(match.Groups[1].Value, out previous) ||
                    previous < 1024 || previous > 65535) return false;
                var prior = (Dictionary<string, object>)((object[])expected["proxies"])[0];
                prior["socks5ProxyEndpoint"] = oldEndpoint;
                if (TransparentDesktop.Equal(policy, expected)) return true;
                // Before the upstream-loop fix Guard wrote an empty exclusion list.
                // Require an exact match for every other field before migration.
                expected["excludes"] = new object[0];
                return TransparentDesktop.Equal(policy, expected);
            }
            catch (Exception) { return false; }
        }

        void EnsureLocks(TransparentConfig next, CancellationToken token, IProgress<string> progress, string[] prefetchedLocks)
        {
            bool firstRead = true;
            bool repaired = RepairLocks(next, delegate {
                if (firstRead && prefetchedLocks != null)
                {
                    firstRead = false;
                    return prefetchedLocks;
                }
                return ReadLocks(next);
            }, delegate {
                token.ThrowIfCancellationRequested();
                progress.Report("正在补齐 Windows 防火墙规则…");
                Synchronize(next, null);
            });
            if (repaired) GuardLog.Write("Missing persistent locks restored and verified.");
            attempted = null;
        }

        internal TransparentConfig Refresh(TransparentConfig current, CancellationToken token, IProgress<string> progress,
            out TransparentSession prepared, bool knownPathChange, string inspectedSource, string[] verifiedPaths)
        {
            prepared = null;
            if (!IsManaged(current.Desktop))
            {
                if (current.HasExtras) throw new InvalidDataException("附加防护需要已注册的 Claude Desktop。");
                return current;
            }
            Stopwatch timer = Stopwatch.StartNew();
            long lastMark = 0;
            Action<string> timing = delegate(string phase) {
                long now = timer.ElapsedMilliseconds;
                long delta = now - lastMark;
                lastMark = now;
                GuardLog.Write("Desktop update timing: " + phase + " deltaMs=" + delta + " totalMs=" + now);
            };
            string settings = Path.Combine(TransparentDesktop.Root, "settings.json");
            string source = TransparentDesktop.Read(settings);
            current = TransparentConfig.Parse(source);
            timing("settings");
            string policy = Path.Combine(Programs, "ProxiFyre", "app-config.json");
            string marker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ClaudeGuard.initial");
            bool freshStart = File.Exists(marker) && GuardPaths.PortableRuntime != null && !File.Exists(policy);
            // A migration necessarily audits locks after synchronizing. On a known path
            // change avoid prefetching the stale set. EnsureLocks reads on demand if needed.
            bool includeLocks = !freshStart && !knownPathChange && File.Exists(current.Desktop);
            bool inventory = IsManaged(current.Desktop) && CodexPackage.DiscoveryRequired(current);
            token.ThrowIfCancellationRequested();
            int discoveryTimeout = inventory ? 45000 : (includeLocks ? 30000 : 15000);
            string registered, extraEncoded = null;
            string[] prefetchedLocks = null;
            // Reuse only the registration and signed inventory from this startup.
            // Locks are read on demand, and both elevation and final audit check paths again.
            bool reuse = verifiedPaths != null && source == inspectedSource && !File.Exists(marker) &&
                File.Exists(current.Desktop) && verifiedPaths.All(File.Exists);
            if (reuse) registered = current.Desktop;
            else
            {
                string discovered = TransparentSession.Execute(Shell, Options +
                    Encode(BuildDiscoveryScript(current, inventory, includeLocks)), discoveryTimeout, "");
                ParseDiscoveryResult(discovered, includeLocks, out registered, out extraEncoded, out prefetchedLocks);
            }
            if (!IsManaged(registered)) throw new InvalidDataException("无法核对 Desktop 安装位置。");
            timing(reuse ? "discovery reused" : "discovery combined extras=" + (inventory ? 1 : 0) + " locks=" + (includeLocks ? 1 : 0));
            bool changed = !String.Equals(current.Desktop, registered, StringComparison.OrdinalIgnoreCase);
            string rewritten = changed ? Rewrite(source, registered) : source;
            var next = changed ? TransparentConfig.Parse(rewritten) : current;
            if (reuse) CodexPackage.ApplyInventory(next, verifiedPaths);
            else if (inventory) CodexPackage.ApplyDiscovery(next, extraEncoded);
            else CodexPackage.Discover(next);
            timing("rewrite-inventory");
            string rules = TransparentDesktop.Rules(next);
            object desired = StrictJson.Parse(rules);
            token.ThrowIfCancellationRequested();
            progress.Report("正在核对 Windows 常驻防火墙规则…");
            bool initializationPending = File.Exists(marker) && GuardPaths.PortableRuntime != null;
            bool freshInitialized = false;
            // Only an installer-provisioned dedicated service may receive its first policy.
            if (initializationPending && !File.Exists(policy))
            {
                string identity = rules;
                if (attempted == identity) throw new InvalidDataException("初始化未完成，请检查专用服务并重启 Guard。");
                attempted = identity;
                progress.Report("首次配置专用服务和常驻封锁…");
                try
                {
                    Elevate(InitialScript(next));
                    VerifyLocks(next);
                    if (!TransparentDesktop.Equal(StrictJson.Parse(TransparentDesktop.Read(policy)), desired))
                        throw new InvalidDataException("初始化规则复核失败。");
                    File.Delete(marker);
                    initializationPending = false;
                    attempted = null;
                    freshInitialized = true;
                    timing("initial-sync");
                }
                catch
                {
                    // Once Move has happened the next pass must enter recovery, not repeat fresh provisioning.
                    if (File.Exists(policy)) attempted = null;
                    throw;
                }
            }
            byte[] original;
            object actual;
            try
            {
                original = File.ReadAllBytes(policy);
                actual = StrictJson.Parse(TransparentDesktop.Utf8.GetString(original).TrimStart('\uFEFF'));
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
                    e is DecoderFallbackException)) throw;
                EnsureLocks(next, token, progress, prefetchedLocks);
                timing("locks");
                throw new InvalidDataException("已核对常驻封锁，无法读取专用代理规则。");
            }
            timing("policy-read");
            // Resume a completed system migration if Guard was interrupted before local commit.
            if (!TransparentDesktop.Equal(actual, desired))
            {
                if (!Owned(next, actual))
                {
                    EnsureLocks(next, token, progress, prefetchedLocks);
                    timing("locks");
                    throw new InvalidDataException("专用代理规则与原配置不一致，已停止自动迁移。");
                }
                progress.Report("正在同步应用路径和防护规则…");
                Synchronize(next, original);
                timing("sync");
                token.ThrowIfCancellationRequested();
                prepared = TransparentSession.VerifyMigration(next);
                timing("verify");
            }
            else
            {
                if (initializationPending)
                {
                    RecoverInitialization(next, original, rules, policy, marker, token, progress, prefetchedLocks);
                    timing("recovery");
                }
                else if (!freshInitialized)
                {
                    EnsureLocks(next, token, progress, prefetchedLocks);
                    timing("locks");
                }
                if (!changed && TransparentDesktop.Read(settings) == source)
                {
                    timing("complete-unchanged");
                    return next;
                }
            }
            token.ThrowIfCancellationRequested();
            if (!TransparentDesktop.Equal(StrictJson.Parse(TransparentDesktop.Read(policy)), desired))
                throw new InvalidDataException("新版代理规则复核失败。");
            token.ThrowIfCancellationRequested();
            if (initializationPending && File.Exists(marker)) File.Delete(marker);
            Save(Path.Combine(TransparentDesktop.Root,"app-config.json"), rules, null);
            if (changed) Save(settings, rewritten, source);
            else if (TransparentDesktop.Read(settings) != source) throw new InvalidDataException("设置已变化，正在重读。");
            attempted = null;
            timing("commit");
            GuardLog.Write("Desktop update: rules verified, local configuration committed.");
            return next;
        }

        void RecoverInitialization(TransparentConfig next, byte[] interrupted, string identity, string policy, string marker,
            CancellationToken token, IProgress<string> progress, string[] prefetchedLocks)
        {
            if (attempted == identity) throw new InvalidDataException("初始化恢复未完成，请检查专用服务并重启 Guard。");
            try
            {
                token.ThrowIfCancellationRequested();
                progress.Report("正在恢复首次配置并核实常驻封锁…");
                // Read-only when complete; a missing lock may only be added, never removed or overwritten.
                EnsureLocks(next, token, progress, prefetchedLocks);
                token.ThrowIfCancellationRequested();
                attempted = identity;
                progress.Report("正在启动专用服务并恢复首次初始化…");
                Elevate(RecoveryScript(next, interrupted));
                token.ThrowIfCancellationRequested();
                VerifyLocks(next);
                // Check the policy and locks again after the service started, immediately before consuming the marker.
                FinishRecovery(policy, marker, interrupted);
                attempted = null;
                GuardLog.Write("Initial provisioning recovered: policy unchanged and persistent locks verified.");
            }
            catch
            {
                // Keep the identity pinned after a failed recovery; a fresh Guard process may retry.
                attempted = identity;
                throw;
            }
        }
    }
}
