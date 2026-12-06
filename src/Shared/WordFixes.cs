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

}
