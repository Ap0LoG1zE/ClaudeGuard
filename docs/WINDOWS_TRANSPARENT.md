# ClaudeGuard Windows 透明代理测试说明

仅用于隔离测试机和测试账户。实验功能不提供零泄漏保证，也不能只凭启动成功或出口 IP 相同判定通过。本流程只使用单个 .NET Framework 4.7.2+ 的 `bin\ClaudeGuard.exe`，不需要 Python、pip、venv 或单独下载启动器。

## 托盘窗口（无参数启动）

- 双击 `bin\ClaudeGuard.exe`（无参数）以普通用户启动透明代理托盘并打开配置窗口；关闭窗口只隐藏到托盘并保留当前会话，双击托盘图标、托盘菜单“配置 Desktop 透明代理…”或再次无参数启动可恢复窗口。`--tray` 仍启动旧版 TUN 出口守护托盘，不会打开透明窗口，两种模式不能同时运行；使用透明模式前先退出旧托盘。窗口会尝试填入本机 Claude Desktop 路径，仍需核对后保存。
- “保存配置”“生成规则”“联网检查”和“启动 Desktop”都会先离线校验并保存当前 `settings.json`，仅检查字段和路径格式，不检查安装、服务或网络；不可读或被外部修改的原文件会被拒绝覆盖。“生成规则”在确认 Desktop 存在后生成 `DesktopGate.exe` 和 `app-config.json`。按第 2、4 节安装专用服务，仅复制 `app-config.json` 到专用 ProxiFyre 目录。默认安装路径的规则匹配后，托盘菜单“启动专用 ProxiFyre 服务…”会请求管理员授权。服务处于停止状态时，点击“联网检查”也会先询问是否启动该服务，拒绝后不执行检查。它不会安装驱动、替换服务规则或打开 Desktop。
- 使用 Clash Verge 时，可将 `verge-mihomo.exe` 单独复制为 `%LOCALAPPDATA%\ClaudeGuard\Transparent\Mihomo-B\mihomo.exe`，窗口会尝试自动补全路径。点击“从 Clash 配置导入 SS 节点…”选择本地 YAML，只支持分行格式下的兼容 SS 节点。导入后预期出口 IP 会清空；确认使用专用节点后点击“检测出口 IP”，程序通过独立 Mihomo B 经该节点探测并填入实测值，**核对结果后再点击“保存配置”**，不会自动保存或覆盖。原始订阅不写入程序；保存的节点包含明文凭据，请勿上传。
- 预检只读取当前生效防火墙策略，不增删规则。当前 Desktop 安装目录（含子目录）下的全部 `.exe` 必须已有生效的专用逐路径出站封锁（`ClaudeGuard-Lock-*`，出站阻止、程序路径精确匹配），用于阻止直连回退，**必须保留**。存在生效的全局 `ClaudeGuard-Block-*`、封锁缺失/停用/不完整，或防火墙配置未启用/未使用本地规则时，预检直接失败，不进入独立进程探测或内核检查；不要停用系统防火墙或移除这些逐路径封锁。
- 专用服务运行、Desktop 未运行且没有其他 Guard/DesktopGate 会话时，“联网检查”核对 DesktopGate 与当前程序一致、物理网卡、专用服务版本与规则，再通过 `DesktopGate.exe` 子进程验证 TCP/UDP 探测、B 监听和出口 IP，不打开 Desktop。本说明的验收使用这类独立进程测试，不推荐为测试启动或打开 Desktop。“停止”取消当前操作并清理独立进程；退出托盘时若会话繁忙会先请求停止。
- 窗口和 `check` 的结果不能替代隔离环境验证。使用独立测试进程完成正常与代理不可用对照，确认 TCP/UDP、出口和失败封闭，且没有直连回退；不要用启动真实 Claude Desktop、登录、对话或上传文件作为本任务验收，也不要仅凭 `check` 通过或出口 IP 相同判定所有流量经过 B。
- 限制同第 7 节：仅用于隔离测试机和测试账户，实验功能不提供零泄漏保证；仍受 ProxiFyre 子进程跟踪、DNS/回环/IPv6 分片、已有后台实例及 MSIX/系统代理代发等限制，且不覆盖其他本机代理、外部服务、变更路径或应用更新后的新可执行文件；`settings.json` 含明文凭据，只保留在当前用户受限目录。

## 1. 前提与组成

