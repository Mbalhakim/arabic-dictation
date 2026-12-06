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
    // ------------------------------------------------------------------ subtitles (.srt)
    static class Srt
    {
        const int MaxWords = 12;   // longer pieces are split into several subtitles

        public static string Build(List<TextPiece> pieces)
        {
            StringBuilder sb = new StringBuilder();
            int n = 0;
            foreach (TextPiece p in pieces)
            {
                string[] words = p.Text.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int parts = Math.Max(1, (words.Length + MaxWords - 1) / MaxWords);
                int per = (words.Length + parts - 1) / parts;
                // share the piece's time between the parts by their length in letters
                int totalChars = p.Text.Length;
                double t = p.Start;
                for (int i = 0; i < words.Length; i += per)
                {
                    string line = string.Join(" ", words, i, Math.Min(per, words.Length - i));
                    double end = i + per >= words.Length ? p.End
                        : t + (p.End - p.Start) * (line.Length + 1) / Math.Max(1, totalChars);
                    n++;
                    sb.Append(n).Append("\r\n");
                    sb.Append(Time(t)).Append(" --> ").Append(Time(end)).Append("\r\n");
                    sb.Append(line).Append("\r\n\r\n");
                    t = end;
                }
            }
            return sb.ToString();
        }

        public static string Time(double seconds)
        {
            long ms = (long)Math.Round(Math.Max(0, seconds) * 1000);
            return string.Format("{0:00}:{1:00}:{2:00},{3:000}", ms / 3600000, ms / 60000 % 60, ms / 1000 % 60, ms % 1000);
        }
    }
}
