using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;
using ClaudeGuard;

class PackageTest
{
    public static int Source;
    static string file = Process.GetCurrentProcess().MainModule.FileName;
    static int Main()
    {
        const string pfn = "Microsoft.PowerShell_8wekyb3d8bbwe";
        var paths = new[] { file };
        var key = new Guid("d4b77717-561b-4fe0-a18e-67c4e3444eb7");
        try {
            File.WriteAllText(file+".ok","0");
            using(var w = new LoopbackPolicy(key))
            try {
                for(int i=1;i<=6;i++) {
                    var address = i==4 ? IPAddress.Parse("127.0.0.2") : i==5 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
                    var listener = new TcpListener(address,0);
                    listener.Start();
                    try {
                        int dest=((IPEndPoint)listener.LocalEndpoint).Port;
                        using(var client=new TcpClient(address.AddressFamily)) {
                            client.Client.Bind(new IPEndPoint(address,0));
                            Source=((IPEndPoint)client.Client.LocalEndPoint).Port;
                        }
                        var names=new[]{ i==1 ? "Other.Test_8wekyb3d8bbwe" : pfn };
                        int port=i==2 || i==4 ? dest : dest-1;
                        if(i==6) w.Replace(null,0);
                        else {
                            w.Replace(paths,port,names);
                            var changed=new[]{Path.ChangeExtension(file,"alternate.exe")};
                            w.Replace(changed,port,names);
                            if(!w.Rules(changed,port,false,names))throw new Exception("migration");
                            try { w.Replace(paths,0,names); throw new Exception("bad port accepted"); }
                            catch(InvalidDataException) {}
                            if(!w.Rules(changed,port,false,names))throw new Exception("transaction rollback");
                            w.Replace(paths,port,names);
                            if(!w.Rules(paths,port,false,names))throw new Exception("readback");
                        }
                        File.AppendAllText(file+".log","case "+i+" "+Source+" "+dest+" "+address+(i<3||i==6?" allow":" deny")+"\r\n");
                        var sw=Stopwatch.StartNew();
                        while(File.ReadAllText(file+".ok").Trim()!=i.ToString()) {
                            if(sw.ElapsedMilliseconds>10000) throw new Exception("timeout "+i);
                            Thread.Sleep(100);
                        }
                    } finally {listener.Stop();}
                }
            } finally {w.Replace(null,0);}
            File.AppendAllText(file+".log","PASS\r\n");return 0;
        } catch(Exception e) { File.AppendAllText(file+".log",e.ToString());return 1; }
    }
}
