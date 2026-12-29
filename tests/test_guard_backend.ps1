$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'bin\ClaudeGuard.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'bin\ClaudeGuard.exe not found; run scripts\build.ps1 first' }
$tmp = Join-Path $env:TEMP ('cg-backend-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$script:passed = 0
$script:failed = 0
function Check([string]$name, [bool]$cond) {
    if ($cond) { $script:passed++; Write-Host ('ok   ' + $name) }
    else { $script:failed++; Write-Host ('FAIL ' + $name) }
}
try {
    $asm = [Reflection.Assembly]::LoadFrom($exe)
    $nonpub = [Reflection.BindingFlags]'NonPublic,Static'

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

    $ln = $asm.GetType('ClaudeGuard.FirewallWatch').GetMethod('LockRuleName',$nonpub)
    foreach ($path in 'C:\Apps\Claude.exe','c:\apps\claude.exe') {
        Check 'lock name matches installed 0.3.7' ($ln.Invoke($null,@($path)) -ceq 'ClaudeGuard-Lock-49C5F676BA')
    }

    $gc = $asm.GetType('ClaudeGuard.GuardConfig', $true)
    $load = $gc.GetMethod('Load', [Reflection.BindingFlags]'Public,Static')
    $missingPath = [string](Join-Path $tmp 'missing.json')
    $missing = $load.Invoke($null, @($missingPath))
    Check 'default region' ($missing.allowedRegions[0] -eq 'Oregon')
    $jsonPath = [string](Join-Path $tmp 'legacy.json')
    [IO.File]::WriteAllText($jsonPath,'{"allowedCountries":["CA"],"allowedRegions":null,"requireTun":true,"localProxyPort":7897,"requireSystemProxy":true,"autoFixTimeZone":true}')
    $cfg = $load.Invoke($null,@($jsonPath))
    Check 'keep active settings' ($cfg.allowedCountries[0] -eq 'CA' -and $cfg.allowedRegions.Count -eq 0)
    foreach ($field in 'localProxyPort','requireTun','requireSystemProxy','autoFixTimeZone') {
        Check "retired field ignored: $field" ($null -eq $gc.GetField($field))
    }
    $gp = $asm.GetType('ClaudeGuard.GuardPaths', $true)
    $appDataProp = $gp.GetProperty('AppData')
    $old = [Environment]::GetEnvironmentVariable('CLAUDEGUARD_RUNTIME', 'Process')
    $env:CLAUDEGUARD_RUNTIME = $tmp
    try { $v = [string]$appDataProp.GetValue($null, $null); Check 'paths: env override' ($v -eq $tmp) }
    finally { if ($old -eq $null) { Remove-Item Env:CLAUDEGUARD_RUNTIME -ErrorAction SilentlyContinue } else { $env:CLAUDEGUARD_RUNTIME = $old } }
}
finally {
    if ($jsonPath) { [IO.File]::Delete($jsonPath) }
    [IO.Directory]::Delete($tmp)
}
Write-Host ('passed=' + $script:passed + ' failed=' + $script:failed)
if ($script:failed -gt 0) { exit 1 }
exit 0
