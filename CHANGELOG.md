# 更新日志

> 0.1.10 / 0.1.11 是 0.1.12 之前的中间构建（0.1.10 的防火墙方向有 bug，0.1.11 修正），未单独发布；其余版本对应 GitHub Releases。

## 0.3.0

- 提供 Windows x64 中文在线安装包，支持自选目录，按需安装专用代理及系统依赖。Guard 与安装包不再自签名。
- 清理器附带独立运行环境。升级保留配置，首次为新装的专用服务初始化规则。
- 同步桌面应用版本、专用代理策略和常驻防火墙封锁，新增只读审计脚本。
- 自动识别 Codex 和 Claude Code。启动 Guard 不会自动打开客户端。
- 重写安装、配置和故障验证说明。

## 0.2.2

- 托盘状态圆点改为透明镂空隔断 + 渐变高光的 10px 圆点，去掉原来的白描边；绿/红/灰三态共用。

## 0.2.1

- 启动链改回由系统自带的 Windows PowerShell 启动 `scripts\start_stack.ps1`，脚本内再以管理员身份重新运行自己。避免 0.1.20 的自提权流程对同一 exe 连续弹两次“打开文件 - 安全警告”。
- `start_stack.ps1` 在管理员 PowerShell 中直接用 CreateProcess 启动 Guard，不再经过 ShellExecute。
- 桌面快捷方式改为通过 `powershell.exe` 调用 `scripts\start_stack.ps1`，避免从资源管理器直接启动刚编译的 exe 时触发系统的“打开文件 - 安全警告”。（这是本机自签名证书没有 SmartScreen 信誉导致的系统提示，不是证书过期。）

## 0.2.0

- 新增 `docs/TROUBLESHOOTING.md`：状态说明、常见 reasons、Clash 重复启动、DNS/时区回弹、清理器、直连锁与日志位置。
- README 保持简短，加入故障排查、日志和 skill 的入口。
- 仓库加入 `skills/claude-local-env/` 环境配置 skill（含 `references/commands.md`）；这是给其他 AI agent 按步骤配置 Windows / Clash / ClaudeGuard 用的。

## 0.1.20

- `--start-stack` 在非管理员启动时先以管理员身份重启自身；整个启动链以管理员权限运行，避免低完整性目录里的守护进程看不到已运行的 Clash、或写不了 Clash 配置/低权限重启问题。
- 升级版启动链先看端口/系统代理/TUN 是否已经就绪；已就绪就视为 Clash 正在运行，不再尝试启动第二个实例（修复“Clash 已经在运行却弹启动失败”的问题）。
- 启动链已是管理员时直接启动 ClaudeGuard，不再重复请求 UAC。

## 0.1.19

- 首次出口验证改为显式 `egress_pending` / `checking` 状态；`failClosedOnStart=false` 会真正等待首次结果。
- 确认异常后每 250ms 巡检并暂停新启动的目标进程，缩小阻断期间的新进程窗口。
- 删除临时规则时跳过不存在的规则，修复部分创建失败后清理一直失败的问题。
- `start_stack.ps1` 按 `requireSystemProxy` / `requireTun` 决定是否要求和启用 Clash 对应设置。
- `blockOnUnverifiedEgress` 默认改为 `true`；已有配置显式设为 `false` 的继续生效。
- 托盘在首轮验证时显示“正在验证出口”。
- 新增 pending / failClosed 状态测试，后端测试 33 项、清理器测试 15 项。

## 0.1.18

- 元数据清理器支持整个文件夹：`scrub` 的 `inputs` 可以包含目录，`inbox` 递归子目录并保留结构。
- 格式按内容签名识别；未知普通文件原样通过，不支持的媒体默认隔离。
- 按字段清理：图片只移除识别到的元数据段/块，OOXML/ODF 清文档属性，PDF 清地区/时区日期字段，音视频清已识别的标签或元数据盒；不重编码媒体。
- 异常时改为暂停受保护进程（恢复后继续），不再终止进程。
- 日志每 10 秒重试清理失败、30 秒重试规则写入，最多保留 5 个日志文件。

## 0.1.17

- Claude 发现增加卸载注册表、App Paths 和运行中进程。
- `start_stack.ps1` 去掉硬编码端口/TUN 回退值；系统代理校验改为 host + port；Clash 路径和进程按实际安装查找。

## 0.1.16

- 字体指纹改为按字体族精确匹配，避免子串误报。
- 出口探测线程启动失败按探测错误处理；规则重试和日志节流。
- `--check-once` 自动创建输出目录并捕获异常；`--unblock` 失败返回非零。
- 新增 `tests\test_guard_backend.ps1`。

## 0.1.15

- 出口探测移到后台线程，本地检查不再等待网络超时。
- 阻断/清理结果记录实际规则状态；失败重试，不再误报恢复；退出时写 `stopped`。
- 修复清理器 stdout/stderr 死锁与超时；未配置 Python 时禁用 inbox；系统代理按主机和端口匹配；托盘单实例。
- `--start-stack` 直接以管理员启动 `ClaudeGuard.exe --tray --config`，首次运行自动生成 `runtime\config.json`；构建脚本自动签名。

## 0.1.14

- 用户可见的状态气泡只保留当前提示，不写版本更新说明。

## 0.1.13

- 托盘使用 Claude 自带的透明底星形图标；EXE / 桌面快捷方式保留 B 图标，状态点不动。

## 0.1.12

- 图标改用 Claude 原始轮廓（满幅 256），修正与 DSH 底图尺寸不一致的问题。
- 启动链不再自动打开 Claude；健康后由托盘提示用户自行打开；移除 Startup 自启动。

## 0.1.11

- 修复防火墙 COM 方向：`Direction=1` 是 Inbound，改为 `2`（Outbound），临时规则与直连锁才真正生效。

## 0.1.10

- 增加 Claude 常驻直连封锁 `ClaudeGuard-Lock-*`：只允许 Claude 访问本地代理，健康或退出后仍保留。

## 0.1.9

- EXE 图标采用 B 方案：白底 #FBFBFB + Claude 星形 + 细深色边 #2D3139。

## 0.1.8

- `status.json` 增加静态 FuckClaude CN 权重指纹报告（不启动浏览器，只报告，不参与阻断）。

## 0.1.7

- `--start-stack` 入口；桌面快捷方式直接指向 exe，不再指向 powershell。

## 0.1.6

- 图标采用 DSH 深色底版本。

## 0.1.5

- 加入 Claude 图标与 `scripts/start_stack.ps1` 启动链。

## 0.1.4

- EXE 使用本机自签名证书签名。

## 0.1.3

- 自动发现 MSIX / Store 版 Claude Desktop。

## 0.1.2

- 未验证出口默认只告警（可用配置改回阻断）；状态文件原子写入。

## 0.1.1

- 远程出口检查每 30 秒缓存一次。

## 0.1.0

- 初始版本：本地/出口检查、防火墙阻断、元数据清理器。
