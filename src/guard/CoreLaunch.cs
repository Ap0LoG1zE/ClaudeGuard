using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeGuard
{
    internal sealed partial class TransparentJob
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedStartup { internal Startup Info; internal IntPtr List; }
        [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode, EntryPoint="CreateProcessW", ExactSpelling=true)]
        static extern bool CreateWithHandles(string file, StringBuilder args, IntPtr pa, IntPtr ta, bool inherit,
            int flags, IntPtr env, string cwd, ref ExtendedStartup si, out Child child);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);

        // Restrict inheritance to stdin and the shared stdout/stderr pipe, never the job.
        static Child CreateCore(string exe, StringBuilder command, IntPtr env, string cwd, CoreDiagnostics log)
        {
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref size);
            if (size == IntPtr.Zero) throw new Win32Exception();
            var si = new ExtendedStartup { List = Marshal.AllocHGlobal(size) };
            bool initialized = false;
            var handles = Marshal.AllocHGlobal(IntPtr.Size * 2);
            try
            {
                if (!InitializeProcThreadAttributeList(si.List,1,0,ref size)) throw new Win32Exception();
                initialized = true;
                si.Info.size = Marshal.SizeOf(typeof(ExtendedStartup));
                si.Info.flags = 0x100; // STARTF_USESTDHANDLES
                si.Info.stdin = log.Input;
                si.Info.stdout = si.Info.stderr = log.Output;
                Marshal.WriteIntPtr(handles,si.Info.stdin);
                Marshal.WriteIntPtr(handles,IntPtr.Size,si.Info.stdout);
                if (!UpdateProcThreadAttribute(si.List,0,new IntPtr(0x20002),handles,new IntPtr(2*IntPtr.Size),
                    IntPtr.Zero,IntPtr.Zero)) throw new Win32Exception();
                Child child;
                if (!CreateWithHandles(exe,command,IntPtr.Zero,IntPtr.Zero,true,0x08080404,env,cwd,ref si,out child))
                    throw new Win32Exception();
                return child;
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(si.List);
                Marshal.FreeHGlobal(handles);
                Marshal.FreeHGlobal(si.List);
            }
        }

        CoreDiagnostics diagnostics;
        internal Process StartCore(string exe, string args, string cwd, TransparentConfig cfg, string adapter)
        {
            if (handle == IntPtr.Zero || diagnostics != null) throw new InvalidOperationException();
            diagnostics = new CoreDiagnostics(cfg,adapter);
            return Launch(exe,args,cwd,0,handle,null,false,diagnostics);
        }
    }
}
