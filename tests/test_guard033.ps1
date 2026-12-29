# Run with Windows PowerShell 5.1. Only disposable jobs and loopback connections.
param([string]$Core)
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$s=[Reflection.BindingFlags]'NonPublic,Static'
$i=[Reflection.BindingFlags]'NonPublic,Instance'
$job=$a.GetType('ClaudeGuard.TransparentJob')
$event=$a.GetType('ClaudeGuard.Program').GetMethod('LaunchEvent',$s)
foreach($target in 'claude','codex','bad'){
    $name=$event.Invoke($null,(,([string[]]@('--launch',$target))))
    if(($target -eq 'bad') -ne ($null -eq $name)){throw 'Invalid launch validation'}
}
$ok='{"webrtc":{"ip_handling_policy":"disable_non_proxied_udp","multiple_routes_enabled":false,"nonproxied_udp_enabled":false}}'
foreach($bad in '','{','{}','{"webrtc":{}}',$ok.Replace('false','"false"')){
    if([ClaudeGuard.FingerprintChecker]::EvaluateWebRtcPreferences($bad).verified){throw 'Invalid WebRTC accepted'}
}
if([ClaudeGuard.FingerprintChecker]::EvaluateWebRtcPreferences($ok).state -ne 'clean' -or [ClaudeGuard.FingerprintChecker]::EvaluateWebRtcPreferences($ok.Replace('false','true')).state -ne 'exposed'){throw 'Invalid WebRTC classification'}
$prefix=$a.GetType('ClaudeGuard.DesktopUpdate').GetField('ModuleGuard',$s).GetRawConstantValue()
& ([scriptblock]::Create($prefix+'if($env:PSModulePath -ne "$PSHOME\Modules" -or !(Get-Command Get-NetFirewallRule)){throw "Module check failed"}'))
$folder=[IO.Directory]::CreateDirectory((Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$env:LOCALAPPDATA=$folder
$stamp=$a.GetType('ClaudeGuard.StartupStamp')
$path=$stamp.GetProperty('Location',$s).GetValue($null,$null)
if(!$path.StartsWith($folder+'\')){throw 'Stamp not isolated'}
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
[IO.File]::WriteAllText($path,('a'*64+'.'+'b'*64))
$stamp.GetMethod('InvalidateProxy',$s).Invoke($null,@())
if([IO.File]::ReadAllText($path) -ne ('a'*64+'.')){throw 'Cache retained'}
'Launch, WebRTC, module and cache checks passed'
if(!$Core){return}
$server=[Net.Sockets.TcpListener]::new([ipaddress]'127.0.0.2',0)
$probe=[Net.Sockets.TcpListener]::new([ipaddress]::Loopback,0)
$server.Start()
$probe.Start()
$port=$probe.LocalEndpoint.Port
$origin=$server.LocalEndpoint.Port
$probe.Stop()
$engine=[Activator]::CreateInstance($job,$true)
$client=[Activator]::CreateInstance($job,$true)
try{
    [IO.File]::WriteAllText("$folder\config.yaml","mixed-port: $port`nallow-lan: false`nipv6: false`nmode: rule`nrules:`n  - IP-CIDR,127.0.0.2/32,DIRECT,no-resolve`n  - MATCH,REJECT`n")
    $proc=$job.GetMethod('Start',$i).Invoke($engine,@($Core,('-d "'+$folder+'"'),$folder))
    $owned=$a.GetType('ClaudeGuard.TransparentPorts').GetMethod('Owned',$s)
    for($n=0;$n -lt 60;$n++){if($owned.Invoke($null,@($proc.Id,$port))){break};Start-Sleep -Milliseconds 100}
    if($n -eq 60){throw 'Test core not ready'}
    $listenerCheck=$a.GetType('ClaudeGuard.TransparentSession').GetMethod('CheckListener',$s)
    $listenerCheck.Invoke($null,@($port))
    $env:ALL_PROXY=$env:HTTPS_PROXY=$env:HTTP_PROXY='http://127.0.0.1:1'
    $env:NO_PROXY='*'
    $script='$p="http://127.0.0.1:PORT"; if($env:HTTP_PROXY -ne $p -or $env:HTTPS_PROXY -ne $p -or $env:ALL_PROXY -or $env:NO_PROXY -eq "*"){exit 91}; & "$env:SystemRoot\System32\curl.exe" -q -s --max-time 4 --proxy $env:HTTP_PROXY http://127.0.0.2:ORIGIN/;exit $LASTEXITCODE'
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script.Replace('PORT',"$port").Replace('ORIGIN',"$origin")))
    function Invoke-TestChild {
        $job.GetMethod('StartWithProxy',$i).Invoke($client,@("$PSHOME\powershell.exe","-NoProfile -EncodedCommand $encoded",$folder,$port))
    }
    foreach($mode in 'conflict','unset'){
    if($mode -eq 'unset'){ $env:HTTP_PROXY=$env:HTTPS_PROXY=$env:ALL_PROXY=$env:NO_PROXY=$null }
    $p=Invoke-TestChild
    if(!$job.GetProperty('Active',$i).GetValue($client,$null)){throw 'Trusted child missing'}
    for($n=0;$n -lt 100 -and !$server.Pending() -and !$p.HasExited;$n++){Start-Sleep -Milliseconds 50}
    if(!$server.Pending()){throw "No proxy connection $($p.ExitCode)"}
    $conn=$server.AcceptTcpClient()
    $stream=$conn.GetStream()
    $stream.ReadTimeout=2000
    $buf=New-Object byte[] 4096
    if($stream.Read($buf,0,4096) -lt 1){throw 'Request missing'}
    $reply=[Text.Encoding]::ASCII.GetBytes("HTTP/1.1 200 OK`r`nContent-Length: 0`r`n`r`n")
    $stream.Write($reply,0,$reply.Length)
    $conn.Close()
    if(!$p.WaitForExit(6000) -or $p.ExitCode){throw 'Request failed'}
    }
    $engine.Dispose()
    $rejected=$false
    try{$listenerCheck.Invoke($null,@($port))}catch{$rejected=$true}
    if(!$rejected){throw 'Dead listener accepted'}
    $p=Invoke-TestChild
    if(!$p.WaitForExit(6000) -or $p.ExitCode -ne 7 -or $server.Pending()){throw 'Fallback or unexpected failure'}
    'Loopback Mihomo: child proxy override, request and proxy outage passed'
}finally{$engine.Dispose();$client.Dispose();$server.Stop()}
