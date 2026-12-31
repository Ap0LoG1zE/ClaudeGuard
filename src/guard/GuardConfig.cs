using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    public class GuardConfig
    {
        public List<string> allowedCountries = new List<string> { "US" };
        public List<string> allowedRegions = new List<string> { "Oregon" };
        public bool expectedTimeZoneCheck = true;
        public string expectedTimeZoneId = "Pacific Standard Time";
        public string pythonExe = "";
        public string sanitizerScript = "";
        public bool allowUnsupportedPassThrough = false;

        public static GuardConfig Load(string path)
        {
            if (!File.Exists(path)) return new GuardConfig();
            string json = File.ReadAllText(path, Encoding.UTF8);
            GuardConfig cfg = new JavaScriptSerializer().Deserialize<GuardConfig>(json);
            if (cfg == null) cfg = new GuardConfig();
            if (cfg.allowedCountries == null) cfg.allowedCountries = new List<string>();
            if (cfg.allowedRegions == null) cfg.allowedRegions = new List<string>();
            // Upgrade portable users without rewriting their environment configuration.
            if (GuardPaths.PortableRuntime != null && string.IsNullOrWhiteSpace(cfg.pythonExe) &&
                string.IsNullOrWhiteSpace(cfg.sanitizerScript))
            {
                string cleaner = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Cleaner");
                string runtime = Path.Combine(cleaner, "python.exe");
                string script = Path.Combine(cleaner, "sanitize_uploads.py");
                if (File.Exists(runtime) && File.Exists(script))
                {
                    cfg.pythonExe = runtime;
                    cfg.sanitizerScript = script;
                }
            }
            return cfg;
        }
    }

    public static class GuardPaths
    {
        internal static string PortableRuntime
        {
            get
            {
                string root = AppDomain.CurrentDomain.BaseDirectory;
                return File.Exists(Path.Combine(root, "ClaudeGuard.portable"))
                    ? Path.Combine(root, "runtime") : null;
            }
        }

        public static string AppData
        {
            get
            {
                string portable = PortableRuntime;
                if (portable != null) { Directory.CreateDirectory(portable); return portable; }
                string over = Environment.GetEnvironmentVariable("CLAUDEGUARD_RUNTIME");
                if (!string.IsNullOrWhiteSpace(over)) { Directory.CreateDirectory(over); return over; }
                try
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                    DirectoryInfo parent = Directory.GetParent(baseDir);
                    if (parent != null &&
                        string.Equals(Path.GetFileName(baseDir), "bin", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(Path.Combine(parent.FullName, "scripts", "build.ps1")))
                    {
                        string p = Path.Combine(parent.FullName, "runtime");
                        Directory.CreateDirectory(p);
                        return p;
                    }
                }
                catch { }
                string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeGuard");
                Directory.CreateDirectory(local);
                return local;
            }
        }
        public static string DefaultConfig { get { return Path.Combine(AppData, "config.json"); } }
        public static string LogFile { get { return Path.Combine(AppData, "logs", "guard-" + DateTime.Now.ToString("yyyyMMdd") + ".log"); } }
        public static string UserData
        {
            get
            {
                string p = Path.Combine(AppData, "uploads");
                Directory.CreateDirectory(p);
                return p;
            }
        }
    }
}
