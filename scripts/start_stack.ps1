param([int]$LauncherPid = 0, [switch]$TransparentDesktop)

# Opt in before the legacy elevation and Clash configuration paths.
if ($TransparentDesktop) {
    $ErrorActionPreference = 'Stop'
    $entry = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\ClaudeGuard.exe'
    $session = Start-Process -FilePath $entry -ArgumentList '--transparent start' -PassThru -Wait
    exit $session.ExitCode
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $psExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $argLine = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $PSCommandPath + '"'
    if ($LauncherPid -gt 0) { $argLine += ' -LauncherPid ' + $LauncherPid }
    try { Start-Process -FilePath $psExe -Verb RunAs -ArgumentList $argLine | Out-Null } catch { exit 2 }
    exit 0
}

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtime = Join-Path $root 'runtime'
$logDir = Join-Path $runtime 'logs'
if (-not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }
$logFile = Join-Path $logDir ('stack-' + (Get-Date -Format 'yyyyMMdd') + '.log')
$statusPath = Join-Path $runtime 'status.json'
$cfgPath = Join-Path $runtime 'config.json'
$guardExe = Join-Path $root 'bin\ClaudeGuard.exe'
if (-not (Test-Path -LiteralPath $cfgPath)) {
    $example = Join-Path $PSScriptRoot 'legacy.config.example.json'
    if (-not (Test-Path -LiteralPath $example)) { throw '缺少 scripts\legacy.config.example.json' }
    Copy-Item -LiteralPath $example -Destination $cfgPath
}

