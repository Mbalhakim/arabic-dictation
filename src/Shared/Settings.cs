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

}
