---
name: claude-local-env
description: "配置和验收 Windows 上的 Claude 干净环境。用于安装或升级 ClaudeGuard、检查浏览器指纹与清理指定站点数据、核对 Claude Desktop 专用代理和区域设置、排查联网异常、验证 Windows 防火墙常驻出站封锁。"
---

# Claude 干净环境配置

目标是让 Claude Desktop 经指定代理联网，代理不可用时阻止直连，并保留其他软件的网络设置。先读 [命令与验收方法](references/commands.md)。有仓库时同时核对 [Windows 透明代理说明](../../docs/WINDOWS_TRANSPARENT.md) 和实际安装版本。以下流程适用于无参数托盘模式。

## 先确认现场

- 确认用户要求的是只读排查、配置还是实机测试。查实际运行的 EXE、快捷方式、便携标记、配置来源、已注册应用版本和活动会话。不要假定仓库构建、安装版和正在运行的版本相同。
- 从现有配置读取目标地区、固定出口、语言和 Windows 时区，只询问缺项。凭据只在本机填写，不回显节点、订阅、令牌或完整配置。修改前备份受影响文件并保留权限。
- 先做只读审计。首次启动 Guard 也可能写入防火墙、切换专用服务、断开代理或在防火墙故障时暂停当前 agent 所在的 Codex 或 Claude Code。未获授权时不要执行这些操作、启动真实客户端或中断网络。需要切换时先安排保存工作和独立的验证终端。

## 设置 Windows 和 Edge

**配置任务必须逐项执行并复测 [时区、校时、语言、WebRTC 和回滚步骤](references/environment.md)**。只读任务逐项报告差异。尚未获准修改的项目标为待确认。

- 核对出口地区、Windows 时区 ID 与浏览器 IANA 时区，按授权使用 Set-TimeZone 和 Windows 时间同步，检查自动时区是否改回、夏令时和真实 UTC。
- 用 Set-Culture 和 Windows 语言设置对齐区域格式及语言优先级，保留输入法。分别设置 Edge 显示语言和网页首选语言，核对 intl.app_locale、DefinePreferredLanguages、Accept-Language 和 Intl 实测。
- WebRTC 逐项核验 ip_handling_policy=disable_non_proxied_udp、multiple_routes_enabled=false、nonproxied_udp_enabled=false。先备份再改，重启后复查实际用户配置和 Default，获准后验证 ICE 候选与链路。不要以静态分数代替浏览器实测。

## 浏览器指纹检查与站点数据清理

首次配置或用户要求清理时，由 Agent 执行以下步骤。日常启动 Guard 不重复清理。清理站点数据可以移除本地保存的标识，无法重置设备或浏览器本身的指纹。

1. 在目标 Edge 窗口打开 `edge://version`，核对个人资料路径。沿用实际打开登录链接的现有个人资料，无需新建或切换个人资料。
2. 只读列出该个人资料中与 Claude 登录及使用相关的站点和数据类型。说明清理可能导致退出登录、丢失离线数据。让用户确认个人资料和站点范围，未经同意只报告发现。其他产品及共用登录站点需单独确认。
3. 获准后，等用户保存工作并关闭相关标签页，在 Edge 的站点数据管理中逐站清除。核对 Cookie、本地存储、IndexedDB、Cache Storage 和 Service Worker 注册，按需使用开发者工具的“应用程序”面板处理残留。无法按站点清除的项目标为未处理。保留其他网站数据、密码、历史记录、书签和桌面客户端数据，禁止整目录删除或全局清空。
4. 重新访问前复查残留，区分已清理、原本为空、未授权和无法验证。获准联网后再按[浏览器验收清单](references/fuckclaude-checklist.md)复测时区、语言和 WebRTC。DNS 实测可选，系统 IPv6 仅在排障时检查。保留中文字体和 Emoji 设置。只报告范围和结果，不记录 Cookie 值、令牌或完整指纹。

## 配置与同步

1. 0.3.1 及后续安装版使用安装目录下的 ClaudeGuard.exe 和 runtime。安装时会下载依赖并按需安装系统服务，不会自动启动客户端。仅核验专用 Mihomo 的 PID、端口和实际出口，不依赖外部代理、TUN 或系统代理。查当前用户 Claude 正式包、独立 Mihomo、专用 ProxiFyre 服务及驱动。服务被其他软件占用时停止迁移。Clash Verge 的代理或 TUN 不能证明专用代理已生效。
2. 核对 settings.json 的应用与核心绝对路径、用户指定的物理网卡或 PPP 接口、空闲回环端口、节点和已知固定公网出口。示例保留地址不可使用。对支持的正式安装，省略 protectCodex 和 protectClaudeCode 会自动选择检测到的目标，明确 false 会跳过该目标。不会联动启动客户端，关闭开关也不会删除旧锁。
   `interface` 可填写单个名称或用户指定的有序列表。多项时启动会经专用代理探测 HTTPS，检查日志中的 `Selected interface`，确认顺序与实际绑定。不要自动填入其他接口。
   在受保护应用内执行诊断前，核对专用服务规则已同步，`excludes` 仅包含配置中专用核心的完整路径。旧规则可能把诊断核心的出站连接转回本地端口。先从桌面独立复测，不能仅凭 Agent 子进程连接失败判断节点失效。
