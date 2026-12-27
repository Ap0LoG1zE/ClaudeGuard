# Windows 受管进程树

目标是在同一台主机上运行两个相同路径的 node.exe。Claude 启动的那一个只能主动连接 B，日常开发的那一个仍可连接 A。对 npm、Python、MCP 和孙进程使用同一规则。Node 能访问哪些域名取决于执行的代码，不能拿域名表代替进程隔离。

## 身份和职责

以下为建议新增的 C# 文件和调用顺序。沿用 .NET Framework 的 SafeHandle、P/Invoke 和现有构建脚本。先为测试机准备单独的非管理员本地账户，记录不可变 SID，禁止与日常登录、B、Relay 或 Guard 共用。部署前说明需要的账户和文件权限，不在安装时静默创建用户或复制日常账户凭据。若用户不接受独立账户，需另选可验证的安全边界，不能按全局 node.exe 路径退化。

| 文件 | 职责 |
|---|---|
| Program.cs、TrayApp.cs | 新增受管 Desktop、Code、浏览器入口。由普通用户前端选择工作负载，不接受任意管理员命令 |
| GuardConfig.cs | 增加受管 SID、获准程序绝对路径、工作目录和浏览器目录。用管理员保护的配置校验，拒绝日常用户 SID |
| NetworkPolicy.cs | 管理员侧安装和核验 WFP 策略，只接受预定义操作。若用命名管道，限制 ACL、核对调用者令牌及会话，拒绝重放 |
| ManagedSession.cs | 每个工作负载独立 Job、进程句柄、启动代次、取消事件。仅给获准项目和专用配置目录所需的文件权限 |
| GuardEngine.cs、Firewall.cs | 严格模式另走受管会话分支。检查 Start、监控循环、Stop、解锁和异常清理，避免全局暂停或放行同名程序。旧模式保持原行为 |

现有 DirectLockTargets 排除 node.exe 和 msedge.exe。blockNodeRuntime、blockEdge 控制异常期间的目标选择，无法按父进程区分同一路径。不要仅把这两个名字加回常驻规则。旧的全路径封锁和新策略若冲突，报告具体规则，保留阻断，避免删除用户规则。

## 在创建第一个进程前约束身份

1. 用 LookupAccountNameW 解析 SID，与受保护配置比对。拒绝缺失、重建后不同或有管理员权限的账户。给 B、Relay 分配不同的受保护身份或程序标识。受管账户在会话外默认也不得直接联网。
2. 在 WFP 自有子层使用 FwpmTransactionBegin0、FwpmFilterAdd0 和 FwpmTransactionCommit0。每条受管连接规则都带 FWPM_CONDITION_ALE_USER_ID，值为 **FWP_SECURITY_DESCRIPTOR_TYPE**，用仅对目标 SID 授予 FWP_ACTRL_MATCH_FILTER 的自相对安全描述符，不能直接传 PID、SID 字符串或 Job 句柄。按目标 Windows SDK 检查每层支持的条件。条件或策略安装失败就中止事务并拒绝启动。
3. AUTH_CONNECT_V4 同一子层内对该身份设置高权重精确许可（TCP、127.0.0.1/32、B 远端端口），低权重阻断其余连接。AUTH_CONNECT_V6 对该身份全部阻断。保留其他提供方的限制。持久化拒绝规则，精确许可可置于单独的动态会话，先建拒绝再加许可，退出先撤许可。分别保护 B 和 Relay 的监听、入站及出站。验证允许和拒绝都实际命中预期过滤器，特别测试回环和受限令牌。禁止把 TCP 端口打开视为身份验证。
4. 默认仅支持 stdio MCP。本机 HTTP MCP、OAuth 回调可能需要额外端口，先报告冲突，按需求单独评审方向、双方身份、生命周期和端口。不要放开整个 localhost。系统 DNS、BITS、任务计划、外部浏览器或其他身份的已有服务代发的流量不天然继承调用方 SID，逐项验证。对无法限制的代理服务禁用相关集成或改用隔离虚拟机。此方案不提供恶意代码沙箱。

