using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeGuard
{
    // Only used if the direct-outbound firewall can no longer be verified.
    // Never act on a PID supplied by a file. Query and suspend using the same handle.
    internal static class ClientPause
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int rights, bool inherit, int id);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr process);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder image, ref int size);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr process, out long start, out long end, out long kernel, out long user);
        [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr process);
        [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr process);

        internal static int Pause(TransparentConfig cfg)
        {
            return Change(TransparentDesktop.Root, cfg.ExtraPaths.Where(p => !Antigravity.Contains(p)).Concat(new[] { cfg.Desktop }).ToArray(), true);
        }

        internal static void Restore(TransparentConfig cfg)
        {
            Change(TransparentDesktop.Root, cfg.ExtraPaths.Where(p => !Antigravity.Contains(p)).Concat(new[] { cfg.Desktop }).ToArray(), false);
        }

        internal static int Change(string root, string[] targets, bool pause)
        {
            string dir = Path.Combine(root, "paused");
            if (!pause && !Directory.Exists(dir)) return 0;
            int count = 0;
            Directory.CreateDirectory(dir);
            var paths = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
            int session = Process.GetCurrentProcess().SessionId;
            foreach (string name in paths.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (Process p in Process.GetProcessesByName(name))
            using (p)
            {
                IntPtr h = IntPtr.Zero;
                try
                {
                    if (p.SessionId != session || p.Id == Process.GetCurrentProcess().Id) continue;
                    h = OpenProcess(0x1800,false,p.Id);
                    if (h == IntPtr.Zero) { if (pause) GuardLog.Write("Pause: access denied PID " + p.Id); continue; }
                    var path = new StringBuilder(32768);
                    int size = path.Capacity;
                    long start, end, kernel, user;
                    if (!QueryFullProcessImageName(h,0,path,ref size) || !paths.Contains(path.ToString()) ||
                        !GetProcessTimes(h,out start,out end,out kernel,out user)) continue;
                    string marker = Path.Combine(dir, p.Id + "-" + start + ".pause");
                    if (pause == File.Exists(marker)) continue;
                    if (pause)
                    {
                        using (File.Create(marker)) { }
                        if (NtSuspendProcess(h) != 0) { File.Delete(marker); GuardLog.Write("Pause failed PID " + p.Id); }
                        else count++;
                    }
                    else if (NtResumeProcess(h) == 0) { File.Delete(marker); count++; }
                    else GuardLog.Write("Resume failed PID " + p.Id);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                finally { if (h != IntPtr.Zero) CloseHandle(h); }
            }
            return count;
        }
    }
}
