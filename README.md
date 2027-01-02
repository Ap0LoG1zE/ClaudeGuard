<p align="center">
  <img src="assets/claudeguard.png" width="96" height="96" alt="ClaudeGuard">
</p>

<h1 align="center">ClaudeGuard</h1>

<p align="center">
  <a href="https://github.com/Ap0LoG1zE/ClaudeGuard/releases/tag/v0.4.1"><img alt="Release v0.4.1" src="https://img.shields.io/badge/release-v0.4.1-66ad37"></a>
  <img alt="Windows 10 / 11 x64" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-3375d6">
  <img alt="C# .NET Framework" src="https://img.shields.io/badge/C%23-.NET%20Framework-7353b6">
  <a href="LICENSE"><img alt="GPL-3.0" src="https://img.shields.io/badge/License-GPL--3.0-9854a1"></a>
</p>

<p align="center"><strong>让指定应用走专用代理，代理断开时阻止它们直连。</strong></p>

<p align="center">支持 Claude Desktop、Claude Code、Codex 和 Antigravity。无需切换系统代理。</p>

<p align="center">
  <a href="docs/WINDOWS_TRANSPARENT.md">配置指南</a> ·
  <a href="skills/claude-local-env/SKILL.md">交给 Claude 配置</a> ·
  <a href="docs/TROUBLESHOOTING.md">故障排查</a>
</p>

<p align="center">
  <strong><a href="https://github.com/Ap0LoG1zE/ClaudeGuard/releases/download/v0.4.1/ClaudeGuard-0.4.1-win-x64-Setup.exe">下载 Windows 安装包</a></strong> ·
  <a href="https://github.com/Ap0LoG1zE/ClaudeGuard/releases/tag/v0.4.1">SHA-256</a> ·
  <a href="https://github.com/Ap0LoG1zE/ClaudeGuard/tree/linux/ubuntu/ubuntu">Ubuntu 版</a>
</p>

## 快速开始

1. 安装 Claude Desktop，再运行 Guard 安装包。安装包未签名，建议先核对 SHA-256。
2. 在 `runtime` 中填写节点、网卡和预期出口 IP。让系统时区、区域和浏览器语言与出口所在地相符。
3. 双击 `ClaudeGuard.exe`，按提示授权写入网络规则。收到就绪通知后，从托盘启动应用。

**退出 Guard 会停止专用代理，保留客户端和常驻规则。** Antigravity 允许本机服务通信，仍可连接其他本机代理。

[更新记录](CHANGELOG.md) · [维护指南](docs/WINDOWS_TRANSPARENT.md#开发与测试) · [许可](LICENSE)
