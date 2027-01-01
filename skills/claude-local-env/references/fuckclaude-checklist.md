# 浏览器实测清单

本清单对照 [FuckClaude 中文区域档案](https://github.com/LinXiaoTao/FuckClaude/blob/d02e3d81a09d4b0d42afe52dd3bb32d00baee934/src/config/regions.ts)、[检测实现](https://github.com/LinXiaoTao/FuckClaude/blob/d02e3d81a09d4b0d42afe52dd3bb32d00baee934/src/config/signals.ts) 和 [环境项](https://github.com/LinXiaoTao/FuckClaude/blob/d02e3d81a09d4b0d42afe52dd3bb32d00baee934/src/config/env-checks.ts)。它是社区诊断工具，不能代表 Anthropic 的官方判断，也不能证明客户端经过专用代理。

## 执行与记录

仅在用户同意访问第三方网站和进行网络探测后，使用目标浏览器、指定个人资料和用户选定的出口打开[检测页](https://fuck-claude.vercel.app/)。浏览器可能走另一条线路。确认当前区域档案、版本和测试时间，若使用其他区域，以该档的权重和页面结果为准。无授权或无法实测时逐项标明未测。不要保存 IP、原始 ICE 数据或完整浏览器指纹。

| 信号 | 中文档权重 | 浏览器核验 | Guard 的静态依据 |
| --- | ---: | --- | --- |
| timezone | 24 | Intl 报告的 IANA 时区 | Windows 时区映射 |
| language | 18 | navigator.languages 全部条目及顺序，空列表回退到 navigator.language | Edge 策略或区域格式 |
| fonts | 14 | Canvas 测得的简繁中文字体命中 | Windows 字体表 |
| vendorFonts | 10 | Canvas 测得的厂商字体命中 | Windows 字体表 |
| webrtcLeak | 10 | RTCPeerConnection 和 STUN 实测 ICE 候选 | Edge Default 的三项偏好 |
| cnBrowser | 8 | UA 和浏览器品牌信息 | 假定使用 Windows Edge |
| deviceVendor | 6 | UA、平台及可取得的设备型号 | 假定为 Windows 电脑 |
| intlLocale | 4 | Intl.DateTimeFormat().resolvedOptions().locale | Edge 显示语言或 Windows UI 语言 |
| timezoneOffset | 3 | 当日 getTimezoneOffset()，考虑夏令时 | 系统时区偏移，与时钟同步另行核验 |
| emoji | 3 | 根据平台及 UA 推断系统厂牌 | 固定采用 Microsoft 估值 |

额外单列四个不计分项。记录网站给出的状态及无法判断的原因，无需为检测修改浏览器特征。

- webdriver 检查自动化标志。
- headless-ua 检查无头浏览器标识。
- chrome-object 检查浏览器对象与环境的一致性。
- notification-permission 检查通知权限状态。

## 可选网络测试与收尾

- 用户授权后可做 DNS 泄漏测试，记录所用浏览器、网络路径和解析服务是否符合预期。浏览器结果只覆盖该次测试。系统 IPv6 排查按[环境设置](environment.md)执行。两项均不作为日常启动条件，不切换 Clash、TUN 或系统代理。
- 测试结束或中途失败时，关闭 Agent 自己为本次检测新开的标签页。保留用户原有标签页和登录会话，无法确认归属时保留并说明。

## 结果解释

沿用旧版 Guard 判据。中文字体与 Emoji 只记录，不删除、不改动、不要求归零。两项分别贡献 14 和 1 分时，合计 15 分属于可接受的低风险结果。不同电脑按实际命中记录，不把 15 分写成固定值。

- 中文档总分 0–30 为低，31–60 为中，超过 60 为高。低风险仍可有非零项。记录各项贡献、总分和档位，不将估计值当成实测值。
- 完整语言顺序会影响分数。例如 en-US 排第一但列表还有 zh-CN 时，该档语言项仍可能贡献约 13 分。保留用户需要的语言与输入法，不擅自删除字体、修改设备标识或伪造检测结果。
- 静态 WebRTC 偏好无法证明实际 ICE 路径。无候选也可能是 STUN 不可达。语言、字体、设备和浏览器差异应逐项解释。Guard 静态报告可缓存约 60 秒，修改后等待刷新再对照。
- 最后分别列出网页实测、Guard 静态检查、专用出口及防火墙验证的通过项、差异和未测项。Guard 要求总评低风险，且时区、时区偏移、语言、Intl 和 WebRTC 五项静态分数为零。唯一例外是地区仅允许 TW、启用时区检查、配置为 Taipei Standard Time 且实际时区为 Asia/Taipei 时，允许 UTC+8 的偏移分，原始分数仍计入总评。
