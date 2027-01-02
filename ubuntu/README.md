# ClaudeGuard for Ubuntu

适用于 Ubuntu 26.04 amd64。支持 Claude Desktop、Claude Code、Codex Desktop 和 Codex CLI。参考 [Windows v0.3.9](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/tag/v0.3.9)，保留已有双 Mihomo 配置。实测项目和未覆盖场景见 [验证记录](TESTING.md)。

## 1. 从 ubuntu1 升级

**先保存工作并完全退出 Claude、Codex、ChatGPT 和旧面板。请在独立的 Ubuntu 终端执行。** 主机锁覆盖所有用户。不要从受保护应用的内置终端切换规则。以下命令使用 DEB，系统授权在桌面认证框完成。

```bash
sudo apt install ./claude-guard_0.3.9+ubuntu4_amd64.deb
systemctl --user daemon-reload
/usr/bin/claude-guard policy apply
/usr/bin/claude-guard entries on
systemctl --user try-restart claude-guard.service claude-guard-tray.service
/usr/bin/claude-guard policy audit
/usr/bin/claude-guard panel
```

安装包保留用户配置。严格模式要求新版内核规则和近期审计通过。仅安装文件不会自动迁移正在运行的服务。也可从「高级设置 → 更多工具 → 系统策略与图标」分别执行授权和图标接管。已有旧版自定义系统单元遮盖包内服务时，管理器会中止，避免覆盖自定义配置。

- **原图标**　支持标准 Claude、chatgpt.desktop 和 codex-desktop.desktop 的 Exec 行。当前 Ubuntu 版 Codex Desktop 由 ChatGPT 提供，接管后该图标启动的整个应用都进入隔离网络。用户级入口保留图标、动作和链接占位符。执行 `claude-guard entries off` 可撤销本次生成的入口，保留后续人工编辑。
- **终端**　使用 `claude-guard code` 或 `claude-guard codex`，后接原命令参数。桌面入口为 `claude-guard desktop` 和 `claude-guard codex-desktop`。不会修改全局 shell 环境或重写客户端二进制。
- **绕过菜单时**　用户服务约每秒扫描一次。发现未经管理的应用后提示保存并退出，经确认且复查进程已退出才会新开受管会话。不会自动结束进程或重放旧命令。命令行重启在新终端中进行。通知有延迟，主机锁独立执行。
- **系统规则**　`policy apply` 启用系统锁和当前用户审计定时器。识别到旧版同用户的标准专用防火墙定时器时将其停用，由新定时器接管。约每 10 秒核验 BPF 对象摘要、固定链接及本用户 nftables 表。检测到会话组重建、链接缺失或防火墙漂移时自动重建。丢失审计证明或超过 35 秒未更新时，严格模式关闭受管转发。手动复核和修复分别使用 `claude-guard policy audit`、`claude-guard policy repair`。修复和替换策略后应重新启动受管客户端。

### Codex 独立环境

从 ubuntu4 开始，Codex 桌面版和 CLI 读取当前用户的 `~/.config/claude-guard/codex-env.json`。此文件需由用户或受托 Agent 填写，权限建议 0600。不随安装包分发。字段为 `country`、`region`、`expected_exit_ip`、`timezone`、`language`、`locale`、`proxy_port`、`no_proxy`。请填写经核实的专属出口 IPv4、国家代码和地区全名，使用 IANA 时区、语言标签和已安装的 UTF-8 地区设置。客户端端口为 17897，绕过地址仅允许 localhost,127.0.0.1,::1。

文件不存在时保持原启动行为。配置存在时要求独立节点，启动前和运行中使用守护的 proxy 路径结果复核 IP 和地区，不从 TUN 推断配置，不自动写入 IP。修改后重新启动 Codex。若出口变化或探测缺少地区信息会阻断该会话。系统时区检查独立保留。此功能不修改日常 Codex 的 config.toml、其他应用或系统环境变量。

### 本地 MCP 与 OAuth

在「守护设置」的 JSON 中添加 `local_ports`。下列值仅用于说明格式，请按你的实际端口选择。默认空数组。规则按应用和方向区分，保存后约半秒刷新。不依赖本机 TCP 的 stdio MCP 无需开放端口。

```json
{
  "local_ports": ["desktop:mcp:3000", "codex:oauth:1455"]
}
```

