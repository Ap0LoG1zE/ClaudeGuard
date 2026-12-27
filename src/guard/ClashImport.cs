using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    internal static class ClashImport
    {
        private static readonly string[] KeyOrder = {
            "name", "type", "server", "port", "cipher", "password", "udp"
        };
        private static readonly HashSet<string> ProxyKeys =
            new HashSet<string>(KeyOrder, StringComparer.Ordinal);

        internal static List<Dictionary<string, object>> Read(string yaml)
        {
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(yaml)) return result;
            if (yaml[0] == '\uFEFF') yaml = yaml.Substring(1);
            string[] lines = yaml.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            bool seenProxies = false;
            bool inProxies = false;
            int itemIndent = -1;
            int fieldIndent = -1;
            Dictionary<string, object> current = null;
            bool currentValid = false;

            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex];
                int first = 0;
                while (first < line.Length && (line[first] == ' ' || line[first] == '\t')) first++;
                if (first == line.Length || line[first] == '#') continue;
                bool tabIndent = false;
                for (int i = 0; i < first; i++)
                {
                    if (line[i] == '\t') { tabIndent = true; break; }
                }
                if (tabIndent)
                {
                    if (current != null) currentValid = false;
                    continue;
                }
                int indent = first;
                string content = line.Substring(first);

                if (inProxies)
                {
                    bool isDash = content[0] == '-' &&
                        (content.Length == 1 || content[1] == ' ' || content[1] == '\t');
                    if (isDash)
                    {
                        if (itemIndent < 0) itemIndent = indent;
                        if (indent == itemIndent)
                        {
                            Finish(result, current, currentValid);
                            current = new Dictionary<string, object>(StringComparer.Ordinal);
                            currentValid = true;
                            fieldIndent = -1;
                            StartItem(content, indent, current, ref currentValid, ref fieldIndent);
                            continue;
                        }
                        if (indent > itemIndent)
                        {
                            currentValid = false;
                            continue;
                        }
                    }
                    else
                    {
                        if (itemIndent < 0)
                        {
                            if (indent != 0) continue;
                        }
                        else if (indent > itemIndent)
                        {
                            if (current == null) continue;
                            if (currentValid && indent == fieldIndent)
                                AddField(content, current, ref currentValid);
                            else
                                currentValid = false;
                            continue;
                        }
                    }
                    Finish(result, current, currentValid);
                    current = null;
                    currentValid = false;
                    inProxies = false;
                    itemIndent = -1;
                    fieldIndent = -1;
                }

                if (indent == 0)
                {
                    string key;
                    string raw;
                    if (TrySplitField(content, out key, out raw) && key == "proxies")
                    {
                        if (seenProxies)
                        {
                            result.Clear();
                            return result;
                        }
                        seenProxies = true;
                        string rest = TrimAscii(raw);
                        if (rest.Length == 0 || rest[0] == '#')
                        {
                            inProxies = true;
                            itemIndent = -1;
                            fieldIndent = -1;
                            current = null;
                            currentValid = false;
                        }
                    }
                }
            }
            Finish(result, current, currentValid);
            return result;
        }

        private static void StartItem(string content, int indent,
            Dictionary<string, object> current, ref bool valid, ref int fieldIndent)
        {
            int offset = 1;
            while (offset < content.Length && (content[offset] == ' ' || content[offset] == '\t')) offset++;
            if (offset >= content.Length)
            {
                valid = false;
                return;
            }
            fieldIndent = indent + offset;
            string key;
            object value;
            if (!TryParseField(content.Substring(offset), out key, out value) || key != "name")
            {
                valid = false;
                return;
            }
            current.Add("name", value);
        }

        private static void AddField(string content, Dictionary<string, object> current, ref bool valid)
        {
            string key;
            object value;
            if (!TryParseField(content, out key, out value) ||
                !ProxyKeys.Contains(key) || current.ContainsKey(key))
            {
                valid = false;
                return;
            }
            current.Add(key, value);
        }

        private static void Finish(List<Dictionary<string, object>> result,
            Dictionary<string, object> fields, bool valid)
        {
            if (!valid || fields == null || fields.Count != KeyOrder.Length) return;
            for (int i = 0; i < KeyOrder.Length; i++)
            {
                if (!fields.ContainsKey(KeyOrder[i])) return;
            }

            Dictionary<string, object> node = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < KeyOrder.Length; i++)
            {
                node[KeyOrder[i]] = fields[KeyOrder[i]];
            }
            if (!Validate(node)) return;
            result.Add(node);
        }

        private static bool Validate(Dictionary<string, object> node)
        {
            Dictionary<string, object> settings = new Dictionary<string, object>();
            settings["desktop"] = "C:\\Synthetic\\Claude\\claude.exe";
            settings["core"] = "C:\\Synthetic\\ClaudeGuard\\mihomo.exe";
            settings["interface"] = "Synthetic";
            settings["port"] = 19981;
            settings["expectedExitIP"] = "8.8.8.8";
            settings["node"] = node;
            try
            {
                string json = new JavaScriptSerializer().Serialize(settings);
                TransparentConfig.Parse(json);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryParseField(string text, out string key, out object value)
        {
            key = null;
            value = null;
            string raw;
            if (!TrySplitField(text, out key, out raw)) return false;
            string scalar;
            bool quoted;
            if (!TryParseScalar(raw, out scalar, out quoted)) return false;

            if (key == "port")
            {
                int port;
                if (quoted || !TryParsePort(scalar, out port)) return false;
                value = port;
                return true;
            }
            if (key == "udp")
            {
                if (quoted) return false;
                if (scalar == "true") { value = true; return true; }
                if (scalar == "false") { value = false; return true; }
                return false;
            }
            if (!quoted && LooksLikeNonString(scalar)) return false;
            value = scalar;
            return true;
        }

        private static bool TrySplitField(string text, out string key, out string raw)
        {
            key = null;
            raw = null;
            int colon = text.IndexOf(':');
            if (colon <= 0) return false;
            string keyText = text.Substring(0, colon);
            for (int i = 0; i < keyText.Length; i++)
            {
                char ch = keyText[i];
                if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                      (ch >= '0' && ch <= '9') || ch == '-')) return false;
            }
            if (colon + 1 < text.Length)
            {
                char next = text[colon + 1];
                if (next != ' ' && next != '\t') return false;
            }
            key = keyText;
            raw = text.Substring(colon + 1);
            return true;
        }

        private static bool TryParseScalar(string raw, out string value, out bool quoted)
        {
            value = null;
            quoted = false;
            int start = 0;
            while (start < raw.Length && (raw[start] == ' ' || raw[start] == '\t')) start++;
            if (start >= raw.Length) return false;
            string text = raw.Substring(start);

            if (text[0] == '\'' || text[0] == '"')
            {
                int consumed;
                if (!TryParseQuoted(text, out value, out consumed) || !OnlyComment(text, consumed))
                    return false;
                quoted = true;
                return true;
            }

            int end = text.Length;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '#' && (i == 0 || text[i - 1] == ' ' || text[i - 1] == '\t'))
                {
                    end = i;
                    break;
                }
                if (ch == ':' && i + 1 < text.Length &&
                    (text[i + 1] == ' ' || text[i + 1] == '\t')) return false;
            }
            value = TrimAscii(text.Substring(0, end));
            if (value.Length == 0) return false;
            char first = value[0];
            if (first == '&' || first == '*' || first == '!' || first == '|' || first == '>' ||
                first == '{' || first == '[' || first == '}' || first == ']' || first == ',' ||
                first == '%' || first == '@' || first == '`') return false;
            if ((first == '-' || first == '?' || first == ':') &&
                (value.Length == 1 || value[1] == ' ' || value[1] == '\t')) return false;
            return true;
        }

        private static bool TryParseQuoted(string text, out string value, out int consumed)
        {
            value = null;
            consumed = 0;
            StringBuilder sb = new StringBuilder();
            int i = 1;
            if (text[0] == '\'')
            {
                while (i < text.Length)
                {
                    char ch = text[i++];
                    if (ch == '\'')
                    {
                        if (i < text.Length && text[i] == '\'')
                        {
                            sb.Append('\'');
                            i++;
                        }
                        else
                        {
                            value = sb.ToString();
                            consumed = i;
                            return true;
                        }
                    }
                    else sb.Append(ch);
                }
                return false;
            }

            while (i < text.Length)
            {
                char ch = text[i++];
                if (ch == '"')
                {
                    value = sb.ToString();
                    consumed = i;
                    return true;
                }
                if (ch != '\\')
                {
                    sb.Append(ch);
                    continue;
                }
                if (i >= text.Length) return false;
                char esc = text[i++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        int code;
                        if (!TryHex(text, i, 4, out code)) return false;
                        i += 4;
                        if (code >= 0xD800 && code <= 0xDBFF)
                        {
                            if (i + 6 > text.Length || text[i] != '\\' || text[i + 1] != 'u')
                                return false;
                            int low;
                            if (!TryHex(text, i + 2, 4, out low) || low < 0xDC00 || low > 0xDFFF)
                                return false;
                            sb.Append((char)code);
                            sb.Append((char)low);
                            i += 6;
                        }
                        else if (code >= 0xDC00 && code <= 0xDFFF)
                        {
                            return false;
                        }
                        else sb.Append((char)code);
                        break;
                    default:
                        return false;
                }
            }
            return false;
        }

        private static bool OnlyComment(string text, int consumed)
        {
            if (consumed >= text.Length) return true;
            if (text[consumed] != ' ' && text[consumed] != '\t') return false;
            int i = consumed;
            while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
            return i == text.Length || text[i] == '#';
        }

        private static bool TryHex(string text, int start, int length, out int value)
        {
            value = 0;
            if (start < 0 || start + length > text.Length) return false;
            for (int i = 0; i < length; i++)
            {
                char ch = text[start + i];
                int digit;
                if (ch >= '0' && ch <= '9') digit = ch - '0';
                else if (ch >= 'a' && ch <= 'f') digit = ch - 'a' + 10;
                else if (ch >= 'A' && ch <= 'F') digit = ch - 'A' + 10;
                else return false;
                value = (value << 4) | digit;
            }
            return true;
        }

        private static bool TryParsePort(string text, out int port)
        {
            port = 0;
            if (text.Length == 0 || text.Length > 5 || text[0] == '0') return false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch < '0' || ch > '9') return false;
            }
            return Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port);
        }

        private static bool LooksLikeNonString(string text)
        {
            string lower = text.ToLowerInvariant();
            if (lower == "~" || lower == "null" || lower == "true" || lower == "false" ||
                lower == "yes" || lower == "no" || lower == "on" || lower == "off" ||
                lower == ".inf" || lower == "+.inf" || lower == "-.inf" || lower == ".nan")
                return true;
            if (text.Length > 2 && text[0] == '0' &&
                (text[1] == 'x' || text[1] == 'X' || text[1] == 'o' || text[1] == 'O' ||
                 text[1] == 'b' || text[1] == 'B'))
                return true;
            double number;
            return Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }

        private static string TrimAscii(string text)
        {
            int start = 0;
            int end = text.Length;
            while (start < end && (text[start] == ' ' || text[start] == '\t')) start++;
            while (end > start && (text[end - 1] == ' ' || text[end - 1] == '\t')) end--;
            return text.Substring(start, end - start);
        }
    }
}
