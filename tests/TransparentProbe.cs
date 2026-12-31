using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace ClaudeGuard
{
    // Only echoes a random challenge sent to a documentation address. Never relays data.
    internal static class TransparentProbe
    {
        // Offline integration fixture. The service rule points only at CGProbe.exe.
        static int Main(string[] args)
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                if (args.Length == 2 && args[0] == "serve")
                {
                    Verify(Path.Combine(dir, "CGProbe.exe"), Int32.Parse(args[1]));
                    return 0;
                }
                if (args.Length == 3 && args[0] == "request")
                {
                    if (File.Exists(Path.Combine(dir, "child-mode")))
                    {
                        using (var child = Process.Start(new ProcessStartInfo(Path.Combine(dir,"CGLeaf.exe"),
                            "leaf " + args[1] + " " + args[2]) {UseShellExecute=false}))
                            return child.WaitForExit(10000) ? child.ExitCode : 1;
                    }
                }
                if (args.Length != 3 || (args[0] != "leaf" && args[0] != "request")) return 2;
                return Client(Int32.Parse(args[1]), Convert.FromBase64String(args[2]));
            }
            catch { return 1; }
        }

        const string TestHost = "192.0.2.17";
        static byte[] Read(Stream s, int size)
        {
            var data = new byte[size];
            for (int pos = 0; pos < size;)
            {
                int n = s.Read(data, pos, size - pos);
                if (n == 0) throw new EndOfStreamException();
                pos += n;
            }
            return data;
        }
        static void Send(Stream s, byte[] data) { s.Write(data, 0, data.Length); }

        internal static int Client(int port, byte[] nonce)
        {
            if (nonce.Length != 16 || port < 20000 || port >= 50000) return 2;
            byte[] answer = nonce.Reverse().ToArray();
            using (var tcp = new TcpClient())
            {
                tcp.ReceiveTimeout = tcp.SendTimeout = 4000;
                var pending = tcp.BeginConnect(TestHost, port, null, null);
                if (!pending.AsyncWaitHandle.WaitOne(4000)) return 1;
                tcp.EndConnect(pending);
                Send(tcp.GetStream(), nonce);
                if (!Read(tcp.GetStream(), nonce.Length).SequenceEqual(answer)) return 1;
            }
            using (var udp = new UdpClient())
            {
                udp.Client.ReceiveTimeout = 4000;
                udp.Connect(TestHost, port);
                udp.Send(nonce, nonce.Length);
                IPEndPoint peer = null;
                return udp.Receive(ref peer).SequenceEqual(answer) ? 0 : 1;
            }
        }

        static void Challenge(TcpClient tcp, byte[] target, byte[] nonce, bool datagram, Process client)
        {
            tcp.ReceiveTimeout = tcp.SendTimeout = 4000;
            Stream s = tcp.GetStream();
            if (s.ReadByte() != 5 || !Read(s, s.ReadByte()).Contains((byte)0)) throw Failed();
            Send(s, new byte[] {5,0});
            var req = Read(s, 4);
            if (req[0] != 5 || req[1] != (datagram ? 3 : 1) || req[2] != 0 ||
                (req[3] != 1 && req[3] != 4)) throw Failed();
            byte[] dest = Read(s, req[3] == 1 ? 6 : 18);
            byte[] reply = {5,0,0,1,127,0,0,1,target[4],target[5]};
            byte[] answer = nonce.Reverse().ToArray();
            if (!datagram)
            {
                if (!dest.SequenceEqual(target)) throw Failed();
                Send(s, reply);
                if (!Read(s, nonce.Length).SequenceEqual(nonce)) throw Failed();
                Send(s, answer);
                return;
            }
            using (var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                udp.Client.ReceiveTimeout = 4000;
                int port = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
                reply[8] = (byte)(port >> 8);
                reply[9] = (byte)port;
                Send(s, reply);
                IPEndPoint sender = null;
                var header = new byte[] {0,0,0,1}.Concat(target);
                if (!udp.Receive(ref sender).SequenceEqual(header.Concat(nonce))) throw Failed();
                var response = header.Concat(answer).ToArray();
                udp.Send(response, response.Length, sender);
                if (!client.WaitForExit(5000) || client.ExitCode != 0) throw Failed();
            }
        }
        static InvalidDataException Failed() { return new InvalidDataException("子进程 TCP/UDP 探测未通过。"); }

        internal static void Verify(string gate, int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.ExclusiveAddressUse = true;
            var nonce = Guid.NewGuid().ToByteArray();
            int dest = 20000 + BitConverter.ToUInt16(nonce, 0) % 30000;
            var target = new byte[] {192,0,2,17,(byte)(dest >> 8),(byte)dest};
            try
            {
                listener.Start();
                using (var job = new TransparentJob())
                using (var child = job.Start(gate, "request " + dest + " " + Convert.ToBase64String(nonce), Path.GetDirectoryName(gate)))
                {
                    var timer = Stopwatch.StartNew();
                    for (int i = 0; i < 2; i++)
                    {
                        while (!listener.Pending())
                        {
                            if (child.HasExited || timer.ElapsedMilliseconds > 10000) throw Failed();
                            Thread.Sleep(20);
                        }
                        using (var tcp = listener.AcceptTcpClient())
                            Challenge(tcp, target, nonce, i == 1, child);
                    }
                }
            }
            catch (Exception) { throw Failed(); }
            finally { listener.Stop(); }
        }
    }
}