应用字段可用 `desktop`、`code`、`codex-desktop`、`codex`。MCP 让受管应用访问宿主 127.0.0.1 上的指定服务。OAuth 让宿主浏览器访问受管应用在同一端口的 IPv4 回调。端口必须在 1024 至 65535 之间，不能与代理、转发器重叠。禁止通配符。只授权可信服务，完成授权后删除回调规则。不会自动发现随机端口，不支持 IPv6 回调，也不会将整段回环地址放行。多个并行会话不能同时占用同一宿主回调端口。

**网络诊断**　首页点击「网络诊断」或执行 `claude-guard diagnose`。独立节点模式向配置的上游做一次 TCP 采样，核对套接字绑定与物理默认网卡。两种模式都通过当前代理并发访问配置中的前三个 HTTPS 站点，每站最多 10 秒。连接时间包含本地代理入口，隧道和 TLS 合并统计。报告只显示网卡、阶段耗时或错误类别。诊断不调用模型，不切换线路，也不替代出口或隔离自检。

**系统区域切换**　这是从 fuck-claude 整合的可选 GNOME 面板。仅需网络守护时可以跳过区域切换。先按下文配置代理并确认网络检查通过。面板每 8 秒刷新，显示服务、用户区域、Chrome Default 配置、应用进程和 Hermes 默认模型。Claude Code 的登录检查和发送测试消息分开确认，后者可能消耗额度。安装包不含 Claude 客户端、代理订阅或账号，也不能保证账号可用。

1. 打开「ClaudeGuard」，点击「一键开启保护」。守护启动并通过网络自检后，面板记录当前登录会话，提示保存工作并注销。默认仅检查网络。可在高级设置勾选联动切换，开启前请先退出 Chrome 和 Claude。勾选后网络自检通过才会备份并切换区域与 Chrome Default 偏好。取消勾选只影响以后开启，已有备份请通过「恢复原区域」还原。不会自动注销或打开客户端。沿用旧版时如需取消守护自启，执行 `systemctl --user disable claude-guard.service region-login.service`，并取消旧版一次性启动项。
2. 如需切换区域，请在高级设置中操作。先退出 Chrome、Claude Desktop 和受保护会话。切换会更改**全机时区和默认语言**为 UTC 和美式英语，需要 en_US.UTF-8 和系统授权。当前账户的登录语言、区域格式、字体过滤、Chrome Default 语言和 WebRTC、已有客户端语言和匹配的守护时区也会调整。同步的 Chrome 偏好可能影响其他设备。原值保存在 `~/.local/state/region-switch/original.json`，请勿删除。
3. 保存工作并注销，重新登录后手动打开面板。面板按需启动守护并运行 `claude-guard test`。通过后手动打开 Desktop 或 Code。自检有效期 15 分钟，过期可重新自检。客户端未运行时仅表示启动路径通过测试。四个入口均检查受管分组和独立网络命名空间。这些检查不代表虚拟机级隔离，也不验证账号。恢复区域后请再次注销登录。
**用户级安装仅用于开发**　系统策略管理依赖 DEB。普通模式开发测试可在仓库根目录运行。已有依赖时可跳过第一行。需要 GNOME 用户会话、systemd、cgroup v2、本地 HTTP 或混合代理，以及想启动的应用。使用普通用户执行安装脚本。

```bash
sudo apt install runc nftables python3-venv python3-yaml build-essential linux-libc-dev bubblewrap curl libnotify-bin iproute2 python3-gi gir1.2-gtk-3.0 gir1.2-appindicator3-0.1 fontconfig gir1.2-gtk-4.0 gir1.2-adw-1 zenity accountsservice locales gsettings-desktop-schemas dbus-user-session
./ubuntu/install.sh
~/.local/bin/claude-guard settings
~/.local/bin/claude-guard stack-only
~/.local/bin/claude-guard test
```

安装器只在应用自己的虚拟环境安装 pypdf。更新时保留配置。若找不到命令，请用完整路径。**DEB 与用户级安装二选一**，优先卸载旧版，避免用户单元遮盖系统单元。管理员安装包构建方式见下文。

在应用菜单搜索 ClaudeGuard for Ubuntu。首页显示保护状态和应用入口。在「高级设置」中可以手动自检、检查 Code 登录和切换或恢复区域。点击其中的「更多工具」可使用隔离浏览器、检查出口、清理文件、区域检测和守护工具。选择「启动 Clash 与守护」会检查代理，必要时启动 Clash Verge 并等待就绪。选择「守护面板」可单独启动托盘和守护，图标需要 AppIndicators 扩展。首次切换前请完全退出原来的 Claude。托盘显示橙底手势表示配置允许放行，不能证明系统直连锁已安装或某个客户端已受保护。

