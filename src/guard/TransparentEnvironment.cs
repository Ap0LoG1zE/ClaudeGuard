using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    internal static class TransparentEnvironment
    {
        internal static void ValidateClock(DateTimeOffset before, DateTimeOffset after, DateTimeOffset server)
        {
            if (after < before || server < before.AddMinutes(-2) || server > after.AddMinutes(2))
                throw new InvalidDataException("系统时间与 HTTPS 服务器相差超过两分钟，请先同步 Windows 时间。");
        }

        internal static void CheckAdapterAndTimeZone(GuardConfig options, string adapter)
        {
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up &&
                String.Equals(n.Name, adapter, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("本机环境检查失败：dedicated_adapter_down");
            if (options.expectedTimeZoneCheck &&
                !String.Equals(TimeZoneInfo.Local.Id, options.expectedTimeZoneId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("本机环境检查失败：system_timezone_mismatch");
        }

        internal static void CheckLocal(string adapter)
        {
            var options = GuardConfig.Load(GuardPaths.DefaultConfig);
            CheckAdapterAndTimeZone(options, adapter);
            ValidateFingerprint(options, FingerprintChecker.Check());
        }

        internal static void ValidateFingerprint(GuardConfig options, FingerprintReport fp)
        {
            if (!fp.available || fp.band != "low")
                throw new InvalidDataException("原版环境综合检查未通过。");
            foreach (string key in new[] {"timezone","timezoneOffset","language","intlLocale","webrtcLeak"})
            {
                var signal = fp.signals.FirstOrDefault(s => s.id == key);
                if (signal == null)
                    throw new InvalidDataException("环境检查未通过：" + key);
                if (key == "webrtcLeak")
                {
                    if (!signal.verified || signal.state == FingerprintChecker.WebRtcUnverified)
                        throw new InvalidDataException("环境检查未通过：Edge WebRTC 偏好未验证。");
                    if (signal.state != FingerprintChecker.WebRtcClean)
                        throw new InvalidDataException("环境检查未通过：" + signal.label);
                }
                // Keep the original offset contribution in the report and overall risk band.
                if (key == "timezoneOffset" && signal.raw == "UTC+8" &&
                    options.expectedTimeZoneCheck &&
                    String.Equals(options.expectedTimeZoneId, "Taipei Standard Time", StringComparison.OrdinalIgnoreCase) &&
                    options.allowedCountries.Count == 1 &&
                    String.Equals(options.allowedCountries[0], "TW", StringComparison.OrdinalIgnoreCase) &&
                    fp.signals.Any(s => s.id == "timezone" && s.raw == "Asia/Taipei"))
                    continue;
                if (signal.score > 0)
                    throw new InvalidDataException("环境检查未通过：" + signal.label);
            }
        }

        static string Field(Dictionary<string,object> data, string name)
        {
            object value;
            return data.TryGetValue(name, out value) ? Convert.ToString(value) : "";
        }

        internal static string[] VerifyRegion(string expected, Func<string,string> fetch)
        {
            var options = GuardConfig.Load(GuardPaths.DefaultConfig);
            foreach (string endpoint in new[] { "https://api.ip.sb/geoip", "https://ipwho.is/" })
            {
                Dictionary<string,object> data;
                try { data = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(fetch(endpoint)); }
                catch (Exception) { continue; }
                if (data == null || String.IsNullOrWhiteSpace(Field(data,"country_code")) ||
                    String.IsNullOrWhiteSpace(Field(data,"region")) || String.IsNullOrWhiteSpace(Field(data,"ip"))) continue;
                if (Field(data,"ip") != expected ||
                    !options.allowedCountries.Contains(Field(data,"country_code"),StringComparer.OrdinalIgnoreCase) ||
                    (options.allowedRegions.Count > 0 && !options.allowedRegions.Contains("*") &&
                    !options.allowedRegions.Contains(Field(data,"region"),StringComparer.OrdinalIgnoreCase)))
                    throw new InvalidDataException("出口 IP、国家或地区与允许的范围不一致。");
                return new[] { Field(data,"country_code"), Field(data,"region") };
            }
            throw new InvalidDataException("无法核实出口地区，请检查节点和查询服务。");
        }

        internal static string ReadTimedResponse(string response, DateTimeOffset before, DateTimeOffset after)
        {
            var lines = response.Replace("\r","").Split('\n');
            var date = lines.FirstOrDefault(l => l.StartsWith("Date:",StringComparison.OrdinalIgnoreCase));
            DateTimeOffset server;
            if (date == null || !DateTimeOffset.TryParseExact(date.Substring(5).Trim(),"r",
                CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out server))
                throw new InvalidDataException("未能从代理 HTTPS 响应校对系统时间。");
            ValidateClock(before,after,server);
            return lines.Last().Trim();
        }
    }
}
