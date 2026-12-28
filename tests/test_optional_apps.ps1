$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'bin\ClaudeGuard.exe'))
$flags = [Reflection.BindingFlags]'NonPublic,Static'
$instance = [Reflection.BindingFlags]'NonPublic,Instance'
$cfgType = $asm.GetType('ClaudeGuard.TransparentConfig')
$parse = $cfgType.GetMethod('Parse',$flags)
$desktopType = $asm.GetType('ClaudeGuard.TransparentDesktop')
$rules = $desktopType.GetMethod('Rules',$flags)
$verify = $asm.GetType('ClaudeGuard.TransparentPolicy').GetMethod('VerifyAll',$flags)
$update = $asm.GetType('ClaudeGuard.DesktopUpdate')
$raw = Get-Content (Join-Path $root 'docs\transparent.example.json') -Raw | ConvertFrom-Json
$tmp = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))).FullName
$raw.desktop = Join-Path $tmp 'claude.exe'
$raw.expectedExitIP = '1.1.1.1'
$raw.node.server = '8.8.8.8'
$raw | Add-Member -NotePropertyName protectClaudeCode -NotePropertyValue $false
$raw | Add-Member -NotePropertyName protectCodex -NotePropertyValue $false
$apps = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$codex = "$apps\WindowsApps\OpenAI.Codex_26.1218.6710.0_x64__2p2nqsd0c76g0\app"
$code = "$local\Claude-Data\claude_pzs8sxrjxfjjc\claude-code\2.1.358\30b9c0b19dc4\claude.exe"
$job = [Activator]::CreateInstance($asm.GetType('ClaudeGuard.TransparentJob'),$true)
function Assert-Rejected([scriptblock]$action) {
    try { & $action } catch {
        if ($_.Exception.GetBaseException() -is [IO.InvalidDataException]) {return}
        throw
    }
    throw 'Invalid input was accepted'
}
try {
    [IO.File]::WriteAllText($raw.desktop,'')
    foreach($mask in 0,1,2,3) {
        $raw.protectCodex = [bool]($mask -band 1)
        $raw.protectClaudeCode = [bool]($mask -band 2)
        $cfg = $parse.Invoke($null,@([string]($raw | ConvertTo-Json -Depth 8)))
        $paths = @()
        if ($raw.protectCodex) { $paths += "$codex\ChatGPT.exe","$codex\resources\codex.exe" }
        if ($mask -eq 3) { $paths += "$codex\Codex.exe" }
        if ($raw.protectClaudeCode) { $paths += $code }
        if ($mask) { Assert-Rejected { $rules.Invoke($null,@($cfg)) } }
        $cfgType.GetField('ExtraPaths',$instance).SetValue($cfg,[string[]]$paths)
        $json = $rules.Invoke($null,@($cfg))
        $names = @($raw.desktop) + $paths
        $p = ($json | ConvertFrom-Json).proxies[0]
        if (!$p.includeChildren -or ($p.appNames -join '|') -cne ($names -join '|')) {throw 'Wrong application set'}
        $parsed = $asm.GetType('ClaudeGuard.StrictJson').GetMethod('Parse',$flags).Invoke($null,@([string]$json))
        if (!$update.GetMethod('Owned',$flags).Invoke($null,@($cfg,$parsed))) {throw 'Own policy rejected'}
        $mixed = $cfgType.GetProperty('MihomoJson',$instance).GetValue($cfg,$null) | ConvertFrom-Json
        if ([bool]$mixed.'mixed-port' -ne [bool]$mask) {throw 'Wrong proxy listener'}
        $verify.Invoke($null,@($cfg,[string[]]$names))
        foreach ($omit in $names) {
            $partial = [string[]]@($names | Where-Object {$_ -ne $omit})
            Assert-Rejected { $verify.Invoke($null,@($cfg,$partial)) }
        }
    }
    $valid = $asm.GetType('ClaudeGuard.CodexPackage').GetMethod('ValidPaths',$flags)
    foreach ($wrong in "$env:WINDIR\System32\cmd.exe","$codex\resources\node.exe",$code.Replace('30b9c0b19dc4','..')) {
        if ($valid.Invoke($null,(,[string[]]@($wrong)))) { throw 'Unrelated path accepted' }
    }
    foreach ($bad in 'true',1,$null) {
        $raw.protectCodex = $bad
        Assert-Rejected { $parse.Invoke($null,@([string]($raw | ConvertTo-Json -Depth 8))) }
    }
    $out = Join-Path $tmp 'env.txt'
    $start = $job.GetType().GetMethod('StartWithProxy',$instance)
    $proc = $start.Invoke($job,@([string]$env:ComSpec,'/d /c echo %HTTP_PROXY% %HTTPS_PROXY%>env.txt',[string]$tmp,19876))
    if (!$proc.WaitForExit(4000) -or (Get-Content $out -Raw).Trim() -ne 'http://127.0.0.1:19876 http://127.0.0.1:19876') {
        throw 'Child proxy environment missing'
    }
    Write-Host 'Opt-in policy combinations, mandatory locks, unrelated paths and child proxy test passed'
} finally {
    $job.Dispose()
    [IO.File]::Delete($raw.desktop)
    [IO.File]::Delete((Join-Path $tmp 'env.txt'))
    [IO.Directory]::Delete($tmp)
}
