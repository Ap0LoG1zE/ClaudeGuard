using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ClaudeGuard
{
    public class EgressInfo
    {
        public bool ok;
        public string ip = "", country = "", region = "", city = "", org = "", source = "", error = "";
    }

    public class GuardHealth
    {
        public bool healthy;
        public bool admin;
        public bool tunUp;
        public bool systemProxyOn;
        public bool egressPending;
        public string tunDetail = "";
        public string timezone = "";
        public string timezoneExpected = "";
        public string timezoneNote = "";
        public List<string> globalIPv6 = new List<string>();
        public List<string> reasons = new List<string>();
        public List<string> warnings = new List<string>();
        public EgressInfo proxy = new EgressInfo();
        public EgressInfo direct = new EgressInfo();
        public FingerprintReport fingerprint = new FingerprintReport();
        public string checkedAt = "";
    }

    public static class HealthChecker
    {
        private static readonly object egressGate = new object();
        private static bool egressInFlight = false;
        private static bool egressCompleted = false;
        private static DateTime lastEgressCompletedUtc = DateTime.MinValue;
        private static EgressInfo cachedProxy = new EgressInfo();
        private static EgressInfo cachedDirect = new EgressInfo();
        private static List<string> cachedEgressReasons = new List<string>();
        private static List<string> cachedEgressWarnings = new List<string>();

        public static bool IsAdmin()
        {
            try
            {
                return Elevation.IsElevated();
            }
            catch { return false; }
        }

        private static string GetField(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }

        public static EgressInfo Fetch(string url, bool viaProxy, GuardConfig cfg, string label)
        {
            EgressInfo r = new EgressInfo();
            r.source = label + ":" + url;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = cfg.requestTimeoutMs;
                req.ReadWriteTimeout = cfg.requestTimeoutMs;
                req.KeepAlive = false;
                req.UserAgent = "ClaudeGuard/1.0";
                req.Accept = "application/json";
                req.AllowAutoRedirect = true;
                if (viaProxy) req.Proxy = new WebProxy("http://" + cfg.localProxyHost + ":" + cfg.localProxyPort, false);
                else req.Proxy = null;
                using (WebResponse resp = req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    r.ip = GetField(body, "ip");
                    r.country = GetField(body, "country_code");
                    if (r.country.Length == 0) r.country = GetField(body, "country");
                    r.region = GetField(body, "region");
                    r.city = GetField(body, "city");
                    r.org = GetField(body, "org");
                    if (r.org.Length == 0) r.org = GetField(body, "isp");
                    r.ok = r.ip.Length > 0 && r.country.Length > 0;
                    if (!r.ok) r.error = "response_missing_ip_or_country";
                }
            }
            catch (Exception ex)
            {
                r.ok = false;
                r.error = ex.GetBaseException().Message;
            }
            return r;
        }

        private static bool Allowed(EgressInfo r, GuardConfig cfg)
        {
            bool countryOk = false;
            foreach (string c in cfg.allowedCountries) if (string.Equals(c.Trim(), r.country.Trim(), StringComparison.OrdinalIgnoreCase)) countryOk = true;
            if (!countryOk) return false;
            if (cfg.allowedRegions.Count == 0) return true;
            bool regionOk = false;
            foreach (string reg in cfg.allowedRegions)
            {
                if (reg.Trim() == "*" || string.Equals(reg.Trim(), r.region.Trim(), StringComparison.OrdinalIgnoreCase)) regionOk = true;
            }
            return regionOk;
        }

        private static bool TcpOpen(string host, int port, int timeoutMs)
        {
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    IAsyncResult ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    c.EndConnect(ar);
                    return c.Connected;
                }
            }
            catch { return false; }
        }

        private static void RunEgressBatch(GuardConfig cfg, List<string> urls, GuardHealth h,
            ref bool proxyOk, ref bool directOk, ref EgressInfo proxyFirst, ref EgressInfo directFirst,
            List<string> proxyResults, List<string> directResults)
        {
            List<Task<EgressInfo>> tasks = new List<Task<EgressInfo>>();
            List<bool> isProxy = new List<bool>();
            foreach (string url in urls)
            {
                string u = url;
                tasks.Add(Task.Factory.StartNew<EgressInfo>(() => Fetch(u, true, cfg, "proxy"), TaskCreationOptions.LongRunning));
                isProxy.Add(true);
                if (cfg.requireTun)
                {
                    tasks.Add(Task.Factory.StartNew<EgressInfo>(() => Fetch(u, false, cfg, "direct"), TaskCreationOptions.LongRunning));
                    isProxy.Add(false);
                }
            }
            try { Task.WaitAll(tasks.ToArray(), cfg.overallTimeoutMs); } catch { }
            for (int i = 0; i < tasks.Count; i++)
            {
                if (!tasks[i].IsCompleted) continue;
                EgressInfo r = tasks[i].Result;
                if (isProxy[i])
                {
                    if (r.ok && !proxyOk) { proxyFirst = r; proxyOk = true; }
                    if (r.ok) proxyResults.Add(r.source + "=" + r.ip + "/" + r.country + "/" + r.region);
                    else proxyResults.Add(r.source + " ERROR " + r.error);
                    if (r.ok && !Allowed(r, cfg)) h.reasons.Add("proxy_egress_not_allowed:" + r.ip + "/" + r.country + "/" + r.region);
                }
                else
                {
                    if (r.ok && !directOk) { directFirst = r; directOk = true; }
                    if (r.ok) directResults.Add(r.source + "=" + r.ip + "/" + r.country + "/" + r.region);
                    else directResults.Add(r.source + " ERROR " + r.error);
                    if (r.ok && !Allowed(r, cfg)) h.reasons.Add("direct_egress_not_allowed:" + r.ip + "/" + r.country + "/" + r.region);
                }
            }
        }

        public static GuardHealth CheckLocal(GuardConfig cfg)
        {
            return CheckNetwork(cfg, null);
        }

        internal static GuardHealth CheckDedicated(GuardConfig cfg, string adapter)
        {
            if (String.IsNullOrWhiteSpace(adapter)) throw new ArgumentException("adapter");
            return CheckNetwork(cfg, adapter);
        }

        static GuardHealth CheckNetwork(GuardConfig cfg, string adapter)
        {
            bool legacy = adapter == null;
            bool found = false;
            GuardHealth h = new GuardHealth();
            h.checkedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz");
            h.admin = IsAdmin();
            h.timezone = TimeZoneInfo.Local.Id;
            h.timezoneExpected = cfg.expectedTimeZoneId;
            if (legacy && !TcpOpen(cfg.localProxyHost, cfg.localProxyPort, 450)) h.reasons.Add("local_proxy_port_unreachable");
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus == OperationalStatus.Up)
                    {
                        if (!legacy && !string.Equals(ni.Name, adapter, StringComparison.OrdinalIgnoreCase)) continue;
                        found = true;
                        if (!legacy) break; // Dedicated mode enforces IPv4 at its own listener and routes.
                        if (string.Equals(ni.Name, cfg.tunAdapterName, StringComparison.OrdinalIgnoreCase)) h.tunUp = true;
                        IPInterfaceProperties props = ni.GetIPProperties();
                        foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily == AddressFamily.InterNetworkV6 && !ua.Address.IsIPv6LinkLocal && !ua.Address.IsIPv6SiteLocal && !ua.Address.IsIPv6Multicast && !IPAddress.IsLoopback(ua.Address))
                                h.globalIPv6.Add(ni.Name + ":" + ua.Address.ToString());
                        }
                    }
                }
            }
            catch (Exception ex) { h.reasons.Add("network_interface_enumeration_error:" + ex.Message); }
            if (!legacy && !found) h.reasons.Add("dedicated_adapter_down");
            if (legacy) h.tunDetail = h.tunUp ? "TUN adapter " + cfg.tunAdapterName + " is Up" : "TUN adapter " + cfg.tunAdapterName + " not found/Up";
            if (legacy && cfg.requireTun && !h.tunUp) h.reasons.Add("tun_adapter_down:" + cfg.tunAdapterName);
            if (cfg.forbidGlobalIPv6 && h.globalIPv6.Count > 0) h.reasons.Add("global_ipv6_present:" + string.Join(",", h.globalIPv6.ToArray()));
            if (legacy) try
            {
                object pe = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyEnable", 0);
                object ps = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyServer", "");
                h.systemProxyOn = Convert.ToInt32(pe) == 1 && ProxyMatchesLocal(Convert.ToString(ps), cfg.localProxyHost, cfg.localProxyPort);
            }
            catch { h.systemProxyOn = false; }
            if (legacy && cfg.requireSystemProxy && !h.systemProxyOn) h.reasons.Add("windows_system_proxy_not_pointing_to_local_port");
            if (cfg.expectedTimeZoneCheck && !string.Equals(h.timezone, cfg.expectedTimeZoneId, StringComparison.OrdinalIgnoreCase))
                h.reasons.Add("system_timezone_mismatch:" + h.timezone);
            h.healthy = false;
            return h;
        }

        private static bool ProxyMatchesLocal(string value, string expectedHost, int expectedPort)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            foreach (string raw in value.Split(';'))
            {
                string entry = raw.Trim();
                if (entry.Length == 0) continue;
                int eq = entry.IndexOf('=');
                if (eq >= 0)
                {
                    string proto = entry.Substring(0, eq).Trim().ToLowerInvariant();
                    if (proto != "http" && proto != "https") continue;
                    entry = entry.Substring(eq + 1).Trim();
                }
                if (entry.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) entry = entry.Substring(7);
                if (entry.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) entry = entry.Substring(8);
                entry = entry.TrimEnd('/');
                string host = entry;
                int port = 0;
                if (entry.StartsWith("["))
                {
                    int close = entry.IndexOf(']');
                    if (close < 0) continue;
                    host = entry.Substring(1, close - 1);
                    if (close + 1 < entry.Length && entry[close + 1] == ':' && !int.TryParse(entry.Substring(close + 2), out port)) continue;
                }
                else
                {
                    int colon = entry.LastIndexOf(':');
                    if (colon < 0) continue;
                    host = entry.Substring(0, colon);
                    if (!int.TryParse(entry.Substring(colon + 1), out port)) continue;
                }
                if (port == expectedPort && string.Equals(host.Trim(), expectedHost.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static GuardHealth ProbeEgress(GuardConfig cfg)
        {
            GuardHealth e = new GuardHealth();
            bool proxyOk = false, directOk = false;
            EgressInfo proxyFirst = new EgressInfo(), directFirst = new EgressInfo();
            List<string> proxyResults = new List<string>(), directResults = new List<string>();
            RunEgressBatch(cfg, cfg.egressEndpoints, e, ref proxyOk, ref directOk, ref proxyFirst, ref directFirst, proxyResults, directResults);
            if ((!proxyOk || (cfg.requireTun && !directOk)) && cfg.fallbackEgressEndpoints.Count > 0)
                RunEgressBatch(cfg, cfg.fallbackEgressEndpoints, e, ref proxyOk, ref directOk, ref proxyFirst, ref directFirst, proxyResults, directResults);
            if (proxyOk) e.proxy = proxyFirst;
            if (directOk) e.direct = directFirst;
            if (!proxyOk)
            {
                string why = "proxy_egress_unverified";
                if (cfg.blockOnUnverifiedEgress) e.reasons.Add(why); else e.warnings.Add(why);
                if (e.proxy.error.Length == 0) e.proxy.error = string.Join(" | ", proxyResults.ToArray());
            }
            if (cfg.requireTun && !directOk)
            {
                string why = "direct_app_egress_unverified_via_tun";
                if (cfg.blockOnUnverifiedEgress) e.reasons.Add(why); else e.warnings.Add(why);
                if (e.direct.error.Length == 0) e.direct.error = string.Join(" | ", directResults.ToArray());
            }
            return e;
        }

        public static void ApplyEgressResult(GuardHealth h)
        {
            lock (egressGate)
            {
                h.egressPending = !egressCompleted;
                if (!egressCompleted)
                {
                    h.reasons.Add("egress_check_pending");
                }
                else
                {
                    h.proxy = cachedProxy;
                    h.direct = cachedDirect;
                    h.reasons.AddRange(cachedEgressReasons);
                    h.warnings.AddRange(cachedEgressWarnings);
                }
            }
            h.healthy = h.reasons.Count == 0;
        }

        public static void StartEgressRefresh(GuardConfig cfg, Action onDone)
        {
            lock (egressGate)
            {
                if (egressInFlight) return;
                if (egressCompleted && (DateTime.UtcNow - lastEgressCompletedUtc).TotalMilliseconds < Math.Max(1000, cfg.egressCheckIntervalMs)) return;
                egressInFlight = true;
            }
            Thread t = new Thread(delegate()
            {
                GuardHealth probed = null;
                string error = null;
                try { probed = ProbeEgress(cfg); }
                catch (Exception ex) { error = ex.GetBaseException().Message; }
                lock (egressGate)
                {
                    if (probed != null)
                    {
                        cachedProxy = probed.proxy;
                        cachedDirect = probed.direct;
                        cachedEgressReasons = new List<string>(probed.reasons);
                        cachedEgressWarnings = new List<string>(probed.warnings);
                    }
                    else
                    {
                        SetEgressError(cfg, error);
                    }
                    egressCompleted = true;
                    lastEgressCompletedUtc = DateTime.UtcNow;
                    egressInFlight = false;
                }
                try { if (onDone != null) onDone(); } catch { }
            });
            t.IsBackground = true;
            t.Name = "ClaudeGuard egress";
            try { t.Start(); }
            catch (Exception ex)
            {
                lock (egressGate)
                {
                    SetEgressError(cfg, ex.GetBaseException().Message);
                    egressCompleted = true;
                    lastEgressCompletedUtc = DateTime.UtcNow;
                    egressInFlight = false;
                }
            }
        }

        private static void SetEgressError(GuardConfig cfg, string error)
        {
            cachedProxy = new EgressInfo { error = error };
            cachedDirect = new EgressInfo { error = error };
            if (cfg.blockOnUnverifiedEgress)
            {
                cachedEgressReasons = new List<string> { "egress_probe_error:" + error };
                cachedEgressWarnings = new List<string>();
            }
            else
            {
                cachedEgressReasons = new List<string>();
                cachedEgressWarnings = new List<string> { "egress_probe_error:" + error };
            }
        }

        public static GuardHealth Check(GuardConfig cfg)
        {
            GuardHealth h = CheckLocal(cfg);
            GuardHealth e = ProbeEgress(cfg);
            h.proxy = e.proxy;
            h.direct = e.direct;
            h.reasons.AddRange(e.reasons);
            h.warnings.AddRange(e.warnings);
            h.healthy = h.reasons.Count == 0;
            h.fingerprint = FingerprintChecker.Check();
            if (Environment.GetEnvironmentVariable("CLAUDEGUARD_FORCE_UNHEALTHY") == "1")
            {
                h.healthy = false;
                h.reasons.Add("selftest_forced_unhealthy");
            }
            return h;
        }
    }
}
