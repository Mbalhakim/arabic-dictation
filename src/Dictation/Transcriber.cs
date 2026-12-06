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
