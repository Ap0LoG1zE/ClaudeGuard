$ErrorActionPreference = 'Stop'
$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'
if (Get-Process ClaudeGuard -ErrorAction SilentlyContinue) { throw 'Close the existing tray before this test.' }
$dir = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('cg-tray-' + [Guid]::NewGuid().ToString('N')))
$copy = Join-Path $dir 'ClaudeGuard.exe'
Copy-Item -LiteralPath $exe -Destination $copy
$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = $copy
$psi.UseShellExecute = $false
$psi.EnvironmentVariables['LOCALAPPDATA'] = $dir.FullName
$psi.EnvironmentVariables['CLAUDEGUARD_RUNTIME'] = $dir.FullName
function Wait-TrayWindow($p, $visible) {
    Write-Host "Waiting visible=$visible"
    for ($i = 0; $i -lt 80; $i++) {
        $p.Refresh()
        if ($p.HasExited) { throw 'Tray exited unexpectedly' }
        if (((Get-Process -Id $p.Id).MainWindowHandle -ne [IntPtr]::Zero) -eq $visible) { return }
        Start-Sleep -Milliseconds 125
    }
    throw 'Window visibility did not change'
}
$p = [Diagnostics.Process]::Start($psi)
try {
    Wait-TrayWindow $p $true
    if ($p.MainWindowTitle -notlike '*Desktop*') { throw 'Wrong startup window' }
    if (!$p.CloseMainWindow()) { throw 'Could not close settings form' }
    Wait-TrayWindow $p $false
    $second = [Diagnostics.Process]::Start($psi)
    try {
        if (!$second.WaitForExit(5000) -or $second.ExitCode) { throw 'Duplicate tray did not exit' }
        Wait-TrayWindow $p $true
    } finally { if (!$second.HasExited) { $second.Kill() }; $second.Dispose() }
    if (Test-Path (Join-Path $dir 'ClaudeGuard\Transparent\settings.json')) { throw 'Unexpected settings write' }
    Write-Host 'Single EXE launch, close to tray and reactivation passed'
} finally {
    if (!$p.HasExited) { $p.Kill(); [void]$p.WaitForExit(5000) }
    $p.Dispose()
    if (Test-Path -LiteralPath $copy) { Remove-Item -LiteralPath $copy }
}
