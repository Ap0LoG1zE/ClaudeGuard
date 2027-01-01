using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ClaudeGuard
{
    // Observe existing desktop processes without assigning them to a Job. A Guard
    // restart loses parentage, but the main process retains its launch switches.
    internal sealed class DesktopHandoff
    {
        internal enum State { Idle, Checking, Running, Waiting, Unknown, Helper }
        readonly string[] paths;
        readonly string expected;
        readonly bool packaged;
        readonly Stopwatch clock = Stopwatch.StartNew();
        long seen = -1, gone = -1, retry;
        bool pending;
        Task<State> query;
        string snapshot;
        State cached;
        int rootId;
        long rootCreated;

        internal DesktopHandoff(string[] paths, int port, bool httpProxy)
        {
            this.paths = paths;
            packaged = httpProxy && paths.Any(p => p.IndexOf(@"\WindowsApps\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0);
            expected = httpProxy ? AppProxy.Endpoint(port) : "socks5://127.0.0.1:" + port;
        }

        [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
        static extern IntPtr CommandLineToArgvW(string command, out int count);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr data);

        // Never log or persist a command line. Helpers usually lack the root's proxy flag.
        internal State Classify(string command)
        {
            if (String.IsNullOrWhiteSpace(command)) return State.Unknown;
            int count;
            IntPtr argv = CommandLineToArgvW(command, out count);
            if (argv == IntPtr.Zero) return State.Unknown;
            try
            {
                string proxy = null;
                for (int i = 1; i < count; i++)
                {
                    string arg = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                    if (arg == "--") break;
                    if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase) && arg.Length > 7)
                        return State.Helper;
                    if (arg.StartsWith("--proxy-server=", StringComparison.OrdinalIgnoreCase))
                        proxy = arg.Substring("--proxy-server=".Length);
                    if (arg == "--no-proxy-server" || arg.StartsWith("--proxy-pac-url=")) return State.Waiting;
                }
                return String.Equals(proxy, expected, StringComparison.OrdinalIgnoreCase) ? State.Running : State.Waiting;
            }
            finally { LocalFree(argv); }
        }

        State Inspect(Dictionary<int,long> processes)
        {
            try
            {
                var filter = String.Join(" OR ", processes.Keys.Select(id => "ProcessId=" + id));
                using (var search = new ManagementObjectSearcher("SELECT ProcessId,CommandLine FROM Win32_Process WHERE " + filter))
                using (var rows = search.Get())
                {
                    int helpers = 0;
                    bool external = false, unknown = false;
                    foreach (ManagementObject row in rows)
                    using (row)
                    {
                        State state = Classify(row["CommandLine"] as string);
                        if (packaged && state == State.Running)
                        {
                            bool? identity = TransparentJob.HasCodexIdentity(Convert.ToInt32(row["ProcessId"]));
                            if (!identity.HasValue) state = State.Unknown;
                            else if (!identity.Value) state = State.Waiting;
                        }
                        if (state == State.Running)
                        {
                            rootId = Convert.ToInt32(row["ProcessId"]);
                            rootCreated = processes[rootId];
                            return state;
                        }
                        if (state == State.Helper) helpers++;
                        if (state == State.Waiting) external = true;
                        if (state == State.Unknown) unknown = true;
                    }
                    // An orphaned Chromium helper must not hold the desktop slot.
                    // Incomplete WMI results are not evidence that the main process exited.
                    if (helpers == processes.Count) return State.Idle;
                    return external && !unknown ? State.Waiting : State.Unknown;
                }
            }
            catch (ManagementException) { return State.Unknown; }
            catch (COMException) { return State.Unknown; }
            catch (UnauthorizedAccessException) { return State.Unknown; }
        }

        // Keep WMI off the firewall/engine health loop. Discard stale responses,
        // including those for processes whose PID has since been reused.
        State Observe()
        {
            var found = new Dictionary<int,long>();
            foreach (var path in paths) TransparentJob.FindDesktop(path, found);
            if (found.Count == 0) return State.Idle;
            // Renderer churn must not repeatedly invalidate a verified main process.
            long created;
            if (query == null && cached == State.Running && found.TryGetValue(rootId, out created) &&
                created == rootCreated) return State.Running;
            string key = String.Join(",", found.OrderBy(x => x.Key).Select(x => x.Key + ":" + x.Value));
            if (query != null)
            {
                if (!query.IsCompleted) return State.Checking;
                cached = query.IsFaulted ? State.Unknown : query.Result;
                query = null;
                retry = clock.ElapsedMilliseconds + 3000;
            }
            if (snapshot == key && (cached != State.Unknown || clock.ElapsedMilliseconds < retry)) return cached;
            snapshot = key;
            query = Task.Run(() => Inspect(found));
            return State.Checking;
        }

        internal bool Pending { get { return pending; } }

        internal State Poll(bool request, Action launch, Action notify)
        {
            State state = Observe();
            long now = clock.ElapsedMilliseconds;
            if (state != State.Idle) gone = -1;
            if (state == State.Running)
            {
                pending = false;
                seen = -1;
                return state;
            }
            if (state == State.Waiting)
            {
                if (seen < 0) seen = now;
                if (!pending && (request || now - seen >= 700))
                {
                    pending = true;
                    notify();
                }
            }
            if (state != State.Idle)
                return pending ? State.Waiting : state == State.Waiting ? State.Checking : state;
            seen = -1;
            if (pending)
            {
                if (gone < 0) gone = now;
                if (now - gone < 700) return State.Waiting;
            }
            if (!pending && !request) return State.Idle;
            try { launch(); }
            finally { pending = false; gone = -1; }
            return State.Running;
        }
    }
}
