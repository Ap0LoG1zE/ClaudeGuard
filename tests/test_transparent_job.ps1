$ErrorActionPreference = 'Stop'
$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'
$asm = [Reflection.Assembly]::LoadFrom($exe)
$type = $asm.GetType('ClaudeGuard.TransparentJob', $true)
$start = $type.GetMethod('Start', [Reflection.BindingFlags]'NonPublic,Instance')
$active = $type.GetProperty('Active', [Reflection.BindingFlags]'NonPublic,Instance')
$one = [Activator]::CreateInstance($type, $true)
$two = [Activator]::CreateInstance($type, $true)
try {
    $argsForChild = @("$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe", '-NoProfile -NonInteractive -Command "Start-Sleep -Seconds 15"', $env:SystemRoot)
    $a = $start.Invoke($one, $argsForChild)
    $b = $start.Invoke($two, $argsForChild)
    if (!$active.GetValue($one, $null) -or !$active.GetValue($two, $null)) { throw 'Missing job child' }
    $one.Dispose()
    if (!$a.WaitForExit(3000) -or $b.HasExited -or !$active.GetValue($two, $null)) { throw 'Job isolation failed' }
} finally {
    $one.Dispose()
    $two.Dispose()
}
if (!$b.WaitForExit(3000)) { throw 'Child survived job close' }
Write-Host 'Independent job lifetime and cleanup passed'
$owned = $asm.GetType('ClaudeGuard.TransparentPorts', $true).GetMethod('Owned', [Reflection.BindingFlags]'Static,NonPublic')
$tcp = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
try {
    $tcp.Start()
    $port = $tcp.LocalEndpoint.Port
    if ($owned.Invoke($null, @($PID, $port))) { throw 'TCP without UDP was accepted' }
    $udp = [Net.Sockets.UdpClient]::new($tcp.LocalEndpoint)
    if (!$owned.Invoke($null, @($PID, $port))) { throw 'Valid loopback ownership rejected' }
    if ($owned.Invoke($null, @(0, $port))) { throw 'Wrong PID accepted' }
} finally {
    $tcp.Stop()
    if ($udp) { $udp.Close() }
}
Write-Host 'TCP and UDP owner checks passed'
