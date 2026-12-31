# Run from a non-elevated Windows PowerShell session.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
$exePath = (Get-Item -LiteralPath $Exe).FullName
function Invoke-GuardAudit([string]$Action) {
    $report = Join-Path $env:TEMP ("guard-" + [guid]::NewGuid() + ".txt")
    try {
        $process = Start-Process -FilePath $exePath -ArgumentList ('--transparent ' + $Action + ' --out "' + $report + '"') -Wait -PassThru -WindowStyle Hidden
        Write-Output "$Action exit=$($process.ExitCode)"
        if (!(Test-Path -LiteralPath $report)) { throw 'Missing report. Verify the Guard build.' }
        Get-Content -LiteralPath $report -Encoding UTF8
        if ($process.ExitCode -ne 0) { throw "$Action failed" }
    } finally {
        if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
    }
}
Invoke-GuardAudit validate
$packages = @(Get-AppxPackage -Name Claude -PackageTypeFilter Main | Where-Object {
    $_.PackageFamilyName -eq 'Claude_pzs8sxrjxfjjc' -and $_.Architecture -eq 'X64' -and $_.Status -eq 'Ok'
})
if ($packages.Count -ne 1) { throw 'Expected one registered x64 Claude package.' }
$root = Join-Path $packages[0].InstallLocation 'app'
if (!(Test-Path -LiteralPath (Join-Path $root 'Claude.exe') -PathType Leaf)) { throw 'Missing Claude.exe' }
$targets = @(Get-ChildItem -LiteralPath $root -Filter '*.exe' -File -Recurse -Force)
if (!$targets.Count) { throw 'Empty target inventory' }
$paths = @(Get-NetFirewallRule -PolicyStore ActiveStore -Enabled True -Direction Outbound -Action Block |
    Where-Object { $_.DisplayName -like 'ClaudeGuard-Lock-*' } |
    Get-NetFirewallApplicationFilter | Select-Object -ExpandProperty Program)
$missing = @($targets | Where-Object { $paths -notcontains $_.FullName })
"Claude $($packages[0].Version) path matches=$($targets.Count - $missing.Count)/$($targets.Count)"
$missing | ForEach-Object { "Missing path: $($_.FullName)" }
Invoke-GuardAudit audit-locks
if ($missing.Count) { throw 'Incomplete Claude path coverage' }
