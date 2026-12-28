# ClaudeGuard 0.3.2-preview

下文描述 main 预览版。下方公开安装包仍是 0.3.1。

Windows 托盘工具，为 Claude Desktop 提供专用代理、按程序生效的常驻出站封锁和启动前环境检查。也支持 Codex、Claude Code 和上传文件元数据清理。

**[下载 Windows x64 安装包](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/download/v0.3.1/ClaudeGuard-0.3.1-win-x64-Setup.exe)** · [发布说明与 SHA-256](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/tag/v0.3.1) · [环境配置 Skill](skills/claude-local-env/SKILL.md) · [Ubuntu 版](ubuntu/README.md)

## 安装

需要 Windows 10/11 x64、.NET Framework 4.7.2 或更高版本，以及当前用户安装的正式版 Claude Desktop x64。请先保存工作，退出旧版 Guard、Claude 和 Codex。首次启用防护可能中断已运行的会话。

1. 下载并运行 `ClaudeGuard-0.3.1-win-x64-Setup.exe`。安装包和 Guard 均未签名，请从本仓库下载并比对发布页的 SHA-256。
2. 选择当前用户可写且其他普通用户不能修改的本地目录。安装程序会联网从上游下载并校验代理组件。确认系统提示后，按需安装专用服务和驱动。若系统要求重启，请重启后再继续。
3. 打开安装目录的 `runtime`，按下节配置两个 JSON 文件。安装结束不会自动打开 Guard、Claude 或 Codex。
4. 用普通用户双击 **ClaudeGuard.exe**。等待 Windows 通知防护就绪，再右键托盘图标启动 Claude Desktop 或 Codex。

| 安装位置 | 内容 |
| --- | --- |
| 自选目录 | Guard、独立 Mihomo、清理器及其专用 Python 运行环境、文档和 Skill |
| 自选目录下的 `runtime` | 个人配置、日志和上传文件。请勿把整个目录发给别人 |
| Windows 系统位置 | 官方 ProxiFyre 安装程序管理服务、Windows Packet Filter 驱动和所需运行库 |

如已有 ProxiFyre，先确认它专供 Guard 使用。安装程序不会自动替换不兼容的服务。已有其他软件使用该服务时，请先停止安装。安装包不包含 Claude、Codex 客户端或代理节点。

## 首次配置

### 1. 专用代理 · `runtime\settings.json`

安装程序会填入当前 Claude Desktop 和独立 Mihomo 的绝对路径。其余字段请按实际网络填写。[查看字段与节点格式](docs/WINDOWS_TRANSPARENT.md)

| 字段 | 填写内容 |
| --- | --- |
| `interface` | 已连接的物理网卡名称，可用 PowerShell 的 `Get-NetAdapter -Physical` 查看 |
| `node` | 支持 UDP 的 SS 或 VLESS TCP+TLS 节点，服务器填公网 IPv4。仅在本地填写凭据 |
| `expectedExitIP` | 该节点实际使用的固定公网 IPv4 出口，可能与服务器 IP 不同 |
| `port` | 本机独占的 TCP 和 UDP 端口，默认 19981 |
| `protectCodex`、`protectClaudeCode` | 省略时自动保护识别到的程序。填 `false` 跳过，填 `true` 要求找到并验证该程序 |

模板里的 `192.0.2.x` 是示例地址，必须替换。**自动保护不会自动启动应用。** 如果你正通过 Codex 配置本机，请先安排好独立的验证终端。

### 2. 环境要求 · `runtime\config.json`

核对 `allowedCountries`、`allowedRegions` 和 `expectedTimeZoneId`。模板使用美国俄勒冈州和 Windows 的 `Pacific Standard Time`，请按实际出口修改。Guard 会检查时钟、时区、Edge 语言、区域和 WebRTC 等项目。

**需要开 Clash Verge 吗？** 不需要。Guard 只核对自己启动的 Mihomo 进程、TCP/UDP 监听端口、所选物理网卡和代理出口。不会检查 Clash 的监听端口、TUN 开关或 Windows 系统代理，旧配置的对应字段也不会阻止启动。专用核心只监听 127.0.0.1，关闭 IPv6 并拒绝 IPv6 目标地址。网卡存在 IPv6 地址不影响启动。此设置不控制远端服务器对域名的解析。两套核心需使用不同端口，系统路由或 DNS 冲突仍可能导致出口验证失败。

需要调整系统和浏览器时，参照 [Windows 时区、校时、Edge 语言和 WebRTC 设置与回滚](skills/claude-local-env/references/environment.md)。安装包不会自动修改这些设置。

Guard 沿用原有静态检查。中文字体和 Emoji 无需清零，只有这两项分别贡献 14 分和 1 分时，总计 15 分仍为低风险。[网页实测清单](skills/claude-local-env/references/fuckclaude-checklist.md) 单独列出第三方检测项，不增加启动条件。

## 启动检查

