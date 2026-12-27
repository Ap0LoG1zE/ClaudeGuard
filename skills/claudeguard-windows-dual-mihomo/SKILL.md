---
name: claudeguard-windows-dual-mihomo
description: 在 ClaudeGuard Windows 源码中设计、实现或排查双 Mihomo、Node.js/MCP 子进程树隔离及 Windows 专用 Edge 浏览器。适用于把 Ubuntu strict_node 的单节点隔离移植到 Windows、保留日常 Clash Verge TUN、验证专用代理断开后受管进程无法直连或回退。普通切换节点和地区配置请用仓库的 claude-local-env。
---

# Windows 双 Mihomo

先确认任务是讲解、审查还是改代码。讲解时直接给出数据流和验证方法。开发时先查当前分支、改动、构建脚本和实际启动入口。以下基线是 Ap0LoG1zE/ClaudeGuard 的 90c16a8，路径有变化时按符号定位。仅在用户要求部署时改动真实主机网络配置。

## 选择实现范围

- 处理 Desktop、Code、Node.js、Python 或 MCP 时，先读[进程树隔离与对照实验](references/process-tree.md)。其中包括专用 Windows 用户、Job Object、WFP 身份规则和[三层 Node.js 测试脚本](scripts/tree-probe.cjs)。
- 处理隔离浏览器时，先读上述进程树方案，再读[专用 Edge 实现与验收](references/windows-browser.md)。使用单独的用户数据目录和受管启动入口，不改变日常 Edge。
- 完整移植同时执行两份指南。文中的新增文件、入口和参数是开发方案，先核实目标分支的实际实现。Job 负责进程生命周期，WFP 负责限制网络。单独创建浏览器配置目录不能提供网络隔离。

## 画清两条连接

```text
普通应用 → A（日常 Clash Verge / Mihomo，可有 TUN）→ 日常出口
受管应用、子进程及专用 Edge → B（独立 mihomo.exe，HTTP 127.0.0.1:19981）
        → Relay（127.0.0.1:19982，仅转发原始 TCP）
        → 指定物理网卡 → 固定节点 IPv4:端口 → 目标站
```

这里的“内核”指第二个用户态代理进程。两个实例各自运行，只有 A 可管理系统 TUN。B 不读取 A 的活动策略，不经 A 的端口或 TUN。示例端口可配置，必须互异且不与 A 冲突。对照 `ubuntu/strict_node.py` 的 select、build、dial、inside 和 `ubuntu/bridge.py`。Linux 依赖网络命名空间和 Unix socket，Windows 的两个本机 TCP 端口本身没有这些隔离能力。

## 按依赖顺序开发

1. **保留旧配置。** 在 `src/guard/GuardConfig.cs` 和 `config.example.json` 新增默认关闭的独立模式，如 `strictNode.enabled`、`corePath`、`nodeRef`、`listenPort`、`relayPort`、`interfaceId`。旧字段 localProxyHost/Port 继续描述 A。单独解析 B 的端点，不覆盖共享 cfg。严格模式缺配置、端口冲突、节点无效均返回阻断状态。禁止捕获错误后重新加载为默认模式。不要用托盘开关自动降级。
2. **生成最小配置。** 从用户授权的节点源按稳定标识选唯一一条。兼容 Linux pin 时复用 key 的 JSON 序列化字节及 SHA-256 测试向量。仅接受公网 IPv4、有效 TCP 端口及 build 白名单中的 SS 或 VLESS TCP+TLS。保留原 servername、TLS 验证和必要认证字段。拒绝插件、跳过证书验证、链式代理、重复匹配及不支持的传输。真实节点地址只交给 Relay。B 的唯一代理 PINNED 指向本机 Relay，唯一规则为 MATCH,PINNED。禁止导入整份订阅、控制器、自动更新和其他出站选择。
3. **隔离实例。** 以受保护的独立程序路径区分 A 与 B，校验来源、文件权限和预期摘要。避免管理员 Guard 直接执行普通用户可替换的二进制。以低权限运行 B 和独立 Relay，使用各自的身份或程序路径。用独立的受限 ACL 目录放运行配置与缓存，凭据只在本机解密。不要把密钥、原始报错、订阅地址写进命令行、状态、日志或 Git。用目标版本先执行 `mihomo.exe -t -d "<独立目录>" -f "<配置路径>"`，成功后去掉 -t 启动。用 Job Object 管理自有子进程，设置关闭时终止，避免按进程名批量清理。
4. **先限制网络再放行应用。** 按下表实现并回读策略。先阻断受管进程，处理已存在连接，再启动 Relay 和 B。Relay 独占监听，只做双向字节转发，连接目标来自已验证配置，绝不接受客户端指定目的地。出站 socket 在 connect 前设置 IP_UNICAST_IF（IPv4 接口索引用网络字节序），绑定该物理网卡的本地 IPv4。核验实际路径，网卡变化、被 TUN 接管或无法选路时关闭连接并阻断。不要用全局 /32 路由影响其他应用。
5. **接入应用。** `scripts/start_stack.ps1` 的 Wait-ClashReady 面向 A，脚本末尾只提示用户打开 Desktop。在修改 Clash 设置前分出专用分支，保持 A 的配置和生命周期原样，启动 Guard 并等待本轮专用就绪。新增受管启动入口，在普通用户上下文启动应用。对支持的 Electron 版本验证 `--proxy-server=http://127.0.0.1:19981`，对支持代理变量的 CLI 仅在子进程设置 HTTP_PROXY、HTTPS_PROXY 并清理冲突的 ALL_PROXY、NO_PROXY。检查旧单实例、后台服务、子进程和更新后的路径。仅靠参数、环境变量或探测成功不能证明应用已接入。无法约束的路径保持阻断并报告。
6. **调整健康判定。** 在 `Health.cs`、`GuardEngine.cs`、`TrayApp.cs` 串起专用状态。保留原有独立安全检查。将 A 的 TUN、系统代理、无代理探测结果与 B 的可用性分开。B 的 Fetch 显式指定本机 HTTP 代理，备用检测网址仍走 B。核对两个监听者的进程句柄、启动时间、路径、绑定地址及当前规则，检查固定节点连接与出口策略。缓存按配置和启动代次隔离，丢弃旧异步结果。启动、重连、切换节点均先阻断，全部验证后才恢复。任一环节失效立即撤销就绪、关断现有转发和受管连接、清缓存并记录脱敏原因。独立于健康轮询保留强制策略，Guard 崩溃时同样要生效。