- Windows 10/11 x64，普通用户可直接启动的 Claude Desktop（`Claude.exe`），独立 Mihomo B（`mihomo.exe`），ProxiFyre 2.13.1 及 Windows Packet Filter 驱动，以及专用且停止中的 `ProxiFyreService`。
- 当前 `desktop` 所在安装目录（含子目录）下的全部 `.exe` 必须已有生效的专用逐路径出站封锁（`ClaudeGuard-Lock-*`），并保留用于防止直连回退；存在生效的全局 `ClaudeGuard-Block-*`、封锁缺失/停用/不完整或防火墙策略不满足要求时，预检会停止。
- 配置文件默认路径：`%LOCALAPPDATA%\ClaudeGuard\Transparent\settings.json`；示例见 `docs/transparent.example.json`。
- `prepare` 会在 `%LOCALAPPDATA%\ClaudeGuard\Transparent` 生成 `DesktopGate.exe` 和 `app-config.json`。`DesktopGate.exe` 是当前 `ClaudeGuard.exe` 的副本；更新 `ClaudeGuard.exe` 后必须重新运行 `prepare`。
- 先保存工作，完全退出 Desktop 和旧版 Guard（`--tray`，包括托盘）。记录 A 的节点、代理端口、TUN 和系统代理状态。若已有其他用途的 `ProxiFyreService`，换用独立测试机，不要覆盖现有配置。

## 2. 安装与配置

1. 按上游说明安装 ProxiFyre 2.13.1 和 Windows Packet Filter 驱动，核对安装包摘要；来源或摘要存疑时停止。保持专用 `ProxiFyreService` 为 Stopped，不要关闭驱动签名检查。
2. 单独保存独立 Mihomo B 的 `mihomo.exe`，不要指向 A 正在使用的内核；核对发布方摘要。
3. 复制示例配置并编辑：

```powershell
$cfgDir = Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent'
New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
$cfg = Join-Path $cfgDir 'settings.json'
if (-not (Test-Path -LiteralPath $cfg)) {
    Copy-Item -LiteralPath '.\docs\transparent.example.json' -Destination $cfg
}
notepad.exe $cfg
```

示例中的地址是文档保留地址，不能联网使用；其中 `192.0.2.10` 会被校验拒绝，不能用在实际配置中，请用“检测出口 IP”实测并核对后的公网 IP 替换为实际值。JSON 路径中的反斜杠要写两次。字段说明：

| 字段 | 填写方式 |
|---|---|
| desktop | Claude Desktop 主程序 `Claude.exe` 的完整 Windows 路径。仅支持可直接运行的 Desktop，不填快捷方式、CLI 或商店应用标识；不能位于 `bin` 目录。 |
| core | 独立保存的 `mihomo.exe` 完整 Windows 路径。 |
| interface | 状态为 Up 的物理网卡 Name，逐字照填；不能带首尾空白、逗号或使用 `.`、`..`。 |
| port | 本机 TCP 和 UDP 独占端口，范围 1024–65535，默认 19981；不能与 A 或其他服务重叠。 |
| expectedExitIP | B 经代理访问出口检测端点时已知的固定公网单播 IP（IPv4 或 IPv6）。 |
| node | 仅一个支持 UDP 的节点。`server` 必须是公网 IPv4；支持 SS（`aes-128-gcm` / `aes-256-gcm` / `2022-blake3-aes-256-gcm`）或 VLESS TCP+TLS（可选 Reality）。不要填写订阅链接。 |

`settings.json` 含明文凭据，只保留在当前用户受限目录。不要提交、上传或发送 `settings.json`、订阅、真实 IP、账户、私钥、原始日志或抓包。只把生成的 `app-config.json` 复制到专用 ProxiFyre 目录，不要复制 `settings.json`。

## 3. 命令行

```text
bin\ClaudeGuard.exe --transparent validate|prepare|check|start [--config <path>] [--out <new-path.txt>]
```

| 动作 | 作用与要求 |
|---|---|
| `validate` | 离线校验配置格式、字段类型、路径格式和节点参数。有效返回 0，无效返回 2。不检查文件是否存在、服务、网卡、端口占用、实际出口，也不写入规则或启动进程。 |
| `prepare` | 校验配置并确认 Desktop 存在，然后生成 `DesktopGate.exe` 和 `app-config.json`。需要普通用户运行；不修改 ProxiFyre 服务。更新 `ClaudeGuard.exe`、修改 Desktop 路径或端口后要重新执行。 |
| `check` | 独立进程预检：核对逐路径出站封锁、全局 `ClaudeGuard-Block-*`、DesktopGate、物理网卡、专用服务和规则，再通过 `DesktopGate.exe` 子进程验证 TCP/UDP 探测、B 监听和出口。需要普通用户、已 `prepare`、专用服务运行、Desktop 未运行；预检不满足即停止，不打开 Desktop。 |
| `start` | 执行启动前检查后管理 Desktop 会话；Desktop 退出或检查失败时结束受管会话。本说明不进行启动测试，不推荐用于本任务。 |

