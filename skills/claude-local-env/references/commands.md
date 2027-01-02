# 网络防护验收

## 只读检查

在安装目录用普通用户的 Windows PowerShell 运行。先确认版本支持以下审计命令。

```powershell
$exe = (Resolve-Path .\ClaudeGuard.exe).Path
& .\skills\claude-local-env\scripts\audit-claude.ps1 -Exe $exe
$report = Join-Path $env:TEMP ("guard-" + [guid]::NewGuid() + ".txt")
$p = Start-Process -FilePath $exe -ArgumentList ('--transparent audit-loopback --out "' + $report + '"') -Wait -PassThru
Get-Content -LiteralPath $report -Encoding UTF8
$p.ExitCode
```

[审计脚本](../scripts/audit-claude.ps1)检查当前用户的 x64 Claude 程序包，逐个比对安装目录中的 EXE 和生效的出站封锁。记录覆盖数、漏项、`validate` 和 `audit-locks` 的退出码。未选择的应用单独列出。

`audit-loopback` 应返回 0，报告的端口应与配置一致。核对路径及程序包规则。没有对应身份的辅助进程仍需检查完整路径。任一检查失败时，先修复再复测。

## 核对流量

```powershell
$port = (Get-Content .\runtime\settings.json -Raw -Encoding UTF8 | ConvertFrom-Json).port
Get-NetTCPConnection -LocalPort $port -State Listen
Get-NetUDPEndpoint -LocalPort $port
Get-NetTCPConnection -RemotePort $port -State Established
```

按 `OwningProcess` 查进程路径，确认监听者是安装目录中的专用 Mihomo，并核对客户端连接。端口相同不能证明出口相同。仅在获准联网时验证实际出口。

## 隔离测试

使用独立测试程序、端口和规则。先确认请求能通过测试代理，再停止该代理，验证目标端没有收到直连且无关程序仍可联网。恢复代理后复测，最后清理测试资源。

测试版本更新时，在旧路径规则尚未同步时启动同一程序包的新版本，检查其他回环端口的 TCP 和 UDP 是否被拦截。分别记录本机通信、公网连接和真实客户端的结果。
