# ClaudeGuard

> **Windows 实验功能**　[透明代理配置与测试](docs/WINDOWS_TRANSPARENT.md) · [配置示例](docs/transparent.example.json)
>
> 双击 `bin\ClaudeGuard.exe`，后台防护会持续到退出托盘。环境与代理检查通过后，Windows 会通知你可以启动 Claude Desktop。托盘可直接启动 Claude，也可以用带本机代理参数的原版快捷方式手动打开。关闭 Claude 后代理继续运行。请在 `%LOCALAPPDATA%\ClaudeGuard\Transparent\settings.json` 中配置专用代理。下文的 `--tray` 和 `--start-stack` 属于旧版 TUN 模式。

> [Codex 和 Claude Code 可选防护](docs/WINDOWS_TRANSPARENT.md#可选的-codex-和-claude-code-防护) 在受支持的 Windows 安装上默认自动识别。首次启动新版前请保存工作、退出目标应用。Guard 会补齐常驻出站封锁，可能出现 Windows 管理员授权提示。

> **便携安装** 在 EXE 旁放置空文件 `ClaudeGuard.portable`。此时代理配置改用同目录下的 `runtime\settings.json`，环境配置、日志和上传目录也位于 `runtime`。详见[便携目录说明](docs/WINDOWS_TRANSPARENT.md#便携目录)。

> **Ubuntu 用户** 请查看 [Ubuntu 安装、专属节点与防护范围](ubuntu/README.md)。下文是 Windows 版说明。

**Windows 上的 Claude 出口守护 + 上传前文件清理工具。**

它盯着本机代理、TUN、系统代理、时区和出口 IP；环境不对时暂停受保护的 Edge / Node / Claude 进程，恢复后再放行。另带一个清理图片、文档和媒体元数据的小工具。

[下载最新版](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/latest) · [更新日志](CHANGELOG.md) · [配置示例](config.example.json) · [故障排查](docs/TROUBLESHOOTING.md) · [环境配置 Skill](skills/claude-local-env/SKILL.md)

## 能做什么

- **出口守护**：每 1.5 秒检查本地代理端口、TUN、系统代理、系统时区和全局 IPv6；出口 IP 在后台每 30 秒核对一次。
- **异常时暂停程序**：出口不合规、本地检查失败或验证超时时，添加临时防火墙规则并暂停 Edge、Node 和 Claude 相关进程；恢复后自动继续运行，不丢窗口状态。
- **Claude 常驻直连锁**：为 Claude 安装目录里的全部 exe 建立出站 Block，让 Claude 只能走本地代理，避免直连泄漏。默认常驻，退出 Guard 也保留。
- **Claude 自动发现**：支持安装目录、Microsoft Store / MSIX、卸载注册表、App Paths 和正在运行的 Claude 进程。
- **上传前清理**：托盘里可选文件或整个文件夹，只把清理后的副本放进 `cleaned`；支持图片、PDF、Office、音频和视频，并保留目录结构。
- **本地一键启动链**：`--start-stack` 会找到 Clash Verge、等代理/TUN 就绪，再启动 Guard。环境正常后托盘会提示你可以打开 Claude。

## 快速开始

需要 Windows 10/11 和 .NET Framework 4.x。**自动启动链目前只适配 Clash Verge**，其他代理客户端用下面的“手动启动”。

1. 从 [Releases](https://github.com/Ap0LoG1zE/ClaudeGuard/releases/latest) 下载 release zip，解压到任意本地目录（不要只拿单个 exe，启动链需要同包的 `scripts/`）。
2. 如果第一次启动，`--start-stack` 会从 `config.example.json` 生成 `runtime\config.json`。按自己的代理修改配置（见下一节）。
3. 运行（一开始就会请求管理员权限）：

   ```powershell
   .\bin\ClaudeGuard.exe --start-stack
   ```

   首次会请求管理员权限（UAC）。等到托盘气泡提示环境正常，再自己打开 Claude Desktop。

   旧版 TUN 守护的桌面快捷方式通过系统自带的 Windows PowerShell 调用 `scripts\start_stack.ps1`，可以避开从资源管理器直接启动 exe 时反复出现的“打开文件 - 安全警告”。该快捷方式不会把 Desktop 纳入托管，也不会启动透明代理或监控；透明代理由无参数启动的托盘流程自动开始。如果直接从资源管理器双击 `bin\ClaudeGuard.exe`，这个系统提示仍可能出现；它来自本机自签名证书没有 SmartScreen 信誉，不是证书过期，点“运行”即可。

不用 Clash Verge 的，直接手动启动（需要管理员）：

```powershell
.\bin\ClaudeGuard.exe --tray --config .\runtime\config.json
```

**不会自动打开 Claude，也不会开机自启。** 退出：托盘右键 →“退出 ClaudeGuard（保留直连封锁）”。

出问题先看 `runtime\logs\guard-YYYYMMDD.log` 和 `stack-YYYYMMDD.log`（托盘右键“打开运行日志”）；常见状态、reasons 和修复方法见 [故障排查](docs/TROUBLESHOOTING.md)。给 AI agent 的环境配置步骤见 [claude-local-env](skills/claude-local-env/SKILL.md)。

## 配置

编辑 `runtime\config.json`（没有就先把 `config.example.json` 复制过去）。最常改的几项：

| 字段 | 作用 |
|---|---|
| `localProxyHost` / `localProxyPort` | 本地代理地址和端口；按实际客户端填写 |
| `tunAdapterName` / `requireTun` | TUN 网卡名，以及是否要求 TUN 必须在线 |
| `requireSystemProxy` | 是否要求 Windows 系统代理指向本地代理 |
| `allowedCountries` / `allowedRegions` | 允许的出口国家/地区；**填你自己的代理出口** |
| `expectedTimeZoneId` / `expectedTimeZoneCheck` | 期望的 Windows 时区；`autoFixTimeZone` 开启时 Guard 会自动改回它 |
| `blockOnUnverifiedEgress` | 出口验证失败/超时时是否阻断，默认 `true` |
| `failClosedOnStart` | 首次出口结果出来前是否先加防火墙阻断，默认 `true` |
| `lockClaudeDirect` | 常驻 Claude 直连封锁，默认 `true` |
| `blockEdge` / `blockNodeRuntime` | 异常时是否同时暂停 Edge / Node |
| `pythonExe` / `sanitizerScript` | 元数据清理器的 Python 与脚本路径；留空则停用清理器 |
| `allowUnsupportedPassThrough` | 是否允许无法安全清理的媒体原样传递，默认 `false` |
| `egressCheckIntervalMs` / `pollIntervalMs` | 远程出口检查间隔（默认 30 秒）/ 本地巡检间隔（默认 1.5 秒） |

`config.example.json` 里的 `7897`、`Meta`、`US`、`Oregon` 只是示例，不代表任何电脑都应使用这些值。

这些值要按同一个代理出口地区来填：`allowedCountries` / `allowedRegions` 是代理出口所在国家/地区，`expectedTimeZoneId` 是该地区对应的 Windows 时区，浏览器语言 / Intl locale 和日期时间格式也要跟这个地区一致（例如美西：`Pacific Standard Time` + `en-US`）。Guard 是分别检查出口地区和时区的，**不会从出口 IP 自动推导时区**，两边要自己填一致。时钟保持正常的 NTP 校时即可；这里说的是时区和本地时间显示与出口地区一致，不是把钟拨成和服务器一样。

常用命令：

```powershell
.\bin\ClaudeGuard.exe --check-once --out .\check.json        # 只读诊断，不改系统设置
.\bin\ClaudeGuard.exe --unblock --config .\runtime\config.json # 清除当前临时阻断规则
.\bin\ClaudeGuard.exe --unlock-direct-lock --config .\runtime\config.json # 解除常驻 Claude 直连锁
```

`--service` 是实验模式。`status.json` 的 `state`、`healthy`、`reasons`、`warnings`、`direct_lock` 可以看实时状态；`state=checking` 表示首次出口验证还没完成。

## 防护边界

- 这是**用户态看门狗**，不是内核级 kill switch。阻断已确认异常后每 250ms 巡检一次并暂停新启动的受保护进程，仍可能存在短暂时间窗。
- 本地防火墙不拦 loopback，所以临时阻断会同时暂停受保护进程；常驻锁特意保留本地代理的 loopback 访问。
- 出口探测默认 fail-closed；改成 `blockOnUnverifiedEgress=false` 后，验证超时只记 warning。
- Fingerprint 面板是对 FuckClaude CN 权重表的静态复刻，只报告，不参与阻断，也不是网页实测。
- 不防提示词注入，不做 DLP；不能改变服务条款里的地区限制，也不能保证账号不被封。
- 元数据清理只改已识别的可安全移除字段，不改正文，不防恶意文件；上传前仍请确认内容。

## 上传前清理元数据

托盘菜单可以直接选**文件**或**文件夹**，也可以在 `runtime\uploads` 里操作：

- `inbox`：拖入文件/文件夹，后台自动处理；
- `cleaned`：清理后的副本，上传只用这里的文件；
- `originals`：inbox 的原件；
- `quarantine`：无法安全清理的文件；
- `reports`：JSON 报告。

三者都保留相对目录结构。命令行也可以：

```powershell
python src\sanitize_uploads.py scrub --manifest inputs.json --output-dir cleaned --json-out report.json
python src\sanitize_uploads.py inbox --inbox inbox --originals originals --cleaned cleaned --quarantine quarantine --json-out report.json
```

清理器按文件内容识别格式：图片（JPEG/PNG/GIF/WebP）、OOXML/ODF、PDF、TIFF、MP3/FLAC/WAV、MP4/MOV/M4A 会按格式规则清理；未知普通文件原样通过；不支持的媒体默认进隔离区。需要 Python 3.10+，依赖见 `requirements.txt`；不配置 Python 时 Guard 守护功能仍可用。

## 构建与测试

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
python tests\test_sanitizer.py
powershell -ExecutionPolicy Bypass -File tests\test_guard_backend.ps1
```

`scripts\build.ps1` 自动查找当前用户证书 `CN=Ap0LoG1zE` 并签名；没有该私钥时会输出未签名 exe。发布包使用本机自签名证书，其他电脑默认不信任，SmartScreen 可能提示，这与未签名程序的提示行为相同。`scripts\system_hardening.ps1` 会修改时区和 IPv6，只适合本机按需运行，不要直接拿去别人电脑跑。

## 许可与致谢

- 本项目见 [LICENSE](LICENSE)。
- 指纹权重/字体表来自 [LinXiaoTao/FuckClaude](https://github.com/LinXiaoTao/FuckClaude)，许可见 `THIRD_PARTY_NOTICES-FuckClaude.txt`。
- 元数据字段规则参考 [Lee-xeo/Claude-Cage](https://github.com/Lee-xeo/Claude-Cage) 的 `transfermeta`，许可见 `THIRD_PARTY_NOTICES-ClaudeCage.txt`。本项目的实现是独立的 Python 代码，不调用 Cage。
- Claude / Claude Desktop 是 Anthropic 的标识，仅用于识别本机应用；本项目与 Anthropic 无关联。

完整版本历史见 [CHANGELOG.md](CHANGELOG.md) 和各版本 [GitHub Release](https://github.com/Ap0LoG1zE/ClaudeGuard/releases)。
