using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using System.Collections.Generic;

namespace QuickVideo {
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICaptureInterop {
        IntPtr CreateForWindow(IntPtr window,ref Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor,ref Guid iid);
    }
    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISurfaceAccess { IntPtr GetInterface(ref Guid iid); }

    // Only the device and immediate context cross the raw D3D11 ABI. No mapped
    // desktop pixels, bitmap conversions or managed video buffers on the live path.
    sealed class Frames : IDisposable {
        [DllImport("d3d11.dll",PreserveSig=false)]
        static extern void D3D11CreateDevice(IntPtr adapter,int driver,IntPtr software,uint flags,
            IntPtr levels,uint count,uint sdk,out IntPtr device,out int level,out IntPtr context);
        [DllImport("d3d11.dll",PreserveSig=false)]
        static extern IntPtr CreateDirect3D11DeviceFromDXGIDevice(IntPtr device);
        [DllImport("d3d11.dll",PreserveSig=false)]
        static extern IntPtr CreateDirect3D11SurfaceFromDXGISurface(IntPtr resource);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(long origin,int flags);
        [StructLayout(LayoutKind.Sequential)]
        struct Description {
            public int width,height,mips,layers,format,samples,quality,usage,bind,cpu,misc;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Data { public IntPtr bytes; public int pitch,slice; }
        delegate int NewTexture(IntPtr self,ref Description desc,IntPtr data,out IntPtr texture);
        delegate void CopyTexture(IntPtr self,IntPtr dest,IntPtr source);
        delegate int Protect(IntPtr self,int value);
        static T Method<T>(IntPtr obj,int slot) where T:class {
            return (T)(object)Marshal.GetDelegateForFunctionPointer(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),slot*IntPtr.Size),typeof(T));
        }
        static IntPtr Query(IntPtr ptr,string id) {
            var iid=new Guid(id);
            IntPtr result;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(ptr,ref iid,out result));
            return result;
        }
        static T Wrap<T>(IntPtr ptr) {
            try { return (T)Marshal.GetObjectForIUnknown(ptr); }
            finally { Marshal.Release(ptr); }
        }
        static GraphicsCaptureItem Target() {
            if (!GraphicsCaptureSession.IsSupported())
                throw new NotSupportedException("La capture Windows est indisponible sur cette session.");
            var factory=(ICaptureInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            var iid=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            return Wrap<GraphicsCaptureItem>(factory.CreateForMonitor(MonitorFromPoint(0,1),ref iid));
        }
        IntPtr device,context;
        IDirect3DDevice projected;
        Direct3D11CaptureFramePool pool;
        GraphicsCaptureSession session;
        GraphicsCaptureItem item;
        readonly AutoResetEvent changed=new AutoResetEvent(false);
        volatile bool disconnected;
        NewTexture create;
        CopyTexture copy;
        Description desc;
        // Never overwrite an encoder-owned texture. Reuse starts only after
        // every MediaStreamSample reading that texture has been processed.
        sealed class Slot : IDisposable {
            public IntPtr texture;
            public IDirect3DSurface surface;
            public int readers;
            public void Release(MediaStreamSample sample,object args) {
                sample.Processed-=Release;
                Interlocked.Decrement(ref readers);
            }
            public void Dispose() {
                if(surface!=null) surface.Dispose();
                if(texture!=IntPtr.Zero) Marshal.Release(texture);
            }
        }
        readonly List<Slot> slots=new List<Slot>(6);
        Slot latest;
        public int Reused { get; private set; }
        public int Dropped { get; private set; }
        public int SlotCount { get {return slots.Count;} }
        public void Track(MediaStreamSample sample) {
            Interlocked.Increment(ref latest.readers);
            sample.Processed+=latest.Release;
        }
        public int Width { get {return desc.width;} }
        public int Height { get {return desc.height;} }
        readonly IntPtr[] patterns=new IntPtr[2];
        int pattern;

        public void Open(bool simulated, int fps) {
            if (!simulated) item=Target();
            desc=new Description { width=simulated?2560:item.Size.Width, height=simulated?1440:item.Size.Height,
                mips=1,layers=1,format=87,samples=1,bind=8|32 };
            int level;
            // D3D_DRIVER_TYPE_HARDWARE, BGRA support. WARP permits headless CI.
            try { D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,32,IntPtr.Zero,0,7,out device,out level,out context); }
            catch (COMException) {
                if(!simulated) throw;
                D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,32,IntPtr.Zero,0,7,out device,out level,out context);
            }
            var multi=Query(device,"9B7E4E00-342C-4106-A19F-4F2704F689F0");
            try { Method<Protect>(multi,5)(multi,1); } finally { Marshal.Release(multi); }
            create=Method<NewTexture>(device,5); // ID3D11Device::CreateTexture2D
            copy=Method<CopyTexture>(context,47); // ID3D11DeviceContext::CopyResource
            var dxgi=Query(device,"54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            try { projected=Wrap<IDirect3DDevice>(CreateDirect3D11DeviceFromDXGIDevice(dxgi)); }
            finally { Marshal.Release(dxgi); }
            if (simulated) {
                patterns[0]=Pattern(0); patterns[1]=Pattern(1);
                return;
            }
            item.Closed+=Closed;
            pool=Direct3D11CaptureFramePool.CreateFreeThreaded(projected,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,item.Size);
            pool.FrameArrived+=Arrived;
            session=pool.CreateCaptureSession(item);
            // Newer Windows versions can cap the producer itself, even on a 240 Hz display.
            var interval=typeof(GraphicsCaptureSession).GetProperty("MinUpdateInterval");
            if (interval!=null) {
                try { interval.SetValue(session,TimeSpan.FromTicks(10000000/fps),null); }
                catch (System.Reflection.TargetInvocationException) { /* enforce cap at consumer */ }
            }
        }
        public void Start() { if (session!=null) session.StartCapture(); }
        void Closed(GraphicsCaptureItem sender,object args) { disconnected=true; Signal(); }
        void Arrived(Direct3D11CaptureFramePool sender,object args) { Signal(); }
        void Signal() { try { changed.Set(); } catch(ObjectDisposedException) {} }
        IntPtr Pattern(int phase) {
            int[] pixels=new int[Width*Height];
            for(int y=0;y<Height;y++) for(int x=0;x<Width;x++)
                pixels[y*Width+x]=unchecked((int)0xff000000) | ((x+phase*60)&255)<<16 | ((y/3)&255)<<8 | ((x+y)/10&255);
            GCHandle pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
            IntPtr data=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Data)));
            try {
                Marshal.StructureToPtr(new Data {bytes=pin.AddrOfPinnedObject(),pitch=Width*4},data,false);
                IntPtr texture;
                Marshal.ThrowExceptionForHR(create(device,ref desc,data,out texture));
                return texture;
            } finally { Marshal.FreeHGlobal(data); pin.Free(); }
        }
        IDirect3DSurface Snapshot(IntPtr source) {
            Slot target=null;
            foreach(var slot in slots) if(Volatile.Read(ref slot.readers)==0) {
                target=slot; Reused++; break;
            }
            if(target==null) {
                if(slots.Count>=16) {
                    if(++Dropped>120 && Reused==0) throw new InvalidOperationException("Encodeur Windows bloqué.");
                    return latest.surface;
                }
                target=new Slot();
                slots.Add(target);
                Marshal.ThrowExceptionForHR(create(device,ref desc,IntPtr.Zero,out target.texture));
                IntPtr dxgi=Query(target.texture,"CAFCB56C-6AC3-4889-BF47-9E23BBD260EC");
                try { target.surface=Wrap<IDirect3DSurface>(CreateDirect3D11SurfaceFromDXGISurface(dxgi)); }
                finally { Marshal.Release(dxgi); }
            }
            copy(context,target.texture,source);
            latest=target;
            return latest.surface;
        }
        public IDirect3DSurface Next(WaitHandle stop) {
            if (pool==null) return Snapshot(patterns[pattern++ & 1]);
            if (latest==null && WaitHandle.WaitAny(new WaitHandle[]{stop,changed},4000)==WaitHandle.WaitTimeout)
                throw new TimeoutException("Aucune image reçue. Vérifie l’écran et les autorisations de capture.");
            if (disconnected) throw new InvalidOperationException("L’écran n’est plus disponible.");
            if (stop.WaitOne(0)) return null;
            // Drain at most two frames. The encoder never owns a borrowed pool surface.
            using (var first=pool.TryGetNextFrame()) {
                if (first==null) {
                    if (latest==null) throw new InvalidOperationException("La capture n’a produit aucune image.");
                    return latest.surface;
                }
                using (var second=pool.TryGetNextFrame()) {
                    var current=second??first;
                    if (current.ContentSize.Width!=Width || current.ContentSize.Height!=Height)
                        throw new InvalidOperationException("La résolution a changé. Redémarre la capture.");
                    var iid=new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
                    var texture=((ISurfaceAccess)current.Surface).GetInterface(ref iid);
                    try { return Snapshot(texture); } finally { Marshal.Release(texture); }
                }
            }
        }
        public void Dispose() {
            if (item!=null) item.Closed-=Closed;
            if (session!=null) session.Dispose();
            if (pool!=null) { pool.FrameArrived-=Arrived; pool.Dispose(); }
            foreach(var slot in slots) slot.Dispose();
            if (projected!=null) projected.Dispose();
            changed.Dispose();
            foreach(var ptr in patterns) if(ptr!=IntPtr.Zero) Marshal.Release(ptr);
            if (context!=IntPtr.Zero) Marshal.Release(context);
            if (device!=IntPtr.Zero) Marshal.Release(device);
        }
    }
}
