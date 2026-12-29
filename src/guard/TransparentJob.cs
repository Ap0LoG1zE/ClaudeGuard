using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeGuard
{
    // Only the proxy core uses a kill-on-close job. Desktop launches are independent.
    internal sealed class TransparentJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Startup
        {
            internal int size;
            internal IntPtr reserved, desktop, title;
            internal int x,y,w,h,cols,rows,fill,flags;
            internal short show, cb;
            internal IntPtr bytes, stdin, stdout, stderr;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Child { internal IntPtr process, thread; internal int pid, tid; }

        [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr sa, IntPtr name);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job, int kind, byte[] data, int size);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool QueryInformationJobObject(IntPtr job, int kind, [Out] byte[] data, int size, IntPtr used);
        [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
        static extern bool CreateProcess(string file, StringBuilder args, IntPtr pa, IntPtr ta, bool inherit, int flags, IntPtr env, string cwd, ref Startup si, out Child child);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, int code);
        [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr job, int code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        private IntPtr handle;
        internal TransparentJob()
        {
            handle = CreateJobObject(IntPtr.Zero, IntPtr.Zero);
            if (handle == IntPtr.Zero) throw new Win32Exception();
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, BasicLimitInformation.LimitFlags
            byte[] limits = new byte[IntPtr.Size == 8 ? 144 : 112];
            BitConverter.GetBytes(0x2000).CopyTo(limits, 16);
            if (!SetInformationJobObject(handle, 9, limits, limits.Length))
            {
                var error = new Win32Exception();
                CloseHandle(handle);
                handle = IntPtr.Zero;
                throw error;
            }
        }

        // Sanitize only child environments. The tray may stay open for hours.
        internal static bool Excluded(string key)
        {
            switch (key.ToUpperInvariant())
            {
                case "NODE_OPTIONS": case "NODE_USE_ENV_PROXY": case "MIHOMO_CONFIG": case "CLASH_HOME_DIR":
                    return true;
                default:
                    return key.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase);
            }
        }

        static IntPtr ChildEnvironment(int proxyPort)
        {
            var values = new System.Collections.Generic.SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry item in Environment.GetEnvironmentVariables())
                if (!Excluded((string)item.Key)) values[(string)item.Key] = (string)item.Value;
            if (proxyPort > 0)
            {
                string endpoint = AppProxy.Endpoint(proxyPort);
                values["HTTP_PROXY"] = values["HTTPS_PROXY"] = endpoint;
                values["NO_PROXY"] = AppProxy.Loopback;
            }
            var block = new StringBuilder();
            foreach (var item in values) block.Append(item.Key).Append('=').Append(item.Value).Append('\0');
            return Marshal.StringToHGlobalUni(block.ToString());
        }

        internal Process Start(string exe, string args, string cwd)
        {
            if (handle == IntPtr.Zero) throw new ObjectDisposedException("job");
            return Launch(exe, args, cwd, 0, handle);
        }

        internal static Process StartClaude(string exe, int port)
        {
            if (port < 1024 || port > 65535) throw new ArgumentOutOfRangeException("port");
            return StartWithProxy(exe, "--proxy-server=socks5://127.0.0.1:" + port, Path.GetDirectoryName(exe), port);
        }

        internal static Process StartCodex(string exe, int port)
        {
            if (port < 1024 || port > 65535) throw new ArgumentOutOfRangeException("port");
            // Match the registered MSIX shortcut for taskbar grouping and icon lookup.
            // Keep CreateProcess so the proxy environment is established before resume.
            return Launch(exe, "--proxy-server=" + AppProxy.Endpoint(port),
                Path.GetDirectoryName(exe), port, IntPtr.Zero, "OpenAI.Codex_2p2nqsd0c76g0!App");
        }

        internal static Process StartWithProxy(string exe, string args, string cwd, int proxyPort)
        {
            return Launch(exe, args, cwd, proxyPort, IntPtr.Zero);
        }

        static Process Launch(string exe, string args, string cwd, int proxyPort, IntPtr job, string appId = null)
        {
            Startup si = new Startup { size = Marshal.SizeOf(typeof(Startup)) };
            Child child;
            var cmd = new StringBuilder("\"" + exe + "\" " + args);
            IntPtr env = ChildEnvironment(proxyPort);
            try
            {
                if (appId != null)
                {
                    si.title = Marshal.StringToHGlobalUni(appId);
                    si.flags |= 0x1000; // STARTF_TITLEISAPPID
                }
                // CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED
                if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000404,
                    env, cwd, ref si, out child)) throw new Win32Exception();
            }
            finally
            {
                Marshal.FreeHGlobal(si.title);
                Marshal.FreeHGlobal(env);
            }
            Process result = null;
            try
            {
                if (job != IntPtr.Zero && !AssignProcessToJobObject(job, child.process)) throw new Win32Exception();
                result = Process.GetProcessById(child.pid);
                // Pin the process handle before resuming a possibly short-lived child.
                var pinned = result.Handle;
                if (ResumeThread(child.thread) != 1) throw new Win32Exception();
                return result;
            }
            catch { TerminateProcess(child.process, 1); if (result != null) result.Dispose(); throw; }
            finally
            {
                CloseHandle(child.thread);
                CloseHandle(child.process);
            }
        }

        [DllImport("kernel32.dll", SetLastError=true)]
        static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
        static readonly int Session = Process.GetCurrentProcess().SessionId;

        internal static string TargetName(string executable)
        {
            if (executable.IndexOf(@"\claude-code\", StringComparison.OrdinalIgnoreCase) >= 0) return "Claude Code";
            if (Path.GetFileName(executable).Equals("Claude.exe", StringComparison.OrdinalIgnoreCase)) return "Claude Desktop";
            return executable.EndsWith(@"\resources\codex.exe", StringComparison.OrdinalIgnoreCase) ||
                executable.IndexOf(@"\OpenAI\Codex\bin\", StringComparison.OrdinalIgnoreCase) >= 0 ? "Codex CLI" : "Codex";
        }

        // Read-only path and session check. Never claim ownership or queue a restart.
        internal static void FindDesktop(string executable, System.Collections.Generic.Dictionary<int,long> found)
        {
            var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            try
            {
                var path = new StringBuilder(32768);
                foreach (var candidate in candidates)
                {
                    IntPtr query = IntPtr.Zero;
                    try
                    {
                        if (candidate.SessionId != Session) continue;
                        query = OpenProcess(0x1000, false, candidate.Id);
                        if (query == IntPtr.Zero) continue;
                        int length = path.Capacity;
                        if (QueryFullProcessImageName(query, 0, path, ref length) &&
                            String.Equals(path.ToString(), executable, StringComparison.OrdinalIgnoreCase))
                            found[candidate.Id] = candidate.StartTime.ToUniversalTime().Ticks;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                    finally { if (query != IntPtr.Zero) CloseHandle(query); }
                }
            }
            finally { foreach (var candidate in candidates) candidate.Dispose(); }
        }

        bool HasProcesses()
        {
            if (handle == IntPtr.Zero) return false;
            // JOBOBJECT_BASIC_ACCOUNTING_INFORMATION.ActiveProcesses
            byte[] counts = new byte[48];
            if (!QueryInformationJobObject(handle, 1, counts, counts.Length, IntPtr.Zero))
                throw new Win32Exception();
            return BitConverter.ToUInt32(counts, 40) != 0;
        }

        internal bool Occupied { get { return HasProcesses(); } }

        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                TerminateJobObject(handle, 1);
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 3000 && Occupied) System.Threading.Thread.Sleep(10);
            }
            finally
            {
                CloseHandle(handle);
                handle = IntPtr.Zero;
            }
        }
    }
}
