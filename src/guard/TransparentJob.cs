using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeGuard
{
    // Only the proxy core uses a kill-on-close job. Desktop launches are independent.
    internal sealed partial class TransparentJob : IDisposable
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

        internal const string CodexFamily = "OpenAI.Codex_2p2nqsd0c76g0";
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int GetPackageFullName(IntPtr process, ref int length, StringBuilder name);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder name);

        static void CheckCodexIdentity(IntPtr process, string exe)
        {
            var name = new StringBuilder(512);
            int length = name.Capacity;
            string package = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(exe)));
            if (GetPackageFullName(process, ref length, name) != 0 ||
                !String.Equals(name.ToString(), package, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Codex 程序包身份或版本不匹配，请重新检查应用更新。");
            length = name.Capacity;
            if (GetApplicationUserModelId(process, ref length, name) != 0 || name.ToString() != CodexFamily + "!App")
                throw new InvalidDataException("Codex 启动入口不匹配。");
            var image = new StringBuilder(32768);
            length = image.Capacity;
            if (!QueryFullProcessImageName(process, 0, image, ref length) ||
                !String.Equals(image.ToString(), exe, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Codex 实际路径与防火墙保护路径不匹配。");
        }

        internal static bool? HasCodexIdentity(int pid)
        {
            IntPtr process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return null;
            try
            {
                var id = new StringBuilder(512);
                int length = id.Capacity;
                int error = GetPackageFullName(process, ref length, id);
                if (error == 15700) return false;
                if (error != 0) return null;
                length = id.Capacity;
                error = GetApplicationUserModelId(process, ref length, id);
                if (error == 15703) return false;
                if (error != 0) return null;
                return id.ToString() == CodexFamily + "!App";
            }
            finally { CloseHandle(process); }
        }

        static string CodexArgument(int port) { return "--proxy-server=" + AppProxy.Endpoint(port); }

        internal static string AntigravityArgument(int port) { return "--proxy-server=" + AppProxy.Endpoint(port); }

        internal static Process StartAntigravity(string exe, int port)
        {
            if (!String.Equals(exe, Antigravity.Desktop, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Antigravity 主程序路径不匹配。");
            try { return StartWithProxy(exe, AntigravityArgument(port), Path.GetDirectoryName(exe), port); }
            catch (Win32Exception ex) { throw new InvalidDataException("Windows 错误 " + ex.NativeErrorCode, ex); }
        }

        internal static Process StartCodex(string exe, int port)
        {
            try { return LaunchCodex(exe, port, false); }
            catch (Win32Exception ex)
            {
                throw new InvalidDataException("请检查 Codex 应用执行别名。Windows 错误 " + ex.NativeErrorCode, ex);
            }
        }

        // The registered execution alias supplies the package token. A window
        // AppUserModelID alone cannot give the process a package identity.
        static Process LaunchCodex(string exe, int port, bool checkOnly)
        {
            if (port < 1024 || port > 65535) throw new ArgumentOutOfRangeException("port");
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\WindowsApps", CodexFamily, "chatgpt-desktop.exe");
            if (!File.Exists(alias)) throw new InvalidDataException("找不到 Codex 的 chatgpt-desktop.exe 应用执行别名，请检查 Windows 应用执行别名和 Codex 安装。");
            return Launch(exe, CodexArgument(port),
                Path.GetDirectoryName(exe), port, IntPtr.Zero, alias, checkOnly);
        }

        internal static Process StartWithProxy(string exe, string args, string cwd, int proxyPort)
        {
            return Launch(exe, args, cwd, proxyPort, IntPtr.Zero);
        }

        static Process Launch(string exe, string args, string cwd, int proxyPort, IntPtr job, string alias = null, bool checkOnly = false, CoreDiagnostics log = null)
        {
            Startup si = new Startup { size = Marshal.SizeOf(typeof(Startup)) };
            Child child;
            var cmd = new StringBuilder("\"" + exe + "\" " + args);
            IntPtr env = ChildEnvironment(proxyPort);
            try
            {
                // CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED
                if (log != null) child = CreateCore(exe,cmd,env,cwd,log);
                else if (!CreateProcess(alias ?? exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000404,
                    env, cwd, ref si, out child)) throw new Win32Exception();
            }
            finally
            {
                Marshal.FreeHGlobal(env);
            }
            Process result = null;
            try
            {
                if (alias != null) CheckCodexIdentity(child.process, exe);
                if (checkOnly)
                {
                    // The diagnostic never resumes the new process or touches an existing instance.
                    if (!TerminateProcess(child.process, 0)) throw new Win32Exception();
                    return null;
                }
                if (job != IntPtr.Zero && !AssignProcessToJobObject(job, child.process)) throw new Win32Exception();
                result = Process.GetProcessById(child.pid);
                // Pin the process handle before resuming a possibly short-lived child.
                var pinned = result.Handle;
                if (log != null) log.Start(child.pid);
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
            if (Antigravity.Contains(executable)) return "Antigravity";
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
                if (diagnostics != null) diagnostics.Dispose();
            }
        }
    }
}
