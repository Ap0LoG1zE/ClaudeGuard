# ClaudeGuard 0.1.19

Windows 托盘网络出口守护 + 上传文件元数据清理器。

## 功能

- 0.1.19：首轮出口检测用显式 `checking` 状态，`failClosedOnStart=false` 不再被 pending 强制阻断；确认异常后每 250ms 巡检新启动的目标并暂停。清理规则时跳过不存在的规则，避免部分添加后清理永远失败。`start_stack.ps1` 按 `requireSystemProxy`/`requireTun` 决定是否要求对应 Clash 设置。`blockOnUnverifiedEgress` 默认改为 true（显式 false 的旧配置保持 false）。
- 本地检查每 1.5 秒一次（代理端口、TUN 网卡、系统时区、全局 IPv6），不等待网络探测；远程出口在后台每 30 秒检查一次并缓存上次结果。
- 出口验证超时/无结果默认按 fail-closed 阻断（`blockOnUnverifiedEgress` 默认 true）；设为 false 时只记 warning。Guard 启动后第一次出口结果出来前是 `checking` 状态，按 `failClosedOnStart` 决定是否先加防火墙阻断；这个阶段不暂停进程。
- 异常时添加临时 Windows 防火墙出站阻断规则，并反复暂停受保护的 Edge、Node、Claude 程序（挂起线程，不结束进程；Windows 防火墙不拦 loopback，单靠规则会被本地代理绕过）。规则写入或清理失败会重试并保持阻断状态；恢复后移除规则并恢复这些程序。
- 自动发现 Claude：常见安装目录、商店/MSIX（注册表）、卸载注册表项、App Paths 和运行中的 Claude 进程；发现安装目录时把其中的 exe 纳入临时阻断、进程终止与常驻直连封锁。
- 使用 **B 方案**图标：Claude 星形 + 白底（DSH 的 `#FBFBFB`）+ 细深色边；星形/边框取 DSH `icon.png` 的主色 `#2D3139` = RGB 45,49,57。`assets\claude-white.ico` 是 exe/托盘用的图标；橙色原版 `assets\claude.ico` 与黑底版 `assets\claude-black.ico` 留着。托盘仍用绿/红/灰小圆点标示状态。
- 0.1.12 修图标几何：0.1.9–0.1.11 的 B 图标底用了 DSH 的 alpha（bbox 7..249，四周缩了 7px），不是 Claude 原logo 的满幅轮廓；现在底色/圆角/尺寸/位置直接取 Claude `Square44x44Logo.targetsize-256.png` 的 alpha（bbox 0..256），星形仍用原 Claude 星形的位置/大小，只把橙色换成 `#FBFBFB` 白底并加细 `#2D3139` 边。
- 0.1.12 去掉自动打开 Claude：启动链只准备 Clash/TUN + ClaudeGuard，环境 healthy 后由 Guard 托盘气泡提示“环境正常，可以打开 Claude Desktop”，不会自动启动或前置 Claude。已删除 Startup 的 `ClaudeGuard.lnk`，不再随 Windows 开机自启动；只保留桌面 `ClaudeGuard.lnk` 手动入口。
- 0.1.13 托盘图标改用 Claude 自带的透明底 `Tray-Win32-Dark.ico`（深色任务栏=白星）/ `Tray-Win32.ico`（浅色任务栏=黑星）图标，只保留中心星形，不再带 B 方案的白色底和边；EXE/桌面快捷方式仍是 B 图标。状态点绘制逻辑和位置保持原样。
- 0.1.14：去掉托盘“环境正常”气泡里的冗余解释，只保留“环境检查通过，现在可以打开 Claude Desktop。”；用户可见文案不写版本更新说明，规则归档在独立 skill `user-usage-habits`（用户使用习惯）。
- 0.1.8：`status.json` 的 `fingerprint` 静态复刻 [LinXiaoTao/FuckClaude](https://github.com/LinXiaoTao/FuckClaude) 的 CN 权重十项（时区、时区偏移、浏览器语言、Intl locale、中文字体、国产厂商字体、WebRTC 设置、国产浏览器、设备厂牌、Emoji）。**只报告，不参与阻断**；不启动浏览器：语言/Intl 取 Edge 策略/Local State，WebRTC 取 Edge Preferences，字体取 Windows 字体注册表 + InstalledFontCollection。它是对网页检测的静态近似，不是网页实测，WebRTC 也没做实时 ICE/STUN。权重/字体表来自 MIT-FC 1.0 的 FuckClaude，许可在 `THIRD_PARTY_NOTICES-FuckClaude.txt`。
- 0.1.10：常驻直连封锁（`lockClaudeDirect=true`）。管理员启动时为 Claude 安装目录里的全部 exe（含 `cowork-svc.exe`、`claude-ssh-*.exe`、`chrome-native-host.exe`、`github-mcp-server.exe` 等，不含 Edge/Node）添加 `ClaudeGuard-Lock-*` 出站 Block 规则，每 10 秒复查安装目录并在 Claude 更新后重建规则。它与临时 `ClaudeGuard-Block-*` 不同：健康后不会删、退出 Guard 后也保留；Windows Firewall 不拦 loopback，所以 Claude 仍可访问 `127.0.0.1:7897`，非代理直连被挡住。成功/失败反映在 `status.json` 的 `direct_lock` 与日志。设 `lockClaudeDirect=false` 并重启管理员 Guard 可移除；也可运行 `ClaudeGuard.exe --unlock-direct-lock --config runtime\config.json`。
- 0.1.11 修复严重 bug：COM `HNetCfg.FwRule.Direction` 之前设为 1，实际是 **Inbound**；改成 2（Outbound）后 `ClaudeGuard-Block-*` / `ClaudeGuard-Lock-*` 才真正阻止出站。旧版本的 block 规则不能当作已生效。
- 0.1.15：出口探测移到后台线程，本地检查不再被网络超时阻塞；阻断/清理结果与实际规则状态一致，失败会重试而不是误报已恢复；退出后 `status.json` 写入 `stopped`。清理器修复 stdout/stderr 死锁与超时、缺失 Python 配置时刷日志；系统代理改为按主机和端口精确匹配；托盘限制单实例。`--start-stack` 改为直接以管理员启动 `ClaudeGuard.exe --tray --config ...`，首次运行自动生成 `runtime\config.json`；构建脚本自动用当前用户的代码签名证书签名。
- 0.1.16：指纹字体检测改为按字体族名精确匹配，不再因子串命中误报；引擎降低规则重试时的重复写入和日志；出口探测线程启动失败记为探测错误；`--check-once` 自动创建输出目录并捕获异常，`--unblock` 失败返回非零。新增 `tests\test_guard_backend.ps1`，覆盖代理匹配、规则名、字体匹配、配置默认值和运行目录覆盖。
- 0.1.17：Claude 安装位置增加卸载注册表、App Paths 和运行中进程发现；`start_stack.ps1` 不再硬编码 7897/Meta 作为回退值，缺字段直接报错，系统代理校验改为 host+port 精确匹配，Clash Verge 配置路径与进程按实际安装位置查找。
- 0.1.18：清理器支持整个文件夹（`scrub` 的 `inputs` 可含目录、`inbox` 递归子目录，目录结构保留到 cleaned/originals/quarantine）；托盘增加“清理文件夹后用于上传...”。格式识别改为按内容签名：未知普通文件原样通过，不支持的媒体默认隔离，`allowUnsupportedPassThrough=true`（命令行 `--allow-unclean`）才允许原样传递。按可安全移除字段清理：JPEG/PNG/GIF/WebP 只删元数据段/块且不重编码、保留 ICC/动画/方向；OOXML/ODF 只清文档属性；PDF 只清地区/时区日期字段并保留语言字体正文；MP3/FLAC/WAV 只删地区/日期标签；MP4 只把可识别元数据盒改为 `free`；TIFF 结构感知清理 GPS/EXIF 时区/XMP 地区字段。引擎日志节流：清理失败 10 秒重试，规则写入失败 30 秒重试，loop 异常 60 秒记一次。`runtime\logs\*.log` 最多保留 5 个文件，Guard 启动时多于 5 个就按修改时间删除最老的文件。启动后 `egress_check_pending` 只写阻断规则，不立即暂停受保护程序；15 秒仍无出口结果才按异常处理。异常时不再杀进程：挂起受保护程序的全部线程停止流量，恢复 healthy 后自动恢复运行（窗口/内存状态保留）。
- 管理员模式下可在发现时区漂移时自动恢复。
- 清理上传文件的容器元数据：图片、PDF、Office、音频、视频；支持整个文件夹递归处理并保留目录结构。只删已识别的可安全移除字段，不重编码像素、不改正文/字体/语言；未知普通文件原样通过，不支持的照片/音视频默认隔离。

## 运行

需要 Windows 10/11、.NET Framework 4.x。清理器另需 Python 3.10+ 和 `pip install -r requirements.txt`。

```powershell
Copy-Item config.example.json runtime\config.json   # 按需修改端口、TUN 网卡、地区、时区和 Python 路径
.\bin\ClaudeGuard.exe --tray --config .\runtime\config.json   # 管理员
.\bin\ClaudeGuard.exe --check-once --out .\check.json
.\bin\ClaudeGuard.exe --unblock --config .\runtime\config.json
```

`--service` 为实验模式。托盘右键可清理文件、打开 cleaned/inbox/quarantine 目录或“退出 ClaudeGuard（保留直连封锁）”。
配置项见 `config.example.json`；`pythonExe` 与 `sanitizerScript` 使用绝对路径。

`egressCheckIntervalMs` 是远程出口检测间隔（默认 30000）。主端点 `egressEndpoints` 失败时才尝试 `fallbackEgressEndpoints`；其余检查仍按 `pollIntervalMs` 进行。

缺证据处理：`blockOnUnverifiedEgress=true`（新默认）时 `proxy_egress_unverified` / `direct_app_egress_unverified_via_tun` 记为阻断原因；设为 false 时只记 warning。

**`ClaudeGuard.exe --start-stack`** 是完整启动链入口（快捷方式直接指向 exe，不再指向 powershell.exe）：它启动 `scripts\start_stack.ps1` → 首次运行从 `config.example.json` 生成 `runtime\config.json` → 自动检测 Clash Verge（不硬编码路径；检测不到会弹出文件选择框，并把用户选的路径记到 `runtime\clash-verge.path`）→ 确保 `verge.yaml` 的静默启动（启动即轻量模式）/系统代理/TUN 为 on → 等本机端口、系统代理、TUN 全部就绪 → 以管理员直接启动 `ClaudeGuard.exe --tray --config ...` 并等 `status.json` 的 `healthy=true`。**它不再启动 Claude Desktop**；健康后由 ClaudeGuard 托盘弹出“环境正常，可以打开 Claude Desktop”的气泡。只保留桌面 `ClaudeGuard.lnk`（UAC 仍会提示一次）；Startup 自启动项已删除；`Claude.lnk` 仍直接启动 Claude Desktop。

## 换电脑时

`config.example.json` 里的 `7897`、`Meta`、`US`、`Oregon`、`Pacific Standard Time` 是示例值（Clash Verge 默认端口 / 常见 TUN 网卡 / 本机目标地区），不是所有电脑通用的规则：

- `localProxyHost` / `localProxyPort`：按实际本地代理地址和端口改；`start_stack.ps1` 缺少有效 `localProxyPort` 会直接报错。
- `tunAdapterName` / `requireTun`：按实际 TUN 网卡名改；不要求 TUN 时设 `requireTun=false`。
- `allowedCountries` / `allowedRegions`：允许的出口国家/地区。
- `expectedTimeZoneId` / `expectedTimeZoneCheck` / `autoFixTimeZone`：`autoFixTimeZone=true` 会用 `tzutil` 修改系统时区，不需要就设 false。
- `blockEdge` / `blockNodeRuntime` / `lockClaudeDirect` / `failClosedOnStart`：会暂停受保护程序或写防火墙规则的开关，换电脑前先确认。
- `pythonExe` / `sanitizerScript`：留空或路径不存在时清理器收件箱会禁用，Guard 本身仍运行。
- `allowUnsupportedPassThrough`：默认 false；设为 true 才允许无法安全清理的媒体/malformed 文件原样传递（元数据可能保留）。

`--start-stack` 的自动准备只适配 Clash Verge；用其他代理客户端时直接以管理员运行 `ClaudeGuard.exe --tray --config <config.json>` 即可。`build.ps1` 的签名只查找本机 `CurrentUser\My` 中 `CN=Ap0LoG1zE` 的私钥，别的电脑没有就输出未签名 exe。

## 元数据清理器

```powershell
python src\sanitize_uploads.py scrub --manifest inputs.json --output-dir cleaned --json-out report.json
python src\sanitize_uploads.py inbox --inbox inbox --originals originals --cleaned cleaned --quarantine quarantine --json-out report.json
```

拖入 `runtime\uploads\inbox` 会自动处理（可拖入文件夹）；`originals` 保留原文件，`cleaned` 是唯一应上传的副本，`quarantine` 是未能清理的文件；三者都保留相对目录结构。`scrub` 的 `inputs` 同样可以是目录，输出在 `--output-dir` 下保留文件夹名与相对路径。

按内容识别格式。自动清理：JPEG/PNG/GIF/WebP、OOXML（docx/xlsx/pptx 等）、ODF（odt/ods/odp/odg）、PDF、TIFF、MP3/FLAC/WAV、MP4/MOV/M4A。未知普通文件（文本/代码/压缩包/旧版 Office/BMP/ICO 等）按原样通过；不支持的照片/音视频（RAW/PSD/MKV/WebM/AVI/Ogg 等）或结构异常的受支持文件默认进入隔离区。设 `allowUnsupportedPassThrough=true` 后这类文件才会按原样传递并报告 `unclean` 数量。

清理范围：只删已确认可独立移除的字段（JPEG/PNG/GIF/WebP 的元数据段/块、OOXML/ODF 文档属性、PDF Info/XMP 中的地区与时区日期、音频地区/日期标签、视频可选元数据盒、TIFF GPS/EXIF 时区/XMP 地区字段）；正文、编码、文档语言、字幕/音轨语言、字体、颜色、ICC、方向、GIF 帧/循环、时间轴与媒体采样保持不变。

字段规则参考 Claude-Cage 的 transfermeta（MIT），许可见 `THIRD_PARTY_NOTICES-ClaudeCage.txt`。这是 Guard 自己的 Python 实现，不调用 Cage 程序、服务或接口。

## 构建

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
python tests\test_sanitizer.py
powershell -ExecutionPolicy Bypass -File tests\test_guard_backend.ps1
```

0.1.19 的 `ClaudeGuard.exe` 用本地自签名证书（`CN=Ap0LoG1zE`）签名，公钥在 `signing\Ap0LoG1zE-CodeSigning.cer`。自签名只证明“同一把本机私钥签的”，不是可信发行身份；其他电脑默认不信任，SmartScreen 仍可能提示（微软文档：自签名与未签名的 SmartScreen 行为相同）。Claude 星形图标是 Anthropic 的标识，仅用于本机识别，本项目与 Anthropic 无关联。

## 注意

- 这是用户态看门狗（轮询约 1.5 秒），不是内核级 kill switch，也不做 DLP；开机瞬间或 TLS 外发仍存在时间窗。
- 清理器只删已识别的可安全移除元数据，不改正文内容，也不防提示词注入。上传前仍应人工检查。
- `scripts\system_hardening.ps1` 是本机一次性脚本，会改动系统时区、IPv6 绑定等设置，不要直接拿到别人的电脑上运行。
- 本工具不能改变服务条款下的可用地区。使用风险自负，许可证见 `LICENSE`。
