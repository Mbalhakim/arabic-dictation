using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ArabicDictation
{
    // ------------------------------------------------------------------ main window (large and simple)
    partial class MainForm : Form
    {
        const int WM_HOTKEY = 0x0312;
        const int HOTKEY_ID = 1;
        const uint MOD_NOREPEAT = 0x4000;   // holding F9 down must not toggle on/off repeatedly
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        const string AppTitle = "الكتابة بالصوت";
        readonly Font bigBtnFont = new Font("Segoe UI", 18f, FontStyle.Bold);
        readonly Font smallBtnFont = new Font("Segoe UI", 14f, FontStyle.Bold);

        readonly string appDir;
        readonly Settings settings;

        Label titleLabel, closeBtn, micBtn, liveLabel, mainBtn;
        Panel levelBack, levelFill;
        NotifyIcon tray;
        ContextMenuStrip trayMenu, micMenu;
        ToolStripMenuItem toggleItem, trayMic;
        Icon iconIdle, iconListen, iconBusy;

        Recorder recorder;
        Segmenter segmenter;
        Transcriber transcriber;
        bool listening;
        bool closeConfirmed;
        bool hasLiveText;
        Keys activeHotkey;

        // Live typing state. Word's text after the last finished sentence is the concatenation of
        // `pending` sentences (oldest first); `tailTyped` is exactly what we typed for them.
        class LiveUtt { public int Id; public string Text = ""; public bool Final; }
        readonly List<LiveUtt> pending = new List<LiveUtt>();
        string tailTyped = "";
        IntPtr liveWindow = IntPtr.Zero;
        int lastFinalUtt;

        // window in front when each sentence started (filled from the recording thread)
        readonly Dictionary<int, IntPtr> targets = new Dictionary<int, IntPtr>();
        string clipBacklog = "";
        WordFixes wordFixes;

        public MainForm()
        {
            appDir = AppDomain.CurrentDomain.BaseDirectory;
            settings = Settings.Load(Path.Combine(appDir, "settings.txt"));
            wordFixes = new WordFixes(Path.Combine(appDir, "words.txt"));

            Text = AppTitle;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(560, 210);
            BackColor = Ui.Back;
            RightToLeft = RightToLeft.Yes;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);

            // --- top bar: [× إغلاق] [الميكروفون] .......... الكتابة بالصوت
            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 44;
            bar.BackColor = Ui.Bar;
            bar.RightToLeft = RightToLeft.No;

            closeBtn = Ui.MakeButton("×  إغلاق", 13f, Ui.GrayButton);
            closeBtn.Dock = DockStyle.Left;
            closeBtn.Width = 110;
            closeBtn.MouseEnter += delegate { closeBtn.BackColor = Ui.Red; };
            closeBtn.MouseLeave += delegate { closeBtn.BackColor = Ui.GrayButton; };
            closeBtn.Click += delegate { AskClose(); };

            micBtn = Ui.MakeButton("الميكروفون", 12f, Color.FromArgb(55, 55, 60));
            micBtn.Dock = DockStyle.Left;
            micBtn.Width = 120;
            micBtn.Click += delegate { micMenu.Show(micBtn, new Point(0, micBtn.Height)); };

            titleLabel = new Label();
            titleLabel.Dock = DockStyle.Fill;
            titleLabel.Text = AppTitle;
            titleLabel.ForeColor = Color.White;
            titleLabel.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
            titleLabel.TextAlign = ContentAlignment.MiddleCenter;
            titleLabel.MouseDown += OnDrag;

            bar.Controls.Add(titleLabel);
            Panel gap = new Panel(); gap.Dock = DockStyle.Left; gap.Width = 2; gap.BackColor = Ui.Bar;
            bar.Controls.Add(micBtn);
            bar.Controls.Add(gap);
            bar.Controls.Add(closeBtn);
            bar.MouseDown += OnDrag;

            // --- middle: hints, or the words being heard
            liveLabel = new Label();
            liveLabel.Dock = DockStyle.Fill;
            liveLabel.ForeColor = Ui.Hint;
            liveLabel.Font = new Font("Segoe UI", 15f);
            liveLabel.TextAlign = ContentAlignment.MiddleCenter;
            liveLabel.Padding = new Padding(10, 0, 10, 0);
            liveLabel.MouseDown += OnDrag;

            // --- microphone level bar
            levelBack = new Panel();
            levelBack.Dock = DockStyle.Bottom;
            levelBack.Height = 6;
            levelBack.BackColor = Ui.Bar;
            levelBack.RightToLeft = RightToLeft.No;
            levelFill = new Panel();
            levelFill.Dock = DockStyle.Left;
            levelFill.Width = 0;
            levelFill.BackColor = Color.LimeGreen;
            levelBack.Controls.Add(levelFill);

            // --- big start / stop button
            mainBtn = Ui.MakeButton("", 18f, Ui.Green);
            mainBtn.Dock = DockStyle.Bottom;
            mainBtn.Height = 72;
            mainBtn.Font = bigBtnFont;
            mainBtn.Click += delegate { OnMainButton(); };

            Controls.Add(liveLabel);
            Controls.Add(levelBack);
            Controls.Add(mainBtn);
            Controls.Add(bar);

            iconIdle = MakeDotIcon(Color.Gray);
            iconListen = MakeDotIcon(Color.Red);
            iconBusy = MakeDotIcon(Color.Orange);

            micMenu = new ContextMenuStrip();
            micMenu.RightToLeft = RightToLeft.Yes;
            micMenu.Font = new Font("Segoe UI", 12f);
            micMenu.Opening += delegate { BuildMicItems(micMenu.Items); };

            trayMenu = new ContextMenuStrip();
            trayMenu.RightToLeft = RightToLeft.Yes;
            trayMenu.Font = new Font("Segoe UI", 12f);
            toggleItem = new ToolStripMenuItem("ابدأ الكلام");
            toggleItem.Click += delegate { Toggle(); };
            trayMic = new ToolStripMenuItem("الميكروفون");
            ToolStripMenuItem exitItem = new ToolStripMenuItem("إغلاق البرنامج");
            exitItem.Click += delegate { AskClose(); };
            ToolStripMenuItem wordsItem = new ToolStripMenuItem("قائمة تصحيح الكلمات");
            wordsItem.Click += delegate
            {
                try { Process.Start("notepad.exe", "\"" + Path.Combine(appDir, "words.txt") + "\""); } catch { }
            };
            trayMenu.Items.Add(toggleItem);
            trayMenu.Items.Add(trayMic);
            trayMenu.Items.Add(wordsItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(exitItem);
            trayMenu.Opening += delegate { BuildMicItems(trayMic.DropDownItems); };

            tray = new NotifyIcon();
            tray.Icon = iconIdle;
            tray.Text = AppTitle;
            tray.ContextMenuStrip = trayMenu;
            tray.Visible = true;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Toggle(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!FindFiles())
            {
                closeConfirmed = true;
                Close();
                return;
            }

            activeHotkey = settings.Hotkey;
            if (!RegisterHotKey(Handle, HOTKEY_ID, MOD_NOREPEAT, (uint)activeHotkey)
                && !RegisterHotKey(Handle, HOTKEY_ID, 0, (uint)activeHotkey))
            {
                activeHotkey = Keys.F8;
                if (!RegisterHotKey(Handle, HOTKEY_ID, MOD_NOREPEAT, (uint)activeHotkey))
                    activeHotkey = Keys.None;
            }

            StartTranscriber();
            UpdateStatus();
        }

        // ---------- files

        string ModelDir { get { return Path.Combine(Path.Combine(appDir, "models"), "fastconformer-ar"); } }
        string SherpaDir { get { return Path.Combine(appDir, "sherpa"); } }

        bool FindFiles()
        {
            if (File.Exists(Path.Combine(SherpaDir, SherpaAsr.DllName)) && SherpaAsr.HasModel(ModelDir)) return true;
            Ask("بعض ملفات البرنامج مفقودة.\nانسخ المجلد كاملاً مرة أخرى.\n\n" +
                "Some program files are missing (sherpa or models\\fastconformer-ar). Copy the whole folder again.",
                "حسناً");
            return false;
        }

        void StartTranscriber()
        {
            Transcriber t = new Transcriber(SherpaDir, ModelDir, settings, Path.Combine(appDir, "temp"));
            t.Result += delegate(int utt, string s, bool final) { SafeInvoke(delegate { OnResult(utt, s, final); }); };
            t.StateChanged += delegate { SafeInvoke(UpdateStatus); };
            t.Error += delegate(string msg) { SafeInvoke(delegate { ShowError(msg); }); };
            transcriber = t;
            t.Start();
        }

        void SafeInvoke(MethodInvoker m)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(m); } catch { }
        }

        // ---------- microphone choice

        void BuildMicItems(ToolStripItemCollection items)
        {
            items.Clear();
            ToolStripMenuItem def = new ToolStripMenuItem("الميكروفون الافتراضي");
            def.Checked = settings.Mic.Length == 0;
            def.Click += delegate { SelectMic(""); };
            items.Add(def);
            string[] names = Recorder.ListDevices();
            if (names.Length == 0)
            {
                ToolStripMenuItem none = new ToolStripMenuItem("لا يوجد ميكروفون موصول");
                none.Enabled = false;
                items.Add(none);
                return;
            }
            items.Add(new ToolStripSeparator());
            foreach (string n in names)
            {
                string name = n;
                ToolStripMenuItem it = new ToolStripMenuItem(name);
                it.RightToLeft = RightToLeft.No;
                it.Checked = settings.Mic == name;
                it.Click += delegate { SelectMic(name); };
                items.Add(it);
            }
        }

        void SelectMic(string name)
        {
            settings.Mic = name;
            settings.Save("mic", name);
            if (listening)
            {
                StopListening();
                StartListening();
            }
            UpdateStatus();
        }

        // ---------- hotkey / mouse / closing

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                Toggle();
                return;
            }
            base.WndProc(ref m);
        }

        void OnDrag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1 /*WM_NCLBUTTONDOWN*/, new IntPtr(2) /*HTCAPTION*/, IntPtr.Zero);
        }

        // The "are you sure?" question is asked in OnFormClosing, so Alt+F4 asks too.
        void AskClose() { Close(); }

        // ---------- listening

        void Toggle()
        {
            if (transcriber == null) return;
            if (listening) StopListening(); else StartListening();
        }

        void StartListening()
        {
            try
            {
                // Live mode: the sentence so far is decoded again every LiveIntervalMs.
                int liveMs = settings.Live == "off" ? 0 : settings.LiveIntervalMs;
                segmenter = new Segmenter(settings.SilenceMs, settings.MinThreshold, 14000, liveMs);
                segmenter.Segment += delegate(int utt, short[] seg, bool final)
                {
                    Transcriber t = transcriber;
                    if (t != null) t.Enqueue(utt, seg, final);
                };
                segmenter.Level += delegate(double rms, bool speech) { SafeInvoke(delegate { ShowLevel(rms, speech); }); };
                segmenter.Started += delegate(int utt)
                {
                    IntPtr w = GetForegroundWindow();
                    lock (targets) { targets[utt] = w; }
                };
                recorder = new Recorder(Recorder.FindDevice(settings.Mic));
                recorder.ChunkReady += delegate(short[] chunk) { Segmenter sg = segmenter; if (sg != null) sg.Add(chunk); };
                pending.Clear();
                tailTyped = "";
                hasLiveText = false;
                recorder.Start();
                listening = true;
            }
            catch (Exception ex)
            {
                if (recorder != null) { recorder.Dispose(); recorder = null; }
                segmenter = null;
                listening = false;
                ShowError(ex.Message);
            }
            UpdateStatus();
        }

        // Stop turns the microphone off at once. What was already said is still typed (the button
        // shows "جاري كتابة آخر ما قلته"); pressing the button again throws it away (CancelWriting).

        void StopListening()
        {
            listening = false;
            if (recorder != null) { recorder.Dispose(); recorder = null; }
            if (segmenter != null) { segmenter.Flush(); segmenter = null; }
            ShowLevel(0, false);
            UpdateStatus();
        }

        bool Finishing { get { return !listening && transcriber != null && transcriber.Busy; } }

        void CancelWriting()
        {
            if (transcriber != null) transcriber.Cancel();
            pending.Clear();
            tailTyped = "";
            UpdateStatus();
        }

        void OnMainButton()
        {
            if (Finishing) CancelWriting(); else Toggle();
        }

        void ShowLevel(double rms, bool speech)
        {
            if (!listening) rms = 0;
            // log-ish scale so quiet voices still move the bar
            double v = rms <= 0 ? 0 : Math.Min(1.0, Math.Log10(1 + rms) / Math.Log10(1 + 6000));
            levelFill.Width = (int)(levelBack.Width * v);
            levelFill.BackColor = speech ? Color.LimeGreen : Color.DimGray;
        }

        void UpdateStatus()
        {
            if (IsDisposed) return;
            string key = activeHotkey == Keys.None ? "" : "   (" + activeHotkey + ")";
            mainBtn.Font = bigBtnFont;
            bool loading = transcriber != null && transcriber.Loading;

            if (loading)
            {
                mainBtn.Text = "انتظر قليلاً... البرنامج يستعد";
                mainBtn.BackColor = Ui.Orange;
                tray.Icon = iconBusy;
                Hint("يتم تجهيز البرنامج، قد يأخذ ذلك بضع ثوانٍ");
            }
            else if (listening)
            {
                mainBtn.Text = "■   إيقاف" + key;
                mainBtn.BackColor = Ui.Red;
                tray.Icon = iconListen;
                if (!hasLiveText)
                    Hint(settings.Live == "off"
                        ? "تكلم الآن... يُكتب كلامك بعد كل توقف قصير"
                        : "تكلم الآن... سيظهر كلامك حيث المؤشر");
            }
            else if (Finishing)
            {
                mainBtn.Text = "جاري كتابة آخر ما قلته...  (اضغط للإلغاء)";
                mainBtn.Font = smallBtnFont;
                mainBtn.BackColor = Ui.Orange;
                tray.Icon = iconBusy;
            }
            else
            {
                mainBtn.Text = "●   ابدأ الكلام" + key;
                mainBtn.BackColor = Ui.Green;
                tray.Icon = iconIdle;
                // keep a message that is still useful (e.g. "text saved, press Ctrl+V")
                if (!hasLiveText) Hint("ضع المؤشر حيث تريد الكتابة، ثم اضغط الزر الأخضر");
            }
            toggleItem.Text = listening ? "إيقاف" : "ابدأ الكلام";
        }

        void Hint(string text)
        {
            liveLabel.Text = text;
            liveLabel.ForeColor = Ui.Hint;
            hasLiveText = false;
        }

        void ShowError(string msg)
        {
            liveLabel.Text = msg;
            liveLabel.ForeColor = Ui.ErrorText;
            hasLiveText = true;
            tray.ShowBalloonTip(5000, AppTitle, msg, ToolTipIcon.Error);
        }

        static Icon MakeDotIcon(Color c)
        {
            Bitmap bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (Brush b = new SolidBrush(c)) g.FillEllipse(b, 1, 1, 14, 14);
                using (Pen p = new Pen(Color.White, 1.5f)) g.DrawEllipse(p, 1, 1, 14, 14);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        // A question with Arabic buttons. Returns the index of the clicked button, or -1 if closed.
        int Ask(string question, params string[] buttons)
        {
            return Dialogs.Ask(this, AppTitle, question, buttons);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Ask first, so the program isn't closed by accident.
            if (!closeConfirmed && e.CloseReason == CloseReason.UserClosing)
            {
                if (Ask("هل تريد إغلاق البرنامج؟", "نعم، أغلق", "لا") != 0)
                {
                    e.Cancel = true;
                    return;
                }
                closeConfirmed = true;
            }
            StopListening();
            if (transcriber != null) { transcriber.Dispose(); transcriber = null; }
            if (activeHotkey != Keys.None) UnregisterHotKey(Handle, HOTKEY_ID);
            tray.Visible = false;
            tray.Dispose();
            base.OnFormClosing(e);
        }
    }
}
