# ClaudeGuard 0.4.1

**让 Claude 和 Codex 使用专用代理；代理断开时，阻止它们直接联网。** Windows 版也提供 Antigravity Desktop 启动入口。

**[下载 Windows x64 安装包](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/download/v0.4.1/ClaudeGuard-0.4.1-win-x64-Setup.exe)** · [发布说明与 SHA-256](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/tag/v0.4.1)

## 安装

需要 Windows 10/11 x64、.NET Framework 4.7.2 或更高版本，以及当前用户安装的正式版 Claude Desktop x64。

1. 先保存工作，完全退出 Claude、Codex 和旧版 Guard。首次启用防护可能中断正在运行的会话。
2. 运行 `ClaudeGuard-0.4.1-win-x64-Setup.exe`，勾选创建专用桌面快捷方式。安装包和 Guard 均未签名。
3. 选择当前用户可写、其他普通用户不能修改的本地目录。离线包已含校验过的 Mihomo 和 ProxiFyre 安装程序；在线版从上游下载并校验。按系统提示安装专用服务和驱动，要求重启时请先重启。
4. 打开安装目录下的 `runtime`，按下方「配置」填写两个 JSON 文件。
5. 用普通用户双击 **ClaudeGuard.exe**，按提示授权写入防火墙和 WFP 规则。托盘显示就绪后，右键图标启动 Claude Desktop、Codex 或 Antigravity。

| 安装位置 | 内容 |
| --- | --- |
| 自选目录 | Guard、独立 Mihomo、文档和 Skill |
| 自选目录下的 `runtime` | 个人配置和日志。请勿把整个目录发给别人 |
| Windows 系统位置 | ProxiFyre 服务、Windows Packet Filter 驱动和所需运行库 |

- **已有 ProxiFyre：** 先确认它专供 Guard 使用。安装程序不会替换不兼容的服务；已有其他软件使用该服务时，请先停止安装。
- **从原版图标启动：** 应用缺少专用代理参数时，Guard 会通知你保存工作并完全退出，再带参数重开一次。
- **Antigravity Desktop：** 请先完全退出原实例，再用托盘或专用快捷方式启动。
- **卸载：** 会保留用户数据、常驻防火墙封锁和系统级依赖，卸载后目标应用仍可能无法直连。如需解除严格回环限制，请先退出 Guard，再用管理员 PowerShell 运行 `.\ClaudeGuard.exe --remove-loopback`。

## 配置

### 1. 专用代理 · `runtime\settings.json`

安装程序会填入 Claude Desktop 和独立 Mihomo 的绝对路径，其余字段按实际网络填写。模板里的 `192.0.2.x` 是示例地址，必须替换。

| 字段 | 填写内容 |
| --- | --- |
| `interface` | 单个物理网卡或 PPP 名称，也可填有序列表，如 `["Dr.COM", "WLAN", "以太网"]` |
| `node` | 支持 UDP 的 SS 或 VLESS TCP+TLS 节点，服务器填公网 IPv4。仅在本地填写凭据 |
| `expectedExitIP` | 该节点实际使用的固定公网 IPv4 出口，可能与服务器 IP 不同 |
| `port` | 本机独占的 TCP 和 UDP 端口，默认 19981 |
| `protectCodex`、`protectClaudeCode` | 省略时自动保护识别到的程序。填 `false` 跳过，填 `true` 要求找到并验证该程序 |
| `protectAntigravity` | 省略时自动识别标准安装位置。填 `false` 跳过 |

- **自动保护不会自动启动应用。** 请从托盘或专用快捷方式启动，由 Guard 为进程传入代理参数和局部代理环境变量。
- **凭据只留在本机。** `settings.json` 含明文密码，请限制目录访问权限，不要提交或上传。
- **使用原版快捷方式：** 不会读取 Guard 的局部配置；Guard 发现应用缺少代理参数后会提示退出并重开。
- **不需要 Clash Verge。** Guard 只核对自己启动的 Mihomo、所选网卡和本机监听端口，不接管系统代理或 TUN。
- **完整字段与透明代理命令：** 见 [Windows 透明代理说明](docs/WINDOWS_TRANSPARENT.md)。

### 2. 网络区域 · `runtime\config.json`

| 字段 | 填写内容 |
| --- | --- |
| `allowedCountries` | 允许的出口国家代码，如 `["US"]` |
| `allowedRegions` | 允许的出口地区，如 `["Oregon"]` |
| `expectedTimeZoneCheck` | 是否核对 Windows 时区 |
| `expectedTimeZoneId` | 期望的 Windows 时区 ID，如 `Pacific Standard Time` |

模板使用美国俄勒冈州和 `Pacific Standard Time`，请按实际出口修改。Guard 启动前会核对系统时钟和时区，要求本机时区与出口地区一致。

## 使用许可

ClaudeGuard 自有代码和文档适用 [GNU General Public License v3.0](LICENSE)。分享、修改和再分发时请遵守该许可，并保留版权与许可声明。

[ProxiFyre](https://github.com/wiresock/proxifyre)、[Mihomo](https://github.com/MetaCubeX/mihomo) 遵循各自许可。本项目与 Anthropic、OpenAI 无关联。

Copyright (c) 2026 Ap0LoG1zE
