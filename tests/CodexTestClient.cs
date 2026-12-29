using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
class CodexTestClient
{
    [StructLayout(LayoutKind.Sequential)]
    struct Startup
    {
        public int cb;
        public IntPtr reserved, desktop, title;
        public int x,y,w,h,cols,rows,fill,flags;
        public short show, cbReserved;
        public IntPtr bytes, stdin, stdout, stderr;
    }
    [DllImport("kernel32.dll")]
    static extern void GetStartupInfoW(out Startup startup);

    static int Main(string[] args)
    {
        const string endpoint = "http://127.0.0.1:21981";
        if (Environment.GetEnvironmentVariable("HTTP_PROXY") != endpoint ||
            Environment.GetEnvironmentVariable("HTTPS_PROXY") != endpoint ||
            Environment.GetEnvironmentVariable("NO_PROXY") != "localhost,127.0.0.1,::1" ||
            !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("ALL_PROXY"))) return 31;
        if (args.Length != 1) return 32;
        if (args[0] == "child") return 0;
        if (args[0] == "--proxy-server=socks5://127.0.0.1:21981") return 0;
        if (args[0] != "--proxy-server=" + endpoint) return 33;
        Startup startup;
        GetStartupInfoW(out startup);
        if ((startup.flags & 0x1000) == 0) return 34;
        if (Marshal.PtrToStringUni(startup.title) != "OpenAI.Codex_2p2nqsd0c76g0!App") return 35;
        var info = new ProcessStartInfo(Environment.GetCommandLineArgs()[0], "child");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        using (var child = Process.Start(info))
        {
            child.WaitForExit();
            return child.ExitCode;
        }
    }
}
