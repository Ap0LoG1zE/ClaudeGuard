using System;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Diagnostics;
using System.Threading;
using ClaudeGuard;

class LoopbackTest
{
    static int Port(TcpListener l) { return ((IPEndPoint)l.LocalEndpoint).Port; }
    static void Probe(IPAddress addr, int port, bool expected)
    {
        using (var tcp = new TcpClient(addr.AddressFamily))
        {
            try { tcp.Connect(addr,port); }
            catch (SocketException e) { if (!expected && e.SocketErrorCode == SocketError.AccessDenied) return; throw; }
            if (!expected) throw new Exception("Unexpected connection to " + addr + ":" + port);
        }
    }
    static void Datagram(int port, bool allowed)
    {
        using (var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback,port)))
        using (var sender = new UdpClient(AddressFamily.InterNetwork))
        {
            try { sender.Send(new byte[] { 1 }, 1, new IPEndPoint(IPAddress.Loopback,port)); }
            catch (SocketException e) { if (!allowed && e.SocketErrorCode == SocketError.AccessDenied) return; throw; }
            if (receiver.Client.Poll(500000,SelectMode.SelectRead) != allowed) throw new Exception("UDP policy mismatch");
        }
    }
    static int Main(string[] args)
    {
        string path = Process.GetCurrentProcess().MainModule.FileName;
        string log = path + ".log";
        var paths = new[] {path};
        var key = new Guid("0122cf87-7fe9-4349-934f-7c07412a7bba");
        if (args.Length == 1)
        {
            using (var read = new LoopbackPolicy(key))
                return read.Rules(paths,Int32.Parse(args[0]),false) ? 0 : 1;
        }
        try {
            var a = new TcpListener(IPAddress.Loopback,0);
            var b = new TcpListener(IPAddress.Loopback,0);
            var v6 = new TcpListener(IPAddress.IPv6Loopback,0);
            a.Start(); b.Start(); v6.Start();
            var alias = new TcpListener(IPAddress.Parse("127.0.0.2"),Port(a)); alias.Start();
            int first = Port(a), second = Port(b);
            File.WriteAllText(log,"baseline\r\n");
            using (var w = new LoopbackPolicy(key))
            {
                try {
                    w.Replace(null,0);
                    Probe(IPAddress.Loopback,first,true);
                    Probe(IPAddress.Loopback,second,true);
                    Probe(IPAddress.IPv6Loopback,Port(v6),true);
                    Probe(IPAddress.Parse("127.0.0.2"),first,true);
                    Datagram(first,true); Datagram(second,true);
                    w.Replace(paths,first);
                    File.AppendAllText(log,"installed " + first + " " + second + "\r\n");
                    Thread.Sleep(4000);
                    Probe(IPAddress.Loopback,first,true);
                    Probe(IPAddress.Loopback,second,false);
                    Probe(IPAddress.Parse("127.0.0.2"),first,false);
                    Datagram(first,true); Datagram(second,false);
                    Probe(IPAddress.IPv6Loopback,Port(v6),false);
                    File.AppendAllText(log,"ports passed\r\n");
                    try { w.Replace(new[]{path + ".missing",path},0); throw new Exception("invalid accepted"); }
                    catch (InvalidDataException) {}
                    if (!w.Rules(paths,first,false)) throw new Exception("rollback failed");
                    w.Replace(paths,second);
                    Probe(IPAddress.Loopback,first,false);
                    Probe(IPAddress.Loopback,second,true);
                    var packages = new[] { "ClaudeGuard.IsolatedTest_8wekyb3d8bbwe" };
                    w.Replace(paths,second,packages);
                    if(!w.Rules(paths,second,false,packages) ||
                       w.Rules(paths,second,false,new[]{"ClaudeGuard.Other_8wekyb3d8bbwe"}))
                        throw new Exception("package scope mismatch");
                    Probe(IPAddress.Loopback,second,true);
                    Probe(IPAddress.Loopback,first,false);
                    File.AppendAllText(log,"migration passed\r\n");
                } finally { w.Replace(null,0); }
                Probe(IPAddress.Loopback,first,true);
                if (w.Rules(paths,second,false)) throw new Exception("cleanup failed");
            }
            File.AppendAllText(log,"PASS\r\n");
            return 0;
        } catch (Exception e) { File.AppendAllText(log,e.ToString()); return 1; }
    }
}
