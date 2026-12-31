$ErrorActionPreference = 'Stop'
$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'
$asm = [Reflection.Assembly]::LoadFrom($exe)
$type = $asm.GetType('ClaudeGuard.TransparentJob', $true)
$start = $type.GetMethod('Start', [Reflection.BindingFlags]'NonPublic,Instance')
$active = $type.GetProperty('Occupied', [Reflection.BindingFlags]'NonPublic,Instance')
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

# Both programs have the same basename. Only the exact configured image is eligible.
$root = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
$other = Join-Path $root 'other'
$null = New-Item -ItemType Directory -Path $other -Force
$target = Join-Path $root 'CGAttachTest.exe'
$control = Join-Path $other 'CGAttachTest.exe'
$job = [Activator]::CreateInstance($type, $true)
try {
    foreach ($file in $target,$control) { Copy-Item "$env:SystemRoot\System32\ping.exe" $file }
    $unrelated = Start-Process $control '-n 30 127.0.0.1' -PassThru -WindowStyle Hidden
    $manual = Start-Process $target '-n 30 127.0.0.1' -PassThru -WindowStyle Hidden
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $find = $type.GetMethod('FindDesktop',$flags)
    $found = New-Object 'System.Collections.Generic.Dictionary[int,long]'
    $find.Invoke($null,@([string]$target,$found.PSObject.BaseObject))
    if (!$found.ContainsKey($manual.Id) -or $found.ContainsKey($unrelated.Id)) { throw 'Wrong process matched' }
    $job.Dispose()
    if ($manual.HasExited -or $unrelated.HasExited) { throw 'Manual client disturbed' }
    $manual.Kill()
    if (!$manual.WaitForExit(3000)) { throw 'Fixture did not close' }
    $found.Clear()
    $find.Invoke($null,@([string]$target,$found.PSObject.BaseObject))
    if ($found.Count) { throw 'Unrelated process matched after exit' }
    Write-Host 'Read-only path and same-name isolation passed'
} finally {
    $job.Dispose()
    foreach ($p in $manual,$unrelated) {
        if ($p -and !$p.HasExited) { $p.Kill(); $null = $p.WaitForExit(3000) }
    }
    Remove-Item -LiteralPath $target,$control -Force -ErrorAction SilentlyContinue
    [IO.Directory]::Delete($other)
    [IO.Directory]::Delete($root)
}
