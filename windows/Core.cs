using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace QuickVideo {
    public sealed class Policy {
        public int maxWidth, maxHeight, maxSeconds;
        public int[] frameRates;
        public Settings defaults;
        public Dictionary<string, Dictionary<string,string>> transitions;
        public static Policy Load() {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("policy.json")))
                return new JavaScriptSerializer().Deserialize<Policy>(r.ReadToEnd());
        }
        public string Next(string state, string signal) {
            string target;
            return transitions[state].TryGetValue(signal, out target) ? target : state;
        }
    }

    public sealed class Settings {
        public int fps, seconds;
        public bool systemAudio, microphone, copyFile, nvenc;
        public string folder;
        public string engine = "windows";
        public int key = (int)Keys.R, modifiers = 6;
        public static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickVideo");
        public static readonly string Config = Path.Combine(Root, "settings.json");
        public Settings Clone() { return (Settings)MemberwiseClone(); }
        public static Settings Default(Policy p) {
            var s = p.defaults.Clone();
            s.folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "QuickVideo");
            return s;
        }
        public static Settings Read(string path, Policy p) {
            var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path));
            if (s == null || (s.engine!="windows" && s.engine!="ffmpeg") ||
                !ValidHotkey(s.key, s.modifiers) || !Array.Exists(p.frameRates, v => v == s.fps)
                || s.seconds < 0 || s.seconds > p.maxSeconds || string.IsNullOrWhiteSpace(s.folder)
                || !Path.IsPathRooted(s.folder))
                throw new InvalidDataException("Réglages invalides. Vérifie les options avant de les enregistrer.");
            return s;
        }
        public void Save(string path) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        public static bool ValidHotkey(int k, int mods) {
            if (mods < 0 || mods > 7) return false;
            if (k >= (int)Keys.F1 && k <= (int)Keys.F11) return true;
            return (mods & 3) != 0 && ((k >= 65 && k <= 90) || (k >= 48 && k <= 57) || k == 32);
        }
        public string Shortcut {
            get {
                return ((modifiers & 2)!=0 ? "Ctrl + " : "") + ((modifiers & 1)!=0 ? "Alt + " : "")
                    + ((modifiers & 4)!=0 ? "Maj + " : "") + (key == 32 ? "Espace" :
                    key >= 48 && key <= 57 ? ((char)key).ToString() : ((Keys)key).ToString());
            }
        }
        public string NewPath() {
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, "QuickVideo-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss")
                + "-" + Guid.NewGuid().ToString("N").Substring(0,6) + ".mp4");
        }
        public static string FindTool(string file) {
            // Search only explicit absolute locations. Never invoke a shell.
            string[] dirs = (AppDomain.CurrentDomain.BaseDirectory + ";" +
                Environment.GetEnvironmentVariable("PATH") + ";" +
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                             @"Microsoft\WinGet\Links")).Split(';');
            foreach (string d in dirs) {
                try {
                    string dir = d.Trim().Trim('"');
                    if (!Path.IsPathRooted(dir)) continue;
                    string path = Path.Combine(dir, file);
                    if (File.Exists(path)) return path;
                } catch (ArgumentException) {}
            }
            throw new FileNotFoundException(file + " introuvable. Installe FFmpeg 8 complet ou place-le près de QuickVideo.");
        }
    }
}
