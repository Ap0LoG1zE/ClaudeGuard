using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClaudeGuard
{
    internal static class TransparentPolicy
    {
        // Read effective policy only. Neither open nor remove any system-wide firewall rule.
        internal const string Query = @"
$profiles=@(Get-NetFirewallProfile -PolicyStore ActiveStore)
if ($profiles.Count -ne 3 -or @($profiles | Where-Object { $_.Enabled -ne 'True' -or $_.AllowLocalFirewallRules -eq 'False' }).Count) {exit 5}
$rules=@(Get-NetFirewallRule -PolicyStore ActiveStore -Enabled True -Direction Outbound -Action Block |
    Where-Object { $_.DisplayName -match '^ClaudeGuard-(Lock|Block)-' })
foreach ($rule in $rules) {
    if ($rule.DisplayName -like 'ClaudeGuard-Block-*') {exit 6}
    if ($rule.PolicyStoreSource -ne 'PersistentStore' -or $rule.PolicyStoreSourceType -ne 'Local') {continue}
    if ($rule.Profile -ne 'Any' -or $rule.PrimaryStatus -ne 'OK') {continue}
    # A destination list or another narrowed rule cannot substitute for an application lock.
    if ($rule.RemoteDynamicKeywordAddresses -or $rule.PolicyAppId -or $rule.Platform) {continue}
    $app=$rule | Get-NetFirewallApplicationFilter
    if (!$app.Program -or $app.Program -eq 'Any' -or $app.Package) {continue}
    if ($registered -and $null -ne $extra -and $extra -notcontains $app.Program -and
        !$app.Program.StartsWith(([IO.Path]::GetDirectoryName($registered)+'\'),[StringComparison]::OrdinalIgnoreCase)) {continue}
    $addr=$rule | Get-NetFirewallAddressFilter
    $port=$rule | Get-NetFirewallPortFilter
    if ($port.DynamicTarget -and $port.DynamicTarget -ne 'Any') {continue}
    if ($addr.LocalAddress -ne 'Any' -or $addr.RemoteAddress -ne 'Any' -or
        $port.Protocol -ne 'Any' -or $port.LocalPort -ne 'Any' -or $port.RemotePort -ne 'Any') {continue}
    if (($rule|Get-NetFirewallServiceFilter).Service -ne 'Any' -or
        ($rule|Get-NetFirewallInterfaceFilter).InterfaceAlias -ne 'Any' -or
        ($rule|Get-NetFirewallInterfaceTypeFilter).InterfaceType -ne 'Any') {continue}
    $security=$rule|Get-NetFirewallSecurityFilter
    if (!$security -or $security.LocalUser -ne 'Any' -or $security.RemoteUser -ne 'Any' -or
        $security.RemoteMachine -ne 'Any') {continue}
    [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($app.Program))
}";

        static bool LocalExe(string file)
        {
            return !String.IsNullOrWhiteSpace(file) && file.Length > 3 && file[1] == ':' && file[2] == '\\'
                && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && String.Equals(Path.GetFullPath(file), file, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Accept(string desktop, string[] targets, string[] blocked, bool profilesEnabled, bool broadBlock)
        {
            if (!profilesEnabled || broadBlock || targets == null || blocked == null) return false;
            try
            {
                if (!LocalExe(desktop)) return false;
                string folder = Path.GetDirectoryName(desktop).TrimEnd('\\') + "\\";
                var covered = new HashSet<string>(blocked, StringComparer.OrdinalIgnoreCase);
                return folder.Length > 3 && targets.Contains(desktop, StringComparer.OrdinalIgnoreCase)
                    && targets.All(p => LocalExe(p) && p.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && covered.Contains(p));
            }
            catch (Exception) { return false; }
        }

        internal static void VerifyAll(TransparentConfig cfg, string[] paths)
        {
            Verify(cfg.Desktop, paths);
            if (cfg.HasExtras && (cfg.ExtraPaths.Length == 0 ||
                cfg.ExtraPaths.Any(p => !paths.Contains(p, StringComparer.OrdinalIgnoreCase))))
                throw new InvalidDataException("Codex 或 Claude Code 缺少专用出站封锁。");
        }

        internal static void Verify(string desktop, string[] paths)
        {
            var targets = Directory.GetFiles(Path.GetDirectoryName(desktop), "*.exe", SearchOption.AllDirectories);
            if (!Accept(desktop, targets, paths, true, false))
                throw new InvalidDataException("缺少覆盖当前 Desktop 安装目录的专用出站封锁。已停止，未修改其他程序的网络。");
        }
    }
}
