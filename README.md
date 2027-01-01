# ClaudeGuard 0.4.1

ClaudeGuard 让 Claude 和 Codex 使用单独的代理。代理断开时，它会阻止受保护的程序直接联网。Windows 版增加了 Antigravity Desktop 启动入口。

**[下载Windows x64 安装包](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/download/v0.4.1/ClaudeGuard-0.4.1-win-x64-Setup.exe)** · [发布说明与 SHA-256](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/tag/v0.4.1) · [让 AI 帮你配置](skills/claude-local-env/SKILL.md) · [Ubuntu 版安装说明](https://github.com/Ap0LoG1zE/ClaudeGuard/blob/beb6fa2af4224e96a4fb8aa6b81d2ef13728f270/ubuntu/README.md)

[部署流程图](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/download/v0.4.1/deployment.png) · [故障排查](docs/TROUBLESHOOTING.md) · [启动与退出说明](docs/WINDOWS_TRANSPARENT.md#从启动到退出)

## 安装

需要 Windows 10/11 x64、.NET Framework 4.7.2 或更高版本，以及当前用户安装的正式版 Claude Desktop x64。请先保存工作，退出旧版 Guard、Claude 和 Codex。首次启用防护可能中断已运行的会话。

1. 运行 `ClaudeGuard-0.4.1-win-x64-Setup.exe`，勾选创建专用桌面快捷方式。安装包和 Guard 均未签名。
2. 选择当前用户可写且其他普通用户不能修改的本地目录。本次发布的离线包内含校验过的 Mihomo 和 ProxiFyre 安装程序。在线版从上游下载并校验这些组件。系统运行库仍可能需要联网。确认系统提示后，按需安装专用服务和驱动。若系统要求重启，请重启后再继续。
3. 打开安装目录的 `runtime`，按下节配置两个 JSON 文件。安装结束不会自动打开 Guard、Claude 或 Codex。
4. 用普通用户双击 **ClaudeGuard.exe**，按提示授权写入防火墙和 WFP 规则。等待 Windows 通知防护就绪，再右键托盘图标启动 Claude Desktop 或 Codex。

| 安装位置 | 内容 |
| --- | --- |
| 自选目录 | Guard、独立 Mihomo、文档和 Skill |
| 自选目录下的 `runtime` | 个人配置、日志。请勿把整个目录发给别人 |
| Windows 系统位置 | 官方 ProxiFyre 安装程序管理服务、Windows Packet Filter 驱动和所需运行库 |

如已有 ProxiFyre，先确认它专供 Guard 使用。安装程序不会自动替换不兼容的服务。已有其他软件使用该服务时，请先停止安装。安装包不包含 Claude、Codex 客户端或代理节点。

源码版已移除旧版监控命令。无参数启动托盘，专用快捷方式使用 `--launch claude`、`--launch codex` 或 `--launch antigravity`，诊断和防火墙核验使用 [透明代理命令](docs/WINDOWS_TRANSPARENT.md)。已有配置中的旧 TUN 和系统代理字段会被忽略。

## 首次配置

### 1. 专用代理 · `runtime\settings.json`

安装程序会填入当前 Claude Desktop 和独立 Mihomo 的绝对路径。其余字段请按实际网络填写。[查看字段与节点格式](docs/WINDOWS_TRANSPARENT.md)

| 字段 | 填写内容 |
| --- | --- |
| `interface` | 单个物理网卡或 PPP 名称，也可填有序列表，如 `["Dr.COM", "WLAN", "以太网"]` |
| `node` | 支持 UDP 的 SS 或 VLESS TCP+TLS 节点，服务器填公网 IPv4。仅在本地填写凭据 |
| `expectedExitIP` | 该节点实际使用的固定公网 IPv4 出口，可能与服务器 IP 不同 |
| `port` | 本机独占的 TCP 和 UDP 端口，默认 19981 |
| `protectCodex`、`protectClaudeCode` | 省略时自动保护识别到的程序。填 `false` 跳过，填 `true` 要求找到并验证该程序 |
| `protectAntigravity` | 省略时自动识别标准安装位置。填 `false` 跳过 |

**Antigravity Desktop** 请先完全退出原实例，再用专用快捷方式或托盘启动。Guard 传入代理参数和仅该进程树继承的代理环境变量。Windows 防火墙限制主程序和三个内置辅助程序直连，ProxiFyre 辅助转发。保留本地服务动态端口，不添加 Guard 的 WFP 回环限制，不自动接管、重启或暂停它。其他本机代理仍可访问。

模板里的 `192.0.2.x` 是示例地址，必须替换。**自动保护不会自动启动应用。** 如果你正通过 Codex 配置本机，请先安排好独立的验证终端。

### 2. 环境要求 · `runtime\config.json`

核对 `allowedCountries`、`allowedRegions` 和 `expectedTimeZoneId`。模板使用美国俄勒冈州和 Windows 的 `Pacific Standard Time`，请按实际出口修改。Guard 会检查时钟、时区、Edge 语言、区域和 WebRTC 等项目。

**从 Codex 或 Claude 内运行诊断**　ProxiFyre 默认接管子进程。Guard 生成的排除列表只写入专用 Mihomo 的完整路径，避免核心把上游连接重新交给自己。首次升级可能需要管理员授权同步旧规则。同步前请从 Windows 桌面独立启动 Guard 做联网检查。

**需要开 Clash Verge 吗？** 不需要。Guard 只核对自己启动的 Mihomo 进程、TCP/UDP 监听端口、所选网卡和代理出口。不会检查 Clash 的监听端口、TUN 开关或 Windows 系统代理，旧配置的对应字段也不会阻止启动。专用核心只监听 127.0.0.1，关闭 IPv6 并拒绝 IPv6 目标地址。网卡存在 IPv6 地址不影响启动。此设置不控制远端服务器对域名的解析。两套核心需使用不同端口，系统路由或 DNS 冲突仍可能导致出口验证失败。

需要调整系统和浏览器时，参照 [Windows 时区、校时、Edge 语言和 WebRTC 设置与回滚](skills/claude-local-env/references/environment.md)。安装包不会自动修改这些设置。

Guard 沿用原有静态检查。中文字体和 Emoji 无需清零，只有这两项分别贡献 14 分和 1 分时，总计 15 分仍为低风险。[网页实测清单](skills/claude-local-env/references/fuckclaude-checklist.md) 单独列出第三方检测项，不增加启动条件。

## 启动检查

首次启动、更换节点或修改预期出口 IP 后，Guard 联网核实出口、地区和服务器时间。验证通过后，`runtime\verified-exit.json` 保存节点摘要和地区。记录缺失或损坏时需要重新验证。应用升级、修复防火墙、调整本地端口均不会单独触发出口查询。手动执行 `check` 仍会联网。

**按顺序尝试网卡**　只填写自己信任的接口。多网卡启动时按列表顺序跳过断开的接口，每次仅绑定一个。通过专用代理向 www.microsoft.com 发 HTTPS HEAD 请求，失败再试 www.cloudflare.com，每次最多 4 秒。两站都无法建立 HTTPS 连接就停止本次核心，尝试下一项。全部失败会重试，不使用列表之外的接口。出口不符、防火墙或环境检查失败仍会停止防护启动。运行中网卡断开后重新按表检查，不定时访问探测站点。网卡在线但上游中断时，重开 Guard 可重新选路。

单网卡日常启动和后台检查只核对本机环境、应用版本、网卡、服务、防火墙、专用核心、端口归属和本机 SOCKS5 握手。已缓存的地区仍须符合当前允许列表。**节点在配置不变的情况下更换公网出口，或远端节点离线，本地检查无法识别。**

Guard 版本或目标应用变化、摘要缺失或损坏、初始化未完成以及防护需要修复时，会执行完整核验。关闭 Guard 后删除该摘要可强制下次完整检查。手动审计不使用摘要。

## 日常使用

右键托盘图标可分别查看 Claude Desktop 和 Codex 的状态。看到「可启动」即可点击，「运行中」表示已按配置启动或识别到匹配的代理参数，不代表已验证网络出口。「未确认」表示暂时无法核实启动参数。

- **打开 Guard** 会核对应用版本、Windows 防火墙和专用服务，启动独立代理并按需验证出口。首次写入或更新规则时可能请求管理员授权。未通过检查时托盘会显示原因。Windows 通知会列出可以启动的应用。
- **启动应用** 可双击桌面的 **Claude (Guard)**、**Codex (Guard)** 或 **Antigravity (Guard)**。Guard 检查通过后才启动所选应用。Codex 快捷方式使用白色圆角底和黑色标志。Claude 图标取自本机已安装的应用，缺少图标时使用 Guard 图标。单独打开 Guard 不启动客户端。若应用已运行，重复请求不会排队等待下次启动。
- **应用更新** 首次启动生成 `runtime\app-env.json`，按程序完整路径记录本地 HTTP(S) 代理和回环例外。启动及版本更新时核对并修复，使用 settings.json 顶层 port。Guard 启动桌面应用时读取并验证这一配置。不要手动编辑此文件。
- **从原版图标打开 Claude 或 Codex** 如果桌面主进程缺少当前专用代理参数，或旧版 Guard 启动的 Codex 缺少程序包身份，Guard 会发 Windows 通知并显示「等待退出」。请保存工作并完全退出对应应用。Guard 确认进程退出并复查代理后，带参数重开一次。只关闭窗口可能仍有后台进程。Guard 重启后会重新核对已有主进程，检查通过时不会要求退出。退出 Guard 会取消待重开的请求。
- **Codex 程序包身份** Guard 使用 Codex 包注册的 `chatgpt-desktop.exe` 执行别名，保留独立代理参数和进程环境。在应用运行前核对包版本、应用 ID 和受防火墙保护的程序路径。若提示启动失败，请检查 Windows 的「应用执行别名」和 Codex 安装，更新后重启 Guard 再试。Guard 不会回退到无程序包身份的启动方式。
- **代理范围** 托盘和 Guard 快捷方式会为新进程设置专用代理参数和局部环境变量。原版快捷方式不会读取 Guard 的 `app-env.json`。请用实际连接核实流量路径。
- **Codex** 启用保护后，Guard 在首次启动和应用更新后核对 `%USERPROFILE%\.codex\config.toml` 的 `[shell_environment_policy.set]`，设置 HTTP_PROXY、HTTPS_PROXY 和 NO_PROXY，清除该表中的 ALL_PROXY。设置了 CODEX_HOME 时使用其目录。首次修改已有文件会保留同目录的 `config.toml.before-claudeguard.bak`。设置影响 Codex 启动的命令，退出 Guard 后仍保留，使用这些变量的命令可能无法联网。允许其他配置项包含多行提示词。代理表内无法安全合并的写法会阻止自动写入。桌面主程序和 CLI 自身的联网仍取决于启动环境。
- **终端中的 Codex CLI** 直接输入 `codex` 不会触发桌面切换。Guard 发现 CLI 进程后不能补写它自己的环境变量。使用独立终端时，需在启动 CLI 前给该进程配置指向 Guard 本地监听端口的 HTTP_PROXY、HTTPS_PROXY，并确认没有其他代理或绕过规则。请勿将这些变量写入 Windows 全局环境。
- **Claude Code** 启用保护后，Guard 启动时同步用户 settings.json 的 env 代理项。首次修改已有文件前保留 settings.json.before-claudeguard.bak。该设置也影响单独运行的 Claude Code，退出 Guard 后仍保留。停用防护不会自动恢复旧值。
- **关闭客户端** 后 Guard 继续运行。**退出 Guard** 会停止专用代理，保留客户端进程。防火墙无法确认有效时尝试暂停 Claude 和 Codex 相关进程，防护恢复后按路径、进程 ID 和创建时间恢复。无权限时暂停可能失败。系统服务、驱动和常驻封锁会保留。

## 验证防护

**跨版本防护** 首次授权写入后，WFP 按 Claude Desktop 和 Codex 的程序包家族限制新出站连接，只保留配置的 IPv4 本机代理端口。应用更新时，新进程即使尚未同步路径，也会受到程序包规则约束。自动识别模式会保留 Codex 的家族规则，避免更新期间短暂卸载导致规则消失。该限制对本机所有用户的同一程序包生效。不带对应程序包身份的 CLI、外部辅助进程仍依赖路径规则。

**严格回环白名单（不含 Antigravity）** 首次运行及受保护程序路径或端口变更时，请允许 Guard 写入 Windows Filtering Platform（WFP）规则。Guard 按 Windows 防火墙清单中的 EXE 完整路径限制出站回环连接，仅保留 `127.0.0.1` 上的 `runtime\settings.json` 顶层 `port`。其他本机端口、其他回环地址和 IPv6 回环都会被拦截。规则在 Guard 退出及系统重启后保留。每次启动和约 30 秒一次的后台复检会检查规则。写入或复核失败时 Guard 不会报告防护就绪。

请优先用托盘或 Guard 快捷方式启动。WFP 不会将连接自动改道，也不验证端口由谁占用。Guard 运行时另行核验监听进程。严格模式可能影响使用本地 TCP 或 UDP 的 MCP、OAuth 回调和应用内通信。普通用户运行 `.\ClaudeGuard.exe --transparent audit-loopback` 可以单独复核规则。

在源码目录运行 [连接检查脚本](scripts/watch-desktop-proxy.ps1) 可观察当前 Guard 对应的本机 TCP 连接。运行日志中的 `reason=handoff` 表示退出后自动重开，`reason=explicit` 表示用户主动启动。

在安装目录打开普通用户 Windows PowerShell，运行只读审计。该命令不会启动客户端或安装规则。

```powershell
.\skills\claude-local-env\scripts\audit-claude.ps1 -Exe .\ClaudeGuard.exe
```

运行期间，独立监视器每轮检查后等待 250 毫秒，再核对已知封锁的状态、路径和范围。检测到缺失、禁用或查询异常时，Guard 会在监控循环中停止专用代理并尝试暂停客户端。连续 2.5 秒没有成功结果也会触发停止。约 30 秒一次的后台复检负责发现新增文件、版本和服务变化，并复核本机环境。快速核验不能发现所有高级筛选条件变化。改动 Windows 策略后请手动审计。以上是检查间隔，无法保证在规则失效后立即阻止所有流量。

确认当前 Claude 目录里的全部 EXE 都匹配，且 `audit-locks` 返回 0。「未选择」的程序没有通过这次审计。应用升级后请先让 Guard 同步新路径再启动客户端，旧路径的封锁无法覆盖新路径。

防火墙按程序完整路径限制直连，不对全机浏览器封锁域名。约每 350 毫秒检查进程状态。规则审计不能证明每条连接都经过指定代理。其他本机代理、系统服务代发和升级期间的新路径仍需单独验证。详见[代理正常、故障和恢复测试](docs/WINDOWS_TRANSPARENT.md)。

### Mihomo B 诊断

在安装目录的 `runtime\logs\guard-YYYYMMDD.log` 中搜索 `MihomoB`，按 PID 和时间对照 `Network probe`。只记录内核警告和错误的分类计数，不写入原始消息、节点地址、凭据或请求内容。重复尝试会产生多条警告，计数不代表失败请求数。

- `synSent` 和 `established` 是内核到配置节点的 IPv4 TCP 连接采样数。`sourceInterface=match` 表示采样连接的源地址属于指定网卡。
- `oldestSynObservedMs` 表示观察到的最长等待时间。`maxSampledDialMs` 是两次采样分别观察到等待和已建立状态的最大间隔，非精确握手耗时。启动阶段约每 200 毫秒采样，稳定后约每秒采样，短连接可能遗漏。
- `events` 中的 `tcp/connect/refused`、`tcp/connect/timeout` 等仅按内核输出归类。`lastSample` 为最近一次节点采样，无法逐条关联具体请求。端到端 TLS 和首字节时间以探测日志为准。

## 更新和卸载

安装中断时，重新运行安装包并选择原目录。若提示已存在无策略的 ProxiFyre 服务，请先确认它专供 Guard 使用。拒绝确认会停止恢复。策略已写入但首次启动未完成时，Guard 会复核内容、封锁和服务状态。若授权被拒绝，请先排查并重启 Guard。

升级时重新运行安装包并选择原便携目录。已有 `settings.json` 和 `config.json` 不会被覆盖。旧版如果使用 `%LOCALAPPDATA%\ClaudeGuard`，请先备份，再把个人设置迁到新目录，并核对核心路径。不要把节点凭据提交到 Git。

如需撤销严格回环限制，请先退出 Guard，在安装目录用管理员 PowerShell 运行 `.\ClaudeGuard.exe --remove-loopback`。命令清除 Guard 的 WFP 子层、路径规则和程序包规则，保留 Windows 防火墙锁，下次启动 Guard 将重新安装。请在卸载前执行。

从 Windows「已安装的应用」卸载 Guard 会保留用户数据、常驻防火墙封锁和系统级依赖。**卸载后目标应用仍可能无法直连。** 如需恢复，请先核对每条规则的程序路径及服务归属，再按[卸载说明](docs/WINDOWS_TRANSPARENT.md)处理。

## 构建与测试

Guard 和安装辅助程序使用 C#。在 Windows x64 上，用 PowerShell 7 从干净工作区执行。单独构建 Guard 只需要 .NET Framework 编译器。生成安装包还需要 curl。

```powershell
pwsh -File scripts/build.ps1
pwsh -File scripts/build-setup.ps1
powershell -NoProfile -File tests/test_startup_alignment.ps1
```

安装包输出到 `dist`。在已安装兼容专用服务的测试机上可运行 `pwsh -File tests/test_setup.ps1` 验证安装和升级。该测试联网下载 Mihomo，不安装系统服务。其他测试见 [tests](tests)。

## 使用许可

**个人可以免费使用、修改和分享。禁止商用。** ClaudeGuard 自有代码和文档适用[《ClaudeGuard 非商业许可 1.0》](LICENSE)。

- **分享时**，请附上完整许可、版权和第三方声明。改过的地方要注明，原有使用限制也要保留。
- 倒卖软件、收费代装或托管、捆绑付费产品、用于公司业务或替客户做付费项目。这些都算商用，即使软件本身免费也不允许。
- **使用 AI 工具**时，个人可以为自己的非商业项目选择工具。许可第 2 节对 Anthropic 及相关主体另有限制。

此前按 [MIT](docs/third-party/THIRD_PARTY_NOTICES-ClaudeGuard-MIT.txt) 发布的版本仍按原许可使用。单独标注许可的文件和第三方内容沿用各自条款。

[ProxiFyre](https://github.com/wiresock/proxifyre)、[Mihomo](https://github.com/MetaCubeX/mihomo)遵循各自许可。环境检查规则来源见 [FuckClaude 致谢](docs/third-party/THIRD_PARTY_NOTICES-FuckClaude.txt)。本项目与 Anthropic、OpenAI 无关联。

Copyright (c) 2026 Ap0LoG1zE
