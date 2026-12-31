# Run with Windows PowerShell. The test proxy is a loopback listener that never replies.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$a=[Reflection.Assembly]::LoadFrom("$root\bin\ClaudeGuard.exe")
$i=[Reflection.BindingFlags]'NonPublic,Instance'
$f=[Reflection.BindingFlags]'NonPublic,Static'
$t=$a.GetType('ClaudeGuard.TransparentSession')
$details=$t.GetMethod('ProbeDetails',$f)
foreach($case in @(@(35,'tls-handshake'),@(60,'certificate'),@(97,'proxy-handshake'),@(7,'local-connect'),@(0,'ok'))){
    $value=$details.Invoke($null,@($case[0],'200,0.01,0.20,0.40,0.41'))
    if(!$value.Contains("result=$($case[1]) http=200 localTcpSec=0.01 tlsSec=0.20")){throw $value}
}
if($details.Invoke($null,@(28,'000,0.001,1.200,0,10.000')) -notmatch 'lastCompleted=tls '){throw 'TLS milestone missing'}
if($details.Invoke($null,@(35,'200,0,0,0,0 SECRET')).Contains('SECRET')){throw 'Raw output leaked'}
$old=$env:CLAUDEGUARD_RUNTIME
$env:CLAUDEGUARD_RUNTIME=Join-Path $env:TEMP ('cg-network-'+[guid]::NewGuid().ToString('N'))
$l=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
try {
    $l.Start()
    $x=Get-Content "$root\docs\transparent.example.json" -Raw|ConvertFrom-Json
    $x.node.server='8.8.8.8'
    $x.expectedExitIP='1.1.1.1'
    $x.port=$l.LocalEndpoint.Port
    $cfg=$a.GetType('ClaudeGuard.TransparentConfig').GetMethod('Parse',$f).Invoke($null,@([string]($x|ConvertTo-Json -Depth 12)))
    $s=$t.GetConstructors($i)[0].Invoke(@($cfg))
    $t.GetField('activeInterface',$i).SetValue($s,'TestAdapter')
    try {
        $t.GetMethod('Request',$i).Invoke($s,@('probe','https://test.invalid/SECRET','--head --output NUL',1))
        throw 'Stalled connection accepted'
    } catch [System.Management.Automation.MethodInvocationException] {
        if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}
    }
    $log=[ClaudeGuard.GuardPaths]::LogFile
    $text=[IO.File]::ReadAllText($log)
    if(!$l.Pending() -or $text -match 'SECRET' -or $text -notmatch 'interface=TestAdapter .*host=test.invalid limitSec=1 curl=28 result=timeout lastCompleted=local-tcp http=000 .*elapsedMs='){throw 'Missing or unsafe timeout log'}
    'Probe codes, redaction and loopback timeout passed'
} finally {
    $l.Stop()
    if($log -and $log.StartsWith($env:CLAUDEGUARD_RUNTIME+'\')){[IO.File]::Delete($log)}
    $env:CLAUDEGUARD_RUNTIME=$old
}
