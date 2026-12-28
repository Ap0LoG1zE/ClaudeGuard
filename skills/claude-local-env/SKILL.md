---
name: claude-local-env
description: "配置和验收 Windows 上的 Claude 干净环境。用于安装或升级 ClaudeGuard、核对 Claude Desktop 专用代理和区域设置、排查联网异常、验证 Windows 防火墙常驻出站封锁。"
---

# Claude 干净环境配置

目标是让 Claude Desktop 经指定代理联网，代理不可用时阻止直连，并保留其他软件的网络设置。先读 [命令与验收方法](references/commands.md)。有仓库时同时核对 [Windows 透明代理说明](../../docs/WINDOWS_TRANSPARENT.md) 和实际安装版本。以下流程适用于无参数托盘模式。

## 先确认现场

- 确认用户要求的是只读排查、配置还是实机测试。查实际运行的 EXE、快捷方式、便携标记、配置来源、已注册应用版本和活动会话。不要假定仓库构建、安装版和正在运行的版本相同。
- 从现有配置读取目标地区、固定出口、语言和 Windows 时区，只询问缺项。凭据只在本机填写，不回显节点、订阅、令牌或完整配置。修改前备份受影响文件并保留权限。
- 先做只读审计。首次启动 Guard 也可能写入防火墙、切换专用服务、接管或终止当前 agent 所在的 Codex 或 Claude Code。未获授权时不要执行这些操作、启动真实客户端或中断网络。需要切换时先安排保存工作和独立的验证终端。

## 设置 Windows 和 Edge

**配置任务必须逐项执行并复测 [时区、校时、语言、WebRTC 和回滚步骤](references/environment.md)**。只读任务逐项报告差异。尚未获准修改的项目标为待确认。

- 核对出口地区、Windows 时区 ID 与浏览器 IANA 时区，按授权使用 Set-TimeZone 和 Windows 时间同步，检查自动时区是否改回、夏令时和真实 UTC。
- 用 Set-Culture 和 Windows 语言设置对齐区域格式及语言优先级，保留输入法。分别设置 Edge 显示语言和网页首选语言，核对 intl.app_locale、DefinePreferredLanguages、Accept-Language 和 Intl 实测。
- WebRTC 逐项核验 ip_handling_policy=disable_non_proxied_udp、multiple_routes_enabled=false、nonproxied_udp_enabled=false。先备份再改，重启后复查实际用户配置和 Default，获准后验证 ICE 候选与链路。不要以静态分数代替浏览器实测。

## 配置与同步

1. 0.3.1 及后续安装版使用安装目录下的 ClaudeGuard.exe 和 runtime。安装时会下载依赖并按需安装系统服务，不会自动启动客户端。仅核验专用 Mihomo 的 PID、端口和实际出口，不依赖外部代理、TUN 或系统代理。查当前用户 Claude 正式包、独立 Mihomo、专用 ProxiFyre 服务及驱动。服务被其他软件占用时停止迁移。Clash Verge 的代理或 TUN 不能证明专用代理已生效。
2. 核对 settings.json 的应用与核心绝对路径、物理网卡、空闲回环端口、节点和已知固定公网出口。示例保留地址不可使用。对支持的正式安装，省略 protectCodex 和 protectClaudeCode 会自动选择检测到的目标，明确 false 会跳过该目标。不会联动启动客户端，关闭开关也不会删除旧锁。
3. 核对 config.json 的地区允许列表和时区。0.3.2 预览版专用核心禁用 IPv6，拒绝 IPv6 目标并校验公网 IPv4 出口。保留双地址族拦截，不因网卡拥有 IPv6 地址判定失败。检查系统校时、区域格式、Edge 实际配置文件的语言与 WebRTC。需要调整时先确认影响范围，保留原值。不要为通过检查而降低要求、全局禁用网络功能或设置全机代理变量。
4. 执行 validate。获准后用普通用户无参数启动 Guard，按需通过 UAC。等待防护就绪，确认专用服务实际加载的应用路径和端口与当前版本一致。不要用旧版 --start-stack 或 --tray 代替。拒绝授权或同步失败时保留封锁，查日志，修复后重试。

## 必做验收

- 沿用旧版标准。保留中文字体和 Emoji，不要求这两项清零。若只有中文字体 14 分和 Emoji 1 分，合计 15 分可接受，不新增启动门槛。
- 对照 [FuckClaude 十项计分与四项环境检查](references/fuckclaude-checklist.md) 逐项报告。网站实测须经用户授权，缺失项标记未测。

- **由执行本技能的 agent 亲自运行 audit-locks**。配置完成、修复或应用更新后都要复测。独立核对当前 Claude 安装目录全部 EXE 与 Windows 生效规则。记录版本、覆盖数、漏项、退出码及各目标结果。仅看到规则名称、托盘就绪或旧版本规则均不足以通过。无权限、路径不明确或缺少工具时报告未验证并停止启动目标。
- 确认只开 Guard 不会拉起 Claude 或 Codex。查代理监听归属、出口、时区、时钟和浏览器检查结果。明确区分静态检查与浏览器实测。
- 获准后用隔离测试进程做正常、代理不可用、恢复三组对照，检查 TCP、UDP 和无关程序。确认测试进程确实受同等规则约束。不得用结束全部 Mihomo、关闭系统防火墙或中断用户会话来制造故障。
- 分别报告配置、防火墙、代理、故障对照和真实客户端的通过、失败或未测状态。说明变更、保留的规则和回滚方法。测试进程结果不能证明真实客户端的所有流量都受控。