说明：

- `--config` 省略时读取 `%LOCALAPPDATA%\ClaudeGuard\Transparent\settings.json`。
- `--out` 是诊断文本路径，必须是不存在的新文件（已存在会返回 3），内容为无 BOM 的 UTF-8 单行文本。不要命名为 `app-config.json`（该名称被保留，不会写入诊断）。自动化或测试时应显式传入新的 `.txt` 路径；省略 `--out` 会弹出消息框，不适合脚本。
- `--config` 和 `--out` 各最多一次；参数错误返回 2。
- 返回码：`0` 成功；`2` 配置/参数无效或需要普通用户；`3` 无法写入 `--out`。`validate` 的约定为有效 0、无效 2。
- `check` 和 `start` 会产生真实网络和进程操作，只能在隔离测试机上执行。

## 4. 普通用户操作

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

期望返回 0。重复 JSON 键、未知字段、缺失字段、错误路径、私网/保留 IP、非法端口和非法节点参数应返回 2。诊断不得包含密码、UUID 或其他敏感值。

### 生成规则

```powershell
$out = New-Out 'prepare'
$code = Invoke-Transparent 'prepare' $out
if ($code -ne 0) { throw 'prepare 失败' }
Get-Content -LiteralPath $out -Encoding UTF8
Get-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'ClaudeGuard\Transparent\app-config.json') -Encoding UTF8
```

生成的规则应只有一条指向 B 的代理规则，`appNames` 仅包含 Desktop 和 `DesktopGate.exe` 的完整路径，`includeChildren` 为 `true`。`prepare` 每次使用新的 `--out` 文件。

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

确认服务为 Running。不要启用全局 DNS 转发；GUI 只生成到 `%LOCALAPPDATA%\ClaudeGuard\Transparent`，不会改写专用 ProxiFyre 目录中的配置或重启服务，服务配置仍按上述管理员步骤手动复制和重载。

### 预检与独立进程测试

回到普通用户终端，确保 Desktop 未运行、当前安装目录逐路径出站封锁完整且没有生效的全局 `ClaudeGuard-Block-*`：

```powershell
$out = New-Out 'check'
$code = Invoke-Transparent 'check' $out
$code
Get-Content -LiteralPath $out -Encoding UTF8
```

期望返回 0，诊断显示子进程 TCP/UDP 探测和出口检查通过。`check` 不打开 Desktop，结束后关闭 B。本说明只用独立进程测试，不运行 `start`，也不要启动或打开真实 Desktop；预检不满足时返回 2，不会进入子进程探测或内核检查。不要在已有 Desktop/Guard 会话运行时重复执行 `check` 或同时使用其他入口；无参数启动仅用于打开或恢复透明窗口。

## 5. 独立进程与故障对照测试

只使用测试账户和无敏感内容的请求；不要使用真实工作数据，不要向远程发布或上传测试产物。本说明不进行启动 Desktop 的测试，不通过打开真实 Desktop 验收。发现直连、回退到 A 或普通应用受影响时，停止测试并记录步骤。

| 测试 | 操作 | 预期 |
|---|---|---|
| 基线 | 记录 A 的节点、TUN、系统代理；普通浏览器访问常用网站 | 正常访问，后续作对照 |
| 离线回归 | 运行 `tests\test_transparent.ps1`（Windows PowerShell，使用真实 `bin\ClaudeGuard.exe` 和隔离临时目录） | 不读取真实设置、不访问网络；验证有效/无效配置、重复键、路径、IP、端口、SS/VLESS、`prepare` 拒绝写入和敏感值不泄漏 |
| 离线校验 | 运行 `validate` 并检查返回码和输出 | 有效 0、无效 2；输出为无 BOM 的 UTF-8，无敏感值 |
| 预检 | 逐路径封锁完整、服务 Running、Desktop 未运行时运行 `check` | 返回 0；TCP/UDP 与出口两项通过；未打开 Desktop |
| 正常对照 | 独立进程测试经正常代理/节点访问已核实的出口端点 | 探测和出口检查通过；PID 为独立 B，记录结果 |
| 代理不可用对照 | 同一独立进程测试在代理不可用（例如节点不可达或停止已核验 PID 的 B）时探测 | 探测/出口检查失败封闭，不出现直连回退；逐路径出站封锁仍启用，不启动 Desktop |
| B 归属 | B 运行期间另开普通 PowerShell 查看配置端口的 TCP/UDP 监听 | 两个端点均为 `127.0.0.1` 且 PID 相同；任务管理器中该 PID 对应独立 `mihomo.exe` |
| 日常对照 | 打开网页、运行普通 Node 任务，查看 A 的连接列表 | 普通应用仍按 A 的配置运行；B 的节点连接未被 A 再次代理 |
| 进程清理 | `check`/“停止”结束后 | 独立 B 与 DesktopGate 子进程退出，A 保持运行；ProxiFyre 服务留待单独停止 |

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

