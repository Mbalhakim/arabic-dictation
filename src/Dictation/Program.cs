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
}
