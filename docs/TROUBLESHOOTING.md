# Windows 故障排查

先从托盘打开「运行日志」。安装版默认写入 `runtime\logs\guard-YYYYMMDD.log`。分享前请遮盖 IP、个人路径和凭据，不要上传完整的 runtime 目录。

## 启动和配置

- **旧快捷方式无响应**　删除指向 `start_stack.ps1` 或带 `--start-stack`、`--tray` 等旧参数 的旧快捷方式。用普通用户双击安装目录中的 `ClaudeGuard.exe`。客户端快捷方式分别使用 `--launch claude` 和 `--launch codex`。
- **配置未通过**　核对 `runtime\settings.json` 中的网卡配置、节点、端口和预期出口 IPv4，以及 `runtime\config.json` 中的环境要求。专用代理不要求启动 Clash Verge、TUN 或系统代理。详见 [配置说明](../README.md#首次配置)。
- **更新后路径失效**　确认已为当前用户安装客户端，重新打开 Guard，按需授权同步程序路径与防火墙。等待防护就绪后再打开客户端。
- **Codex 程序包身份错误**　检查 Windows 的应用执行别名和 Codex 安装。旧进程收到切换通知后请先保存工作，再完全退出，等待 Guard 重开。

## 防护与恢复

- **桌面检查成功，Agent 内检查失败**　先从资源管理器启动新版 Guard 并完成专用服务规则同步。检查 ProxiFyre 的 `excludes` 只有专用 Mihomo 的完整路径，`includeChildren` 仍为 true。不要把终端、Agent 或所有同名程序加入排除列表。

- **防护未就绪**　检查专用 ProxiFyre 服务、网卡配置和本机端口占用。不要用其他代理替代专用监听端口，也不要通过关闭防火墙排障。
- **应用已暂停**　防火墙监测失败时，Guard 会尝试暂停受保护的进程。保持 Guard 运行，或重新启动 Guard。检查通过后会尝试恢复。可按 [防护测试说明](WINDOWS_TRANSPARENT.md) 核验封锁规则。
- **显示运行中但请求超时**　启动参数和本机端口正常不能证明远端节点可用。检查节点与出口，使用 [连接检查脚本](../scripts/watch-desktop-proxy.ps1) 核对 TCP 对端。
- **退出 Guard 后应用仍无法直连**　专用代理已停止，常驻防火墙规则保留。重新打开 Guard 并等待防护就绪。

## 上传清理

安装版自带清理器和运行环境。检查 `runtime\config.json` 中的 `pythonExe` 和 `sanitizerScript` 是否指向实际文件。源码环境使用 [清理器依赖清单](https://github.com/Ap0LoG1zE/ClaudeGuard/blob/main/src/requirements.txt)。