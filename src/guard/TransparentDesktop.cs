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
        internal static readonly string Self = Application.ExecutablePath;
        internal static readonly string Root = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "ClaudeGuard", "Transparent");
        internal static readonly string Gate = Path.Combine(Root, "DesktopGate.exe");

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
            return new JavaScriptSerializer().Serialize(new {
                logLevel = "Warning", bypassLan = false, excludes = new string[0],
                proxies = new[] { new {
                    appNames = new[] {cfg.Desktop, Gate}, includeChildren = true,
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

        internal static int Child(string[] args)
        {
            try
            {
                if (Admin()) return 2;
                if (args[0] == "--cg-leaf" && args.Length == 3 &&
                    !String.Equals(Self, Gate, StringComparison.OrdinalIgnoreCase))
                    return TransparentProbe.Client(Int32.Parse(args[1]), Convert.FromBase64String(args[2]));
                if (!String.Equals(Self, Gate, StringComparison.OrdinalIgnoreCase) || args.Length != 4) return 2;
                string file = args[1], arguments;
                if (args[0] == "--cg-probe")
                {
                    if (Path.GetFileName(file).ToLowerInvariant() != "claudeguard.exe" ||
                        !File.ReadAllBytes(Self).SequenceEqual(File.ReadAllBytes(file))) return 2;
                    arguments = "--cg-leaf " + Int32.Parse(args[2]) + " " +
                        Convert.ToBase64String(Convert.FromBase64String(args[3]));
                }
                else if (args[0] == "--cg-desktop" && args[3] == "launch" &&
                         Path.GetFileName(file).ToLowerInvariant() == "claude.exe")
                    arguments = "--proxy-server=socks5://127.0.0.1:" + Int32.Parse(args[2]);
                else return 2;
                using (var p = Process.Start(new ProcessStartInfo(file, arguments) {
                    WorkingDirectory = Path.GetDirectoryName(file), UseShellExecute = false }))
                {
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch { return 1; }
        }

        internal static void EnsureGate(TransparentConfig cfg)
        {
            if (!Path.GetFileName(Self).Equals("ClaudeGuard.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请保留 ClaudeGuard.exe 文件名。");
            if (!File.Exists(cfg.Desktop)) throw new InvalidDataException("找不到 Claude Desktop。");
            Directory.CreateDirectory(Root);

            if (File.Exists(Gate) && new FileInfo(Gate).Length == new FileInfo(Self).Length &&
                File.ReadAllBytes(Gate).SequenceEqual(File.ReadAllBytes(Self))) return;
            var temp = Gate + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(Self, temp, false);
                if (File.Exists(Gate)) File.Replace(temp, Gate, null);
                else File.Move(temp, Gate);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static void Prepare(TransparentConfig cfg)
        {
            EnsureGate(cfg);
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
                if (!new[] {"validate","prepare","check","start"}.Contains(action)) return 2;
                var cfg = TransparentConfig.Parse(Read(config ?? Path.Combine(Root,"settings.json")));
                message = "离线配置校验通过。未检查安装、服务、网络或出口。";
                if (action != "validate")
                {
                    if (Admin()) throw new InvalidDataException("请用普通用户运行。");
                    if (action == "prepare")
                    {
                        Prepare(cfg);
                        message = "已生成 DesktopGate.exe 和 app-config.json，未修改服务。";
                    }
                    else
                    {
                        TransparentSession.Run(cfg, action == "check");
                        message = action == "check" ? "TCP、UDP 和出口检查通过。" : "受管会话已结束。";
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
