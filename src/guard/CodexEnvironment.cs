using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeGuard
{
    // Codex applies these to shell commands. Desktop and CLI networking still
    // require the launch environment, even when the table is present.
    internal static class CodexEnvironment
    {
        const string Parent = "shell_environment_policy";
        const string Table = Parent + ".set";
        const string Value = @"(?:""(?:[^""\\]|\\.)*""|'[^']*')";
        const string Key = @"(?:[A-Za-z0-9_-]+|""[^""\\]+""|'[^']+')";
        static readonly Regex Pair = new Regex(@"^\s*(?<key>" + Key + @")\s*=\s*" + Value + @"\s*(?<note>#.*)?$");
        static readonly Regex Inline = new Regex(@"\G\s*(?<pair>" + Key + @"\s*=\s*" + Value + @")\s*(?:,|$)");

        static string Merge(IEnumerable<string> lines, int port, string separator)
        {
            var result = new List<string>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] wanted = { "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY" };
            foreach (string line in lines)
            {
                if (line.Trim().Length == 0 || line.TrimStart().StartsWith("#")) { result.Add(line); continue; }
                var match = Pair.Match(line);
                if (!match.Success) throw new InvalidDataException();
                string key = match.Groups["key"].Value.Trim('\'','"').ToUpperInvariant();
                if (!wanted.Contains(key) && key != "ALL_PROXY") { result.Add(line); continue; }
                if (!keys.Add(key)) throw new InvalidDataException();
                string note = match.Groups["note"].Value;
                if (key == "ALL_PROXY") { if (note.Length > 0) result.Add(note); continue; }
                result.Add(Setting(key,port) + (note.Length == 0 ? "" : " " + note));
            }
            foreach (string key in wanted) if (!keys.Contains(key)) result.Add(Setting(key,port));
            return String.Join(separator,result);
        }

        static string Setting(string key, int port)
        {
            return key + " = \"" + (key == "NO_PROXY" ? AppProxy.Loopback : AppProxy.Endpoint(port)) + "\"";
        }

        // Track multiline values across lines so a header inside a prompt is never edited.
        static bool Multiline(string line, ref char block)
        {
            bool spans = block != '\0';
            char quote = block;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quote == '\0')
                {
                    if (c == '#') break;
                    if (c != '"' && c != '\'') continue;
                    quote = c;
                    if (i + 2 < line.Length && line[i+1] == c && line[i+2] == c)
                    {
                        block = c;
                        spans = true;
                        i += 2;
                    }
                    continue;
                }
                if (quote == '"' && c == '\\') { i++; continue; }
                if (c != quote) continue;
                if (block != '\0')
                {
                    int end = i + 1;
                    while (end < line.Length && line[end] == c) end++;
                    int count = end - i;
                    i = end - 1;
                    if (count < 3) continue;
                    if (count > 5) throw new InvalidDataException();
                    block = '\0';
                }
                quote = '\0';
            }
            if (quote != block) throw new InvalidDataException();
            return spans;
        }

        internal static string Patch(string text, int port)
        {
            // Reject ambiguous forms without touching the user's file.
            if (text.IndexOf('\0') >= 0)
                throw new InvalidDataException();
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Replace("\r\n","\n").Split('\n').ToList();
            char block = '\0';
            string section = "";
            int start = -1, end = -1, inline = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i].Trim();
                bool continuation = block != '\0';
                if (Multiline(lines[i], ref block))
                {
                    if (!continuation && (section == Table ||
                        (section == Parent && Regex.IsMatch(line, @"^['""]?set['""]?\s*[.=]")) ||
                        (section == "" && Regex.IsMatch(line, @"^['""]?shell_environment_policy['""]?\s*[.=]"))))
                        throw new InvalidDataException();
                    continue;
                }
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("["))
                {
                    if (section == Table) end = i;
                    section = Regex.Replace(line.Split('#')[0].Trim(), @"[\s""']", "");
                    if (section == "[" + Table + "]")
                    {
                        if (start >= 0) throw new InvalidDataException();
                        section = Table;
                        start = i + 1;
                    }
                    else if (section == "[" + Parent + "]") section = Parent;
                    else if (section.StartsWith("[" + Table + ".") || section.StartsWith("[[" + Parent))
                        throw new InvalidDataException();
                    continue;
                }
                if (section == "" && Regex.IsMatch(line, @"^['""]?shell_environment_policy['""]?\s*[.=]"))
                    throw new InvalidDataException();
                if (section == Parent && Regex.IsMatch(line, @"^['""]?set['""]?\s*[.=]"))
                {
                    if (inline >= 0) throw new InvalidDataException();
                    inline = i;
                }
            }
            if (block != '\0') throw new InvalidDataException();
            if (inline >= 0)
            {
                var m = Regex.Match(lines[inline], @"^(?<head>\s*['""]?set['""]?\s*=\s*)\{(?<body>.*)\}(?<tail>\s*(?:#.*)?)$");
                if (!m.Success || start >= 0) throw new InvalidDataException();
                string body = m.Groups["body"].Value.Trim();
                var pairs = new List<string>();
                for (int n=0; n<body.Length;)
                {
                    var pair = Inline.Match(body,n);
                    if (!pair.Success) throw new InvalidDataException();
                    pairs.Add(pair.Groups["pair"].Value);
                    n += pair.Length;
                }
                lines[inline] = m.Groups["head"].Value + "{ " + Merge(pairs,port,", ") + " }" + m.Groups["tail"].Value;
            }
            else if (start < 0)
            {
                return text + (text.Length == 0 || text.EndsWith("\n") ? "" : nl) +
                    "[" + Table + "]" + nl + Merge(new string[0],port,nl) + nl;
            }
            else
            {
                if (end < 0) end = lines.Count;
                while (end > start && lines[end-1].Trim().Length == 0) end--;
                string merged = Merge(lines.GetRange(start,end-start),port,nl);
                lines.RemoveRange(start,end-start);
                lines.Insert(start,merged);
            }
            return String.Join(nl, lines);
        }

        internal static void Update(string path, int port)
        {
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            bool exists = File.Exists(path);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                (exists && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException();
            byte[] bytes = exists ? File.ReadAllBytes(path) : new byte[0];
            bool bom = bytes.Length >= 3 && bytes[0]==239 && bytes[1]==187 && bytes[2]==191;
            var utf8 = new UTF8Encoding(bom,true);
            string original = utf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            string updated = Patch(original,port);
            if (original == updated) return;
            if (Patch(updated,port) != updated) throw new InvalidDataException();
            AppProxy.ReplaceSettings(path,exists,original,updated,utf8);
        }
    }
}
