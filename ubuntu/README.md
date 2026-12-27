# ClaudeGuard · Ubuntu

为 Ubuntu 26.04 amd64 提供 Claude Desktop、Claude Code 启动器，用户级网络守护、GNOME 状态菜单和上传副本清理。上游基线为 Windows 0.2.2。运行和测试边界见 [验证记录](TESTING.md)。

## 1. 安装和启动

**直接安装 DEB**　在下载目录执行以下命令。已有用户级安装的机器请先阅读本文末尾的卸载说明。先恢复区域设置并退出受保护应用，避免旧的用户服务覆盖新版。安装不会删除个人配置，也不会自动修改时区或打开 Claude。

```bash
sudo apt install ./claude-guard_0.2.2+ubuntu8_amd64.deb
systemctl --user daemon-reload
/usr/bin/claude-guard panel
```

**系统区域切换**　这是从 fuck-claude 整合的可选 GNOME 面板。仅需网络守护时可以跳过区域切换。先按下文配置代理并确认网络检查通过。面板每 8 秒刷新，显示服务、用户区域、Chrome Default 配置、应用进程和 Hermes 默认模型。Claude Code 的登录检查和发送测试消息分开确认，后者可能消耗额度。安装包不含 Claude 客户端、代理订阅或账号，也不能保证账号可用。

1. 打开「ClaudeGuard」，点击「一键开启保护」。守护启动并通过网络自检后，面板记录当前登录会话，提示保存工作并注销。此操作不更改区域设置，也不自动注销或打开客户端。沿用旧版时如需取消守护自启，执行 `systemctl --user disable claude-guard.service region-login.service`，并取消旧版一次性启动项。
2. 如需切换区域，请在高级设置中操作。先退出 Chrome、Claude Desktop 和受保护会话。切换会更改**全机时区和默认语言**为 UTC 和美式英语，需要 en_US.UTF-8 和系统授权。当前账户的登录语言、区域格式、字体过滤、Chrome Default 语言和 WebRTC、已有客户端语言和匹配的守护时区也会调整。同步的 Chrome 偏好可能影响其他设备。原值保存在 `~/.local/state/region-switch/original.json`，请勿删除。
3. 保存工作并注销，重新登录后手动打开面板。面板按需启动守护并运行 `claude-guard test`。通过后手动打开 Desktop 或 Code。自检有效期 15 分钟，过期可重新自检。客户端未运行时仅表示启动路径通过测试。Desktop 检查启动父进程与 seccomp，Code 检查受管分组和独立网络命名空间。这些检查不代表虚拟机级隔离，也不验证账号。恢复区域后请再次注销登录。
4. 默认不改原 Claude 图标。如需接管现有用户菜单，执行 `systemctl --user enable --now region-claude-menu.path` 和 `systemctl --user start region-claude-menu.service`。仅处理标准的用户级 Claude Desktop 启动项。

**用户级安装** 在仓库根目录运行。已有依赖时可跳过第一行。需要 GNOME 用户会话、systemd、cgroup v2、本地 HTTP 或混合代理，以及想启动的应用。使用普通用户执行安装脚本。

```bash
sudo apt install python3-venv python3-yaml build-essential linux-libc-dev bubblewrap curl libnotify-bin iproute2 python3-gi gir1.2-gtk-3.0 gir1.2-appindicator3-0.1 fontconfig gir1.2-gtk-4.0 gir1.2-adw-1 zenity accountsservice locales gsettings-desktop-schemas dbus-user-session
./ubuntu/install.sh
~/.local/bin/claude-guard settings
~/.local/bin/claude-guard stack-only
~/.local/bin/claude-guard test
```

安装器只在应用自己的虚拟环境安装 pypdf。更新时保留配置。若找不到命令，请用完整路径。**DEB 与用户级安装二选一**，优先卸载旧版，避免用户单元遮盖系统单元。管理员安装包构建方式见下文。

在应用菜单搜索 ClaudeGuard。首页显示保护状态和应用入口。在「高级设置」中可以手动自检、检查 Code 登录和切换或恢复区域。点击其中的「更多工具」可使用隔离浏览器、检查出口、清理文件、区域检测和守护工具。选择「启动 Clash 与守护」会检查代理，必要时启动 Clash Verge 并等待就绪。选择「守护面板」可单独启动托盘和守护，图标需要 AppIndicators 扩展。首次切换前请完全退出原来的 Claude。托盘显示橙底手势表示配置允许放行，不能证明系统直连锁已安装或某个客户端已受保护。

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

