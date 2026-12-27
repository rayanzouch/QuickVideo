using System;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace QuickVideo {
    static class Native {
        [DllImport("user32.dll", SetLastError=true)]
        public static extern bool RegisterHotKey(IntPtr hwnd, int id, int mods, int vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
    }

    // Closing this process also closes its encoder, including on an unexpected exit.
    sealed class CaptureJob : IDisposable {
        [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetInformationJobObject(SafeFileHandle h, int kind, IntPtr info, int bytes);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
        [StructLayout(LayoutKind.Sequential)]
        struct Limits {
            public long processTime,jobTime;
            public uint flags;
            public UIntPtr min,max;
            public uint active;
            public UIntPtr affinity;
            public uint priority,scheduling;
            public ulong a,b,c,d,e,f;
            public UIntPtr g,h,i,j;
        }
        readonly SafeFileHandle handle;
        public CaptureJob() {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle.IsInvalid) throw new Win32Exception();
            var limits = new Limits { flags = 0x2000 };
            int bytes = Marshal.SizeOf(limits);
            IntPtr mem = Marshal.AllocHGlobal(bytes);
            try {
                Marshal.StructureToPtr(limits,mem,false);
                if (!SetInformationJobObject(handle,9,mem,bytes)) throw new Win32Exception();
            } finally { Marshal.FreeHGlobal(mem); }
        }
        public void Attach(Process p) {
            if (!AssignProcessToJobObject(handle,p.Handle) && !p.HasExited) throw new Win32Exception();
        }
        public void Dispose() { handle.Dispose(); }
    }

    sealed class HotkeyWindow : Control {
        public Action Pressed;
        int active;
        int key, mods;
        public bool Bind(Settings s) {
            if (active!=0 && key==s.key && mods==s.modifiers) return true;
            int id = active==1 ? 2 : 1;
            if (!Native.RegisterHotKey(Handle,id,s.modifiers | 0x4000,s.key)) return false;
            Unbind();
            active=id; key=s.key; mods=s.modifiers;
            return true;
        }
        public void Unbind() {
            if (active!=0) Native.UnregisterHotKey(Handle,active);
            active=0;
        }
        protected override void WndProc(ref Message m) {
            if (m.Msg==0x312 && (int)m.WParam==active && active!=0) {
                if (Pressed!=null) Pressed();
            } else base.WndProc(ref m);
        }
        protected override void Dispose(bool disposing) {
            if (disposing) Unbind();
            base.Dispose(disposing);
        }
    }
}
