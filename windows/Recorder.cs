using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace QuickVideo {
    sealed class FfmpegRecorder {
        readonly Policy policy;
        readonly Settings settings;
        readonly bool simulated;
        volatile bool stopping;
        volatile bool started;
        string errors="";
        long frames;
        public Action Ready;
        public FfmpegRecorder(Policy p, Settings s, bool test=false) {
            policy=p; settings=s.Clone(); simulated=test;
        }
        public void Stop() { stopping=true; }
        public Task<string> RecordAsync() { return Task.Run<string>(() => Run()); }
        public string Arguments(string path, List<AudioPipe> audio) {
            var s=settings;
            string args="-n -hide_banner -loglevel error -nostats -stats_period 0.15 -progress pipe:1 -stdin";
            string factor="min(1,min("+policy.maxWidth+"/iw,"+policy.maxHeight+"/ih))";
            string w="'trunc(iw*"+factor+"/2)*2'", h="'trunc(ih*"+factor+"/2)*2'";
            if (simulated) {
                if (s.nvenc) args+=" -init_hw_device d3d11va=gpu:0 -filter_hw_device gpu";
                args+=" -re -f lavfi -i testsrc2=s=2560x1440:r="+s.fps;
            } else {
                args+=" -f lavfi -i ddagrab=output_idx=0:framerate="+s.fps+":draw_mouse=1:dup_frames=1";
            }
            foreach (var a in audio) args+=a.Input();
            args+=" -map 0:v:0";
            if (audio.Count==2)
                args+=" -filter_complex \"[1:a]aformat=sample_rates=48000:channel_layouts=stereo[sys];"+
                    "[2:a]aformat=sample_rates=48000:channel_layouts=stereo[mic];"+
                    "[sys][mic]amix=inputs=2:duration=longest:normalize=1:weights='1 1.3'[mix]\" -map \"[mix]\"";
            else if (audio.Count==1) args+=" -map 1:a:0";
            if (audio.Count>0) args+=" -c:a aac -ac 2 -ar 48000 -b:a 160k";
            else args+=" -an";
            if (s.nvenc) {
                args+=" -vf \""+(simulated ? "format=bgra,hwupload," : "")+
                    "scale_d3d11=width="+w+":height="+h+":format=nv12\""+
                    " -c:v h264_nvenc -preset p4 -tune ll -rc vbr -cq 21"+
                    (s.fps==60 ? " -b:v 10M -maxrate 20M -bufsize 20M" : " -b:v 6M -maxrate 12M -bufsize 12M");
            } else {
                args+=" -vf \""+(simulated ? "" : "hwdownload,format=bgra,")+
                    "scale=w="+w+":h="+h+":flags=fast_bilinear,format=yuv420p\""+
                    " -c:v libx264 -preset ultrafast -tune zerolatency -crf 21 -threads 4";
            }
            args+=" -g "+(s.fps*2)+" -bf 0 -fps_mode vfr";
            if (s.seconds>0) args+=" -t "+s.seconds;
            return args+" -movflags +hybrid_fragmented+frag_keyframe -f mp4 \""+path+"\"";
        }
        void Progress(object sender, DataReceivedEventArgs e) {
            if (e.Data==null || !e.Data.StartsWith("frame=")) return;
            long value;
            if (!long.TryParse(e.Data.Substring(6),out value) || value<=0) return;
            Interlocked.Exchange(ref frames,value);
            if (!started) { started=true; if (Ready!=null) Ready(); }
        }
        void Log(object sender, DataReceivedEventArgs e) {
            if (string.IsNullOrEmpty(e.Data)) return;
            if (errors.Length<1600) errors+=e.Data+Environment.NewLine;
        }
        string Run() {
            string tool=Settings.FindTool("ffmpeg.exe");
            string output=settings.NewPath();
            string partial=Path.ChangeExtension(output,"partial.mp4");
            var clock=new AudioClock();
            var audio=new List<AudioPipe>();
            try {
                if (settings.systemAudio) audio.Add(new AudioPipe(false,simulated,clock));
                if (settings.microphone) audio.Add(new AudioPipe(true,simulated,clock));
                if (stopping) return null;
                using (var job=new CaptureJob())
                using (var p=new Process()) {
                    p.StartInfo=new ProcessStartInfo(tool,Arguments(partial,audio)) {
                        UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true,
                        RedirectStandardOutput=true, RedirectStandardError=true
                    };
                    p.OutputDataReceived+=Progress;
                    p.ErrorDataReceived+=Log;
                    if (stopping) return null;
                    p.Start();
                    try { job.Attach(p); } catch { if (!p.HasExited) p.Kill(); throw; }
                    foreach (var a in audio) a.Consumer=p.Id;
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    var elapsed=Stopwatch.StartNew();
                    Stopwatch closing=null;
                    string failure=null;
                    while (!p.WaitForExit(60)) {
                        foreach (var a in audio) if (a.Error!=null) failure=a.Error;
                        if (!started && elapsed.Elapsed.TotalSeconds>12)
                            failure="Le moteur de capture ne répond pas. Vérifie l’écran, l’audio et l’encodeur.";
                        if (settings.seconds>0 && elapsed.Elapsed.TotalSeconds>settings.seconds+3) stopping=true;
                        if ((stopping || failure!=null) && closing==null) {
                            closing=Stopwatch.StartNew();
                            try { p.StandardInput.WriteLine("q"); p.StandardInput.Flush(); }
                            catch (IOException) {}
                        }
                        if (closing!=null && closing.Elapsed.TotalSeconds>8) {
                            p.Kill(); failure="Arrêt forcé. Le fichier partiel peut être récupérable.";
                            break;
                        }
                    }
                    p.WaitForExit();
                    foreach (var a in audio) if (a.Error!=null) failure=a.Error;
                    if (failure!=null) throw new InvalidOperationException(failure);
                    if (p.ExitCode!=0)
                        throw new InvalidOperationException("FFmpeg a renvoyé une erreur. "+
                            (settings.nvenc ? "Si NVENC est indisponible, choisis le mode CPU.\n" : "\n")+errors);
                    if (Interlocked.Read(ref frames)==0 || !File.Exists(partial) || new FileInfo(partial).Length<256) {
                        if (stopping) return null;
                        throw new InvalidOperationException("Aucune image enregistrée. "+errors);
                    }
                }
                File.Move(partial,output);
                return output;
            } finally {
                foreach (var a in audio) a.Dispose();
                try {
                    if (File.Exists(partial) && new FileInfo(partial).Length==0) File.Delete(partial);
                } catch (IOException) {}
            }
        }
    }
}