3. 核对 config.json 的地区允许列表和时区。0.4.1 专用核心禁用 IPv6，拒绝 IPv6 目标并校验公网 IPv4 出口。保留双地址族拦截，不因网卡拥有 IPv6 地址判定失败。检查系统校时、区域格式、Edge 实际配置文件的语言与 WebRTC。需要调整时先确认影响范围，保留原值。不要为通过检查而降低要求、全局禁用网络功能或设置全机代理变量。
4. 执行 validate。获准后用普通用户无参数启动 Guard，按需通过 UAC。等待防护就绪，确认专用服务实际加载的应用路径和端口与当前版本一致。确认 Edge Default 的 webrtc 设置中 ip_handling_policy 为 disable_non_proxied_udp，multiple_routes_enabled 和 nonproxied_udp_enabled 均为布尔值 false。字段缺失或不可读时停止并报告。拒绝授权或同步失败时保留封锁，查日志，修复后重试。
5. 如已安装 Antigravity Desktop，通过 Guard 专用入口启动，检查本机代理连接。它不使用 Guard 的 WFP 回环限制，允许访问动态本地服务。

## 必做验收

- 沿用旧版标准。保留中文字体和 Emoji，不要求这两项清零。若只有中文字体 14 分和 Emoji 1 分，合计 15 分可接受，不新增启动门槛。
- 对照 [FuckClaude 十项计分与四项环境检查](references/fuckclaude-checklist.md) 逐项报告。网站实测须经用户授权，缺失项标记未测。

- **由执行本技能的 agent 亲自运行 audit-locks**。配置完成、修复或应用更新后都要复测。独立核对当前 Claude 安装目录全部 EXE 与 Windows 生效规则。记录版本、覆盖数、漏项、退出码及各目标结果。仅看到规则名称、托盘就绪或旧版本规则均不足以通过。无权限、路径不明确或缺少工具时报告未验证并停止启动目标。
- 确认只开 Guard 不会拉起 Claude 或 Codex。查代理监听归属、出口、时区、时钟和浏览器检查结果。明确区分静态检查与浏览器实测。
- 获准后用隔离测试进程做正常、代理不可用、恢复三组对照，检查 TCP、UDP 和无关程序。确认测试进程确实受同等规则约束。不得用结束全部 Mihomo、关闭系统防火墙或中断用户会话来制造故障。
- 分别报告配置、防火墙、代理、故障对照和真实客户端的通过、失败或未测状态。说明变更、保留的规则和回滚方法。测试进程结果不能证明真实客户端的所有流量都受控。

### 0.4.1 专用入口验收

支持跨版本防护的构建还要核对 WFP 程序包规则。默认保护 Claude 和 Codex 时，首次成功同步日志应包含 `packages=2`。确认更新后的进程具有对应程序包身份。未打包的辅助程序仍需单独验证路径封锁，不能推断所有子进程均有程序包身份。

首次启动或应用路径、端口变化后，另用普通用户运行 `ClaudeGuard.exe --transparent audit-loopback`，检查退出码为 0，并确认回环白名单对应 settings.json 的顶层 port。失败时不要报告防护就绪。严格模式会拦截清单内程序主动连接其他本地端口。分别测试 stdio 和本地 HTTP MCP，不能用 stdio 成功推断 HTTP 可用。出现故障时按时间核对日志中的 MihomoB 和 Network probe，避免分享原始配置或凭据。

首次启动、更换节点或预期出口变化时联网核实出口和地区。日常自动检查不向出口网站请求数据。不要把本地握手成功当成远端可用证明。检查 runtime/app-env.json 中各客户端的当前路径和本机监听端口，并核对 Claude Code 的 settings.json 环境变量和 Codex 用户 config.toml 的 shell_environment_policy.set。检查 CODEX_HOME 和 CLAUDE_CONFIG_DIR 覆盖路径。Codex 的配置只设置派生命令的环境，桌面主进程代理必须单独验证。应用升级后复核，故障测试需确认客户端仍然存活。

逐个核对应用配置中的 `HTTP_PROXY` 和 `HTTPS_PROXY`，两者均应为 `http://127.0.0.1:<专用端口>`，端口取自当前配置并核实监听进程。核对 `NO_PROXY` 为 `localhost,127.0.0.1,::1`。发现通配符、外部域名或额外网段时报告差异。确认配置变更后进程是否已重新启动，不能用配置文件推断现有进程已生效。不得改写全局变量。

核对桌面 Claude (Guard) 和 Codex (Guard) 分别指向安装目录下的 ClaudeGuard.exe 并带 --launch claude 或 --launch codex。分别核对原版快捷方式与 Guard 快捷方式。原版启动缺少代理参数时应提示完全退出并重开一次。核对 Codex 主进程的程序包身份和应用 ID。旧版启动的无身份 Codex 应提示完全退出并重开一次。保留身份和参数均正确的客户端，重启 Guard 应显示“运行中”，不重复提示，正常关闭后不自动重开。单独的 CLI 不应占用桌面按钮。原版启动不经过 Guard 的环境变量注入，必须另查实际连接。经用户同意后，从独立终端用测试进程验证无全局代理、存在冲突代理、专用代理中断三种情况。核对专用端口所有者、实际出口和防火墙生效记录。未测试真实应用时明确标注。不要为验证断网而中断当前会话。