| 操作 | 终端命令 |
|---|---|
| 启动 Clash 与守护，然后打开 Claude | `claude-guard stack` |
| 只启动受保护桌面版 | `claude-guard desktop` |
| 运行 Claude Code 或 Node | `claude-guard code`、`claude-guard node --version` |
| 打开隔离 Chrome 或测评页 | `claude-guard browser`、`claude-guard browser score` |
| 独立用户目录启动 Edge | `claude-guard edge` |
| 以网络命名空间运行其他命令 | `claude-guard run curl -I https://example.org` |
| 只读检测，成功时导出两路结果 | `claude-guard check --out /tmp/guard-check.json` |
| 在线隔离自检 | `claude-guard test` |
| 状态窗口、诊断、设置 | `claude-guard details`、`claude-guard signals`、`claude-guard settings` |
| JSON 状态、立即复查或重启守护 | `claude-guard status`、`claude-guard refresh` |
| 查看日志 | `claude-guard open log` |
| 停止守护，受保护会话关闭转发并按配置冻结 | `claude-guard stop` |
| 停止守护并解冻受管会话，保持转发关闭 | `claude-guard unblock` |

退出托盘保留后台守护。正常停止守护会恢复由它暂停的外部目标。默认不启用登录自启。需要时执行 `systemctl --user enable --now claude-guard.service claude-guard-tray.service`，取消时执行相同命令并把 enable 改成 disable。无托盘时可用命令行。运行状态和按日轮换的日志位于 `~/.local/state/claude-guard/`。状态含出口 IP 和程序路径，报告含文件名，发布问题前请脱敏。

## Claude 专属节点模式

模板中 `strict_node` 为空，首次安装不会替用户选择节点。普通模式继续使用共享代理。启用专属模式前安装 Clash Verge Rev、系统 python3-yaml 和 Bubblewrap。严格模式下四个入口都要求启用系统规则。先正常退出已有会话，再执行以下步骤。

1. 在终端执行 `claude-guard nodes`。它只读取本机 Clash Verge 已生成的配置，列出支持的节点名称和标识。不要公开命令输出。
2. 在 `claude-guard settings` 中把所选节点的 64 位标识填入 `strict_node`，保持 `block_unverified` 为 true。标识根据协议、地址和端口生成。修改节点后重新启动应用。节点被移除、地址改变或条目重复时，系统不会自动选择替代项。
3. 运行 `claude-guard stack-only`，等待 `claude-guard status` 同时显示 healthy 和 strict_node 为 true。运行 `claude-guard test` 与 `/usr/bin/python3 ubuntu/verify_strict.py` 后，再使用 `claude-guard desktop` 或 `claude-guard code`。
4. 更新订阅后可用 `systemctl --user restart claude-guard-node.service` 重读配置。切换回普通模式需要明确清空标识并重新启动应用。

### 数据路径

```text
受保护会话 → 本地转发器 → 用户私有 Unix 套接字
           → 独立网络命名空间中的 Mihomo（只有回环网卡）
           → 固定目标转发器 → 所选远端节点
```

- 仅接受具有公网 IPv4 地址的 VLESS TCP+TLS 或列入白名单的加密 Shadowsocks 节点。拒绝 DIRECT、跳过证书校验、插件、链式代理和 UDP。独立内核的配置只有一个上游和一条 MATCH 规则。配置通过管道传递，临时文件位于私有 tmpfs，内核启动后即删除。
- 宿主转发器仅向选定节点的 IPv4 地址和端口发起 TCP 连接，绑定主路由表中的物理默认网卡。缺少物理网卡或连接失败即断流。不会退回系统 HTTP 代理、其他节点或 DIRECT。此路径本身不依赖 TUN 转发，TUN 检测仍可作为独立的放行条件。
- 不改全局代理、Clash 分流、系统 IPv6、局域网或 Docker 网络。启用后，主动通过 ClaudeGuard 启动的其他命令也使用这条路径。直接从系统启动的普通程序不使用它。全局 IPv6 检测开启时，如果其他网卡获得全局 IPv6 地址，仅暂停受保护会话。
- 范围为经启动器管理的连接。主机锁只做限制，未经启动器运行的应用不会获得代理转发。外部浏览器、宿主 Unix 服务、已有连接和恶意本机程序不在保证范围内。不得将出口检测理解为所有流量的证明。
- 系统直连锁与 nftables 规则的安装独立于应用，严格模式不要求改写整机防火墙。节点凭据和个人配置不放入仓库。

## 隔离浏览器

