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
    // ------------------------------------------------------------------ voice detector (sherpa-onnx)
    // Silero VAD (models\silero_vad.onnx) through the same sherpa-onnx DLL. Feed it 16 kHz audio; it hands
    // back the pieces that contain speech, cut at pauses, with their start position.
    class Vad : IDisposable
    {
        const CallingConvention C = CallingConvention.Cdecl;
        const string Dll = SherpaAsr.DllName;
        [DllImport(Dll, CallingConvention = C)] static extern IntPtr SherpaOnnxCreateVoiceActivityDetector(IntPtr config, float bufferSeconds);
        [DllImport(Dll, CallingConvention = C)] static extern void SherpaOnnxDestroyVoiceActivityDetector(IntPtr vad);
        [DllImport(Dll, CallingConvention = C)] static extern void SherpaOnnxVoiceActivityDetectorAcceptWaveform(IntPtr vad, float[] samples, int n);
        [DllImport(Dll, CallingConvention = C)] static extern int SherpaOnnxVoiceActivityDetectorEmpty(IntPtr vad);
        [DllImport(Dll, CallingConvention = C)] static extern void SherpaOnnxVoiceActivityDetectorPop(IntPtr vad);
        [DllImport(Dll, CallingConvention = C)] static extern void SherpaOnnxVoiceActivityDetectorFlush(IntPtr vad);
        [DllImport(Dll, CallingConvention = C)] static extern IntPtr SherpaOnnxVoiceActivityDetectorFront(IntPtr vad);
        [DllImport(Dll, CallingConvention = C)] static extern void SherpaOnnxDestroySpeechSegment(IntPtr seg);

        // SherpaOnnxVadModelConfig (c-api.h of v2.0.1, 64-bit): silero_vad {model, threshold,
        // min_silence_duration, min_speech_duration, window_size, max_speech_duration} = 32 bytes,
        // then sample_rate, num_threads, provider, debug, ten_vad.
        const int ConfigBytes = 256;

        IntPtr vad;
        public const int WindowSize = 512;   // Silero works on 512-sample (32 ms) steps

        public class Segment { public long Start; public float[] Samples; }

        public static bool HasModel(string path) { return File.Exists(path); }

        public Vad(string dllDir, string modelPath, float maxSpeechSeconds)
        {
            SherpaAsr.SetDllDirectory(dllDir);
            List<IntPtr> strings = new List<IntPtr>();
            IntPtr cfg = Marshal.AllocHGlobal(ConfigBytes);
            try
            {
                for (int i = 0; i < ConfigBytes; i += 4) Marshal.WriteInt32(cfg, i, 0);
                Marshal.WriteIntPtr(cfg, 0, SherpaAsr.Str(strings, SherpaAsr.Short(modelPath)));
                WriteFloat(cfg, 8, 0.5f);                 // speech probability threshold
                WriteFloat(cfg, 12, 0.5f);                // a pause of 0.5 s ends a piece
                WriteFloat(cfg, 16, 0.25f);               // ignore sounds shorter than 0.25 s
                Marshal.WriteInt32(cfg, 20, WindowSize);
                WriteFloat(cfg, 24, maxSpeechSeconds);   // long talk without pauses is cut near this length
                Marshal.WriteInt32(cfg, 32, SherpaAsr.SampleRate);
                Marshal.WriteInt32(cfg, 36, 1);
                Marshal.WriteIntPtr(cfg, 40, SherpaAsr.Str(strings, "cpu"));
                vad = SherpaOnnxCreateVoiceActivityDetector(cfg, 120f);
            }
            finally
            {
                Marshal.FreeHGlobal(cfg);
                foreach (IntPtr p in strings) Marshal.FreeHGlobal(p);
            }
            if (vad == IntPtr.Zero) throw new Exception("sherpa-onnx could not load the voice detector " + modelPath);
        }

        static void WriteFloat(IntPtr p, int offset, float v)
        {
            Marshal.WriteInt32(p, offset, BitConverter.ToInt32(BitConverter.GetBytes(v), 0));
        }

        public void Accept(float[] samples) { SherpaOnnxVoiceActivityDetectorAcceptWaveform(vad, samples, samples.Length); }
        public void Flush() { SherpaOnnxVoiceActivityDetectorFlush(vad); }

        // The next finished speech piece, or null.
        public Segment Next()
        {
            if (SherpaOnnxVoiceActivityDetectorEmpty(vad) != 0) return null;
            IntPtr p = SherpaOnnxVoiceActivityDetectorFront(vad);
            Segment s = new Segment();
            try
            {
                // SherpaOnnxSpeechSegment: int64 start, float* samples, int32 n
                s.Start = Marshal.ReadInt64(p, 0);
                int n = Marshal.ReadInt32(p, 16);
                s.Samples = new float[Math.Max(0, n)];
                if (n > 0) Marshal.Copy(Marshal.ReadIntPtr(p, 8), s.Samples, 0, n);
            }
            finally
            {
                SherpaOnnxDestroySpeechSegment(p);
                SherpaOnnxVoiceActivityDetectorPop(vad);
            }
            return s;
        }

        public void Dispose()
        {
            if (vad != IntPtr.Zero) { SherpaOnnxDestroyVoiceActivityDetector(vad); vad = IntPtr.Zero; }
        }
    }
}
