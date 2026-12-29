using System;
using System.Collections.Generic;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClaudeGuard
{
    public class FingerprintSignal
    {
        public string id = "";
        public string label = "";
        public string raw = "";
        public double score;
        public int weight;
        public int contribution;
        public string verdict = "low";
        public string method = "";
        public bool verified;
        public string state = "";
    }

    public sealed class WebRtcPreferenceResult
    {
        public bool verified;
        public bool noLeak;
        public double score = 1;
        public string state = FingerprintChecker.WebRtcUnverified;
        public string raw = "unverified: Edge Preferences.webrtc missing or unreadable";
        public string reason = "";
    }

    public class FingerprintReport
    {
        public bool available;
        public string model = "FuckClaude CN weights (static replica)";
        public string source = "https://github.com/LinXiaoTao/FuckClaude (MIT-FC 1.0)";
        public string method = "static: Edge profile policy + Windows registry/fonts; no browser";
        public int total;
        public string band = "low";
        public List<string> hits = new List<string>();
        public List<FingerprintSignal> signals = new List<FingerprintSignal>();
        public List<string> notes = new List<string>();
        public string checked_at = "";
        public string error = "";
    }

    // Static re-implementation of LinXiaoTao/FuckClaude's CN-region weight table.
    // Scoring weights, language/timezone rules and font lists are from that MIT-FC
    // licensed project (see THIRD_PARTY_NOTICES-FuckClaude.txt). It does not run a browser.
    public static class FingerprintChecker
    {
        public const string WebRtcUnverified = "unverified";
        public const string WebRtcClean = "clean";
        public const string WebRtcExposed = "exposed";
        private static readonly object gate = new object();
        private static FingerprintReport cached;
        private static DateTime cachedUtc = DateTime.MinValue;
        private static bool refreshing = false;
        private static readonly int CacheSeconds = 60;

        private static readonly string[] CnTimezones = {
            "Asia/Shanghai", "Asia/Urumqi", "Asia/Chongqing", "Asia/Chungking",
            "Asia/Harbin", "Asia/Kashgar"
        };
        private static readonly string[] GreaterCnTimezones = { "Asia/Hong_Kong", "Asia/Macau" };

        private static readonly string[] FontsSc = {
            "Microsoft YaHei", "Microsoft YaHei UI", "SimSun", "NSimSun", "SimHei",
            "KaiTi", "FangSong", "DengXian", "PingFang SC", "Hiragino Sans GB",
            "STHeiti", "STSong", "Songti SC", "Source Han Sans CN", "Source Han Sans SC",
            "Noto Sans CJK SC", "Noto Serif CJK SC", "WenQuanYi Micro Hei", "WenQuanYi Zen Hei"
        };
        private static readonly string[] FontsTc = {
            "Microsoft JhengHei", "PMingLiU", "MingLiU", "DFKai-SB",
            "PingFang TC", "PingFang HK", "Source Han Sans TW", "Noto Sans CJK TC"
        };
        private static readonly string[] FontsCnVendor = {
            "MiSans", "MIUI", "HarmonyOS Sans SC", "HarmonyOS Sans", "HONOR Sans", "OPPO Sans",
            "vivo Sans", "Alibaba PuHuiTi", "Alibaba Sans", "DingTalk JinBuTi", "Douyin Sans",
            "HYQiHei", "FZShuSong-Z01S", "FZKai-Z03S", "FZHei-B01S", "FZFangSong-Z02S"
        };

        private static readonly Dictionary<string, string> WindowsToIana = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "China Standard Time", "Asia/Shanghai" },
            { "Taipei Standard Time", "Asia/Taipei" },
            { "Hong Kong Standard Time", "Asia/Hong_Kong" },
            { "Macao Standard Time", "Asia/Macau" },
            { "Pacific Standard Time", "America/Los_Angeles" },
            { "Mountain Standard Time", "America/Denver" },
            { "Central Standard Time", "America/Chicago" },
            { "Eastern Standard Time", "America/New_York" },
            { "Alaskan Standard Time", "America/Anchorage" },
            { "Hawaiian Standard Time", "Pacific/Honolulu" },
            { "Tokyo Standard Time", "Asia/Tokyo" },
            { "Korea Standard Time", "Asia/Seoul" },
            { "Singapore Standard Time", "Asia/Singapore" }
        };

        private static Dictionary<string, object> ReadJson(string path)
        {
            try
            {
                JavaScriptSerializer jss = new JavaScriptSerializer();
                jss.MaxJsonLength = int.MaxValue;
                return jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch { return null; }
        }

        private static WebRtcPreferenceResult Unverified(string raw, string reason)
        {
            WebRtcPreferenceResult result = new WebRtcPreferenceResult();
            result.verified = false;
            result.noLeak = false;
            result.score = 1;
            result.state = WebRtcUnverified;
            result.raw = raw;
            result.reason = reason ?? "";
            return result;
        }

        // Independent and testable: evaluates the JSON content of an Edge
        // Preferences file. Missing/invalid JSON or an incomplete webrtc object
        // is explicitly "unverified" and never scores zero.
        public static WebRtcPreferenceResult EvaluateWebRtcPreferences(string preferencesJson)
        {
            if (string.IsNullOrWhiteSpace(preferencesJson))
                return Unverified("unverified: Edge Preferences.webrtc missing or unreadable", "empty");
            Dictionary<string, object> root;
            try
            {
                JavaScriptSerializer jss = new JavaScriptSerializer();
                jss.MaxJsonLength = int.MaxValue;
                root = jss.Deserialize<Dictionary<string, object>>(preferencesJson);
            }
            catch (Exception ex)
            {
                return Unverified("unverified: Edge Preferences unreadable", ex.GetType().Name);
            }
            if (root == null) return Unverified("unverified: Edge Preferences.webrtc missing", "null root");
            object webrtcValue;
            if (!root.TryGetValue("webrtc", out webrtcValue))
                return Unverified("unverified: Edge Preferences.webrtc missing", "missing webrtc");
            Dictionary<string, object> webrtc = webrtcValue as Dictionary<string, object>;
            if (webrtc == null)
                return Unverified("unverified: Edge Preferences.webrtc unreadable", "webrtc type");
            object policyValue, multipleValue, nonproxiedValue;
            if (!webrtc.TryGetValue("ip_handling_policy", out policyValue) || !(policyValue is string))
                return Unverified("unverified: Edge Preferences.webrtc.ip_handling_policy missing or invalid", "ip_handling_policy");
            if (!webrtc.TryGetValue("multiple_routes_enabled", out multipleValue) || !(multipleValue is bool))
                return Unverified("unverified: Edge Preferences.webrtc.multiple_routes_enabled missing or invalid", "multiple_routes_enabled");
            if (!webrtc.TryGetValue("nonproxied_udp_enabled", out nonproxiedValue) || !(nonproxiedValue is bool))
                return Unverified("unverified: Edge Preferences.webrtc.nonproxied_udp_enabled missing or invalid", "nonproxied_udp_enabled");
            string policy = (string)policyValue;
            bool multiple = (bool)multipleValue;
            bool nonproxied = (bool)nonproxiedValue;
            WebRtcPreferenceResult result = new WebRtcPreferenceResult();
            result.verified = true;
            if (String.Equals(policy, "disable_non_proxied_udp", StringComparison.Ordinal) && !multiple && !nonproxied)
            {
                result.noLeak = true;
                result.score = 0;
                result.state = WebRtcClean;
                result.raw = "no leak detected (Edge policy prefs)";
            }
            else
            {
                result.noLeak = false;
                result.score = 0.5;
                result.state = WebRtcExposed;
                result.raw = "Edge webrtc prefs: " + policy;
                result.reason = "policy";
            }
            return result;
        }

        // Independent and testable: reads the preferences file and marks a
        // missing or unreadable file as unverified with a non-zero score.
        public static WebRtcPreferenceResult ReadWebRtcPreferences(string preferencesPath)
        {
            if (string.IsNullOrWhiteSpace(preferencesPath))
                return Unverified("unverified: Edge Preferences path missing", "path");
            string text;
            try
            {
                if (!File.Exists(preferencesPath))
                    return Unverified("unverified: Edge Preferences missing", "missing file");
                text = File.ReadAllText(preferencesPath, new UTF8Encoding(false, true));
            }
            catch (Exception ex)
            {
                return Unverified("unverified: Edge Preferences unreadable", ex.GetType().Name);
            }
            return EvaluateWebRtcPreferences(text);
        }

        private static string GetEdgeAppLocale()
        {
            try
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Microsoft\Edge\User Data\Local State");
                Dictionary<string, object> root = ReadJson(p);
                if (root != null && root.ContainsKey("intl"))
                {
                    Dictionary<string, object> intl = root["intl"] as Dictionary<string, object>;
                    if (intl != null && intl.ContainsKey("app_locale") && intl["app_locale"] != null)
                    {
                        string v = Convert.ToString(intl["app_locale"], CultureInfo.InvariantCulture);
                        if (!string.IsNullOrWhiteSpace(v)) return v;
                    }
                }
            }
            catch { }
            return CultureInfo.CurrentUICulture.Name;
        }

        private static string[] GetEdgeLanguages()
        {
            try
            {
                object p = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Edge", "DefinePreferredLanguages", null);
                if (p is string && !string.IsNullOrWhiteSpace((string)p))
                {
                    List<string> outL = new List<string>();
                    foreach (string s in ((string)p).Split(','))
                    {
                        string v = s.Trim();
                        if (v.Length > 0) outL.Add(v);
                    }
                    if (outL.Count > 0) return outL.ToArray();
                }
            }
            catch { }
            string fallback = CultureInfo.CurrentCulture.Name;
            if (string.IsNullOrWhiteSpace(fallback)) fallback = CultureInfo.CurrentUICulture.Name;
            return new string[] { fallback };
        }

        private static bool AnyFont(List<string> fontNames, string[] fonts, out List<string> hit)
        {
            hit = new List<string>();
            HashSet<string> installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in fontNames)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string name = raw;
                int paren = name.IndexOf('(');
                if (paren >= 0) name = name.Substring(0, paren);
                foreach (string part in name.Split(new char[] { '&', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string v = part.Trim();
                    if (v.Length > 0) installed.Add(v);
                }
            }
            foreach (string font in fonts)
            {
                if (installed.Contains(font.Trim())) hit.Add(font);
            }
            return hit.Count > 0;
        }

        private static string ShortList(List<string> list, int max)
        {
            if (list.Count == 0) return "none detected";
            string s = string.Join(", ", list.ToArray(), 0, Math.Min(max, list.Count));
            if (list.Count > max) s += "…";
            return s;
        }

        private static List<string> GetFontNames()
        {
            List<string> names = new List<string>();
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts"))
                {
                    if (k != null) foreach (string n in k.GetValueNames()) { if (!string.IsNullOrWhiteSpace(n)) names.Add(n); }
                }
            }
            catch { }
            try
            {
                InstalledFontCollection fc = new InstalledFontCollection();
                foreach (System.Drawing.FontFamily f in fc.Families) names.Add(f.Name);
            }
            catch { }
            return names;
        }

        private static double ScoreCnLanguages(string[] input)
        {
            List<string> list = new List<string>();
            foreach (string raw in input) { string v = (raw ?? "").Trim().ToLowerInvariant(); if (v.Length > 0) list.Add(v); }
            if (list.Count == 0) return 0;
            int firstTrad = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].StartsWith("zh-tw") || (list[i].Contains("hant") && list[i].Contains("tw"))) { firstTrad = i; break; }
            }
            List<int> kept = new List<int>();
            for (int i = 0; i < list.Count; i++)
            {
                string l = list[i];
                if (l.StartsWith("zh-tw") || (l.Contains("hant") && l.Contains("tw"))) continue;
                if (l == "zh" && firstTrad != -1 && i > firstTrad) continue;
                kept.Add(i);
            }
            if (kept.Count == 0) return 0;
            string primary = list[kept[0]];
            bool primaryCn = primary.StartsWith("zh-cn") || primary.Contains("hans") ||
                             (primary == "zh" && (firstTrad == -1 || kept[0] < firstTrad));
            if (primaryCn) return 1;
            bool primaryHk = primary.StartsWith("zh-hk") || primary.StartsWith("zh-mo") || primary.Contains("hant");
            if (primaryHk) return 0.5;
            bool anyCn = false;
            for (int j = 1; j < kept.Count; j++)
            {
                string l = list[kept[j]];
                if (l.StartsWith("zh-cn") || l.Contains("hans") || (l == "zh" && (firstTrad == -1 || kept[j] < firstTrad))) { anyCn = true; break; }
            }
            if (anyCn) return 0.7;
            foreach (int i in kept) { if (list[i].StartsWith("zh")) return 0.4; }
            return 0;
        }

        private static double ScoreCnIntlLocale(string locale)
        {
            string l = (locale ?? "").ToLowerInvariant();
            if (l.StartsWith("zh-cn") || l.Contains("hans") || l == "zh") return 1;
            if (l.StartsWith("zh") && !l.StartsWith("zh-tw")) return 0.5;
            return 0;
        }

        private static string Band(double score)
        {
            if (score >= 0.6) return "high";
            if (score >= 0.25) return "medium";
            return "low";
        }

        private static string TotalBand(int total)
        {
            if (total <= 30) return "low";
            if (total <= 60) return "medium";
            return "high";
        }

        private static FingerprintSignal Add(FingerprintReport r, string id, string label, string raw, double score, int weight, string method)
        {
            FingerprintSignal s = new FingerprintSignal();
            s.id = id;
            s.label = label;
            s.raw = raw ?? "";
            s.score = Math.Max(0, Math.Min(1, score));
            s.weight = weight;
            s.contribution = (int)Math.Floor(s.score * weight + 0.5);
            s.verdict = Band(s.score);
            s.method = method;
            r.signals.Add(s);
            return s;
        }

        private static FingerprintReport Build()
        {
            FingerprintReport r = new FingerprintReport();
            r.available = true;
            r.checked_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");

            string appLocale = GetEdgeAppLocale();
            string[] langs = GetEdgeLanguages();

            string winTz = TimeZoneInfo.Local.Id;
            string ianaTz;
            if (!WindowsToIana.TryGetValue(winTz, out ianaTz)) ianaTz = winTz;
            double tzScore = 0;
            foreach (string t in CnTimezones) if (string.Equals(ianaTz, t, StringComparison.OrdinalIgnoreCase)) tzScore = 1;
            if (tzScore == 0) foreach (string t in GreaterCnTimezones) if (string.Equals(ianaTz, t, StringComparison.OrdinalIgnoreCase)) tzScore = 0.6;
            Add(r, "timezone", "时区", ianaTz, tzScore, 24,
                ianaTz == winTz ? "static: Windows timezone id (no IANA mapping)" : "static: Windows timezone -> IANA");

            TimeSpan utcOff = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            int jsWest = -(int)Math.Round(utcOff.TotalMinutes); // JS getTimezoneOffset(): PST=+480, China=-480
            double offsetScore = (jsWest == -480) ? 0.7 : 0;
            string offRaw = "UTC" + (utcOff.TotalMinutes >= 0 ? "+" : "-") +
                Math.Abs(utcOff.TotalHours).ToString("0.##", CultureInfo.InvariantCulture);
            Add(r, "timezoneOffset", "时区偏移", offRaw, offsetScore, 3, "static: system UTC offset");

            double langScore = ScoreCnLanguages(langs);
            Add(r, "language", "浏览器语言", string.Join(", ", langs), langScore, 18,
                "static: Edge DefinePreferredLanguages policy (or culture fallback)");

            double intlScore = ScoreCnIntlLocale(appLocale);
            Add(r, "intlLocale", "Intl locale", appLocale, intlScore, 4,
                "static: Edge Local State intl.app_locale (or culture fallback)");

            List<string> fonts = GetFontNames();
            List<string> scHit, tcHit, vendorHit;
            AnyFont(fonts, FontsSc, out scHit);
            AnyFont(fonts, FontsTc, out tcHit);
            AnyFont(fonts, FontsCnVendor, out vendorHit);
            double fontScore = 0;
            if (scHit.Count >= 1) fontScore = Math.Min(1, 0.75 + 0.08 * scHit.Count);
            else if (tcHit.Count >= 1) fontScore = 0.2;
            Add(r, "fonts", "中文字体", ShortList(scHit, 4), fontScore, 14,
                "static: Windows font registry / InstalledFontCollection (not Canvas measureText)");
            double vendorScore = (vendorHit.Count >= 2) ? 1 : (vendorHit.Count == 1 ? 0.8 : 0);
            Add(r, "vendorFonts", "国产厂商字体", ShortList(vendorHit, 3), vendorScore, 10,
                "static: Windows font registry (not Canvas measureText)");

            string pref = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\Edge\User Data\Default\Preferences");
            WebRtcPreferenceResult webrtc = ReadWebRtcPreferences(pref);
            FingerprintSignal webrtcSignal = Add(r, "webrtcLeak", "WebRTC 泄露", webrtc.raw, webrtc.score, 10,
                "static: Edge Preferences.webrtc policy (not a live ICE candidate test)");
            webrtcSignal.verified = webrtc.verified;
            webrtcSignal.state = webrtc.state;
            if (!webrtc.noLeak) r.notes.Add(webrtc.verified
                ? "WebRTC is not live-tested; score uses Edge Preferences.webrtc policy."
                : "Edge WebRTC preferences are missing, unreadable or incomplete; the check is unverified and startup is blocked.");

            // These two are UA-derived in the original. On this Windows Edge profile they
            // match no CN browser/device pattern; recorded explicitly instead of reading a browser.
            Add(r, "cnBrowser", "国产浏览器", "none detected (Edge on Windows, static)", 0, 8,
                "static: assumes Microsoft Edge on Windows");
            Add(r, "deviceVendor", "设备厂牌", "none detected (Windows PC, static)", 0, 6,
                "static: assumes Windows desktop");

            Add(r, "emoji", "Emoji", "Microsoft style", 0.4, 3,
                "static: Windows UA => FuckClaude scoreEmojiVendor Microsoft 0.4");

            int total = 0;
            foreach (FingerprintSignal s in r.signals) total += s.contribution;
            r.total = total;
            r.band = TotalBand(total);
            foreach (FingerprintSignal s in r.signals) if (s.verdict != "low") r.hits.Add(s.label + " +" + s.contribution);
            return r;
        }

        public static FingerprintReport Check()
        {
            lock (gate)
            {
                if (cached != null && (DateTime.UtcNow - cachedUtc).TotalSeconds < CacheSeconds) return cached;
                try { cached = Build(); }
                catch (Exception ex)
                {
                    cached = new FingerprintReport();
                    cached.available = false;
                    cached.error = ex.Message;
                    cached.checked_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                }
                cachedUtc = DateTime.UtcNow;
                return cached;
            }
        }

        public static FingerprintReport PeekOrStartRefresh()
        {
            lock (gate)
            {
                if (cached != null && (DateTime.UtcNow - cachedUtc).TotalSeconds < CacheSeconds) return cached;
                if (!refreshing)
                {
                    refreshing = true;
                    System.Threading.Tasks.Task.Factory.StartNew(delegate()
                    {
                        FingerprintReport report;
                        try { report = Build(); }
                        catch (Exception ex)
                        {
                            report = new FingerprintReport();
                            report.available = false;
                            report.error = ex.Message;
                            report.checked_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                        }
                        lock (gate)
                        {
                            cached = report;
                            cachedUtc = DateTime.UtcNow;
                            refreshing = false;
                        }
                    });
                }
                if (cached != null) return cached;
                FingerprintReport pending = new FingerprintReport();
                pending.available = false;
                pending.error = "fingerprint check pending";
                pending.checked_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                return pending;
            }
        }
    }
}
