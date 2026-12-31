# Synthetic paths and mock credentials only. No client, network or firewall access.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$asm=[Reflection.Assembly]::LoadFrom("$root\bin\ClaudeGuard.exe")
$static=[Reflection.BindingFlags]'NonPublic,Static'
$inst=[Reflection.BindingFlags]'NonPublic,Instance'
$stamp=$asm.GetType('ClaudeGuard.StartupStamp',$true)
$parse=$asm.GetType('ClaudeGuard.TransparentConfig').GetMethod('Parse',$static)
$sample=Get-Content "$root\docs\transparent.example.json" -Raw|ConvertFrom-Json
$dir=[IO.Directory]::CreateDirectory([IO.Path]::Combine([IO.Path]::GetTempPath(),[guid]::NewGuid().ToString('N'))).FullName
$null=[IO.Directory]::CreateDirectory("$dir\app")
$sample.desktop="$dir\app\Claude.exe"
$sample.core="$dir\mihomo.exe"
$sample.node.server='8.8.8.8'
$sample.expectedExitIP='1.1.1.1'
$file="$dir\startup.sha256"
function New-TestStamp([string]$envText='{}'){
    $cfg=$parse.Invoke($null,@([string]($sample|ConvertTo-Json -Depth 8)))
    return $stamp.GetConstructors($inst)[0].Invoke(@($cfg,$envText))
}
function Get-Part($value,$name){$stamp.GetField($name,$inst).GetValue($value)}
try {
    [IO.File]::WriteAllText($sample.desktop,'desktop')
    [IO.File]::WriteAllText($sample.core,'mihomo')
    if($stamp.GetMethod('Load',$static).Invoke($null,@($file))){throw 'Missing stamp accepted'}
    $base=New-TestStamp
    $stamp.GetMethod('Save',$inst).Invoke($base,@($file))
    $saved=$stamp.GetMethod('Load',$static).Invoke($null,@($file))
    if($saved.Count -ne 2 -or (Get-Part (New-TestStamp) Targets) -ne $saved[0] -or (Get-Part (New-TestStamp) Proxy) -ne $saved[1]){throw 'Unstable identity'}
    if([IO.File]::ReadAllText($file) -notmatch '^[A-F0-9]{64}\.[A-F0-9]{64}$'){throw 'Unexpected cache data'}
    if((Get-Part (New-TestStamp '{"allowedCountries":["CA"]}') Proxy) -eq $saved[1]){throw 'Missed environment change'}
    $sample.node.password='changed-test-only'
    $changed=New-TestStamp
    if((Get-Part $changed Proxy) -eq $saved[1] -or (Get-Part $changed Targets) -ne $saved[0]){throw 'Wrong proxy-only invalidation'}
    [IO.File]::WriteAllText("$dir\app\helper.exe",'new')
    if((Get-Part (New-TestStamp) Targets) -eq $saved[0]){throw 'New executable ignored'}
    [IO.File]::Delete("$dir\app\helper.exe")
    [IO.File]::AppendAllText($sample.desktop,'updated')
    if((Get-Part (New-TestStamp) Targets) -eq $saved[0]){throw 'In-place update ignored'}
    [IO.File]::WriteAllText($file,'broken')
    if($stamp.GetMethod('Load',$static).Invoke($null,@($file))){throw 'Broken stamp accepted'}
    $sample.expectedExitIP='2606:4700:4700::1111'
    try {$null=New-TestStamp;throw 'IPv6 exit accepted'} catch {if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
    'Startup stamp: first run, repeat, configuration, updates, corrupt record and IPv4-only checks passed'
} finally {
    foreach($item in $file,$sample.desktop,$sample.core,"$dir\app\helper.exe"){[IO.File]::Delete($item)}
    [IO.Directory]::Delete("$dir\app")
    [IO.Directory]::Delete($dir)
}
