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
}
