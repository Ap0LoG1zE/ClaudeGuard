param([switch]$NoClaude, [int]$LauncherPid = 0)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtime = Join-Path $root 'runtime'
$logDir = Join-Path $runtime 'logs'
if (-not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }
$logFile = Join-Path $logDir ('stack-' + (Get-Date -Format 'yyyyMMdd') + '.log')
$statusPath = Join-Path $runtime 'status.json'
$guardScript = Join-Path $runtime 'start_guard.ps1'
$guardExe = Join-Path $root 'bin\ClaudeGuard.exe'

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

function Ensure-ClashConfig {
    $vf = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev\verge.yaml'
    if (-not (Test-Path -LiteralPath $vf)) { Write-Log ('WARN: 找不到 ' + $vf + '，跳过写入轻量/代理/TUN 设置'); return $false }
    $old = [IO.File]::ReadAllText($vf)
    $new = $old
    $new = Set-YamlTopLevel $new 'enable_silent_start' 'true'
    $new = Set-YamlTopLevel $new 'enable_auto_light_weight_mode' 'true'
    $new = Set-YamlTopLevel $new 'enable_system_proxy' 'true'
    $new = Set-YamlTopLevel $new 'enable_tun_mode' 'true'
    if ($new -ne $old) {
        $bak = $vf + '.before-stack'
        if (-not (Test-Path -LiteralPath $bak)) { Copy-Item -LiteralPath $vf -Destination $bak -Force }
        [IO.File]::WriteAllText($vf, $new, (New-Object System.Text.UTF8Encoding($false)))
        Write-Log 'Clash Verge：已写入 silent-start=轻量模式、系统代理=on、TUN=on'
        return $true
    }
    Write-Log 'Clash Verge：轻量/系统代理/TUN 设置已是 on'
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

function Test-LocalPort([int]$port) {
    $c = New-Object System.Net.Sockets.TcpClient
    try {
        $ar = $c.BeginConnect('127.0.0.1', $port, $null, $null)
        if ($ar.AsyncWaitHandle.WaitOne(400)) { $c.EndConnect($ar); return $true }
    } catch { }
    finally { try { $c.Close() } catch { } }
    return $false
}

function Test-SystemProxy([int]$port) {
    $p = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
    if (-not $p -or $p.ProxyEnable -ne 1) { return $false }
    if (-not $p.ProxyServer) { return $false }
    return ([string]$p.ProxyServer -match (':' + $port + '(\s|;|$)'))
}

function Test-TunAdapter([string]$name) {
    $a = Get-NetAdapter -Name $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $a -or $a.Status -ne 'Up') { return $false }
    $ip = Get-NetIPAddress -InterfaceAlias $name -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -notmatch '^169\.254\.' } | Select-Object -First 1
    return ($ip -ne $null)
}

function Wait-ClashReady([int]$port, [string]$tunName, [bool]$needTun, [int]$seconds) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $seconds) {
        $portOk = Test-LocalPort $port
        $sysOk = Test-SystemProxy $port
        $tunOk = (-not $needTun) -or (Test-TunAdapter $tunName)
        if ($portOk -and $sysOk -and $tunOk) { return $true }
        Start-Sleep -Milliseconds 700
    }
    Write-Log ('Clash 未就绪：port=' + (Test-LocalPort $port) + ' systemProxy=' + (Test-SystemProxy $port) + ' tun=' + (Test-TunAdapter $tunName))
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
    Write-Log 'ClaudeGuard：请求管理员权限（UAC 点是）'
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe')
    $psi.Arguments = '-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $guardScript + '"'
    $psi.Verb = 'runas'
    $psi.UseShellExecute = $true
    $psi.WindowStyle = 'Hidden'
    [void][System.Diagnostics.Process]::Start($psi)
}

$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Local\ClaudeGuardStackLauncher', [ref]$created)
if (-not $created) { Write-Host '另一个 ClaudeGuard 启动链正在运行'; exit 0 }

