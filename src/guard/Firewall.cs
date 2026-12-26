using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace ClaudeGuard
{
    public static class Firewall
    {
        private static void AddClaudeTree(string root, List<string> c)
        {
            try
            {
                if (string.IsNullOrEmpty(root)) return;
                string app = Path.Combine(root, "app");
                string scan = Directory.Exists(app) ? app : root;
                foreach (string exe in Directory.EnumerateFiles(scan, "*.exe", SearchOption.AllDirectories))
                    c.Add(exe);
            }
            catch { }
        }

        public static List<string> Targets(GuardConfig cfg)
        {
            List<string> c = new List<string>();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (cfg.blockEdge)
            {
                c.Add(Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"));
                c.Add(Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
                c.Add(Path.Combine(la, @"Microsoft\Edge\Application\msedge.exe"));
            }
            if (cfg.blockNodeRuntime)
            {
                c.Add(Path.Combine(pf, @"nodejs\node.exe"));
                c.Add(Path.Combine(pf86, @"nodejs\node.exe"));
            }
            c.Add(Path.Combine(up, @".local\bin\claude.exe"));
            c.Add(Path.Combine(la, @"Programs\Claude\Claude.exe"));
            c.Add(Path.Combine(la, @"Programs\claude\Claude.exe"));
            c.Add(Path.Combine(la, @"AnthropicClaude\claude.exe"));
            c.Add(Path.Combine(la, @"AnthropicClaude\Claude.exe"));
            c.Add(Path.Combine(pf, @"Claude\Claude.exe"));
            c.Add(Path.Combine(pf86, @"Claude\Claude.exe"));
            try
            {
                string winApps = Path.Combine(pf, "WindowsApps");
                if (Directory.Exists(winApps))
                {
                    foreach (string d in Directory.GetDirectories(winApps, "Claude_*"))
                    {
                        AddClaudeTree(d, c);
                    }
                }
            }
            catch { }
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModel\StateRepository\Cache\Package\Data"))
                {
                    if (k != null)
                    {
                        foreach (string name in k.GetSubKeyNames())
                        {
                            using (RegistryKey sk = k.OpenSubKey(name))
                            {
                                string loc = sk.GetValue("InstalledLocation") as string;
                                if (string.IsNullOrEmpty(loc) || loc.IndexOf("\\WindowsApps\\Claude_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                AddClaudeTree(loc, c);
                            }
                        }
                    }
                }
            }
            catch { }
            foreach (string t in cfg.extraTargets) if (!string.IsNullOrWhiteSpace(t)) c.Add(Environment.ExpandEnvironmentVariables(t.Trim()));
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in c)
            {
                try
                {
                    string full = Path.GetFullPath(t);
                    if (File.Exists(full) && seen.Add(full)) result.Add(full);
                }
                catch { }
            }
            return result;
        }

        public static string RuleName(string path)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
                return "ClaudeGuard-Block-" + BitConverter.ToString(h, 0, 5).Replace("-", "");
            }
        }

        public static Dictionary<string, string> PlannedRules(GuardConfig cfg)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (string t in Targets(cfg)) d[RuleName(t)] = t;
            return d;
        }

        private static bool Netsh(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("netsh.exe", args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return false; }
                    if (p.ExitCode != 0) GuardLog.Write("netsh exit=" + p.ExitCode + " " + (o + e).Trim());
                    return p.ExitCode == 0;
                }
            }
            catch (Exception ex) { GuardLog.Write("netsh error: " + ex.Message); return false; }
        }

        private static bool ComAddRule(string name, string path)
        {
            try
            {
                Type pt = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                Type rt = Type.GetTypeFromProgID("HNetCfg.FwRule");
                if (pt == null || rt == null) return false;
                dynamic policy = Activator.CreateInstance(pt);
                dynamic rule = Activator.CreateInstance(rt);
                rule.Name = name;
                rule.Direction = 2; // NET_FW_RULE_DIR_OUT (1 is Inbound)
                rule.Action = 0;
                rule.Enabled = true;
                rule.Profiles = 0x7FFFFFFF;
                rule.ApplicationName = path;
                policy.Rules.Add(rule);
                return true;
            }
            catch (Exception ex) { GuardLog.Write("COM add rule error " + name + ": " + ex.Message); return false; }
        }

        private static bool ComRemoveRule(string name)
        {
            try
            {
                Type pt = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                if (pt == null) return false;
                dynamic policy = Activator.CreateInstance(pt);
                policy.Rules.Remove(name);
                return true;
            }
            catch (Exception ex) { GuardLog.Write("COM remove rule error " + name + ": " + ex.Message); return false; }
        }

        public static bool ApplyBlock(GuardConfig cfg)
        {
            Dictionary<string, string> rules = PlannedRules(cfg);
            if (rules.Count == 0)
            {
                GuardLog.Write("block skipped: no target executables found");
                return false;
            }
            bool all = true;
            try { File.WriteAllLines(GuardPaths.RuleState, rules.Keys, new UTF8Encoding(false)); } catch { }
            foreach (KeyValuePair<string, string> kv in rules)
            {
                ComRemoveRule(kv.Key);
                bool ok = ComAddRule(kv.Key, kv.Value);
                if (!ok)
                {
                    string a = "advfirewall firewall add rule name=\"" + kv.Key + "\" dir=out action=block program=\"" + kv.Value + "\" enable=yes profile=any";
                    ok = Netsh(a);
                }
                GuardLog.Write("block rule " + kv.Key + " target=" + kv.Value + " ok=" + ok);
                if (!ok) all = false;
            }
            return all;
        }

        public static bool RemoveBlock(GuardConfig cfg)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string n in PlannedRules(cfg).Keys) names.Add(n);
            if (File.Exists(GuardPaths.RuleState))
            {
                try { foreach (string n in File.ReadAllLines(GuardPaths.RuleState)) if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim()); } catch { }
            }
            bool all = true;
            foreach (string n in names)
            {
                bool ok = ComRemoveRule(n);
                if (!ok) ok = Netsh("advfirewall firewall delete rule name=\"" + n + "\"");
                if (ok) GuardLog.Write("removed block rule " + n);
                else all = false;
            }
            if (all) { try { File.Delete(GuardPaths.RuleState); } catch { } }
            if (!all) GuardLog.Write("temporary block cleanup incomplete");
            return all;
        }

        public static string LockRuleName(string path)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes("direct-lock:" + path.ToLowerInvariant()));
                return "ClaudeGuard-Lock-" + BitConverter.ToString(h, 0, 5).Replace("-", "");
            }
        }

        // The permanent lock blocks outbound for Claude binaries. Windows Firewall
        // leaves loopback alone, so Claude can still reach 127.0.0.1:7897.
        // It is separate from ApplyBlock's ClauGuard-Block-* rules and is never
        // removed by RemoveBlock.
        public static List<string> DirectLockTargets(GuardConfig cfg)
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in Targets(cfg))
            {
                string leaf = Path.GetFileName(t);
                if (string.Equals(leaf, "msedge.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "node.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(t)) result.Add(t);
            }
            return result;
        }

        public static bool ApplyDirectLock(GuardConfig cfg)
        {
            Dictionary<string, string> desired = new Dictionary<string, string>();
            foreach (string t in DirectLockTargets(cfg)) desired[LockRuleName(t)] = t;
            HashSet<string> old = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(GuardPaths.DirectLockState))
            {
                try { foreach (string n in File.ReadAllLines(GuardPaths.DirectLockState)) if (!string.IsNullOrWhiteSpace(n)) old.Add(n.Trim()); } catch { }
            }
            bool all = true;
            foreach (string n in old)
            {
                if (desired.ContainsKey(n)) continue;
                bool removed = ComRemoveRule(n);
                if (!removed) removed = Netsh("advfirewall firewall delete rule name=\"" + n + "\"");
                GuardLog.Write("removed stale direct-lock rule " + n + " ok=" + removed);
                if (!removed) all = false;
            }
            if (desired.Count == 0)
            {
                if (all) { try { File.Delete(GuardPaths.DirectLockState); } catch { } }
                GuardLog.Write("direct-lock skipped: no Claude executables found");
                return false;
            }
            foreach (KeyValuePair<string, string> kv in desired)
            {
                ComRemoveRule(kv.Key);
                bool ok = ComAddRule(kv.Key, kv.Value);
                if (!ok)
                {
                    string a = "advfirewall firewall add rule name=\"" + kv.Key + "\" dir=out action=block program=\"" + kv.Value + "\" enable=yes profile=any";
                    ok = Netsh(a);
                }
                GuardLog.Write("direct-lock outbound block " + kv.Key + " target=" + kv.Value + " ok=" + ok);
                if (!ok) all = false;
            }
            try { File.WriteAllLines(GuardPaths.DirectLockState, new List<string>(desired.Keys).ToArray(), new UTF8Encoding(false)); } catch { }
            return all;
        }

        public static void RemoveDirectLock(GuardConfig cfg)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in DirectLockTargets(cfg)) names.Add(LockRuleName(t));
            if (File.Exists(GuardPaths.DirectLockState))
            {
                try { foreach (string n in File.ReadAllLines(GuardPaths.DirectLockState)) if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim()); } catch { }
            }
            foreach (string n in names)
            {
                bool ok = ComRemoveRule(n);
                if (!ok) ok = Netsh("advfirewall firewall delete rule name=\"" + n + "\"");
                if (ok) GuardLog.Write("removed direct-lock rule " + n);
            }
            try { File.Delete(GuardPaths.DirectLockState); } catch { }
        }

        public static int TerminateTargets(GuardConfig cfg)
        {
            int killed = 0;
            HashSet<string> targetPaths = new HashSet<string>(Targets(cfg), StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string path = null;
                    try { path = p.MainModule.FileName; } catch { }
                    if (path != null && targetPaths.Contains(path) && !p.HasExited)
                    {
                        p.Kill();
                        killed++;
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            return killed;
        }
    }
}