首次成功启动后，Guard 将两段摘要保存到 `runtime\startup.sha256`。日常启动重新识别应用并核对版本、服务、网卡、实际出口 IP、时间和浏览器环境。若核心与配置未变化，跳过重复的 Mihomo 配置自检，地区复核移到后台。代理进程与 TCP/UDP 端口归属仍须验证。

Guard 版本或目标应用变化、摘要缺失或损坏、初始化未完成以及防护需要修复时，会执行完整核验。关闭 Guard 后删除该摘要可强制下次完整检查。手动审计不使用摘要。

## 日常使用

- **打开 Guard** 会核对应用版本、Windows 防火墙和专用服务，启动独立代理并检查实际出口。首次写入或更新规则时可能请求管理员授权。未通过检查时托盘会显示原因。
- **启动应用** 建议使用托盘菜单。直接打开的目标进程也会按完整路径尝试接管，但不能事后补加启动参数或环境变量。「已接管」表示进程已经运行。
- **关闭客户端** 后 Guard 继续运行。**退出 Guard** 或防护异常可能终止已接管的进程和后台任务。请先保存工作。系统服务、驱动和常驻封锁会保留。
- **清理文件** 可从托盘选择文件或文件夹，检查 `runtime\uploads\cleaned` 中的副本和清理报告。无法安全处理的文件进入隔离区。清理器使用独立运行环境，不修改系统 Python 或 PATH。

## 验证防护

在安装目录打开普通用户 Windows PowerShell，运行只读审计。该命令不会启动客户端或安装规则。

```powershell
.\skills\claude-local-env\scripts\audit-claude.ps1 -Exe .\ClaudeGuard.exe
```

运行期间，独立监视器每轮检查后等待 250 毫秒，再核对已知封锁的状态、路径和范围。检测到缺失、禁用或查询异常时，Guard 会在监控循环中停止受管会话。连续 2.5 秒没有成功结果也会触发停止。约 30 秒一次的后台复检负责发现新增文件、版本和服务变化，并复核地区及环境。快速核验不能发现所有高级筛选条件变化。改动 Windows 策略后请手动审计。以上是检查间隔，无法保证在规则失效后立即阻止所有流量。

确认当前 Claude 目录里的全部 EXE 都匹配，且 `audit-locks` 返回 0。「未选择」的程序没有通过这次审计。应用升级后请先让 Guard 同步新路径再启动客户端，旧路径的封锁无法覆盖新路径。

防火墙按程序完整路径限制直连，不对全机浏览器封锁域名。进程接管约每 350 毫秒检查一次。规则审计不能证明每条连接都经过指定代理。其他本机代理、系统服务代发和升级期间的新路径仍需单独验证。详见[代理正常、故障和恢复测试](docs/WINDOWS_TRANSPARENT.md)。

## 更新和卸载

安装中断时，重新运行安装包并选择原目录。若提示已存在无策略的 ProxiFyre 服务，请先确认它专供 Guard 使用。拒绝确认会停止恢复。策略已写入但首次启动未完成时，Guard 会复核内容、封锁和服务状态。若授权被拒绝，请先排查并重启 Guard。

升级时重新运行安装包并选择原便携目录。已有 `settings.json` 和 `config.json` 不会被覆盖。旧版如果使用 `%LOCALAPPDATA%\ClaudeGuard`，请先备份，再把个人设置迁到新目录，并核对核心和清理器路径。不要把节点凭据提交到 Git。

从 Windows「已安装的应用」卸载 Guard 会保留用户数据、常驻防火墙封锁和系统级依赖。**卸载后目标应用仍可能无法直连。** 如需恢复，请先核对每条规则的程序路径及服务归属，再按[卸载说明](docs/WINDOWS_TRANSPARENT.md)处理。

## 构建与测试

Guard 和安装辅助程序使用 C#。在 Windows x64 上，用 PowerShell 7 从干净工作区执行。单独构建 Guard 只需要 .NET Framework 编译器。生成安装包还需要 curl、Python 和 pip，用于准备原有清理器及其锁定依赖。

```powershell
pwsh -File scripts/build.ps1
pwsh -File scripts/build-setup.ps1
powershell -NoProfile -File tests/test_startup_alignment.ps1
```

安装包输出到 `dist`。在已安装兼容专用服务的测试机上可运行 `pwsh -File tests/test_setup.ps1` 验证安装和升级。该测试联网下载 Mihomo，不安装系统服务。其他测试见 [tests](tests)。

## 许可

项目采用 [MIT](LICENSE)。[ProxiFyre](https://github.com/wiresock/proxifyre)、[Mihomo](https://github.com/MetaCubeX/mihomo)、Python 和清理依赖遵循各自许可。环境检查和清理规则来源见 [FuckClaude 致谢](THIRD_PARTY_NOTICES-FuckClaude.txt) 与 [Claude-Cage 致谢](THIRD_PARTY_NOTICES-ClaudeCage.txt)。本项目与 Anthropic、OpenAI 无关联。
