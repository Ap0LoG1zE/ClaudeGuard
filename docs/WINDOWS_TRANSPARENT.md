# Windows 网络防护指南

ClaudeGuard 为指定应用启动独立的 Mihomo，通过 ProxiFyre 转发流量，用 Windows 防火墙限制外网直连。已有的 Clash 可以继续运行，两套代理需要使用不同端口。

## 首次配置

安装到当前用户可写的本地目录。按安装提示配置 ProxiFyre 服务和驱动。如果已有服务供其他软件使用，先确认归属，避免覆盖其规则。

编辑安装目录下的两个文件。示例地址 `192.0.2.x` 不能直接使用。节点凭据只保存在本机。

| 文件 | 字段 | 填写方式 |
| --- | --- | --- |
| `runtime/settings.json` | `desktop`、`core` | Claude Desktop 和专用 Mihomo 的实际可执行文件路径 |
| | `interface` | 单个网卡名或按优先级排列的列表，如 `["Dr.COM", "WLAN"]` |
| | `node` | 支持 UDP 的 SS 或 VLESS TCP + TLS 节点，服务器填公网 IPv4 |
| | `port` | 专用本机端口，默认 `19981`，TCP 和 UDP 均需可用 |
| | `expectedExitIP` | 节点实际出口的公网 IPv4，可能与服务器地址不同 |
| `runtime/config.json` | `allowedCountries`、`allowedRegions`、`expectedTimeZoneId` | 按出口所在地填写国家或地区代码、区域名和 Windows 时区 ID |

将 Windows 区域、时区、首选语言和浏览器语言与出口地区对齐，保持自动校时。更换节点后同时核对两个文件。

`protectCodex`、`protectClaudeCode` 和 `protectAntigravity` 位于 `settings.json`。省略时自动识别，填 `false` 可跳过对应应用。Guard 维护 `runtime/app-env.json`，请勿手动修改。

## 启动与防护范围

用普通用户启动 Guard，按提示授权同步规则。Guard 不会主动打开客户端。收到就绪通知后，使用托盘或带有 (Guard) 的快捷方式。

| 应用 | 生效范围 |
| --- | --- |
| Claude Desktop、Codex | 防火墙按程序路径阻止直连。Windows 筛选平台（WFP）限制新连接只访问指定的 `127.0.0.1` 端口。程序包身份规则对本机所有用户生效，更新后同一程序包的新路径也受保护。 |
| Claude Code | 依赖已同步的路径规则。新版本默认禁止运行，Guard 核验签名并补齐规则后放行。 |
| 无程序包身份的其他辅助进程 | 依赖已同步的路径规则。应用更新后需要复核新路径。 |
| Antigravity | 主程序和内置辅助程序使用防火墙。保留本机动态端口，不限制其他本机代理。先完全退出旧实例，再从 Guard 启动。 |

从原图标打开 Claude 或 Codex 后，如果提示「等待退出」，请保存工作并完全退出该应用。Guard 确认退出后会带代理参数重开一次。其他浏览器、系统 DNS 和外部服务代发的请求不在上述保证范围内。

## 检查与恢复

首次启动、更换节点、预期出口变化或验证记录失效时，Guard 联网核实出口。日常启动复用记录，检查本机服务、应用版本、规则和端口。多网卡配置每次启动按顺序测试 HTTPS，只使用列表中的接口。

本机握手成功不能证明远端在线。节点中断时请求可能超时。专用代理或服务异常时 Guard 停止代理会话，防火墙异常时还会尝试暂停 Claude 和 Codex 相关进程，恢复后尝试继续。见[故障排查](TROUBLESHOOTING.md)。

## 升级与卸载

升级前保存工作并退出 Guard，重新安装到原目录。安装程序保留现有的两个配置文件。重启 Guard 后授权同步并[复核规则](../skills/claude-local-env/references/commands.md)。

新版 Claude Code 的运行限制写在其安装目录的权限中，退出 Guard 后仍然有效。更新后如果 Claude Code 无法启动，请打开 Guard 等待核验。卸载时自动解除，也可运行 `.\ClaudeGuard.exe --remove-code-gate` 手动解除。

退出或卸载不会自动解除常驻封锁。如需撤销 WFP 限制，先退出 Guard，在卸载前从安装目录用管理员 PowerShell 运行 `.\ClaudeGuard.exe --remove-loopback`。再次启动 Guard 会重新安装规则。

如需恢复直连，在高级防火墙中逐条核对 `ClaudeGuard-Lock-*` 的程序路径，只移除确认要解除的规则。单独核对应用代理配置、ProxiFyre 服务和驱动归属，保留其他软件仍在使用的组件。

## 开发与测试

在 Windows x64 仓库根目录使用 PowerShell 7。编译需要 .NET Framework C# 编译器，打包还需 curl 和空闲的 `dist/setup-stage` 路径。

```powershell
pwsh -File scripts/build.ps1
powershell -NoProfile -File tests/test_optional_apps.ps1
powershell -NoProfile -File tests/test_startup_alignment.ps1
pwsh -File scripts/build-setup.ps1 -Offline
```

源码位于 `src/guard`。从 `TransparentTray.cs` 查看启动流程，`DesktopUpdate.cs` 和 `DesktopHandoff.cs` 处理更新与重开，`FirewallWatch.cs` 和 `LoopbackPolicy.cs` 负责防火墙监测与 WFP 规则。修改防护后，在隔离环境分别验证代理正常、中断和恢复。
