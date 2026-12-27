using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Web.Script.Serialization;
using Windows.Media.Core;
using Windows.Media.Transcoding;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace QuickVideo {
    // The .NET Framework compiler sees the OS's separate WinMD namespaces rather
    // than the combined Windows SDK facade. Adapt the projected async API here.
    static class WinAsync {
        public static Task<T> ToTask<T>(this Windows.Foundation.IAsyncOperation<T> operation) {
            var task=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.Completed=(op,status)=>{
                try { task.TrySetResult(op.GetResults()); } catch(Exception e) { task.TrySetException(e); }
            };
            return task.Task;
        }
        public static Task ToTask(this Windows.Foundation.IAsyncActionWithProgress<double> action) {
            var task=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            action.Completed=(op,status)=>{
                try { op.GetResults(); task.TrySetResult(true); } catch(Exception e) { task.TrySetException(e); }
            };
            return task.Task;
        }
    }
    // Per-session high resolution waits. No busy loop and no global timer changes.
    sealed class Deadline : WaitHandle {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes,string name,uint flags,uint access);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long relative,int period,
            IntPtr callback,IntPtr data,bool resume);
        readonly WaitHandle[] handles;
        public Deadline(WaitHandle stop) {
            SafeWaitHandle=CreateWaitableTimerEx(IntPtr.Zero,null,2,0x100002);
            handles=new WaitHandle[]{stop,this};
        }
        public bool Wait(long ticks) {
            if(ticks<=0) return !handles[0].WaitOne(0);
            long due=-ticks;
            if(SafeWaitHandle.IsInvalid || !SetWaitableTimer(SafeWaitHandle,ref due,0,IntPtr.Zero,IntPtr.Zero,false))
                return !handles[0].WaitOne((int)((ticks+9999)/10000));
            return WaitAny(handles)==1;
        }
    }

    sealed class NativeEncoder {
        readonly ManualResetEvent stop=new ManualResetEvent(false);
        readonly Settings settings;
        readonly bool simulated;
        readonly Frames frames=new Frames();
        readonly object videoLock=new object(),audioLock=new object();
        Mixer mixer;
        Deadline videoTimer,audioTimer;
        Exception failure;
        long epoch,index,blocks,skipped,cutoff=long.MaxValue;
        void Stop() {
            long end=Math.Max(0,AudioClock.Now-Interlocked.Read(ref epoch));
            Interlocked.CompareExchange(ref cutoff,end,long.MaxValue);
            stop.Set();
            if(mixer!=null) mixer.Stop();
        }
        NativeEncoder(Settings s,bool test) { settings=s;simulated=test; }

        public static int Worker(bool test) {
            // The parent sends a single settings snapshot, then a line or EOF to stop.
            try {
                // A GUI launch has redirected pipes but no attached console.
                // Setting Console.InputEncoding would call SetConsoleCP and fail.
                var utf8=new System.Text.UTF8Encoding(false);
                Console.SetIn(new StreamReader(Console.OpenStandardInput(),utf8));
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),utf8){AutoFlush=true});
                Console.SetError(new StreamWriter(Console.OpenStandardError(),utf8){AutoFlush=true});
                string request=Console.ReadLine();
                if(string.IsNullOrEmpty(request)) return 1;
                var settings=new JavaScriptSerializer().Deserialize<Settings>(request);
                var run=new NativeEncoder(settings,test);
                var reader=new Thread(delegate() { try { Console.ReadLine(); } finally { run.Stop(); } });
                reader.IsBackground=true;
                reader.Start();
                run.EncodeAsync().GetAwaiter().GetResult();
                using(var p=System.Diagnostics.Process.GetCurrentProcess()) Console.WriteLine("peak "+p.PeakWorkingSet64);
                return 0;
            } catch(Exception e) {
                Console.Error.WriteLine(e.GetType().Name+" (0x"+e.HResult.ToString("X8")+"). "+e.Message);
                return 1;
            }
        }
        static IRandomAccessStream Adapt(Stream stream) {
            var adapter=typeof(WindowsRuntimeStreamExtensions).GetMethod("AsRandomAccessStream",new Type[]{typeof(Stream)});
            return (IRandomAccessStream)adapter.Invoke(null,new object[]{stream});
        }
        public static int[] Fit(int width,int height,Policy policy) {
            double ratio=Math.Min(1,Math.Min((double)policy.maxWidth/width,(double)policy.maxHeight/height));
            return new int[]{Math.Max(2,((int)(width*ratio))&~1),Math.Max(2,((int)(height*ratio))&~1)};
        }
        async Task EncodeAsync() {
            if(stop.WaitOne(0)) return;
            var policy=Policy.Load();
            using(frames)
            using(videoTimer=new Deadline(stop))
            using(audioTimer=new Deadline(stop))
            using(mixer=settings.systemAudio||settings.microphone?new Mixer(settings,simulated):null) {
                frames.Open(simulated,settings.fps);
                int[] size=Fit(frames.Width,frames.Height,policy);
                var format=VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8,
                    (uint)frames.Width,(uint)frames.Height);
                format.FrameRate.Numerator=(uint)settings.fps;
                format.FrameRate.Denominator=1;
                var video=new VideoStreamDescriptor(format);
                var input=mixer==null ? new MediaStreamSource(video) : new MediaStreamSource(video,
                    new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(48000,2,16)));
                input.BufferTime=TimeSpan.Zero;
                input.Starting+=(sender,args)=>args.Request.SetActualStartPosition(TimeSpan.Zero);
                input.SampleRequested+=Sample;
                var profile=MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
                profile.Video.Width=(uint)size[0]; profile.Video.Height=(uint)size[1];
                profile.Video.Bitrate=settings.fps==60?12000000u:7000000u;
                profile.Video.FrameRate.Numerator=(uint)settings.fps;
                profile.Video.FrameRate.Denominator=1;
                profile.Audio=mixer==null?null:AudioEncodingProperties.CreateAac(48000,2,160000);
                var transcoder=new MediaTranscoder { HardwareAccelerationEnabled=true };
                string final=settings.NewPath(),partial=Path.ChangeExtension(final,"partial.mp4");
                if(mixer!=null) mixer.Prepare();
                if(stop.WaitOne(0)) return;
                using(var file=new FileStream(partial,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,65536,true))
                using(var output=Adapt(file)) {
                    var job=await transcoder.PrepareMediaStreamSourceTranscodeAsync(input,output,profile).ToTask();
                    if(!job.CanTranscode) throw new InvalidOperationException("Encodeur Windows indisponible. "+job.FailureReason);
                    if(!stop.WaitOne(0)) {
                        frames.Start();
                        epoch=AudioClock.Now;
                        if(mixer!=null) mixer.Begin(epoch);
                        await job.TranscodeAsync().ToTask();
                    }
                }
                input.SampleRequested-=Sample;
                Console.WriteLine("pictures "+(frames.SlotCount+frames.Reused));
                Console.WriteLine("missed "+(skipped+frames.Dropped));
                if(simulated) Console.WriteLine("pool "+frames.SlotCount+" reuse "+frames.Reused+" dropped "+frames.Dropped);
                if(failure!=null) throw failure;
                if(index==0 || new FileInfo(partial).Length<256) {
                    if(new FileInfo(partial).Length<256) File.Delete(partial);
                    if(stop.WaitOne(0)) return;
                    throw new IOException("Aucune image enregistrée.");
                }
                File.Move(partial,final);
                Console.WriteLine("saved "+Path.GetFileName(final));
            }
        }
        bool WaitFor(long ticks,int lag) {
            if(settings.seconds>0 && ticks>=settings.seconds*10000000L) return false;
            long left=epoch+ticks+lag*10000L-AudioClock.Now;
            return (lag==0?videoTimer:audioTimer).Wait(left);
        }
        MediaStreamSample Video() {
            lock(videoLock) {
                if(!WaitFor(index*10000000/settings.fps,0)) return null;
                var texture=frames.Next(stop);
                if(texture==null) return null;
                // Keep real time under load. Never accumulate a queue of late frames.
                long due=(AudioClock.Now-epoch)*settings.fps/10000000;
                if(index>0 && due>index+1) { skipped+=due-index; index=due; }
                long ticks=index*10000000/settings.fps;
                var sample=MediaStreamSample.CreateFromDirect3D11Surface(texture,TimeSpan.FromTicks(ticks));
                frames.Track(sample);
                sample.Duration=TimeSpan.FromTicks((index+1)*10000000/settings.fps-ticks);
                if(index++==0) Console.WriteLine("ready");
                return sample;
            }
        }
        MediaStreamSample Audio() {
            lock(audioLock) {
                long ticks=blocks*200000;
                // Requests may arrive hundreds of ms behind video. Drain captured
                // PCM up to the stop timestamp, without sampling any new audio.
                if(failure!=null || (settings.seconds>0 && ticks>=settings.seconds*10000000L)) return null;
                if(!WaitFor(ticks,50) && ticks>=Interlocked.Read(ref cutoff)) return null;
                var sample=MediaStreamSample.CreateFromBuffer(mixer.Pull(),TimeSpan.FromTicks(ticks));
                sample.Duration=TimeSpan.FromMilliseconds(20);
                blocks++;
                return sample;
            }
        }
        void Sample(MediaStreamSource sender,MediaStreamSourceSampleRequestedEventArgs args) {
            var request=args.Request;
            if(request.StreamDescriptor is AudioStreamDescriptor) {
                var deferred=request.GetDeferral();
                ThreadPool.QueueUserWorkItem(delegate {
                    try { Supply(request,true); }
                    finally { deferred.Complete(); }
                });
            } else Supply(request,false);
        }
        void Supply(MediaStreamSourceSampleRequest request,bool audio) {
            try {
                request.Sample=audio ? Audio() : Video();
            } catch(Exception ex) {
                Interlocked.CompareExchange(ref failure,ex,null);
                Stop();
                request.Sample=null;
            }
        }
    }
}
