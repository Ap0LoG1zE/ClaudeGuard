# 地区设置

以专用代理实际出口 IP 所在地为准。更换节点时一起核对以下设置。

- **Guard**　在 `runtime/config.json` 中核对 `allowedCountries`、`allowedRegions` 和 `expectedTimeZoneId`。
- **Windows**　核对时区、区域、显示语言和首选语言。开启自动校时，使用当地的夏令时规则。
- **浏览器**　核对实际使用的配置文件，确认首选语言与出口地区相符。

同一地区可能使用多种语言或时区。修改前与用户确认选择，记录原值以便恢复。
