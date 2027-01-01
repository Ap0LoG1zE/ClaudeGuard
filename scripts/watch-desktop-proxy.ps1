param(
    [string]$InstallDir,
    [ValidateRange(1,3600)][int]$Seconds = 120
)
$ErrorActionPreference = 'Stop'
if (!$InstallDir) {
    $guards = @(Get-Process -Name ClaudeGuard -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId -and $_.Path })
    if ($guards.Count -ne 1) { throw '无法确定唯一的 Guard 进程，请在防护就绪后再运行。' }
    $InstallDir = Split-Path -Parent $guards[0].Path
}
$runtime = if (Test-Path -LiteralPath (Join-Path $InstallDir 'ClaudeGuard.portable')) {
    Join-Path $InstallDir 'runtime'
} else { Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent' }
Write-Host "Guard 目录 $InstallDir  配置目录 $runtime"
try {
    $cfg = [IO.File]::ReadAllText((Join-Path $runtime 'settings.json')) | ConvertFrom-Json
    $port = [int]$cfg.port
    $core = [string]$cfg.core
    $paths = ([IO.File]::ReadAllText((Join-Path $runtime 'app-env.json')) | ConvertFrom-Json).PSObject.Properties.Name
} catch { throw '无法读取 Guard 配置。请确认安装目录并等待防护就绪。' }
if (!$core -or !$paths -or $port -lt 1024 -or $port -gt 65535) { throw '缺少有效的代理端口、核心或应用路径。' }
$seen = @{}
$timer = [Diagnostics.Stopwatch]::StartNew()
Write-Host "观察 $Seconds 秒。请从原版入口打开应用并产生联网请求。只检查 TCP，不记录请求内容。"
do {
    $clients = @{}
    $owners = @{}
    foreach ($p in Get-Process -Name Claude,ChatGPT,Codex,Antigravity,language_server,agy-desktop-helper,agy-desktop-rtc,([IO.Path]::GetFileNameWithoutExtension($core)) -ErrorAction SilentlyContinue) {
        try {
            $path = $p.Path
            if ($path -eq $core) { $owners[$p.Id] = $true }
            if ($paths -contains $path) {
                $label = if ($path -match '\\(resources|bin\\[^\\]+)\\codex\.exe$') { 'Codex CLI' }
                    elseif ($path -match '\\claude-code\\') { 'Claude Code' }
                    elseif ($path -match '\\Programs\\antigravity\\') { "Antigravity ($($p.ProcessName))" }
                    elseif ($path -eq $cfg.desktop) { 'Claude Desktop' } else { 'Codex Desktop' }
                $clients[$p.Id] = $label
                $processKey = "$label PID=$($p.Id)"
                if (!$seen[$processKey]) { Write-Host "发现 $processKey"; $seen[$processKey]=$true }
            }
        } finally { $p.Dispose() }
    }
    $rows = @(Get-NetTCPConnection | Where-Object State -eq 'Established')
    $peers = @{}
    foreach ($row in $rows) {
        if ([Net.IPAddress]::IsLoopback([Net.IPAddress]$row.LocalAddress)) {
            $peers["$($row.LocalAddress):$($row.LocalPort)/$($row.RemoteAddress):$($row.RemotePort)"] = [int]$row.OwningProcess
        }
    }
    foreach ($row in $rows) {
        $id = [int]$row.OwningProcess
        if (!$clients[$id]) { continue }
        $peer = $peers["$($row.RemoteAddress):$($row.RemotePort)/$($row.LocalAddress):$($row.LocalPort)"]
        $route = if ($row.RemoteAddress -eq '127.0.0.1' -and $row.RemotePort -eq $port) {
            if ($peer -and $owners[$peer]) { "已核对 Mihomo B 双端连接 $port PID=$peer" }
            else { "连接 $port，尚未核实对端" }
        } elseif ([Net.IPAddress]::IsLoopback([Net.IPAddress]$row.RemoteAddress)) {
            $name = if ($peer) { (Get-Process -Id $peer -ErrorAction SilentlyContinue).ProcessName }
            "其他本机端口 $($row.RemotePort) 对端 $name PID=$peer"
        } else { '非回环目标，无法仅据此判断代理路径' }
        $key = "$($clients[$id]) PID=$id  $route"
        $observed = $true
        if (!$seen[$key]) { Write-Host "$(Get-Date -Format HH:mm:ss)  $key"; $seen[$key]=$true }
    }
    Start-Sleep -Milliseconds 300
} while ($timer.Elapsed.TotalSeconds -lt $Seconds)
if (!$observed) { Write-Host '未观察到匹配的 TCP 连接，结果不确定。' }
Write-Host '仅显示采样期间的进程连接。短连接、UDP 和 ProxiFyre 代发可能看不到，无法据此证明全部流量的出口。'
