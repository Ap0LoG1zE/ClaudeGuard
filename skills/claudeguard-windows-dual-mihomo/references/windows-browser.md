# Windows 专用浏览器窗口

以系统安装的 Microsoft Edge 为首个实现。目标是专用用户数据、独立进程生命周期、只允许通过 B 访问网络。沿用 Chromium 自带沙箱。此方案共享 Windows 内核、桌面和部分系统服务，不等同于 Ubuntu 独立网络命名空间或完整虚拟机。若需要文件、剪贴板或不可信网页的系统级隔离，应另行评估虚拟机。

## 入口与存储

1. 在 Program.cs 增加建议命令 `--guarded-browser`，TrayApp.cs 增加“打开专用浏览器”。在 start_stack.ps1 的专用分支等待当前 Guard 代次通过后再调用。现有 --start-stack 不自动代表已启动浏览器。命令未实现前不要把它写成现成用法。
2. 新建 BrowserSession.cs，复用 [ManagedSession 的启动顺序](process-tree.md)。为浏览器使用独立标准用户 SID 和独立 Job，和日常用户、开发工具、B 及 Relay 分离。首先在测试账户验证目标 Edge 版本允许交互式跨用户启动及嵌套 Job。若启动受限，报告兼容性问题，保留沙箱及策略。
3. 从机器级安装位置解析完整 msedge.exe 路径，检查签名、发布者及父目录写权限。浏览器助手在受管用户上下文用 Environment.GetFolderPath(LocalApplicationData) 解析专属根目录，再追加 ClaudeGuard\\Edge\\User Data。禁止从管理员的 LOCALAPPDATA 推导。核对最终路径、所有者、ACL 和重解析点，拒绝共享日常 Profile、导入现有 Cookie 或将整个用户目录授权给专用账户。
4. 在该账户下检查 Edge 生效的 UserDataDir、ProxySettings、强制扩展、同步和后台策略。若组织策略覆盖指定配置，不修改机器全局策略，阻断冲突功能并说明原因。首次使用空目录，默认保留专用登录状态。需要临时会话时按代次建目录，等完整 Job 退出后仅清理本次创建且重新验证过的目录。

## 组装和启动

以下为普通权限助手传给受管 Edge 的参数示例。第一版固定打开 https://claude.ai/。如接受自定义首页，使用 Uri.TryCreate 校验绝对 HTTPS 地址、拒绝用户信息及控制字符，不接受原始额外开关。首页限制只管初始导航，在该窗口打开其他站点同样要走 B。

```text
--user-data-dir="<受管账户的专用绝对路径>"
--proxy-server="http://127.0.0.1:19981"
--disable-quic
--no-first-run
https://claude.ai/
```

从已验证的配置读取 B 端口。使用 Windows 参数转义函数逐项编码，不经 cmd.exe。禁止添加 DIRECT 备用、PAC 自动发现、--no-sandbox、忽略证书错误或对外开放调试端口。代理参数和禁用 QUIC 只是客户端配置，网络边界由专用 SID 的双栈 WFP 规则执行。保留 Chromium 对回环的默认行为，其他本机代理和服务在网络层拒绝。对 WebRTC、DNS、扩展、同步、后台启动和外部协议单独验证，未覆盖的行为写入限制。

按 SID 和规范化目录做单实例互斥。已有专用会话时只激活已核验的窗口，不能向系统默认浏览器发送 URL。根进程提前退出时核验存活浏览器的 Job、SID 和目录；无法确认归属则取消就绪，禁止用普通 Edge 重试。不要删除正在使用的配置锁。把浏览器主进程、渲染器、GPU、网络服务进程纳入检查，特别关注实际建立连接的 Network Service。若子进程使用限制令牌或 AppContainer，实测 WFP 匹配和回环能力，拒绝以关闭沙箱、全局回环豁免或授权所有 msedge.exe 解决。

## 验收与退出

| 场景 | 观察和判定 |
|---|---|
| 普通 Edge 已在运行，再开专用窗口 | 两个窗口分别核对 edge://version 的配置路径和 edge://policy。用同一受控测试站点写入不同的随机存储标记，重启后互不可见。不要收集真实 Cookie |
| 专用窗口访问两个不同站点 | 使用受控站点及独立测试域名，按连接进程、SID、WFP 事件和 Relay 记录确认都走 B。普通窗口仍走 A。检查 DNS、WebRTC UDP、QUIC 和 IPv6 抓包 |
| 并发启动、策略改写、配置被占用、B 端口被冒充 | 只复用核验过的会话或拒绝启动。无默认浏览器转交，无降级 |
| 切换 A、终止 B、Relay 或 Guard | 切换 A 不改变专用下一跳。分别故障注入时检查长连接、全新未缓存请求和后台进程，确保专用流量断开，普通 Edge 和日常 Node 继续运行 |
| 正常关闭和卸载 | 先请求专用窗口正常关闭，等待 Job 清空。超时按受管会话策略处理。保持拒绝规则直到确认无残余进程。只清理自己创建的规则和临时文件，保留持久用户数据，删除账户或资料需单独授权 |

保存脱敏测试结果。若只测了入口参数，不能宣称已完成浏览器隔离。登录、外部 OAuth、下载、音视频和硬件密钥按实际覆盖情况分别报告。

参考 [Edge 代理参数](https://learn.microsoft.com/en-us/deployedge/edge-learnmore-cmdline-options-proxy-settings) 和 [UserDataDir 策略优先级](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/userdatadir)。
