using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ClaudeGuard
{
    // Read-only, name-addressed INetFwPolicy2 checks. The full PowerShell
    // audit remains the authority for uncommon rule fields; this watch only
    // detects loss of the already verified local locks while a session runs.
    internal sealed class FirewallWatch : IDisposable
    {
        internal const int PollMilliseconds = 250;
        internal const int HealthTimeoutMilliseconds = 2500;
        readonly Dictionary<string, string> rules;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Thread thread;
        long startedAt;
        long lastSuccess;
        volatile string failure;
        int disposed;

        internal FirewallWatch(TransparentConfig cfg)
        {
            rules = RequiredRules(cfg);
        }

        // Same executable inventory and deterministic names as InstallLocks.
        // Stale rules from older versions are deliberately not watched.
        internal static Dictionary<string, string> RequiredRules(TransparentConfig cfg)
        {
            if (cfg == null) throw new InvalidDataException("缺少透明会话配置。");
            string folder = Path.GetDirectoryName(cfg.Desktop);
            if (String.IsNullOrEmpty(folder)) throw new InvalidDataException("缺少 Desktop 安装目录。");
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Add(result, cfg.Desktop);
            foreach (string target in Directory.GetFiles(folder, "*.exe", SearchOption.AllDirectories)) Add(result, target);
            foreach (string target in cfg.ExtraPaths) Add(result, target);
            return result;
        }

        internal static string LockRuleName(string path)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes("direct-lock:" + path.ToLowerInvariant()));
                return "ClaudeGuard-Lock-" + BitConverter.ToString(h, 0, 5).Replace("-", "");
            }
        }

        static void Add(Dictionary<string, string> result, string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new InvalidDataException("封锁目标路径为空。");
            string name = LockRuleName(path);
            string previous;
            if (result.TryGetValue(name, out previous))
            {
                if (!String.Equals(previous, path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("常驻封锁规则名称冲突。");
                return;
            }
            result.Add(name, path);
        }

        internal void Start()
        {
            if (thread != null) throw new InvalidOperationException("firewall watch already started");
            if (disposed != 0) throw new ObjectDisposedException("FirewallWatch");
            Interlocked.Exchange(ref lastSuccess, 0);
            startedAt = Stopwatch.GetTimestamp();
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "ClaudeGuard firewall watch";
            thread.Start();
            // Never report readiness before a successful initial read.
            while (Interlocked.Read(ref lastSuccess) == 0)
            {
                EnsureHealthy();
                Thread.Sleep(15);
            }
            EnsureHealthy();
        }

        void Run()
        {
            try
            {
                Type type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                if (type == null) throw new InvalidDataException("Windows 防火墙策略接口不可用。");
                object policy = Activator.CreateInstance(type);
                if (policy == null) throw new InvalidDataException("无法读取 Windows 防火墙策略。");
                while (!stop.WaitOne(0))
                {
                    try { Probe(policy, rules); }
                    catch (Exception error)
                    {
                        Fail(error);
                        return;
                    }
                    Interlocked.Exchange(ref lastSuccess, Stopwatch.GetTimestamp());
                    if (stop.WaitOne(PollMilliseconds)) return;
                }
            }
            catch (Exception error)
            {
                if (!stop.WaitOne(0)) Fail(error);
            }
        }

        static void Probe(object instance, Dictionary<string, string> expected)
        {
            dynamic policy = instance;
            for (int profile = 1; profile <= 4; profile <<= 1)
                if (!Convert.ToBoolean(policy.FirewallEnabled[profile]))
                    throw new InvalidDataException("Windows 防火墙配置未全部启用。");
            object modifyState = (object)policy.LocalPolicyModifyState;
            if (modifyState == null) throw new InvalidDataException("本地防火墙规则状态异常。");
            ValidateLocalPolicyModifyState(Convert.ToInt32(modifyState));
            dynamic store = policy.Rules;
            foreach (KeyValuePair<string, string> pair in expected)
            {
                dynamic rule = null;
                try { rule = store.Item(pair.Key); }
                catch (Exception) { throw new InvalidDataException("已核实的常驻封锁规则缺失或不可读取。"); }
                // Compare as object: a dynamic comparison rebinds for every new COM wrapper and leaks binder symbols.
                if ((object)rule == null) throw new InvalidDataException("已核实的常驻封锁规则缺失。");
                if (!Convert.ToBoolean(rule.Enabled)) throw new InvalidDataException("常驻封锁规则已被禁用。");
                if (Convert.ToInt32(rule.Direction) != 2 || Convert.ToInt32(rule.Action) != 0)
                    throw new InvalidDataException("常驻封锁规则不再是出站阻止。");
                if ((Convert.ToInt32(rule.Profiles) & 7) != 7)
                    throw new InvalidDataException("常驻封锁规则未覆盖全部防火墙配置。");
                string program = Convert.ToString((object)rule.ApplicationName);
                if (String.IsNullOrWhiteSpace(program) ||
                    !String.Equals(Environment.ExpandEnvironmentVariables(program.Trim()), pair.Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("常驻封锁规则的路径已变化。");
                if (Convert.ToInt32(rule.Protocol) != 256 || !AnyValue(Convert.ToString((object)rule.LocalPorts)) ||
                    !AnyValue(Convert.ToString((object)rule.RemotePorts)) || !AnyValue(Convert.ToString((object)rule.LocalAddresses)) ||
                    !AnyValue(Convert.ToString((object)rule.RemoteAddresses)) || !AnyValue(Convert.ToString((object)rule.ServiceName)) ||
                    !AnyValue(Convert.ToString((object)rule.InterfaceTypes)) || (object)rule.Interfaces != null)
                    throw new InvalidDataException("常驻封锁规则已被收窄。");
            }
        }

        static bool AnyValue(string value)
        {
            if (String.IsNullOrEmpty(value)) return true;
            string text = value.Trim();
            return text.Length == 0 || text == "*" || String.Equals(text, "Any", StringComparison.OrdinalIgnoreCase)
                || String.Equals(text, "All", StringComparison.OrdinalIgnoreCase);
        }

        // 0 = NET_FW_MODIFY_STATE_OK, 1 = GP_OVERRIDE (local rules ignored),
        // 2 = NET_FW_MODIFY_STATE_INBOUND_BLOCKED (inbound only; outbound local
        // locks still apply). Everything else is rejected fail-closed.
        internal static void ValidateLocalPolicyModifyState(int state)
        {
            if (state == 1) throw new InvalidDataException("本地防火墙规则被组策略覆盖。");
            if (state != 0 && state != 2) throw new InvalidDataException("本地防火墙规则状态异常。");
        }

        void Fail(Exception error)
        {
            if (failure != null) return;
            string detail = error is InvalidDataException ? error.Message : "策略读取异常（" + error.GetType().Name + "）。";
            failure = "防火墙快速核验失败，正在断开代理并尝试暂停客户端：" + detail;
            GuardLog.Write("Firewall watch: " + failure);
        }

        // Called from the supervisor loop. A failed or wedged probe is fail-closed.
        internal bool Unhealthy { get { return failure != null || timedOut; } }
        volatile bool timedOut;
        internal void EnsureHealthy()
        {
            if (disposed != 0) throw new InvalidDataException("防火墙快速核验已停止。");
            string error = failure;
            if (error != null) throw new InvalidDataException(error);
            long last = Interlocked.Read(ref lastSuccess);
            long reference = last != 0 ? last : startedAt;
            if (reference == 0) throw new InvalidDataException("防火墙快速核验尚未启动。");
            long budget = HealthTimeoutMilliseconds * Stopwatch.Frequency / 1000;
            if (Stopwatch.GetTimestamp() - reference >= budget)
            {
                timedOut = true;
                throw new InvalidDataException("防火墙快速核验超时，正在停止受管会话。");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Set();
            Thread current = thread;
            if (current == null || (current != Thread.CurrentThread && current.Join(100))) stop.Close();
        }
    }
}
