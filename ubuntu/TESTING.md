# Ubuntu 验证记录

基线为上游 4c38a43，目标 Ubuntu 26.04 amd64、Linux 7.0.0-48-generic、Python 3.14、GNOME Wayland。下列记录只对应本次测试，不代表其他内核或发行版已通过。

## 自动化

从仓库根目录执行。前三行使用隔离环境安装上游测试依赖。Ubuntu 单元测试不访问实时出口，不改用户配置，进程测试仅暂停自己的临时 sleep 副本。

```bash
python3 -m venv /tmp/cg-tests
/tmp/cg-tests/bin/pip install -r requirements.txt
/tmp/cg-tests/bin/python tests/test_sanitizer.py
(cd ubuntu && python3 -m unittest -v)
```

| 项目 | 结果 |
|---|---|
| Ubuntu 23 项 | 通过，涵盖转发切断与恢复、配置、时效、双路径失败策略、地区、IPv6、系统代理、备用接口、语言信号、pidfd 暂停和恢复、模拟冷启动、清理和隔离 |
| 上游清理器 15 项 | 通过，包括预期隔离的 PSD |
| 用户级安装 | 在临时 HOME 安装与卸载，检查配置、原件与报告保留 |
| 构建 | 包内容检查、desktop-file-validate、APT 模拟安装、虚拟机解包 |

## 桌面实机

- `claude-guard check` 通过。HTTP 代理和绑定 TUN 的请求都返回允许的国家与地区。没有修改时区、系统代理、IPv6 或关闭用户代理。
- `claude-guard test` 两条路径都通过。测试程序分别在 Bubblewrap、Landlock 与 seccomp 环境内访问 HTTPS，直连 IPv4/IPv6 测试地址失败，代理成功。桌面策略还检查 UDP 套接字创建被拒绝。IPv6 失败也可能来自主机缺少路由。
- Claude Desktop 已启动，检查到连接本地转发端口和 seccomp 过滤器。Claude Code、Node 通过版本命令验证。GNOME StatusNotifierWatcher 已注册菜单，状态、设置与静态诊断窗口可启动。
- 仅在无其他受保护会话时做以下中断测试。运行 `claude-guard run sleep 60`，另一个终端用 `systemctl --user list-units 'claudeguard-*.scope'` 取得单元。停止网络守护后通过 `systemctl --user show 单元名 -p FreezerState` 确认 frozen，恢复并重新通过检查后为 running。未通过切断真实 Wi-Fi 验证。
- 本机已有 Clash Verge，测试使用已有代理。冷启动使用模拟测试。未安装 Edge，未验证真实 Edge 窗口、账号登录、推理请求、MCP、管理员时区修复或跨重启行为。

## 管理员测试

使用隔离的 QEMU 临时虚拟机，载入与宿主同版本的 Ubuntu 内核和 netfilter 模块，挂载 cgroup v2、securityfs、bpffs。没有把管理员策略装到宿主。验证使用模拟程序，未在虚拟机内运行真实 Electron 客户端。

1. DEB 在虚拟机成功解包。以包内 BPF 对象和管理脚本加载两个 LSM 链接。模拟桌面和 CLI 路径在策略开启时允许 127.0.0.1，拒绝 127.0.0.2、测试接口地址和 UDP。撤销后连接恢复。独立对照进程不受影响。
2. 在虚拟机建立与桌面用户相同层级的 claudeguard.slice 测试组，使用 dummy 网卡与本地文档测试网段。加载 nftables 表后从该组发送测试包，丢弃计数增加，随后成功撤销表。
3. 可在一次性 Ubuntu 虚拟机中安装构建依赖与 bpftool，并从仓库执行下列命令复测 BPF。**脚本仅限一次性虚拟机**，执行期间规则会影响虚拟机内所有匹配程序。

```bash
cd ubuntu
./build-lock.sh
sudo ./test-lock.sh --disposable-vm
```

包的完整图形化安装、DEB 升级、系统单元开机加载和硬件差异仍需发行前测试。系统规则无法替代对代理分流及本地服务的检查。


## ubuntu2 专属节点补充验证

在系统级 BPF 与指定进程组 nftables 规则已经由管理员启用的 Ubuntu 主机上完成验证。前文虚拟机记录对应 ubuntu1 初次开发。

- 新增 5 项离线测试，检查上游白名单、配置隔离、标识与失败策略、Unix 套接字失效时不退回通用端口，以及严格健康探测走专属入口。
- 执行 `/usr/bin/python3 ubuntu/verify_strict.py`，校验 api.anthropic.com 的 TLS 证书和转发器当时所有已建立的外部 TCP 对端。未发送账号凭据、消息或推理请求。
- 在共享端口仍可用时停止专属服务，观察到已启动的受管会话冻结、专属请求失败。重新启动服务并触发复查后观察到恢复。复测时请先保存工作，中断期间可能需要重试应用请求。
- IPv6 检查包含回环、IPv4 映射、外部 IPv6 目的地址和 UDP。测试可执行文件匹配桌面版、CLI 路径时返回权限拒绝。对照进程可连接 IPv4 映射的本地服务。实测主机没有公网 IPv6 默认路由，因此没有验证双栈公网连通性。
- 前后对比 IPv4 主路由、IPv6 路由、策略路由和现有 Clash 配置，结果一致。局域网例外及 Docker 网桥仍使用原接口。Docker 服务在运行，当前账号无 Docker 套接字权限，未验证容器内的端到端请求。

## ubuntu3 隔离浏览器

在普通桌面用户的会话中运行以下命令。最后一项需要原生 Chrome 和 runc，使用临时目录与本地 Unix 套接字模拟 HTTP 网站，无需账号或实际代理。未设置环境变量时会跳过这项测试。

```bash
cd ubuntu
CG_TEST_CHROME=1 python3 -m unittest
```

- Ubuntu 26.04 amd64、GNOME Wayland、Chrome 158、runc 1.4.0。28 项通过。实测仅有 lo，IPv4 和 IPv6 测试地址无法直连，未挂载宿主主目录或会话总线。两次打开同一临时配置，网页均读到 en-US、en 和 America/Los_Angeles。
- 在普通 systemd 用户会话启动安装后的 `claude-guard browser score`，验证重复启动被拒绝，进程位于 claudeguard.slice 下对应 scope 内，手动冻结与恢复该 scope 成功。专属代理 TLS 和 IPv6 拒绝检查通过。
- 在同一代理节点用两个临时 Chrome 窗口访问[第三方测评页](https://fuck-claude.vercel.app/zh/)。对照组使用中文语言、上海时区、系统字体，得 64/100。隔离组使用英语、美国太平洋时区、受限字体目录，得 2/100，命中 Emoji 渲染。两次 IP 纯净度均为 58/100。仅为当次观测，不作为自动化断言或账号风险预测。测试用调试端口仅在临时网络空间内开启，发行启动器不启用调试端口。
- 未用账号登录或发送聊天请求，未验证音视频通话、硬件密钥、所有 CJK 字形、Docker 容器业务或整机重启。

## 区域面板和 DEB

从仓库根目录运行。区域测试使用临时配置和模拟的系统接口，覆盖切换、恢复、回滚、Chrome 冲突、登录任务、守护模式和模型回复判断。DEB 检查只在临时目录解包。上述检查不验证真实的系统授权、注销重登、账号权限或在线推理。

```bash
(cd ubuntu/region && /usr/bin/python3 -m unittest)
./ubuntu/test-region-deb.sh ./dist/claude-guard_0.2.2+ubuntu8_amd64.deb
```
