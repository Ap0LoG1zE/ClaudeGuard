# ClaudeGuard for Ubuntu

Ubuntu 26.04 LTS x86_64 上的用户级启动器，适用于 Claude Desktop 和 Claude Code。每次启动独立监控，退出应用后结束。复用上游的文件清理模块。Windows 版保持原样。

## 安装

需要已安装的 Claude Desktop（命令为 `claude-desktop`）或 Claude Code（`claude`），以及已运行的本地 HTTP 或混合代理。用普通用户从仓库根目录运行安装脚本。仅在缺少依赖时执行第一行。

```bash
sudo apt install python3-venv build-essential linux-libc-dev bubblewrap curl libnotify-bin zenity
./ubuntu/install.sh
~/.local/bin/claude-guard check
~/.local/bin/claude-guard test
```

安装脚本会编译本机辅助程序，在 `~/.local/share/claude-guard/venv` 安装 pypdf，并添加三个应用菜单入口。重新安装会保留配置。要求内核启用 Landlock TCP 规则（ABI 4 及以上）、seccomp 和可用的 Bubblewrap。其他发行版和架构未经验证。

## 配置

编辑 `~/.config/claude-guard/config.json`，重启受保护应用后生效。模板见 [config.example.json](config.example.json)。

| 字段 | 默认值 | 用途 |
|---|---|---|
| proxy_port | 7897 | 127.0.0.1 上的 HTTP 代理端口 |
| tun | Mihomo | 要求接口 UP，空字符串跳过 |
| allowed_countries | [] | 默认接受任何能验证的国家，按需填入大写双字母代码列表 |
| system_timezone | 空字符串 | 可选，检查 /etc/localtime 指向的时区，如 Asia/Shanghai，仅读取 |
| check_seconds | 30 | 远程检查间隔，5 到 3600 秒 |

启动前通过代理请求 [Cloudflare trace](https://www.cloudflare.com/cdn-cgi/trace)，只使用 loc 字段。服务端会看到代理出口 IP。无法验证或检查不通过时拒绝启动。运行期间约每 1.5 秒检查接口、时区和端口，远程查询最多等待 8 秒，期间本地检查会推迟。发现异常后断开转发中的连接并拒绝新连接。复查通过后重新开放转发，应用可能需要自行重试请求。

## 使用

完全退出普通版 Claude，再选择应用菜单的 **ClaudeGuard · Claude 桌面版**。另有 **检查出口** 和 **清理文件**。如果终端找不到命令，请使用完整路径 `~/.local/bin/claude-guard`。

```bash
claude-guard desktop
claude-guard code --version
claude-guard code
claude-guard clean ./photo.png ./documents
```

清理副本写入 `~/ClaudeGuard/cleaned/`，JSON 报告在 `~/ClaudeGuard/`。未知普通文件可能原样复制，检查报告中的 passed_through 和错误项。清理器只处理支持的元数据，不检查正文。不要选择包含输出目录的文件夹。

## 防护范围与限制

- 只覆盖通过此启动器启动的应用及继承限制的子进程。原入口、系统浏览器、外部协议回调和其他进程不受管理。没有开机服务、系统防火墙规则或全局进程暂停。不会更改系统代理、时区或 Clash 配置。
- **Claude Code** 通过 [Bubblewrap](https://github.com/containers/bubblewrap) 创建独立网络命名空间，只有回环接口。内部 HTTP 转发器通过 Unix 套接字连接宿主守护程序。共享文件系统，无法隔离宿主 Unix 服务。主机 localhost 服务、SSH、开发服务器、部分 MCP 及登录回调可能受影响。
- **Claude Desktop** 通过 [Landlock](https://docs.kernel.org/userspace-api/landlock.html) 限制 TCP 连接的目标端口，只放行本次随机分配的转发端口。seccomp 限制新建网络套接字，阻止普通 UDP 和 io_uring_setup。Electron 使用用户命名空间沙箱，禁用 setuid 辅助程序，未使用 --no-sandbox。若系统不支持请检查发行版提供的 AppArmor 配置。
- **桌面版有同端口例外**。Landlock 不区分目标 IP，远端相同端口也被允许。本机其他进程可以连接回环转发器。两种模式都不能防御恶意本地进程或经其他服务代发的请求。出口检查只反映探测地址的路由，代理分流时不代表每个目标都走相同出口。检测存在时间窗，不保证账号安全或服务可用性。
- 发生故障时从终端启动查看错误。若桌面版仍在后台运行，请先正常退出。若检查失败，可用 `ip -br link` 核对接口名，并检查代理端口、配置和网络。

## 测试与卸载

```bash
(cd ubuntu && python3 -m unittest -v)
claude-guard test
# 上游清理测试需要先在开发虚拟环境安装 requirements.txt
python3 tests/test_sanitizer.py
# 退出受保护应用后卸载
./ubuntu/uninstall.sh
```

离线测试模拟连接中断、恢复及出口拒绝。在线自检在两种限制下尝试直连 Cloudflare IPv4 和 IPv6 的 443 端口，并通过代理访问 HTTPS。它不测试账号登录。卸载保留用户配置、清理副本和报告。
