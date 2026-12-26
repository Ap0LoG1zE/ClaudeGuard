$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'bin\ClaudeGuard.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'bin\ClaudeGuard.exe not found; run scripts\build.ps1 first' }
Get-ChildItem -LiteralPath $env:TEMP -Directory -Filter 'cg-backend-test-*' -ErrorAction SilentlyContinue | ForEach-Object {
    try { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction Stop } catch { }
}
$tmp = Join-Path $env:TEMP ('cg-backend-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$copy = Join-Path $tmp 'ClaudeGuard-test.exe'
Copy-Item -LiteralPath $exe -Destination $copy
$script:passed = 0
$script:failed = 0
function Check([string]$name, [bool]$cond) {
    if ($cond) { $script:passed++; Write-Host ('ok   ' + $name) }
    else { $script:failed++; Write-Host ('FAIL ' + $name) }
}
try {
    $asm = [Reflection.Assembly]::LoadFrom($copy)
    $nonpub = [Reflection.BindingFlags]'NonPublic,Static'

    $hc = $asm.GetType('ClaudeGuard.HealthChecker', $true)
    $pm = $hc.GetMethod('ProxyMatchesLocal', $nonpub)
    function ProxyMatch([string]$v, [string]$h, [int]$p) { return [bool]$pm.Invoke($null, @($v, $h, $p)) }
    Check 'proxy: plain host:port' (ProxyMatch '127.0.0.1:7897' '127.0.0.1' 7897)
    Check 'proxy: per-protocol http/https' (ProxyMatch 'http=127.0.0.1:7897;https=127.0.0.1:7897' '127.0.0.1' 7897)
    Check 'proxy: scheme and trailing slash' (ProxyMatch 'http://127.0.0.1:7897/' '127.0.0.1' 7897)
    Check 'proxy: wrong port rejected' (-not (ProxyMatch 'http=127.0.0.1:7898' '127.0.0.1' 7897))
    Check 'proxy: wrong host rejected' (-not (ProxyMatch 'http=10.0.0.1:7897' '127.0.0.1' 7897))
    Check 'proxy: socks entry ignored' (-not (ProxyMatch 'socks=127.0.0.1:7897' '127.0.0.1' 7897))
    Check 'proxy: missing port rejected' (-not (ProxyMatch '127.0.0.1' '127.0.0.1' 7897))
    Check 'proxy: IPv6 host:port' (ProxyMatch '[::1]:7897' '::1' 7897)
    Check 'proxy: later entry matches' (ProxyMatch 'https=example.com:443;http=127.0.0.1:7897' '127.0.0.1' 7897)

    $fc = $asm.GetType('ClaudeGuard.FingerprintChecker', $true)
    $af = $fc.GetMethod('AnyFont', $nonpub)
    function FontHit([string[]]$names, [string[]]$fonts) {
        $list = New-Object 'System.Collections.Generic.List[string]'
        foreach ($n in $names) { $list.Add($n) }
        $invokeArgs = New-Object object[] 3
        $invokeArgs[0] = $list.PSObject.BaseObject
        $invokeArgs[1] = $fonts
        $ret = $af.Invoke($null, $invokeArgs)
        return New-Object psobject -Property @{ Result = [bool]$ret; Hits = @($invokeArgs[2]) }
    }
    $r = FontHit -names @('Arial Unicode MS') -fonts @('Arial')
    Check 'font: no substring false positive' (-not $r.Result)
    $r = FontHit -names @('Microsoft YaHei & Microsoft YaHei UI (TrueType)') -fonts @('Microsoft YaHei', 'Microsoft YaHei UI', 'Arial')
    Check 'font: registry multi-name line' ($r.Result -and $r.Hits.Count -eq 2)
    $r = FontHit -names @('SimSun & NSimSun (TrueType)') -fonts @('SimSun', 'NSimSun')
    Check 'font: SimSun pair' ($r.Result -and $r.Hits.Count -eq 2)
    $r = FontHit -names @('MiSans') -fonts @('MiSans')
    Check 'font: exact family' $r.Result

    $fw = $asm.GetType('ClaudeGuard.Firewall', $true)
    $rn = $fw.GetMethod('RuleName', [Reflection.BindingFlags]'Public,Static')
    $ln = $fw.GetMethod('LockRuleName', [Reflection.BindingFlags]'Public,Static')
    $a = [string]$rn.Invoke($null, @('C:\Apps\Claude.exe'))
    $b = [string]$rn.Invoke($null, @('c:\apps\claude.exe'))
    Check 'rule name: case-insensitive' ($a -eq $b)
    Check 'rule name: block prefix and hash length' ($a.StartsWith('ClaudeGuard-Block-') -and $a.Length -eq 28)
    $l = [string]$ln.Invoke($null, @('C:\Apps\Claude.exe'))
    Check 'rule name: lock prefix and distinct' ($l.StartsWith('ClaudeGuard-Lock-') -and $l -ne $a)
    $exeFrom = $fw.GetMethod('ExeFromRegistryValue', $nonpub)
    function ExeFrom([string]$v) {
        $r = $exeFrom.Invoke($null, @($v))
        if ($null -eq $r) { return $null }
        return [string]$r
    }
    Check 'registry exe: quoted display icon with index' ((ExeFrom '"C:\Program Files\Claude\Claude.exe",0') -eq 'C:\Program Files\Claude\Claude.exe')
    Check 'registry exe: unquoted with index' ((ExeFrom 'C:\Apps\Claude.exe,0') -eq 'C:\Apps\Claude.exe')
    Check 'registry exe: non-exe rejected' ($null -eq (ExeFrom 'C:\Apps\readme.txt'))

    $gc = $asm.GetType('ClaudeGuard.GuardConfig', $true)
    $load = $gc.GetMethod('Load', [Reflection.BindingFlags]'Public,Static')
    $missingPath = [string](Join-Path $tmp 'missing.json')
    $missing = $load.Invoke($null, @($missingPath))
    Check 'config: missing file uses defaults' ($missing.localProxyPort -eq 7897 -and $missing.blockOnUnverifiedEgress -eq $true -and $missing.lockClaudeDirect -eq $true)
    $jsonPath = [string](Join-Path $tmp 'config-test.json')
    $json = '{"pollIntervalMs":1,"requestTimeoutMs":500,"overallTimeoutMs":100,"egressCheckIntervalMs":0,"fallbackEgressEndpoints":null,"allowedRegions":null,"egressEndpoints":null}'
    [IO.File]::WriteAllText($jsonPath, $json, (New-Object Text.UTF8Encoding($false)))
    $cfg = $load.Invoke($null, @($jsonPath))
    Check 'config: clamps poll interval' ($cfg.pollIntervalMs -eq 250)
    Check 'config: clamps request timeout' ($cfg.requestTimeoutMs -eq 1000)
    Check 'config: raises overall timeout' ($cfg.overallTimeoutMs -eq 1500)
    Check 'config: default egress interval' ($cfg.egressCheckIntervalMs -eq 30000)
    Check 'config: null fallback gets default' ($cfg.fallbackEgressEndpoints.Count -eq 1)
    Check 'config: null endpoints gets default' ($cfg.egressEndpoints.Count -eq 1)
    Check 'config: null region list is empty' (($null -ne $cfg.allowedRegions) -and ($cfg.allowedRegions.Count -eq 0))

    $ge = $asm.GetType('ClaudeGuard.GuardEngine', $true)
    $shouldBlock = $ge.GetMethod('ShouldBlockFor', [Reflection.BindingFlags]'Public,Static')
    $gh = [Activator]::CreateInstance($asm.GetType('ClaudeGuard.GuardHealth', $true))
    $gh.healthy = $false
    $gh.egressPending = $true
    $cfg.failClosedOnStart = $false
    Check 'state: pending does not block when failClosedOnStart=false' (-not [bool]$shouldBlock.Invoke($null, @($gh, $cfg)))
    $cfg.failClosedOnStart = $true
    Check 'state: pending blocks when failClosedOnStart=true' ([bool]$shouldBlock.Invoke($null, @($gh, $cfg)))
    $gh.egressPending = $false
    Check 'state: confirmed unhealthy blocks' ([bool]$shouldBlock.Invoke($null, @($gh, $cfg)))
    $gh.healthy = $true
    Check 'state: healthy does not block' (-not [bool]$shouldBlock.Invoke($null, @($gh, $cfg)))

    $gp = $asm.GetType('ClaudeGuard.GuardPaths', $true)
    $appDataProp = $gp.GetProperty('AppData')
    $old = [Environment]::GetEnvironmentVariable('CLAUDEGUARD_RUNTIME', 'Process')
    $env:CLAUDEGUARD_RUNTIME = $tmp
    try { $v = [string]$appDataProp.GetValue($null, $null); Check 'paths: env override' ($v -eq $tmp) }
    finally { if ($old -eq $null) { Remove-Item Env:CLAUDEGUARD_RUNTIME -ErrorAction SilentlyContinue } else { $env:CLAUDEGUARD_RUNTIME = $old } }
    $statusPath = [string]$gp.GetProperty('StatusFile').GetValue($null, $null)
    Check 'paths: status file name' ($statusPath.EndsWith('status.json'))
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $tmp) {
        try {
            Start-Process -FilePath (Join-Path $env:WINDIR 'System32\cmd.exe') -ArgumentList ('/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q "' + $tmp + '"') -WindowStyle Hidden
        } catch { }
    }
}
Write-Host ('passed=' + $script:passed + ' failed=' + $script:failed)
if ($script:failed -gt 0) { exit 1 }
exit 0
