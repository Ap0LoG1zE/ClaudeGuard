# Windows 透明代理验收

## 防火墙必测

在普通用户 Windows PowerShell 中，从技能目录执行。把路径换成现场已确认支持 `--transparent audit-locks` 的可信版本。旧版若不认识该参数，不要试运行。

```powershell
.\scripts\audit-claude.ps1 -Exe 'D:\Program Files\ClaudeGuard\ClaudeGuard.exe'
```

[审计脚本](../scripts/audit-claude.ps1) 使用该 EXE 的默认配置，不会安装规则、启动代理或打开 Claude。配置校验失败先修复配置。脚本适用于当前用户注册的 Claude x64 正式包。

- 要求 validate 和 audit-locks 均返回 0、脚本无异常、路径全部匹配。检查输出中的目标列表，「未选择」不能算作已覆盖。
- 路径计数比对 ActiveStore 已启用的出站阻止规则。再由 Guard 核实本地持久来源、所有配置文件、程序完整路径、地址和协议等范围。即使计数齐全，受限规则、全局临时阻断或其他目标缺锁仍可能导致失败。
- 若缺锁，获授权后正常启动托盘同步再重测。只需修复封锁且已确认路径同步时，可获授权后使用 `--transparent install-locks`。它可能立即断开现有连接。不要手动清空旧规则。若系统策略禁止本地规则，报告给管理员。
- 无法访问 Windows、包不受支持或查询失败时，指明具体阻塞项。不得凭源码、截图或模拟测试宣称本机通过。

## 环境与代理

```powershell
Get-Date -Format o
Get-TimeZone
Get-Culture
Get-WinUserLanguageList | Select-Object LanguageTag
w32tm /query /status
Get-NetAdapter | Select-Object Name, Status, InterfaceDescription
Get-Service ProxiFyreService
Get-Process ClaudeGuard*,Claude,Codex,mihomo -ErrorAction SilentlyContinue |
    Select-Object Id, Path
Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' |
    Select-Object ProxyEnable, ProxyServer
```

- 核对 Windows 时区 ID 与实际出口地区及夏令时。系统 UTC 应正确，Guard 允许时钟与代理 HTTPS 响应时间相差两分钟。浏览器实际验证需获准打开相应配置文件，核对 navigator.languages、Intl.DateTimeFormat().resolvedOptions()、当前时区偏移和 WebRTC 策略。
- 用 Get-NetTCPConnection 和 Get-NetUDPEndpoint 查实际端口及 OwningProcess，再按 PID 核对独立核心路径。区分 Clash Verge 和 Guard 的 Mihomo，记录 TUN、系统代理、IPv6 和 DNS 路由。出口 IP 相同无法证明流量经过哪个进程。
- 单独执行 `--transparent check` 会启动临时核心并联网。仅在用户授权、托盘未占用端口且服务已就绪时使用。不要以 start 代替检查。
- 隔离测试使用专用测试目录、规则和可控端点。健康时核对测试进程请求、代理记录和服务端来源；只中断测试代理，确认请求失败且服务端未收到直连，同时无关对照进程仍可联网。恢复后复测并清理本次测试资源。未覆盖的 IPv6、DNS、其他回环代理或外部进程代发须单列。
