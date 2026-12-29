using System;
using System.Diagnostics;
class CodexTestClient
{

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
