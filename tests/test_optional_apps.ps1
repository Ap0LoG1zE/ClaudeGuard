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
$job = $asm.GetType('ClaudeGuard.TransparentJob')
function Assert-Rejected([scriptblock]$action) {
    try { & $action } catch {
        if ($_.Exception.GetBaseException() -is [IO.InvalidDataException]) {return}
        throw
    }
    throw 'Invalid input was accepted'
}
try {
    [IO.File]::WriteAllText($raw.desktop,'')
    $raw | Add-Member -NotePropertyName protectAntigravity -NotePropertyValue $false
    $ag=$asm.GetType('ClaudeGuard.Antigravity').GetField('Paths',$flags).GetValue($null)
    foreach($mask in 0..7) {
        $raw.protectAntigravity = [bool]($mask -band 4)
        $raw.protectCodex = [bool]($mask -band 1)
        $raw.protectClaudeCode = [bool]($mask -band 2)
        $cfg = $parse.Invoke($null,@([string]($raw | ConvertTo-Json -Depth 8)))
        $paths = @()
        if ($raw.protectCodex) { $paths += "$codex\ChatGPT.exe","$codex\resources\codex.exe" }
        if (($mask -band 3) -eq 3) { $paths += "$codex\Codex.exe" }
        if ($raw.protectClaudeCode) { $paths += $code }
        $strictPaths=@($raw.desktop)+$paths
        if ($raw.protectAntigravity) { $paths += $ag }
        if ($mask) { Assert-Rejected { $rules.Invoke($null,@($cfg)) } }
        $asm.GetType('ClaudeGuard.CodexPackage').GetMethod('ApplyInventory',$flags).Invoke($null,@($cfg,[string[]]$paths))
        $wfp=$asm.GetType('ClaudeGuard.LoopbackPolicy').GetMethod('Targets',$flags).Invoke($null,@($cfg))
        $families=$asm.GetType('ClaudeGuard.LoopbackPolicy').GetMethod('Families',$flags).Invoke($null,@($cfg))
        if (($families -join ',') -ne $(if($raw.protectCodex){'OpenAI.Codex_2p2nqsd0c76g0'}else{''})){throw 'Wrong family scope'}
        if (Compare-Object $strictPaths $wfp) {throw 'WFP must exclude only Antigravity'}
        $locks=$asm.GetType('ClaudeGuard.FirewallWatch').GetMethod('RequiredRules',$flags).Invoke($null,@($cfg))
        if (Compare-Object (@($raw.desktop)+$paths) @($locks.Values)) {throw 'Firewall target mismatch'}
        $json = $rules.Invoke($null,@($cfg))
        $names = @($raw.desktop) + $paths
        $payload=$update.GetMethod('ServicePayload',$flags).Invoke($null,@($cfg))
        $decoded=& ([scriptblock]::Create($payload+'[Text.Encoding]::UTF8.GetString($replacement)'))
        if($decoded -cne $json){throw 'Service payload mismatch'}
        $p = ($json | ConvertFrom-Json).proxies[0]
        if (!$p.includeChildren -or ($p.appNames -join '|') -cne ($names -join '|')) {throw 'Wrong application set'}
        $parsed = $asm.GetType('ClaudeGuard.StrictJson').GetMethod('Parse',$flags).Invoke($null,@([string]$json))
        if (!$update.GetMethod('Owned',$flags).Invoke($null,@($cfg,$parsed))) {throw 'Own policy rejected'}
        $mixed = $cfgType.GetProperty('MihomoJson',$instance).GetValue($cfg,$null) | ConvertFrom-Json
        if ([bool]$mixed.'mixed-port' -ne $true) {throw 'Wrong proxy listener'}
        $verify.Invoke($null,@($cfg,[string[]]$names))
        foreach ($omit in $names) {
            $partial = [string[]]@($names | Where-Object {$_ -ne $omit})
            Assert-Rejected { $verify.Invoke($null,@($cfg,$partial)) }
        }
    }
    $familiesMethod=$asm.GetType('ClaudeGuard.LoopbackPolicy').GetMethod('Families',$flags)
    $auto=$raw | Select-Object * -ExcludeProperty protectCodex
    foreach($version in '20.10192.1.0','20.12914.0.0'){
        $auto.desktop="$apps\WindowsApps\Claude_${version}_x64__pzs8sxrjxfjjc\app\Claude.exe"
        $cfg=$parse.Invoke($null,@([string]($auto|ConvertTo-Json -Depth 8)))
        if(($familiesMethod.Invoke($null,@($cfg)) -join ',') -cne 'Claude_pzs8sxrjxfjjc,OpenAI.Codex_2p2nqsd0c76g0'){throw 'Update lost family coverage'}
    }
    $auto|Add-Member -NotePropertyName protectCodex -NotePropertyValue $false
    $cfg=$parse.Invoke($null,@([string]($auto|ConvertTo-Json -Depth 8)))
    if(($familiesMethod.Invoke($null,@($cfg)) -join ',') -cne 'Claude_pzs8sxrjxfjjc'){throw 'Codex opt-out ignored'}
    $valid = $asm.GetType('ClaudeGuard.CodexPackage').GetMethod('ValidPaths',$flags)
    foreach ($wrong in "$env:WINDIR\System32\cmd.exe","$codex\resources\node.exe",$code.Replace('30b9c0b19dc4','..')) {
        if ($valid.Invoke($null,(,[string[]]@($wrong)))) { throw 'Unrelated path accepted' }
    }
    foreach ($bad in 'true',1,$null) {
        $raw.protectCodex = $bad
        Assert-Rejected { $parse.Invoke($null,@([string]($raw | ConvertTo-Json -Depth 8))) }
    }
    $out = Join-Path $tmp 'env.txt'
    $start = $job.GetMethod('StartWithProxy',$flags)
    $proc = $start.Invoke($null,@([string]$env:ComSpec,'/d /c echo %HTTP_PROXY% %HTTPS_PROXY%>env.txt',[string]$tmp,19876))
    if (!$proc.WaitForExit(4000) -or (Get-Content $out -Raw).Trim() -ne 'http://127.0.0.1:19876 http://127.0.0.1:19876') {
        throw 'Child proxy environment missing'
    }
    Write-Host 'Opt-in policy combinations, mandatory locks, unrelated paths and child proxy test passed'
} finally {
    [IO.File]::Delete($raw.desktop)
    [IO.File]::Delete((Join-Path $tmp 'env.txt'))
    [IO.Directory]::Delete($tmp)
}