## Windows 强制策略

审查 `Firewall.cs` 的 DirectLockTargets、ApplyDirectLock、ApplyBlock 和退出时的 RemoveDirectLock。已有程序级出站阻断不能证明只允许某个回环端口。建议用 Windows Filtering Platform 的 ALE_AUTH_CONNECT_V4/V6 按应用标识、协议、远端地址和端口限制新连接。在自有子层用事务提交互斥的拒绝条件，或高权重精确许可和低权重兜底阻断，验证跨子层仲裁和现有防火墙冲突。勿靠新增 allow 覆盖已有全阻断。

| 主动连接方 | 允许的 TCP 目的地 | 必须验证的拒绝项 |
|---|---|---|
| 受管应用及相关子进程 | 127.0.0.1 的 B 端口 | A、其他本机代理、外网直连、IPv6、UDP/QUIC |
| B | 127.0.0.1 的 Relay 端口 | 外网、A、任意其他回环、IPv6、UDP |
| Relay | 唯一节点 IPv4 和端口，走指定网卡 | 其他目标、虚拟出口、IPv6、UDP |

为健康探针单独限定访问。客户端目的端口规则无法辨别冒充监听者，需在启动前限制监听身份（检查 ALE_RESOURCE_ASSIGNMENT、ALE_AUTH_LISTEN），并验证入站对端和端口抢占场景。区分同路径的共享 node.exe、Edge 和 WebView2，无法按应用路径区分时使用独立身份或专用副本，避免误伤普通会话。检查系统 DNS 服务代发的查询。未验证这些边界时，明确标为部分隔离。

拒绝规则需在 Guard 意外退出后仍有效，不能全部依赖随会话消失的动态过滤器。为本项目分配独立 provider、子层和规则标识。正常退出先停受管工作负载，再关自有进程。显式卸载时仅移除本项目创建的对象并恢复旧模式。验证异常重启后可以恢复或清理。

## 交付前验证

- `scripts/build.ps1` 用 .NET Framework 4.x csc 编译 `src/guard` 顶层 *.cs。遵循现有语言版本，补充 `tests/test_guard_backend.ps1` 的新旧配置、错误分支、缓存失效及恢复测试。在 Windows 仓库根目录运行下列命令。
  ```powershell
  .\scripts\build.ps1
  .\tests\test_guard_backend.ps1
  Get-NetTCPConnection -State Listen -LocalPort 19981,19982 |
      Select-Object LocalAddress,LocalPort,OwningProcess
  ```
- [离线配置样例](assets/mihomo-test.yaml) 仅供在空临时目录用 -t 检查语法，密码是公开测试值。不要用来联网。真实端到端测试在授权的 Windows 测试机使用本地凭据，普通应用持续发控制请求。
- 用受管测试程序及实际应用建立新连接和长连接，按进程关联 TCP 表、WFP 事件及物理网卡和 TUN 抓包。切换 A 节点或停止测试用 A，确认 B 的下一跳不变。出口 IP 恰好相同也要能证明路径。
- 分别停止 B、停止 Relay、断开节点、终止 Guard、抢占端口、切换网卡、制造过期健康结果。每次确认受管旧流断开、新流失败、没有转入 A 或直连，A 正常时普通应用仍可用。单独尝试共享代理、IPv4/IPv6 直连、UDP、DNS、子进程和重启恢复。记录每项证据与未覆盖项。
- 输出改动、运行方式、回滚方法和实测范围。仅有 Linux 配置校验或 Windows 编译成功时，明确保留 Windows 隔离待验证结论。

参考 [Mihomo 入站端口](https://wiki.metacubex.one/config/inbound/port/)、[Microsoft ALE 层](https://learn.microsoft.com/en-us/windows/win32/fwp/ale-layers) 和 [Winsock IP 选项](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-ip-socket-options)。
