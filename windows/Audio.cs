using System;
using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Threading;

namespace QuickVideo {
    // All endpoints use the performance counter (100 ns units in WASAPI).
    sealed class AudioClock {
        long epoch;
        public static long Now { get { return (long)(Stopwatch.GetTimestamp() * (10000000.0 / Stopwatch.Frequency)); } }
        public long Begin() {
            Interlocked.CompareExchange(ref epoch, Now, 0);
            return Interlocked.Read(ref epoch);
        }
    }

    sealed class AudioPipe : IDisposable {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle,out uint pid);
        public volatile int Consumer;
        readonly string name = "quickvideo-" + Guid.NewGuid().ToString("N");
        readonly NamedPipeServerStream pipe;
        readonly Thread thread;
        readonly bool mic, simulated;
        readonly AudioClock clock;
        readonly ManualResetEvent prepared = new ManualResetEvent(false);
        volatile bool cancelled;
        public volatile string Error;
        int rate, channels, block;
        string format;
        long first, written;
        byte[] zeros, buffer;
        public AudioPipe(bool microphone, bool fake, AudioClock shared) {
            mic = microphone; simulated = fake; clock = shared;
            pipe = new NamedPipeServerStream(name,PipeDirection.Out,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,0,131072);
            thread = new Thread(Run) { IsBackground = true, Name = mic ? "Micro" : "Loopback" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        public string Input() {
            if (!prepared.WaitOne(5000)) throw new TimeoutException("Le périphérique audio ne répond pas.");
            if (Error!=null) throw new InvalidOperationException(Error);
            return " -thread_queue_size 128 -probesize 32 -analyzeduration 1 -f " + format +
                " -ar " + rate + " -ac " + channels + @" -i \\.\pipe\" + name;
        }
        long At(long qpc) { return (long)((qpc-first)*(rate/10000000.0)); }
        void SilenceUntil(long target) {
            while (!cancelled && written < target) {
                int n=(int)Math.Min(target-written,zeros.Length/block);
                pipe.Write(zeros,0,n*block);
                written+=n;
            }
        }
        void Pump(Wasapi source) {
            // Fill gaps even when an idle output produces no packets at all.
            while (!cancelled) {
                long stamp;
                bool silent;
                int frames=source.Read(ref buffer,out stamp,out silent);
                if (frames==0) {
                    SilenceUntil(At(AudioClock.Now)-rate/16);
                    Thread.Sleep(8);
                    continue;
                }
                long now=AudioClock.Now;
                long start=stamp<=0 || Math.Abs(stamp-now)>10000000 ? At(now)-frames : At(stamp);
                long gap=start-written;
                if (gap>rate/100) SilenceUntil(start);
                int trim=gap < -rate/100 ? (int)Math.Min(-gap,frames) : 0;
                int count=frames-trim;
                if (count<=0) continue;
                if (silent) SilenceUntil(written+count);
                else { pipe.Write(buffer,trim*block,count*block); written+=count; }
            }
        }
        void FakeSource() {
            // Used only by the synthetic test suite.
            int chunk=rate/100;
            var tone=new byte[chunk*block];
            for (int i=0;i<chunk;i++) {
                short v=(short)(5000*Math.Sin(2*Math.PI*(mic ? 900 : 500)*i/rate));
                for (int c=0;c<channels;c++) {
                    int offset=i*block+c*2;
                    tone[offset]=(byte)v; tone[offset+1]=(byte)(v>>8);
                }
            }
            while (!cancelled) {
                if (written>At(AudioClock.Now)) { Thread.Sleep(4); continue; }
                if (!mic && (written/chunk)%100>=45) SilenceUntil(written+chunk);
                else { pipe.Write(tone,0,tone.Length); written+=chunk; }
            }
        }
        void Run() {
            try {
                using (var source = new Wasapi()) {
                    if (simulated) {
                        rate=mic ? 44100 : 48000; channels=mic ? 1 : 2; block=channels*2; format="s16le";
                    } else {
                        source.Open(mic);
                        rate=source.Rate; channels=source.Channels; block=source.Block; format=source.Format;
                    }
                    zeros=new byte[(rate/20)*block]; buffer=new byte[zeros.Length];
                    prepared.Set();
                    IAsyncResult pending=pipe.BeginWaitForConnection(null,null);
                    while (!pending.AsyncWaitHandle.WaitOne(100)) if (cancelled) return;
                    pipe.EndWaitForConnection(pending);
                    if (cancelled) return;
                    for (int i=0;Consumer==0 && !cancelled && i<200;i++) Thread.Sleep(5);
                    uint pid;
                    if (cancelled) return;
                    if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid) || pid!=Consumer)
                        throw new InvalidOperationException("Le lecteur audio ne correspond pas à FFmpeg.");
                    first=clock.Begin();
                    if (simulated) FakeSource();
                    else { source.Start(); Pump(source); }
                }
            } catch (Exception e) {
                if (!cancelled && !(e is IOException && prepared.WaitOne(0)))
                    Error=(mic ? "Micro" : "Son du PC") + " indisponible. " + e.Message;
            } finally { prepared.Set(); pipe.Dispose(); }
        }
        public void Dispose() {
            cancelled=true;
            if (!thread.Join(500)) { pipe.Dispose(); thread.Join(500); }
            if (!thread.IsAlive) prepared.Dispose();
        }
    }
}
