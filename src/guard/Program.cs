using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ClaudeGuard
{
    public static class Program
    {
        private static string ArgValue(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == name) return args[i + 1];
            return null;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (String.Equals(Path.GetFileName(Application.ExecutablePath), "DesktopGate.exe", StringComparison.OrdinalIgnoreCase))
                return args.Length == 0 ? 2 : TransparentDesktop.Child(args);
            if (Array.Exists(args, a => String.Equals(a, "--transparent", StringComparison.OrdinalIgnoreCase)))
                return args[0] == "--transparent" ? TransparentDesktop.Run(args) : 2;
            if (args.Length > 0 && args[0].StartsWith("--cg-", StringComparison.Ordinal)) return TransparentDesktop.Child(args);
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 16;
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            if (args.Length != 0) { try { GuardLog.CleanupOnStartup(); } catch { } }
            if (Array.IndexOf(args, "--start-stack") >= 0)
            {
                try
                {
                    string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                    string script = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "scripts", "start_stack.ps1"));
                    if (!File.Exists(script))
                    {
                        GuardLog.Write("start-stack script missing: " + script);
                        MessageBox.Show("找不到启动脚本。请从发布包解压后运行，并保留 scripts 文件夹与 ClaudeGuard.exe 的相对位置。", "ClaudeGuard", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return 4;
                    }
                    System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                    psi.FileName = ps;
                    psi.Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\" -LauncherPid " + System.Diagnostics.Process.GetCurrentProcess().Id;
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
                    System.Diagnostics.Process.Start(psi);
                    return 0;
                }
                catch (Exception ex) { GuardLog.Write("start-stack launcher error: " + ex.Message); return 5; }
            }
            string cfgPath = ArgValue(args, "--config") ?? GuardPaths.DefaultConfig;
            GuardConfig cfg;
            try { cfg = args.Length == 0 ? new GuardConfig() : GuardConfig.Load(cfgPath); }
            catch (Exception ex) { GuardLog.Write("config load error: " + ex.Message); return 2; }
            bool hasUnblock = Array.IndexOf(args, "--unblock") >= 0;
            bool hasDirectUnlock = Array.IndexOf(args, "--unlock-direct-lock") >= 0;
            bool hasApplyDirectLock = Array.IndexOf(args, "--apply-direct-lock") >= 0;
            bool hasCheck = Array.IndexOf(args, "--check-once") >= 0;
            bool hasService = Array.IndexOf(args, "--service") >= 0;
            if (hasApplyDirectLock)
            {
                bool ok = Firewall.ApplyDirectLock(cfg);
                GuardLog.Write("direct-lock apply requested: ok=" + ok + " targets=" + Firewall.DirectLockTargets(cfg).Count);
                return ok ? 0 : 1;
            }
            if (hasDirectUnlock)
            {
                Firewall.RemoveDirectLock(cfg);
                GuardLog.Write("direct-lock removal requested by command line");
                return 0;
            }
            if (hasUnblock)
            {
                bool ok = Firewall.RemoveBlock(cfg);
                GuardLog.Write("unblock requested by command line ok=" + ok);
                return ok ? 0 : 1;
            }
            if (hasCheck)
            {
                try
                {
                    GuardHealth h = HealthChecker.Check(cfg);
                    string outPath = ArgValue(args, "--out") ?? Path.Combine(GuardPaths.AppData, "check-once.json");
                    string outDir = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
                    File.WriteAllText(outPath, new JavaScriptSerializer().Serialize(h), new UTF8Encoding(false));
                    return h.healthy ? 0 : 3;
                }
                catch (Exception ex)
                {
                    GuardLog.Write("check-once failed: " + ex);
                    return 5;
                }
            }
            if (hasService)
            {
                GuardLog.Write("service mode starting; elevated=" + Elevation.IsElevated());
                GuardEngine eng = new GuardEngine(cfg);
                eng.Start();
                while (true) { System.Threading.Thread.Sleep(1000); }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { GuardLog.Write("ui exception: " + e.Exception.ToString()); };
            bool created = false;
            using (Mutex mutex = new Mutex(true, @"Local\ClaudeGuardTray", out created))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ClaudeGuardShowWindow"))
            {
                if (!created)
                {
                    show.Set();
                    return 0;
                }
                var tray = new TrayContext(cfg, args.Length == 0, show);
                tray.QueueStartup();
                Application.Run(tray);
            }
            return 0;
        }
    }
}
