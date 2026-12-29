param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe (.NET Framework 4.x) not found' }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
$refs = @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Management.dll', 'Microsoft.CSharp.dll') |
    ForEach-Object { '/reference:' + $_ }
$sources = Get-ChildItem (Join-Path $root 'src\guard') -Filter *.cs | ForEach-Object FullName
$icon = Join-Path $root 'assets\claude-white.ico'
if (-not (Test-Path -LiteralPath $icon)) { throw 'assets\claude-white.ico not found' }
$iconArg = '/win32icon:' + $icon
$trayDark = Join-Path $root 'assets\claude-tray-dark.ico'
$trayLight = Join-Path $root 'assets\claude-tray-light.ico'
if (-not (Test-Path -LiteralPath $trayDark)) { throw 'assets\claude-tray-dark.ico not found' }
if (-not (Test-Path -LiteralPath $trayLight)) { throw 'assets\claude-tray-light.ico not found' }
$resourceArgs = @(
    ('/resource:' + $trayDark + ',ClaudeGuard.Resources.claude-tray-dark.ico'),
    ('/resource:' + $trayLight + ',ClaudeGuard.Resources.claude-tray-light.ico')
)

$exePath = Join-Path $bin 'ClaudeGuard.exe'
& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$exePath" @refs @sources $iconArg @resourceArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host 'Built bin\ClaudeGuard.exe'
