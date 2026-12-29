# Windows 和 Edge 环境设置

只读检查先行。只有用户授权修改的项目才执行写入。时区会影响整台电脑，区域格式影响当前用户，Edge 策略可能影响其所有配置文件。不要把示例地区直接套到另一台机器。执行时记录原值、修改值和验证结果。

## 一、时间、时区和区域

先从专用节点实际出口和用户要求确定目标。核对 runtime/config.json 的 allowedCountries、allowedRegions、expectedTimeZoneCheck 和 expectedTimeZoneId。Windows 用时区 ID，浏览器通常显示 IANA 时区名称。例如俄勒冈州波特兰使用 Pacific Standard Time、America/Los_Angeles 和 en-US。注意同一州可能跨时区。

```powershell
$oldZone = (Get-TimeZone).Id
$oldLocale = (Get-Culture).Name
$oldLanguages = Get-WinUserLanguageList
$oldLanguages | Select-Object LanguageTag,InputMethodTips
Get-WinHomeLocation
Get-WinUILanguageOverride
Get-Date -Format o
Get-Service W32Time,tzautoupdate | Select-Object Name,Status,StartType
w32tm /query /status
```

1. 在「设置 → 时间和语言 → 日期和时间」开启自动设置时间。若需固定时区，记录原开关后关闭自动设置时区，保留夏令时自动调整。不要停用整个定位或校时服务。
2. 用 `Get-TimeZone -ListAvailable` 查支持的 ID。获授权后运行 `Set-TimeZone -Id $expectedTz`，或 `tzutil /s "$expectedTz"`。权限不足时仅对这一步提权。若时区被改回，检查自动时区开关、tzautoupdate 和组织策略。
   - 若固定时区仍被改回，先核对组织策略。获准后在 Windows 设置中关闭「自动设置时区」，重新设置目标时区，重启后复查 `tzautoupdate` 状态、时区 ID 和实际偏移。若策略强制恢复，报告冲突，不绕过策略或停用 W32Time。回滚时恢复原开关。
   - `autoFixTimeZone` 仅在旧版 GuardEngine 监控模式下用于自动修正。它要求管理员权限、开启 `expectedTimeZoneCheck` 且实际时区与目标不符。旧模式可用 `autoFixTimeZone=false` 关闭修正。当前无参数透明代理托盘不会调用这段修正逻辑，须单独核实 Windows 设置。
3. 使用「立即同步」，必要时在已授权的管理员终端执行 `w32tm /resync`。复查同步来源、最近成功时间、`Get-TimeZone` 和 `Get-Date -Format o`。Guard 比较 UTC 与代理 HTTPS 响应时间，容差两分钟。不要手调 UTC 来模拟时差。
4. 需要修改区域格式时运行 `Set-Culture -CultureInfo $expectedLocale`。在「设置 → 时间和语言 → 语言和区域」添加目标语言并移到首位，保留用户原有输入法、键盘和其他语言。只有用户要求时才改 Windows 显示语言或国家/地区。若需注销，先让用户保存工作。用新终端核对 Get-Culture、Get-WinUserLanguageList 和日期格式。
5. 回滚时执行 `Set-TimeZone -Id $oldZone`、`Set-Culture -CultureInfo $oldLocale`，恢复原语言顺序与自动时区开关。跨会话操作须事先保存原值。

## 二、Edge 显示语言和网页首选语言

1. 在目标 Edge 的 `edge://version` 确认个人资料路径，记录 `edge://policy` 中已有规则和来源。正常退出 Edge，确认后台进程已结束。在用户私有目录备份 User Data 下的 Local State 和对应配置文件的 Preferences。不要上传备份或输出完整内容。若组织已设置策略，不覆盖。
2. 首选用 `edge://settings/languages` 添加目标语言、移到首位，选择以该语言显示 Edge 并重启。核对界面、网页首选语言顺序和实际请求头。记录完整的 navigator.languages，排在首位之后的语言也可能计分。另见[网页实测清单](fuckclaude-checklist.md)。当前 Guard 静态读取 Local State 的 intl.app_locale；缺失时回退到 Windows UI 语言。网页语言读取当前用户 DefinePreferredLanguages，缺失时回退到区域格式。
3. 如果用户明确要求用策略固定语言，先记录下列两个值是否存在、类型和原值。将 $expectedLocale 设为确认后的语言标记。$preferred 是用户同意的有序语言列表，例如 en-US,en。策略会限制手动调整，微软账号登录的个人资料可能不应用网页语言策略。[显示语言策略](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/ApplicationLocaleValue) · [网页语言策略](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/DefinePreferredLanguages)

