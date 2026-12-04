// Arabic Dictation - offline speech-to-text that types into any program (e.g. old Microsoft Word).
// Press F9, speak Arabic, and each sentence is typed where the cursor is, right after you pause.
// Fully offline: NVIDIA's Arabic FastConformer (nvidia/stt_ar_fastconformer_hybrid_large_pcd_v1.0,
// converted to ONNX) run through sherpa-onnx's C API (class SherpaAsr), on the CPU.
//  - The microphone audio is split at pauses (Segmenter); each sentence is decoded on a worker thread
//    (Transcriber) and typed into the window that was in front when it was spoken.
//  - Optional live mode: the current sentence is re-decoded every ~0.7 s and typed while you speak.
// Written for C# 3 / .NET 3.5 (the compiler that ships with Windows), so nothing has to be installed.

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

[assembly: System.Reflection.AssemblyTitle("Arabic Dictation")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]

namespace ArabicDictation
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (Mutex m = new Mutex(true, "ArabicDictation_SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("البرنامج يعمل بالفعل.\nArabic Dictation is already running.", "Arabic Dictation");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }

    // ------------------------------------------------------------------ settings
    class Settings
    {
        public Keys Hotkey = Keys.F9;
        public string Mic = "";
        public int Threads = 0;               // 0 = automatic (up to 4)
        public string Live = "off";           // off (type each sentence once, after a pause) | word | window
        public int LiveIntervalMs = 700;
        public string TypeMethod = "type";    // type (unicode keystrokes) | paste (clipboard)
        public bool StripTashkeel = true;
        public int SilenceMs = 600;
        public int MinThreshold = 250;
        public bool RestoreClipboard = true;
        public bool SaveAudio = false; // keep each session's recording + text in temp\recordings (for testing)
        public string TrainingDoc = "";  // last document used with «تسجيل للتدريب»

        string path;

        static bool Bool(string v)
        {
            v = v.ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        public static Settings Load(string path)
        {
            Settings s = new Settings();
            s.path = path;
            if (!File.Exists(path)) return s;
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                try
                {
                    switch (k)
                    {
                        case "hotkey": if (v.Length > 0) s.Hotkey = (Keys)Enum.Parse(typeof(Keys), v, true); break;
                        case "mic": s.Mic = v; break;
                        case "threads": s.Threads = int.Parse(v); break;
                        case "live": if (v.Length > 0) s.Live = v.ToLowerInvariant(); break;
                        case "live_interval_ms": s.LiveIntervalMs = Math.Max(200, int.Parse(v)); break;
                        case "type_method": if (v.Length > 0) s.TypeMethod = v.ToLowerInvariant(); break;
                        case "strip_tashkeel": s.StripTashkeel = Bool(v); break;
                        case "silence_ms": s.SilenceMs = int.Parse(v); break;
                        case "min_threshold": s.MinThreshold = int.Parse(v); break;
                        case "restore_clipboard": s.RestoreClipboard = Bool(v); break;
                        case "save_audio": s.SaveAudio = Bool(v); break;
                        case "training_doc": s.TrainingDoc = v; break;
                    }
                }
                catch { /* ignore bad lines */ }
            }
            return s;
        }

        // Update one "key=value" line in settings.txt, keeping comments and other lines.
        public void Save(string key, string value)
        {
            try
            {
                List<string> lines = new List<string>();
                if (File.Exists(path)) lines.AddRange(File.ReadAllLines(path, Encoding.UTF8));
                bool found = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    string t = lines[i].Trim();
                    if (t.StartsWith("#")) continue;
                    int eq = t.IndexOf('=');
                    if (eq > 0 && t.Substring(0, eq).Trim().ToLowerInvariant() == key)
                    {
                        lines[i] = key + "=" + value;
                        found = true;
                    }
                }
                if (!found) lines.Add(key + "=" + value);
                File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
            }
            catch { }
        }

    }

    // ------------------------------------------------------------------ keyboard output
    static class KeyOut
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public INPUTUNION u; }

        const uint INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_KEYUP = 0x0002;
        const uint KEYEVENTF_UNICODE = 0x0004;
        const ushort VK_BACK = 0x08;

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint n, INPUT[] inputs, int size);

        static INPUT Key(ushort vk, ushort scan, uint flags)
        {
            INPUT i = new INPUT();
            i.type = INPUT_KEYBOARD;
            i.u.ki.wVk = vk;
            i.u.ki.wScan = scan;
            i.u.ki.dwFlags = flags;
            return i;
        }

        // Press Backspace `back` times, then type `text` as Unicode characters, in one batch.
        public static void Send(int back, string text)
        {
            List<INPUT> list = new List<INPUT>(back * 2 + text.Length * 2);
            for (int i = 0; i < back; i++)
            {
                list.Add(Key(VK_BACK, 0, 0));
                list.Add(Key(VK_BACK, 0, KEYEVENTF_KEYUP));
            }
            foreach (char c in text)
            {
                list.Add(Key(0, c, KEYEVENTF_UNICODE));
                list.Add(Key(0, c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
            }
            if (list.Count == 0) return;
            INPUT[] arr = list.ToArray();
            SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
        }
    }

    // ------------------------------------------------------------------ personal word-correction list
    // words.txt next to the program, one rule per line:   wrong => right
    // Whole words/phrases only. Re-read automatically when the file is saved.
    class WordFixes
    {
        readonly string path;
        DateTime loadedStamp = DateTime.MinValue;
        List<KeyValuePair<Regex, string>> rules = new List<KeyValuePair<Regex, string>>();

        public WordFixes(string path) { this.path = path; }

        void Reload()
        {
            try
            {
                if (!File.Exists(path)) { rules.Clear(); return; }
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (stamp == loadedStamp) return;
                List<KeyValuePair<Regex, string>> r = new List<KeyValuePair<Regex, string>>();
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int arrow = line.IndexOf("=>");
                    if (arrow <= 0) continue;
                    string wrong = line.Substring(0, arrow).Trim();
                    string right = line.Substring(arrow + 2).Trim();
                    if (wrong.Length == 0) continue;
                    // (?<!\S) ... (?!\S) = only where the phrase stands as whole words
                    r.Add(new KeyValuePair<Regex, string>(
                        new Regex(@"(?<!\S)" + Regex.Escape(wrong) + @"(?![^\s،.؟!:;,])"), right));
                }
                rules = r;
                loadedStamp = stamp;
            }
            catch { }
        }

        public string Apply(string text)
        {
            Reload();
            foreach (KeyValuePair<Regex, string> kv in rules)
                text = kv.Key.Replace(text, kv.Value.Replace("$", "$$"));
            return Regex.Replace(text, @"\s+", " ").Trim();
        }
    }

    // ------------------------------------------------------------------ main window (large and simple)
    class MainForm : Form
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

        static readonly Color CGreen = Color.FromArgb(34, 139, 58);
        static readonly Color CRed = Color.FromArgb(196, 36, 36);
        static readonly Color COrange = Color.FromArgb(214, 122, 0);
        static readonly Color CBack = Color.FromArgb(40, 40, 44);
        static readonly Color CBar = Color.FromArgb(24, 24, 27);
        static readonly Color CHint = Color.FromArgb(190, 190, 190);
        const string AppTitle = "الكتابة بالصوت";
        readonly Font bigBtnFont = new Font("Segoe UI", 18f, FontStyle.Bold);
        readonly Font smallBtnFont = new Font("Segoe UI", 14f, FontStyle.Bold);

        readonly string appDir;
        readonly Settings settings;

        Label titleLabel, closeBtn, micBtn, trainBtn, liveLabel, mainBtn;
        static readonly Color CPurple = Color.FromArgb(110, 60, 170);

        // Training recording: records the voice only (nothing is typed) and saves it next to a copy
        // of the document that was read, in the "training" folder.
        bool trainingMode;
        string trainingDoc;
        MemoryStream trainAudio;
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
            BackColor = CBack;
            RightToLeft = RightToLeft.Yes;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);

            // --- top bar: [× إغلاق] [الميكروفون] .......... الكتابة بالصوت
            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 44;
            bar.BackColor = CBar;
            bar.RightToLeft = RightToLeft.No;

            closeBtn = MakeButton("×  إغلاق", 13f, Color.FromArgb(70, 70, 75));
            closeBtn.Dock = DockStyle.Left;
            closeBtn.Width = 110;
            closeBtn.MouseEnter += delegate { closeBtn.BackColor = CRed; };
            closeBtn.MouseLeave += delegate { closeBtn.BackColor = Color.FromArgb(70, 70, 75); };
            closeBtn.Click += delegate { AskClose(); };

            trainBtn = MakeButton("تسجيل للتدريب", 11f, Color.FromArgb(55, 55, 60));
            trainBtn.Dock = DockStyle.Left;
            trainBtn.Width = 130;
            trainBtn.Click += delegate { if (trainingMode) StopTraining(); else StartTraining(); };

            micBtn = MakeButton("الميكروفون", 12f, Color.FromArgb(55, 55, 60));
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
            Panel gap = new Panel(); gap.Dock = DockStyle.Left; gap.Width = 2; gap.BackColor = CBar;
            Panel gap2 = new Panel(); gap2.Dock = DockStyle.Left; gap2.Width = 2; gap2.BackColor = CBar;
            bar.Controls.Add(trainBtn);
            bar.Controls.Add(gap2);
            bar.Controls.Add(micBtn);
            bar.Controls.Add(gap);
            bar.Controls.Add(closeBtn);
            bar.MouseDown += OnDrag;

            // --- middle: hints, or the words being heard
            liveLabel = new Label();
            liveLabel.Dock = DockStyle.Fill;
            liveLabel.ForeColor = CHint;
            liveLabel.Font = new Font("Segoe UI", 15f);
            liveLabel.TextAlign = ContentAlignment.MiddleCenter;
            liveLabel.Padding = new Padding(10, 0, 10, 0);
            liveLabel.MouseDown += OnDrag;

            // --- microphone level bar
            levelBack = new Panel();
            levelBack.Dock = DockStyle.Bottom;
            levelBack.Height = 6;
            levelBack.BackColor = CBar;
            levelBack.RightToLeft = RightToLeft.No;
            levelFill = new Panel();
            levelFill.Dock = DockStyle.Left;
            levelFill.Width = 0;
            levelFill.BackColor = Color.LimeGreen;
            levelBack.Controls.Add(levelFill);

            // --- big start / stop button
            mainBtn = MakeButton("", 18f, CGreen);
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

        static Label MakeButton(string text, float size, Color back)
        {
            Label b = new Label();
            b.Text = text;
            b.ForeColor = Color.White;
            b.BackColor = back;
            b.Font = new Font("Segoe UI", size, FontStyle.Bold);
            b.TextAlign = ContentAlignment.MiddleCenter;
            b.Cursor = Cursors.Hand;
            return b;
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
            if (trainingMode) { StopTraining(); return; }
            if (transcriber == null) return;
            if (listening) StopListening(); else StartListening();
        }

        string TrainingDir { get { return Path.Combine(appDir, "training"); } }

        void StartTraining()
        {
            if (listening) StopListening();
            // Documents are usually read in several sittings: offer to continue the last one.
            string doc = null;
            string last = settings.TrainingDoc;
            if (last.Length > 0 && File.Exists(last))
            {
                int same = Ask("هل ستكمل قراءة نفس المستند؟\n\n" + Path.GetFileName(last),
                    "نعم، نفس المستند", "لا، مستند آخر", "إلغاء");
                if (same != 0 && same != 1) return;
                if (same == 0) doc = last;
            }
            if (doc == null)
            {
                OpenFileDialog dlg = new OpenFileDialog();
                dlg.Title = "اختر المستند الذي ستقرؤه";
                dlg.Filter = "المستندات (Word, نص, PDF)|*.docx;*.doc;*.txt;*.pdf;*.rtf|كل الملفات|*.*";
                if (dlg.ShowDialog() != DialogResult.OK) return;
                doc = dlg.FileName;
                settings.TrainingDoc = doc;
                settings.Save("training_doc", doc);
            }
            try
            {
                trainingDoc = doc;
                trainAudio = new MemoryStream();
                MemoryStream ms = trainAudio;
                recorder = new Recorder(Recorder.FindDevice(settings.Mic));
                recorder.ChunkReady += delegate(short[] chunk)
                {
                    byte[] b = new byte[chunk.Length * 2];
                    Buffer.BlockCopy(chunk, 0, b, 0, b.Length);
                    lock (ms) ms.Write(b, 0, b.Length);
                    double sum = 0;
                    foreach (short s in chunk) sum += (double)s * s;
                    double rms = chunk.Length > 0 ? Math.Sqrt(sum / chunk.Length) : 0;
                    SafeInvoke(delegate { ShowLevel(rms, rms > settings.MinThreshold); });
                };
                recorder.Start();
                trainingMode = true;
                trainBtn.BackColor = CPurple;
            }
            catch (Exception ex)
            {
                if (recorder != null) { recorder.Dispose(); recorder = null; }
                trainingMode = false;
                ShowError(ex.Message);
            }
            UpdateStatus();
        }

        void StopTraining()
        {
            if (recorder != null) { recorder.Dispose(); recorder = null; }
            trainingMode = false;
            trainBtn.BackColor = Color.FromArgb(55, 55, 60);
            ShowLevel(0, false);
            try
            {
                byte[] pcm;
                lock (trainAudio) pcm = trainAudio.ToArray();
                trainAudio = null;
                Directory.CreateDirectory(TrainingDir);
                string name = Path.GetFileNameWithoutExtension(trainingDoc) + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm");
                string wav = Path.Combine(TrainingDir, name + ".wav");
                using (BinaryWriter w = new BinaryWriter(File.Create(wav)))
                {
                    w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Length);
                    w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
                    w.Write((short)1); w.Write((short)1); w.Write(Recorder.SampleRate);
                    w.Write(Recorder.SampleRate * 2); w.Write((short)2); w.Write((short)16);
                    w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Length);
                    w.Write(pcm);
                }
                File.Copy(trainingDoc, Path.Combine(TrainingDir, name + Path.GetExtension(trainingDoc)), true);
                int minutes = pcm.Length / (Recorder.SampleRate * 2 * 60);
                int seconds = pcm.Length / (Recorder.SampleRate * 2) % 60;
                liveLabel.Text = "تم الحفظ ✓  (" + minutes + " د " + seconds + " ث)\nسجّل مستنداً آخر بنفس الزر";
                liveLabel.ForeColor = Color.FromArgb(150, 230, 150);
                hasLiveText = true;
            }
            catch (Exception ex)
            {
                ShowError("لم يتم الحفظ: " + ex.Message);
            }
            UpdateStatus();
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
                if (settings.SaveAudio)
                {
                    sessionName = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    MemoryStream ms = new MemoryStream();
                    sessionAudio = ms;
                    recorder.ChunkReady += delegate(short[] chunk)
                    {
                        byte[] b = new byte[chunk.Length * 2];
                        Buffer.BlockCopy(chunk, 0, b, 0, b.Length);
                        lock (ms) ms.Write(b, 0, b.Length);
                    };
                }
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
        // Test recordings (save_audio=1): temp\recordings\<time>.wav = everything the mic heard,
        // <time>.txt = the text that was produced, one sentence per line.
        MemoryStream sessionAudio;
        string sessionName;

        string RecordingsDir { get { return Path.Combine(Path.Combine(appDir, "temp"), "recordings"); } }

        void SaveSessionAudio()
        {
            MemoryStream ms = sessionAudio;
            sessionAudio = null;
            if (ms == null) return;
            try
            {
                Directory.CreateDirectory(RecordingsDir);
                byte[] pcm;
                lock (ms) pcm = ms.ToArray();
                using (BinaryWriter w = new BinaryWriter(File.Create(Path.Combine(RecordingsDir, sessionName + ".wav"))))
                {
                    w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Length);
                    w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
                    w.Write((short)1); w.Write((short)1); w.Write(Recorder.SampleRate);
                    w.Write(Recorder.SampleRate * 2); w.Write((short)2); w.Write((short)16);
                    w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Length);
                    w.Write(pcm);
                }
            }
            catch { }
        }

        void LogSessionText(string text)
        {
            if (!settings.SaveAudio || sessionName == null) return;
            try
            {
                Directory.CreateDirectory(RecordingsDir);
                File.AppendAllText(Path.Combine(RecordingsDir, sessionName + ".txt"), text + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        void StopListening()
        {
            listening = false;
            if (recorder != null) { recorder.Dispose(); recorder = null; }
            SaveSessionAudio();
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
            if (!listening && !trainingMode) rms = 0;
            // log-ish scale so quiet voices still move the bar
            double v = rms <= 0 ? 0 : Math.Min(1.0, Math.Log10(1 + rms) / Math.Log10(1 + 6000));
            levelFill.Width = (int)(levelBack.Width * v);
            levelFill.BackColor = speech ? Color.LimeGreen : Color.DimGray;
        }

        // ---------- results -> screen / Word

        static readonly Regex Tashkeel = new Regex("[ً-ٰٟ]");

        string Normalize(string text)
        {
            if (settings.StripTashkeel) text = Tashkeel.Replace(text, "");
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        void ShowLive(string text)
        {
            // show the end of the text so the newest words are always visible
            const int max = 90;
            liveLabel.Text = text.Length > max ? "…" + text.Substring(text.Length - max) : text;
            liveLabel.ForeColor = Color.White;
            hasLiveText = true;
        }

        void OnResult(int utt, string raw, bool final)
        {
            if (!listening && !final) return;                    // stopped: no more live guesses
            if (!final && utt <= lastFinalUtt) return;          // late live guess for a finished sentence
            if (final && utt > lastFinalUtt) lastFinalUtt = utt;

            string text = Normalize(raw);
            if (final) text = wordFixes.Apply(text);
            if (final && text.Length > 0) LogSessionText(text);
            if (text.Length > 0) ShowLive(text);

            bool liveWord = settings.Live == "word" && settings.TypeMethod != "paste";
            if (!liveWord)
            {
                IntPtr sentenceWindow = IntPtr.Zero;
                lock (targets)
                {
                    if (targets.ContainsKey(utt)) { sentenceWindow = targets[utt]; targets.Remove(utt); }
                }
                if (final && text.Length > 0) Output(text + " ", sentenceWindow);
                return;
            }

            // If the user clicked into another window, never backspace there: forget what we typed.
            IntPtr fg = GetForegroundWindow();
            if (tailTyped.Length > 0 && fg != liveWindow)
            {
                pending.Clear();
                tailTyped = "";
            }
            if (tailTyped.Length == 0) liveWindow = fg;

            // Update this sentence's text (sentences are kept in order; a final for an earlier
            // sentence can arrive while the next one is already being typed live).
            LiveUtt u = null;
            int insertAt = pending.Count;
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].Id == utt) { u = pending[i]; break; }
                if (pending[i].Id > utt) { insertAt = i; break; }
            }
            if (u == null)
            {
                u = new LiveUtt();
                u.Id = utt;
                pending.Insert(insertAt, u);
            }
            u.Text = text.Length > 0 ? text + " " : "";
            if (final) u.Final = true;

            // Make Word match: backspace only the part that differs, then type the new ending.
            StringBuilder sb = new StringBuilder();
            foreach (LiveUtt p in pending) sb.Append(p.Text);
            string target = sb.ToString();
            int common = 0;
            int max = Math.Min(target.Length, tailTyped.Length);
            while (common < max && target[common] == tailTyped[common]) common++;
            int back = tailTyped.Length - common;
            string add = target.Substring(common);
            if (back > 0 || add.Length > 0) KeyOut.Send(back, add);
            tailTyped = target;

            // Finished sentences at the front will never change again.
            while (pending.Count > 0 && pending[0].Final)
            {
                tailTyped = tailTyped.Substring(pending[0].Text.Length);
                pending.RemoveAt(0);
            }
        }

        // Type into the window that was in front when this sentence was spoken. If the user has
        // switched to another window since, don't type there: put the text on the clipboard instead.
        void Output(string text, IntPtr target)
        {
            IntPtr fg = GetForegroundWindow();
            if (target != IntPtr.Zero && fg != target)
            {
                clipBacklog += text;
                try { Clipboard.SetDataObject(clipBacklog.Trim(), true, 10, 50); } catch { }
                liveLabel.Text = "انتقلتَ إلى نافذة أخرى، فلم يُكتب النص.\nالنص محفوظ: ضع المؤشر حيث تريد واضغط Ctrl+V";
                liveLabel.ForeColor = Color.FromArgb(255, 210, 120);
                hasLiveText = true;
                return;
            }
            clipBacklog = "";
            if (settings.TypeMethod == "paste") PasteText(text);
            else KeyOut.Send(0, text);
        }

        void UpdateStatus()
        {
            if (IsDisposed) return;
            string key = activeHotkey == Keys.None ? "" : "   (" + activeHotkey + ")";
            mainBtn.Font = bigBtnFont;
            bool loading = transcriber != null && transcriber.Loading;

            if (trainingMode)
            {
                mainBtn.Text = "■   إنهاء تسجيل التدريب" + key;
                mainBtn.Font = smallBtnFont;
                mainBtn.BackColor = CPurple;
                tray.Icon = iconListen;
                Hint("اقرأ المستند بصوت واضح، ثم اضغط الزر عند الانتهاء.\n" + Path.GetFileName(trainingDoc));
            }
            else if (loading)
            {
                mainBtn.Text = "انتظر قليلاً... البرنامج يستعد";
                mainBtn.BackColor = COrange;
                tray.Icon = iconBusy;
                Hint("يتم تجهيز البرنامج، قد يأخذ ذلك بضع ثوانٍ");
            }
            else if (listening)
            {
                mainBtn.Text = "■   إيقاف" + key;
                mainBtn.BackColor = CRed;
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
                mainBtn.BackColor = COrange;
                tray.Icon = iconBusy;
            }
            else
            {
                mainBtn.Text = "●   ابدأ الكلام" + key;
                mainBtn.BackColor = CGreen;
                tray.Icon = iconIdle;
                // keep a message that is still useful (e.g. "text saved, press Ctrl+V")
                if (!hasLiveText) Hint("ضع المؤشر حيث تريد الكتابة، ثم اضغط الزر الأخضر");
            }
            toggleItem.Text = listening ? "إيقاف" : "ابدأ الكلام";
        }

        void Hint(string text)
        {
            liveLabel.Text = text;
            liveLabel.ForeColor = CHint;
            hasLiveText = false;
        }

        void ShowError(string msg)
        {
            liveLabel.Text = msg;
            liveLabel.ForeColor = Color.FromArgb(255, 150, 140);
            hasLiveText = true;
            tray.ShowBalloonTip(5000, AppTitle, msg, ToolTipIcon.Error);
        }

        // Paste via clipboard + Ctrl+V (type_method=paste): fallback for programs that ignore Unicode keystrokes.
        void PasteText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            string oldText = null;
            if (settings.RestoreClipboard)
            {
                try { if (Clipboard.ContainsText()) oldText = Clipboard.GetText(); } catch { }
            }
            try
            {
                Clipboard.SetDataObject(text, true, 10, 50);
            }
            catch (Exception ex)
            {
                ShowError("Clipboard: " + ex.Message);
                return;
            }

            const byte VK_CONTROL = 0x11, VK_V = 0x56;
            const uint KEYUP = 0x0002;
            keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
            keybd_event(VK_V, 0, 0, UIntPtr.Zero);
            keybd_event(VK_V, 0, KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, 0, KEYUP, UIntPtr.Zero);

            if (oldText != null)
            {
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 500;
                string restore = oldText;
                t.Tick += delegate
                {
                    t.Stop(); t.Dispose();
                    try { Clipboard.SetDataObject(restore, true, 10, 50); } catch { }
                };
                t.Start();
            }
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

        // A question with Arabic buttons (Windows' own message box shows "Yes"/"No" in the Windows
        // language, often English). Returns the index of the clicked button, or -1 if closed.
        int Ask(string question, params string[] buttons)
        {
            using (Form f = new Form())
            {
                f.Text = AppTitle;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.TopMost = true;
                f.RightToLeft = RightToLeft.Yes;
                f.RightToLeftLayout = true;
                f.Font = new Font("Tahoma", 13f);
                f.AutoSize = true;
                f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                f.Padding = new Padding(18);

                TableLayoutPanel t = new TableLayoutPanel();
                t.AutoSize = true;
                t.ColumnCount = 1;
                Label l = new Label();
                l.Text = question;
                l.AutoSize = true;
                l.MaximumSize = new Size(460, 0);
                l.Margin = new Padding(0, 0, 0, 16);
                t.Controls.Add(l);

                FlowLayoutPanel row = new FlowLayoutPanel();
                row.AutoSize = true;
                row.FlowDirection = FlowDirection.LeftToRight;   // mirrored by RightToLeftLayout: first button on the right
                row.WrapContents = false;
                int choice = -1;
                for (int i = 0; i < buttons.Length; i++)
                {
                    Button b = new Button();
                    b.Text = buttons[i];
                    b.AutoSize = true;
                    b.MinimumSize = new Size(110, 44);
                    b.Margin = new Padding(6, 0, 6, 0);
                    int idx = i;
                    b.Click += delegate { choice = idx; f.Close(); };
                    row.Controls.Add(b);
                    if (i == 0) f.AcceptButton = b;
                    if (i == buttons.Length - 1) f.CancelButton = b;
                }
                t.Controls.Add(row);
                f.Controls.Add(t);
                if (Visible) f.ShowDialog(this); else f.ShowDialog();
                return choice;
            }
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
            if (trainingMode) StopTraining();
            StopListening();
            if (transcriber != null) { transcriber.Dispose(); transcriber = null; }
            if (activeHotkey != Keys.None) UnregisterHotKey(Handle, HOTKEY_ID);
            tray.Visible = false;
            tray.Dispose();
            base.OnFormClosing(e);
        }
    }

    // ------------------------------------------------------------------ microphone (winmm, no dependencies)
    class Recorder : IDisposable
    {
        public const int SampleRate = 16000;
        const int BufferMs = 100;
        const int BufferBytes = SampleRate * 2 * BufferMs / 1000;
        const int NumBuffers = 10;
        const int CALLBACK_EVENT = 0x00050000;
        public const uint WAVE_MAPPER = 0xFFFFFFFF;
        const int WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag, nChannels;
            public uint nSamplesPerSec, nAvgBytesPerSec;
            public ushort nBlockAlign, wBitsPerSample, cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength, dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags, dwLoops;
            public IntPtr lpNext, reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WAVEINCAPS
        {
            public ushort wMid, wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint dwFormats;
            public ushort wChannels, wReserved1;
        }

        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW", CharSet = CharSet.Unicode)]
        static extern int waveInGetDevCaps(UIntPtr id, ref WAVEINCAPS caps, int size);
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

        public static string[] ListDevices()
        {
            List<string> names = new List<string>();
            int n = waveInGetNumDevs();
            for (int i = 0; i < n; i++)
            {
                WAVEINCAPS c = new WAVEINCAPS();
                if (waveInGetDevCaps(new UIntPtr((uint)i), ref c, Marshal.SizeOf(typeof(WAVEINCAPS))) == 0)
                    names.Add(c.szPname ?? ("Mic " + i));
                else
                    names.Add("Mic " + i);
            }
            return names.ToArray();
        }

        // Device id for a saved mic name; falls back to the Windows default if it is unplugged.
        public static uint FindDevice(string name)
        {
            if (string.IsNullOrEmpty(name)) return WAVE_MAPPER;
            string[] names = ListDevices();
            for (int i = 0; i < names.Length; i++)
                if (names[i] == name) return (uint)i;
            return WAVE_MAPPER;
        }

        public event Action<short[]> ChunkReady;

        readonly uint deviceId;
        IntPtr hWaveIn;
        IntPtr[] headers = new IntPtr[NumBuffers];
        readonly int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        readonly int flagsOffset = Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags").ToInt32();
        readonly AutoResetEvent evt = new AutoResetEvent(false);
        Thread thread;
        volatile bool running;

        public Recorder(uint deviceId) { this.deviceId = deviceId; }

        public void Start()
        {
            WAVEFORMATEX f = new WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = SampleRate; f.wBitsPerSample = 16;
            f.nBlockAlign = 2; f.nAvgBytesPerSec = SampleRate * 2; f.cbSize = 0;
            int r = waveInOpen(out hWaveIn, deviceId, ref f, evt.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
            if (r != 0)
            {
                hWaveIn = IntPtr.Zero;
                throw new Exception("تعذر فتح الميكروفون (" + r + ")\nCould not open the microphone.");
            }

            for (int i = 0; i < NumBuffers; i++)
            {
                WAVEHDR h = new WAVEHDR();
                h.lpData = Marshal.AllocHGlobal(BufferBytes);
                h.dwBufferLength = BufferBytes;
                headers[i] = Marshal.AllocHGlobal(hdrSize);
                Marshal.StructureToPtr(h, headers[i], false);
                waveInPrepareHeader(hWaveIn, headers[i], hdrSize);
                waveInAddBuffer(hWaveIn, headers[i], hdrSize);
            }
            running = true;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Start();
            waveInStart(hWaveIn);
        }

        void Loop()
        {
            int next = 0;
            while (running)
            {
                evt.WaitOne(200, false);
                while (running)
                {
                    int flags = Marshal.ReadInt32(headers[next], flagsOffset);
                    if ((flags & WHDR_DONE) == 0) break;
                    WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(headers[next], typeof(WAVEHDR));
                    int n = (int)h.dwBytesRecorded / 2;
                    if (n > 0)
                    {
                        short[] s = new short[n];
                        Marshal.Copy(h.lpData, s, 0, n);
                        Action<short[]> cb = ChunkReady;
                        if (cb != null) { try { cb(s); } catch { } }
                    }
                    Marshal.WriteInt32(headers[next], flagsOffset, flags & ~WHDR_DONE);
                    waveInAddBuffer(hWaveIn, headers[next], hdrSize);
                    next = (next + 1) % NumBuffers;
                }
            }
        }

        public void Dispose()
        {
            if (hWaveIn == IntPtr.Zero) return;
            running = false;
            evt.Set();
            if (thread != null) thread.Join(1000);
            waveInReset(hWaveIn);
            for (int i = 0; i < NumBuffers; i++)
            {
                if (headers[i] == IntPtr.Zero) continue;
                waveInUnprepareHeader(hWaveIn, headers[i], hdrSize);
                WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(headers[i], typeof(WAVEHDR));
                Marshal.FreeHGlobal(h.lpData);
                Marshal.FreeHGlobal(headers[i]);
                headers[i] = IntPtr.Zero;
            }
            waveInClose(hWaveIn);
            hWaveIn = IntPtr.Zero;
        }
    }

    // ------------------------------------------------------------------ split speech at pauses
    delegate void LevelHandler(double rms, bool speech);
    delegate void SegmentHandler(int utterance, short[] audio, bool final);
    delegate void ResultHandler(int utterance, string text, bool final);

    class Segmenter
    {
        const int ChunkMs = 100;
        const int MinSpeechMs = 300;
        const int PreRollChunks = 4;

        public event SegmentHandler Segment;
        public event LevelHandler Level;
        public event Action<int> Started;          // a new sentence begins

        readonly int silenceLimitMs;
        readonly int minThreshold;
        readonly int maxSegmentMs;
        readonly int liveIntervalMs;
        readonly Queue<short[]> preRoll = new Queue<short[]>();
        List<short> current;
        double noise = -1;
        int silenceMs, speechMs, totalMs, sinceLiveMs;
        int utterance;
        static int lastUtterance;   // sentence numbers keep increasing across stop/start

        public Segmenter(int silenceMs, int minThreshold, int maxSegmentMs, int liveIntervalMs)
        {
            silenceLimitMs = silenceMs;
            this.minThreshold = minThreshold;
            this.maxSegmentMs = maxSegmentMs;
            this.liveIntervalMs = liveIntervalMs;
        }

        public void Add(short[] chunk)
        {
            double rms = Rms(chunk);
            double threshold = Math.Max(minThreshold, noise * 3.0);
            bool loud = noise >= 0 && rms > threshold;

            LevelHandler lv = Level;
            if (lv != null) lv(rms, loud || current != null);

            if (current == null)
            {
                if (loud)
                {
                    current = new List<short>(Recorder.SampleRate * maxSegmentMs / 1000);
                    foreach (short[] p in preRoll) current.AddRange(p);
                    preRoll.Clear();
                    current.AddRange(chunk);
                    speechMs = ChunkMs; silenceMs = 0; totalMs = ChunkMs; sinceLiveMs = 0;
                    utterance = Interlocked.Increment(ref lastUtterance);
                    Action<int> st = Started;
                    if (st != null) st(utterance);
                }
                else
                {
                    noise = noise < 0 ? rms : noise * 0.95 + rms * 0.05;
                    preRoll.Enqueue(chunk);
                    while (preRoll.Count > PreRollChunks) preRoll.Dequeue();
                }
                return;
            }

            current.AddRange(chunk);
            totalMs += ChunkMs;
            sinceLiveMs += ChunkMs;
            if (loud) { speechMs += ChunkMs; silenceMs = 0; } else silenceMs += ChunkMs;

            // When reading continuously there are no long pauses; to keep text coming, the longer the
            // sentence gets, the shorter the pause needed to end it.
            int limit = silenceLimitMs;
            // (a gap inside a word can be ~0.1 s, so at least 0.2-0.3 s is needed)
            if (totalMs >= 10000) limit = Math.Min(limit, 200);
            else if (totalMs >= 6000) limit = Math.Min(limit, 300);
            if (silenceMs >= limit || totalMs >= maxSegmentMs)
            {
                Emit();
            }
            else if (liveIntervalMs > 0 && sinceLiveMs >= liveIntervalMs && speechMs >= MinSpeechMs && loud)
            {
                // snapshot of the sentence so far, for live text
                sinceLiveMs = 0;
                SegmentHandler cb = Segment;
                if (cb != null) cb(utterance, current.ToArray(), false);
            }
        }

        public void Flush()
        {
            if (current != null) Emit();
        }

        void Emit()
        {
            List<short> seg = current;
            int speech = speechMs;
            current = null;
            SegmentHandler cb = Segment;
            if (cb == null) return;
            // Too short to be speech: still send an empty final so live text typed for it is removed.
            cb(utterance, speech < MinSpeechMs ? new short[0] : seg.ToArray(), true);
        }

        static double Rms(short[] s)
        {
            if (s.Length == 0) return 0;
            double sum = 0;
            for (int i = 0; i < s.Length; i++) sum += (double)s[i] * s[i];
            return Math.Sqrt(sum / s.Length);
        }
    }

    // ------------------------------------------------------------------ FastConformer (sherpa-onnx)
    // NVIDIA's Arabic FastConformer (nvidia/stt_ar_fastconformer_hybrid_large_pcd_v1.0), converted to
    // ONNX, run through sherpa-onnx's C API (sherpa\sherpa-onnx-c-api.dll, v2.0.1). Model files in
    // models\fastconformer-ar: tokens.txt plus encoder/decoder/joiner(.int8).onnx (transducer) and/or
    // model(.int8).onnx (CTC).
    class SherpaAsr
    {
        public const string DllName = "sherpa-onnx-c-api.dll";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetDllDirectory(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufSize);

        const CallingConvention C = CallingConvention.Cdecl;
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxGetVersionStr();
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxCreateOfflineRecognizer(IntPtr config);
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxCreateOfflineStream(IntPtr recognizer);
        [DllImport(DllName, CallingConvention = C)] static extern void SherpaOnnxDestroyOfflineStream(IntPtr stream);
        [DllImport(DllName, CallingConvention = C)]
        static extern void SherpaOnnxAcceptWaveformOffline(IntPtr stream, int sampleRate, float[] samples, int n);
        [DllImport(DllName, CallingConvention = C)] static extern void SherpaOnnxDecodeOfflineStream(IntPtr recognizer, IntPtr stream);
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxGetOfflineStreamResult(IntPtr stream);
        [DllImport(DllName, CallingConvention = C)] static extern void SherpaOnnxDestroyOfflineRecognizerResult(IntPtr result);

        // Byte offsets inside SherpaOnnxOfflineRecognizerConfig (c-api.h of v2.0.1, 64-bit).
        // Every field not set here stays 0 / NULL, which the C API replaces with its defaults.
        const int OffSampleRate = 0, OffFeatureDim = 4;
        const int OffEncoder = 8, OffDecoder = 16, OffJoiner = 24;   // model_config.transducer
        const int OffNemoCtc = 40;                                    // model_config.nemo_ctc.model
        const int OffTokens = 104, OffNumThreads = 112, OffProvider = 120, OffModelType = 128;
        const int ConfigBytes = 4096;                                 // more than sizeof(config)

        IntPtr recognizer = IntPtr.Zero;
        public string Description = "";

        static string Pick(string dir, string name)
        {
            string q = Path.Combine(dir, name + ".int8.onnx");
            if (File.Exists(q)) return q;
            string f = Path.Combine(dir, name + ".onnx");
            return File.Exists(f) ? f : null;
        }

        static bool HasTransducer(string dir)
        {
            return Pick(dir, "encoder") != null && Pick(dir, "decoder") != null && Pick(dir, "joiner") != null;
        }

        public static bool HasModel(string dir)
        {
            return Directory.Exists(dir) && File.Exists(Path.Combine(dir, "tokens.txt"))
                && (HasTransducer(dir) || Pick(dir, "model") != null);
        }

        // Returns null when the recognizer is ready, otherwise what went wrong.
        // Uses the transducer files when present (more accurate), otherwise the CTC model.onnx.
        public string Load(string dllDir, string modelDir, int threads)
        {
            if (IntPtr.Size != 8) return "needs 64-bit Windows";
            SetDllDirectory(dllDir);
            string version = Utf8(SherpaOnnxGetVersionStr());

            bool transducer = HasTransducer(modelDir);
            if (!transducer && Pick(modelDir, "model") == null) return "model files missing in " + modelDir;

            // nemo_transducer tells sherpa-onnx how NeMo's transducer is laid out; "" lets it detect.
            string[] modelTypes = transducer ? new string[] { "nemo_transducer", "" } : new string[] { "" };
            foreach (string modelType in modelTypes)
            {
                List<IntPtr> strings = new List<IntPtr>();
                IntPtr cfg = Marshal.AllocHGlobal(ConfigBytes);
                try
                {
                    for (int i = 0; i < ConfigBytes; i += 4) Marshal.WriteInt32(cfg, i, 0);
                    Marshal.WriteInt32(cfg, OffSampleRate, 16000);
                    Marshal.WriteInt32(cfg, OffFeatureDim, 80);
                    if (transducer)
                    {
                        Marshal.WriteIntPtr(cfg, OffEncoder, Str(strings, Short(Pick(modelDir, "encoder"))));
                        Marshal.WriteIntPtr(cfg, OffDecoder, Str(strings, Short(Pick(modelDir, "decoder"))));
                        Marshal.WriteIntPtr(cfg, OffJoiner, Str(strings, Short(Pick(modelDir, "joiner"))));
                    }
                    else
                    {
                        Marshal.WriteIntPtr(cfg, OffNemoCtc, Str(strings, Short(Pick(modelDir, "model"))));
                    }
                    Marshal.WriteIntPtr(cfg, OffTokens, Str(strings, Short(Path.Combine(modelDir, "tokens.txt"))));
                    Marshal.WriteInt32(cfg, OffNumThreads, Math.Max(1, threads));
                    Marshal.WriteIntPtr(cfg, OffProvider, Str(strings, "cpu"));
                    if (modelType.Length > 0) Marshal.WriteIntPtr(cfg, OffModelType, Str(strings, modelType));

                    recognizer = SherpaOnnxCreateOfflineRecognizer(cfg);
                }
                finally
                {
                    Marshal.FreeHGlobal(cfg);
                    foreach (IntPtr p in strings) Marshal.FreeHGlobal(p);
                }
                Description = "sherpa-onnx " + version + ", FastConformer " + (transducer ? "transducer" : "CTC")
                    + (modelType.Length > 0 ? " (" + modelType + ")" : "") + ", " + threads + " threads";
                if (recognizer != IntPtr.Zero) return null;
            }
            return "sherpa-onnx could not load the model in " + modelDir;
        }

        // 16 kHz mono 16-bit audio -> text
        public string Decode(short[] audio)
        {
            float[] f = new float[audio.Length];
            for (int i = 0; i < f.Length; i++) f[i] = audio[i] / 32768f;
            IntPtr stream = SherpaOnnxCreateOfflineStream(recognizer);
            if (stream == IntPtr.Zero) throw new Exception("sherpa-onnx: could not create a stream");
            try
            {
                SherpaOnnxAcceptWaveformOffline(stream, Recorder.SampleRate, f, f.Length);
                SherpaOnnxDecodeOfflineStream(recognizer, stream);
                IntPtr r = SherpaOnnxGetOfflineStreamResult(stream);
                if (r == IntPtr.Zero) return "";
                try { return Utf8(Marshal.ReadIntPtr(r, 0)).Trim(); }   // result->text is the first field
                finally { SherpaOnnxDestroyOfflineRecognizerResult(r); }
            }
            finally { SherpaOnnxDestroyOfflineStream(stream); }
        }

        static IntPtr Str(List<IntPtr> keep, string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            IntPtr p = Marshal.AllocHGlobal(b.Length + 1);
            Marshal.Copy(b, 0, p, b.Length);
            Marshal.WriteByte(p, b.Length, 0);
            keep.Add(p);
            return p;
        }

        static string Utf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0) len++;
            byte[] b = new byte[len];
            Marshal.Copy(p, b, 0, len);
            return Encoding.UTF8.GetString(b);
        }

        // onnxruntime may not open paths with Arabic letters on older Windows; use 8.3 short names.
        static string Short(string path)
        {
            StringBuilder sb = new StringBuilder(1024);
            int n = GetShortPathName(path, sb, sb.Capacity);
            return n > 0 && n < sb.Capacity ? sb.ToString() : path;
        }
    }

    // ------------------------------------------------------------------ transcription worker
    // Sentences are decoded one at a time on a background thread, in order.
    class Transcriber : IDisposable
    {
        class Job
        {
            public int Utt;
            public short[] Audio;
            public bool Final;
            public int Gen;
        }

        int generation;              // bumped by Cancel(); results of older jobs are thrown away

        public event ResultHandler Result;
        public event Action<string> Error;
        public event MethodInvoker StateChanged;

        readonly string sherpaDir, modelDir, tempDir;
        readonly Settings settings;
        readonly Queue<Job> finals = new Queue<Job>();
        Job partial;                 // only the newest live snapshot is kept
        int lastFinalUtt;            // newest utterance that has a final queued or done
        readonly object sync = new object();
        Thread worker;
        volatile bool stop;
        volatile bool busy;
        volatile bool loading = true;
        SherpaAsr asr;               // null until loaded, or if the engine could not start
        readonly Queue<string> log = new Queue<string>();

        public bool Busy { get { return busy; } }
        public bool Loading { get { return loading; } }

        public Transcriber(string sherpaDir, string modelDir, Settings settings, string tempDir)
        {
            this.sherpaDir = sherpaDir;
            this.modelDir = modelDir;
            this.settings = settings;
            this.tempDir = tempDir;
            Directory.CreateDirectory(tempDir);
        }

        public void Start()
        {
            worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Start();
        }

        public void Enqueue(int utt, short[] audio, bool final)
        {
            Job j = new Job();
            j.Utt = utt; j.Audio = audio; j.Final = final;
            lock (sync)
            {
                j.Gen = generation;
                if (final)
                {
                    if (audio.Length > 0 && !busy) { busy = true; ThreadPool.QueueUserWorkItem(delegate { Notify(); }); }
                    finals.Enqueue(j);
                    if (utt > lastFinalUtt) lastFinalUtt = utt;
                    if (partial != null && partial.Utt <= utt) partial = null;
                }
                else
                {
                    if (utt <= lastFinalUtt) return;
                    partial = j;
                }
                Monitor.Pulse(sync);
            }
        }

        // Stop pressed: forget every sentence still waiting, and ignore the one being processed.
        public void Cancel()
        {
            lock (sync)
            {
                generation++;
                finals.Clear();
                partial = null;
            }
            SetBusy(false);
        }

        void Notify()
        {
            MethodInvoker cb = StateChanged;
            if (cb != null) cb();
        }

        void SetBusy(bool b)
        {
            if (busy == b) return;
            busy = b;
            Notify();
        }

        void Run()
        {
            string err;
            SherpaAsr s = new SherpaAsr();
            try
            {
                int threads = settings.Threads > 0 ? settings.Threads : Math.Min(4, Environment.ProcessorCount);
                err = s.Load(sherpaDir, modelDir, threads);
            }
            catch (Exception ex) { err = ex.Message; }
            Log(s.Description);
            if (err == null) asr = s;
            loading = false;
            Notify();
            if (err != null)
            {
                WriteErrorLog("speech engine could not start: " + err);
                Action<string> ecb = Error;
                if (ecb != null) ecb("تعذّر تشغيل محرك التعرف على الكلام (temp\\last_error.log): " + err);
            }

            while (!stop)
            {
                Job job;
                lock (sync)
                {
                    while (finals.Count == 0 && partial == null && !stop) Monitor.Wait(sync);
                    if (stop) return;
                    if (finals.Count > 0) job = finals.Dequeue();
                    else { job = partial; partial = null; }
                }

                if (job.Final) SetBusy(true);
                try
                {
                    string text = "";
                    if (job.Audio.Length > 0 && asr != null) text = Clean(asr.Decode(job.Audio));
                    bool stale;
                    lock (sync) { stale = job.Gen != generation || (!job.Final && job.Utt <= lastFinalUtt); }
                    if (!stale && !stop)
                    {
                        ResultHandler cb = Result;
                        if (cb != null) cb(job.Utt, text, job.Final);
                    }
                }
                catch (Exception ex)
                {
                    if (!stop && job.Final && job.Gen == generation)
                    {
                        WriteErrorLog(ex.Message);
                        Action<string> cb = Error;
                        if (cb != null) cb(ex.Message);
                        ResultHandler rc = Result;
                        if (rc != null) rc(job.Utt, "", true);
                    }
                }
                lock (sync) { if (finals.Count == 0) SetBusy(false); }
            }
        }

        // One line of text; nothing if it has no letters or digits.
        static string Clean(string raw)
        {
            if (raw == null) return "";
            string text = Regex.Replace(raw, @"\s+", " ").Trim();
            foreach (char c in text) if (char.IsLetterOrDigit(c)) return text;
            return "";
        }

        void Log(string line)
        {
            lock (log)
            {
                log.Enqueue(line);
                while (log.Count > 80) log.Dequeue();
            }
        }

        void WriteErrorLog(string message)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(DateTime.Now + "  " + message).AppendLine();
                lock (log) { foreach (string l in log) sb.AppendLine(l); }
                File.WriteAllText(Path.Combine(tempDir, "last_error.log"), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // The recognizer is freed with the process (the worker may still be decoding).
        public void Dispose()
        {
            stop = true;
            lock (sync) { Monitor.PulseAll(sync); }
        }
    }
}
