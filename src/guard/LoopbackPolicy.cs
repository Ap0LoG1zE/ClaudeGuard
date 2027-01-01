using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;

namespace ClaudeGuard
{
    // A dedicated persistent ALE sublayer. No PERMIT overrides another firewall's decision.
    internal sealed class LoopbackPolicy : IDisposable
    {
        const string Dll = "fwpuclnt.dll";
        const uint Persistent = 1, Block = 0x1001, NotFound = 0x80320003, NoLayer = 0x80320007;
        const uint U16 = 2, U32 = 3, ByteBlob = 12, Equal = 0, AllSet = 6, NotEqual = 10;
        static readonly Guid V4 = new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
        static readonly Guid V6 = new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
        static readonly Guid Application = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
        static readonly Guid Flags = new Guid("632ce23b-5167-435c-86d7-e903684aa80c");
        static readonly Guid Address = new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
        static readonly Guid Port = new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b");
        static readonly Guid GuardLayer = new Guid("597af641-5583-4623-a02a-14761f76d805");
        static readonly Guid PackageFamily = new Guid("81bc78fb-f28d-4886-a604-6acc261f261b");
        const uint SecurityDescriptor = 14;
        const string ClaudeFamily = "Claude_pzs8sxrjxfjjc";
        const string Title = "ClaudeGuard Loopback";
        readonly Guid layer;
        readonly IntPtr engine;
        static readonly byte[] ReadAcl = BuildAcl();

        static byte[] BuildAcl()
        {
            // FWPM_ACTRL_READ for the unelevated tray, administration only by SYSTEM/admins.
            var sd = new RawSecurityDescriptor("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x80;;;AU)");
            var bytes = new byte[sd.BinaryLength];
            sd.GetBinaryForm(bytes, 0);
            return bytes;
        }

        [StructLayout(LayoutKind.Sequential)] struct Blob { public uint Size; public IntPtr Data; }
        [StructLayout(LayoutKind.Sequential)] struct Value { public uint Type; public IntPtr Data; }
        [StructLayout(LayoutKind.Sequential)] struct Condition
        {
            public Guid Field; public uint Match; public Value Value;
            public Condition(Guid field, uint match, uint type, IntPtr data)
            { Field = field; Match = match; Value = new Value { Type = type, Data = data }; }
        }
        [StructLayout(LayoutKind.Sequential)] struct SubLayer
        {
            public Guid Key; public IntPtr Name, Description; public uint Flags; public IntPtr Provider;
            public Blob Data; public ushort Weight;
        }
        [StructLayout(LayoutKind.Sequential)] struct Filter
        {
            public Guid Key; public IntPtr Name, Description; public uint Flags; public IntPtr Provider;
            public Blob Data; public Guid Layer, SubLayer; public Value Weight;
            public uint Count; public IntPtr Conditions; public uint Action; public Guid ActionKey;
            public ulong Context1, Context2; public IntPtr Reserved; public ulong Id; public Value EffectiveWeight;
        }

