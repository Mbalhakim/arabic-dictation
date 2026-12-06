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
    // ------------------------------------------------------------------ sample-rate conversion
    // Windowed-sinc resampler (streaming), used only when Media Foundation won't give 16 kHz itself.
    class Resampler
    {
        const int Taps = 16;          // zero crossings on each side
        const int TableRes = 256;     // kernel samples per input sample
        readonly double step;         // input samples per output sample
        readonly double halfWidth;    // kernel half-width, in input samples
        readonly float[] table;
        readonly List<float> buf = new List<float>();
        long bufStart;                // absolute index of buf[0]
        long outIndex;

        public Resampler(int inRate, int outRate)
        {
            step = inRate / (double)outRate;
            double fc = 0.5 * Math.Min(1.0, outRate / (double)inRate) * 0.92;   // cutoff, cycles per input sample
            halfWidth = Taps / (2 * fc);
            int n = (int)Math.Ceiling(halfWidth * TableRes) + 2;
            table = new float[n];
            for (int i = 0; i < n; i++)
            {
                double x = i / (double)TableRes;
                if (x >= halfWidth) { table[i] = 0; continue; }
                double sinc = x == 0 ? 1.0 : Math.Sin(2 * Math.PI * fc * x) / (2 * Math.PI * fc * x);
                double w = 0.42 + 0.5 * Math.Cos(Math.PI * x / halfWidth) + 0.08 * Math.Cos(2 * Math.PI * x / halfWidth);  // Blackman
                table[i] = (float)(2 * fc * sinc * w);
            }
        }

        public float[] Process(float[] input, bool last)
        {
            buf.AddRange(input);
            if (last) for (int i = 0; i < (int)halfWidth + 2; i++) buf.Add(0f);
            List<float> output = new List<float>(input.Length + 16);
            long available = bufStart + buf.Count;
            while (true)
            {
                double t = outIndex * step;
                if (t + halfWidth + 1 >= available) break;
                long k0 = (long)Math.Ceiling(t - halfWidth), k1 = (long)Math.Floor(t + halfWidth);
                double sum = 0;
                for (long k = Math.Max(k0, 0); k <= k1; k++)
                {
                    if (k < bufStart) continue;
                    double d = Math.Abs(t - k) * TableRes;
                    int di = (int)d;
                    if (di + 1 >= table.Length) continue;
                    double frac = d - di;
                    sum += buf[(int)(k - bufStart)] * (table[di] + (table[di + 1] - table[di]) * frac);
                }
                output.Add((float)sum);
                outIndex++;
            }
            // forget input that no future output needs
            long keepFrom = (long)Math.Floor(outIndex * step - halfWidth) - 1;
            int drop = (int)Math.Max(0, Math.Min(buf.Count, keepFrom - bufStart));
            if (drop > 0) { buf.RemoveRange(0, drop); bufStart += drop; }
            return output.ToArray();
        }
    }
}
