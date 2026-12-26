---
name: claude-local-env
description: "按用户代理的实际出口地区配置 Windows 时区/语言、Edge、Clash 分流和 ClaudeGuard。给 AI agent 照着执行的配置步骤。"
whenToUse: "用户要适配 Claude 环境、设置代理出口对应的时区/语言，或配置、排查 Clash 和 ClaudeGuard 时使用。"
disable-model-invocation: true
---

# Claude 环境配置

先向用户确认：出口国家 `$egressCountry`、地区 `$egressRegion`、对应时区 `$expectedTz`、语言 `$expectedLocale`、Clash 地址和端口、TUN 网卡名、ClaudeGuard 的安装位置。配置值按现场读到的来。

**地区统一**：出口 IP 所在国家/地区、Windows 时区、浏览器语言 / Intl locale、日期时间格式要指向同一个代理出口地区。`allowedCountries` / `allowedRegions`、`expectedTimeZoneId`、`$expectedLocale` 按现场出口填成一致（例：US/Oregon → `Pacific Standard Time` → `en-US`）；不要沿用主机旧值或示例值。Guard 是分开检查出口地区和时区的，不会从出口 IP 自动推导时区。时钟用 NTP 正常校时即可，一致性指时区和本地时间显示，不是把时钟拨到别的 UTC 时间。

## 1. 时区

- 查 `Get-TimeZone`、`Get-Date -Format o`。把 `$expectedTz` 换成 Windows 时区 ID，管理员运行 `tzutil /s "<Windows 时区 ID>"`。
- 若时区被自动设置改回，关闭 `tzautoupdate` 后重新设置。
- 结果应满足 `Get-TimeZone` 为期望时区。

## 2. 语言、Intl 和 Edge

- Windows 用户语言/区域设为 `$expectedLocale`。
- Edge 应用语言：`%LOCALAPPDATA%\Microsoft\Edge\User Data\Local State` 的 `intl.app_locale`。
- 浏览器语言：设置 Edge 策略 `HKCU\Software\Policies\Microsoft\Edge\DefinePreferredLanguages` 为期望语言，`edge://policy` Reload 后重启 Edge。
- WebRTC：`Default\Preferences` 中 `webrtc.ip_handling_policy=disable_non_proxied_udp`、`multiple_routes_enabled=false`、`nonproxied_udp_enabled=false`。
- 改 Edge 前关闭 Edge 并备份 `Local State`/`Preferences`。
- 浏览器实测 `navigator.languages`、`Intl.DateTimeFormat().resolvedOptions().locale/timeZone` 和 `Date.getTimezoneOffset()`。
- WebRTC 用 browserleaks 的 WebRTC 页确认没有公网/本地地址泄漏；只改偏好不等于已实测。
- DNS 泄漏：不要用国内公共 DNS 解析 Claude 域名；确认 Clash/TUN 的 DNS 也走代理，浏览器和直走 TUN 的 CLI/Node 分别跑 dnsleaktest。Node/CLI 默认不读 Windows 系统代理，必要时把 `HTTPS_PROXY`/`HTTP_PROXY` 设为 `http://$proxyHost:$proxyPort`。

## 3. Clash：地址、端口和分流

- 读 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\clash-verge.yaml`：
  - `mixed-port` 是代理端口；和 Windows 系统代理 `ProxyServer`、实际监听地址核对，得到 `$proxyHost:$proxyPort`。
  - `tun` 段给出 TUN 状态和网卡名。
- 保持 `mode: rule`；TUN 用 `tun.enable=true`。在持久 profile 中（不要只改生成的运行时文件）确认以下规则在宽泛 DIRECT 之前，出口组只包含 `$egressCountry/$egressRegion` 的节点：
  - `DOMAIN-SUFFIX,claude.ai`、`claude.com`、`claudeusercontent.com`、`anthropic.com`
  - `DOMAIN-KEYWORD,claude`、`DOMAIN-KEYWORD,anthropic`
  - 组内无 DIRECT；如果 `MATCH` 走 `PROXY`，当前 PROXY 节点也要属于目标地区。
- 保存后重启/重载 Clash。通过控制管道读 `/rules` 和 `/connections`，确认 `claude.ai`、`api.anthropic.com` 命中目标规则且 `chains` 是目标地区节点。
- Clash 的 `allow-lan` 设 `false`，代理只监听 127.0.0.1，不要暴露到局域网。
- 登录、订阅、支付流程中不要切换节点或地区；一个账号固定同一出口地区。

## 4. ClaudeGuard 配置

- 解压发布包；没有 `runtime\config.json` 时，从 `config.example.json` 复制一份，或直接运行 `bin\ClaudeGuard.exe --start-stack` 让它生成。exe 与配置路径以用户安装位置为准（可传 `--config <config.json>`）。
- 在 `runtime\config.json` 只改这几项：
  - `localProxyHost`、`localProxyPort` → 第 3 步得到的 Clash 地址和端口；
  - `tunAdapterName` → 实际 TUN 网卡名；不需要 TUN 时 `requireTun=false`；
  - 走 Windows 系统代理时设 `requireSystemProxy=true`；
  - `allowedCountries=[$egressCountry]`、`allowedRegions=[$egressRegion]`；
  - `expectedTimeZoneId` → 目标 Windows 时区 ID。不要自动改就设 `autoFixTimeZone=false`；
  - 用清理器时设 `pythonExe`、`sanitizerScript`。
- 保留默认：`blockOnUnverifiedEgress=true`、`failClosedOnStart=true`、`lockClaudeDirect=true`。不需要 Edge/Node 暂停时设 `blockEdge=false` / `blockNodeRuntime=false`。
- 启动：
  - Clash Verge 用户运行 `bin\ClaudeGuard.exe --start-stack`。它会以管理员权限运行整条启动链；等 Clash 就绪后启动 Guard。
  - 其他代理客户端：管理员运行 `ClaudeGuard.exe --tray --config <config.json>`。
- 只读检查：`ClaudeGuard.exe --check-once --out <可写目录>\check.json`，读 `state`、`healthy`、`reasons`、`warnings`、`direct_lock`。

## 5. 验收

- 时区、locale、Edge 实测值符合 `$expectedTz` / `$expectedLocale`。
- TUN 实际出口和代理出口都落在 `$egressCountry/$egressRegion`。
- Clash `/connections` 中 Claude/Anthropic 的 `rule` 与 `chains` 正确。
- Guard：`state=protected`（允许 `protected_unverified`）、`healthy=true`、`blocked=false`、`admin=true`、`direct_lock=true`。首次验证前会短暂是 `state=checking`。
- `Get-NetFirewallRule -DisplayName 'ClaudeGuard-*' | select Direction`：常驻 `ClaudeGuard-Lock-*` 应为 Outbound Block；存在临时规则时也必须是 Outbound。
- 需要查细节：README、发布包里的说明和 `references/commands.md`。

## 6. 环境干净

- 给 Claude 单独一个 Edge Profile，不和日常中文账号/扩展混用；少装扩展，非必要不同步。
- Guard 的出口 `healthy` 不等于全链路干净：DNS、WebRTC、IPv6 要分别测。`status.json` 和 guard 日志会记录完整出口 IP，发给别人前先脱敏。
- 上传走 Guard 的 cleaned 目录（托盘的文件/文件夹清理或 inbox）；共享目录里的原文件不经过元数据清理器。
