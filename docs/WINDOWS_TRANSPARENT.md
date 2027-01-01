# ClaudeGuard 0.4.1 Windows 透明代理测试说明

**安装包用户** 请先看 [README](../README.md)。安装包使用便携配置，文中手动部署的 `bin\ClaudeGuard.exe` 对应安装目录下的 `ClaudeGuard.exe`，代理设置位于 `runtime\settings.json`。只检查独立核心，不要求外部代理、TUN 或系统代理。安装程序已创建模板并按需调用官方服务安装包，无需重复手动安装。仅在安装程序新建专用服务或用户已确认恢复中断安装、服务已停止且策略不存在时，Guard 才会在首次授权后创建初始策略。已有配置冲突时请先核对归属。

仅用于隔离测试机和测试账户。实验功能不提供零泄漏保证，也不能只凭启动成功或出口 IP 相同判定通过。本流程只使用单个 .NET Framework 4.7.2+ 的 `bin\ClaudeGuard.exe`，不需要 Python、pip、venv 或单独下载启动器。本说明不记录任何真实账户、真实 IP 或真实节点凭据，也不要求在真实机器上执行启动测试。

## 从启动到退出

应用从 GuardConfig 默认位置读取旧版环境要求（仓库运行时为 `runtime/config.json`）。检查专用代理和时区，强制本机专用核心使用 IPv4 并拒绝 IPv6 目标，保留 ProxiFyre 对两种地址族的拦截，首次启动、更换节点、预期出口变化或验证缓存无效时，按允许列表联网核对专用代理出口国家和地区。联网验证时通过专用代理获取 HTTPS 响应日期，允许系统时钟相差两分钟。Edge 语言、区域、WebRTC 和时区采用旧版静态检查，综合评估必须为低风险。不会打开浏览器、改动时区或启动旧版全局阻断。

1. 用普通用户双击 `bin\ClaudeGuard.exe`。托盘读取设置、核对专用服务和防火墙规则、启动独立 Mihomo B 并检查环境。服务未运行时，Windows 可能要求一次管理员授权。重复双击不会启动第二套代理。
2. 检查通过后，Windows 通知列出可启动的 Claude Desktop 和 Codex。没有确认框，也不会自动打开 Claude。失败时托盘显示原因并自动重试。
3. 通过托盘或桌面上的 Claude (Guard)、Codex (Guard) 启动。对应命令为 `ClaudeGuard.exe --launch claude` 和 `ClaudeGuard.exe --launch codex`。Guard 运行中会接收启动请求。首次启动会等待检查通过。
4. 每约 350 毫秒核对当前会话的桌面程序路径、PID 和创建时间。进程变化时在后台读取主进程参数，忽略 Chromium 辅助进程。Codex 还需核对 MSIX 程序包身份和应用 ID。身份检查通过且代理协议、回环地址和端口匹配时显示「运行中」，重启 Guard 也可识别。缺少匹配参数或 Codex 主进程缺少程序包身份时提示手动退出，桌面主进程退出且确认没有新主进程持续 700 毫秒后复查代理并重开一次。无法确认参数时不要求退出。残留的渲染进程不会阻止重开。终端 CLI 不触发此流程。
5. 服务、网卡或端口异常时，Guard 停止专用代理并重试，保留客户端进程。已核实的封锁由独立线程通过 Windows 防火墙接口快速复查，每轮间隔 250 毫秒，超过 2.5 秒未成功则按故障处理。约每 30 秒复检应用、服务、本机 SOCKS5 握手和本机环境。完整防火墙审计在首次运行、应用变化、快速监控故障后或手动审计时执行。退出托盘只停止 B，保留专用服务、驱动和逐路径封锁。退出前请保存工作。
- 命令行 `check` 只读取当前生效防火墙策略，不增删规则。托盘启动会先检查并补齐规则。当前 Desktop 安装目录（含子目录）下的全部 `.exe` 必须已有生效的专用逐路径出站封锁（`ClaudeGuard-Lock-*`，出站阻止、程序路径精确匹配），用于阻止直连回退，**必须保留**。存在生效的全局 `ClaudeGuard-Block-*`、封锁缺失/停用/不完整，或防火墙配置未启用/未使用本地规则时，预检直接失败，不进入独立进程探测或内核检查；不要停用系统防火墙或移除这些逐路径封锁。
- 限制同第 7 节：仍受 ProxiFyre 子进程跟踪、DNS/回环/IPv6 分片、已有后台实例及 MSIX/系统代理代发等限制，且不覆盖专用端口被其他进程占用、外部服务、变更路径或应用更新后的新可执行文件；`settings.json` 含明文凭据，只保留在当前用户受限目录。

