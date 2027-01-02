using System;
using System.Threading;
using System.Windows.Forms;

namespace ClaudeGuard
{
    public static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        internal const string ClaudeEvent = @"Local\ClaudeGuard.Launch.Claude";
        internal const string AntigravityEvent = @"Local\ClaudeGuard.Launch.Antigravity";
        internal const string CodexEvent = @"Local\ClaudeGuard.Launch.Codex";

        internal static string LaunchEvent(string[] args)
        {
            if (args.Length != 2 || args[0] != "--launch") return null;
            return args[1] == "claude" ? ClaudeEvent : args[1] == "codex" ? CodexEvent : args[1] == "antigravity" ? AntigravityEvent : null;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--transparent") return TransparentDesktop.Run(args);
            if (args.Length > 0 && (args[0] == "--sync-loopback" || args[0] == "--remove-loopback"))
                return LoopbackPolicy.Command(args);
            if (args.Length == 1 && args[0] == "--remove-code-gate") return CodeGate.Command();
            string launch = LaunchEvent(args);
            if (args.Length != 0 && launch == null) return 2;
            if (launch != null) GuardLog.CleanupOnStartup();
            try { GuardConfig.Load(GuardPaths.DefaultConfig); }
            catch (Exception ex) { GuardLog.Write("config load error: " + ex.Message); return 2; }
            SetProcessDPIAware();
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
                    if (launch != null)
                    {
                        for (int n = 0; n < 20; n++)
                        {
                            EventWaitHandle signal;
                            if (EventWaitHandle.TryOpenExisting(launch, out signal))
                            {
                                using (signal) signal.Set();
                                return 0;
                            }
                            Thread.Sleep(50);
                        }
                        MessageBox.Show("请先保存工作，退出旧版 Guard 后再使用专用快捷方式。", "ClaudeGuard");
                        return 2;
                    }
                    show.Set();
                    return 0;
                }
                using (var claude = new EventWaitHandle(false, EventResetMode.AutoReset, ClaudeEvent))
                using (var ag = new EventWaitHandle(false, EventResetMode.AutoReset, AntigravityEvent))
                using (var codex = new EventWaitHandle(false, EventResetMode.AutoReset, CodexEvent))
                {
                    var tray = new TrayContext(show);
                    tray.SetLaunchEvents(claude, codex, ag);
                    if (launch != null) (launch == ClaudeEvent ? claude : launch == CodexEvent ? codex : ag).Set();
                    tray.QueueStartup();
                    Application.Run(tray);
                }
            }
            return 0;
        }
    }
}
