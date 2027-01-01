using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    internal sealed class TransparentConfig
    {
        private const string ProxyName = "PINNED";
        private const string ParseErrorMessage = "settings.json 不是有效 JSON 或含重复字段";

        private static readonly string[] SettingsFieldList = {
            "core", "desktop", "expectedExitIP", "interface", "node", "port"
        };
        private static readonly HashSet<string> SettingsFields =
            new HashSet<string>(SettingsFieldList, StringComparer.Ordinal) { "protectCodex", "protectClaudeCode", "protectAntigravity" };

        private static readonly HashSet<string> SsCiphers =
            new HashSet<string>(new string[] { "aes-128-gcm", "aes-256-gcm", "2022-blake3-aes-256-gcm" }, StringComparer.Ordinal);
        private static readonly HashSet<string> SsKeys =
            new HashSet<string>(new string[] {
                "name", "type", "server", "port", "cipher", "password", "udp"
            }, StringComparer.Ordinal);
        private static readonly string[] SsRequired = {
            "cipher", "password", "port", "server", "type", "udp"
        };

        private static readonly HashSet<string> VlessKeys =
            new HashSet<string>(new string[] {
                "name", "type", "server", "port", "uuid", "network", "tls", "udp",
                "servername", "reality-opts", "client-fingerprint", "flow"
            }, StringComparer.Ordinal);
        private static readonly string[] VlessRequired = {
            "network", "port", "server", "servername", "tls", "type", "udp", "uuid"
        };
        private static readonly HashSet<string> RealityKeys =
            new HashSet<string>(new string[] { "public-key", "short-id" }, StringComparer.Ordinal);
        private static readonly HashSet<string> Fingerprints =
            new HashSet<string>(new string[] {
                "chrome", "firefox", "safari", "ios", "android", "edge", "360", "qq", "random"
            }, StringComparer.Ordinal);
        private static readonly HashSet<string> Flows =
            new HashSet<string>(new string[] { "xtls-rprx-vision" }, StringComparer.Ordinal);

        internal string Desktop { get; private set; }
        internal string Core { get; private set; }
        internal string[] Interfaces { get; private set; }

        internal string ForInterface(string name)
        {
            if (Array.IndexOf(Interfaces, name) < 0) throw new InvalidDataException("网卡未配置。");
            var config = (Dictionary<string, object>)StrictJson.Parse(MihomoJson);
            config["interface-name"] = name;
            config["log-level"] = "warning";
            return new JavaScriptSerializer().Serialize(config);
        }
        internal string ExpectedExitIP { get; private set; }
        internal string NodeKey { get; private set; }
        internal string MihomoJson { get; private set; }
        internal int Port { get; private set; }

        internal bool ProtectCodex { get; private set; }
        internal bool ProtectClaudeCode { get; private set; }
        internal bool AutoCodex { get; private set; }
        internal bool AutoClaudeCode { get; private set; }
        internal bool ProtectAntigravity { get; private set; }
        internal bool AutoAntigravity { get; private set; }
        internal bool HasExtras { get { return ProtectCodex || ProtectClaudeCode || ProtectAntigravity; } }
        internal string[] ExtraPaths = new string[0];

        static bool Enabled(Dictionary<string, object> root, string key)
        {
            object value;
            if (!root.TryGetValue(key, out value)) return false;
            if (!(value is bool)) Fail("settings.json 字段 " + key + " 必须是布尔值");
            return (bool)value;
        }

        // Optional apps are selected only after checking actual installed paths.
        internal void SelectInstalled(bool codex, bool code, bool antigravity)
        {
            if (AutoCodex) ProtectCodex = codex;
            if (AutoClaudeCode) ProtectClaudeCode = code;
            if (AutoAntigravity) ProtectAntigravity = antigravity;
        }

        private TransparentConfig()
        {
        }

        internal static TransparentConfig Parse(string json)
        {
            object parsed;
            try
            {
                parsed = StrictJson.Parse(json);
            }
            catch (Exception)
            {
                throw new InvalidDataException(ParseErrorMessage);
            }

            Dictionary<string, object> root = parsed as Dictionary<string, object>;
            if (root == null) Fail("settings.json 顶层必须是 JSON 对象");

            foreach (string key in root.Keys)
            {
                if (!SettingsFields.Contains(key)) Fail("settings.json 含未知顶层字段");
            }
            List<string> missing = new List<string>();
            for (int i = 0; i < SettingsFieldList.Length; i++)
            {
                if (!root.ContainsKey(SettingsFieldList[i])) missing.Add(SettingsFieldList[i]);
            }
            if (missing.Count > 0)
            {
                Fail("settings.json 缺少顶层字段: " + string.Join(", ", missing.ToArray()));
            }

            string desktop = root["desktop"] as string;
            if (desktop == null) Fail("settings.json 字段 desktop 必须是字符串");
            string desktopParent;
            if (InvalidWindowsExe(desktop, "claude.exe", 3, out desktopParent) ||
                string.Equals(desktopParent, "bin", StringComparison.OrdinalIgnoreCase))
            {
                Fail("settings.json 字段 desktop 必须是有效的 claude.exe 绝对 Windows 路径");
            }

            string core = root["core"] as string;
            if (core == null) Fail("settings.json 字段 core 必须是字符串");
            string coreParent;
            if (InvalidWindowsExe(core, "mihomo.exe", 2, out coreParent))
            {
                Fail("settings.json 字段 core 必须是有效的 mihomo.exe 绝对 Windows 路径");
            }

            string expectedExitIP = CheckExpectedExitIP(root["expectedExitIP"]);
            if (expectedExitIP.Contains(":")) Fail("专用代理已禁用 IPv6，请填写公网 IPv4 出口。");
            int port = CheckPort(root["port"]);
            var values = root["interface"] as object[] ?? new[] { root["interface"] };
            if (values.Length == 0) Fail("interface 至少需要一个网卡名称");
            var names = Array.ConvertAll(values, CheckInterface);
            if (new HashSet<string>(names, StringComparer.OrdinalIgnoreCase).Count != names.Length)
                Fail("interface 网卡名称不能重复");
            Dictionary<string, object> proxy = BuildProxy(root["node"]);

            if (port < 1024) Fail("settings.json 字段 port 必须在 1024 到 65535 之间");

            Dictionary<string, object> tun = new Dictionary<string, object>();
            tun["enable"] = false;
            Dictionary<string, object> dns = new Dictionary<string, object>();
            dns["enable"] = false;
            dns["ipv6"] = false;
            object[] proxies = new object[] { proxy };
            string[] rules = ProtectedDestinations.Routes(ProxyName);

            Dictionary<string, object> config = new Dictionary<string, object>();
            bool codex = Enabled(root, "protectCodex");
            bool code = Enabled(root, "protectClaudeCode");
            config["mixed-port"] = port;
            config["ipv6"] = false;
            config["allow-lan"] = false;
            config["bind-address"] = "127.0.0.1";
            config["mode"] = "rule";
            config["log-level"] = "silent";
            config["interface-name"] = names[0];
            config["tun"] = tun;
            config["dns"] = dns;
            config["proxies"] = proxies;
            config["rules"] = rules;

            TransparentConfig result = new TransparentConfig();
            bool managed = DesktopUpdate.IsManaged(desktop);
            result.AutoCodex = managed && !root.ContainsKey("protectCodex");
            result.AutoClaudeCode = managed && !root.ContainsKey("protectClaudeCode");
            result.AutoAntigravity = managed && !root.ContainsKey("protectAntigravity");
            result.ProtectAntigravity = Enabled(root, "protectAntigravity");
            result.ProtectCodex = codex;
            result.ProtectClaudeCode = code;
            result.Desktop = desktop;
            result.Core = core;
            result.Interfaces = names;
            result.ExpectedExitIP = expectedExitIP;
            result.Port = port;
            result.NodeKey = StartupStamp.Hash(new JavaScriptSerializer().Serialize(proxy) + "\n" + expectedExitIP);
            result.MihomoJson = new JavaScriptSerializer().Serialize(config);
            return result;
        }

        private static Dictionary<string, object> BuildProxy(object value)
        {
            Dictionary<string, object> node = value as Dictionary<string, object>;
            if (node == null) Fail("settings.json 校验失败：节点必须是 JSON 对象");

            object nodeType;
            string type = node.TryGetValue("type", out nodeType) ? nodeType as string : null;
            if (type == "ss") return BuildSs(node);
            if (type == "vless") return BuildVless(node);
            Fail("settings.json 校验失败：字段 type 不受支持");
            return null;
        }

        private static Dictionary<string, object> BuildSs(Dictionary<string, object> node)
        {
            CheckName(node);
            RequireKeys(node, SsKeys, SsRequired);

            string cipher = node["cipher"] as string;
            if (cipher == null || !SsCiphers.Contains(cipher))
                Fail("settings.json 校验失败：不支持该 SS 加密方式");

            string password = node["password"] as string;
            if (password == null || password.Length == 0)
                Fail("settings.json 校验失败：字段 password 必须是非空字符串");
            if (cipher == "2022-blake3-aes-256-gcm")
            {
                try
                {
                    if (password.Length != 44 || Convert.FromBase64String(password).Length != 32)
                        Fail("SS 2022 需要 32 字节的 Base64 密钥。");
                }
                catch (FormatException) { Fail("SS 2022 密钥格式错误。"); }
            }
            if (CodePointCount(password) > 1024 || HasControl(password))
                Fail("settings.json 校验失败：字段 password 无效");

            if (!IsTrue(node["udp"])) Fail("settings.json 校验失败：字段 udp 必须为 true");

            string server = CheckPublicIPv4(node["server"]);
            int port = CheckPort(node["port"]);

            Dictionary<string, object> proxy = new Dictionary<string, object>();
            proxy["name"] = ProxyName;
            proxy["type"] = "ss";
            proxy["server"] = server;
            proxy["port"] = port;
            proxy["cipher"] = cipher;
            proxy["password"] = password;
            proxy["udp"] = true;
            return proxy;
        }

        private static Dictionary<string, object> BuildVless(Dictionary<string, object> node)
        {
            CheckName(node);
            RequireKeys(node, VlessKeys, VlessRequired);

            string rawUuid = node["uuid"] as string;
            string uuid = null;
            if (rawUuid == null || !TryNormalizeUuid(rawUuid, out uuid))
                Fail("settings.json 校验失败：字段 uuid 必须是有效的 UUID");

            string network = node["network"] as string;
            if (network != "tcp") Fail("settings.json 校验失败：字段 network 只允许 tcp");
            if (!IsTrue(node["tls"])) Fail("settings.json 校验失败：字段 tls 必须为 true");
            if (!IsTrue(node["udp"])) Fail("settings.json 校验失败：字段 udp 必须为 true");

            string server = CheckPublicIPv4(node["server"]);
            int port = CheckPort(node["port"]);

            Dictionary<string, object> proxy = new Dictionary<string, object>();
            proxy["name"] = ProxyName;
            proxy["type"] = "vless";
            proxy["server"] = server;
            proxy["port"] = port;
            proxy["uuid"] = uuid;
            proxy["network"] = "tcp";
            proxy["tls"] = true;
            proxy["udp"] = true;
            proxy["servername"] = CheckText(node["servername"], "servername", 253);

            object fingerprintValue;
            if (node.TryGetValue("client-fingerprint", out fingerprintValue))
            {
                string fingerprint = fingerprintValue as string;
                if (fingerprint == null || !Fingerprints.Contains(fingerprint))
                    Fail("settings.json 校验失败：字段 client-fingerprint 不受支持");
                proxy["client-fingerprint"] = fingerprint;
            }

            object flowValue;
            if (node.TryGetValue("flow", out flowValue))
            {
                string flow = flowValue as string;
                if (flow == null || !Flows.Contains(flow))
                    Fail("settings.json 校验失败：字段 flow 不受支持");
                proxy["flow"] = flow;
            }

            object realityValue;
            if (node.TryGetValue("reality-opts", out realityValue))
                proxy["reality-opts"] = BuildRealityOpts(realityValue);

            return proxy;
        }

        private static Dictionary<string, object> BuildRealityOpts(object value)
        {
            Dictionary<string, object> opts = value as Dictionary<string, object>;
            if (opts == null) Fail("settings.json 校验失败：字段 reality-opts 必须是 JSON 对象");
            foreach (string key in opts.Keys)
            {
                if (!RealityKeys.Contains(key))
                    Fail("settings.json 校验失败：reality-opts 含不支持的字段");
            }
            if (!opts.ContainsKey("public-key"))
                Fail("settings.json 校验失败：reality-opts 缺少必需字段 public-key");

            string publicKey = opts["public-key"] as string;
            if (publicKey == null || !IsValidPublicKey(publicKey))
                Fail("settings.json 校验失败：字段 reality-opts 的 public-key 无效");

            Dictionary<string, object> result = new Dictionary<string, object>();
            result["public-key"] = publicKey;
            if (opts.ContainsKey("short-id"))
            {
                string shortId = opts["short-id"] as string;
                if (shortId == null || !IsValidShortId(shortId))
                    Fail("settings.json 校验失败：字段 reality-opts 的 short-id 无效");
                result["short-id"] = shortId;
            }
            return result;
        }

        private static void CheckName(Dictionary<string, object> node)
        {
            object value;
            if (node.TryGetValue("name", out value))
                CheckText(value, "name", 128);
        }

        private static void RequireKeys(Dictionary<string, object> node, HashSet<string> allowed, string[] required)
        {
            foreach (string key in node.Keys)
            {
                if (!allowed.Contains(key)) Fail("settings.json 校验失败：节点含不支持的字段");
            }
            for (int i = 0; i < required.Length; i++)
            {
                if (!node.ContainsKey(required[i]))
                    Fail("settings.json 校验失败：节点缺少必需字段 " + required[i]);
            }
        }

        private static string CheckText(object value, string field, int maxLen)
        {
            string text = value as string;
            if (text == null) Fail("settings.json 校验失败：字段 " + field + " 必须是字符串");
            if (text.Length == 0) Fail("settings.json 校验失败：字段 " + field + " 不能为空");
            if (CodePointCount(text) > maxLen)
                Fail("settings.json 校验失败：字段 " + field + " 过长");
            if (HasControl(text))
                Fail("settings.json 校验失败：字段 " + field + " 不能包含控制字符");
            return text;
        }

        private static string CheckInterface(object value)
        {
            string text = CheckText(value, "interface", 128);
            string trimmed = text.Trim();
            if (trimmed.Length == 0 || text != trimmed)
                Fail("settings.json 校验失败：字段 interface 不能为空白或带首尾空白");
            if (text == "." || text == "..")
                Fail("settings.json 校验失败：字段 interface 名称无效");
            if (text.IndexOf(',') >= 0)
                Fail("settings.json 校验失败：字段 interface 不能包含逗号");
            return text;
        }

        internal static string CheckExpectedExitIP(object value)
        {
            string text = value as string;
            if (text == null) Fail("settings.json 字段 expectedExitIP 必须是字符串");

            uint ipv4;
            if (TryParseIPv4(text, out ipv4) && IsPublicIPv4(ipv4)) return text;
            IPAddress ip;
            if (text.IndexOf(':') >= 0 && text.IndexOfAny(new[] {'%', '[', ']'}) < 0 &&
                IPAddress.TryParse(text, out ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 &&
                IsPublicIPv6(ip.GetAddressBytes())) return ip.ToString();
            throw new InvalidDataException("请在 settings.json 中将 expectedExitIP 设为已核实的公网出口 IP，不能使用示例保留地址。");
        }
        private static string CheckPublicIPv4(object value)
        {
            string text = value as string;
            uint address;
            if (text == null || !TryParseIPv4(text, out address) || !IsPublicIPv4(address))
                Fail("settings.json 校验失败：节点字段 server 必须是公网 IPv4 地址");
            return text;
        }

        private static int CheckPort(object value)
        {
            if (!(value is int)) Fail("settings.json 校验失败：字段 port 必须是整数");
            int port = (int)value;
            if (port < 1 || port > 65535)
                Fail("settings.json 校验失败：字段 port 必须在 1 到 65535 之间");
            return port;
        }

        private static bool IsTrue(object value)
        {
            return value is bool && (bool)value;
        }

        private static bool InvalidWindowsExe(string value, string basename, int minParts, out string parentName)
        {
            parentName = "";
            if (string.IsNullOrEmpty(value)) return true;
            char last = value[value.Length - 1];
            if (last == '\\' || last == '/') return true;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch < 32 || ch == 127) return true;
                if (ch == '*' || ch == '?' || ch == '"' || ch == '<' || ch == '>' || ch == '|')
                    return true;
            }
            if (value.Length < 3 || !IsAsciiLetter(value[0]) || value[1] != ':' ||
                (value[2] != '\\' && value[2] != '/'))
            {
                return true;
            }

            string[] rawParts = value.Substring(3).Split(new char[] { '\\', '/' });
            List<string> parts = new List<string>();
            for (int i = 0; i < rawParts.Length; i++)
            {
                string part = rawParts[i];
                if (part.Length == 0 || part == ".") continue;
                if (part == "..") return true;
                if (part.IndexOf(':') >= 0) return true;
                if (part[part.Length - 1] == ' ' || part[part.Length - 1] == '.') return true;
                parts.Add(part);
            }
            if (parts.Count == 0) return true;
            if (1 + parts.Count < minParts) return true;
            if (!string.Equals(parts[parts.Count - 1], basename, StringComparison.OrdinalIgnoreCase))
                return true;
            if (parts.Count >= 2) parentName = parts[parts.Count - 2];
            return false;
        }

        private static bool TryNormalizeUuid(string value, out string normalized)
        {
            normalized = null;
            if (value == null) return false;
            string hex = value.Replace("urn:", "").Replace("uuid:", "");
            int start = 0;
            int end = hex.Length;
            while (start < end && (hex[start] == '{' || hex[start] == '}')) start++;
            while (end > start && (hex[end - 1] == '{' || hex[end - 1] == '}')) end--;
            hex = hex.Substring(start, end - start).Replace("-", "");
            if (hex.Length != 32) return false;
            for (int i = 0; i < hex.Length; i++)
            {
                if (!IsHexDigit(hex[i])) return false;
            }
            hex = hex.ToLowerInvariant();
            normalized = hex.Substring(0, 8) + "-" + hex.Substring(8, 4) + "-" +
                hex.Substring(12, 4) + "-" + hex.Substring(16, 4) + "-" + hex.Substring(20, 12);
            return true;
        }

        private static bool IsValidPublicKey(string value)
        {
            if (value.Length < 1 || value.Length > 128) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') ||
                    (ch >= '0' && ch <= '9') || ch == '+' || ch == '/' ||
                    ch == '=' || ch == '_' || ch == '-')
                {
                    continue;
                }
                return false;
            }
            return true;
        }

        private static bool IsValidShortId(string value)
        {
            if (value.Length > 16 || (value.Length % 2) != 0) return false;
            for (int i = 0; i < value.Length; i++)
            {
                if (!IsHexDigit(value[i])) return false;
            }
            return true;
        }

        private static bool IsAsciiLetter(char ch)
        {
            return (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');
        }

        private static bool IsHexDigit(char ch)
        {
            return (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
        }

        private static int CodePointCount(string value)
        {
            int count = 0;
            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length &&
                    char.IsLowSurrogate(value[i + 1]))
                {
                    i++;
                }
                count++;
            }
            return count;
        }

        private static bool HasControl(string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch <= '\u001f' || ch == '\u007f') return true;
            }
            return false;
        }

        private static bool TryParseIPv4(string value, out uint address)
        {
            address = 0;
            if (string.IsNullOrEmpty(value)) return false;
            string[] parts = value.Split('.');
            if (parts.Length != 4) return false;
            uint result = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0 || part.Length > 3) return false;
                if (part.Length > 1 && part[0] == '0') return false;
                int number = 0;
                for (int j = 0; j < part.Length; j++)
                {
                    char ch = part[j];
                    if (ch < '0' || ch > '9') return false;
                    number = number * 10 + (ch - '0');
                }
                if (number > 255) return false;
                result = (result << 8) | (uint)number;
            }
            address = result;
            return true;
        }

        private static bool IsPublicIPv4(uint address)
        {
            int a = (int)((address >> 24) & 0xFF);
            int b = (int)((address >> 16) & 0xFF);
            int c = (int)((address >> 8) & 0xFF);
            if (a == 0 || a == 10 || a == 127) return false;
            if (a >= 224) return false;
            if (a == 100 && b >= 64 && b <= 127) return false;
            if (a == 169 && b == 254) return false;
            if (a == 172 && b >= 16 && b <= 31) return false;
            if (a == 192 && b == 0 && c == 0) return false;
            if (a == 192 && b == 0 && c == 2) return false;
            if (a == 192 && b == 88 && c == 99) return false;
            if (a == 192 && b == 168) return false;
            if (a == 198 && (b == 18 || b == 19)) return false;
            if (a == 198 && b == 51 && c == 100) return false;
            if (a == 203 && b == 0 && c == 113) return false;
            return true;
        }

        private static bool IsPublicIPv6(byte[] b)
        {
            // 0000::/8 covers unspecified, loopback, IPv4-mapped/compatible,
            // and well-known NAT64 prefixes; none are public unicast targets.
            if (b[0] == 0x00) return false;

            if (b[0] == 0x01 && b[1] == 0x00)
            {
                bool discard = true;
                for (int i = 2; i < 8; i++)
                {
                    if (b[i] != 0) { discard = false; break; }
                }
                if (discard) return false;
            }

            if (b[0] == 0x20 && b[1] == 0x01 && b[2] <= 0x01) return false;
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false;
            if (b[0] == 0x20 && b[1] == 0x02) return false;
            if (b[0] == 0x3F && b[1] == 0xFE) return false;
            if (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0) return false;
            if ((b[0] & 0xFE) == 0xFC) return false;
            if (b[0] == 0xFF) return false;
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return false;
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0) return false;
            return true;
        }

        private static void Fail(string message)
        {
            throw new InvalidDataException(message);
        }
    }
}
