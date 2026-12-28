using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeGuard
{
    // The child must never execute before KILL_ON_JOB_CLOSE applies to its tree.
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
        // Unrelated pre-existing jobs cannot share a single nested child job.
        readonly System.Collections.Generic.List<TransparentJob> nested =
            new System.Collections.Generic.List<TransparentJob>();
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
                string endpoint = "http://127.0.0.1:" + proxyPort;
                values["HTTP_PROXY"] = values["HTTPS_PROXY"] = endpoint;
                values["NO_PROXY"] = "localhost,127.0.0.1,::1";
            }
            var block = new StringBuilder();
            foreach (var item in values) block.Append(item.Key).Append('=').Append(item.Value).Append('\0');
            return Marshal.StringToHGlobalUni(block.ToString());
        }

        internal Process Start(string exe, string args, string cwd)
        {
            return StartWithProxy(exe, args, cwd, 0);
        }

        internal Process StartWithProxy(string exe, string args, string cwd, int proxyPort)
        {
            if (handle == IntPtr.Zero) throw new ObjectDisposedException("job");
            Startup si = new Startup { size = Marshal.SizeOf(typeof(Startup)) };
            Child child;
            var cmd = new StringBuilder("\"" + exe + "\" " + args);
            IntPtr env = ChildEnvironment(proxyPort);
            try
            {
                // CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED
                if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000404,
                    env, cwd, ref si, out child)) throw new Win32Exception();
            }
            finally { Marshal.FreeHGlobal(env); }
            try
            {
                if (!AssignProcessToJobObject(handle, child.process)) throw new Win32Exception();
                var result = Process.GetProcessById(child.pid);
                // Pin the process handle before resuming a possibly short-lived child.
                var pinned = result.Handle;
                if (ResumeThread(child.thread) != 1) throw new Win32Exception();
                return result;
            }
            catch { TerminateProcess(child.process, 1); throw; }
            finally { CloseHandle(child.thread); CloseHandle(child.process); }
        }

        [DllImport("kernel32.dll", SetLastError=true)]
        static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool member);

        static readonly int Session = Process.GetCurrentProcess().SessionId;

        // A manual launch keeps its original parent. Pin the PID while validating
        // its image and assigning it to the same kill-on-close job as tray launches.
        bool Owns(IntPtr query)
        {
            bool member;
            if (IsProcessInJob(query, handle, out member) && member) return true;
            foreach (var child in nested)
                if (IsProcessInJob(query, child.handle, out member) && member) return true;
            return false;
        }

        internal static string TargetName(string executable)
        {
            if (executable.IndexOf(@"\claude-code\", StringComparison.OrdinalIgnoreCase) >= 0) return "Claude Code";
            if (Path.GetFileName(executable).Equals("Claude.exe", StringComparison.OrdinalIgnoreCase)) return "Claude Desktop";
            return executable.EndsWith(@"\resources\codex.exe", StringComparison.OrdinalIgnoreCase) ? "Codex CLI" : "Codex";
        }

        internal void Capture(string executable)
        {
            for (int i = nested.Count - 1; i >= 0; --i)
            {
                if (nested[i].Active) continue;
                nested[i].Dispose();
                nested.RemoveAt(i);
            }
            foreach (var candidate in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
            using (candidate)
            {
                IntPtr query = OpenProcess(0x1000, false, candidate.Id);
                if (query == IntPtr.Zero) continue;
                try
                {
                    var path = new StringBuilder(32768);
                    int length = path.Capacity;
                    if (!QueryFullProcessImageName(query, 0, path, ref length) ||
                        !String.Equals(path.ToString(), executable, StringComparison.OrdinalIgnoreCase) ||
                        candidate.SessionId != Session) continue;
                    if (Owns(query)) continue;
                    bool inJob;
                    bool separate = IsProcessInJob(query, IntPtr.Zero, out inJob) && inJob;
                    TransparentJob branch = separate ? new TransparentJob() : null;
                    IntPtr process = OpenProcess(0x101, false, candidate.Id);
                    try
                    {
                        if (process != IntPtr.Zero && AssignProcessToJobObject(separate ? branch.handle : handle, process))
                        {
                            if (separate) { nested.Add(branch); branch = null; }
                            continue;
                        }
                        int error = Marshal.GetLastWin32Error();
                        if (candidate.HasExited || Owns(query)) continue;
                        string name = TargetName(executable);
                        GuardLog.Write("Capture failed: " + name + " PID=" + candidate.Id +
                            " nested=" + separate + " operation=" + (process == IntPtr.Zero ? "open" : "assign") + " win32=" + error);
                        throw new InvalidDataException("无法接管 " + name + "（PID " + candidate.Id +
                            "，系统错误 " + error + "）。请保存工作并退出该程序，再从托盘启动。");
                    }
                    finally
                    {
                        if (process != IntPtr.Zero) CloseHandle(process);
                        if (branch != null) branch.Dispose();
                    }
                }
                finally { CloseHandle(query); }
            }
        }

        internal bool Active
        {
            get
            {
                if (handle == IntPtr.Zero) return false;
                foreach (var child in nested) if (child.Active) return true;
                // JOBOBJECT_BASIC_ACCOUNTING_INFORMATION.ActiveProcesses
                byte[] counts = new byte[48];
                if (!QueryInformationJobObject(handle, 1, counts, counts.Length, IntPtr.Zero))
                    throw new Win32Exception();
                return BitConverter.ToUInt32(counts, 40) != 0;
            }
        }
        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            foreach (var child in nested) child.Dispose();
            nested.Clear();
            try
            {
                TerminateJobObject(handle, 1);
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 3000 && Active) System.Threading.Thread.Sleep(10);
            }
            finally { CloseHandle(handle); handle = IntPtr.Zero; }
        }
    }
}
