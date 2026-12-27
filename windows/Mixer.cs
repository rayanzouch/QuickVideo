using System;
using System.IO;
using System.Threading;
using Windows.Storage.Streams;

namespace QuickVideo {
    // All endpoints write into a short 48 kHz stereo timeline. Packet timestamps
    // use QPC, so silence on the loopback device never shifts the microphone.
    sealed class Mixer : IDisposable {
        public const int BlockFrames=960;
        const int Capacity=48000*3;
        readonly float[] ring=new float[Capacity*2];
        readonly byte[] pcm=new byte[BlockFrames*4];
        readonly bool system,mic,fake;
        readonly Thread thread;
        readonly ManualResetEvent closed=new ManualResetEvent(false), ready=new ManualResetEvent(false);
        readonly object gate=new object();
        long epoch,consumed;
        volatile Exception failure;
        public Mixer(Settings s,bool test) {
            system=s.systemAudio; mic=s.microphone; fake=test;
            if (fake) return;
            thread=new Thread(Pump) { IsBackground=true,Name="QuickVideo WASAPI" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        public void Prepare() {
            if (fake) return;
            if (!ready.WaitOne(4500)) throw new TimeoutException("Périphérique audio indisponible.");
            if (failure!=null) throw failure;
        }
        public void Begin(long start) { Interlocked.Exchange(ref epoch,start); }
        public void Stop() { try { closed.Set(); } catch(ObjectDisposedException) {} }
        void Pump() {
            try {
                using(var speakers=new Wasapi())
                using(var voice=new Wasapi()) {
                    if (system) speakers.Open(false);
                    if (mic) voice.Open(true);
                    var a=new Input(speakers,mic?0.44f:1f);
                    var b=new Input(voice,system?0.56f:1f);
                    ready.Set();
                    while(Interlocked.Read(ref epoch)==0) if(closed.WaitOne(5)) return;
                    if(system) speakers.Start();
                    if(mic) voice.Start();
                    do {
                        if(system) a.Drain(this);
                        if(mic) b.Drain(this);
                    } while(!closed.WaitOne(15));
                }
            } catch(Exception e) { failure=new IOException("Vérifie les périphériques et les autorisations audio. "+e.Message,e); }
            finally { ready.Set(); }
        }
        sealed class Input {
            readonly Wasapi source;
            readonly float volume;
            byte[] data=new byte[32768];
            long next=-1;
            public Input(Wasapi stream,float gain) { source=stream; volume=gain; }
            float Value(int i) {
                switch(source.Format) {
                    case "f32le": return BitConverter.ToSingle(data,i);
                    case "s16le": return BitConverter.ToInt16(data,i)/32768f;
                    case "s24le": return ((data[i]<<8)|(data[i+1]<<16)|(data[i+2]<<24))/2147483648f;
                    default: return BitConverter.ToInt32(data,i)/2147483648f;
                }
            }
            public void Drain(Mixer dst) {
                for(int n=0;n<64;n++) {
                    long qpc; bool silent;
                    int count=source.Read(ref data,out qpc,out silent);
                    if(count==0) return;
                    long now=AudioClock.Now;
                    if(qpc<=0 || Math.Abs(qpc-now)>10000000) qpc=now-count*10000000L/source.Rate;
                    long start=(qpc-dst.epoch)*48000/10000000;
                    int size=(int)Math.Round(count*48000.0/source.Rate);
                    if(next>=0 && Math.Abs(start-next)<48) start=next;
                    next=start+size;
                    if(silent) continue;
                    int right=source.Channels>1?source.Block/source.Channels:0;
                    lock(dst.gate) {
                        for(int i=0;i<size;i++) {
                            long target=start+i;
                            if(target<dst.consumed || target>=dst.consumed+Capacity) continue;
                            double pos=i*(source.Rate/48000.0);
                            int index=Math.Min(count-1,(int)pos), offset=index*source.Block;
                            float f=(float)(pos-index);
                            int k=(int)(target%Capacity)*2;
                            for(int c=0;c<2;c++) {
                                int j=offset+c*right;
                                float v=Value(j);
                                if(f!=0 && index+1<count) v+=(Value(j+source.Block)-v)*f;
                                dst.ring[k+c]+=v*volume;
                            }
                        }
                    }
                }
            }
        }
        public IBuffer Pull() {
            if(failure!=null) throw failure;
            lock(gate) {
                for(int i=0;i<BlockFrames;i++) {
                    int k=(int)((consumed+i)%Capacity)*2;
                    double angle=(consumed+i)*(2*Math.PI/48000);
                    for(int c=0;c<2;c++) {
                        double v=ring[k+c];
                        ring[k+c]=0;
                        if(fake) v=0.15*((system && (consumed+i)%48000<24000?Math.Sin(500*angle):0)
                                          +(mic?Math.Sin(900*angle):0));
                        short sample=(short)(Math.Max(-1,Math.Min(1,v))*32767);
                        pcm[i*4+c*2]=(byte)sample;
                        pcm[i*4+c*2+1]=(byte)(sample>>8);
                    }
                }
                consumed+=BlockFrames;
            }
            using(var writer=new DataWriter()) { writer.WriteBytes(pcm); return writer.DetachBuffer(); }
        }
        public void Dispose() {
            closed.Set();
            if(thread==null || thread.Join(800)) { closed.Dispose();ready.Dispose(); }
        }
    }
}
