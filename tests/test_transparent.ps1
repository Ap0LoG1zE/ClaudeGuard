$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'bin\ClaudeGuard.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'bin\ClaudeGuard.exe not found; build first' }

$PASSWORD = 'dummy-password-for-synthetic-tests'
$SENTINEL = 'SENTINEL_SECRET_VALUE_DO_NOT_LEAK'
$VLESS_UUID = '123e4567-e89b-12d3-a456-426614174000'
$utf8NoBom = New-Object -TypeName System.Text.UTF8Encoding -ArgumentList $false
$utf8Strict = New-Object -TypeName System.Text.UTF8Encoding -ArgumentList @($false, $true)

$tmp = Join-Path $env:TEMP ('cg-transparent-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$oldLocal = $env:LOCALAPPDATA
$env:LOCALAPPDATA = Join-Path $tmp 'localappdata'
New-Item -ItemType Directory -Force -Path $env:LOCALAPPDATA | Out-Null
$script:passed = 0
$script:failed = 0
$script:caseNo = 0

function New-CaseDir {
    $script:caseNo++
    $dir = Join-Path $tmp ('case-' + $script:caseNo)
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    return $dir
}
function Write-Config([string]$dir, [string]$json) {
    $path = Join-Path $dir 'settings.json'
    [IO.File]::WriteAllText($path, $json, $utf8NoBom)
    return $path
}
function To-Json($obj) {
    return (ConvertTo-Json -InputObject $obj -Depth 8)
}
function Invoke-Cli([string]$action, [string]$configPath, [string]$outPath) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exe
    $psi.Arguments = '--transparent ' + $action + ' --config "' + $configPath + '" --out "' + $outPath + '"'
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    try {
        [void]$p.Start()
        $stdoutTask = $p.StandardOutput.ReadToEndAsync()
        $stderrTask = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit(15000)) {
            try { $p.Kill() } catch { }
            throw 'CLI timed out'
        }
        $p.WaitForExit()
        return New-Object psobject -Property @{
            ExitCode = $p.ExitCode
            StdOut = $stdoutTask.Result
            StdErr = $stderrTask.Result
        }
    } finally {
        $p.Dispose()
    }
}
function Read-PlainOut([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'out file missing' }
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw 'out has UTF-8 BOM'
    }
    if ($bytes -contains 0) { throw 'out is not plain UTF-8 text' }
    try { $text = $utf8Strict.GetString($bytes) } catch { throw 'out is not valid UTF-8' }
    if ([string]::IsNullOrWhiteSpace($text)) { throw 'out diagnostic is empty' }
    return $text
}
function Assert-NoLeak([string]$text, $r) {
    $all = $text + "`n" + $r.StdOut + "`n" + $r.StdErr
    foreach ($needle in @($SENTINEL, $PASSWORD, $VLESS_UUID)) {
        if ($all.IndexOf($needle, [System.StringComparison]::Ordinal) -ge 0) {
            throw ('secret leaked: ' + $needle)
        }
    }
}
function Get-Snapshot([string]$dir) {
    $items = Get-ChildItem -LiteralPath $dir -Recurse -Force | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($dir.Length)
        if ($_.PSIsContainer) { 'D|' + $rel }
        else { 'F|' + $rel + '|' + [Convert]::ToBase64String([IO.File]::ReadAllBytes($_.FullName)) }
    }
    return (@($items) -join "`n")
}
function Test-Valid([string]$json) {
    $dir = New-CaseDir
    $cfg = Write-Config $dir $json
    $out = Join-Path $dir 'out.txt'
    $r = Invoke-Cli 'validate' $cfg $out
    if ($r.ExitCode -ne 0) { throw ('exit ' + $r.ExitCode + ', expected 0') }
    $text = Read-PlainOut $out
    Assert-NoLeak $text $r
}
function Test-Invalid([string]$json) {
    $dir = New-CaseDir
    $cfg = Write-Config $dir $json
    $out = Join-Path $dir 'out.txt'
    $r = Invoke-Cli 'validate' $cfg $out
    if ($r.ExitCode -ne 2) { throw ('exit ' + $r.ExitCode + ', expected 2') }
    $text = Read-PlainOut $out
    Assert-NoLeak $text $r
}
function Test-InvalidPrepare([scriptblock]$makeJson) {
    $dir = New-CaseDir
    $json = & $makeJson $dir
    $cfg = Write-Config $dir $json
    $out = Join-Path $dir 'app-config.json'
    $before = Get-Snapshot $dir
    $r = Invoke-Cli 'prepare' $cfg $out
    if ($r.ExitCode -eq 0) { throw 'exit 0, expected rejection' }
    Assert-NoLeak '' $r
    if (Test-Path -LiteralPath $out) { throw 'app-config.json was written' }
    if ((Get-Snapshot $dir) -ne $before) { throw 'case directory changed' }
}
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

