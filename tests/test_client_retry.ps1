# Isolated Windows job test: only disposable loopback clients.
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$i=[Reflection.BindingFlags]'NonPublic,Instance'
$t=$a.GetType('ClaudeGuard.ClientJobs',$true)
$role=$a.GetType('ClaudeGuard.ClientJobs+Role',$true)
$jobs=[Activator]::CreateInstance($t,$true)
$get=$t.GetMethod('Acquire',$i,$null,[type[]]@($role,[string],[int]),$null)
$jt=$a.GetType('ClaudeGuard.TransparentJob')
$active=$jt.GetProperty('Active',$i)
$external=$jt.GetMethod('ObserveExternal',$i)
$d=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$image="$d\GuardRetryTest.exe"
Copy-Item "$env:WINDIR\System32\ping.exe" $image
function Get-ClientJob([string]$name,[string]$path,[int]$port=21981){
    $get.Invoke($jobs,@([Enum]::Parse($role,$name),$path,$port))
}
try{
    $first=Get-ClientJob Codex $image
    $cli=Get-ClientJob CodexCli "$d\v1\codex.exe"
    $proc=$jt.GetMethod('StartWithProxy',$i).Invoke($first,@($image,'-n 5 127.0.0.1',$d,21981))
    $next=Get-ClientJob Codex $image.ToUpperInvariant()
    $newCli=Get-ClientJob CodexCli "$d\v2\codex.exe"
    if([object]::ReferenceEquals($cli,$newCli) -or ![object]::ReferenceEquals($first,$next)){throw 'Wrong job reused'}
    if(!$active.GetValue($next,$null) -or $external.Invoke($next,@($image))){throw 'False external after CLI replacement'}
    $other=Start-Process $image '-n 3 127.0.0.1' -WindowStyle Hidden -PassThru
    if(!$external.Invoke($next,@($image))){throw 'External process trusted by path'}
    if(!$other.WaitForExit(4500)){throw 'Unexpected client lifetime'}
    $changed=Get-ClientJob Codex $image 21982
    if($active.GetValue($changed,$null) -or !$external.Invoke($changed,@($image))){throw 'Old port incorrectly reused'}
    if([object]::ReferenceEquals($changed,(Get-ClientJob Codex "$d\other.exe" 21982))){throw 'Changed executable trusted'}
    $jobs.Dispose()
    if($proc.HasExited -or !$proc.WaitForExit(6000) -or $proc.ExitCode){throw 'Client lifetime changed'}
    'CLI refresh preserves GUI identity, external peer recognized, different port and path rejected, client survives disposal.'
}finally{
    $jobs.Dispose()
    foreach($p in $proc,$other){if($p){[void]$p.WaitForExit(7000);$p.Dispose()}}
    [IO.File]::Delete($image)
    [IO.Directory]::Delete($d)
}