function Write-Log([string]$m) {
    try { [IO.File]::AppendAllText($logFile, (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' | ' + $m + "`r`n", (New-Object System.Text.UTF8Encoding($false))) } catch { }
    Write-Host $m
}

if ($LauncherPid -gt 0) { try { Wait-Process -Id $LauncherPid -Timeout 5 -ErrorAction SilentlyContinue } catch { } }

function Get-YamlTopLevel([string]$text, [string]$key) {
    $m = [regex]::Match($text, '(?m)^' + [regex]::Escape($key) + ':[ \t]*([^\r\n]*)')
    if ($m.Success) { return $m.Groups[1].Value.Trim() }
    return $null
}

function Set-YamlTopLevel([string]$text, [string]$key, [string]$value) {
    $pattern = '(?m)^' + [regex]::Escape($key) + ':[^\r\n]*'
    $rx = New-Object System.Text.RegularExpressions.Regex($pattern)
    if ($rx.IsMatch($text)) { return $rx.Replace($text, ($key + ': ' + $value), 1) }
    return $text.TrimEnd() + "`r`n" + $key + ': ' + $value + "`r`n"
}

function Find-ClashVergeConfig {
    $cands = @(
        (Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev\verge.yaml'),
        (Join-Path $env:APPDATA 'clash-verge\verge.yaml')
    )
    foreach ($c in $cands) { if (Test-Path -LiteralPath $c) { return $c } }
    try {
        foreach ($d in Get-ChildItem -LiteralPath $env:APPDATA -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'clash.*verge|verge.*clash' }) {
            $c = Join-Path $d.FullName 'verge.yaml'
            if (Test-Path -LiteralPath $c) { return $c }
        }
    } catch { }
    return $null
}

function Ensure-ClashConfig([bool]$wantTun, [bool]$wantSystemProxy) {
    $vf = Find-ClashVergeConfig
    if (-not $vf) { Write-Log 'WARN: 找不到 Clash Verge 的 verge.yaml，跳过写入轻量/代理/TUN 设置'; return $false }
    $old = [IO.File]::ReadAllText($vf)
    $new = $old
    $new = Set-YamlTopLevel $new 'enable_silent_start' 'true'
    $new = Set-YamlTopLevel $new 'enable_auto_light_weight_mode' 'true'
    if ($wantTun) { $new = Set-YamlTopLevel $new 'enable_tun_mode' 'true' }
    if ($wantSystemProxy) { $new = Set-YamlTopLevel $new 'enable_system_proxy' 'true' }
    if ($new -ne $old) {
        $bak = $vf + '.before-stack'
        if (-not (Test-Path -LiteralPath $bak)) { Copy-Item -LiteralPath $vf -Destination $bak -Force }
        [IO.File]::WriteAllText($vf, $new, (New-Object System.Text.UTF8Encoding($false)))
        Write-Log ('Clash Verge：已写入启动与所需代理设置 (TUN=' + $wantTun + ', systemProxy=' + $wantSystemProxy + ')')
        return $true
    }
    Write-Log ('Clash Verge：启动与所需代理设置已就绪 (TUN=' + $wantTun + ', systemProxy=' + $wantSystemProxy + ')')
    return $false
}

function Get-ClashExecutable {
    $choice = Join-Path $runtime 'clash-verge.path'
    if (Test-Path -LiteralPath $choice) {
        $p = ([IO.File]::ReadAllText($choice)).Trim()
        if ($p -and (Test-Path -LiteralPath $p) -and ((Split-Path $p -Leaf) -match '^clash-verge.*\.exe$')) { return $p }
    }
    $proc = Get-Process -Name 'clash-verge' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($proc -ne $null) {
        try { if ($proc.Path -and (Test-Path -LiteralPath $proc.Path)) { return $proc.Path } } catch { }
    }
    $roots = @(
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
    )
    foreach ($r in $roots) {
        if (-not (Test-Path -LiteralPath $r)) { continue }
        foreach ($k in Get-ChildItem -LiteralPath $r -ErrorAction SilentlyContinue) {
            $p = Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue
            if ($p -and $p.DisplayName -and ($p.DisplayName -match 'Clash Verge')) {
                $di = [string]$p.DisplayIcon
                if ($di) {
                    $di = $di.Trim()
                    if ($di.StartsWith('"')) {
                        $j = $di.IndexOf('"', 1)
                        if ($j -gt 1) { $di = $di.Substring(1, $j - 1) }
                    } else { $di = ($di -split ',')[0] }
                    if ($di -and (Test-Path -LiteralPath $di)) { return $di }
                }
                $loc = ([string]$p.InstallLocation).Trim().Trim('"')
                if ($loc) {
                    foreach ($n in @('clash-verge.exe', 'clash-verge-rev.exe')) {
                        $cand = Join-Path $loc $n
                        if (Test-Path -LiteralPath $cand) { return $cand }
                    }
                }
            }
        }
    }
    $shortcutRoots = @(
        [Environment]::GetFolderPath('Programs'),
        (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'),
        [Environment]::GetFolderPath('Desktop'),
        [Environment]::GetFolderPath('CommonDesktopDirectory')
    )
    $ws = New-Object -ComObject WScript.Shell
    foreach ($sr in $shortcutRoots) {
        if ($sr -and (Test-Path -LiteralPath $sr)) {
            foreach ($f in Get-ChildItem -LiteralPath $sr -Recurse -Filter '*.lnk' -ErrorAction SilentlyContinue) {
                if ($f.Name -notmatch 'clash|verge') { continue }
                try {
                    $sc = $ws.CreateShortcut($f.FullName)
                    if ($sc.TargetPath -and (Test-Path -LiteralPath $sc.TargetPath) -and ((Split-Path $sc.TargetPath -Leaf) -match '^clash-verge.*\.exe$')) { return $sc.TargetPath }
                } catch { }
            }
        }
    }
    foreach ($n in @('clash-verge', 'clash-verge.exe')) {
        $cmd = Get-Command $n -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cmd -and $cmd.Source -and (Test-Path -LiteralPath $cmd.Source)) { return $cmd.Source }
    }
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $ofd = New-Object System.Windows.Forms.OpenFileDialog
        $ofd.Title = '找不到 Clash Verge，请选择 clash-verge.exe'
        $ofd.Filter = 'Clash Verge (clash-verge.exe)|clash-verge.exe|EXE|*.exe'
        if ($ofd.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK -and (Test-Path -LiteralPath $ofd.FileName)) {
            [IO.File]::WriteAllText($choice, $ofd.FileName, (New-Object System.Text.UTF8Encoding($false)))
            return $ofd.FileName
        }
    } catch { }
    return $null
}

function Get-ClashProcesses([string]$exePath) {
    $found = @()
    foreach ($p in Get-Process -ErrorAction SilentlyContinue) {
        try { if ($p.Path -and ($p.Path -ieq $exePath)) { $found += $p } } catch { }
    }
    return $found
}

function Test-LocalPort([string]$proxyHost, [int]$port) {
    $c = New-Object System.Net.Sockets.TcpClient
    try {
        $ar = $c.BeginConnect($proxyHost, $port, $null, $null)
        if ($ar.AsyncWaitHandle.WaitOne(400)) { $c.EndConnect($ar); return $true }
    } catch { }
    finally { try { $c.Close() } catch { } }
    return $false
}

