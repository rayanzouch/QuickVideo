using System;
using System.Runtime.InteropServices;
namespace QuickVideo {
    // Declarations follow the COM vtable order through the last method used.
    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator {}
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator {
        void EnumAudioEndpoints(int flow,uint mask,out IntPtr list);
        void GetDefaultAudioEndpoint(int flow,int role,out IMMDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice {
        void Activate(ref Guid id,uint ctx,IntPtr param,[MarshalAs(UnmanagedType.Interface)] out IAudioClient client);
    }
    [ComImport,Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient {
        void Initialize(int mode,uint flags,long duration,long period,IntPtr format,IntPtr session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int mode,IntPtr fmt,out IntPtr closest);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long normal,out long min);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr e);
        void GetService(ref Guid id,[MarshalAs(UnmanagedType.Interface)] out IAudioCaptureClient service);
    }
    [ComImport,Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient {
        void GetBuffer(out IntPtr data,out uint frames,out uint flags,out ulong position,out ulong timestamp);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }

    sealed class Wasapi : IDisposable {
        IMMDeviceEnumerator devices;
        IMMDevice endpoint;
        IAudioClient audio;
        IAudioCaptureClient source;
        IntPtr wave;
        bool started;
        public int Rate, Channels, Block;
        public string Format;
        public void Open(bool mic) {
            devices=(IMMDeviceEnumerator)new MMDeviceEnumerator();
            devices.GetDefaultAudioEndpoint(mic ? 1 : 0,1,out endpoint);
            Guid iid=typeof(IAudioClient).GUID;
            endpoint.Activate(ref iid,23,IntPtr.Zero,out audio);
            audio.GetMixFormat(out wave);
            int tag=(ushort)Marshal.ReadInt16(wave,0);
            Channels=(ushort)Marshal.ReadInt16(wave,2);
            Rate=Marshal.ReadInt32(wave,4);
            Block=(ushort)Marshal.ReadInt16(wave,12);
            int bits=(ushort)Marshal.ReadInt16(wave,14);
            if (tag==65534 && Marshal.ReadInt16(wave,16)>=22) tag=Marshal.ReadInt32(wave,24);
            if (tag==3 && bits==32) Format="f32le";
            else if (tag==1 && (bits==16 || bits==24 || bits==32)) Format="s"+bits+"le";
            else throw new NotSupportedException("Format audio incompatible. Essaie le mode PCM 48 kHz.");
            if (Channels<1 || Channels>8 || Rate<8000 || Rate>384000 || Block!=Channels*bits/8)
                throw new NotSupportedException("Nombre de canaux ou fréquence incompatible.");
            audio.Initialize(0,mic ? 0u : 0x20000u,2000000,0,wave,IntPtr.Zero);
            iid=typeof(IAudioCaptureClient).GUID;
            audio.GetService(ref iid,out source);
        }
        public void Start() { audio.Start(); started=true; }
        public int Read(ref byte[] data, out long stamp, out bool silent) {
            uint pending;
            stamp=0; silent=false;
            source.GetNextPacketSize(out pending);
            if (pending==0) return 0;
            IntPtr ptr;
            uint frames, flags;
            ulong pos, qpc;
            source.GetBuffer(out ptr,out frames,out flags,out pos,out qpc);
            if (frames==0) return 0;
            try {
                silent=(flags & 2)!=0;
                if ((flags & 4)==0) stamp=(long)qpc;
                int bytes=checked((int)frames*Block);
                if (bytes>data.Length) data=new byte[bytes];
                if (!silent) Marshal.Copy(ptr,data,0,bytes);
                return (int)frames;
            } finally { source.ReleaseBuffer(frames); }
        }
        public void Dispose() {
            if (started) try { audio.Stop(); } catch (COMException) {}
            if (wave!=IntPtr.Zero) Marshal.FreeCoTaskMem(wave);
            foreach (object o in new object[] {source,audio,endpoint,devices})
                if (o!=null) Marshal.ReleaseComObject(o);
        }
    }
}
