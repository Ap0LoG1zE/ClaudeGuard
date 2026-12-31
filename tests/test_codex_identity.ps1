# Windows PowerShell. Probe a new suspended process only. Never resume it.
$ErrorActionPreference='Stop'
$pkg=Get-AppxPackage OpenAI.Codex
if ($pkg.PackageFamilyName -ne 'OpenAI.Codex_2p2nqsd0c76g0') {throw 'Codex package not installed'}
$entry=(Get-AppxPackageManifest $pkg).Package.Applications.Application | Where-Object Id -eq App
$exe=Join-Path $pkg.InstallLocation ($entry.Executable.Replace('/','\'))
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\bin\ClaudeGuard.exe").Path)
$launch=$a.GetType('ClaudeGuard.TransparentJob').GetMethod('LaunchCodex',[Reflection.BindingFlags]'Static,NonPublic')
$launch.Invoke($null,@([string]$exe,19981,$true))
"Verified suspended $($pkg.PackageFullName) !App and exact executable"
try {
    $launch.Invoke($null,@([string]($exe+'.wrong'),19981,$true))
    throw 'Wrong image accepted'
} catch {
    if ($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]) { throw }
}
'Wrong image refused'
