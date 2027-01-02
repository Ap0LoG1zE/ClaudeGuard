using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeGuard
{
    internal static class CodexPackage
    {
        const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        static readonly string Apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        static readonly string Cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"OpenAI\Codex\bin");
        internal static readonly string Code = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Claude-Data\claude_pzs8sxrjxfjjc\claude-code");
        static readonly Regex Root = new Regex(@"\A" + Regex.Escape(Apps) +
            @"\\OpenAI\.Codex_([0-9]{1,5}(?:\.[0-9]{1,5}){3})_x64__2p2nqsd0c76g0\z", Options);

        internal static string[] Resolve(string installLocation, string entry)
        {
            var match = Root.Match(installLocation ?? "");
            Version version;
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out version) ||
                version.Major > 65535 || version.Minor > 65535 || version.Build > 65535 || version.Revision > 65535 ||
                !Regex.IsMatch(entry ?? "", @"\Aapp[\\/](ChatGPT|Codex)\.exe\z", Options))
                throw new InvalidDataException("Codex 包位置或启动入口不符合要求。");
            return new[] { Path.Combine(installLocation, entry.Replace('/', '\\')),
                Path.Combine(installLocation, @"app\resources\codex.exe") };
        }

        // Only accept inventory from the current user's registered package and
        // Anthropic-signed native Claude Code builds. Never scan PATH for names.
        const string FindCodex = @"
