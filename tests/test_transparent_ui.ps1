$ErrorActionPreference = 'Stop'
if ([System.Threading.Thread]::CurrentThread.GetApartmentState() -ne [System.Threading.ApartmentState]::STA) {
    throw 'Run with PowerShell 5.1 -STA'
}

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'bin\ClaudeGuard.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'bin\ClaudeGuard.exe not found; build first' }
$examplePath = Join-Path $root 'docs\transparent.example.json'
if (-not (Test-Path -LiteralPath $examplePath -PathType Leaf)) { throw 'docs\transparent.example.json not found' }

Add-Type -AssemblyName System.Windows.Forms
$asm = [Reflection.Assembly]::LoadFrom($exe)
$type = $asm.GetType('ClaudeGuard.TransparentEditor')
if ($null -eq $type) { throw 'ClaudeGuard.TransparentEditor not found' }
$configType = $asm.GetType('ClaudeGuard.TransparentConfig', $true)
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$load = $type.GetMethod('LoadJson', $instance)
$toJson = $type.GetMethod('ToJson', $instance)
$parse = $configType.GetMethod('Parse', [Reflection.BindingFlags]'Static,NonPublic')
if (-not [System.Windows.Forms.UserControl].IsAssignableFrom($type) -or $type.IsPublic) {
    throw 'TransparentEditor must be an internal UserControl'
}
if (@($type.GetConstructors($instance) | Where-Object { $_.GetParameters().Count -eq 0 }).Count -ne 1) {
    throw 'TransparentEditor needs one nonpublic parameterless constructor'
}
if ($null -eq $load -or $load.IsStatic -or -not $load.IsAssembly -or $load.ReturnType -ne [System.Void]) {
    throw 'TransparentEditor.LoadJson must be an internal instance void method'
}
$loadParams = $load.GetParameters()
if ($loadParams.Count -ne 1 -or $loadParams[0].ParameterType -ne [string]) {
    throw 'TransparentEditor.LoadJson must take string'
}
if ($null -eq $toJson -or $toJson.IsStatic -or -not $toJson.IsAssembly -or
    $toJson.ReturnType -ne [string] -or $toJson.GetParameters().Count -ne 0) {
    throw 'TransparentEditor.ToJson must be an internal instance string method'
}
if ($null -eq $parse) { throw 'TransparentConfig.Parse not found' }

$script:passed = 0
$script:failed = 0
function Run([string]$name, [scriptblock]$body) {
    try {
        & $body
        $script:passed++
        Write-Host ('ok   ' + $name)
    } catch {
        $script:failed++
        Write-Host ('FAIL ' + $name + ': ' + $_.Exception.Message)
    }
}
function Expect($actual, $expected, [string]$label) {
    if ($actual -cne $expected) {
        throw ($label + ' expected [' + [string]$expected + '] got [' + [string]$actual + ']')
    }
}
function To-Json($value) {
    return (ConvertTo-Json -InputObject $value -Depth 8)
}
function Base-Config($node) {
    [ordered]@{
        desktop = 'C:\Synthetic\Claude\Claude.exe'
        core = 'C:\Synthetic\ClaudeGuard-B\mihomo.exe'
        interface = 'Ethernet 2'
        port = 19981
        expectedExitIP = '8.8.8.8'
        node = $node
    }
}
function Round-Trip([string]$json) {
    [void]$load.Invoke($editor, @($json))
    $text = $toJson.Invoke($editor, $null)
    if ($text -isnot [string]) { throw 'ToJson returned non-string' }
    return $text
}
function Compare-Config($expected, $actual) {
    Expect $actual.desktop $expected.desktop 'desktop'
    Expect $actual.core $expected.core 'core'
    Expect $actual.interface $expected.interface 'interface'
    Expect $actual.port $expected.port 'port'
    Expect $actual.expectedExitIP $expected.expectedExitIP 'expectedExitIP'
    Expect $actual.node.type $expected.node.type 'node.type'
    Expect $actual.node.server $expected.node.server 'node.server'
    Expect $actual.node.port $expected.node.port 'node.port'
    Expect $actual.node.udp $expected.node.udp 'node.udp'
    if ($expected.node.type -eq 'ss') {
        Expect $actual.node.cipher $expected.node.cipher 'node.cipher'
        Expect $actual.node.password $expected.node.password 'node.password'
    } else {
        Expect $actual.node.uuid $expected.node.uuid 'node.uuid'
        Expect $actual.node.network $expected.node.network 'node.network'
        Expect $actual.node.tls $expected.node.tls 'node.tls'
        Expect $actual.node.servername $expected.node.servername 'node.servername'
    }
}
function Get-Controls($control) {
    foreach ($child in $control.Controls) {
        $child
        Get-Controls $child
    }
}
function Assert-Masked([string]$password) {
    $found = $false
    foreach ($control in @(Get-Controls $editor)) {
        $textProp = $control.GetType().GetProperty('Text')
        if ($null -eq $textProp -or $textProp.PropertyType -ne [string]) { continue }
        $text = [string]$textProp.GetValue($control, $null)
        if ($text -cne $password) { continue }
        $found = $true
        $charProp = $control.GetType().GetProperty('PasswordChar')
        $systemProp = $control.GetType().GetProperty('UseSystemPasswordChar')
        $mask = [char]0
        if ($null -ne $charProp) { $mask = [char]$charProp.GetValue($control, $null) }
        $useSystem = $false
        if ($null -ne $systemProp) { $useSystem = [bool]$systemProp.GetValue($control, $null) }
        if ($mask -eq [char]0 -and -not $useSystem) {
            throw ('SS password exposed by ' + $control.GetType().Name)
        }
    }
    if (-not $found) { throw 'SS password control not found' }
}