## 无抢跑窗口的启动顺序

在交互式会话中调用以下流程。不要从 LocalSystem 直接调用 CreateProcessWithLogonW。使用 Windows 凭据提示或受保护凭据存储，敏感缓冲区用后清零。不要把密码传给 PowerShell 参数、日志或 JSON。

```text
确认 B、Relay、健康代次和持久拒绝策略有效
创建不继承句柄的 Job，设置 JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
不设置 BREAKAWAY_OK 或 SILENT_BREAKAWAY_OK
关联完成端口，记录会话代次
用 CreateProcessWithLogonW(LOGON_WITH_PROFILE, CREATE_SUSPENDED, ...)
    显式指定受信 exe、可写命令行缓冲区、目标用户工作目录
    用目标用户环境，禁止继承管理员 PATH、凭据和代理变量
核验进程令牌 SID、镜像路径、启动时间
AssignProcessToJobObject → IsProcessInJob → 复核本轮健康与策略
ResumeThread，确认原暂停计数为 1
```

若需构造代理环境，使用受保护的普通权限启动助手作为上述根进程，恢复后由助手创建真正的应用，子进程环境只设 B 的 HTTP_PROXY、HTTPS_PROXY，清理冲突项。不得使用 shell 拼接参数。Node 的 HTTP 客户端可能不读取代理变量，按所用版本和库显式配置代理客户端，原始 TCP 连接被拒绝是预期行为，不会自动转成 HTTP CONNECT。

加入 Job 失败时直接终止尚未加入的挂起进程并等待退出。加入后任一步失败则 TerminateJobObject，等待清空并释放线程、进程、Job 句柄。保留唯一 Job 所有者并监视 Guard 断开。使用完成端口跟踪 NEW_PROCESS、EXIT_PROCESS，定期用 QueryInformationJobObject 核对成员，事件仅用于监测。旧单实例转交、外部服务启动和更换令牌都要单测。不能把轮询父 PID 当成网络控制。

故障时先撤精确许可并关闭转发连接，保留拒绝规则。优先采用终止专用 Job 的严格策略，事前说明可能丢失未保存任务。若需暂停恢复，另行验证旧连接已断开，未验证时不自动恢复。每次重启重新认证。只处理本会话，绝不 taskkill /IM node.exe。

## 最小对照实验

在授权测试机预先核实 A、B 的 IPv4 回环监听者，替换实际端口。把 [tree-probe.cjs](../scripts/tree-probe.cjs) 放在两账户只读可访问的位置。使用同一 node.exe，第一行从普通终端执行，第二行用测试版受管启动器作为程序及参数执行，勿在普通终端直接执行第二行当成隔离测试。

```powershell
node.exe .\tree-probe.cjs control 7897 19981
node.exe .\tree-probe.cjs managed 7897 19981
```

脚本对本机两个端口只做 TCP 握手，不发送请求。根、子、孙三层均打印结果，子孙清除代理变量。control 三层应能连接 A，managed 三层只应连通 B。control 的 B 结果仅用于观察，客户端 TCP 握手不能证明代理已授权。退出码 1 表示观测不符，2 表示调用或执行错误。超时或拒绝连接必须与监听状态、WFP 拒绝事件和对照组交叉核实。

再用受控 HTTPS 端点验证通过 B 的真实请求、直接公网连接、IPv6、UDP、系统 DNS、长连接、换网、异常退出和 PID 复用。分别执行实际 Claude → MCP → Node 请求和日常编辑器 → Node 请求，关联 SID、Job、过滤器 ID、连接方向和 Relay 下一跳。测试工具通过不能替代真实应用链路。

依据 [Job 继承边界](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)、[进程加入 Job](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-assignprocesstojobobject)、[登录启动](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createprocesswithlogonw)、[WFP 条件类型](https://learn.microsoft.com/en-us/windows/win32/fwp/filtering-condition-identifiers-) 和 [各层可用条件](https://learn.microsoft.com/en-us/windows/win32/fwp/filtering-conditions-available-at-each-filtering-layer)。
