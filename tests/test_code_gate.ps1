# Offline. Uses a temporary folder and copies of cmd.exe, never the real Claude Code folder.
$ErrorActionPreference='Stop'
$asm=[Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $PSScriptRoot) 'bin\ClaudeGuard.exe'))
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$gate=$asm.GetType('ClaudeGuard.CodeGate',$true)
$change=$asm.GetType('ClaudeGuard.ClientPause',$true).GetMethod('Change',$flags)
function Invoke-Gate([string]$name,[object[]]$values) { return $gate.GetMethod($name,$flags).Invoke($null,[object[]]@($values | ForEach-Object { ,$_.PSObject.BaseObject })) }
function Set-Paused([string]$file,[bool]$value) { return $change.Invoke($null,[object[]]@($state.PSObject.BaseObject,[string[]]@($file),$value)) }
function Assert([bool]$ok,[string]$text) { if (!$ok) {throw $text}; Write-Host "ok   $text" }
function Start-Build([string]$file,[string]$arguments='/c exit 7') {
    $info=[Diagnostics.ProcessStartInfo]::new($file,$arguments)
    $info.UseShellExecute=$false; $info.CreateNoWindow=$true; $info.RedirectStandardInput=$true
    return [Diagnostics.Process]::Start($info)
}
function Get-Result([string]$file) {
    try { $p=Start-Build $file; $p.WaitForExit(); return $p.ExitCode }
    catch { return 'win32:' + $_.Exception.GetBaseException().NativeErrorCode }
}
function New-Build([string]$parent,[string]$version) {
    $dir=Join-Path $parent "$version\0123456789ab"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $exe=Join-Path $dir 'claude.exe'
    # Stream copy: create the file here so that it inherits this folder's permissions.
    [IO.File]::WriteAllBytes($exe,[IO.File]::ReadAllBytes($env:ComSpec))
    return $exe
}
$tmp=Join-Path $env:TEMP ('cg-gate-'+[Guid]::NewGuid().ToString('N'))
$root=Join-Path $tmp 'claude-code'; $outside=Join-Path $tmp 'staging'; $state=Join-Path $tmp 'state'
New-Item -ItemType Directory -Force $root,$outside,$state | Out-Null
$paused=[Collections.Generic.List[string]]::new()
$pause=[Action[string]]{ param($file) $paused.Add($file); [void](Set-Paused $file $true) }
$child=$null
try {
    $v1=New-Build $root '1.0.0'
    Invoke-Gate Apply @($root,[string[]]@($v1))
    Assert (Invoke-Gate Gated @($root)) 'folder is gated'
    Assert ((Get-Result $v1) -eq 7) 'approved build still runs'
    Invoke-Gate Apply @($root,[string[]]@($v1))
    $entries=@((Get-Acl -LiteralPath $v1).Access | Where-Object {!$_.IsInherited})
    Assert ($entries.Count -eq 1) 'repeated sync adds no duplicate entries'

    $v2=New-Build $root '1.0.1'
    Assert ((Get-Result $v2) -eq 'win32:5') 'new build written in place cannot run'
    Assert (!(Invoke-Gate Scan @($root,[string[]]@($v1),$pause))) 'unfinished build does not trigger a refresh'
    Assert ($paused.Count -eq 0) 'inherited gate needs no hold'
    [IO.File]::WriteAllText((Join-Path (Split-Path $v2) '.verified'),'x')
    Assert (Invoke-Gate Scan @($root,[string[]]@($v1),$pause)) 'finished build triggers a refresh'
    Invoke-Gate Apply @($root,[string[]]@($v1,$v2))
    Assert ((Get-Result $v2) -eq 7) 'build runs after approval'
    Assert (!(Invoke-Gate Scan @($root,[string[]]@($v1,$v2),$pause))) 'approved builds are left alone'

    [void](New-Build $outside '1.0.2')
    Move-Item (Join-Path $outside '1.0.2') (Join-Path $root '1.0.2')
    $v3=Join-Path $root '1.0.2\0123456789ab\claude.exe'
    $child=Start-Build $v3 '/q /k'
    [void](Invoke-Gate Scan @($root,[string[]]@($v1,$v2),$pause))
    Assert ($paused.Count -eq 1 -and $paused[0] -eq $v3) 'moved build is held and reported'
    Assert ((Get-Result $v3) -eq 'win32:5') 'held build cannot start again'
    $child.StandardInput.WriteLine('exit 9')
    Assert (!$child.WaitForExit(1000)) 'moved build that already started is paused'
    Invoke-Gate Apply @($root,[string[]]@($v1,$v2,$v3))
    [void](Set-Paused $v3 $false)
    Assert ($child.WaitForExit(5000) -and $child.ExitCode -eq 9) 'paused build resumes after approval'
    Assert ((Get-Result $v3) -eq 7) 'moved build runs after approval'

    $v4=New-Build $root '1.0.3'
    Invoke-Gate Remove @($root)
    Assert (!(Invoke-Gate Gated @($root))) 'gate can be removed'
    Assert ((Get-Result $v4) -eq 7) 'removal restores unapproved builds'
    Invoke-Gate Apply @((Join-Path $tmp 'missing'),[string[]]@())
    Assert (!(Test-Path (Join-Path $tmp 'missing'))) 'missing folder is not created'
    Write-Host 'Code gate checks passed.'
}
finally {
    if ($child -and !$child.HasExited) { $child.Kill(); $child.WaitForExit() }
    Remove-Item -LiteralPath $tmp -Recurse -Force
}
