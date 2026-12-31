param([string]$Core)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$a=[Reflection.Assembly]::LoadFrom("$root\bin\ClaudeGuard.exe")
$i=[Reflection.BindingFlags]'NonPublic,Instance'
$f=[Reflection.BindingFlags]'NonPublic,Static'
$method=$a.GetType('ClaudeGuard.CoreDiagnostics').GetMethod('Classify',$f)
foreach($pair in @(
    @('[TCP] dial PINNED dial tcp 192.0.2.1:443: i/o timeout','tcp/connect/timeout'),
    @('[TCP] dial PINNED connectex: actively refused','tcp/connect/refused'),
    @('[UDP] dial PINNED context deadline exceeded','udp/dial/timeout'),
    @('TLS handshake: unexpected EOF','core/tls/eof'),
    @('read tcp 192.0.2.2 connection reset by peer','core/read/reset'),
    @('unrecognized','core/unknown/other')
)){
    $v=$method.Invoke($null,@($pair[0]+' PRIVATE_TOKEN https://private.invalid/secret'))
    if($v -cne $pair[1]){throw "unexpected classification $v"}
}
'Classifications and redaction passed'
if(!$Core){return}
# Use a dummy, loopback-only node in an isolated core. Never read installed settings.
$d=Join-Path $env:TEMP ('cg-log-test-'+[guid]::NewGuid().ToString('N'))
$old=$env:CLAUDEGUARD_RUNTIME
$env:CLAUDEGUARD_RUNTIME=$d
$null=New-Item -ItemType Directory -Path $d
$ports=@()
$j=[Activator]::CreateInstance($a.GetType('ClaudeGuard.TransparentJob'),$true)
try{
    foreach($n in 1..2){
        $l=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $l.Start()
        $ports+=$l
    }
    $x=Get-Content "$root\docs\transparent.example.json" -Raw|ConvertFrom-Json
    $x.node.server='8.8.8.8'
    $x.node.password='PRIVATE_TOKEN'
    $x.expectedExitIP='1.1.1.1'
    $x.port=$ports[0].LocalEndpoint.Port
    $x.node.port=$ports[1].LocalEndpoint.Port
    $cfg=$a.GetType('ClaudeGuard.TransparentConfig').GetMethod('Parse',$f).Invoke($null,@([string]($x|ConvertTo-Json -Depth 12)))
    $config=$cfg.GetType().GetMethod('ForInterface',$i).Invoke($cfg,@('Wi-Fi'))|ConvertFrom-Json
    if($config.'log-level' -ne 'warning'){throw 'No core warnings'}
    $config.proxies[0].server='127.0.0.1'
    $config.PSObject.Properties.Remove('interface-name')
    [IO.File]::WriteAllText("$d\config.yaml",($config|ConvertTo-Json -Depth 12))
    foreach($l in $ports){$l.Stop()}
    $p=$j.GetType().GetMethod('StartCore',$i).Invoke($j,@($Core,('-d "'+$d+'" -f "'+$d+'\config.yaml"'),[string]$d,$cfg,'Wi-Fi'))
    $owned=$a.GetType('ClaudeGuard.TransparentPorts').GetMethod('Owned',$f)
    for($n=0;$n -lt 40 -and !$owned.Invoke($null,@($p.Id,$x.port));$n++){Start-Sleep -Milliseconds 100}
    if(!$owned.Invoke($null,@($p.Id,$x.port))){throw 'Fixture failed to bind'}
    curl.exe -q -s --noproxy unused.invalid --max-time 9 -x "socks5h://127.0.0.1:$($x.port)" -o NUL https://private.invalid/SECRET
    if(!$LASTEXITCODE){throw 'Unexpected success'}
    Start-Sleep -Milliseconds 500
    $j.Dispose()
    if(!$p.WaitForExit(2000)){throw 'Fixture survived job close'}
    $text=Get-Content ([ClaudeGuard.GuardPaths]::LogFile) -Raw
    if($text -match 'PRIVATE_TOKEN|127\.0\.0\.1|private\.invalid|SECRET|8\.8\.8\.8'){throw 'Sensitive output leaked'}
    $text
    if($text -notmatch 'tcp/connect/refused' -or $text -notmatch 'stopped coreLines='){throw 'Missing core rejection or shutdown'}
}finally{
    $j.Dispose()
    foreach($l in $ports){$l.Stop()}
    $env:CLAUDEGUARD_RUNTIME=$old
    if((Split-Path $d -Leaf) -match '^cg-log-test-[a-f0-9]{32}$' -and (Split-Path $d -Parent) -eq $env:TEMP){
        Remove-Item -LiteralPath $d -Recurse -Force
    }
}
