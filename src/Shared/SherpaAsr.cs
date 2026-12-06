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
    // ------------------------------------------------------------------ FastConformer (sherpa-onnx)
    // NVIDIA's Arabic FastConformer (nvidia/stt_ar_fastconformer_hybrid_large_pcd_v1.0), converted to
    // ONNX, run through sherpa-onnx's C API (sherpa\sherpa-onnx-c-api.dll, v2.0.1). Model files in
    // models\fastconformer-ar: tokens.txt plus encoder/decoder/joiner(.int8).onnx (transducer) and/or
    // model(.int8).onnx (CTC).
    class SherpaAsr
    {
        public const string DllName = "sherpa-onnx-c-api.dll";
        public const int SampleRate = 16000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool SetDllDirectory(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufSize);

        const CallingConvention C = CallingConvention.Cdecl;
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxGetVersionStr();
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxCreateOfflineRecognizer(IntPtr config);
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxCreateOfflineStream(IntPtr recognizer);
        [DllImport(DllName, CallingConvention = C)] static extern void SherpaOnnxDestroyOfflineStream(IntPtr stream);
        [DllImport(DllName, CallingConvention = C)]
        static extern void SherpaOnnxAcceptWaveformOffline(IntPtr stream, int sampleRate, float[] samples, int n);
        [DllImport(DllName, CallingConvention = C)] static extern void SherpaOnnxDecodeOfflineStream(IntPtr recognizer, IntPtr stream);
        [DllImport(DllName, CallingConvention = C)] static extern IntPtr SherpaOnnxGetOfflineStreamResult(IntPtr stream);
        [DllImport(DllName, CallingConvention = C)] static extern void SherpaOnnxDestroyOfflineRecognizerResult(IntPtr result);

        // Byte offsets inside SherpaOnnxOfflineRecognizerConfig (c-api.h of v2.0.1, 64-bit).
        // Every field not set here stays 0 / NULL, which the C API replaces with its defaults.
        const int OffSampleRate = 0, OffFeatureDim = 4;
        const int OffEncoder = 8, OffDecoder = 16, OffJoiner = 24;   // model_config.transducer
        const int OffNemoCtc = 40;                                    // model_config.nemo_ctc.model
        const int OffTokens = 104, OffNumThreads = 112, OffProvider = 120, OffModelType = 128;
        const int ConfigBytes = 4096;                                 // more than sizeof(config)

        IntPtr recognizer = IntPtr.Zero;
        public string Description = "";

        static string Pick(string dir, string name)
        {
            string q = Path.Combine(dir, name + ".int8.onnx");
            if (File.Exists(q)) return q;
            string f = Path.Combine(dir, name + ".onnx");
            return File.Exists(f) ? f : null;
        }

        static bool HasTransducer(string dir)
        {
            return Pick(dir, "encoder") != null && Pick(dir, "decoder") != null && Pick(dir, "joiner") != null;
        }

        public static bool HasModel(string dir)
        {
            return Directory.Exists(dir) && File.Exists(Path.Combine(dir, "tokens.txt"))
                && (HasTransducer(dir) || Pick(dir, "model") != null);
        }

        // Returns null when the recognizer is ready, otherwise what went wrong.
        // Uses the transducer files when present (more accurate), otherwise the CTC model.onnx.
        public string Load(string dllDir, string modelDir, int threads)
        {
            if (IntPtr.Size != 8) return "needs 64-bit Windows";
            SetDllDirectory(dllDir);
            string version = Utf8(SherpaOnnxGetVersionStr());

            bool transducer = HasTransducer(modelDir);
            if (!transducer && Pick(modelDir, "model") == null) return "model files missing in " + modelDir;

            // nemo_transducer tells sherpa-onnx how NeMo's transducer is laid out; "" lets it detect.
            string[] modelTypes = transducer ? new string[] { "nemo_transducer", "" } : new string[] { "" };
            foreach (string modelType in modelTypes)
            {
                List<IntPtr> strings = new List<IntPtr>();
                IntPtr cfg = Marshal.AllocHGlobal(ConfigBytes);
                try
                {
                    for (int i = 0; i < ConfigBytes; i += 4) Marshal.WriteInt32(cfg, i, 0);
                    Marshal.WriteInt32(cfg, OffSampleRate, 16000);
                    Marshal.WriteInt32(cfg, OffFeatureDim, 80);
                    if (transducer)
                    {
                        Marshal.WriteIntPtr(cfg, OffEncoder, Str(strings, Short(Pick(modelDir, "encoder"))));
                        Marshal.WriteIntPtr(cfg, OffDecoder, Str(strings, Short(Pick(modelDir, "decoder"))));
                        Marshal.WriteIntPtr(cfg, OffJoiner, Str(strings, Short(Pick(modelDir, "joiner"))));
                    }
                    else
                    {
                        Marshal.WriteIntPtr(cfg, OffNemoCtc, Str(strings, Short(Pick(modelDir, "model"))));
                    }
                    Marshal.WriteIntPtr(cfg, OffTokens, Str(strings, Short(Path.Combine(modelDir, "tokens.txt"))));
                    Marshal.WriteInt32(cfg, OffNumThreads, Math.Max(1, threads));
                    Marshal.WriteIntPtr(cfg, OffProvider, Str(strings, "cpu"));
                    if (modelType.Length > 0) Marshal.WriteIntPtr(cfg, OffModelType, Str(strings, modelType));

                    recognizer = SherpaOnnxCreateOfflineRecognizer(cfg);
                }
                finally
                {
                    Marshal.FreeHGlobal(cfg);
                    foreach (IntPtr p in strings) Marshal.FreeHGlobal(p);
                }
                Description = "sherpa-onnx " + version + ", FastConformer " + (transducer ? "transducer" : "CTC")
                    + (modelType.Length > 0 ? " (" + modelType + ")" : "") + ", " + threads + " threads";
                if (recognizer != IntPtr.Zero) return null;
            }
            return "sherpa-onnx could not load the model in " + modelDir;
        }

        // 16 kHz mono 16-bit audio -> text
        public string Decode(short[] audio)
        {
            float[] f = new float[audio.Length];
            for (int i = 0; i < f.Length; i++) f[i] = audio[i] / 32768f;
            return Decode(f);
        }

        // 16 kHz mono audio in -1..1 -> text
        public string Decode(float[] f)
        {
            IntPtr stream = SherpaOnnxCreateOfflineStream(recognizer);
            if (stream == IntPtr.Zero) throw new Exception("sherpa-onnx: could not create a stream");
            try
            {
                SherpaOnnxAcceptWaveformOffline(stream, SampleRate, f, f.Length);
                SherpaOnnxDecodeOfflineStream(recognizer, stream);
                IntPtr r = SherpaOnnxGetOfflineStreamResult(stream);
                if (r == IntPtr.Zero) return "";
                try { return Utf8(Marshal.ReadIntPtr(r, 0)).Trim(); }   // result->text is the first field
                finally { SherpaOnnxDestroyOfflineRecognizerResult(r); }
            }
            finally { SherpaOnnxDestroyOfflineStream(stream); }
        }

        internal static IntPtr Str(List<IntPtr> keep, string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            IntPtr p = Marshal.AllocHGlobal(b.Length + 1);
            Marshal.Copy(b, 0, p, b.Length);
            Marshal.WriteByte(p, b.Length, 0);
            keep.Add(p);
            return p;
        }

        internal static string Utf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0) len++;
            byte[] b = new byte[len];
            Marshal.Copy(p, b, 0, len);
            return Encoding.UTF8.GetString(b);
        }

        // onnxruntime may not open paths with Arabic letters on older Windows; use 8.3 short names.
        internal static string Short(string path)
        {
            StringBuilder sb = new StringBuilder(1024);
            int n = GetShortPathName(path, sb, sb.Capacity);
            return n > 0 && n < sb.Capacity ? sb.ToString() : path;
        }
    }
}
