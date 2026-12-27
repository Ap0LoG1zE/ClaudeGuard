using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    // JavaScriptSerializer on its own silently accepts repeated keys and non-JSON literals.
    internal sealed class StrictJson
    {
        private static readonly Regex Token = new Regex(
            @"\G[ \r\n\t]*(?<t>""(?:[^""\\\x00-\x1f]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*""|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[Ee][+-]?[0-9]+)?|true|false|null|[{}\[\]:,])",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private string input;
        private int pos;

        internal static object Parse(string json)
        {
            if (json == null || json.Length > 65536) throw Error();
            var reader = new StrictJson { input = json };
            object result = reader.Value(reader.Next(), 0);
            if (json.Substring(reader.pos).Trim(' ', '\r', '\n', '\t').Length != 0) throw Error();
            return result;
        }

        private static InvalidDataException Error()
        {
            return new InvalidDataException("JSON 格式错误、字段重复或内容过长。");
        }

        private string Next()
        {
            var match = Token.Match(input, pos);
            if (!match.Success) throw Error();
            pos += match.Length;
            return match.Groups["t"].Value;
        }

        private object Value(string token, int depth)
        {
            if (depth > 16) throw Error();
            if (token == "{")
            {
                var fields = new Dictionary<string, object>(StringComparer.Ordinal);
                string key = Next();
                if (key == "}") return fields;
                while (true)
                {
                    if (key[0] != '"') throw Error();
                    key = serializer.Deserialize<string>(key);
                    if (fields.ContainsKey(key) || Next() != ":") throw Error();
                    fields.Add(key, Value(Next(), depth + 1));
                    string end = Next();
                    if (end == "}") return fields;
                    if (end != ",") throw Error();
                    key = Next();
                }
            }
            if (token == "[")
            {
                var list = new List<object>();
                string first = Next();
                if (first == "]") return list.ToArray();
                while (true)
                {
                    list.Add(Value(first, depth + 1));
                    string end = Next();
                    if (end == "]") return list.ToArray();
                    if (end != ",") throw Error();
                    first = Next();
                }
            }
            if (token[0] == '"') return serializer.Deserialize<string>(token);
            if (token == "true") return true;
            if (token == "false") return false;
            if (token == "null") return null;
            int number;
            if (!Int32.TryParse(token, out number)) throw Error();
            return number;
        }
    }
}
