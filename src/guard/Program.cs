using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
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
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 16;
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            string cfgPath = ArgValue(args, "--config") ?? GuardPaths.DefaultConfig;
            GuardConfig cfg;
            try { cfg = GuardConfig.Load(cfgPath); }
            catch (Exception ex) { GuardLog.Write("config load error: " + ex.Message); return 2; }
            bool hasUnblock = Array.IndexOf(args, "--unblock") >= 0;
            bool hasCheck = Array.IndexOf(args, "--check-once") >= 0;
            bool hasService = Array.IndexOf(args, "--service") >= 0;
            if (hasUnblock)
            {
                Firewall.RemoveBlock(cfg);
                GuardLog.Write("unblock requested by command line");
                return 0;
            }
            if (hasCheck)
            {
                GuardHealth h = HealthChecker.Check(cfg);
                string outPath = ArgValue(args, "--out") ?? Path.Combine(GuardPaths.AppData, "check-once.json");
                File.WriteAllText(outPath, new JavaScriptSerializer().Serialize(h), new UTF8Encoding(false));
                return h.healthy ? 0 : 3;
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
            Application.Run(new TrayContext(cfg));
            return 0;
        }
    }
}
