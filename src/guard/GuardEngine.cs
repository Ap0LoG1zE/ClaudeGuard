using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClaudeGuard
{
    public class GuardEngine
    {
        private readonly GuardConfig cfg;
        private Thread worker;
        private volatile bool stopping = false;
        public volatile bool Blocked = false;
        public volatile bool DirectLockApplied = false;
        public volatile bool Stopped = false;
        public volatile bool Running = false;
        public GuardHealth Last = new GuardHealth();
        public DateTime LastChange = DateTime.MinValue;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private bool blockRulesReady = false;
        private string directLockSignature = "";
        private DateTime nextDirectLockCheckUtc = DateTime.MinValue;
        private DateTime nextBlockApplyUtc = DateTime.MinValue;
        private DateTime nextBlockCleanupUtc = DateTime.MinValue;
        private DateTime nextLoopErrorLogUtc = DateTime.MinValue;
        private DateTime pendingSinceUtc = DateTime.MinValue;
        private readonly HashSet<int> suspendedPids = new HashSet<int>();

        public GuardEngine(GuardConfig config) { this.cfg = config; }

        public void Start()
        {
            if (Running) return;
            stopping = false;
            Running = true;
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Start();
        }

        public void Wake() { wake.Set(); }

        public void Stop(bool unblock)
        {
            stopping = true;
            wake.Set();
            if (worker != null && worker.IsAlive) worker.Join(8000);
            Running = false;
            try { Firewall.ResumeSuspended(suspendedPids); } catch { }
            if (unblock)
            {
                bool cleaned = Firewall.RemoveBlock(cfg);
                if (cleaned) { Blocked = false; blockRulesReady = false; }
                else { Blocked = true; GuardLog.Write("temporary block cleanup incomplete at exit"); }
            }
            Stopped = true;
            WriteStatus(Last);
        }

        private void FixTimeZone()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("tzutil.exe", "/s \"" + cfg.expectedTimeZoneId + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi)) { p.WaitForExit(5000); }
                try { Registry.SetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\tzautoupdate", "Start", 4, RegistryValueKind.DWord); } catch { }
                GuardLog.Write("timezone auto-corrected to " + cfg.expectedTimeZoneId);
            }
            catch (Exception ex) { GuardLog.Write("timezone auto-fix failed: " + ex.Message); }
        }

        private void WriteStatus(GuardHealth h)
        {
            try
            {
                Dictionary<string, object> s = new Dictionary<string, object>();
                s["tool"] = "ClaudeGuard";
                s["updated_at"] = Stopped ? DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz") : h.checkedAt;
                if (Stopped)
                {
                    s["state"] = "stopped";
                    s["healthy"] = false;
                    s["stopped"] = true;
                    s["reasons"] = new List<string>(new string[] { "guard_stopped" });
                }
                else
                {
                    s["state"] = h.healthy ? (Blocked ? "blocked_cleanup_pending" : (h.warnings.Count > 0 ? "protected_unverified" : "protected")) : (h.admin ? "blocked" : "unhealthy_not_enforced");
                    s["healthy"] = h.healthy;
                    s["reasons"] = h.reasons;
                }
                s["blocked"] = Blocked;
                s["direct_lock"] = DirectLockApplied;
                s["admin"] = h.admin;
                s["warnings"] = h.warnings;
                s["tun_up"] = h.tunUp;
                s["tun_detail"] = h.tunDetail;
                s["system_proxy_on"] = h.systemProxyOn;
                s["timezone"] = h.timezone;
                s["timezone_expected"] = h.timezoneExpected;
                s["global_ipv6"] = h.globalIPv6;
                s["proxy_egress"] = h.proxy;
                s["direct_egress"] = h.direct;
                s["fingerprint"] = h.fingerprint;
                s["status_file"] = GuardPaths.StatusFile;
                string json = new JavaScriptSerializer().Serialize(s);
                string tmp = GuardPaths.StatusFile + ".tmp";
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                if (File.Exists(GuardPaths.StatusFile)) File.Replace(tmp, GuardPaths.StatusFile, null);
                else File.Move(tmp, GuardPaths.StatusFile);
            }
            catch (Exception ex) { GuardLog.Write("status write failed: " + ex.Message); }
        }

        private void Loop()
        {
            bool admin = HealthChecker.IsAdmin();
            bool lastHealthy = true;
            bool first = true;
            GuardLog.Write("engine start admin=" + admin + " targets=" + Firewall.Targets(cfg).Count);
            if (admin)
            {
                if (cfg.lockClaudeDirect)
                {
                    List<string> initialTargets = Firewall.DirectLockTargets(cfg);
                    directLockSignature = string.Join("|", initialTargets.ToArray());
                    DirectLockApplied = Firewall.ApplyDirectLock(cfg);
                    nextDirectLockCheckUtc = DateTime.UtcNow.AddSeconds(10);
                    GuardLog.Write("direct-lock applied=" + DirectLockApplied + " targets=" + directLockSignature);
                }
                else
                {
                    Firewall.RemoveDirectLock(cfg);
                    DirectLockApplied = false;
                    GuardLog.Write("direct-lock disabled by config");
                }
            }
            if (admin && cfg.failClosedOnStart)
            {
                bool applied = Firewall.ApplyBlock(cfg);
                Blocked = true;
                blockRulesReady = applied;
                GuardLog.Write("fail-closed startup block rules=" + applied);
                if (!applied)
                {
                    List<int> suspended = Firewall.SuspendTargets(cfg, suspendedPids);
                    GuardLog.Write("startup block rules incomplete; suspended targets=" + suspended.Count);
                }
            }
            while (!stopping)
            {
                try
                {
                    if (admin && cfg.autoFixTimeZone && cfg.expectedTimeZoneCheck &&
                        !string.Equals(TimeZoneInfo.Local.Id, cfg.expectedTimeZoneId, StringComparison.OrdinalIgnoreCase))
                    {
                        FixTimeZone();
                    }
                    GuardHealth h = HealthChecker.CheckLocal(cfg);
                    h.admin = admin || h.admin;
                    HealthChecker.StartEgressRefresh(cfg, delegate { wake.Set(); });
                    HealthChecker.ApplyEgressResult(h);
                    if (admin)
                    {
                        if (cfg.lockClaudeDirect && DateTime.UtcNow >= nextDirectLockCheckUtc)
                        {
                            List<string> targetsNow = Firewall.DirectLockTargets(cfg);
                            string signatureNow = string.Join("|", targetsNow.ToArray());
                            bool needsApply = signatureNow != directLockSignature || (targetsNow.Count > 0 && !DirectLockApplied);
                            if (needsApply)
                            {
                                bool wasApplied = DirectLockApplied;
                                string wasSignature = directLockSignature;
                                DirectLockApplied = Firewall.ApplyDirectLock(cfg);
                                directLockSignature = signatureNow;
                                if (DirectLockApplied != wasApplied || signatureNow != wasSignature)
                                    GuardLog.Write("direct-lock refresh applied=" + DirectLockApplied + " targets=" + signatureNow);
                            }
                            nextDirectLockCheckUtc = DateTime.UtcNow.AddSeconds(DirectLockApplied ? 10 : 60);
                        }
                        if (!h.healthy)
                        {
                            if (!Blocked)
                            {
                                Blocked = true;
                                LastChange = DateTime.Now;
                                GuardLog.Write("BLOCKED: " + string.Join("; ", h.reasons.ToArray()));
                            }
                            if (!blockRulesReady && DateTime.UtcNow >= nextBlockApplyUtc)
                            {
                                bool ruleOk = Firewall.ApplyBlock(cfg);
                                blockRulesReady = ruleOk;
                                nextBlockApplyUtc = ruleOk ? DateTime.MinValue : DateTime.UtcNow.AddSeconds(30);
                                GuardLog.Write("block rules applied=" + ruleOk);
                            }
                            bool pendingOnly = h.reasons.Count == 1 && h.reasons[0] == "egress_check_pending";
                            if (!pendingOnly) pendingSinceUtc = DateTime.MinValue;
                            else if (pendingSinceUtc == DateTime.MinValue) pendingSinceUtc = DateTime.UtcNow;
                            bool pendingGrace = pendingOnly && (DateTime.UtcNow - pendingSinceUtc).TotalSeconds < 15;
                            if (!pendingGrace)
                            {
                                List<int> suspendedNow = Firewall.SuspendTargets(cfg, suspendedPids);
                                if (suspendedNow.Count > 0) GuardLog.Write("suspended target processes=" + suspendedNow.Count);
                            }
                        }
                        else if (Blocked || blockRulesReady)
                        {
                            if (DateTime.UtcNow >= nextBlockCleanupUtc)
                            {
                                bool cleaned = Firewall.RemoveBlock(cfg);
                                if (cleaned)
                                {
                                    Blocked = false;
                                    blockRulesReady = false;
                                    nextBlockCleanupUtc = DateTime.MinValue;
                                    LastChange = DateTime.Now;
                                    GuardLog.Write("RECOVERED: egress verified, block rules removed");
                                    int resumed = Firewall.ResumeSuspended(suspendedPids);
                                    if (resumed > 0) GuardLog.Write("resumed target processes=" + resumed);
                                }
                                else
                                {
                                    Blocked = true;
                                    blockRulesReady = false;
                                    nextBlockCleanupUtc = DateTime.UtcNow.AddSeconds(10);
                                    GuardLog.Write("block cleanup incomplete; will retry");
                                }
                            }
                        }
                        else
                        {
                            pendingSinceUtc = DateTime.MinValue;
                            if (suspendedPids.Count > 0)
                            {
                                int resumedLeft = Firewall.ResumeSuspended(suspendedPids);
                                if (resumedLeft > 0) GuardLog.Write("resumed target processes=" + resumedLeft);
                            }
                        }
                    }
                    else
                    {
                        h.healthy = false;
                        h.reasons.Add("guard_not_elevated_cannot_enforce_firewall");
                    }
                    h.fingerprint = FingerprintChecker.PeekOrStartRefresh();
                    Last = h;
                    WriteStatus(h);
                    if (first || h.healthy != lastHealthy)
                    {
                        GuardLog.Write("health=" + h.healthy + " reasons=" + string.Join("; ", h.reasons.ToArray()) +
                            " warnings=" + string.Join("; ", h.warnings.ToArray()) +
                            " proxy=" + h.proxy.ip + "/" + h.proxy.country + "/" + h.proxy.region +
                            " direct=" + h.direct.ip + "/" + h.direct.country + "/" + h.direct.region +
                            " tun=" + h.tunDetail + " tz=" + h.timezone);
                        lastHealthy = h.healthy;
                        first = false;
                    }
                }
                catch (Exception ex)
                {
                    if (DateTime.UtcNow >= nextLoopErrorLogUtc)
                    {
                        GuardLog.Write("check loop error: " + ex.ToString());
                        nextLoopErrorLogUtc = DateTime.UtcNow.AddSeconds(60);
                    }
                }
                wake.WaitOne(cfg.pollIntervalMs);
            }
        }
    }
}