$installed=@(Get-AppxPackage -Name OpenAI.Codex -PackageTypeFilter Main)
if ($installed.Count -or !$autoCodex) {
$p=@($installed | Where-Object {
    $_.PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0' -and !$_.IsDevelopmentMode -and
    $_.Status -eq 'Ok' -and $_.Architecture -eq 'X64' -and $_.Publisher -eq 'CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B'
})
if ($p.Count -ne 1) {exit 21}
$app=@((Get-AppxPackageManifest -Package $p[0]).Package.Applications.Application | Where-Object Id -eq App)
if ($app.Count -ne 1 -or $app[0].Executable -notmatch '\Aapp[\\/](ChatGPT|Codex)\.exe\z') {exit 21}
$extra+=[IO.Path]::Combine($p[0].InstallLocation,$app[0].Executable.Replace('/','\'))
$extra+=[IO.Path]::Combine($p[0].InstallLocation,'app\resources\codex.exe')
$launcher=[IO.Path]::Combine($p[0].InstallLocation,'app\Codex.exe')
if ($extra -notcontains $launcher -and [IO.File]::Exists($launcher)) { $extra+=$launcher }
$bin=[IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'),'OpenAI\Codex\bin')
if ([IO.Directory]::Exists($bin)) {
 foreach ($d in [IO.Directory]::GetDirectories($bin) | Sort-Object) {
  $cli=[IO.Path]::Combine($d,'codex.exe')
  if ([IO.Path]::GetFileName($d) -notmatch '^[0-9a-f]{16}$' -or ![IO.File]::Exists($cli)) {continue}
  if (([IO.File]::GetAttributes($d) -bor [IO.File]::GetAttributes($cli)) -band 1024) {exit 21}
  $s=Get-AuthenticodeSignature -LiteralPath $cli
  if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notlike 'CN=""OpenAI OpCo, LLC"",*') {exit 21}
  $extra+=$cli
 }
}
}
";
        const string FindCode = @"
Import-Module -Name ([IO.Path]::Combine($PSHOME,'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1')) -ErrorAction Stop
$codeRoot=[IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'),'Claude-Data\claude_pzs8sxrjxfjjc\claude-code')
$builds=@(Get-ChildItem -LiteralPath $codeRoot -Directory -ErrorAction SilentlyContinue | Where-Object {
    $_.Name -match '\A[0-9]+(\.[0-9]+){2,3}\z' -and !($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
} | Sort-Object { [version]$_.Name } -Descending)
$found=0
foreach ($build in $builds) {
    foreach ($folder in (Get-ChildItem -LiteralPath $build.FullName -Directory | Sort-Object Name)) {
        if ($folder.Name -notmatch '\A[0-9a-f]{12}\z' -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {continue}
        $exe=[IO.Path]::Combine($folder.FullName,'claude.exe')
        if (![IO.File]::Exists($exe)) {continue}
        if ((Get-Item -LiteralPath $exe).Attributes -band [IO.FileAttributes]::ReparsePoint) {exit 22}
        $sig=Get-AuthenticodeSignature -LiteralPath $exe
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike 'CN=""Anthropic, PBC"",*') {exit 22}
        $extra+=$exe
        $found++
    }
}
if (!$found -and (!$autoCode -or $builds.Count)) {exit 22}
";

        static string[] Queries(TransparentConfig cfg)
        {
            return new[] {
                cfg.ProtectCodex || cfg.AutoCodex ? FindCodex : "",
                cfg.ProtectClaudeCode || cfg.AutoClaudeCode ? FindCode : "",
                cfg.ProtectAntigravity || cfg.AutoAntigravity ? Antigravity.Inventory(cfg.AutoAntigravity) : ""
            }.Where(q => q.Length != 0).ToArray();
        }

        static string Inventory(TransparentConfig cfg, string query = null)
        {
            return "$ErrorActionPreference='Stop'\n$ProgressPreference='SilentlyContinue'\n$extra=@()\n" +
                "$autoCodex=$" + cfg.AutoCodex + "\n$autoCode=$" + cfg.AutoClaudeCode + "\n" +
                (query ?? String.Concat(Queries(cfg))) +
                "foreach ($item in $extra) {if (![IO.File]::Exists($item)) {exit 23}}\n";
        }

        internal static bool ValidPaths(string[] paths)
        {
            if (paths == null || paths.Any(String.IsNullOrEmpty)) return false;
            if (paths.Any(Antigravity.Contains))
            {
                int offset = paths.Length - Antigravity.Paths.Length;
                if (offset < 0 || !paths.Skip(offset).SequenceEqual(Antigravity.Paths, StringComparer.OrdinalIgnoreCase)) return false;
                paths = paths.Take(offset).ToArray();
            }
            int start = 0;
            if (paths.Length >= 2 && paths[0].StartsWith(Apps + "\\", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string root = Path.GetDirectoryName(Path.GetDirectoryName(paths[0]));
                    var pair = Resolve(root, paths[0].Substring(root.Length + 1));
                    if (!pair.SequenceEqual(paths.Take(2), StringComparer.OrdinalIgnoreCase)) return false;
                }
                catch (Exception) { return false; }
                start = 2;
                if (paths.Length > 2 && !paths[0].Equals(paths[2], StringComparison.OrdinalIgnoreCase) &&
                    paths[2].Equals(Path.Combine(Path.GetDirectoryName(paths[0]), "Codex.exe"), StringComparison.OrdinalIgnoreCase))
                    start++;
                while (start < paths.Length && Regex.IsMatch(paths[start], @"\A" + Regex.Escape(Cli) +
                    @"\\[0-9a-f]{16}\\codex\.exe\z", Options)) start++;
            }
            return paths.Skip(start).All(p => Regex.IsMatch(p, @"\A" + Regex.Escape(Code) +
                @"\\[0-9]+(?:\.[0-9]+){2,3}\\[0-9a-f]{12}\\claude\.exe\z", Options));
        }

        internal static bool DiscoveryRequired(TransparentConfig cfg)
        {
            return cfg.HasExtras || cfg.AutoCodex || cfg.AutoClaudeCode || cfg.AutoAntigravity;
        }

        internal static string DiscoveryInventory(TransparentConfig cfg)
        {
            if (!DiscoveryRequired(cfg)) return "";
            if (!DesktopUpdate.IsManaged(cfg.Desktop)) throw new InvalidDataException("附加防护需要已注册的 Claude Desktop。");
            return Inventory(cfg);
        }

        internal static void ApplyDiscovery(TransparentConfig cfg, string encoded)
        {
            string[] paths = String.IsNullOrEmpty(encoded) ? new string[0] :
                Encoding.Unicode.GetString(Convert.FromBase64String(encoded)).Split('|');
            ApplyInventory(cfg, paths);
        }

        internal static void Discover(TransparentConfig cfg)
        {
            ApplyInventory(cfg, ReadPaths(cfg));
        }

        // Only split read-only checks. Elevated scripts still revalidate all targets together.
        internal static string[] ReadPaths(TransparentConfig cfg)
        {
            if (!DiscoveryRequired(cfg)) return new string[0];
            if (!DesktopUpdate.IsManaged(cfg.Desktop)) throw new InvalidDataException("附加防护需要已注册的 Claude Desktop。");
            var queries = Queries(cfg);
            var results = new string[queries.Length][];
            try
            {
                System.Threading.Tasks.Parallel.For(0, queries.Length, index => {
                    string script = Inventory(cfg, queries[index]) +
                        "[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes(($extra -join '|')))";
                    string result = TransparentSession.Execute(@"WindowsPowerShell\v1.0\powershell.exe",
                        "-NoProfile -NonInteractive -EncodedCommand " + Encode(script), 30000, "");
                    results[index] = result.Length == 0 ? new string[0] :
                        Encoding.Unicode.GetString(Convert.FromBase64String(result)).Split('|');
                });
            }
            catch (AggregateException e) { throw e.Flatten().InnerExceptions[0]; }
            return results.SelectMany(group => group).ToArray();
        }

        internal static void ApplyInventory(TransparentConfig cfg, string[] paths)
        {
            if (!ValidPaths(paths)) throw new InvalidDataException("附加防护路径无效。");
            bool codex = paths.Any(p => p.StartsWith(Apps + "\\", StringComparison.OrdinalIgnoreCase));
            bool code = paths.Any(p => p.StartsWith(Code + "\\", StringComparison.OrdinalIgnoreCase));
            bool ag = paths.Any(Antigravity.Contains);
            cfg.SelectInstalled(codex, code, ag);
            if (cfg.ProtectCodex != codex || cfg.ProtectClaudeCode != code || cfg.ProtectAntigravity != ag)
                throw new InvalidDataException("附加防护路径无效。");
            cfg.ExtraPaths = paths;
        }

        static string Encode(string text) { return Convert.ToBase64String(Encoding.Unicode.GetBytes(text)); }

        internal static string Check(TransparentConfig cfg)
        {
            if (!DiscoveryRequired(cfg)) return "$extra=@()\n";
            if (cfg.HasExtras && cfg.ExtraPaths.Length == 0) throw new InvalidDataException("附加程序未完成识别。");
            // Keep the UAC command short even with multiple installed CLI versions.
            string digest = StartupStamp.Hash(String.Join("|",cfg.ExtraPaths));
            return Inventory(cfg) + "$digest=[Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes(($extra -join '|')))\n" +
                "if ([BitConverter]::ToString($digest).Replace('-','') -ne '" + digest + "') {exit 23}\n";
        }
    }
}
