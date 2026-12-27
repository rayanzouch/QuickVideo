using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Collections.Specialized;
using System.Threading;
using System.Windows.Forms;

namespace QuickVideo {
    static class App {
        [STAThread] static int Main(string[] args) {
            if(args.Length==1 && args[0]=="--worker") return NativeEncoder.Worker(false);
            if(args.Length!=0) return 2;
            bool first;
            using(var mutex=new Mutex(true,@"Local\QuickVideo.Tray",out first)) {
                if(!first) { MessageBox.Show("QuickVideo est déjà dans la zone de notification.","QuickVideo"); return 0; }
                Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using(var tray=new Tray(false)) Application.Run(tray);
            }
            return 0;
        }
    }

    sealed class Tray : ApplicationContext {
        readonly Policy policy=Policy.Load();
        readonly HotkeyWindow window=new HotkeyWindow();
        readonly NotifyIcon tray=new NotifyIcon();
        readonly ContextMenuStrip menu=new ContextMenuStrip();
        readonly Icon idleIcon=Glyph(false),recordIcon=Glyph(true);
        readonly ToolStripItem record,configure,folder,report;
        string summary;
        Settings settings;
        string state="idle";
        Recorder active;
        bool quitting,editing,bound;
        static Icon Glyph(bool recording) {
            using(var image=new Bitmap(48,48))
            using(var g=Graphics.FromImage(image)) {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.White,1,1,46,46);
                using(var shade=new SolidBrush(Preferences.Bg)) g.FillEllipse(shade,3,3,42,42);
                using(var accent=new SolidBrush(recording?Color.FromArgb(255,87,82):Preferences.Mint)) {
                    if(recording) g.FillRectangle(accent,13,13,22,22);
                    else g.FillEllipse(accent,11,11,26,26);
                }
                var handle=image.GetHicon();
                try { using(var icon=Icon.FromHandle(handle)) return (Icon)icon.Clone(); }
                finally { Native.DestroyIcon(handle); }
            }
        }
        public Tray(bool benchmark) {
            var handle=window.Handle;
            settings=Settings.Default(policy);
            bool first=!File.Exists(Settings.Config);
            if(!benchmark && !first) {
                try { settings=Settings.Read(Settings.Config,policy); }
                catch(Exception e) { first=true; Warn(e.Message); }
            }
            window.Pressed=Toggle;
            tray.MouseClick+=(sender,e)=>{ if(e.Button==MouseButtons.Left) Toggle(); };
            record=menu.Items.Add("",null,delegate { Toggle(); });
            folder=menu.Items.Add("Ouvrir les clips",null,delegate {
                try {
                    string path=Directory.CreateDirectory(settings.folder).FullName;
                    Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
                } catch(Exception e) { Warn(e.Message); }
            });
            configure=menu.Items.Add("Réglages…",null,delegate { Edit(false); });
            report=menu.Items.Add("Performances du dernier clip…",null,delegate {
                MessageBox.Show(summary,"QuickVideo  ·  Dernier clip",MessageBoxButtons.OK,MessageBoxIcon.Information);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quitter",null,delegate { Quit(); });
            tray.ContextMenuStrip=menu;
            Refresh();
            if(benchmark) return;
            tray.Visible=true;
            if(!first) bound=window.Bind(settings);
            if(first || !bound) window.BeginInvoke(new Action(delegate {
                if(!first) Warn("Ce raccourci est déjà utilisé. Choisis-en un autre.");
                Edit(true);
            }));
        }
        void Edit(bool first) {
            if(editing||active!=null) return;
            editing=true;
            using(var dialog=new Preferences(policy,settings,idleIcon,first)) {
                dialog.Apply=delegate(Settings next) {
                    if(!window.Bind(next)) return false;
                    try { next.Save(Settings.Config); }
                    catch {
                        if(bound) window.Bind(settings); else window.Unbind();
                        throw;
                    }
                    settings=next.Clone(); bound=true; return true;
                };
                if(dialog.ShowDialog()!=DialogResult.OK && !bound) quitting=true;
            }
            editing=false;
            Refresh();
            if(quitting) Quit();
            else if(first) Notify("Prêt  ·  "+settings.Shortcut,"Le clic droit sur l’icône ouvre les réglages.");
        }
        void Refresh() {
            bool idle=state=="idle";
            string caption=idle?"Enregistrer":state=="stopping"?"Finalisation…":
                state=="starting"?"Annuler le démarrage":"Arrêter";
            tray.Icon=idle?idleIcon:recordIcon;
            tray.Text="QuickVideo  ·  "+caption+"  ·  "+settings.Shortcut;
            record.Text=caption+"     "+settings.Shortcut;
            record.Enabled=state!="stopping";
            configure.Enabled=folder.Enabled=idle;
            report.Visible=idle && summary!=null;
        }
        void Advance(string signal) { state=policy.Next(state,signal); Refresh(); }
        async void Toggle() {
            if(editing || quitting || state=="stopping") return;
            Advance("toggle");
            if(active!=null) { active.Stop();return; }
            var session=new Recorder(policy,settings);
            active=session;
            session.Ready=delegate {
                window.BeginInvoke(new Action(delegate {
                    if(active==session && state=="starting") Advance("ready");
                }));
            };
            string path=null;
            Exception error=null;
            try { path=await session.RecordAsync(); }
            catch(Exception e) { error=e; }
            active=null;
            if(path!=null) summary=session.Report;
            Advance(error==null?"done":"failed");
            if(error!=null) Warn(error.Message);
            else if(path!=null) {
                string message=Path.GetFileName(path);
                if(settings.copyFile) {
                    try {
                        var files=new StringCollection();
                        files.Add(path); Clipboard.SetFileDropList(files);
                        message+="\nFichier copié dans le presse-papiers.";
                    } catch(Exception) { message+="\nPresse-papiers indisponible."; }
                }
                if(!quitting) Notify("Clip enregistré",message);
            }
            if(quitting) ExitThread();
        }
        void Quit() {
            quitting=true;
            if(active==null) ExitThread();
            else { Advance("toggle"); active.Stop(); }
        }
        void Notify(string title,string message) { tray.ShowBalloonTip(2200,title,message,ToolTipIcon.None); }
        static void Warn(string message) { MessageBox.Show(message,"QuickVideo",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        protected override void Dispose(bool disposing) {
            if(disposing) {
                if(active!=null) active.Stop();
                tray.Visible=false; tray.Dispose(); menu.Dispose();
                window.Dispose(); idleIcon.Dispose(); recordIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
