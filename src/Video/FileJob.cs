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
    class TextPiece
    {
        public double Start, End;   // seconds
        public string Text;
    }

    // ------------------------------------------------------------------ one file, start to finish
    // Runs on a worker thread: read audio -> voice detector -> FastConformer -> text + subtitles.
    class FileJob
    {
        public event Action<TextPiece> Piece;
        public event Action<double> Progress;        // 0..1
        public event Action<string> Finished;        // null = done, otherwise the error to show
        public volatile bool Cancelled;

        public readonly string File;
        public string TxtPath, SrtPath;
        public double Duration;
        public string AudioPath = "";                 // how the audio was decoded (for the log)
        readonly string appDir;
        readonly Settings settings;
        readonly WordFixes wordFixes;
        readonly List<TextPiece> pieces = new List<TextPiece>();

        static readonly object engineLock = new object();
        static SherpaAsr asr;                         // loaded once, kept for the next file
        static readonly Regex Tashkeel = new Regex("[ً-ٰٟ]");

        public FileJob(string appDir, Settings settings, string file)
        {
            this.appDir = appDir;
            this.settings = settings;
            File = file;
            wordFixes = new WordFixes(Path.Combine(appDir, "words.txt"));
            OutputPaths(file, out TxtPath, out SrtPath);
        }

        public static string SherpaDir(string appDir) { return Path.Combine(appDir, "sherpa"); }
        public static string ModelDir(string appDir) { return Path.Combine(Path.Combine(appDir, "models"), "fastconformer-ar"); }
        public static string VadPath(string appDir) { return Path.Combine(Path.Combine(appDir, "models"), "silero_vad.onnx"); }

        // "<video> (نص).txt" and "<video>.srt" next to the video (players load a same-named .srt by
        // themselves). If that folder can't be written (DVD, protected folder): Documents\تفريغ الفيديو.
        public static void OutputPaths(string file, out string txt, out string srt)
        {
            string dir = Path.GetDirectoryName(file);
            if (!CanWrite(dir))
            {
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "تفريغ الفيديو");
            }
            string name = Path.GetFileNameWithoutExtension(file);
            txt = Path.Combine(dir, name + " (نص).txt");
            srt = Path.Combine(dir, name + ".srt");
        }

        static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, "~write_test_" + Guid.NewGuid().ToString("N") + ".tmp");
                System.IO.File.WriteAllText(probe, "");
                System.IO.File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        // Loads the speech engine (a few seconds, only the first time). Returns null or the error.
        public static string LoadEngine(string appDir, Settings settings)
        {
            lock (engineLock)
            {
                if (asr != null) return null;
                SherpaAsr s = new SherpaAsr();
                int threads = settings.Threads > 0 ? settings.Threads : Math.Min(4, Environment.ProcessorCount);
                string err;
                try { err = s.Load(SherpaDir(appDir), ModelDir(appDir), threads); }
                catch (Exception ex) { err = ex.Message; }
                if (err == null) asr = s;
                return err;
            }
        }

        public void Run()
        {
            string error = null;
            try { error = Work(); }
            catch (Exception ex) { error = ex.Message; WriteErrorLog(ex.ToString()); }
            Action<string> cb = Finished;
            if (cb != null) cb(error);
        }

        string Work()
        {
            string err = LoadEngine(appDir, settings);
            if (err != null)
            {
                WriteErrorLog("speech engine could not start: " + err);
                return "تعذّر تشغيل محرك التعرف على الكلام: " + err;
            }

            MediaReader reader;
            try { reader = new MediaReader(File); }
            catch (DllNotFoundException)
            {
                return "لا يمكن قراءة الفيديو: نسخة ويندوز هذه ينقصها «Media Feature Pack».\n" +
                       "Windows Media Foundation is missing (Windows N edition).";
            }
            catch (MediaReader.NoAudioException) { return "لا يوجد صوت في هذا الملف."; }
            catch (Exception ex)
            {
                WriteErrorLog("could not open " + File + ": " + ex.Message);
                return "لا يمكن قراءة هذا الملف. جرّب ملف فيديو أو صوت آخر.\n(" + ex.Message + ")";
            }

            using (reader)
            using (Vad vad = new Vad(SherpaDir(appDir), VadPath(appDir), 15f))
            {
                Duration = reader.Duration;
                AudioPath = reader.Description;
                long fed = 0;
                float[] chunk;
                while (!Cancelled && (chunk = reader.Read()) != null)
                {
                    if (chunk.Length == 0) continue;
                    vad.Accept(chunk);
                    fed += chunk.Length;
                    Drain(vad);
                    ReportProgress(fed);
                }
                if (Cancelled) return null;
                vad.Flush();
                Drain(vad);
                if (Duration <= 0) Duration = fed / (double)SherpaAsr.SampleRate;
            }
            if (Cancelled) return null;
            Save();
            return null;
        }

        void ReportProgress(long fed)
        {
            Action<double> p = Progress;
            if (p == null || Duration <= 0) return;
            p(Math.Min(1.0, fed / (double)SherpaAsr.SampleRate / Duration));
        }

        void Drain(Vad vad)
        {
            Vad.Segment seg;
            while (!Cancelled && (seg = vad.Next()) != null)
            {
                if (seg.Samples.Length < SherpaAsr.SampleRate / 5) continue;
                string text;
                lock (engineLock) text = asr.Decode(seg.Samples);
                text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
                if (settings.StripTashkeel) text = Tashkeel.Replace(text, "");
                text = wordFixes.Apply(text);
                bool hasLetters = false;
                foreach (char c in text) if (char.IsLetterOrDigit(c)) { hasLetters = true; break; }
                if (!hasLetters) continue;

                TextPiece p = new TextPiece();
                p.Start = seg.Start / (double)SherpaAsr.SampleRate;
                p.End = p.Start + seg.Samples.Length / (double)SherpaAsr.SampleRate;
                p.Text = text;
                pieces.Add(p);
                Action<TextPiece> cb = Piece;
                if (cb != null) cb(p);
            }
        }

        void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TxtPath));
            StringBuilder sb = new StringBuilder();
            foreach (TextPiece p in pieces) sb.Append(p.Text).Append("\r\n");
            // UTF-8 with BOM so old Notepad and Word open the Arabic correctly
            System.IO.File.WriteAllText(TxtPath, sb.ToString(), new UTF8Encoding(true));
            System.IO.File.WriteAllText(SrtPath, Srt.Build(pieces), new UTF8Encoding(true));
        }

        void WriteErrorLog(string message)
        {
            try
            {
                string dir = Path.Combine(appDir, "temp");
                Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(Path.Combine(dir, "video_last_error.log"),
                    DateTime.Now + "  " + File + "\r\n" + message + "\r\n", Encoding.UTF8);
            }
            catch { }
        }
    }
}