适用于 GNOME Wayland、原生 Google Chrome 稳定版和已配置的专属节点。需要 `runc`、`util-linux` 和可用的用户命名空间。中文显示建议安装 `fonts-droid-fallback`。已使用 Docker 的主机可先用 `runc --version` 检查现有运行时，避免替换容器组件。启动器不调用 Docker，也不下载容器镜像。

在应用菜单选择「ClaudeGuard · 隔离浏览器」进入 Claude 网页版。也可以在托盘选择「在隔离 Chrome 中测评」，或先关闭隔离窗口再运行 `claude-guard browser score`。后者会打开第三方网站，网站可看到代理出口 IP。只允许一个会话，已打开时可在窗口内新建标签页。

- 独立的 HOME、Cookie、缓存和历史记录保存在 `~/.local/share/claude-guard-browser/home/`。退出和卸载时保留。不要将此目录提交到 GitHub。容器内不提供宿主密钥环，避免在其中保存密码。下载文件可在该目录的 Downloads 子目录查找。
- 使用英语区域设置和独立字体目录。默认 `browser_timezone` 为 `America/Los_Angeles`，可在设置中改为其他 IANA 时区，关闭隔离窗口后重新启动生效。不会自动推断节点时区。宿主时区检查仍由 `system_timezone` 控制。诊断页读取宿主信息。
- 每次创建临时根目录，挂入只读运行依赖、Wayland 套接字、专用可写目录和代理套接字。独立网络空间仅有回环接口。Chrome 保留自身沙箱，禁用同步、扩展、GPU 加速、QUIC 和非代理 WebRTC UDP。未设置专属节点或隔离失败时不退回普通 Chrome。
- 仅作用于该入口。没有改变 Claude Desktop、Code、Edge、普通 Chrome 或系统字体。宿主文件、音视频、输入法、硬件密钥、系统集成和部分字体可能不可用。Wayland 剪贴板仍可能与宿主交互。网站仍可观察设备、渲染和出口等信号，不能保证匿名或账号可用。

## 2. 网络与配置

修改 `~/.config/claude-guard/config.json` 或从设置面板编辑 JSON。未指定的键使用 [模板](config.example.json) 默认值。保存会触发重新验证。更换代理端口、冻结策略后重新启动相关应用。

| 配置 | 行为 |
|---|---|
| proxy_port、tun | 默认 127.0.0.1 的 7897 端口和 Mihomo 接口。无 TUN 时把 tun 设为空串并关闭 check_tun_egress |
| require_system_proxy | 默认关闭。开启要求 GNOME 手动 HTTP 和 HTTPS 代理均指向指定的本地端口 |
| forbid_global_ipv6 | 默认检查系统 scope global IPv6 地址，包含 ULA。不会修改系统 IPv6 |
| check_tun_egress | 除 HTTP 代理探测，另用 curl 绑定 TUN 接口并禁用显式代理。不能证明每个目标或 DNS 查询遵循相同路由 |
| allowed_countries、allowed_regions | 两个字符串列表。空列表不限制，否则两项都须符合。国家使用大写双字母代码，地区按服务商返回值匹配。缺少地区时尝试备用源 |
| endpoints | 默认按顺序查询 ipwho.is、api.ip.sb、Cloudflare trace，查询方可见出口 IP。确认不符合策略会直接拒绝，不会试到合规为止 |
| block_unverified | 默认开启。关闭时仅放宽查询失败，明确不匹配仍拒绝。未验证结果会在状态中标注 |
| system_timezone、auto_fix_timezone | 默认不检查、不修改。设置 IANA 名称后可检查，修复仅在显式开启且系统已授权 timedatectl 时执行，会改变整台机器的时区。check 命令始终只读 |
| poll_seconds、check_seconds | 默认约 1.5 秒检查本地，30 秒刷新远程。远程查询异步执行，期间保留上一轮有效结果 |
| request_timeout、overall_timeout | 默认单请求 4 秒，每条路径合计 10 秒 |
| freeze_sessions | 关闭转发器后同时要求 systemd 冻结当前启动器的 scope，恢复后解冻。冻结失败时仍关闭转发 |
| watch_claude、watch_edge、watch_node、extra_targets | 异常期间约每 250ms 扫描本用户外部进程，通过 pidfd 暂停和恢复。系统规则核验通过时 Claude 改由内核限制和未受管启动提示处理。扩展目标使用可执行文件绝对路径。Edge 和 Node 开关可能影响无关窗口、开发服务器和编辑器，请谨慎开启 |

**保护边界**

