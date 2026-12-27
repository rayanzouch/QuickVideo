using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace QuickVideo {
    sealed class Toggle : CheckBox {
        public Toggle() {
            AutoSize=false; Cursor=Cursors.Hand; DoubleBuffered=true;
            SetStyle(ControlStyles.UserPaint,true);
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int w=Width-6,h=Height-6;
            using (var b=new SolidBrush(Checked ? Preferences.Mint : Color.FromArgb(78,87,98))) {
                g.FillEllipse(b,3,3,h,h); g.FillEllipse(b,3+w-h,3,h,h);
                g.FillRectangle(b,3+h/2,3,w-h,h);
            }
            int pad=Math.Max(2,h/8);
            using (var knob=new SolidBrush(Checked ? Preferences.Bg : Color.White))
                g.FillEllipse(knob,3+pad+(Checked?w-h:0),3+pad,h-2*pad,h-2*pad);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,ClientRectangle,Color.White,BackColor);
        }
    }

    sealed class Preferences : Form {
        public static readonly Color Bg=Color.FromArgb(21,25,32), Mint=Color.FromArgb(113,233,196);
        static readonly Color soft=Color.FromArgb(177,188,203), panel=Color.FromArgb(41,48,59);
        readonly Settings edit;
        readonly Button shortcut, submit;
        readonly Label path, hint;
        readonly Toggle sys,mic,copy;
        readonly ComboBox rate,codec;
        readonly NumericUpDown seconds;
        bool listening;
        public Func<Settings,bool> Apply;
        readonly ToolTip help=new ToolTip();
        public Preferences(Policy policy, Settings original, Icon appIcon, bool first) {
            edit=original.Clone();
            SuspendLayout();
            AutoScaleMode=AutoScaleMode.Dpi; AutoScaleDimensions=new SizeF(96,96);
            BackColor=Bg; ForeColor=Color.White; Text="QuickVideo";
            Icon=appIcon; FormBorderStyle=FormBorderStyle.FixedSingle;
            MaximizeBox=false; MinimizeBox=false; StartPosition=FormStartPosition.CenterScreen;
            ClientSize=new Size(500,610); AutoScroll=true;
            int avail=(int)(Screen.PrimaryScreen.WorkingArea.Height*96.0/CreateGraphicsDpi())-65;
            if (avail<610) { ClientSize=new Size(525,Math.Max(320,avail)); AutoScrollMinSize=new Size(500,610); }
            LabelAt("●  QuickVideo",24,15,235,38,19,Color.White,true);
            LabelAt("MP4    /    H.264",291,20,184,30,10,Mint,true,ContentAlignment.MiddleRight);
            LabelAt("Écran principal   ·   Jusqu’à 1080p   ·   Enregistrement local",26,55,462,24,10,soft);
            Line(92);
            LabelAt("Démarrer et arrêter",26,107,225,34,11,Color.White,true);
            shortcut=ActionButton(edit.Shortcut,265,104,210,39,false);
            shortcut.Click+=delegate { Listen(true); };
            shortcut.LostFocus+=delegate { if (listening) Listen(false); };
            hint=LabelAt("",26,146,449,26,9,soft);
            Listen(false);
            Line(185);
            LabelAt("Son du PC",26,196,180,35,11,Color.White,true);
            sys=Switch("Son du PC",edit.systemAudio,420,198);
            LabelAt("Microphone",26,238,180,35,11,Color.White,true);
            mic=Switch("Microphone",edit.microphone,420,240);
            Line(286);
            LabelAt("Fluidité",26,296,120,26,10,soft);
            rate=Picker(26,326,105);
            foreach (int fps in policy.frameRates) rate.Items.Add(fps+" i/s");
            rate.SelectedIndex=Array.IndexOf(policy.frameRates,edit.fps);
            LabelAt("Encodeur",149,296,154,26,10,soft);
            codec=Picker(149,326,158);
            codec.Items.AddRange(new object[]{"Windows (auto)","FFmpeg NVENC","FFmpeg x264"});
            codec.SelectedIndex=edit.engine=="windows" ? 0 : (edit.nvenc?1:2);
            help.SetToolTip(codec,"Windows choisit l’accélération selon le matériel. Les deux autres modes nécessitent FFmpeg 8 complet.");
            LabelAt("Durée max. (s)",326,296,155,26,10,soft);
            seconds=new NumericUpDown { Minimum=0, Maximum=policy.maxSeconds, Value=edit.seconds,
                Font=Face(11,false), BorderStyle=BorderStyle.FixedSingle, BackColor=panel, ForeColor=Color.White };
            Place(seconds,326,326,149,30);
            LabelAt("0 = arrêt manuel. Le raccourci permet toujours d’arrêter avant.",26,359,455,24,9,soft);
            Line(396);
            LabelAt("Dossier des clips",26,405,270,30,11,Color.White,true);
            path=LabelAt("",26,437,321,26,10,soft);
            path.AutoEllipsis=true;
            UpdatePath();
            var choose=ActionButton("Parcourir…",354,418,121,37,false);
            choose.Click+=delegate {
                using (var dialog=new FolderBrowserDialog { Description="Dossier des clips", SelectedPath=edit.folder }) {
                    if (dialog.ShowDialog(this)==DialogResult.OK) { edit.folder=dialog.SelectedPath; UpdatePath(); }
                }
            };
            LabelAt("Copier aussi dans le presse-papiers",26,476,391,28,10.5f,Color.White,true);
            copy=Switch("Copier le fichier",edit.copyFile,420,477);
            LabelAt("Le fichier reste dans le dossier après le collage.",26,503,451,23,9,soft);
            submit=ActionButton(first ? "Activer le raccourci" : "Enregistrer les réglages",26,546,449,43,true);
            submit.Click+=delegate {
                edit.systemAudio=sys.Checked; edit.microphone=mic.Checked; edit.copyFile=copy.Checked;
                edit.seconds=Decimal.ToInt32(seconds.Value);
                edit.fps=policy.frameRates[rate.SelectedIndex];
                edit.engine=codec.SelectedIndex==0 ? "windows" : "ffmpeg"; edit.nvenc=codec.SelectedIndex==1;
                try {
                    if (edit.engine=="ffmpeg") Settings.FindTool("ffmpeg.exe");
                    Directory.CreateDirectory(edit.folder);
                    if (Apply!=null && !Apply(edit)) {
                        hint.ForeColor=Color.Salmon; hint.Text="Ce raccourci est déjà utilisé. Choisis-en un autre."; return;
                    }
                    DialogResult=DialogResult.OK; Close();
                } catch (Exception ex) { MessageBox.Show(this,ex.Message,"QuickVideo",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
            };
            ResumeLayout(true);
        }
        float CreateGraphicsDpi() { using (var g=CreateGraphics()) return g.DpiX; }
        void UpdatePath() { path.Text=edit.folder; help.SetToolTip(path,edit.folder); }
        static Font Face(float size,bool bold) { return new Font("Segoe UI",size,bold ? FontStyle.Bold : FontStyle.Regular); }
        void Place(Control c,int x,int y,int w,int h) { c.SetBounds(x,y,w,h); Controls.Add(c); }
        void Line(int y) { Place(new Panel {BackColor=Color.FromArgb(57,65,76)},26,y,449,1); }
        Label LabelAt(string text,int x,int y,int w,int h,float size,Color color,bool bold=false,
                      ContentAlignment align=ContentAlignment.MiddleLeft) {
            var label=new Label { Text=text, ForeColor=color, Font=Face(size,bold), TextAlign=align, UseMnemonic=false };
            Place(label,x,y,w,h); return label;
        }
        ComboBox Picker(int x,int y,int w) {
            var box=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, FlatStyle=FlatStyle.Flat,
                Font=Face(10.5f,false), BackColor=panel, ForeColor=Color.White };
            Place(box,x,y,w,30); return box;
        }
        Toggle Switch(string title,bool initial,int x,int y) {
            var b=new Toggle {Checked=initial, AccessibleName=title};
            Place(b,x,y,55,31); return b;
        }
        Button ActionButton(string text,int x,int y,int w,int h,bool primary) {
            var b=new Button {Text=text,Font=Face(10.5f,true),FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
                BackColor=primary ? Mint : panel,ForeColor=primary ? Bg : Color.White };
            b.FlatAppearance.BorderSize=0;
            Place(b,x,y,w,h); return b;
        }
        void Listen(bool on) {
            listening=on;
            shortcut.Text=on ? "Appuie sur les touches…" : edit.Shortcut;
            shortcut.ForeColor=on ? Mint : Color.White;
            hint.ForeColor=soft;
            hint.Text=on ? "F1 à F11 ou Ctrl / Alt + touche. Échap pour annuler." :
                "Clique sur le raccourci pour le modifier. Il fonctionne en arrière-plan.";
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys data) {
            if (!listening) return base.ProcessCmdKey(ref msg,data);
            int k=(int)(data & Keys.KeyCode);
            int mods=((data&Keys.Alt)!=0?1:0) | ((data&Keys.Control)!=0?2:0) | ((data&Keys.Shift)!=0?4:0);
            if (k==27) Listen(false);
            else if (Settings.ValidHotkey(k,mods)) { edit.key=k; edit.modifiers=mods; Listen(false); }
            return true;
        }
        protected override void Dispose(bool disposing) {
            if (disposing) help.Dispose();
            base.Dispose(disposing);
        }
    }
}
