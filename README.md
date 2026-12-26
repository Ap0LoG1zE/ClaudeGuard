# ClaudeGuard 0.1.3

Windows 托盘网络出口守护 + 上传文件元数据清理器。

## 功能

- 每 1.5 秒检查本地代理端口、TUN 网卡、系统时区和全局 IPv6；远程出口每 30 秒检查一次并缓存上次结果。
- 出口验证超时/无结果只记 warning，不阻断；只有确认出口不在 `allowedCountries`/`allowedRegions` 才阻断（`blockOnUnverifiedEgress` 默认 false）。
- 异常时用 Windows 防火墙阻断 Edge、Node、Claude 相关进程；防火墙失败时终止目标进程。恢复后移除规则。
- 自动发现商店/MSIX 版的 Claude Desktop（`Program Files\WindowsApps\Claude_*\app\Claude.exe`）。
- 管理员模式下可在发现时区漂移时自动恢复。
- 清理上传文件的容器元数据：图片、PDF、Office、音频、视频；不支持的格式进入隔离区，不会原样放行。

## 运行

需要 Windows 10/11、.NET Framework 4.x。清理器另需 Python 3.10+ 和 `pip install -r requirements.txt`。

```powershell
Copy-Item config.example.json runtime\config.json   # 按需修改端口、TUN 网卡、地区、时区和 Python 路径
.\bin\ClaudeGuard.exe --tray --config .\runtime\config.json   # 管理员
.\bin\ClaudeGuard.exe --check-once --out .\check.json
.\bin\ClaudeGuard.exe --unblock --config .\runtime\config.json
```

`--service` 为实验模式。托盘右键可清理文件、打开 cleaned/inbox/quarantine 目录或“解除拦截并退出”。
配置项见 `config.example.json`；`pythonExe` 与 `sanitizerScript` 使用绝对路径。

`egressCheckIntervalMs` 是远程出口检测间隔（默认 30000）。主端点 `egressEndpoints` 失败时才尝试 `fallbackEgressEndpoints`；其余检查仍按 `pollIntervalMs` 进行。

缺证据不拦截：`blockOnUnverifiedEgress=false` 时 `proxy_egress_unverified` / `direct_app_egress_unverified_via_tun` 记为 warning；设为 true 可恢复旧的 fail-closed 行为。

## 元数据清理器

```powershell
python src\sanitize_uploads.py scrub --manifest inputs.json --output-dir cleaned --json-out report.json
python src\sanitize_uploads.py inbox --inbox inbox --originals originals --cleaned cleaned --quarantine quarantine --json-out report.json
```

拖入 `runtime\uploads\inbox` 会自动处理。`originals` 保留原文件，`cleaned` 是唯一应上传的副本，`quarantine` 是未能清理的文件。
支持 JPEG/PNG/WebP/TIFF/BMP、PDF、DOCX/XLSX/PPTX、MP3/FLAC/WAV、MP4/M4V/MOV/M4A。MP4 清理为实验性。

## 构建

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
python tests\test_sanitizer.py
```

0.1.3 的 `ClaudeGuard.exe` **未做代码签名**。文件版本信息中的 CompanyName 为 `Ap0LoG1zE`；这些元数据不是身份验证。首次运行从网络下载的 exe 时，Windows SmartScreen 可能提示“已保护你的电脑”——选“更多信息 → 仍要运行”。这与需要管理员权限的 UAC 提示是两回事。

## 注意

- 这是用户态看门狗（轮询约 1.5 秒），不是内核级 kill switch，也不做 DLP；开机瞬间或 TLS 外发仍存在时间窗。
- 清理器只删容器元数据，不改内容，也不防提示词注入。上传前仍应人工检查。
- `scripts\system_hardening.ps1` 会改动系统时区、IPv6 绑定等设置，先读再运行。
- 本工具不能改变服务条款下的可用地区。使用风险自负，许可证见 `LICENSE`。