try {
    $cfg = [IO.File]::ReadAllText((Join-Path $runtime 'config.json')) | ConvertFrom-Json
    $port = 7897
    if ($cfg.localProxyPort) { $port = [int]$cfg.localProxyPort }
    $tunName = 'Meta'
    if ($cfg.tunAdapterName) { $tunName = [string]$cfg.tunAdapterName }
    $needTun = $true
    if ($cfg.PSObject.Properties.Name -contains 'requireTun' -and $cfg.requireTun -eq $false) { $needTun = $false }

    $clash = Get-ClashExecutable
    if (-not $clash) { throw '找不到 Clash Verge（可运行一次本脚本并用弹窗选择 clash-verge.exe）' }
    Write-Log ('Clash Verge: ' + $clash)
    $changed = Ensure-ClashConfig
    $clashRunning = @(Get-Process -Name 'clash-verge' -ErrorAction SilentlyContinue)
    if ($clashRunning.Count -gt 0 -and $changed) {
        Write-Log 'Clash Verge 正在运行但需要应用轻量/代理/TUN 设置，重启它以应用'
        try { $clashRunning | Stop-Process -Force -ErrorAction SilentlyContinue } catch { }
        Start-Sleep -Milliseconds 700
        $clashRunning = @(Get-Process -Name 'clash-verge' -ErrorAction SilentlyContinue)
    }
    if ($clashRunning.Count -eq 0) {
        Start-Process -FilePath $clash -WorkingDirectory (Split-Path -Parent $clash)
        Write-Log 'Clash Verge：已启动（静默启动配置 => 轻量模式）'
    } else {
        Write-Log 'Clash Verge：已在运行'
    }

    if (-not (Wait-ClashReady $port $tunName $needTun 60)) { throw ('Clash Verge 60 秒内未到本机端口/系统代理/TUN 全部就绪；未启动 Claude') }
    Write-Log '系统代理=on，TUN=on，本机端口已通'

    $gproc = @(Get-Process -Name 'ClaudeGuard' -ErrorAction SilentlyContinue | Select-Object -First 1)
    if ($gproc.Count -gt 0) {
        $exeTime = (Get-Item -LiteralPath $guardExe).LastWriteTime
        $stale = @($gproc | Where-Object { $_.StartTime -lt $exeTime.AddSeconds(-2) })
        if ($stale.Count -gt 0) { throw 'ClaudeGuard 正在运行旧版本：托盘右键“解除拦截并退出”后再点 ClaudeGuard 快捷方式' }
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
        if (-not (Test-GuardHealthy (Get-Date).AddSeconds(-10))) { throw 'ClaudeGuard 进程在跑但 status 不健康/未更新；未启动 Claude' }
        Write-Log 'ClaudeGuard：已在运行且 healthy=true'
    }

    if (-not $NoClaude) {
        $cp = @(Get-Process -Name 'claude' -ErrorAction SilentlyContinue)
        if ($cp.Count -gt 0) {
            $main = $cp | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
            if ($main -ne $null) {
                try {
                    $sh = New-Object -ComObject WScript.Shell
                    if ($sh.AppActivate($main.Id)) { Write-Log 'Claude Desktop：已在运行，已切到前台' }
                    else { Write-Log 'Claude Desktop：已在运行' }
                } catch { Write-Log 'Claude Desktop：已在运行' }
            } else { Write-Log 'Claude Desktop：已在运行' }
        }
        else {
            $alias = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\claude-desktop.exe'
            if (-not (Test-Path -LiteralPath $alias)) { throw '找不到 Claude Desktop 的 claude-desktop.exe alias' }
            Start-Process -FilePath $alias | Out-Null
            Write-Log 'Claude Desktop：已启动'
        }
    }
}
catch {
    Write-Log ('ERROR: ' + $_.Exception.Message)
    try { $ws = New-Object -ComObject WScript.Shell; [void]$ws.Popup(("Claude 未启动：" + $_.Exception.Message), 25, 'ClaudeGuard 启动链', 16) } catch { }
}
finally {
    try { $mutex.ReleaseMutex() } catch { }
    try { $mutex.Dispose() } catch { }
}
