# 通用命令速查

所有值都必须来自用户的环境。先设置运行时变量（示例用占位符，不要把占位符当真实配置）：

```powershell
$egressCountry = '<user exit country>'
$egressRegion  = '<user exit region>'
$expectedTz    = '<IANA tz>'
$expectedLocale= '<locale>'
$proxyHost     = '127.0.0.1'         # 通常；以用户配置为准
$proxyPort     = <from Clash config> # 不要假设端口
$tunName       = '<from Clash config>'
$exe           = '<用户实际放置的 ClaudeGuard.exe>'
```

## 系统时区与语言

```powershell
Get-Date -Format o
Get-TimeZone | Select-Object Id, BaseUtcOffset, SupportsDaylightSavingTime
(Get-Service tzautoupdate).StartType
(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\tzautoupdate').Start
(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\TimeZoneInformation').TimeZoneKeyName
(Get-Culture).Name
Get-WinHomeLocation
(Get-ItemProperty 'HKCU:\Control Panel\International').LocaleName
Get-ItemProperty 'HKCU:\Software\Policies\Microsoft\Edge' -ErrorAction SilentlyContinue |
  Select-Object DefinePreferredLanguages
```

将实际值与 `$expectedTz` / `$expectedLocale` 比；不要抄此前的样本。

## Edge 偏好（先正常关闭 Edge 并备份）

路径用 `%LOCALAPPDATA%`：

```powershell
$ud = "$env:LOCALAPPDATA\Microsoft\Edge\User Data"
$ls = Get-Content "$ud\Local State" -Raw -Encoding UTF8 | ConvertFrom-Json
$pr = Get-Content "$ud\Default\Preferences" -Raw -Encoding UTF8 | ConvertFrom-Json
$ls.intl | ConvertTo-Json -Depth 4
$pr.intl | ConvertTo-Json -Depth 4
$pr.webrtc | ConvertTo-Json -Depth 4
```

- 页面实际值（languages / Intl locale / timeZone / `Date.getTimezoneOffset()`）才是判据。
- WebRTC 建议：`ip_handling_policy=disable_non_proxied_udp`、`multiple_routes_enabled=false`、`nonproxied_udp_enabled=false`（改完保留其余偏好）。
- `selected_languages` 可能被账号同步覆回；策略与页面实测优先。改 JSON 保持 UTF-8 无 BOM。

## IPv6 / TUN

```powershell
Get-NetAdapter -IncludeHidden | Where-Object Status -eq Up |
  Select-Object Name, InterfaceDescription, ifIndex
Get-NetAdapterBinding -ComponentID ms_tcpip6 | Select-Object Name, Enabled
Get-NetIPAddress -AddressFamily IPv6 | Where-Object IPAddress -notmatch '^(fe80:|::1$)'
Get-NetRoute -AddressFamily IPv6 -DestinationPrefix '::/0' -ErrorAction SilentlyContinue
Get-NetIPAddress -InterfaceAlias $tunName -AddressFamily IPv4
Get-DnsClientServerAddress | Where-Object ServerAddresses |
  Select-Object InterfaceAlias, AddressFamily, ServerAddresses
Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters' |
  Select-Object DisabledComponents
```

用配置中的假 IP 网段/DNS 判断，不要假设具体网段；不要关闭用户的 TUN 来“修复”问题。

## Clash 实时状态

- 数据目录：`%APPDATA%\io.github.clash-verge-rev.clash-verge-rev`。
- 从 `clash-verge.yaml` 读 `mixed-port`、`tun.enable`、组名；实际控制管道从 `\\.\pipe\` 枚举（不要依赖旧的 pipe 名字）：

```powershell
Get-ChildItem \\.\pipe\ | Where-Object Name -match 'mihomo' | Select-Object Name
Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq $proxyPort
Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' |
  Select-Object ProxyEnable, ProxyServer
