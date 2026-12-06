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
    // ------------------------------------------------------------------ window (large and simple)
    class VideoForm : Form
    {
        public const string AppTitle = "تفريغ الفيديو";

        readonly string appDir;
        readonly Settings settings;
        Label mainBtn, statusLabel, copyBtn, folderBtn;
        Panel progressBack, progressFill;
        TextBox textBox;

        FileJob job;
        Thread worker;
        volatile bool engineReady;
        string engineError;
        DateTime jobStarted;
        double progress;
        string pendingFile;
        string lastTxt;

        public VideoForm(string startFile)
        {
            appDir = AppDomain.CurrentDomain.BaseDirectory;
            settings = Settings.Load(Path.Combine(appDir, "settings.txt"));
            pendingFile = startFile;

            Text = AppTitle;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(820, 600);
            MinimumSize = new Size(560, 420);
            BackColor = Ui.Back;
            RightToLeft = RightToLeft.Yes;
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;

            mainBtn = Ui.MakeButton("", 18f, Ui.Green);
            mainBtn.Dock = DockStyle.Top;
            mainBtn.Height = 76;
            mainBtn.Click += delegate { OnMainButton(); };

            statusLabel = new Label();
            statusLabel.Dock = DockStyle.Top;
            statusLabel.Height = 74;
            statusLabel.ForeColor = Ui.Hint;
            statusLabel.Font = new Font("Segoe UI", 14f);
            statusLabel.TextAlign = ContentAlignment.MiddleCenter;
            statusLabel.Padding = new Padding(10, 0, 10, 0);

            progressBack = new Panel();
            progressBack.Dock = DockStyle.Top;
            progressBack.Height = 12;
            progressBack.BackColor = Ui.Bar;
            progressBack.RightToLeft = RightToLeft.No;
            progressFill = new Panel();
            progressFill.Dock = DockStyle.Right;   // fills from the right, like Arabic text
            progressFill.Width = 0;
            progressFill.BackColor = Color.LimeGreen;
            progressBack.Controls.Add(progressFill);
            progressBack.Resize += delegate { ShowProgress(progress); };

            textBox = new TextBox();
            textBox.Multiline = true;
            textBox.ReadOnly = true;
            textBox.ScrollBars = ScrollBars.Vertical;
            textBox.Dock = DockStyle.Fill;
            textBox.RightToLeft = RightToLeft.Yes;
            textBox.Font = new Font("Segoe UI", 15f);
            textBox.BackColor = Color.FromArgb(28, 28, 31);
            textBox.ForeColor = Color.White;
            textBox.BorderStyle = BorderStyle.None;
            textBox.AllowDrop = true;
            textBox.DragEnter += OnDragEnter;
            textBox.DragDrop += OnDragDrop;
            Panel textPad = new Panel();
            textPad.Dock = DockStyle.Fill;
            textPad.Padding = new Padding(14);
            textPad.BackColor = Color.FromArgb(28, 28, 31);
            textPad.Controls.Add(textBox);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 58;
            bottom.BackColor = Ui.Bar;
            copyBtn = Ui.MakeButton("نسخ النص", 14f, Ui.GrayButton);
            copyBtn.Dock = DockStyle.Right;
            copyBtn.Width = 200;
            copyBtn.Click += delegate { CopyText(); };
            folderBtn = Ui.MakeButton("فتح المجلد", 14f, Ui.GrayButton);
            folderBtn.Dock = DockStyle.Right;
            folderBtn.Width = 200;
            folderBtn.Click += delegate { OpenFolder(); };
            Panel gap = new Panel(); gap.Dock = DockStyle.Right; gap.Width = 2; gap.BackColor = Ui.Bar;
            bottom.Controls.Add(folderBtn);
            bottom.Controls.Add(gap);
            bottom.Controls.Add(copyBtn);

            Controls.Add(textPad);
            Controls.Add(progressBack);
            Controls.Add(statusLabel);
            Controls.Add(mainBtn);
            Controls.Add(bottom);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!System.IO.File.Exists(Path.Combine(FileJob.SherpaDir(appDir), SherpaAsr.DllName))
                || !SherpaAsr.HasModel(FileJob.ModelDir(appDir)) || !Vad.HasModel(FileJob.VadPath(appDir)))
            {
                Dialogs.Ask(this, AppTitle, "بعض ملفات البرنامج مفقودة.\nثبّت البرنامج مرة أخرى.\n\n" +
                    "Some program files are missing (sherpa, models\\fastconformer-ar or models\\silero_vad.onnx).", "حسناً");
                Close();
                return;
            }
            UpdateUi();
            // Load the speech engine in the background so the first file starts sooner.
            Thread t = new Thread(delegate()
            {
                string err = FileJob.LoadEngine(appDir, settings);
                SafeInvoke(delegate
                {
                    engineReady = err == null;
                    engineError = err;
                    if (err != null) ShowError("تعذّر تشغيل محرك التعرف على الكلام: " + err);
                    UpdateUi();
                    if (pendingFile != null && engineReady) { string f = pendingFile; pendingFile = null; StartFile(f); }
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        void SafeInvoke(MethodInvoker m)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(m); } catch { }
        }

        bool Running { get { return job != null; } }

        void OnMainButton()
        {
            if (Running)
            {
                if (Dialogs.Ask(this, AppTitle, "هل تريد إيقاف التفريغ؟", "نعم، أوقف", "لا، أكمل") == 0) CancelJob();
                return;
            }
            if (!engineReady) return;
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "اختر الفيديو";
            dlg.Filter = "فيديو وصوت|*.mp4;*.m4a;*.m4v;*.mov;*.mp3;*.wav;*.wma;*.wmv;*.aac;*.3gp;*.avi;*.mkv|كل الملفات|*.*";
            string videos = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? "", "Videos");
            dlg.InitialDirectory = Directory.Exists(videos) ? videos : Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            if (dlg.ShowDialog(this) == DialogResult.OK) StartFile(dlg.FileName);
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = !Running && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0 || Running) return;
            if (!engineReady) { pendingFile = files[0]; UpdateUi(); return; }
            StartFile(files[0]);
        }

        void StartFile(string file)
        {
            if (Running) return;
            if (!System.IO.File.Exists(file)) return;
            string txt, srt;
            FileJob.OutputPaths(file, out txt, out srt);
            if (System.IO.File.Exists(txt) || System.IO.File.Exists(srt))
            {
                if (Dialogs.Ask(this, AppTitle, "هذا الفيديو له نص محفوظ من قبل.\nهل تريد تفريغه من جديد واستبدال النص القديم؟",
                    "نعم، من جديد", "لا") != 0) return;
            }

            textBox.Clear();
            lastTxt = null;
            progress = 0;
            ShowProgress(0);
            FileJob j = new FileJob(appDir, settings, file);
            j.Piece += delegate(TextPiece p) { SafeInvoke(delegate { if (job == j) AddPiece(p); }); };
            j.Progress += delegate(double f) { SafeInvoke(delegate { if (job == j) { progress = f; ShowProgress(f); UpdateUi(); } }); };
            j.Finished += delegate(string error) { SafeInvoke(delegate { OnFinished(j, error); }); };
            job = j;
            jobStarted = DateTime.Now;
            worker = new Thread(j.Run);
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.MTA);   // Media Foundation objects live on this thread
            worker.Start();
            UpdateUi();
        }

        void AddPiece(TextPiece p)
        {
            if (textBox.TextLength > 0) textBox.AppendText("\r\n");
            textBox.AppendText(p.Text);
        }

        void CancelJob()
        {
            if (job == null) return;
            job.Cancelled = true;
            job = null;
            ShowProgress(0);
            statusLabel.Text = "تم إيقاف التفريغ. النص الذي ظهر لم يُحفظ، ويمكنك نسخه.";
            statusLabel.ForeColor = Ui.WarnText;
            UpdateUi(true);
        }

        void OnFinished(FileJob j, string error)
        {
            if (job != j) return;   // was cancelled
            job = null;
            if (error != null)
            {
                ShowProgress(0);
                ShowError(error);
                UpdateUi(true);
                return;
            }
            ShowProgress(1);
            lastTxt = j.TxtPath;
            if (textBox.TextLength == 0)
            {
                statusLabel.Text = "انتهى، لكن لم يُسمع كلام في هذا الملف.";
                statusLabel.ForeColor = Ui.WarnText;
            }
            else
            {
                statusLabel.Text = "انتهى ✓  حُفظ النص بجانب الفيديو:\n" + Path.GetFileName(j.TxtPath) + "   و   " + Path.GetFileName(j.SrtPath);
                statusLabel.ForeColor = Ui.GoodText;
            }
            UpdateUi(true);
        }

        void ShowProgress(double f)
        {
            progressFill.Width = (int)(progressBack.Width * Math.Max(0, Math.Min(1, f)));
        }

        void ShowError(string msg)
        {
            statusLabel.Text = msg;
            statusLabel.ForeColor = Ui.ErrorText;
        }

        // keepStatus: leave a finished / stopped / error message in place
        void UpdateUi() { UpdateUi(false); }
        void UpdateUi(bool keepStatus)
        {
            if (IsDisposed) return;
            bool hasText = textBox.TextLength > 0;
            copyBtn.Enabled = hasText;
            copyBtn.ForeColor = hasText ? Color.White : Color.Gray;
            folderBtn.Enabled = lastTxt != null;
            folderBtn.ForeColor = lastTxt != null ? Color.White : Color.Gray;

            if (Running)
            {
                mainBtn.Text = "■   إيقاف التفريغ";
                mainBtn.BackColor = Ui.Red;
                statusLabel.ForeColor = Color.White;
                statusLabel.Text = "جاري التفريغ: " + Path.GetFileName(job.File) + "\n" + ProgressText();
            }
            else if (!engineReady)
            {
                mainBtn.Text = engineError != null ? "تعذّر تشغيل البرنامج" : "انتظر قليلاً... البرنامج يستعد";
                mainBtn.BackColor = Ui.Orange;
                if (engineError == null)
                {
                    statusLabel.ForeColor = Ui.Hint;
                    statusLabel.Text = pendingFile != null
                        ? "سيبدأ تفريغ " + Path.GetFileName(pendingFile) + " بعد لحظات"
                        : "يتم تجهيز البرنامج، قد يأخذ ذلك بضع ثوانٍ";
                }
            }
            else
            {
                mainBtn.Text = "اختر فيديو لتفريغه";
                mainBtn.BackColor = Ui.Green;
                if (!keepStatus && !hasText)
                {
                    statusLabel.ForeColor = Ui.Hint;
                    statusLabel.Text = "اضغط الزر الأخضر واختر الفيديو، أو اسحب الفيديو إلى هذه النافذة.\nسيُكتب كلامه هنا ويُحفظ بجانب الفيديو.";
                }
            }
        }

        string ProgressText()
        {
            int pct = (int)(progress * 100);
            double elapsed = (DateTime.Now - jobStarted).TotalSeconds;
            if (progress < 0.03 || elapsed < 8) return pct + "%";
            double left = elapsed / progress - elapsed;
            string leftText;
            if (left < 60) leftText = "أقل من دقيقة";
            else
            {
                int min = (int)Math.Ceiling(left / 60);
                if (min == 1) leftText = "دقيقة واحدة";
                else if (min == 2) leftText = "دقيقتان";
                else if (min <= 10) leftText = min + " دقائق";
                else if (min < 60) leftText = min + " دقيقة";
                else leftText = (min / 60) + " ساعة و " + (min % 60) + " دقيقة";
            }
            return pct + "%   —   باقي حوالي " + leftText;
        }

        void CopyText()
        {
            if (textBox.TextLength == 0) return;
            try
            {
                Clipboard.SetDataObject(textBox.Text, true, 10, 50);
                if (!Running)
                {
                    statusLabel.Text = "تم نسخ النص ✓  افتح Word واضغط Ctrl+V";
                    statusLabel.ForeColor = Ui.GoodText;
                }
            }
            catch (Exception ex) { ShowError(ex.Message); }
        }

        void OpenFolder()
        {
            if (lastTxt == null) return;
            try { Process.Start("explorer.exe", "/select,\"" + lastTxt + "\""); } catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (Running && e.CloseReason == CloseReason.UserClosing)
            {
                if (Dialogs.Ask(this, AppTitle, "التفريغ لم ينتهِ بعد. هل تريد الإغلاق؟", "نعم، أغلق", "لا") != 0)
                {
                    e.Cancel = true;
                    return;
                }
            }
            if (job != null) job.Cancelled = true;
            base.OnFormClosing(e);
        }
    }
}
