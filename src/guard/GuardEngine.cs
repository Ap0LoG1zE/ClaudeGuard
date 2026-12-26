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
        public volatile bool Running = false;
        public GuardHealth Last = new GuardHealth();
        public DateTime LastChange = DateTime.MinValue;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);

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
            if (unblock) { Firewall.RemoveBlock(cfg); Blocked = false; }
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
                s["updated_at"] = h.checkedAt;
                s["state"] = h.healthy ? "protected" : (h.admin ? "blocked" : "unhealthy_not_enforced");
                s["healthy"] = h.healthy;
                s["blocked"] = Blocked;
                s["direct_lock"] = DirectLockApplied;
                s["admin"] = h.admin;
                s["reasons"] = h.reasons;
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
                    DirectLockApplied = Firewall.ApplyDirectLock(cfg);
                    GuardLog.Write("direct-lock applied=" + DirectLockApplied + " targets=" + string.Join(",", Firewall.DirectLockTargets(cfg).ToArray()));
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
                Blocked = Firewall.ApplyBlock(cfg);
                GuardLog.Write("fail-closed startup block applied=" + Blocked);
                if (!Blocked)
                {
                    int killed = Firewall.TerminateTargets(cfg);
                    GuardLog.Write("firewall unavailable at startup; terminated target processes=" + killed);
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
                    GuardHealth h = HealthChecker.Check(cfg);
                    h.admin = admin || h.admin;
                    if (!admin)
                    {
                        h.healthy = false;
                        h.reasons.Add("guard_not_elevated_cannot_enforce_firewall");
                    }
                    else if (!h.healthy)
                    {
                        if (!Blocked)
                        {
                            Blocked = true;
                            bool ruleOk = Firewall.ApplyBlock(cfg);
                            if (!ruleOk)
                            {
                                int killed = Firewall.TerminateTargets(cfg);
                                GuardLog.Write("firewall unavailable; terminated target processes=" + killed);
                            }
                            LastChange = DateTime.Now;
                            GuardLog.Write("BLOCKED: " + string.Join("; ", h.reasons.ToArray()));
                        }
                    }
                    else if (Blocked)
                    {
                        Firewall.RemoveBlock(cfg);
                        Blocked = false;
                        LastChange = DateTime.Now;
                        GuardLog.Write("RECOVERED: egress verified, block rules removed");
                    }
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
                    GuardLog.Write("check loop error: " + ex.ToString());
                }
                wake.WaitOne(cfg.pollIntervalMs);
            }
        }
    }
}
