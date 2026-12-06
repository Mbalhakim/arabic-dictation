// Video Transcriber (تفريغ الفيديو) - offline Arabic speech-to-text for video and audio files.
// Choose (or drag in) an MP4, MP3, M4A, WAV, WMA... file; its speech is written out as text and saved
// next to the file as "<name> (نص).txt" and as subtitles "<name>.srt".
//  - Audio is read with Windows' own Media Foundation (MediaReader): no ffmpeg needed.
//  - Silero VAD (class Vad, models\silero_vad.onnx) cuts the audio into speech pieces at pauses.
//  - Each piece goes through the same Arabic FastConformer as the dictation app (class SherpaAsr).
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

[assembly: System.Reflection.AssemblyTitle("Video Transcriber")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace ArabicDictation
{
    static class VideoProgram
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Command-line test mode: VideoTranscriber.exe /cli <file> -> writes the .txt/.srt, no window.
            if (args.Length == 2 && args[0] == "/cli")
            {
                Environment.Exit(CliRun(args[1]));
                return;
            }
            bool created;
            using (Mutex m = new Mutex(true, "ArabicVideoTranscriber_SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("البرنامج يعمل بالفعل.\nVideo Transcriber is already running.", VideoForm.AppTitle);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new VideoForm(args.Length > 0 ? args[0] : null));
            }
        }

        static int CliRun(string file)
        {
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            Settings settings = Settings.Load(Path.Combine(appDir, "settings.txt"));
            FileJob job = new FileJob(appDir, settings, file);
            Stopwatch sw = Stopwatch.StartNew();
            job.Piece += delegate(TextPiece p) { Console.WriteLine(Srt.Time(p.Start) + "  " + p.Text); };
            int result = 0;
            job.Finished += delegate(string error)
            {
                if (error != null) { Console.WriteLine("ERROR: " + error); result = 1; }
                else Console.WriteLine("saved " + job.TxtPath + " / " + job.SrtPath);
            };
            job.Run();
            Console.WriteLine("audio " + job.Duration.ToString("0.0") + " s, decode path: " + job.AudioPath
                + ", took " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s");
            return result;
        }
    }
}
