using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace QuickVideo {
    // The tray process never loads a capture device. A job-owned worker exists
    // only between hotkey presses, so closing the app also closes the encoder.
    sealed class Recorder {
        readonly Settings settings;
        readonly bool simulated;
        readonly FfmpegRecorder external;
        readonly ManualResetEvent halt=new ManualResetEvent(false), ended=new ManualResetEvent(false), ready=new ManualResetEvent(false);
        readonly Stopwatch elapsed=new Stopwatch();
        public long ReadyMs,PeakBytes,CpuMs,TotalMs;
        public long Pictures,Missed;
        public string Report {
            get {
                if(TotalMs==0) return null;
                double share=100.0*CpuMs/(Environment.ProcessorCount*TotalMs);
                return string.Format("Première image     {0} ms\nCPU moyen     {1:F2} %\nPic de mémoire vive     {2:F1} Mio\n"+
                    "Images reçues     {3}\nÉchéances manquées     {4}\n\n"+
                    "Mesures du processus de capture Windows, démarrage et finalisation inclus. Le GPU et le jeu sont exclus.",
                    ReadyMs,share,PeakBytes/1048576.0,Pictures,Missed);
            }
        }
        public Action Ready;
        public Recorder(Policy p,Settings s,bool test=false) {
            settings=s.Clone(); simulated=test;
            if(settings.engine=="ffmpeg") {
                external=new FfmpegRecorder(p,settings,test);
                external.Ready=delegate {if(Ready!=null) Ready();};
            }
        }
        public Task<string> RecordAsync() { return external==null?Task.Run<string>(()=>Run()):external.RecordAsync(); }
        public void Stop() {
            if(external!=null) external.Stop();
            else try { halt.Set(); } catch(ObjectDisposedException) {}
        }
        string Run() {
            string saved=null,error=null;
            using(halt) using(ended) using(ready)
            using(var owner=new CaptureJob())
            using(var child=new Process()) {
                if(halt.WaitOne(0)) return null;
                string binary=simulated?Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"QuickVideo.TestWorker.exe"):
                    System.Reflection.Assembly.GetExecutingAssembly().Location;
                child.StartInfo=new ProcessStartInfo(binary,
                    simulated?"--synthetic-worker":"--worker") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                    RedirectStandardOutput=true,RedirectStandardError=true,
                    StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
                };
                child.EnableRaisingEvents=true;
                child.Exited+=delegate { try { ended.Set(); } catch(ObjectDisposedException) {} };
                child.OutputDataReceived+=delegate(object sender,DataReceivedEventArgs e) {
                    if(e.Data=="ready") { ReadyMs=elapsed.ElapsedMilliseconds; ready.Set(); if(Ready!=null) Ready(); }
                    else if(e.Data!=null && e.Data.StartsWith("peak ")) long.TryParse(e.Data.Substring(5),out PeakBytes);
                    else if(e.Data!=null && e.Data.StartsWith("pictures ")) long.TryParse(e.Data.Substring(9),out Pictures);
                    else if(e.Data!=null && e.Data.StartsWith("missed ")) long.TryParse(e.Data.Substring(7),out Missed);
                    else if(simulated && e.Data!=null && e.Data.StartsWith("pool ")) Console.WriteLine(e.Data);
                    else if(e.Data!=null && e.Data.StartsWith("saved ")) saved=e.Data.Substring(6);
                };
                child.ErrorDataReceived+=delegate(object sender,DataReceivedEventArgs e) {
                    if(!string.IsNullOrEmpty(e.Data) && error==null) error=e.Data;
                };
                elapsed.Start();
                child.Start();
                try { owner.Attach(child); } catch { if(!child.HasExited) child.Kill(); throw; }
                child.BeginOutputReadLine();child.BeginErrorReadLine();
                var input=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};
                input.WriteLine(new JavaScriptSerializer().Serialize(settings));
                int signaled=WaitHandle.WaitAny(new WaitHandle[]{ended,halt,ready},15000);
                bool timedOut=signaled==WaitHandle.WaitTimeout;
                if(signaled==2) {
                    int limit=settings.seconds>0?settings.seconds*1000+6000:Timeout.Infinite;
                    signaled=WaitHandle.WaitAny(new WaitHandle[]{ended,halt},limit);
                    timedOut=signaled==WaitHandle.WaitTimeout;
                }
                if(signaled!=0) {
                    try { input.WriteLine("stop"); } catch(IOException) {}
                    if(!child.WaitForExit(10000)) throw new TimeoutException("Arrêt forcé. Vérifie le fichier partiel.");
                }
                child.WaitForExit();
                TotalMs=elapsed.ElapsedMilliseconds;
                try { CpuMs=(long)child.TotalProcessorTime.TotalMilliseconds; }
                catch(InvalidOperationException) { TotalMs=0; }
                if(timedOut) throw new TimeoutException("Le moteur Windows ne répond pas.");
                if(child.ExitCode!=0)
                    throw new InvalidOperationException("Capture Windows interrompue. "+error+
                        "\nVérifie les autorisations ou sélectionne un moteur FFmpeg dans les réglages.");
                if(saved==null && halt.WaitOne(0)) return null;
                if(saved==null || Path.GetFileName(saved)!=saved || !File.Exists(Path.Combine(settings.folder,saved)))
                    throw new IOException("Le moteur n’a pas confirmé le fichier enregistré.");
                return Path.Combine(settings.folder,saved);
            }
        }
    }
}