```

- 用 Node `http.request({socketPath:'\\\\.\\pipe\\<实际管道>', path:'/configs', headers:{Authorization:'Bearer <secret>'}})` 读 `/configs`、`/proxies`、`/rules`、`/connections`。不要把 secret 打印出来。
- 期望：`mode=rule`、TUN 开、`$proxyPort` 在监听；看 `claude.ai`/`claude.com`/`claudeusercontent.com`/`anthropic.com`/keyword claude/anthropic 规则，其目标组内节点都在 `$egressCountry/$egressRegion`、不含 DIRECT/其它地区/会漂移的自动组。
- 改持久 profile 并备份；重载后读 `/rules`，再用 `/connections` 看真实 `host/chains/rule/rulePayload`。

## ClaudeGuard（以发布包 README 为准）

```powershell
Get-Process ClaudeGuard -ErrorAction SilentlyContinue | Select-Object Id, Path, StartTime
$writable = $env:TEMP  # 若 exe 位于低完整性/受限目录，改用它能写的目录
& $exe --check-once --out (Join-Path $writable 'cg-check.json')
Get-Content (Join-Path $writable 'cg-check.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Get-NetFirewallRule -DisplayName 'ClaudeGuard-*' -ErrorAction SilentlyContinue |
  Select-Object DisplayName, Enabled, Direction, Action
```

- 不要手拼源码目录/状态路径；`--check-once --out` 不依赖状态文件位置。状态/日志的默认位置看该版本 README，可用 `CLAUDEGUARD_RUNTIME` 覆盖。
- `direct_lock`、`fingerprint` 等字段存在与否取决于版本；`--apply-direct-lock` / `--unlock-direct-lock` 等选项先看 README。
- 防火墙方向必须是 **Outbound**。只看“block rule ok=True”不算验证。
- 当前默认：`blockOnUnverifiedEgress=true`（出口超时也阻断）、`failClosedOnStart=true`、`lockClaudeDirect=true`。`checking` / `egress_pending=true` 表示首次出口结果未到；`healthy=true` 且 `blocked=true` 表示规则正在清理重试，不能当已恢复。
- 失败排查看该版本 README/日志；`--unblock` 只删临时规则。不要把 secret 或真实出口 IP 写进日志/文档。

## Claude Desktop MSIX（动态发现）

```powershell
$pkg = Get-AppxPackage -Name Claude
$pkg | Select-Object Name, Version, PackageFullName, InstallLocation
$app = Join-Path $pkg.InstallLocation 'app'
Get-ChildItem -LiteralPath $app -Force | Select-Object Name, Length
```

- 用 `$pkg.InstallLocation`，不要写死带版本号的 WindowsApps 路径。
- 启动别名通常是 `%LOCALAPPDATA%\Microsoft\WindowsApps\claude-desktop.exe`；以实际为准。
- 桌面快捷方式：`$desktop = [Environment]::GetFolderPath('Desktop')`；不要把某个用户桌面路径写进脚本。
- 日志数据通常在 `%LOCALAPPDATA%\Claude\logs\main.log` 和 `%LOCALAPPDATA%\Packages\<package>\LocalCache\Roaming\Claude`；包名用 `$pkg.PackageFamilyName` / `$pkg.InstallLocation` 取。
- `Get-AppxPackageManifest $pkg` 可查 `runFullTrust` 等声明；它是全信任 Electron 应用，不是文件沙箱。

## 代理环境变量（按需）

```powershell
Get-ItemProperty HKCU:\Environment | Select-Object HTTPS_PROXY, HTTP_PROXY, NO_PROXY
Get-Content "$env:USERPROFILE\.claude\settings.json" -Raw
```

期望 `HTTPS_PROXY=HTTP_PROXY=http://${proxyHost}:${proxyPort}`、`NO_PROXY` 覆盖 localhost/loopback/内网域名。已开的终端不继承，新终端或重登后才生效。Claude Code 不支持 SOCKS；`HTTPS_PROXY` 用 `http://` 地址。Desktop 通常走 Windows 系统代理，不是自己的 env 设置。

## 第三方检测（可选）

用真实浏览器访问用户指定的第三方检测页；把实际结果与 `$egressCountry/$egressRegion`、`$expectedLocale`、`$expectedTz` 对照。分数和 IP 纯净度是外部参考，不是 Anthropic 官方判定；不要写进 skill 的固定期望值，也不要承诺不封号。验证完关闭自己新开的标签页。