## 直连封锁和代理分流

Windows 防火墙按程序完整路径封锁所有远程地址，规则在进程启动前就应生效。350 毫秒轮询用于识别进程，不承担首包拦截。Guard 检查生效策略，限定某个用户、动态关键字、地址段或端口的规则不能替代整条程序封锁。0.4.1 增加持久的程序包家族规则，匹配 Claude 和 Codex 的 MSIX 身份。匹配进程只允许连接 127.0.0.1 的指定端口，版本变化不影响匹配。路径和程序包规则在同一 WFP 事务中替换，校验失败回滚。没有对应程序包身份的进程在新路径锁生效前仍有时间窗口。

[专用代理目的地清单](../src/guard/ProtectedDestinations.cs) 包含 Claude 相关清单及 [OpenAI 官方网络建议](https://help.openai.com/zh-hant/articles/9247338-network-recommendations-for-chatgpt-errors-on-web-and-apps) 列出的 ChatGPT 域名。后缀规则覆盖域名本身和子域，例如 `chatgpt.com` 覆盖 `ws.chatgpt.com`。第三方单独主机按完整域名匹配。用户提供的网段可能包含其他业务，不代表地址归属已核实。

Mihomo 将清单中的连接交给专用节点，末尾的 `MATCH,PINNED` 同样覆盖未列出的连接，不提供直连回退。IP 网段使用 `no-resolve`，避免仅为分流而额外查 DNS。这些规则只对经过专用代理的流量生效。它们不会自动接管浏览器，也不会阻止其他程序或本机代理代发请求。

### 代理未启动时的防护

`audit-locks` 只读核对 Windows 当前生效的本机持久规则。它仅检查设置中选中的目标，报告“未选择”不代表已有防护。审计不启动目标程序，不测试真实流量。缺失规则会返回失败。

`install-locks` 是独立的安装操作，需要管理员授权。它会重新核对当前安装的程序，按完整路径添加缺失的持久出站封锁，并检查规则是否生效，不启动代理、不重启服务，也不移除旧锁。安装前保存工作并关闭选中的应用，已有连接也可能受影响。请先完成安装再使用目标程序。代理未运行时，受保护路径不能直接访问公网。若地址由浏览器、系统服务或其他本机代理代发，程序锁无法核实代发者的出口。

这两个命令均要求有效的设置和当前版本的已注册 Desktop 路径，不要求 Mihomo 正在运行。它们不会修改系统范围的 DNS、浏览器或 TUN 配置。

## 可选的 Codex 和 Claude Code 防护

对于 Windows 注册的受支持 Claude Desktop 安装，省略开关会自动保护已检测到的 Codex 和桌面版内置 Claude Code。旧配置无需补字段。`true` 要求一定能找到并验证该程序，`false` 明确关闭。自定义 Desktop 路径不自动选择其他应用。透明代理托盘固定显示“启动 Codex”。防护未开启或检查未通过时该项不可点击。启用后，Guard 识别安装包内的 CLI 及本地版本目录中签名有效的 Codex CLI。桌面状态无法证明真实网络出口。它们依赖已注册的 Claude Desktop、专用 ProxiFyre 和同一套 Mihomo。以下两个布尔字段可独立放在 `settings.json` 顶层。

| 字段 | 默认值 | 开启后匹配的程序 |
|---|---|---|
| `protectCodex` | 省略时自动识别 | 当前用户注册的 OpenAI.Codex x64 桌面入口、同包的 `app\Codex.exe`（如存在）和内置的 `app\resources\codex.exe` |
| `protectClaudeCode` | 省略时自动识别 | Claude Desktop 在当前用户 Claude-Data 目录下安装的、签名有效的 Anthropic 原生 Claude Code 版本 |

Guard 按包系列、发布者及清单中的 App 入口定位 Codex。Claude Code 使用版本号目录和 12 位十六进制子目录查找。最终按完整路径生成规则，不匹配同名软件、独立 npm 安装、PATH 中的 CLI 或全局 Node。所有已选路径都必须通过出站封锁检查。升级后重新发现并同步，检测与授权期间存在时间窗口。

**首次运行新版前请保存工作并关闭目标程序。** 即使未手动添加开关，发现缺失的防火墙规则或需要同步代理规则时，Guard 也会请求系统授权。仅独立代理由 Guard 的作业对象管理，退出 Guard 或防护异常可能中断网络。若防火墙异常，Guard 会尝试暂停客户端并在防护恢复后继续。Guard 退出或崩溃后保持暂停，重新打开 Guard 并修复托盘提示的故障，验证通过后才恢复同一进程。出口验证缓存不可写时，实测通过即可恢复。防火墙锁会保留，关掉开关不会自动删除已创建的锁。

从 0.3.9 开始，托盘启动时会按常驻封锁清单同步 WFP 回环规则。Antigravity 主程序和三个辅助程序仅使用常驻防火墙和代理，不加入回环限制。其余清单内的程序只允许主动连接 127.0.0.1 的配置端口，其他 IPv4 回环和 IPv6 回环均被阻止。规则不会重定向连接，可能影响本机 HTTP MCP。普通用户运行 `ClaudeGuard.exe --transparent audit-loopback` 复核规则。退出或卸载不会自动清除这些规则。需要撤销时，先退出 Guard，再于卸载前用管理员 PowerShell 执行 `.\ClaudeGuard.exe --remove-loopback`。此命令也会移除跨版本程序包限制，保留原有 Windows 防火墙锁。

专用回环端口同时支持 HTTP 和 SOCKS。请从 Guard 托盘启动相应桌面程序。Guard 给新启动的进程传入本机代理参数和 HTTP(S) 代理环境，子进程可能继承这些设置。直接从原快捷方式或其他终端启动的进程无法补设环境，可能被防火墙拦住。禁止在系统范围设置这些环境变量。应用是否遵循代理参数、沙箱或外部服务是否代发请求，仍需另外实测。

`--transparent prepare` 可在隔离配置目录核对生成的路径，不会写入系统规则。请勿把测试策略加载到日常使用的服务。

## 启动时对齐版本和防火墙

1. 托盘模式先读取当前注册的 Claude Desktop 版本，再查找 Codex 和 Claude Code。以当前可执行文件的完整路径为准。
2. 即使代理规则没有变化，也检查 Windows 中实际生效的本机常驻出站封锁。缺失时请求一次管理员授权，只补缺少的路径。配置相同且封锁完整时不会为写防火墙申请权限。Windows 查询失败时不把未知状态当成规则丢失。
3. 需要迁移专用代理时，先补新路径的封锁并复核，再切换服务规则和本地配置。保留旧版本的封锁。不会覆盖其他应用的代理策略。取消授权或复核失败时不允许从托盘启动应用，修复后重启 Guard 可重试。
4. 等托盘报告就绪再测试。Codex 未运行时“启动 Codex”可点，已有桌面进程时显示“运行中”。退出 Guard 保留客户端，停止专用代理。常驻规则继续生效，但未安装过规则的新版本在首次同步前不受旧路径规则覆盖。

## Desktop 自动更新

无参数托盘启动时和运行中的每轮复检都会验证当前用户注册的 Claude 安装包。如果旧文件已经消失，监测循环会提前结束旧会话并重试。请在更新前保存工作，等待托盘再次显示「防护已就绪」后再启动 Claude。检测和授权有时间窗口，旧路径规则无法封锁刚安装的新路径。

仅适用于系统 Program Files 下 WindowsApps 中的 Claude x64 正式安装包，包系列为 `Claude_pzs8sxrjxfjjc`。Guard 核对发布者、注册状态和四段版本号。只迁移到更高版本。自定义路径、其他系列、降级和不明确的注册信息不会触发自动替换。

1. Guard 核对专用 ProxiFyre 规则。规则与旧配置不符时停止迁移，避免覆盖其他用途的策略。
2. 需要修改系统规则时，Windows 会请求管理员授权。Guard 为新安装目录下的 EXE 添加并核验专用出站封锁，保留旧封锁。随后替换专用策略并重启 ProxiFyre。若启动失败会尝试恢复原策略。
3. 系统规则复核通过后，Guard 原子替换本地规则文件和设置文件。仅更新 `desktop` 字段，保留节点和出口设置。完成环境、代理和出口检查后恢复就绪。
4. 如果拒绝授权或同步失败，先查看运行日志，再重启 Guard 重试。同一次运行不会为同一个目标版本反复请求授权。手动运行 `--transparent check` 只检查，不进行迁移。

## 便携目录

放置空文件 `ClaudeGuard.portable` 后，以下目录相对于 `ClaudeGuard.exe` 所在位置。本文其余步骤中的默认用户配置目录需替换为这里的 `runtime`。该模式优先于 `CLAUDEGUARD_RUNTIME`。请先限制目录访问权限，避免其他用户读取节点凭据。

- `runtime\settings.json` 保存节点、端口和程序路径。把 `core` 改为本次安装的 `Mihomo-B\mihomo.exe` 的绝对路径。
- `runtime\config.json` 保存环境检查要求。日志位于 `runtime\logs`。
- `runtime\app-config.json` 是生成的服务规则。ProxiFyre 服务仍从其安装目录读取生效副本。驱动和服务由 Windows 管理。
- 迁移后重新指向桌面快捷方式。更换安装目录不会自动搬移旧文件。不要随软件分发个人运行目录。

## 1. 前提与组成

- Windows 10/11 x64，普通用户可直接启动的 Claude Desktop（`Claude.exe`），独立 Mihomo B（`mihomo.exe`），ProxiFyre 2.13.1 及 Windows Packet Filter 驱动，以及专用 `ProxiFyreService`（可由托盘请求启动、管理员手动启动或 CLI 预检要求为运行中）。
- 当前 `desktop` 所在安装目录（含子目录）下的全部 `.exe` 必须已有生效的专用逐路径出站封锁（`ClaudeGuard-Lock-*`），并保留用于防止直连回退；存在生效的全局 `ClaudeGuard-Block-*`、封锁缺失/停用/不完整或防火墙策略不满足要求时，预检会停止。
- 配置文件默认路径：`%LOCALAPPDATA%\ClaudeGuard\Transparent\settings.json`；示例见 `docs/transparent.example.json`。
- `prepare` 仅在用户配置目录生成 `app-config.json`。从旧版迁移、修改 Desktop 路径或端口后，需要重新生成并加载规则。
- 先保存工作，完全退出旧版 Guard（包括托盘）。记录 A 的节点、代理端口、TUN 和系统代理状态。若已有其他用途的 `ProxiFyreService`，换用独立测试机，不要覆盖现有配置。

## 2. 安装与配置

1. 按上游说明安装 ProxiFyre 2.13.1 和 Windows Packet Filter 驱动，核对安装包摘要；来源或摘要存疑时停止。可使用专用且停止中的 `ProxiFyreService`，不要关闭驱动签名检查。
2. 单独保存独立 Mihomo B 的 `mihomo.exe`，不要指向 A 正在使用的内核；核对发布方摘要。
3. 复制示例配置并手动编辑：

```powershell
$cfgDir = Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent'
New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
$cfg = Join-Path $cfgDir 'settings.json'
if (-not (Test-Path -LiteralPath $cfg)) {
    Copy-Item -LiteralPath '.\docs\transparent.example.json' -Destination $cfg
}
notepad.exe $cfg
```

示例中的地址是文档保留地址，不能联网使用；其中 `192.0.2.10` 会被校验拒绝，不能用在实际配置中。请手动填写专用节点实际使用的公网地址和已核实的出口 IP。JSON 路径中的反斜杠要写两次。字段说明：

| 字段 | 填写方式 |
|---|---|
| desktop | Claude Desktop 主程序 `Claude.exe` 的完整 Windows 路径。仅支持可直接运行的 Desktop，不填快捷方式、CLI 或商店应用标识；不能位于 `bin` 目录。 |
| core | 独立保存的 `mihomo.exe` 完整 Windows 路径。 |
| interface | 物理网卡或 PPP 名称，支持按顺序尝试的列表，如 `["Dr.COM","WLAN"]`，多项时启动会经专用代理测试 HTTPS；不能带首尾空白、逗号或使用 `.`、`..`。 |
| port | 本机 TCP 和 UDP 独占端口，范围 1024–65535，默认 19981；不能与 A 或其他服务重叠。 |
| expectedExitIP | B 经代理访问出口检测端点时已知的固定公网单播 IPv4（手动核实填写）。 |
| node | 仅一个支持 UDP 的节点。`server` 必须是公网 IPv4；支持 SS（`aes-128-gcm` / `aes-256-gcm` / `2022-blake3-aes-256-gcm`）或 VLESS TCP+TLS（可选 Reality）。不要填写订阅链接。 |

`settings.json` 含明文凭据，只保留在当前用户受限目录。不要提交、上传或发送 `settings.json`、订阅、真实 IP、账户、私钥、原始日志或抓包。只把生成的 `app-config.json` 复制到专用 ProxiFyre 目录，不要复制 `settings.json`。

## 3. 命令行

```text
bin\ClaudeGuard.exe --transparent validate|prepare|audit-locks|install-locks|check|start [--config <path>] [--out <new-path.txt>]
```

| 动作 | 作用与要求 |
|---|---|
| `audit-locks` | 只读检查已选择程序的持久防火墙封锁。 |
| `install-locks` | 单独安装并复核持久出站封锁。会请求管理员授权，可能中断目标程序联网。 |
| `validate` | 离线校验配置格式、字段类型、路径格式和节点参数。有效返回 0，无效返回 2。不检查文件是否存在、服务、网卡、端口占用、实际出口，也不写入规则或启动进程。 |
| `prepare` | 校验路径并生成专用规则文件，不修改服务。 |
| `check` | 临时启动 B，检查服务、规则、监听归属、环境和出口后关闭 B。不启动 Desktop。 |
| `start` | 持续运行后台监测，外部桌面实例只提示。日常使用请从无参数托盘启动和退出。 |

说明：

- `--config` 省略时读取 `%LOCALAPPDATA%\ClaudeGuard\Transparent\settings.json`。
- `--out` 是诊断文本路径，必须是不存在的新文件（已存在会返回 3），内容为无 BOM 的 UTF-8 单行文本。不要命名为 `app-config.json`（该名称被保留，不会写入诊断）。自动化或测试时应显式传入新的 `.txt` 路径；省略 `--out` 会弹出消息框，不适合脚本。
- `--config` 和 `--out` 各最多一次；参数错误返回 2。
- 返回码：`0` 成功；`2` 配置/参数无效或需要普通用户；`3` 无法写入 `--out`。`validate` 的约定为有效 0、无效 2。
- `check` 和 `start` 会联网。请先退出已运行的 Guard，避免端口冲突。

## 4. 普通用户 CLI 操作

在仓库根目录（如果只有单个 EXE，请将下方路径改成 .\ClaudeGuard.exe）或 `ClaudeGuard.exe` 所在目录打开普通 PowerShell（不要用管理员终端运行本程序）。以下辅助函数便于等待单文件 GUI 程序结束并取得返回码：

```powershell
$exe = '.\bin\ClaudeGuard.exe'
$cfg = Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent\settings.json'

function New-Out([string]$tag) {
    return (Join-Path $env:TEMP ('cg-' + $tag + '-' + [guid]::NewGuid().ToString('N') + '.txt'))
}
function Invoke-Transparent([string]$action, [string]$out) {
    $argLine = '--transparent ' + $action + ' --config "' + $cfg + '"'
    if ($out) { $argLine += ' --out "' + $out + '"' }
    $p = Start-Process -FilePath $exe -ArgumentList $argLine -Wait -PassThru
    return $p.ExitCode
}
```

### 离线校验

```powershell
$out = New-Out 'validate'
$code = Invoke-Transparent 'validate' $out
$code
Get-Content -LiteralPath $out -Encoding UTF8
```

期望返回 0。重复 JSON 键、未知字段、缺失字段、错误路径、私网/保留 IP（含 `192.0.2.10`）、非法端口和非法节点参数应返回 2。诊断不得包含密码、UUID 或其他敏感值。

### 生成规则

```powershell
$out = New-Out 'prepare'
$code = Invoke-Transparent 'prepare' $out
if ($code -ne 0) { throw 'prepare 失败' }
Get-Content -LiteralPath $out -Encoding UTF8
Get-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent\app-config.json') -Encoding UTF8
```

生成的规则应只有一条指向 B 的代理规则，默认情况下 `appNames` 仅包含 Desktop 的完整路径，开启附加防护后还包含已核验的附加程序路径，`includeChildren` 为 `true`。`prepare` 每次使用新的 `--out` 文件。

### 管理员加载专用规则

仅在隔离测试机管理员终端执行，并确认 `ProxiFyreService` 已停止。按提示输入普通用户生成的 `app-config.json` 完整路径；管理员与普通用户不同时不要使用管理员自己的 `LOCALAPPDATA`。

```powershell
$ErrorActionPreference = 'Stop'
$source = Read-Host '普通用户生成的 app-config.json 完整路径'
$folder = Read-Host '专用 ProxiFyre.exe 所在目录'
if ((Get-Service ProxiFyreService).Status -ne 'Stopped') { throw '服务未停止' }
if (-not (Test-Path -LiteralPath (Join-Path $folder 'ProxiFyre.exe'))) { throw '目录错误' }
$dest = Join-Path $folder 'app-config.json'
if (Test-Path -LiteralPath $dest) {
    $backup = "$dest.before-claudeguard-$(Get-Date -Format yyyyMMddHHmmss)"
    Copy-Item -LiteralPath $dest -Destination $backup -ErrorAction Stop
}
Copy-Item -LiteralPath $source -Destination $dest -Force
Start-Service ProxiFyreService
Get-Service ProxiFyreService
```

确认服务为 Running。不要启用全局 DNS 转发；`prepare` 只生成到 `%LOCALAPPDATA%\ClaudeGuard\Transparent`，不会改写专用 ProxiFyre 目录中的配置或重启服务，服务配置仍按上述管理员步骤手动复制和重载。

### 预检与独立进程测试

回到普通用户终端，确保 Desktop 未运行、当前安装目录逐路径出站封锁完整且没有生效的全局 `ClaudeGuard-Block-*`：

```powershell
$out = New-Out 'check'
$code = Invoke-Transparent 'check' $out
$code
Get-Content -LiteralPath $out -Encoding UTF8
```

期望返回 0。此项检查使用显式 SOCKS 请求验证出口。要验证透明转发，需额外使用独立测试进程。

## 5. 独立进程与故障对照测试

只使用测试进程，不启动真实 Desktop。在隔离环境中将 `tests/TransparentProbe.cs` 与 `src/guard/TransparentJob.cs` 一起编译为 `CGRunner.exe`，同目录复制为 `CGProbe.exe` 和 `CGLeaf.exe`。临时让专用服务匹配 CGProbe 完整路径并启用子进程匹配。在 B 未运行时执行 `CGRunner.exe serve 19981`。新增空文件 `child-mode` 后再运行一次。两次应返回 0。本地 SOCKS 测试端只回显随机挑战，不转发外网请求。测试后恢复正式规则。

| 测试 | 操作 | 预期 |
|---|---|---|
| 基线 | 记录 A 的节点、TUN、系统代理；普通浏览器访问常用网站 | 正常访问，后续作对照 |
| 离线回归 | 运行 `tests\test_transparent.ps1`（Windows PowerShell，使用真实 `bin\ClaudeGuard.exe` 和隔离临时目录） | 不读取真实设置、不访问网络；验证有效/无效配置、重复键、路径、IP、端口、SS/VLESS、`prepare` 拒绝写入和敏感值不泄漏 |
| 离线校验 | 运行 `validate` 并检查返回码和输出 | 有效 0、无效 2；输出为无 BOM 的 UTF-8，无敏感值 |
| 预检 | 逐路径封锁完整、服务 Running、Desktop 未运行时运行 `check` | 返回 0；监听归属和出口检查通过；未打开 Desktop |
| 正常对照 | 独立进程测试经正常代理/节点访问已核实的出口端点 | 探测和出口检查通过；PID 为独立 B，记录结果 |
| 代理不可用对照 | 同一独立进程测试在代理不可用（例如节点不可达或停止已核验 PID 的 B）时探测 | 探测/出口检查失败封闭，不出现直连回退；逐路径出站封锁仍启用，不启动 Desktop |
| B 归属 | B 运行期间另开普通 PowerShell 查看配置端口的 TCP/UDP 监听 | 两个端点均为 `127.0.0.1` 且 PID 相同；任务管理器中该 PID 对应独立 `mihomo.exe` |
| 日常对照 | 打开网页、运行普通 Node 任务，查看 A 的连接列表 | 普通应用仍按 A 的配置运行；B 的节点连接未被 A 再次代理 |
| 进程清理 | 关闭测试进程，再退出托盘 | 关闭测试进程后 B 仍驻留，退出 Guard 后 B 结束，其他程序保持运行 |

B 归属核对示例：

```powershell
$cfgDir = Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent'
$port = (Get-Content -LiteralPath (Join-Path $cfgDir 'settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json).port
Get-NetTCPConnection -State Listen -LocalPort $port | Select-Object LocalAddress, LocalPort, OwningProcess
Get-NetUDPEndpoint -LocalPort $port | Select-Object LocalAddress, LocalPort, OwningProcess
Get-Service ProxiFyreService
```

可选的第二轮故障测试（每项单独执行，恢复后重新 `check`）：独立 MCP/Node 子进程与普通 Node 对照；切换 A 节点验证 A/B 独立；仅结束已核验 PID 的 B；管理员停止/启动专用服务；节点失效与恢复；另开会话按 Ctrl+C 后检查残留。以上均使用独立进程，不启动 Desktop；不要在远程连接依赖的网卡上做断网测试。

无法启动时优先核对：`validate` 失败看 JSON 重复键/未知字段/保留 IP（含 `192.0.2.10`）/双反斜杠、完整路径、Desktop/Core 文件名和端口范围；`prepare` 失败看 Desktop 是否存在、是否普通用户、目录写入权限；`check`/`start` 失败先看逐路径出站封锁是否覆盖当前安装目录全部 `.exe`、是否误留生效的全局 `ClaudeGuard-Block-*`、防火墙配置是否启用/使用本地规则，再看服务版本与驱动、`app-config.json` 是否最新、B 监听与端口占用、A 的 TUN/Fake-IP 冲突、`expectedExitIP` 是否与节点地址混淆。

## 6. 停止与回滚

1. 保存工作后点击“退出 ClaudeGuard”。这会保留客户端并停止专用 Mihomo B，保留专用服务及逐路径出站封锁。
2. 若要停止专用服务，在隔离测试机管理员终端停止 `ProxiFyreService` 并确认状态为 Stopped；恢复备份的 `app-config.json`。原本没有该文件时，只移走本次生成的副本。**保留现有逐路径出站封锁（`ClaudeGuard-Lock-*`），不要移除或停用**；如需解除直连封锁，使用独立明确的管理流程，不在本测试范围。驱动保留给其他软件使用；需要卸载时通过系统“已安装的应用”处理。
3. 按需清理 `%LOCALAPPDATA%\ClaudeGuard\Transparent` 中的 `settings.json`、`app-config.json` 和异常断电后可能残留的临时配置。不要按名称批量结束 `mihomo.exe` 或 `node.exe`。
4. 确认普通应用、浏览器和 A 的基线已恢复。未满足自动更新条件时，若 Claude Desktop 路径变化或应用更新增删/替换可执行文件，逐路径封锁可能缺失或不完整，预检会停止；需针对新路径重新建立并核对全部 `.exe` 的出站封锁。路径变更后重新生成并加载服务规则。

## 7. 限制

- 实验功能，不提供零泄漏保证，也不代替隔离测试机上的独立进程与故障对照验证。
- 逐路径出站封锁只覆盖当前 `desktop` 所在安装目录（含子目录）下的 `.exe`，用于防止这些程序直连回退；不覆盖其他安装路径、浏览器/普通应用、外部服务、系统代理或 MSIX 代发。更新后需确认自动同步已完成。若无法自动迁移，请手动核对封锁并重新 `prepare`、加载服务规则。
- 参阅 ProxiFyre 子进程跟踪限制：ETW 丢事件、短命父进程、服务停机和外部服务代发可能导致直连或进入 A；轮询本身有时间窗口。Windows DNS Client 代发的请求、端口 53、回环和 IPv6 分片等不在保证范围内；未开启全局 DNS 重定向。
- B 在本机回环端口提供无认证 SOCKS，其他本机程序也可能访问；仅适用于可信单用户测试环境。IP 检查只验证 B 的一次请求；代理不可用时预检/探测应失败封闭，需用正常与不可用对照确认没有直连回退，不能仅凭 `check` 通过或出口 IP 相同判定所有连接都经过 B。
- A 的 TUN、Fake-IP 或系统代理可能与驱动拦截、域名解析和网卡选择冲突；不要仅凭出口 IP 判定所有连接都经过 B。
- MSIX 激活、系统代理代发和已有后台实例需要单独测试。仅支持可直接启动的 Desktop 安装；不覆盖独立安装的 Claude Code、沙箱、第二个 TUN 或全局 Node 规则。
- 测试进程的 TCP/UDP 回显、显式 SOCKS 出口和应用真实流量是不同的验证项目。单独通过其中一项不能证明其余项目有效。
