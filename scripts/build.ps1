$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe (.NET Framework 4.x) not found' }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
$refs = @('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll') |
    ForEach-Object { '/reference:' + $_ }
$sources = Get-ChildItem (Join-Path $root 'src\guard') -Filter *.cs | ForEach-Object FullName
$icon = Join-Path $root 'assets\claude-white.ico'
if (-not (Test-Path -LiteralPath $icon)) { throw 'assets\claude-white.ico not found' }
$iconArg = '/win32icon:' + $icon

& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$(Join-Path $bin 'ClaudeGuard.exe')" @refs @sources $iconArg
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host 'Built bin\ClaudeGuard.exe'
