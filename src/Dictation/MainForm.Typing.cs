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
    // Turning recognized sentences into text in Word: shown in the window, then typed or pasted into
    // the window that was in front when the sentence was spoken (live mode corrects it as it goes).
    partial class MainForm
    {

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
                liveLabel.ForeColor = Ui.WarnText;
                hasLiveText = true;
                return;
            }
            clipBacklog = "";
            if (settings.TypeMethod == "paste") PasteText(text);
            else KeyOut.Send(0, text);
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
    }
}
