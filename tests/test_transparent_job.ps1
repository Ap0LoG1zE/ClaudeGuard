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
    $observe = $type.GetMethod('ObserveExternal', [Reflection.BindingFlags]'NonPublic,Instance')
    if (!$observe.Invoke($job,@([string]$target))) {throw 'External desktop missing'}
    if ($type.GetProperty('Occupied',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($job,$null)) {throw 'Observation captured an external instance'}
    $capture = $type.GetMethod('Capture', [Reflection.BindingFlags]'NonPublic,Instance')
    1..2 | ForEach-Object { $capture.Invoke($job, @([string]$target,$null)) }
    if (!$active.GetValue($job, $null)) { throw 'Manual launch not captured' }
    if ($type.GetProperty('Active',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($job,$null)) { throw 'Captured process reported as trusted' }
    # Separate application workspaces can already belong to unrelated Windows jobs.
    $left = [Activator]::CreateInstance($type, $true)
    $right = [Activator]::CreateInstance($type, $true)
    try {
        $p1=$start.Invoke($left,@([string]$target,'-n 30 127.0.0.1',[string]$root))
        $p2=$start.Invoke($right,@([string]$target,'-n 30 127.0.0.1',[string]$root))
        1..3 | ForEach-Object {$capture.Invoke($job,@([string]$target,$null))}
        if ($p1.HasExited -or $p2.HasExited -or $unrelated.HasExited) {throw 'Capture disturbed live jobs'}
        $job.Dispose()
        if (!$p1.WaitForExit(3000) -or !$p2.WaitForExit(3000)) {throw 'Nested jobs escaped shutdown'}
        Write-Host 'Separate existing Windows job trees captured and closed'
    } finally { $left.Dispose();$right.Dispose() }
    if (!$manual.WaitForExit(3000) -or $unrelated.HasExited) { throw 'External process isolation failed' }
    Write-Host 'Manual capture, repeated capture and same-name isolation passed'
} finally {
    $job.Dispose()
    foreach ($p in $manual,$unrelated) {
        if ($p -and !$p.HasExited) { $p.Kill(); $null = $p.WaitForExit(3000) }
    }
    Remove-Item -LiteralPath $target,$control -Force -ErrorAction SilentlyContinue
    [IO.Directory]::Delete($other)
    [IO.Directory]::Delete($root)
}
