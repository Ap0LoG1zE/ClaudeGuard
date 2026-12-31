using System;
using System.Runtime.InteropServices;

namespace ClaudeGuard
{
    internal static class TransparentPorts
    {
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int kind, int reserved);
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sort, int family, int kind, int reserved);

        // TCP_TABLE_OWNER_PID_LISTENER and UDP_TABLE_OWNER_PID use different row layouts.
        static uint Query(IntPtr ptr, ref int size, bool tcp, bool ipv6)
        {
            int family = ipv6 ? 23 : 2;
            return tcp ? GetExtendedTcpTable(ptr, ref size, false, family, 3, 0)
                       : GetExtendedUdpTable(ptr, ref size, false, family, 1, 0);
        }
        static bool Check(int pid, int port, bool tcp, bool ipv6)
        {
            int size = 0;
            if (Query(IntPtr.Zero, ref size, tcp, ipv6) != 122 || size < 4) return false;
            var table = Marshal.AllocHGlobal(size);
            try
            {
                if (Query(table, ref size, tcp, ipv6) != 0) return false;
                int rows = Marshal.ReadInt32(table);
                int stride = ipv6 ? (tcp ? 56 : 28) : (tcp ? 24 : 12);
                int offset = ipv6 ? 20 : (tcp ? 8 : 4);
                if (rows < 0 || rows > (size - 4) / stride) return false;
                bool found = false;
                for (int i = 0; i < rows; i++)
                {
                    var row = IntPtr.Add(table, 4 + i * stride);
                    if ((Marshal.ReadByte(row, offset) * 256 + Marshal.ReadByte(row, offset + 1)) != port) continue;
                    if (ipv6 || Marshal.ReadInt32(row, stride - 4) != pid ||
                        Marshal.ReadInt32(row, tcp ? 4 : 0) != 0x0100007f) return false;
                    found = true;
                }
                return ipv6 || found;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        internal static bool Owned(int pid, int port)
        {
            return Check(pid, port, true, false) && Check(pid, port, false, false)
                && Check(pid, port, true, true) && Check(pid, port, false, true);
        }
    }
}