function Test-SystemProxy([string]$proxyHost, [int]$port) {
    $p = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
    if (-not $p -or $p.ProxyEnable -ne 1) { return $false }
    if (-not $p.ProxyServer) { return $false }
    foreach ($raw in ([string]$p.ProxyServer).Split(';')) {
        $entry = $raw.Trim()
        if (-not $entry) { continue }
        $eq = $entry.IndexOf('=')
        if ($eq -ge 0) {
            $proto = $entry.Substring(0, $eq).Trim().ToLowerInvariant()
            if ($proto -ne 'http' -and $proto -ne 'https') { continue }
            $entry = $entry.Substring($eq + 1).Trim()
        }
        if ($entry -match '^https?://') { $entry = $entry -replace '^https?://', '' }
        $entry = $entry.TrimEnd('/')
        $h = ''
        $pt = 0
        if ($entry.StartsWith('[')) {
            $close = $entry.IndexOf(']')
            if ($close -lt 0) { continue }
            $h = $entry.Substring(1, $close - 1)
            if ($close + 1 -lt $entry.Length -and $entry[$close + 1] -eq ':') {
                if (-not [int]::TryParse($entry.Substring($close + 2), [ref]$pt)) { continue }
            }
        } else {
            $colon = $entry.LastIndexOf(':')
            if ($colon -lt 1) { continue }
            $h = $entry.Substring(0, $colon)
            if (-not [int]::TryParse($entry.Substring($colon + 1), [ref]$pt)) { continue }
        }
        if ($pt -eq $port -and $h.Trim() -ieq $proxyHost.Trim()) { return $true }
    }
    return $false
}

function Test-TunAdapter([string]$name) {
    $a = Get-NetAdapter -Name $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $a -or $a.Status -ne 'Up') { return $false }
    $ip = Get-NetIPAddress -InterfaceAlias $name -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -notmatch '^169\.254\.' } | Select-Object -First 1
    return ($ip -ne $null)
}

function Test-ClashReady([string]$proxyHost, [int]$port, [string]$tunName, [bool]$needTun, [bool]$needSystemProxy) {
    if (-not (Test-LocalPort $proxyHost $port)) { return $false }
    if ($needSystemProxy -and -not (Test-SystemProxy $proxyHost $port)) { return $false }
    if ($needTun -and -not (Test-TunAdapter $tunName)) { return $false }
    return $true
}

function Wait-ClashReady([string]$proxyHost, [int]$port, [string]$tunName, [bool]$needTun, [bool]$needSystemProxy, [int]$seconds) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $seconds) {
        if (Test-ClashReady $proxyHost $port $tunName $needTun $needSystemProxy) { return $true }
        Start-Sleep -Milliseconds 700
    }
    Write-Log ('Clash 未就绪：port=' + (Test-LocalPort $proxyHost $port) + ' needSystemProxy=' + $needSystemProxy + ' systemProxy=' + (Test-SystemProxy $proxyHost $port) + ' needTun=' + $needTun + ' tun=' + (Test-TunAdapter $tunName))
    return $false
}

function Test-GuardHealthy([DateTime]$since) {
    try {
        if (-not (Test-Path -LiteralPath $statusPath)) { return $false }
        if ((Get-Item -LiteralPath $statusPath).LastWriteTime -lt $since) { return $false }
        $s = [IO.File]::ReadAllText($statusPath) | ConvertFrom-Json
        return ($s.healthy -eq $true -and $s.admin -eq $true -and $s.blocked -ne $true)
    } catch { return $false }
}

function Start-GuardElevated {
    Write-Log 'ClaudeGuard：以管理员启动'
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $guardExe
    $psi.Arguments = '--tray --config "' + $cfgPath + '"'
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.WindowStyle = 'Hidden'
    [void][System.Diagnostics.Process]::Start($psi)
}

$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Local\ClaudeGuardStackLauncher', [ref]$created)
if (-not $created) { Write-Host '另一个 ClaudeGuard 启动链正在运行'; exit 0 }