- 四个应用入口和 run 由 rootless runc 创建私有网络、挂载和 PID 命名空间。应用以原 UID、无有效管理能力启动。显式代理入口在私有网络的 127.0.0.1:17897，忽略代理变量的普通 IPv4 TCP 经私有 nftables 和 HTTP CONNECT 转发。应用的子进程通常继承同一网络。域名通过私有 DNS 分配临时 IPv4 地址，再由上游解析。UDP、QUIC 和 IPv6 不做透明转发。应用需要持久真实 DNS 地址或隐式访问宿主服务时可能不兼容。
- 共享用户文件、Unix 套接字和部分桌面服务，不能用作不可信代码的文件沙箱。通过 D-Bus、宿主代理或外部服务另行创建的进程可能不在原进程树内。浏览器和 Edge 保留原有独立路径。
- 系统锁按可执行文件名和 Claude 目录形态识别。匹配 claude、claude-desktop、codex、codex-desktop、Codex、ChatGPT 和部分 Claude 目录，可能影响同名程序。使用 BPF 任务存储继承到新派生进程。宿主仅允许普通 IPv4 TCP 主动连接 127.0.0.1:17897，拒绝新建 UDP 和 IPv6 连接。只有回环设备的非初始用户命名空间使用独立规则。未覆盖既有连接、任意改名程序、通用解释器的首次启动或外部代理程序。替换 BPF 对象时，旧任务存储不会迁移。
- 宿主 nftables 仅管理 claudeguard.slice 所属表。应用离开该组或丢失进程证据时，面板不能确认其受控状态。定时核验存在检测窗口。

- 诊断页移植上游静态权重，读取时区、语言、字体及 Edge 偏好。缺失的 UA、设备、Emoji 信息标为未检测，不参与阻断。评分不表示封号概率。见仓库的第三方许可说明。

## 3. 清理副本

```bash
claude-guard clean ./photo.png ./documents
claude-guard folder
claude-guard open inbox
```

托盘支持多选文件或目录。沿用上游的图片、PDF、Office、音视频清理器。手动清理保留原件。在 `~/ClaudeGuard/` 下，**inbox 是自动搬移区**。请只放准备处理的副本。独立服务按 inbox_seconds（默认 2 秒）轮询，跳过修改不足 2 秒的文件，建议完整复制后再移入。成功时归档到 originals，失败时移至 quarantine 并写原因，输出在 cleaned，报告在 reports。保留目录结构，重名另存。未知普通文件可能原样复制。allow_unclean 默认关闭，显式开启可能放行无法清理的文件。请核对报告和正文。

## 4. 管理员组件与 DEB

在仓库根目录构建。安装包依赖发行版 python3-pypdf。构建和安装不会自动启用系统策略。

```bash
sudo apt install clang libbpf-dev linux-libc-dev build-essential desktop-file-utils
./ubuntu/build-deb.sh
sudo apt install ./dist/claude-guard_0.3.9+ubuntu4_amd64.deb bpftool nftables
systemctl --user daemon-reload
claude-guard tray
```

需要 BPF LSM、BTF、bpffs、可用的 rootless runc 以及默认 systemd 用户层级。请先确认主机允许加载系统规则。多用户机器需协调其他用户，其他用户仍有审计定时器时系统锁保留。

### 撤销与卸载

先退出客户端和受管会话。执行以下命令停止本用户的维护并撤销相关策略。旧版防火墙定时器不会自动恢复。

```bash
claude-guard entries off
claude-guard policy remove
systemctl --user stop claude-guard.service claude-guard-tray.service claude-guard-watch.service
```

卸载前请在面板取消一次性启动并恢复区域。DEB 用户如启用过登录复检或菜单接管，先执行以下命令。需要重新启用自动时区时，可在 GNOME 日期和时间设置中打开。

```bash
systemctl --user disable --now region-login.service region-claude-menu.path
systemctl --user stop region-claude-menu.service
/usr/bin/python3 /usr/lib/claude-guard/region/desktop_entry.py undo
```

卸载前先正常退出受保护应用，撤销已启用的管理员规则。用户安装运行 `./ubuntu/uninstall.sh`。DEB 安装先停止用户服务，再执行 `sudo apt remove claude-guard` 和 `systemctl --user daemon-reload`。配置、上传目录、报告与日志均保留。

应用图标使用 [Fuck Claude 网站原始 SVG](https://fuck-claude.vercel.app/favicon.svg)，授权说明见 [MIT-FC](third-party/THIRD_PARTY_NOTICES-FuckClaude.txt)。托盘在网络异常、检查中或已停止时会改用对应的状态图标。