function Base-Config {
    [ordered]@{
        desktop = 'C:\Nonexistent\Claude\Claude.exe'
        core = 'C:\Nonexistent\ClaudeGuard-B\mihomo.exe'
        interface = 'Ethernet 2'
        port = 19981
        expectedExitIP = '8.8.8.8'
        node = [ordered]@{
            type = 'ss'
            server = '1.1.1.1'
            port = 8388
            cipher = 'aes-256-gcm'
            password = $PASSWORD
            udp = $true
        }
    }
}
function Vless-Node {
    [ordered]@{
        name = 'JP-VLESS'
        type = 'vless'
        server = '8.8.8.8'
        port = 443
        uuid = $VLESS_UUID
        network = 'tcp'
        tls = $true
        udp = $true
        servername = 'example.com'
    }
}
function With-Node($node) {
    $c = Base-Config
    $c['node'] = $node
    return $c
}

$exitCode = 0
try {
    Run 'valid ss aes-256' { Test-Valid (To-Json (Base-Config)) }
    Run 'valid ss aes-128 name port 1024' {
        $c = Base-Config
        $c['port'] = 1024
        $c['node']['cipher'] = 'aes-128-gcm'
        $c['node']['name'] = 'HK-SS'
        Test-Valid (To-Json $c)
    }
    Run 'ordered adapters' {
        $c = Base-Config
        $c.interface = @('Dr.COM','WLAN','Ethernet 2')
        Test-Valid (To-Json $c)
    }
    Run 'invalid adapter lists' {
        $c = Base-Config
        $c.interface = @()
        Test-Invalid (To-Json $c)
        $c.interface = @('WLAN','wlan')
        Test-Invalid (To-Json $c)
        $c.interface = @('WLAN', ' ')
        Test-Invalid (To-Json $c)
    }
    Run 'valid vless tls' { Test-Valid (To-Json (With-Node (Vless-Node))) }
    Run 'valid vless reality port 65535' {
        $c = With-Node (Vless-Node)
        $c['port'] = 65535
        $c['node']['port'] = 65535
        $c['node']['reality-opts'] = [ordered]@{ 'public-key' = ('A' * 43); 'short-id' = 'a1b2' }
        $c['node']['client-fingerprint'] = 'chrome'
        $c['node']['flow'] = 'xtls-rprx-vision'
        Test-Valid (To-Json $c)
    }
    Run 'valid vless reality without short-id' {
        $c = With-Node (Vless-Node)
        $c['node']['reality-opts'] = [ordered]@{ 'public-key' = ('B' * 43) }
        Test-Valid (To-Json $c)
    }

    Run 'malformed json' {
        Test-Invalid ('{"desktop": "C:\\Synthetic\\Claude.exe", "password": "' + $SENTINEL)
    }
    Run 'top-level array' { Test-Invalid '[]' }
    Run 'duplicate top-level port' {
        $raw = '{"desktop":"C:\\Nonexistent\\Claude\\Claude.exe","core":"C:\\Nonexistent\\ClaudeGuard-B\\mihomo.exe","interface":"Ethernet 2","port":19981,"port":19982,"expectedExitIP":"8.8.8.8","node":{"type":"ss","server":"1.1.1.1","port":8388,"cipher":"aes-256-gcm","password":"' + $SENTINEL + '","udp":true}}'
        Test-Invalid $raw
    }
    Run 'duplicate nested password' {
        $raw = '{"desktop":"C:\\Nonexistent\\Claude\\Claude.exe","core":"C:\\Nonexistent\\ClaudeGuard-B\\mihomo.exe","interface":"Ethernet 2","port":19981,"expectedExitIP":"8.8.8.8","node":{"type":"ss","server":"1.1.1.1","port":8388,"cipher":"aes-256-gcm","password":"' + $SENTINEL + '-first","password":"' + $SENTINEL + '-second","udp":true}}'
        Test-Invalid $raw
    }

    Run 'unknown top-level field secret' {
        $c = Base-Config
        $c[$SENTINEL] = $SENTINEL
        Test-Invalid (To-Json $c)
    }
    foreach ($f in @('desktop', 'core', 'interface', 'port', 'expectedExitIP', 'node')) {
        Run ('missing top-level ' + $f) {
            $c = Base-Config
            [void]$c.Remove($f)
            Test-Invalid (To-Json $c)
        }
    }

    $sharedBadPaths = @(
        'Claude.exe',
        'C:\*\Claude.exe',
        'C:\Apps\..\Claude.exe',
        ('C:\Synthetic\..\' + $SENTINEL + '\Claude.exe'),
        '',
        $null,
        123
    )
    foreach ($field in @('desktop', 'core')) {
        for ($i = 0; $i -lt $sharedBadPaths.Count; $i++) {
            $path = $sharedBadPaths[$i]
            Run ($field + ' bad path #' + $i) {
                $c = Base-Config
                $c[$field] = $path
                Test-Invalid (To-Json $c)
            }
        }
    }
    $desktopBad = @('C:\Claude.exe', 'C:\Apps\bin\Claude.exe', 'C:\Apps\Claude.exe ')
    for ($i = 0; $i -lt $desktopBad.Count; $i++) {
        $path = $desktopBad[$i]
        Run ('desktop bad path specific #' + $i) {
            $c = Base-Config
            $c['desktop'] = $path
            Test-Invalid (To-Json $c)
        }
    }
    $coreBad = @('C:\Tools\claude.exe', 'C:\Tools\mihomo.exe.')
    for ($i = 0; $i -lt $coreBad.Count; $i++) {
        $path = $coreBad[$i]
        Run ('core bad path specific #' + $i) {
            $c = Base-Config
            $c['core'] = $path
            Test-Invalid (To-Json $c)
        }
    }

    foreach ($p in @(1023, 0, -1, 65536, $true, '19981', $null)) {
        Run ('top-level port ' + [string]$p) {
            $c = Base-Config
            $c['port'] = $p
            Test-Invalid (To-Json $c)
        }
    }
    Run 'top-level port float' {
        $raw = '{"desktop":"C:\\Nonexistent\\Claude\\Claude.exe","core":"C:\\Nonexistent\\ClaudeGuard-B\\mihomo.exe","interface":"Ethernet 2","port":19981.5,"expectedExitIP":"8.8.8.8","node":{"type":"ss","server":"1.1.1.1","port":8388,"cipher":"aes-256-gcm","password":"' + $PASSWORD + '","udp":true}}'
        Test-Invalid $raw
    }
    foreach ($p in @(0, 65536, -5, $true, '8388', $null)) {
        Run ('node port ' + [string]$p) {
            $c = Base-Config
            $c['node']['port'] = $p
            Test-Invalid (To-Json $c)
        }
    }

    foreach ($ip in @('192.168.1.1', '10.0.0.1', '127.0.0.1', '192.0.2.10', '224.0.0.1', '::1', 'not-an-ip', 123, $null)) {
        Run ('expectedExitIP ' + [string]$ip) {
            $c = Base-Config
            $c['expectedExitIP'] = $ip
            Test-Invalid (To-Json $c)
        }
    }
    $badServers = @('example.com', '1.2.3.4:443', '127.0.0.1', '10.0.0.1', '192.168.1.1', '169.254.1.1', '0.0.0.0', '100.64.0.1', '224.0.0.1', '2001:db8::1', '::1', '', 1234, $null)
    for ($i = 0; $i -lt $badServers.Count; $i++) {
        $server = $badServers[$i]
        Run ('ss server #' + $i) {
            $c = Base-Config
            $c['node']['server'] = $server
            Test-Invalid (To-Json $c)
        }
    }
    $badVlessServers = @('example.com', '192.168.1.1', '::1', $null)
    for ($i = 0; $i -lt $badVlessServers.Count; $i++) {
        $server = $badVlessServers[$i]
        Run ('vless server #' + $i) {
            $c = With-Node (Vless-Node)
            $c['node']['server'] = $server
            Test-Invalid (To-Json $c)
        }
    }

    $badIfaces = @('', '   ', ' Ethernet', 'a,b', '.', '..', ('x' * 129), 123, $null, ("bad`nname"))
    for ($i = 0; $i -lt $badIfaces.Count; $i++) {
        $iface = $badIfaces[$i]
        Run ('interface #' + $i) {
            $c = Base-Config
            $c['interface'] = $iface
            Test-Invalid (To-Json $c)
        }
    }

    Run 'node string' {
        $c = Base-Config
        $c['node'] = 'not-a-mapping'
        Test-Invalid (To-Json $c)
    }
    Run 'node null' {
        $c = Base-Config
        $c['node'] = $null
        Test-Invalid (To-Json $c)
    }
    Run 'node array' {
        $c = Base-Config
        $c['node'] = @('ss')
        Test-Invalid (To-Json $c)
    }
    Run 'node missing type' {
        $c = Base-Config
        [void]$c['node'].Remove('type')
        Test-Invalid (To-Json $c)
    }
    foreach ($t in @('vmess', 'trojan', 123, $null)) {
        Run ('node type ' + [string]$t) {
            $c = Base-Config
            $c['node']['type'] = $t
            Test-Invalid (To-Json $c)
        }
    }

    foreach ($f in @('server', 'port', 'cipher', 'password', 'udp')) {
        Run ('ss missing ' + $f) {
            $c = Base-Config
            [void]$c['node'].Remove($f)
            Test-Invalid (To-Json $c)
        }
    }
    foreach ($cipher in @('aes-256-cfb', 'chacha20-ietf-poly1305', '', $null, 123)) {
        Run ('ss cipher ' + [string]$cipher) {
            $c = Base-Config
            $c['node']['cipher'] = $cipher
            Test-Invalid (To-Json $c)
        }
    }
    Run 'ss empty password' {
        $c = Base-Config
        $c['node']['password'] = ''
        Test-Invalid (To-Json $c)
    }
    Run 'ss null password' {
        $c = Base-Config
        $c['node']['password'] = $null
        Test-Invalid (To-Json $c)
    }
    Run 'ss non-string password' {
        $c = Base-Config
        $c['node']['password'] = 12345
        Test-Invalid (To-Json $c)
    }
    Run 'ss control password' {
        $c = Base-Config
        $c['node']['password'] = $SENTINEL + "`n" + 'x'
        Test-Invalid (To-Json $c)
    }
    Run 'ss long password' {
        $c = Base-Config
        $c['node']['password'] = 'p' * 1025
        Test-Invalid (To-Json $c)
    }
    foreach ($udp in @($false, $null, 'true', 1)) {
        Run ('ss udp ' + [string]$udp) {
            $c = Base-Config
            $c['node']['udp'] = $udp
            Test-Invalid (To-Json $c)
        }
    }
    Run 'ss plugin secret' {
        $c = Base-Config
        $c['node']['plugin'] = $SENTINEL
        Test-Invalid (To-Json $c)
    }
    Run 'ss plugin-opts' {
        $c = Base-Config
        $c['node']['plugin-opts'] = [ordered]@{ mode = 'websocket' }
        Test-Invalid (To-Json $c)
    }
    Run 'ss tfo' {
        $c = Base-Config
        $c['node']['tfo'] = $true
        Test-Invalid (To-Json $c)
    }
    Run 'ss external-controller' {
        $c = Base-Config
        $c['node']['external-controller'] = '0.0.0.0:9090'
        Test-Invalid (To-Json $c)
    }
    Run 'ss unknown field name secret' {
        $c = Base-Config
        $c['node'][$SENTINEL] = $SENTINEL
        Test-Invalid (To-Json $c)
    }
    Run 'ss empty name' {
        $c = Base-Config
        $c['node']['name'] = ''
        Test-Invalid (To-Json $c)
    }
    Run 'ss control name' {
        $c = Base-Config
        $c['node']['name'] = "bad`nname"
        Test-Invalid (To-Json $c)
    }
    Run 'ss non-string name' {
        $c = Base-Config
        $c['node']['name'] = 123
        Test-Invalid (To-Json $c)
    }

    foreach ($f in @('server', 'port', 'uuid', 'network', 'tls', 'udp')) {
        Run ('vless missing ' + $f) {
            $c = With-Node (Vless-Node)
            [void]$c['node'].Remove($f)
            Test-Invalid (To-Json $c)
        }
    }
    foreach ($net in @('ws', 'grpc', 'tcp ', 'TCP', '', $null)) {
        Run ('vless network ' + [string]$net) {
            $c = With-Node (Vless-Node)
            $c['node']['network'] = $net
            Test-Invalid (To-Json $c)
        }
    }
    foreach ($tls in @($false, $null, 'true', 1)) {
        Run ('vless tls ' + [string]$tls) {
            $c = With-Node (Vless-Node)
            $c['node']['tls'] = $tls
            Test-Invalid (To-Json $c)
        }
    }
    foreach ($udp in @($false, $null, 'true')) {
        Run ('vless udp ' + [string]$udp) {
            $c = With-Node (Vless-Node)
            $c['node']['udp'] = $udp
            Test-Invalid (To-Json $c)
        }
    }
    Run 'vless uuid secret' {
        $c = With-Node (Vless-Node)
        $c['node']['uuid'] = $SENTINEL
        Test-Invalid (To-Json $c)
    }
    Run 'vless uuid empty' {
        $c = With-Node (Vless-Node)
        $c['node']['uuid'] = ''
        Test-Invalid (To-Json $c)
    }
    Run 'vless uuid non-string' {
        $c = With-Node (Vless-Node)
        $c['node']['uuid'] = 123
        Test-Invalid (To-Json $c)
    }
    Run 'vless uuid short' {
        $c = With-Node (Vless-Node)
        $c['node']['uuid'] = '123e4567-e89b-12d3-a456-42661417400'
        Test-Invalid (To-Json $c)
    }
    $extraCases = @(
        @{ field = 'skip-cert-verify'; value = $true },
        @{ field = 'allow-insecure'; value = $true },
        @{ field = 'ws-opts'; value = [ordered]@{ path = '/' } },
        @{ field = 'plugin'; value = $SENTINEL },
        @{ field = 'external-controller'; value = '127.0.0.1:9090' }
    )
    foreach ($ec in $extraCases) {
        $f = $ec.field
        $v = $ec.value
        Run ('vless extra ' + $f) {
            $c = With-Node (Vless-Node)
            $c['node'][$f] = $v
            Test-Invalid (To-Json $c)
        }
    }
    $vlessFieldCases = @(
        @{ field = 'servername'; value = '' },
        @{ field = 'servername'; value = "bad`nhost" },
        @{ field = 'client-fingerprint'; value = 'unknown' },
        @{ field = 'flow'; value = 'xtls-rprx-direct' },
        @{ field = 'flow'; value = '' }
    )
    foreach ($fc in $vlessFieldCases) {
        $f = $fc.field
        $v = $fc.value
        Run ('vless field ' + $f) {
            $c = With-Node (Vless-Node)
            $c['node'][$f] = $v
            Test-Invalid (To-Json $c)
        }
    }
    $realityCases = @(
        'not-a-dict',
        $null,
        [ordered]@{},
        [ordered]@{ 'public-key' = 'bad key!' },
        [ordered]@{ 'public-key' = ('A' * 43); 'unknown' = 1 },
        [ordered]@{ 'public-key' = ('A' * 43); 'short-id' = 'abc' },
        [ordered]@{ 'public-key' = ('A' * 43); 'short-id' = 12 }
    )
    for ($i = 0; $i -lt $realityCases.Count; $i++) {
        $opts = $realityCases[$i]
        Run ('vless reality #' + $i) {
            $c = With-Node (Vless-Node)
            $c['node']['reality-opts'] = $opts
            Test-Invalid (To-Json $c)
        }
    }

    Run 'prepare rejects invalid before writing' {
        Test-InvalidPrepare {
            param($dir)
            $claudeDir = Join-Path $dir 'Claude'
            $toolsDir = Join-Path $dir 'Tools'
            New-Item -ItemType Directory -Force -Path $claudeDir, $toolsDir | Out-Null
            $desktop = Join-Path $claudeDir 'Claude.exe'
            $core = Join-Path $toolsDir 'mihomo.exe'
            [IO.File]::WriteAllText($desktop, '', $utf8NoBom)
            [IO.File]::WriteAllText($core, '', $utf8NoBom)
            $c = Base-Config
            $c['desktop'] = $desktop
            $c['core'] = $core
            $c['expectedExitIP'] = '192.168.1.1'
            $c['node']['password'] = $SENTINEL
            return (To-Json $c)
        }
    }
    Run 'prepare rejects malformed before writing' {
        Test-InvalidPrepare {
            param($dir)
            return ('{"desktop":"C:\\Synthetic\\Claude.exe","password":"' + $SENTINEL)
        }
    }

    Run 'prepare creates only app-config.json rules, check rejects missing core' {
        $dir = New-CaseDir
        $c = Base-Config
        $c.desktop = Join-Path $dir 'Claude.exe'
        $c.core = Join-Path $dir 'mihomo.exe'
        [IO.File]::WriteAllText($c.desktop, '', $utf8NoBom)
        $path = Write-Config $dir (To-Json $c)
        $result = Invoke-Cli 'prepare' $path (Join-Path $dir 'prepare.txt')
        if ($result.ExitCode -ne 0) { throw 'prepare failed' }
        $folder = Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent'
        $entries = @(Get-ChildItem -LiteralPath $folder -Force | Sort-Object Name)
        if ($entries.Count -ne 1 -or $entries[0].PSIsContainer -or $entries[0].Name -cne 'app-config.json') {
            throw ('prepare must generate only app-config.json; got: ' + (($entries | ForEach-Object { $_.Name }) -join ', '))
        }
        if (Test-Path -LiteralPath (Join-Path $folder 'DesktopGate.exe')) { throw 'DesktopGate.exe must not be generated or copied' }
        $json = [IO.File]::ReadAllText((Join-Path $folder 'app-config.json'))
        if ($json.IndexOf('DesktopGate', [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { throw 'DesktopGate must not appear in rules' }
        Assert-NoLeak $json $result
        $rules = ConvertFrom-Json $json
        if ($rules.excludes.Count -ne 1 -or $rules.excludes[0] -cne $c.core) { throw 'wrong core exclusion' }
        $proxies = @($rules.proxies)
        if ($proxies.Count -ne 1) { throw 'expected exactly one proxy rule' }
        $proxy = $proxies[0]
        $names = @($proxy.appNames)
        if ($names.Count -ne 1 -or [string]$names[0] -cne [string]$c.desktop) { throw 'expected exactly one appNames entry equal to desktop' }
        if ($proxy.includeChildren -isnot [bool] -or -not $proxy.includeChildren) { throw 'includeChildren must be true' }
        if ([string]$proxy.socks5ProxyEndpoint -cne '127.0.0.1:19981') { throw 'unexpected proxy endpoint' }
        foreach ($action in 'check','start') {
            $r = Invoke-Cli $action $path (Join-Path $dir "$action.txt")
            if ($r.ExitCode -ne 2) { throw 'missing core not rejected' }
        }
    }
    Run 'escaped duplicate JSON key' {
        Test-Invalid ((To-Json (Base-Config)) -replace '"password":', '"pass\u0077ord":"secret","password":')
    }
    Write-Host ('passed=' + $script:passed + ' failed=' + $script:failed)
    if ($script:failed -gt 0) { $exitCode = 1 }
}
finally {
    if ($null -eq $oldLocal) {
        Remove-Item Env:LOCALAPPDATA -ErrorAction SilentlyContinue
    } else {
        $env:LOCALAPPDATA = $oldLocal
    }
    if ((Split-Path -Leaf $tmp) -like 'cg-transparent-test-*') {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit $exitCode
