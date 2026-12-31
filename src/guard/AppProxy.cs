using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    internal static class AppProxy
    {
        internal const string Loopback = "localhost,127.0.0.1,::1";
        internal static string Endpoint(int port) { return "http://127.0.0.1:" + port; }

        // Only validated loopback values are accepted. Never import arbitrary environment keys.
        internal static void EnsureProfiles(string root, TransparentConfig cfg)
        {
            var apps = new Dictionary<string,object>();
            var env = new Dictionary<string,string> {
                { "HTTP_PROXY", Endpoint(cfg.Port) }, { "HTTPS_PROXY", Endpoint(cfg.Port) },
                { "NO_PROXY", Loopback }
            };
            apps[cfg.Desktop] = env;
            foreach (string path in cfg.ExtraPaths) apps[path] = env;
            string expected = new JavaScriptSerializer().Serialize(apps);
            string file = Path.Combine(root, "app-env.json");
            if (File.Exists(file) && new FileInfo(file).Length <= 65536 && File.ReadAllText(file) == expected) return;
            string tmp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, expected, TransparentDesktop.Utf8);
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
            }
            finally { File.Delete(tmp); }
        }

        internal static int LaunchPort(TransparentConfig cfg, string exe)
        {
            EnsureProfiles(TransparentDesktop.Root, cfg);
            var apps = StrictJson.Parse(TransparentDesktop.Read(Path.Combine(TransparentDesktop.Root, "app-env.json"))) as Dictionary<string,object>;
            object item;
            if (apps == null || !apps.TryGetValue(exe, out item)) throw new InvalidDataException("未找到应用代理配置。");
            var env = item as Dictionary<string,object>;
            if (env == null || env.Count != 3 || !Equals(env["HTTP_PROXY"],Endpoint(cfg.Port)) ||
                !Equals(env["HTTPS_PROXY"],Endpoint(cfg.Port)) || !Equals(env["NO_PROXY"],Loopback))
                throw new InvalidDataException("应用代理配置不匹配。");
            return cfg.Port;
        }

        internal static void Sync(TransparentConfig cfg)
        {
            EnsureProfiles(TransparentDesktop.Root, cfg);
            if (cfg.ProtectCodex)
            {
                string codex = Environment.GetEnvironmentVariable("CODEX_HOME");
                if (String.IsNullOrWhiteSpace(codex))
                    codex = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
                try
                {
                    if (!Path.IsPathRooted(codex) || codex.StartsWith(@"\\") || Path.GetPathRoot(codex).Length != 3)
                        throw new InvalidDataException();
                    CodexEnvironment.Update(Path.Combine(codex, "config.toml"), cfg.Port);
                }
                catch (Exception ex)
                {
                    GuardLog.Write("Codex shell proxy settings: " + ex.GetType().Name);
                    throw new InvalidDataException("无法同步 Codex 用户 config.toml，请检查 shell_environment_policy.set 写法和写入权限。");
                }
            }
            if (!cfg.ProtectClaudeCode) return;
            string home = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (String.IsNullOrEmpty(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            try
            {
                if (!Path.IsPathRooted(home) || home.StartsWith(@"\\") || Path.GetPathRoot(home).Length != 3)
                    throw new InvalidDataException();
                Update(Path.Combine(home, "settings.json"), cfg.Port);
            }
            catch (Exception ex)
            {
                GuardLog.Write("Claude Code proxy settings: " + ex.GetType().Name);
                throw new InvalidDataException("无法同步 Claude Code 的 settings.json，请检查文件格式和写入权限。");
            }
        }

        internal static void Update(string path, int port)
        {
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            bool exists = File.Exists(path);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                (exists && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException();
            var utf8 = new UTF8Encoding(false, true);
            string original = exists ? File.ReadAllText(path, utf8) : "{}";
            var root = StrictJson.Parse(original) as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException();
            object current;
            if (!root.TryGetValue("env", out current)) root["env"] = current = new Dictionary<string, object>();
            var env = current as Dictionary<string, object>;
            if (env == null) throw new InvalidDataException();
            string endpoint = Endpoint(port);
            bool changed = false;
            foreach (string key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "ALL_PROXY" })
            {
                foreach (string alias in env.Keys.Where(k => k != key && k.Equals(key, StringComparison.OrdinalIgnoreCase)).ToArray())
                    changed |= env.Remove(alias);
                if (key == "ALL_PROXY") { changed |= env.Remove(key); continue; }
                string value = key == "NO_PROXY" ? Loopback : endpoint;
                if (env.TryGetValue(key, out current) && value == current as string) continue;
                env[key] = value;
                changed = true;
            }
            if (!changed) return;
            string json = new JavaScriptSerializer().Serialize(root);
            StrictJson.Parse(json);
            ReplaceSettings(path, exists, original, json, utf8);
        }

        internal static void ReplaceSettings(string path, bool exists, string original, string updated, Encoding utf8)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, updated, utf8);
                if (!exists) File.Move(tmp, path);
                else
                {
                    if (File.ReadAllText(path, utf8) != original) throw new IOException();
                    string backup = path + ".before-claudeguard.bak";
                    File.Replace(tmp, path, File.Exists(backup) ? null : backup);
                }
            }
            finally { File.Delete(tmp); }
        }
    }
}
