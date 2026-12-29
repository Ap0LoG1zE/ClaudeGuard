# Windows PowerShell 5.1. Synthetic node and independent local client only.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$a=[Reflection.Assembly]::LoadFrom("$root\bin\ClaudeGuard.exe")
$s=[Reflection.BindingFlags]'Static,NonPublic'
$i=[Reflection.BindingFlags]'Instance,NonPublic'
$t=$a.GetType('ClaudeGuard.TransparentConfig')
$v=$a.GetType('ClaudeGuard.ExitVerification')
$opts=[ClaudeGuard.GuardConfig]::new()
$d=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))).FullName
$raw=Get-Content "$root\docs\transparent.example.json" -Raw |ConvertFrom-Json
$raw.node.server='8.8.8.8'
$raw.expectedExitIP='1.1.1.1'
$file="$d\verified.json"
function Config { $t.GetMethod('Parse',$s).Invoke($null,@([string]($raw|ConvertTo-Json -Depth 8))) }
function Key($cfg){$t.GetProperty('NodeKey',$i).GetValue($cfg,$null)}
function Cached { $v.GetMethod('Matches',$s).Invoke($null,@($file,(Key (Config)),$opts)) }
$exe="$d\DailyTest.exe"
$job=$a.GetType('ClaudeGuard.TransparentJob')
$client=$job.GetMethod('Client',$s).Invoke($null,@())
$change=$a.GetType('ClaudeGuard.ClientPause').GetMethod('Change',$s)
try {
    if(Cached){throw 'Fresh node accepted'}
    $v.GetMethod('Save',$s).Invoke($null,@($file,(Key (Config)),[string[]]@('US','Oregon')))
    if(!(Cached)){throw 'Verified node rejected'}
    $opts.allowedRegions.Clear()
    $opts.allowedRegions.Add('California')
    if(Cached){throw 'Region mismatch accepted'}
    $opts.allowedRegions.Clear()
    $opts.allowedRegions.Add('Oregon')
    [IO.File]::WriteAllBytes($file,[byte[]](255,128,255))
    if(Cached){throw 'Invalid UTF-8 accepted'}
    $v.GetMethod('Save',$s).Invoke($null,@($file,(Key (Config)),[string[]]@('US','Oregon')))
    $v.GetMethod('Save',$s).Invoke($null,@("$d\absent\cache.json",(Key (Config)),[string[]]@('US','Oregon')))
    $raw.desktop='C:\Apps\updated\Claude.exe'
    $raw.port=20202
    if(!(Cached)){throw 'App or local port change triggered external lookup'}
    $cfg=Config
    $t.GetField('ExtraPaths',$i).SetValue($cfg,[string[]]@('C:\Apps\ChatGPT.exe','C:\Apps\codex.exe'))
    $sync=$a.GetType('ClaudeGuard.AppProxy').GetMethod('EnsureProfiles',$s)
    $sync.Invoke($null,@($d,$cfg))
    [IO.File]::WriteAllText("$d\app-env.json",'{}')
    $sync.Invoke($null,@($d,$cfg))
    $profiles=Get-Content "$d\app-env.json" -Raw|ConvertFrom-Json
    foreach($app in $raw.desktop,'C:\Apps\ChatGPT.exe','C:\Apps\codex.exe'){
        if($profiles.$app.HTTP_PROXY -ne 'http://127.0.0.1:20202' -or $profiles.$app.HTTPS_PROXY -ne $profiles.$app.HTTP_PROXY){throw 'Profile mismatch'}
    }
    $raw.node.port++
    if(Cached){throw 'Remote port change ignored'}
    $raw.node.port--
    $raw.node.password='newsecret'
    if(Cached){throw 'Node change ignored'}
    $raw.node.password='REPLACE_LOCALLY'
    $raw.expectedExitIP='8.8.4.4'
    if(Cached){throw 'Changed exit ignored'}
    [IO.File]::WriteAllText($file,'invalid')
    if(Cached){throw 'Corrupt cache accepted'}
    Copy-Item "$env:SystemRoot\System32\ping.exe" $exe
    $p=$job.GetMethod('StartWithProxy',$i).Invoke($client,@($exe,'-n 6 127.0.0.1',$d,20202))
    $client.Dispose()
    if($p.WaitForExit(250)){throw 'Client terminated on job disposal'}
    $change.Invoke($null,@($d,[string[]]@($exe),$true))
    Start-Sleep -Milliseconds 250
    if(!(Get-ChildItem "$d\paused\*.pause") -or !(Get-Process -Id $p.Id).Threads.Where({$_.WaitReason -eq 'Suspended'})){throw 'Pause failed'}
    $change.Invoke($null,@($d,[string[]]@($exe),$false))
    if(!$p.WaitForExit(7500) -or $p.ExitCode){throw 'Client did not finish normally'}
    'Daily checks, cache, app profiles, client survival, suspend and resume passed.'
}finally{
    $client.Dispose()
    if($p -and !$p.HasExited){$change.Invoke($null,@($d,[string[]]@($exe),$false));[void]$p.WaitForExit(7500)}
    foreach($f in $file,$exe,"$d\app-env.json"){[IO.File]::Delete($f)}
    if(Test-Path "$d\paused"){[IO.Directory]::Delete("$d\paused")}
    [IO.Directory]::Delete($d)
}