```powershell
$key = 'HKCU:\Software\Policies\Microsoft\Edge'
Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue |
  Select-Object ApplicationLocaleValue,DefinePreferredLanguages
# 仅在用户选择策略方式、完成备份且已确定目标值时执行
if (!$expectedLocale -or !$preferred) { throw '缺少语言或语言列表' }
if (!(Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
New-ItemProperty -Path $key -Name ApplicationLocaleValue -PropertyType String -Value $expectedLocale -Force
New-ItemProperty -Path $key -Name DefinePreferredLanguages -PropertyType String -Value ($preferred -join ',') -Force
```

4. 在 `edge://policy` 重新加载，完全重启 Edge，确认策略状态、实际显示语言和同步是否改回。不要仅凭注册表判定成功。回滚时恢复原值，之前不存在的只移除本次新增的属性，保留其他策略。

## 三、WebRTC 三项与浏览器实测

先说明可能影响网页语音、视频和点对点连接。用户授权后完全退出 Edge，在已备份的目标 Preferences 顶层 webrtc 对象内只合并以下三项。保留其他成员、原类型和 UTF-8 无 BOM。使用能保留完整 JSON 的编辑器，先写同目录临时文件、重新解析并核对差异后再替换；若文件正在变化则停止。

```json
{
  "webrtc": {
    "ip_handling_policy": "disable_non_proxied_udp",
    "multiple_routes_enabled": false,
    "nonproxied_udp_enabled": false
  }
}
```

这是旧版 Guard 检查的偏好，具体 Edge 版本可能忽略或覆盖。0.3.1 静态检查固定读 Default，实际使用 Profile 1 等其他目录时须分别报告，不能为了让检查通过去改未授权的配置文件。重启后按实际路径复读。

```powershell
$ud = Join-Path $env:LOCALAPPDATA 'Microsoft\Edge\User Data'
$profile = 'Default'  # 按 edge://version 核实
$ls = Get-Content -LiteralPath (Join-Path $ud 'Local State') -Raw -Encoding UTF8 | ConvertFrom-Json
$pr = Get-Content -LiteralPath (Join-Path $ud "$profile\Preferences") -Raw -Encoding UTF8 | ConvertFrom-Json
$ls.intl.app_locale
$pr.intl | Select-Object selected_languages,accept_languages
$pr.webrtc | Select-Object ip_handling_policy,multiple_routes_enabled,nonproxied_udp_enabled
```

获准后在用户选定的浏览器测试页核对 navigator.language、navigator.languages、Intl.DateTimeFormat().resolvedOptions() 的 locale 和 timeZone、new Date().getTimezoneOffset() 以及请求的 Accept-Language。按当天夏令时核对偏移，波特兰标准时为 480 分钟，夏令时为 420 分钟。

使用获准的 WebRTC 测试页建立测试连接，在 edge://webrtc-internals 查看 ICE 候选及选中链路。区分 host、srflx、relay，核对是否出现意外公网出口或非预期 UDP 路径。不要将本地 mDNS 名称当成公网泄漏，也不要凭没有候选就判定安全。仅在本机比较，不回传完整地址、SDP 或日志。未执行实测时写明“仅静态核验”。出现会议异常或用户要求回退时，关闭浏览器，恢复本次改动的三项，再重启复测。

## 四、网络与路径排查

- 使用 `Get-AppxPackage -Name Claude` 和包清单核对当前用户的安装路径及版本。检查快捷方式指向本次安装。不要写死其他人的 WindowsApps 版本目录。
- 排查 Claude 启动或接管异常时，从当前用户的包信息读取 `PackageFamilyName`。按实际存在的目录查找 `%LOCALAPPDATA%\Claude\logs\main.log` 和 `%LOCALAPPDATA%\Packages\<PackageFamilyName>\LocalCache\Roaming\Claude\logs`。结合本次运行目录的 Guard 日志，对照时间、版本和进程号。只摘录相关且已脱敏的错误，路径不存在时记录未找到。
- 仅在排查 IPv6 异常时，只读查询 `Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters' -Name DisabledComponents`。区分未设置、读取失败和实际值，不写注册表，不据此推断专用代理是否转发 IPv6。
- 排障时核对 `Get-NetAdapter -Physical`、`Get-NetAdapterBinding -ComponentID ms_tcpip6`、所选网卡的 IPv6 地址和默认路由、`Get-DnsClientServerAddress`。不要为了通过检查关闭全机 IPv6、改变 DNS 或改动另一套代理。
- 仅在用户要求排查冲突时核对外部代理的实际监听、TUN、Fake-IP、系统代理和分流。只读检查 HTTP_PROXY、HTTPS_PROXY、ALL_PROXY、NO_PROXY 的来源与是否配置，避免输出凭据。不要向系统或用户环境注入代理变量。第三方测试页面和出口分数只作参考，不能证明 Claude 或 Codex 的实际连接路径。
