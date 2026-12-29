$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$s=[Reflection.BindingFlags]'Static,NonPublic'
$i=[Reflection.BindingFlags]'Instance,NonPublic'
$t=$a.GetType('ClaudeGuard.TransparentSession+DesktopRequest',$true)
$r=[Activator]::CreateInstance($t,$true)
function Assert-Launch([bool]$click,[bool]$outside,[bool]$active,[long]$time,[bool]$launch){
    if($t.GetMethod('Poll',$i).Invoke($r,@($click,$outside,$active,$time)) -ne $launch){throw "Handoff failed t=$time"}
}
foreach($app in 'Claude','Codex'){
    $r=[Activator]::CreateInstance($t,$true)
    Assert-Launch $false $true $false 0 $false
    Assert-Launch $false $false $false 350 $false
    Assert-Launch $false $false $false 1500 $false
    Assert-Launch $false $true $false 2000 $false
    Assert-Launch $false $true $false 2700 $false
    if(!$t.GetProperty('Pending',$i).GetValue($r,$null)){throw "No automatic prompt for $app"}
    Assert-Launch $false $true $false 150000 $false
    Assert-Launch $false $false $false 151000 $false
    Assert-Launch $false $true $false 151350 $false
    Assert-Launch $false $false $false 152000 $false
    Assert-Launch $false $false $false 152700 $true
    Assert-Launch $false $false $true 153000 $false
    Assert-Launch $false $false $false 155000 $false
    Assert-Launch $false $false $false 160000 $false
    Assert-Launch $true $true $false 170000 $false
    Assert-Launch $false $false $false 171000 $false
    Assert-Launch $false $false $false 171700 $true
    Assert-Launch $true $false $true 172000 $false
    Assert-Launch $true $false $false 173000 $true
}
$d=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$exe="$d\TestClient.exe"
$job=$a.GetType('ClaudeGuard.TransparentJob')
$client=$job.GetMethod('Client',$s).Invoke($null,@())
try{
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" "$PSScriptRoot\CodexTestClient.cs"
    if($LASTEXITCODE){throw 'Compilation failed'}
    foreach($value in $null,'http://127.0.0.1:7897'){
        $env:ALL_PROXY=$env:HTTPS_PROXY=$env:HTTP_PROXY=$value
        $env:NO_PROXY='*'
        $p=$job.GetMethod('StartCodex',$i).Invoke($client,@($exe,21981))
        if(!$p.WaitForExit(6000) -or $p.ExitCode){throw "Incorrect process arguments/environment $($p.ExitCode)"}
        if($env:HTTPS_PROXY -ne $value){throw 'Parent environment changed'}
        $p.Dispose()
    }
    foreach($name in 'Claude','Codex'){
        $r=[Activator]::CreateInstance($t,$true)
        $observe=$job.GetMethod('ObserveExternal',$i)
        $manualImage="$d\Manual$name.exe"
        Copy-Item "$env:WINDIR\System32\ping.exe" $manualImage
        $manual=Start-Process $manualImage -ArgumentList '-n 3 127.0.0.1' -WindowStyle Hidden -PassThru
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $notified=0
        $reopened=0
        $pending=$t.GetProperty('Pending',$i)
        while($clock.ElapsedMilliseconds -lt 6000){
            $outside=$observe.Invoke($client,@([string]$manualImage))
            $previous=$pending.GetValue($r,$null)
            $now=$clock.ElapsedMilliseconds
            $go=$t.GetMethod('Poll',$i).Invoke($r,@($false,[bool]$outside,$false,[long]$now))
            if(!$previous -and $pending.GetValue($r,$null)){$notified++}
            if($go){
                if(!$manual.HasExited){throw 'Restart before exit'}
                $reopened++
                $next=$job.GetMethod("Start$name",$i).Invoke($client,@($exe,21981))
                if(!$next.WaitForExit(4000) -or $next.ExitCode){throw "$name proxy launch failed"}
                $next.Dispose()
                Assert-Launch $false $false $false ($now+1000) $false
                break
            }
            Start-Sleep -Milliseconds 100
        }
        $manual.Dispose()
        [IO.File]::Delete($manualImage)
        if($notified -ne 1 -or $reopened -ne 1){throw "$name handoff failed"}
    }
    'Manual detection, delayed exit, single handoff, explicit launch, proxy flags and two process generations passed.'
}finally{$client.Dispose();[IO.File]::Delete($exe);foreach($image in "$d\ManualCodex.exe","$d\ManualClaude.exe"){if([IO.File]::Exists($image)){[IO.File]::Delete($image)}};[IO.Directory]::Delete($d)}