1. 取消当前独立测试/停止受管会话并在需要时退出 ClaudeGuard 托盘（关闭窗口只隐藏到托盘）；确保没有 Desktop 进程在运行（本流程不启动 Desktop）。关闭 PowerShell 窗口不一定结束图形程序。强制结束 ClaudeGuard 可能丢失未保存工作；代理停止时不要启动 Desktop。
2. 在隔离测试机管理员终端停止专用 `ProxiFyreService` 并确认状态为 Stopped；恢复备份的 `app-config.json`。原本没有该文件时，只移走本次生成的副本。**保留现有逐路径出站封锁（`ClaudeGuard-Lock-*`），不要移除或停用**；如需解除直连封锁，使用独立明确的管理流程，不在本测试范围。驱动保留给其他软件使用；需要卸载时通过系统“已安装的应用”处理。
3. 按需清理 `%LOCALAPPDATA%\ClaudeGuard\Transparent` 中的 `settings.json`、`app-config.json`、`DesktopGate.exe` 和异常断电后可能残留的临时配置。不要按名称批量结束 `mihomo.exe` 或 `node.exe`。
4. 确认普通应用、浏览器和 A 的基线已恢复。Claude Desktop 路径变化或应用更新增删/替换可执行文件后，逐路径封锁可能缺失或不完整，预检会停止；需针对新路径重新建立并核对全部 `.exe` 的出站封锁。更新 `ClaudeGuard.exe` 后，重新运行 `prepare` 生成新的 `DesktopGate.exe` 和 `app-config.json`，再重新复制规则并启动专用服务。

## 7. 限制

- 实验功能，不提供零泄漏保证，也不代替隔离测试机上的独立进程与故障对照验证。
- 逐路径出站封锁只覆盖当前 `desktop` 所在安装目录（含子目录）下的 `.exe`，用于防止这些程序直连回退；不覆盖其他安装路径、其他本机代理、浏览器/普通应用、外部服务、系统代理或 MSIX 代发。Desktop 路径变更或应用更新新增/修改 `.exe` 后，原封锁会缺失或不完整，预检会停止；必须按新路径重新建立并核对封锁，并重新 `prepare`。
- 参阅 ProxiFyre 子进程跟踪限制：ETW 丢事件、短命父进程、服务停机和外部服务代发可能导致直连或进入 A；轮询本身有时间窗口。Windows DNS Client 代发的请求、端口 53、回环和 IPv6 分片等不在保证范围内；未开启全局 DNS 重定向。
- B 在本机回环端口提供无认证 SOCKS，其他本机程序也可能访问；仅适用于可信单用户测试环境。IP 检查只验证 B 的一次请求；代理不可用时预检/探测应失败封闭，需用正常与不可用对照确认没有直连回退，不能仅凭 `check` 通过或出口 IP 相同判定所有连接都经过 B。
- A 的 TUN、Fake-IP 或系统代理可能与驱动拦截、域名解析和物理网卡选择冲突；不要仅凭出口 IP 判定所有连接都经过 B。
- MSIX 激活、系统代理代发和已有后台实例需要单独测试。仅支持可直接启动并留在受管 Job 中的 Desktop 安装；不包含 Claude Code、沙箱、第二个 TUN 或全局 Node 规则。本说明不进行也不建议为验收启动 Desktop。
- `validate` 只检查配置内容和路径格式；`prepare` 才检查 Desktop 是否存在；`check`/`start` 才进行实际网络和进程操作。`DesktopGate.exe` 必须由当前 `ClaudeGuard.exe` 通过 `prepare` 生成，否则探测或启动会失败。
