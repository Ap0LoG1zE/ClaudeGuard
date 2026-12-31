$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$m=$a.GetType('ClaudeGuard.AppProxy').GetMethod('Update',[Reflection.BindingFlags]'Static,NonPublic')
$d=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$f=Join-Path $d 'settings.json'
$b="$f.before-claudeguard.bak"
try {
    $m.Invoke($null,@([string]$f,19981))
    $initial=(Get-Content $f -Raw|ConvertFrom-Json).env
    if($initial.HTTP_PROXY -ne 'http://127.0.0.1:19981'){throw 'Creation failed'}
    $original='{"env":{"https_proxy":"old","ALL_PROXY":"other","custom":"a"},"plugins":[true]}'
    [IO.File]::WriteAllText($f,$original)
    $m.Invoke($null,@([string]$f,20100))
    $r=Get-Content $f -Raw|ConvertFrom-Json
    if($r.env.HTTPS_PROXY -ne 'http://127.0.0.1:20100' -or $r.env.custom -ne 'a' -or !$r.plugins[0] -or $r.env.ALL_PROXY -or $r.env.NO_PROXY -ne 'localhost,127.0.0.1,::1'){throw 'Merge failed'}
    $date=[IO.File]::GetLastWriteTimeUtc($f)
    $m.Invoke($null,@([string]$f,20100))
    if([IO.File]::GetLastWriteTimeUtc($f) -ne $date){throw 'Redundant rewrite'}
    $m.Invoke($null,@([string]$f,20101))
    if([IO.File]::ReadAllText($b) -ne $original){throw 'Backup lost'}
    [IO.File]::WriteAllText($f,'{"env":false}')
    try{$m.Invoke($null,@([string]$f,19981));throw 'Invalid config accepted'}catch{if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
    if([IO.File]::ReadAllText($f) -ne '{"env":false}'){throw 'Invalid file modified'}
    'Proxy settings tests passed'
}finally{[IO.File]::Delete($f);[IO.File]::Delete($b);[IO.Directory]::Delete($d)}
