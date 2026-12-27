using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Windows.Forms;

namespace QuickVideo {
    class Tests {
        static void VerifyPattern(string path,int expected) {
            // Alternating synthetic textures change the luma of this patch.
            // MP4 frame counts alone cannot detect encoder-inserted duplicates.
            var start=new ProcessStartInfo(Settings.FindTool("ffmpeg.exe"),
                "-nostdin -v error -i \""+path+"\" -vf \"crop=48:48:0:0,signalstats,metadata=mode=print:key=lavfi.signalstats.YAVG:file=-\" -f null -") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
                };
            using(var p=Process.Start(start)) {
                int count=0,repeated=0;
                double last=double.NaN;
                string line;
                while((line=p.StandardOutput.ReadLine())!=null) {
                    if(!line.StartsWith("lavfi.signalstats.YAVG=")) continue;
                    double y=double.Parse(line.Split('=')[1],System.Globalization.CultureInfo.InvariantCulture);
                    if(Math.Abs(y-last)<4) repeated++;
                    last=y; count++;
                }
                p.WaitForExit();
                Console.WriteLine("Decoded={0}, repeated markers={1}",count,repeated);
                Check(p.ExitCode==0 && Math.Abs(expected-count)<=2 && repeated<=expected*0.02,"Decoded marker cadence");
            }
        }
        static void Check(bool ok,string message) {
            if (!ok) throw new Exception(message);
        }
        [STAThread] static int Main(string[] args) {
            if(args.Length==1 && args[0]=="--synthetic-worker") return NativeEncoder.Worker(true);
            try {
                var policy=Policy.Load();
                var s=Settings.Default(policy);
                bool bench=args.Length>0 && args[0]=="bench";
                if(bench) {
                    Application.EnableVisualStyles();
                    using(var tray=new Tray(true))
                    using(var proc=Process.GetCurrentProcess()) {
                        var clock=Stopwatch.StartNew();
                        TimeSpan before=proc.TotalProcessorTime;
                        using(var timer=new System.Windows.Forms.Timer {Interval=5000}) {
                            timer.Tick+=delegate { timer.Stop(); Application.ExitThread(); };
                            timer.Start(); Application.Run();
                        }
                        proc.Refresh();
                        Console.WriteLine("Idle harness (no shell icon or hotkey): {0}ms, CPU={1:F2}ms, RSS={2:F1}MiB",
                            clock.ElapsedMilliseconds,(proc.TotalProcessorTime-before).TotalMilliseconds,proc.WorkingSet64/1048576.0);
                    }
                }
                Console.WriteLine("Default encoder: "+s.engine);
                Check(s.engine=="windows","Native by default");
                int[] wide=NativeEncoder.Fit(3440,1440,policy);
                Check(wide[0]==1920 && wide[1]==802,"Ultrawide");
                Check(NativeEncoder.Fit(1280,720,policy)[0]==1280,"No upscale");
                Check(!s.systemAudio && !s.microphone && !s.copyFile && s.seconds==0,"Defaults");
                Check(policy.Next("idle","toggle")=="starting" && policy.Next("starting","toggle")=="stopping"
                    && policy.Next("stopping","toggle")=="stopping" && policy.Next("stopping","done")=="idle"
                    && policy.Next("recording","timeout")=="stopping" && policy.Next("starting","failed")=="idle","State");
                Check(!Settings.ValidHotkey(65,0) && Settings.ValidHotkey(119,0)
                    && Settings.ValidHotkey(82,6) && !Settings.ValidHotkey(123,6),"Shortcut");
                s.folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"test vidéo "+Guid.NewGuid().ToString("N").Substring(0,5));
                var file=Path.Combine(s.folder,"prefs.json");
                s.Save(file); s.Save(file);
                Check(Settings.Read(file,policy).folder==s.folder,"Read/write");
                s.nvenc=args.Length>0 && args[0]=="nvenc";
                if(s.nvenc || (args.Length>0 && args[0]=="cpu")) s.engine="ffmpeg";
                var cancelled=new Recorder(policy,s,true);
                cancelled.Stop();
                Check(cancelled.RecordAsync().Result==null,"Stop before start");
                for (int mask=0;mask<(bench?2:4);mask++) {
                    s.microphone=(mask & 2)!=0; s.systemAudio=(mask & 1)!=0;
                    s.seconds=mask==3 ? 0 : 2;
                    s.fps=mask==1 ? 60 : 30;
                    if(bench) { s.systemAudio=false;s.seconds=12; }
                    using (var started=new ManualResetEvent(false)) {
                        var rec=new Recorder(policy,s,true);
                        rec.Ready=()=>started.Set();
                        var timer=Stopwatch.StartNew();
                        var task=rec.RecordAsync();
                        WaitHandle.WaitAny(new WaitHandle[]{started,((IAsyncResult)task).AsyncWaitHandle},13000);
                        if (s.seconds==0) { Thread.Sleep(1800); rec.Stop(); rec.Stop(); }
                        if (!task.Wait(20000)) throw new TimeoutException("Session hang");
                        var path=task.Result;
                        Console.WriteLine("mask="+mask+" elapsed="+timer.ElapsedMilliseconds+"ms "+path);
                        if(s.engine=="windows") {
                            Console.WriteLine("Source frames={0}, missed={1}",rec.Pictures,rec.Missed);
                            Check(rec.Pictures>0,"No synthetic frames copied");
                            if(bench) Check(rec.Pictures>=s.seconds*s.fps*0.98,"Below 98% of requested synthetic frames");
                        }
                        if(rec.Report!=null) Console.WriteLine("fps={0} first={1}ms cpu={2}ms total={3}ms peak={4:F1}MiB share={5:F2}%",
                            s.fps,rec.ReadyMs,rec.CpuMs,rec.TotalMs,rec.PeakBytes/1048576.0,100.0*rec.CpuMs/(rec.TotalMs*Environment.ProcessorCount));
                        Check(started.WaitOne(0) && File.Exists(path) && !File.Exists(Path.ChangeExtension(path,"partial.mp4")),"Finalization");
                        if(bench) VerifyPattern(path,s.seconds*s.fps);
                        var probe=new ProcessStartInfo(Settings.FindTool("ffprobe.exe"),
                          "-v error -show_entries stream=codec_name,width,height,duration,nb_frames -of csv=p=0 \""+path+"\"") {
                            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
                        };
                        using (var p=Process.Start(probe)) {
                            var text=p.StandardOutput.ReadToEnd();
                            p.WaitForExit();
                            Console.Write(text);
                            Check(p.ExitCode==0 && text.Contains("h264,1920,1080") && text.Contains("aac")== (s.microphone||s.systemAudio),"Streams");
                            double video=-1;
                            foreach (string row in text.Split(new char[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {
                                var fields=row.Split(',');
                                double duration=double.Parse(fields[fields.Length-2],System.Globalization.CultureInfo.InvariantCulture);
                                if (fields[0]=="h264") {
                                    video=duration;
                                    Check(s.seconds==0 ? duration>=1.5 && duration<6 : Math.Abs(duration-s.seconds)<0.12,"Duration");
                                } else Check(Math.Abs(duration-video)<0.3,"A/V alignment");
                            }
                        }
                    }
                }
                Console.WriteLine("OK");
                return 0;
            } catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
        }
    }
}