try {
    $cfg = [IO.File]::ReadAllText($cfgPath) | ConvertFrom-Json
    $port = 0
    if ($null -ne $cfg.localProxyPort) { $port = [int]$cfg.localProxyPort }
    if ($port -le 0) { throw 'config.json 缺少有效的 localProxyPort；请按实际代理端口填写' }
    $proxyHost = '127.0.0.1'
    if ($cfg.localProxyHost) { $proxyHost = [string]$cfg.localProxyHost }
    $tunName = ''
    if ($cfg.tunAdapterName) { $tunName = [string]$cfg.tunAdapterName }
    $needTun = $true
    if ($cfg.PSObject.Properties.Name -contains 'requireTun' -and $cfg.requireTun -eq $false) { $needTun = $false }
    $needSystemProxy = $false
    if ($cfg.PSObject.Properties.Name -contains 'requireSystemProxy' -and $cfg.requireSystemProxy -eq $true) { $needSystemProxy = $true }
    if ($needTun -and -not $tunName) { throw 'config.json 缺少 tunAdapterName；请填写 TUN 网卡名或把 requireTun 设为 false' }

    $clash = Get-ClashExecutable
    if (-not $clash) { throw '找不到 Clash Verge（可运行一次本脚本并用弹窗选择 clash-verge.exe）' }
    Write-Log ('Clash Verge: ' + $clash)
    $changed = Ensure-ClashConfig $needTun $needSystemProxy
    $clashRunning = @(Get-ClashProcesses $clash)
    if ($clashRunning.Count -gt 0 -and $changed) {
        Write-Log 'Clash Verge 正在运行但需要应用轻量/代理/TUN 设置，重启它以应用'
        try { $clashRunning | Stop-Process -Force -ErrorAction SilentlyContinue } catch { }
        Start-Sleep -Milliseconds 700
        $clashRunning = @(Get-ClashProcesses $clash)
    }
    if ($clashRunning.Count -eq 0 -and -not $changed -and (Test-ClashReady $proxyHost $port $tunName $needTun $needSystemProxy)) {
        Write-Log 'Clash Verge：已在运行（端口/代理/TUN 已就绪）'
    } elseif ($clashRunning.Count -eq 0) {
        Start-Process -FilePath $clash -WorkingDirectory (Split-Path -Parent $clash)
        Write-Log 'Clash Verge：已启动（静默启动配置 => 轻量模式）'
    } else {
        Write-Log 'Clash Verge：已在运行'
    }

    if (-not (Wait-ClashReady $proxyHost $port $tunName $needTun $needSystemProxy 60)) { throw ('Clash Verge 60 秒内未到本机端口/所需系统代理/TUN；环境未就绪') }
    $readyParts = @('本机端口已通')
    if ($needSystemProxy) { $readyParts += '系统代理已就绪' }
    if ($needTun) { $readyParts += 'TUN 已就绪' }
    Write-Log ($readyParts -join '，')

    $gproc = @(Get-Process -Name 'ClaudeGuard' -ErrorAction SilentlyContinue | Select-Object -First 1)
    if ($gproc.Count -gt 0) {
        $exeTime = (Get-Item -LiteralPath $guardExe).LastWriteTime
        $stale = @($gproc | Where-Object { $_.StartTime -lt $exeTime.AddSeconds(-2) })
        if ($stale.Count -gt 0) { throw 'ClaudeGuard 正在运行旧版本：请先从托盘菜单退出 ClaudeGuard，再重新运行快捷方式' }
    }
    if ($gproc.Count -eq 0) {
        $t0 = Get-Date
        Start-GuardElevated
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline) {
            if (Test-GuardHealthy $t0) { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not (Test-GuardHealthy $t0)) { throw 'ClaudeGuard 120 秒内未达到 healthy/admin=true（可能 UAC 被取消，或健康检查未通过）' }
        Write-Log 'ClaudeGuard：healthy=true'
    } else {
        $deadline = (Get-Date).AddSeconds(30)
        $last = (Get-Item -LiteralPath $statusPath -ErrorAction SilentlyContinue).LastWriteTime
        while ((Get-Date) -lt $deadline -and -not (Test-GuardHealthy (Get-Date).AddSeconds(-10))) { Start-Sleep -Milliseconds 500 }
        if (-not (Test-GuardHealthy (Get-Date).AddSeconds(-10))) { throw 'ClaudeGuard 进程在跑但 status 不健康/未更新；环境未就绪' }
        Write-Log 'ClaudeGuard：已在运行且 healthy=true'
    }

    Write-Log '环境正常，可以打开 Claude Desktop'
}
catch {
    Write-Log ('ERROR: ' + $_.Exception.Message)
    try { $ws = New-Object -ComObject WScript.Shell; [void]$ws.Popup(("环境未就绪：" + $_.Exception.Message), 25, 'ClaudeGuard 启动链', 16) } catch { }
}
finally {
    try { $mutex.ReleaseMutex() } catch { }
    try { $mutex.Dispose() } catch { }
}
