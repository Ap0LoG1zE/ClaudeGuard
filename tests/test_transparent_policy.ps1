$ErrorActionPreference = 'Stop'
$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'
$asm = [Reflection.Assembly]::LoadFrom($exe)
$accept = $asm.GetType('ClaudeGuard.TransparentPolicy',$true).GetMethod('Accept',[Reflection.BindingFlags]'Static,NonPublic')
$desktop = 'C:\Apps\Claude\Claude.exe'
$helper = 'C:\Apps\Claude\resources\helper.exe'
$all = [string[]]@($desktop,$helper)
$script:count = 0
function Assert-Policy([bool]$expected, [string[]]$targets, [string[]]$blocked, [bool]$enabled=$true, [bool]$broad=$false) {
    $actual = $accept.Invoke($null,@($desktop,$targets,$blocked,$enabled,$broad))
    if ($actual -ne $expected) {throw "Policy mismatch for case $script:count"}
    $script:count++
}
Assert-Policy $true $all @($desktop.ToUpperInvariant(),$helper,'C:\Old\Claude.exe')
Assert-Policy $false $all @($desktop)
Assert-Policy $false $all @($helper)
Assert-Policy $false $all $all $false
Assert-Policy $false $all $all $true $true
Assert-Policy $false @($helper) $all
Assert-Policy $false @() @()
foreach($bad in 'C:\Apps\Claude2\Other.exe','C:\Apps\Claude\..\Other.exe','abc.exe','','C:\Apps\Claude\app.dll') {
    Assert-Policy $false @($desktop,$bad) @($desktop,$bad)
}
Write-Host "Firewall coverage decisions passed=$script:count"
