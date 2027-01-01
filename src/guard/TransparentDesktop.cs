using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Security.Principal;

namespace ClaudeGuard
{
    internal static class TransparentDesktop
    {
        internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        internal static readonly string Root = GuardPaths.PortableRuntime ?? Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "ClaudeGuard", "Transparent");

        internal static string Read(string file)
        {
            using (var stream = File.OpenRead(file))
            {
                if (stream.Length > 65536) throw new InvalidDataException("配置文件过大。");
                using (var reader = new StreamReader(stream, Utf8, false))
                    return reader.ReadToEnd().TrimStart('\uFEFF');
            }
        }

        internal static string Rules(TransparentConfig cfg)
        {
            if (cfg.HasExtras && cfg.ExtraPaths.Length == 0) throw new InvalidDataException("附加程序未完成识别。");
            return RulesFor(cfg, cfg.ExtraPaths);
        }

        internal static string RulesFor(TransparentConfig cfg, string[] paths, string desktop = null)
        {
            return new JavaScriptSerializer().Serialize(new {
                // A Guard launched by a protected client must not feed its upstream
                // socket back into its own SOCKS listener via includeChildren.
                logLevel = "Warning", bypassLan = false, excludes = new[] { Path.GetFullPath(cfg.Core) },
                proxies = new[] { new {
                    appNames = new[] {desktop ?? cfg.Desktop}.Concat(paths).ToArray(), includeChildren = true,
                    socks5ProxyEndpoint = "127.0.0.1:" + cfg.Port, socks5Transport = "TCP",
                    supportedProtocols = new[] {"TCP", "UDP"},
                    supportedAddressFamilies = new[] {"IPv4", "IPv6"}
                }}
            });
        }

        internal static bool Equal(object left, object right)
        {
            var a = left as Dictionary<string,object>;
            var b = right as Dictionary<string,object>;
            if (a != null && b != null)
                return a.Count == b.Count && a.All(k => b.ContainsKey(k.Key) && Equal(k.Value,b[k.Key]));
            var x = left as object[];
            var y = right as object[];
            if (x != null && y != null)
                return x.Length == y.Length && x.Zip(y, Equal).All(ok => ok);
            return Object.Equals(left, right);
        }

        internal static bool Admin()
        {
            return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        }

        internal static void Prepare(TransparentConfig cfg)
        {
            if (!File.Exists(cfg.Desktop)) throw new InvalidDataException("请检查 Desktop 路径。");
            Directory.CreateDirectory(Root);
            var policy = Path.Combine(Root, "app-config.json");
            if (File.Exists(policy)) File.Delete(policy);
            using (var stream = new FileStream(policy, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream, Utf8)) writer.Write(Rules(cfg));
        }

        internal static int Run(string[] args)
        {
            string action = args.Length > 1 ? args[1] : "";
            string config = null, output = null, message;
            int code = 0;
            try
            {
                for (int i = 2; i < args.Length; i += 2)
                {
                    if (i + 1 == args.Length) return 2;
                    if (args[i] == "--config" && config == null) config = args[i+1];
                    else if (args[i] == "--out" && output == null) output = args[i+1];
                    else return 2;
                }
                if (!new[] {"validate","prepare","check","start","audit-locks","install-locks","audit-loopback"}.Contains(action)) return 2;
                var cfg = TransparentConfig.Parse(Read(config ?? Path.Combine(Root,"settings.json")));
                message = "离线配置校验通过。未检查安装、服务、网络或出口。";
                if (action != "validate")
                {
                    if (Admin()) throw new InvalidDataException("请用普通用户运行。");
                    CodexPackage.Discover(cfg);
                    if (action == "audit-locks" || action == "install-locks")
                        message = DesktopUpdate.CheckLocks(cfg, action == "install-locks");
                    else if (action == "audit-loopback")
                    {
                        LoopbackPolicy.Verify(cfg);
                        message = "WFP 路径及程序包规则核对通过，端口 " + cfg.Port + "。";
                    }
                    else if (action == "prepare")
                    {
                        Prepare(cfg);
                        message = "已生成 app-config.json，未修改服务。";
                    }
                    else
                    {
                        if (action == "start")
                        {
                            string attempted = null;
                            LoopbackPolicy.Ensure(cfg, ref attempted);
                        }
                        TransparentSession.Run(cfg, action == "check");
                        message = action == "check" ? "服务、监听端口、环境和代理出口检查通过。" : "防护已退出。";
                    }
                }
            }
            catch (InvalidDataException e) { code = 2; message = e.Message; }
            catch (Exception) { code = 2; message = "操作失败，请检查配置、文件权限和依赖。"; }
            if (output == null)
                MessageBox.Show(message, "ClaudeGuard", MessageBoxButtons.OK,
                    code == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            else if (!String.Equals(Path.GetFileName(output), "app-config.json", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
                    using (var writer = new StreamWriter(stream, Utf8)) writer.WriteLine(message);
                }
                catch { return 3; }
            }
            return code;
        }
    }
}
