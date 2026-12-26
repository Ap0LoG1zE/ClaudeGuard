using System;
using System.Runtime.InteropServices;

namespace ClaudeGuard
{
    public static class Elevation
    {
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out uint info, int length, out int returned);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("kernel32.dll")]
        private static extern IntPtr CloseHandle(IntPtr handle);

        public static bool IsElevated()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), 8, out token)) return false;
                uint elevated;
                int returned;
                if (!GetTokenInformation(token, 20, out elevated, 4, out returned)) return false;
                return elevated != 0;
            }
            catch { return false; }
            finally { if (token != IntPtr.Zero) CloseHandle(token); }
        }
    }
}
