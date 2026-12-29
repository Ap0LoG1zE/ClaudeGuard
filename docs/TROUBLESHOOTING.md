# 故障排查

先看状态和日志。大多数问题在 `guard-YYYYMMDD.log` 或 `stack-YYYYMMDD.log` 里都有一行原因。

## 状态与日志

- **日志**：发布包的 `runtime\logs\`；托盘右键“打开运行日志”。单 exe 的默认运行目录是 `%LOCALAPPDATA%\ClaudeGuard`，日志在其 `logs` 子目录。
- **状态**：`runtime\status.json`，或者非管理员执行 `ClaudeGuard.exe --check-once --out <可写目录>\check.json` 读取同样的字段。输出目录必须可写；如果换到 `%TEMP%` 仍报拒绝访问，可能是 exe 所在的目录或沙箱限制了低完整性进程写入，换到能写的目录或提权即可。
- `guard-*.log` 会记录完整出口 IP；发日志给别人前先处理隐私信息。

### `status.json` 的 `state`

| state | 含义 | 处理 |
|---|---|---|
| `checking` | 第一次出口验证还没结果（`egress_pending=true`） | 等几秒。一直不变就看日志里的出口探测错误，检查代理和出口检测端点 |
| `protected` | 本地和出口检查都通过 | 正常 |
| `protected_unverified` | 本地通过，但出口验证缺失/失败，`warnings` 里有原因 | 检查出口端点或 `blockOnUnverifiedEgress` 设置 |
| `blocked` | 已确认不健康，临时规则和暂停正在生效 | 看 `reasons`（下面） |
| `blocked_cleanup_pending` | 已恢复，但旧规则还在清理重试 | 等 10 秒重试；持续的话看日志里的防火墙错误 |
| `stopped` | Guard 已退出 | 重新启动才会继续保护 |
| `unhealthy_not_enforced` | Guard 没有管理员权限，只能看状态，不能阻断 | 以管理员运行或用 `--start-stack` |

`healthy=true` 但 `blocked=true` 表示正在清理旧规则，不表示已经保护成功。

## 常见的 `reasons`

| reason | 检查 |
|---|---|
| `local_proxy_port_unreachable` | `localProxyHost` / `localProxyPort` 是否等于 Clash 的 `mixed-port`；Clash 是否在运行 |
| `tun_adapter_down` | `tunAdapterName` 是否等于 Clash 的 TUN 网卡名，TUN 是否开启 |
| `windows_system_proxy_not_pointing_to_local_port` | Windows 系统代理是否指向本地代理；不用系统代理时设 `requireSystemProxy=false` |
| `system_timezone_mismatch` | Windows 时区和 `expectedTimeZoneId` 是否一致；不想自动改就设 `autoFixTimeZone=false` |
| `global_ipv6_present` | 是否还有网卡启用 IPv6 或有默认 IPv6 路由 |
| `proxy_egress_not_allowed` / `direct_egress_not_allowed` | 实际出口是否在 `allowedCountries` / `allowedRegions` |
| `proxy_egress_unverified` / `direct_app_egress_unverified_via_tun` | 出口探测端点没有结果。默认会阻断；接受未验证放行就设 `blockOnUnverifiedEgress=false` |
| `egress_check_pending` | 首次出口结果未到；检查网络和 `egressEndpoints` |
| `guard_not_elevated_cannot_enforce_firewall` | 重新用管理员启动 |

## 常见情况

- **配置示例的 7897 / Meta / US / Oregon 直接用了**：这些是示例。改成自己 Clash 的端口、网卡名和实际出口地区；否则会一直 `blocked` 或误阻断。
- **Clash 已经在运行，启动链却弹“startup failed / singleton lock / 启动日志拒绝访问”**：是启动了第二个实例。当前 `--start-stack` 会先请求管理员权限并检查端口/系统代理/TUN；用新版的快捷方式并确认 UAC，不要重启已经在跑的 Clash。
- **退出 Guard 后 Claude 仍不能直连**：常驻 `ClaudeGuard-Lock-*` 是故意保留的。要解除运行 `ClaudeGuard.exe --unlock-direct-lock --config runtime\config.json`。
- **首次运行时 UAC 没弹出/被取消**：重新点击 `ClaudeGuard.exe --start-stack` 或快捷方式，确认 UAC 对话框。
- **没有用 Clash Verge**：`--start-stack` 不适用；管理员运行 `ClaudeGuard.exe --tray --config <config.json>`。
- **清理器不工作 / 收件箱不处理**：检查 `pythonExe`、`sanitizerScript` 和清理器依赖是否齐全。源码环境的依赖清单见 [src/requirements.txt](../src/requirements.txt)。未配置时 Guard 守护照常运行，日志会写 `inbox cleanup disabled`。
- **时区又被改回**：Windows 的“自动设置时区”还在启用。关掉 `tzautoupdate` 后重新设一次。
- **浏览器语言又变回旧值**：账号同步覆盖了 `intl.selected_languages`。用 Edge 的 `DefinePreferredLanguages` 策略，并以页面实际值为准。
- **指纹分数与网页不同**：`fingerprint` 是静态近似（字体注册表、Edge 配置），不是 Canvas/WebRTC 实测，也不参与阻断。
- **Clash 规则看起来对但流量不对**：改 Clash 要写持久 profile，不要只改生成的运行时配置；重载后用 `/connections` 核对真实 `rule` 和 `chains`。
- **需要单独验证**：`--check-once --out <可写目录>\check.json` 是只读的，非管理员也能检查；`--unblock` 只清临时规则，`--unlock-direct-lock` 才清常驻直连锁。

更完整的字段和命令见项目的 `README.md` 和 `references/commands.md`。
