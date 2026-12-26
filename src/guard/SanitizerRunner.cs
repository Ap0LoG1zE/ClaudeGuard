using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ClaudeGuard
{
    public static class SanitizerRunner
    {
        public static string Dir(string sub) { return Path.Combine(GuardPaths.UserData, sub); }
        public static string Inbox { get { return Dir("inbox"); } }
        public static string Originals { get { return Dir("originals"); } }
        public static string Cleaned { get { return Dir("cleaned"); } }
        public static string Quarantine { get { return Dir("quarantine"); } }
        public static string Reports { get { return Dir("reports"); } }

        public static void EnsureDirs()
        {
            Directory.CreateDirectory(Inbox);
            Directory.CreateDirectory(Originals);
            Directory.CreateDirectory(Cleaned);
            Directory.CreateDirectory(Quarantine);
            Directory.CreateDirectory(Reports);
        }

        public static string Quote(string s) { return "\"" + s.Replace("\"", "\\\"") + "\""; }

        private static int RunPython(GuardConfig cfg, string args, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(cfg.pythonExe) || !File.Exists(cfg.pythonExe)) throw new FileNotFoundException("python executable not configured");
            if (string.IsNullOrWhiteSpace(cfg.sanitizerScript) || !File.Exists(cfg.sanitizerScript)) throw new FileNotFoundException("sanitizer script not configured");
            ProcessStartInfo psi = new ProcessStartInfo(cfg.pythonExe, Quote(cfg.sanitizerScript) + " " + args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            using (Process p = Process.Start(psi))
            {
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(2000); } catch { }
                    throw new TimeoutException("sanitizer timeout");
                }
                string err = errTask.Result;
                string stdout = outTask.Result;
                if (p.ExitCode != 0) throw new Exception("sanitizer exit=" + p.ExitCode + " " + err.Trim());
                return p.ExitCode;
            }
        }

        public static string RunManual(GuardConfig cfg, string[] files)
        {
            EnsureDirs();
            string manifest = Path.Combine(GuardPaths.AppData, "scrub-manifest.json");
            string report = Path.Combine(Reports, "manual-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["inputs"] = files;
            d["output_dir"] = Cleaned;
            File.WriteAllText(manifest, new JavaScriptSerializer().Serialize(d), new UTF8Encoding(false));
            RunPython(cfg, "scrub --manifest " + Quote(manifest) + " --json-out " + Quote(report) + " --output-dir " + Quote(Cleaned) +
                (cfg.allowUnsupportedPassThrough ? " --allow-unclean" : ""), 180000);
            string json = File.ReadAllText(report, Encoding.UTF8);
            Dictionary<string, object> summary = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            Dictionary<string, object> counts = (Dictionary<string, object>)summary["counts"];
            string unclean = counts.ContainsKey("unclean") && Convert.ToInt32(counts["unclean"]) > 0
                ? "\n其中 " + counts["unclean"] + " 个文件按“允许未支持格式原样传递”处理。" : "";
            return "已清理 " + counts["cleaned"] + " 个文件，隔离 " + counts["quarantined"] + " 个文件。" + unclean +
                "\n输出目录: " + Cleaned + "\n报告: " + report;
        }

        public static void InboxLoop(GuardConfig cfg, Func<bool> stopping)
        {
            EnsureDirs();
            if (string.IsNullOrWhiteSpace(cfg.pythonExe) || !File.Exists(cfg.pythonExe) ||
                string.IsNullOrWhiteSpace(cfg.sanitizerScript) || !File.Exists(cfg.sanitizerScript))
            {
                GuardLog.Write("inbox cleanup disabled: sanitizer pythonExe/sanitizerScript is not configured");
                return;
            }
            int sleep = Math.Max(1000, cfg.inboxPollMs);
            bool failing = false;
            while (!stopping())
            {
                try
                {
                    string report = Path.Combine(Reports, "inbox-last.json");
                    RunPython(cfg, "inbox --inbox " + Quote(Inbox) + " --originals " + Quote(Originals) +
                        " --cleaned " + Quote(Cleaned) + " --quarantine " + Quote(Quarantine) + " --json-out " + Quote(report) +
                        (cfg.allowUnsupportedPassThrough ? " --allow-unclean" : ""), 600000);
                    if (failing) { GuardLog.Write("inbox worker recovered"); failing = false; }
                    sleep = Math.Max(1000, cfg.inboxPollMs);
                }
                catch (Exception ex)
                {
                    if (!failing) { GuardLog.Write("inbox worker: " + ex.Message); failing = true; }
                    sleep = Math.Min(60000, Math.Max(1000, sleep * 2));
                }
                Thread.Sleep(sleep);
            }
        }
    }
}
