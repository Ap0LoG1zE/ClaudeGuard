using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ClaudeGuard
{
    // One instance per core. No controller, node address or raw Mihomo message in the log.
    internal sealed class CoreDiagnostics : IDisposable
    {
        readonly AnonymousPipeServerStream input, output;
        internal IntPtr Input { get { return input.ClientSafePipeHandle.DangerousGetHandle(); } }
        internal IntPtr Output { get { return output.ClientSafePipeHandle.DangerousGetHandle(); } }
        readonly string adapter, protocol;
        readonly int server, port;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Stopwatch age = new Stopwatch();
        readonly Dictionary<string,int> events = new Dictionary<string,int>();
        readonly Dictionary<int,long> pending = new Dictionary<int,long>();
        readonly HashSet<int> local = new HashSet<int>();
        Thread reader, sampler;
        volatile bool stopping;
        int pid;
        long nextSummary, nextRefresh;
        string previous, latest;
        long maxDial = -1;
        int lines;

        internal CoreDiagnostics(TransparentConfig cfg, string name)
        {
            adapter = name;
            var root = (Dictionary<string,object>)StrictJson.Parse(cfg.MihomoJson);
            var node = (Dictionary<string,object>)((object[])root["proxies"])[0];
            protocol = (string)node["type"];
            server = BitConverter.ToInt32(IPAddress.Parse((string)node["server"]).GetAddressBytes(),0);
            port = (int)node["port"];
            input = new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable);
            try { output = new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable); }
            catch { input.Dispose(); throw; }
        }

        internal void Start(int id)
        {
            pid = id;
            input.DisposeLocalCopyOfClientHandle();
            input.Dispose();
            output.DisposeLocalCopyOfClientHandle();
            age.Start();
            reader = new Thread(Read) { IsBackground = true, Name = "Guard core output" };
            sampler = new Thread(Sample) { IsBackground = true, Name = "Guard node TCP" };
            reader.Start();
            sampler.Start();
        }

        // Return only constants. Treat addresses, paths and even unknown errors as private.
        internal static string Classify(string raw)
        {
            string s = raw.ToLowerInvariant();
            string transport = s.Contains("[tcp]") ? "tcp" : s.Contains("[udp]") ? "udp" : "core";
            string reason =
                s.Contains("certificate") || s.Contains("x509") ? "certificate" :
                s.Contains("connection refused") || s.Contains("actively refused") ? "refused" :
                s.Contains("reset by peer") || s.Contains("forcibly closed") || s.Contains("connection reset") ? "reset" :
                s.Contains("unreachable") || s.Contains("no route") ? "unreachable" :
                s.Contains("access is denied") || s.Contains("forbidden by its access") ? "denied" :
                s.Contains("timeout") || s.Contains("timed out") || s.Contains("deadline exceeded") ? "timeout" :
                s.Contains("eof") ? "eof" :
                s.Contains("no such host") || s.Contains("dns") ? "dns" :
                s.Contains("authentication") || s.Contains("decrypt") ? "authentication" :
                s.Contains("canceled") ? "cancelled" : "other";
            string stage = s.Contains("tls") || s.Contains("x509") ? "tls" :
                s.Contains("dial tcp") || s.Contains("connectex") ? "connect" :
                s.Contains("handshake") ? "handshake" :
                s.Contains("bind:") || s.Contains("bind failed") ? "bind" :
                s.Contains("read tcp") ? "read" : s.Contains("write tcp") ? "write" :
                s.Contains("dial ") ? "dial" : "unknown";
            return transport + "/" + stage + "/" + reason;
        }

        void Count(string key)
        {
            lock (events)
            {
                int n;
                events.TryGetValue(key,out n);
                events[key] = n + 1;
                lines++;
            }
        }
        void Read()
        {
            // Never perform disk I/O on the drain thread. Bound even a malformed unterminated line.
            try
            {
                using (var stream = new StreamReader(output,Encoding.UTF8))
                {
                    var line = new StringBuilder();
                    char[] chars = new char[2048];
                    int read;
                    while ((read = stream.Read(chars,0,chars.Length)) > 0)
                        for (int i = 0; i < read; i++)
                        {
                            if (chars[i] == '\n')
                            {
                                if (line.Length > 0) Count(Classify(line.ToString()));
                                line.Length = 0;
                            }
                            else if (line.Length < 8192) line.Append(chars[i]);
                        }
                    if (line.Length > 0) Count(Classify(line.ToString()));
                }
            }
            catch (Exception) { if (!stopping) Count("core/log/unavailable"); }
        }

        void Write(string detail)
        {
            GuardLog.Write("MihomoB pid=" + pid + " interface=" + adapter + " protocol=" + protocol +
                " ageMs=" + age.ElapsedMilliseconds + " " + detail);
        }

        void Flush()
        {
            string[] summary;
            lock (events)
            {
                if (events.Count == 0) return;
                var list = new List<string>();
                foreach (var pair in events) list.Add(pair.Key + "=" + pair.Value);
                summary = list.ToArray();
                events.Clear();
            }
            Write("events " + String.Join(" ",summary) + " lastSample=" + (latest ?? "unavailable"));
        }

        void RefreshLocal()
        {
            local.Clear();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                if (String.Equals(nic.Name,adapter,StringComparison.OrdinalIgnoreCase))
                    foreach (var a in nic.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                            local.Add(BitConverter.ToInt32(a.Address.GetAddressBytes(),0));
        }

        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int kind, int reserved);

        // IPv4 TCP_TABLE_OWNER_PID_CONNECTIONS. Both supported node formats require a literal IPv4.
        string Snapshot(long now)
        {
            int size = 0;
            if (GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,4,0) != 122 || size < 4) return null;
            var table = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(table,ref size,false,2,4,0) != 0) return null;
                int rows = Marshal.ReadInt32(table);
                if (rows < 0 || rows > (size-4)/24) return null;
                int established = 0, syn = 0, other = 0, matched = 0;
                var current = new HashSet<int>();
                long maxSyn = 0;
                for (int i=0; i<rows; i++)
                {
                    var row = IntPtr.Add(table,4+i*24);
                    if (Marshal.ReadInt32(row,20) != pid || Marshal.ReadInt32(row,12) != server ||
                        Marshal.ReadByte(row,16)*256 + Marshal.ReadByte(row,17) != port) continue;
                    int state = Marshal.ReadInt32(row);
                    if (state != 3 && state != 5) continue;
                    if (local.Contains(Marshal.ReadInt32(row,4))) matched++; else other++;
                    int key = Marshal.ReadInt32(row,8);
                    long start;
                    if (state == 3)
                    {
                        syn++;
                        current.Add(key);
                        if (!pending.TryGetValue(key,out start)) pending[key] = start = now;
                        maxSyn = Math.Max(maxSyn,now-start);
                    }
                    else
                    {
                        established++;
                        if (pending.TryGetValue(key,out start)) maxDial = Math.Max(maxDial,now-start);
                    }
                }
                foreach (int key in new List<int>(pending.Keys))
                    if (!current.Contains(key)) pending.Remove(key);
                string source = matched+other == 0 || local.Count == 0 ? "unknown" :
                    other == 0 ? "match" : matched == 0 ? "mismatch" : "mixed";
                string snapshot = "nodeTcp synSent=" + syn + " established=" + established + " sourceInterface=" + source;
                if (syn > 0) snapshot += " oldestSynObservedMs=" + maxSyn;
                if (maxDial >= 0) snapshot += " maxSampledDialMs=" + maxDial;
                latest = snapshot;
                if (syn > 0 && now >= nextSynReport)
                {
                    Write(snapshot);
                    maxDial = -1;
                    nextSynReport = now + 1000;
                    nextSummary = now + 30000;
                    previous = snapshot;
                }
                return snapshot;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        long nextSynReport;
        void Sample()
        {
            Write("started");
            long nextFlush = 0;
            try
            {
                while (!stopping)
                {
                    long now = age.ElapsedMilliseconds;
                    if (now >= nextRefresh)
                    {
                        nextRefresh = now + 30000;
                        try { RefreshLocal(); } catch (NetworkInformationException) { local.Clear(); }
                    }
                    string snapshot = Snapshot(now);
                    if (snapshot != null && pending.Count == 0 && (previous == null || now >= nextSummary ||
                        (now < 30000 && snapshot != previous)))
                    {
                        Write(snapshot);
                        maxDial = -1;
                        previous = snapshot;
                        nextSummary = now + 30000;
                    }
                    if (now >= nextFlush) { Flush(); nextFlush = now + (now < 30000 ? 500 : 5000); }
                    if (stop.WaitOne(now < 30000 || pending.Count > 0 ? 200 : 1000)) break;
                }
            }
            catch (Exception) { Write("tcpSample=unavailable"); }
        }
        public void Dispose()
        {
            stopping = true;
            stop.Set();
            input.Dispose();
            if (reader != null && reader.IsAlive) reader.Join(500);
            output.Dispose();
            if (sampler != null && sampler.IsAlive) sampler.Join(1200);
            stop.Dispose();
            Flush();
            if (pid != 0) Write("stopped coreLines=" + lines);
        }
    }
}