$PASSWORD = 'dummy-password-for-synthetic-tests'
$VLESS_UUID = '123e4567-e89b-12d3-a456-426614174000'
$ss = Base-Config ([ordered]@{
    type = 'ss'; server = '1.1.1.1'; port = 8388
    cipher = 'aes-256-gcm'; password = $PASSWORD; udp = $true
})
$vless = Base-Config ([ordered]@{
    type = 'vless'; server = '8.8.8.8'; port = 443; uuid = $VLESS_UUID
    network = 'tcp'; tls = $true; udp = $true; servername = 'example.com'
})
$exampleJson = [IO.File]::ReadAllText($examplePath)
$example = ConvertFrom-Json $exampleJson

$editor = $null
$exitCode = 0
try {
    $editor = [Activator]::CreateInstance($type, $true)

    Run 'SS round-trip, masked password, Parse' {
        $text = Round-Trip (To-Json $ss)
        Compare-Config $ss (ConvertFrom-Json $text)
        Assert-Masked $PASSWORD
        if ($null -eq $parse.Invoke($null, @($text))) { throw 'Parse returned null' }
    }
    Run 'VLESS round-trip, Parse' {
        $text = Round-Trip (To-Json $vless)
        Compare-Config $vless (ConvertFrom-Json $text)
        if ($null -eq $parse.Invoke($null, @($text))) { throw 'Parse returned null' }
    }
    Run 'example reserved IPs accepted by editor' {
        $text = Round-Trip $exampleJson
        Compare-Config $example (ConvertFrom-Json $text)
    }
    Run 'example reserved IPs rejected by TransparentConfig.Parse' {
        $ex = $null
        try { [void]$parse.Invoke($null, @($exampleJson)) } catch { $ex = $_.Exception }
        if ($null -eq $ex) { throw 'Parse accepted reserved example IPs' }
        while ($null -ne $ex.InnerException) { $ex = $ex.InnerException }
        if ($ex -isnot [System.IO.InvalidDataException]) {
            throw ('Parse threw ' + $ex.GetType().FullName)
        }
    }

    Run 'detect exit accepts empty pin only for discovery, never for launch' {
        $candidate = Base-Config $ss.node
        $candidate.expectedExitIP = ''
        $text = Round-Trip (To-Json $candidate)
        $discover = $configType.GetMethod('ForDiscovery',[Reflection.BindingFlags]'Static,NonPublic')
        $config = $discover.Invoke($null,@($text))
        if ($null -ne $configType.GetProperty('ExpectedExitIP',$instance).GetValue($config,$null)) { throw 'Discovery created a trusted pin' }
        $accepted = $false
        try { $accepted = $null -ne $parse.Invoke($null,@($text)) } catch {}
        if ($accepted) { throw 'Empty pin accepted for launch' }
        $type.GetMethod('SetExitIp',$instance).Invoke($editor,@(' 8.8.8.8 '))
        $json = $toJson.Invoke($editor,$null)
        if ($null -eq $parse.Invoke($null,@($json))) { throw 'Confirmed exit failed validation' }
        $candidate.node.server = '127.0.0.1'
        $bad = [string](To-Json $candidate)
        $accepted = $false
        try { $accepted = $null -ne $discover.Invoke($null,@($bad)) } catch {}
        if ($accepted) { throw 'Discovery bypassed node validation' }
    }
    Run 'SS 2022 import and editor round-trip' {
        $import = $asm.GetType('ClaudeGuard.ClashImport',$true).GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic')
        $key = [Convert]::ToBase64String((New-Object byte[] 32))
        $yaml = "proxies:
- name: example
  type: ss
  server: 1.1.1.1
  port: 443
  cipher: 2022-blake3-aes-256-gcm
  password: '$key'
  udp: true
proxy-groups: []"
        $nodes = $import.Invoke($null,@($yaml))
        if ($nodes.Count -ne 1) { throw 'SS 2022 not imported' }
        $new = Base-Config $nodes[0]
        $json = Round-Trip (To-Json $new)
        Assert-Masked $key
        if ($null -eq $parse.Invoke($null,@($json))) { throw 'SS 2022 failed validation' }
        foreach ($bad in @($yaml.Replace($key,'invalid'), $yaml.Replace('udp: true','udp: false'), $yaml.Replace('  udp:',"  port: 8443"+[char]10+'  udp:'), $yaml.Replace('  udp:',"  plugin: extra"+[char]10+'  udp:'))) {
            if ($import.Invoke($null,@($bad)).Count -ne 0) { throw 'Unsafe node accepted' }
        }
    }
    Write-Host ('passed=' + $script:passed + ' failed=' + $script:failed)
    if ($script:failed -gt 0) { $exitCode = 1 }
} finally {
    if ($null -ne $editor) { $editor.Dispose() }
}
exit $exitCode