        [DllImport(Dll)] static extern uint FwpmEngineOpen0(IntPtr server, uint auth, IntPtr identity, IntPtr session, out IntPtr engine);
        [DllImport(Dll)] static extern uint FwpmEngineClose0(IntPtr engine);
        [DllImport(Dll)] static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);
        [DllImport(Dll)] static extern uint FwpmTransactionCommit0(IntPtr engine);
        [DllImport(Dll)] static extern uint FwpmTransactionAbort0(IntPtr engine);
        [DllImport(Dll)] static extern void FwpmFreeMemory0(ref IntPtr data);
        [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)] static extern uint FwpmGetAppIdFromFileName0(string path, out IntPtr data);
        [DllImport(Dll)] static extern uint FwpmSubLayerAdd0(IntPtr engine, ref SubLayer layer, byte[] acl);
        [DllImport(Dll)] static extern uint FwpmSubLayerDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport(Dll)] static extern uint FwpmSubLayerGetByKey0(IntPtr engine, ref Guid key, out IntPtr ptr);
        [DllImport(Dll)] static extern uint FwpmFilterGetByKey0(IntPtr engine, ref Guid key, out IntPtr ptr);
        [DllImport(Dll)] static extern uint FwpmFilterAdd0(IntPtr engine, ref Filter filter, byte[] acl, out ulong id);
        [DllImport(Dll)] static extern uint FwpmFilterDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport(Dll)] static extern uint FwpmFilterCreateEnumHandle0(IntPtr engine, IntPtr template, out IntPtr handle);
        [DllImport(Dll)] static extern uint FwpmFilterEnum0(IntPtr engine, IntPtr handle, uint size, out IntPtr list, out uint count);
        [DllImport(Dll)] static extern uint FwpmFilterDestroyEnumHandle0(IntPtr engine, IntPtr handle);

        [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr sd, out uint size);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);

        static void Check(uint result)
        {
            if (result != 0) throw new InvalidDataException("WFP 操作失败 0x" + result.ToString("X8"));
        }
        internal LoopbackPolicy(Guid sublayer)
        {
            if (IntPtr.Size != 8 || Marshal.SizeOf(typeof(Filter)) != 200 || Marshal.SizeOf(typeof(Condition)) != 40)
                throw new InvalidDataException("WFP 需要 x64 运行环境。");
            layer = sublayer;
            Check(FwpmEngineOpen0(IntPtr.Zero, 10, IntPtr.Zero, IntPtr.Zero, out engine));
        }
        public void Dispose() { FwpmEngineClose0(engine); }

        // The only listener in TransparentConfig is IPv4 127.0.0.1. Block every
        // IPv6 loopback and the union of wrong IPv4 addresses and wrong ports.
        static Condition[] Conditions(IntPtr app, int port, int rule)
        {
            var list = new List<Condition> {
                new Condition(Application, Equal, ByteBlob, app),
                new Condition(Flags, AllSet, U32, new IntPtr(1))
            };
            if (rule == 0) list.Add(new Condition(Port, NotEqual, U16, new IntPtr(port)));
            if (rule == 1) list.Add(new Condition(Address, NotEqual, U32, new IntPtr(0x7f000001)));
            return list.ToArray();
        }
        internal static string Identity(string[] paths, int port)
        {
            if (port < 1 || port > 65535 || paths.Length == 0) throw new InvalidDataException("WFP 配置无效。");
            return StartupStamp.Hash("loopback-v1|" + port + "|" + String.Join("|", paths).ToLowerInvariant());
        }
        Guid Key(string identity, int index)
        {
            return new Guid(StartupStamp.Hash(layer.ToString() + identity + "/" + index).Substring(0,32));
        }
        static bool SameValue(Value a, Value b)
        {
            if (a.Type != b.Type) return false;
            if (a.Type != ByteBlob && a.Type != SecurityDescriptor) return a.Data == b.Data;
            var x = (Blob)Marshal.PtrToStructure(a.Data, typeof(Blob));
            var y = (Blob)Marshal.PtrToStructure(b.Data, typeof(Blob));
            if (x.Size != y.Size) return false;
            for (int i = 0; i < x.Size; i++)
                if (Marshal.ReadByte(x.Data,i) != Marshal.ReadByte(y.Data,i)) return false;
            return true;
        }
        bool Matches(Guid key, Guid family, Condition[] expected)
        {
            IntPtr ptr;
            uint status = FwpmFilterGetByKey0(engine, ref key, out ptr);
            if (status == NotFound) return false;
            Check(status);
            try
            {
                var f = (Filter)Marshal.PtrToStructure(ptr, typeof(Filter));
                if (f.SubLayer != layer || f.Layer != family || f.Action != Block ||
                    (f.Flags & 0x21) != Persistent || f.Count != expected.Length) return false;
                for (int i = 0; i < f.Count; i++)
                {
                    var c = (Condition)Marshal.PtrToStructure(IntPtr.Add(f.Conditions,i*40), typeof(Condition));
                    int n = Array.FindIndex(expected, e => e.Field == c.Field && e.Match == c.Match && SameValue(e.Value,c.Value));
                    if (n < 0) return false;
                    expected[n].Field = Guid.Empty;
                }
                return true;
            }
            finally { FwpmFreeMemory0(ref ptr); }
        }

        bool Apply(Guid key, Guid family, Condition[] conditions, string label, bool write)
        {
            if (!write) return Matches(key, family, conditions);
            var pin = GCHandle.Alloc(conditions, GCHandleType.Pinned);
            IntPtr name = Marshal.StringToHGlobalUni(Title + " / " + label);
            try
            {
                var f = new Filter { Key = key, Name = name, Flags = Persistent, Layer = family,
                    SubLayer = layer, Action = Block, Count = (uint)conditions.Length, Conditions = pin.AddrOfPinnedObject() };
                ulong id;
                Check(FwpmFilterAdd0(engine, ref f, ReadAcl, out id));
                return true;
            }
            finally { Marshal.FreeHGlobal(name); pin.Free(); }
        }

        internal static string[] Families(TransparentConfig cfg)
        {
            var result = new List<string>();
            if (DesktopUpdate.IsManaged(cfg.Desktop)) result.Add(ClaudeFamily);
            // Retain the family lock during transient package unregistration on update.
            if (cfg.ProtectCodex || cfg.AutoCodex) result.Add(TransparentJob.CodexFamily);
            return result.ToArray();
        }

        // Full-trust MSIX desktop apps carry SYSAPPID even outside an AppContainer.
        // PFN is an access check against a self-relative security descriptor, not a string.
        bool PackageRules(string family, int port, bool write)
        {
            var blob = new Blob();
            string sddl = "D:(XA;;CC;;;WD;(WIN://SYSAPPID Contains \"" + family + "\"))";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out blob.Data, out blob.Size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var pin = GCHandle.Alloc(blob, GCHandleType.Pinned);
                try
                {
                    var package = new Condition(PackageFamily, Equal, SecurityDescriptor, pin.AddrOfPinnedObject());
                    // Block all IPv6 and everything except 127.0.0.1:port on IPv4.
                    // There is no permit filter. Other firewall restrictions continue to apply.
                    string id = "package-v1|" + family + "|" + port;
                    return Apply(Key(id,0), V4, new[] { package,
                            new Condition(Port, NotEqual, U16, new IntPtr(port)) }, family, write)
                        && Apply(Key(id,1), V4, new[] { package,
                            new Condition(Address, NotEqual, U32, new IntPtr(0x7f000001)) }, family, write)
                        && Apply(Key(id,2), V6, new[] { package }, family, write);
                }
                finally { pin.Free(); }
            }
            finally { LocalFree(blob.Data); }
        }

        internal bool Rules(string[] paths, int port, bool write, string[] families = null)
        {
            string identity = Identity(paths, port);
            int index = 0;
            foreach (var path in paths)
            {
                IntPtr app;
                Check(FwpmGetAppIdFromFileName0(path, out app));
                try
                {
                    for (int i = 0; i < 3; i++)
                        if (!Apply(Key(identity, index++), i == 2 ? V6 : V4,
                            Conditions(app, port, i), Path.GetFileName(path), write)) return false;
                }
                finally { FwpmFreeMemory0(ref app); }
            }
            if (families != null)
                foreach (string family in families)
                    if (!PackageRules(family, port, write)) return false;
            return true;
        }
        List<Guid> Existing()
        {
            var keys = new List<Guid>();
            IntPtr handle;
            Check(FwpmFilterCreateEnumHandle0(engine, IntPtr.Zero, out handle));
            try
            {
                while (true)
                {
                    IntPtr list;
                    uint count;
                    Check(FwpmFilterEnum0(engine, handle, 256, out list, out count));
                    try
                    {
                        for (int i = 0; i < count; i++)
                        {
                            var f = (Filter)Marshal.PtrToStructure(Marshal.ReadIntPtr(list, i * IntPtr.Size), typeof(Filter));
                            if (f.SubLayer == layer) keys.Add(f.Key);
                        }
                    }
                    finally { if (list != IntPtr.Zero) FwpmFreeMemory0(ref list); }
                    if (count < 256) return keys;
                }
            }
            finally { FwpmFilterDestroyEnumHandle0(engine, handle); }
        }

        internal void Replace(string[] paths, int port, string[] families = null)
        {
            Check(FwpmTransactionBegin0(engine, 0));
            try
            {
                Guid key = layer;
                IntPtr ptr;
                uint result = FwpmSubLayerGetByKey0(engine, ref key, out ptr);
                if (result == NoLayer)
                {
                    if (paths != null)
                    {
                        var sub = new SubLayer { Key = layer, Flags = Persistent, Weight = 0x8000,
                            Name = Marshal.StringToHGlobalUni(Title) };
                        try { Check(FwpmSubLayerAdd0(engine, ref sub, null)); }
                        finally { Marshal.FreeHGlobal(sub.Name); }
                    }
                }
                else
                {
                    Check(result);
                    try
                    {
                        var sub = (SubLayer)Marshal.PtrToStructure(ptr, typeof(SubLayer));
                        if (Marshal.PtrToStringUni(sub.Name) != Title) throw new InvalidDataException("WFP 子层名称冲突。");
                    }
                    finally { FwpmFreeMemory0(ref ptr); }
                    foreach (Guid old in Existing())
                    {
                        Guid id = old;
                        Check(FwpmFilterDeleteByKey0(engine, ref id));
                    }
                    if (paths == null) Check(FwpmSubLayerDeleteByKey0(engine, ref key));
                }
                if (paths != null)
                {
                    Rules(paths, port, true, families);
                    if (!Rules(paths, port, false, families)) throw new InvalidDataException("WFP 规则校验失败。");
                }
                Check(FwpmTransactionCommit0(engine));
            }
            catch { FwpmTransactionAbort0(engine); throw; }
        }

        static string[] Targets(TransparentConfig cfg)
        {
            // Antigravity hosts its UI and host bridge on dynamic loopback ports.
            return FirewallWatch.RequiredRules(cfg).Values.Where(p => !Antigravity.Contains(p))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        static string SyncIdentity(TransparentConfig cfg, string[] paths)
        {
            return StartupStamp.Hash(Identity(paths,cfg.Port) + "|" + String.Join("|", Families(cfg)));
        }

        internal static int Command(string[] args)
        {
            if (!TransparentDesktop.Admin()) return 5;
            try
            {
                using (var policy = new LoopbackPolicy(GuardLayer))
                {
                    if (args.Length == 1 && args[0] == "--remove-loopback")
                    {
                        policy.Replace(null,0);
                        return 0;
                    }
                    if (args.Length != 2 || args[0] != "--sync-loopback") return 2;
                    var cfg = TransparentTray.LoadSettings();
                    if (!DesktopUpdate.IsManaged(cfg.Desktop)) return 2;
                    var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        "ProxiFyre","app-config.json");
                    var actual = (Dictionary<string,object>)StrictJson.Parse(TransparentDesktop.Read(file));
                    var proxy = (Dictionary<string,object>)((object[])actual["proxies"])[0];
                    CodexPackage.ApplyInventory(cfg, ((object[])proxy["appNames"]).Cast<string>().Skip(1).ToArray());
                    if (!TransparentDesktop.Equal(actual, StrictJson.Parse(TransparentDesktop.Rules(cfg)))) return 2;
                    var paths = Targets(cfg);
                    if (SyncIdentity(cfg, paths) != args[1]) return 2;
                    policy.Replace(paths,cfg.Port,Families(cfg));
                    return 0;
                }
            }
            catch (Exception e) { GuardLog.Write("WFP sync failed: " + e.Message); return 1; }
        }

        internal static void Verify(TransparentConfig cfg)
        {
            using (var policy = new LoopbackPolicy(GuardLayer))
                if (!policy.Rules(Targets(cfg),cfg.Port,false,Families(cfg))) throw new InvalidDataException("WFP 路径或程序包规则缺失或已变化。");
        }

        internal static void Ensure(TransparentConfig cfg, ref string attempted)
        {
            var paths = Targets(cfg);
            using (var policy = new LoopbackPolicy(GuardLayer))
                if (policy.Rules(paths,cfg.Port,false,Families(cfg))) return;
            string identity = SyncIdentity(cfg, paths);
            if (attempted == identity) throw new InvalidDataException("WFP 未就绪，请重新启动 Guard 并允许写入。");
            attempted = identity;
            try
            {
                var info = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                    "--sync-loopback " + identity) { UseShellExecute = true, Verb = "runas" };
                using (var p = Process.Start(info))
                {
                    p.WaitForExit();
                    if (p.ExitCode != 0) throw new InvalidDataException("WFP 写入失败，请查看日志。");
                }
            }
            catch (Win32Exception) { throw new InvalidDataException("未能授权写入 WFP 回环规则。"); }
            Verify(cfg);
            attempted = null;
            GuardLog.Write("WFP verified: targets=" + paths.Length + " packages=" + Families(cfg).Length + " port=" + cfg.Port);
        }
    }
}