模板中 `strict_node` 为空，首次安装不会替用户选择节点。普通模式继续使用共享代理。启用专属模式前安装 Clash Verge Rev、系统 python3-yaml 和 Bubblewrap。桌面版还要求启用下文的系统直连锁。先正常退出已有会话，再执行以下步骤。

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
- 范围为经启动器管理的连接。仅使用系统 BPF 的普通入口仍可访问其他本机回环服务，不自动绑定该节点。外部浏览器、宿主 Unix 服务、已有连接和恶意本机程序不在保证范围内。不得将出口检测理解为所有流量的证明。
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
| watch_claude、watch_edge、watch_node、extra_targets | 异常期间约每 250ms 扫描本用户外部进程，通过 pidfd 暂停和恢复。默认仅选中 Claude。扩展目标使用可执行文件绝对路径。Edge 和 Node 开关可能影响无关窗口、开发服务器和编辑器，请谨慎开启 |

**保护边界**

- CLI 和 run 使用 Bubblewrap 隔离网络，仅保留 loopback，经 Unix 套接字连接受控代理。共享宿主文件系统和部分本地服务，开发服务器、SSH、MCP 或登录回调可能受影响。
- 桌面版使用 Landlock 限制 TCP 目标端口，seccomp 限制 UDP 等套接字。使用 Electron 用户命名空间沙箱，禁用 setuid 辅助程序。Landlock 不能限定目标 IP，未加载系统直连锁时仍有远端同端口例外。其他本机进程可访问回环转发器。
- 普通入口不自动获得启动器隔离。外部进程监控只有暂停和恢复，存在发现延迟，不能撤回已发送的数据。GNOME 可能把窗口主进程迁到其他 scope，用户级冻结和 nftables 只覆盖保留在指定组内的进程。外部暂停按可执行文件匹配补充保护。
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
sudo apt install ./dist/claude-guard_0.2.2+ubuntu8_amd64.deb bpftool nftables
systemctl --user daemon-reload
claude-guard tray
```

**可选的常驻直连锁** 使用 BPF LSM。需要启用 bpf LSM、BTF 和 bpffs。影响整台机器上的匹配程序，包含名为 claude、claude-desktop、父目录名为 claude-desktop 或位于 claude/versions 下的可执行文件。仅允许它们新建的普通互联网 TCP 连接到 127.0.0.1，拒绝 IPv6 连接和新建 UDP 套接字。既有连接、改名的其他程序、通用 Node 解释器、Unix IPC 和代理分流不在此保证内。应用策略前先退出相关应用。不要在不熟悉的共享主机上直接启用。

```bash
sudo systemctl enable --now claude-guard-lock.service
sudo /usr/lib/claude-guard/direct-lock.sh status
# 撤销并取消开机加载
sudo systemctl disable --now claude-guard-lock.service
```

**可选会话防火墙** 仅适用于默认 systemd 用户层级。以下命令由桌面用户在自己的终端执行。单独的 nftables 表阻断 claudeguard.slice 的非回环流量，不修改其他表。用户注销、slice 重建或防火墙重载后需要重新应用。这与常驻直连锁是两个独立开关。

```bash
systemctl --user start claudeguard.slice
sudo /usr/lib/claude-guard/firewall.sh apply "$(id -u)"
sudo /usr/lib/claude-guard/firewall.sh status "$(id -u)"
# 撤销
sudo /usr/lib/claude-guard/firewall.sh remove "$(id -u)"
```

卸载前请在面板取消一次性启动并恢复区域。DEB 用户如启用过登录复检或菜单接管，先执行以下命令。需要重新启用自动时区时，可在 GNOME 日期和时间设置中打开。

```bash
systemctl --user disable --now region-login.service region-claude-menu.path
systemctl --user stop region-claude-menu.service
/usr/bin/python3 /usr/lib/claude-guard/region/desktop_entry.py undo
```

卸载前先正常退出受保护应用，撤销已启用的管理员规则。用户安装运行 `./ubuntu/uninstall.sh`。DEB 安装先停止用户服务，再执行 `sudo apt remove claude-guard` 和 `systemctl --user daemon-reload`。配置、上传目录、报告与日志均保留。

应用图标使用 [Fuck Claude 网站原始 SVG](https://fuck-claude.vercel.app/favicon.svg)，授权说明见 [MIT-FC](../THIRD_PARTY_NOTICES-FuckClaude.txt)。托盘在网络异常、检查中或已停止时会改用对应的状态图标。
