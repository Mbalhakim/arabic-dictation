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
    // ------------------------------------------------------------------ audio from video files
    // Windows Media Foundation (built into Windows 10 / 11; missing only in "N" editions without the
    // Media Feature Pack) decodes the audio track of MP4, M4A, MP3, WAV, WMA, ... Read() returns 16 kHz
    // mono float chunks. Media Foundation is asked to convert to 16 kHz mono itself; if it won't, it
    // gives its own format and the audio is mixed down and resampled here.
    class MediaReader : IDisposable
    {
        public class NoAudioException : Exception { }

        [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfreadwrite.dll", ExactSpelling = true)]
        static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr attributes, out IMFSourceReader reader);

        const int MF_VERSION = 0x00020070;
        const int MFSTARTUP_LITE = 1;
        const uint FIRST_AUDIO_STREAM = 0xFFFFFFFD;
        const uint ALL_STREAMS = 0xFFFFFFFE;
        const uint MEDIASOURCE = 0xFFFFFFFF;
        const uint FLAG_ERROR = 0x1, FLAG_END = 0x2, FLAG_TYPE_CHANGED = 0x20;

        static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        static readonly Guid MF_MT_AUDIO_BLOCK_ALIGNMENT = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");
        static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        static readonly Guid MF_PD_DURATION = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
        static readonly Guid MFMediaType_Audio = new Guid("73647561-0000-0010-8000-00aa00389b71");
        static readonly Guid MFAudioFormat_Float = new Guid("00000003-0000-0010-8000-00aa00389b71");

        static bool started;
        IMFSourceReader reader;
        int channels = 1, rate = SherpaAsr.SampleRate;
        Resampler resampler;
        bool ended;
        public double Duration;       // seconds, 0 if unknown
        public string Description = "";

        public MediaReader(string path)
        {
            if (!started)
            {
                Check(MFStartup(MF_VERSION, MFSTARTUP_LITE), "MFStartup");
                started = true;
            }
            Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out reader), "open");
            Check(reader.SetStreamSelection(ALL_STREAMS, 0), "select");
            if (reader.SetStreamSelection(FIRST_AUDIO_STREAM, 1) < 0) throw new NoAudioException();

            // Ask for 16 kHz mono float; fall back to float at the file's own rate and channels.
            bool converted = SetType(true);
#if TEST_OWN_RESAMPLER
            converted = false;   // test build: always use the Resampler below
#endif
            if (!converted) Check(SetType(false) ? 0 : unchecked((int)0x80004005), "audio format");
            ReadFormat();
            Description = rate == SherpaAsr.SampleRate && channels == 1
                ? "Media Foundation 16 kHz mono" : "Media Foundation " + rate + " Hz x" + channels + " + own resampler";
            if (rate != SherpaAsr.SampleRate) resampler = new Resampler(rate, SherpaAsr.SampleRate);

            IntPtr pv = Marshal.AllocHGlobal(32);
            try
            {
                for (int i = 0; i < 32; i += 4) Marshal.WriteInt32(pv, i, 0);
                Guid key = MF_PD_DURATION;
                if (reader.GetPresentationAttribute(MEDIASOURCE, ref key, pv) >= 0 && Marshal.ReadInt16(pv) == 21 /*VT_UI8*/)
                    Duration = Marshal.ReadInt64(pv, 8) / 1e7;   // 100-ns units
            }
            finally { Marshal.FreeHGlobal(pv); }
        }

        bool SetType(bool want16kMono)
        {
            IMFMediaType t;
            if (MFCreateMediaType(out t) < 0) return false;
            try
            {
                Guid k = MF_MT_MAJOR_TYPE, v = MFMediaType_Audio;
                t.SetGUID(ref k, ref v);
                k = MF_MT_SUBTYPE; v = MFAudioFormat_Float;
                t.SetGUID(ref k, ref v);
                if (want16kMono)
                {
                    SetInt(t, MF_MT_AUDIO_NUM_CHANNELS, 1);
                    SetInt(t, MF_MT_AUDIO_SAMPLES_PER_SECOND, SherpaAsr.SampleRate);
                    SetInt(t, MF_MT_AUDIO_BITS_PER_SAMPLE, 32);
                    SetInt(t, MF_MT_AUDIO_BLOCK_ALIGNMENT, 4);
                    SetInt(t, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, SherpaAsr.SampleRate * 4);
                }
                return reader.SetCurrentMediaType(FIRST_AUDIO_STREAM, IntPtr.Zero, t) >= 0;
            }
            finally { Marshal.ReleaseComObject(t); }
        }

        static void SetInt(IMFMediaType t, Guid key, int value) { t.SetUINT32(ref key, value); }

        void ReadFormat()
        {
            IMFMediaType t;
            Check(reader.GetCurrentMediaType(FIRST_AUDIO_STREAM, out t), "format");
            try
            {
                Guid k = MF_MT_AUDIO_NUM_CHANNELS;
                int v;
                if (t.GetUINT32(ref k, out v) >= 0 && v > 0) channels = v;
                k = MF_MT_AUDIO_SAMPLES_PER_SECOND;
                if (t.GetUINT32(ref k, out v) >= 0 && v > 0) rate = v;
            }
            finally { Marshal.ReleaseComObject(t); }
        }

        // Next chunk of 16 kHz mono audio (may be empty), or null at the end.
        public float[] Read()
        {
            if (ended) return null;
            uint actual, flags;
            long ts;
            IMFSample sample;
            Check(reader.ReadSample(FIRST_AUDIO_STREAM, 0, out actual, out flags, out ts, out sample), "read");
            float[] mono = new float[0];
            if (sample != null)
            {
                try { mono = ToMono(sample); }
                finally { Marshal.ReleaseComObject(sample); }
            }
            if ((flags & FLAG_TYPE_CHANGED) != 0) ReadFormat();
            if ((flags & (FLAG_END | FLAG_ERROR)) != 0)
            {
                ended = true;
                if (resampler != null)
                {
                    float[] tail = resampler.Process(mono, true);
                    return tail;
                }
                return mono.Length > 0 ? mono : null;
            }
            return resampler != null ? resampler.Process(mono, false) : mono;
        }

        float[] ToMono(IMFSample sample)
        {
            IMFMediaBuffer buf;
            Check(sample.ConvertToContiguousBuffer(out buf), "buffer");
            try
            {
                IntPtr data;
                int max, len;
                Check(buf.Lock(out data, out max, out len), "lock");
                try
                {
                    int n = len / 4;
                    float[] all = new float[n];
                    Marshal.Copy(data, all, 0, n);
                    if (channels == 1) return all;
                    int frames = n / channels;
                    float[] mono = new float[frames];
                    for (int i = 0; i < frames; i++)
                    {
                        float s = 0;
                        for (int c = 0; c < channels; c++) s += all[i * channels + c];
                        mono[i] = s / channels;
                    }
                    return mono;
                }
                finally { buf.Unlock(); }
            }
            finally { Marshal.ReleaseComObject(buf); }
        }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new Exception("Media Foundation " + what + " 0x" + hr.ToString("X8"));
        }

        public void Dispose()
        {
            if (reader != null) { Marshal.ReleaseComObject(reader); reader = null; }
        }

        // ---- COM interfaces (only the methods used are typed; the others keep their vtable slots)
        [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSourceReader
        {
            [PreserveSig] int GetStreamSelection(uint stream, out int selected);
            [PreserveSig] int SetStreamSelection(uint stream, int selected);
            [PreserveSig] int GetNativeMediaType(uint stream, uint index, out IMFMediaType type);
            [PreserveSig] int GetCurrentMediaType(uint stream, out IMFMediaType type);
            [PreserveSig] int SetCurrentMediaType(uint stream, IntPtr reserved, IMFMediaType type);
            [PreserveSig] int SetCurrentPosition(ref Guid format, IntPtr position);
            [PreserveSig] int ReadSample(uint stream, uint control, out uint actualStream, out uint flags, out long timestamp, out IMFSample sample);
            [PreserveSig] int Flush(uint stream);
            [PreserveSig] int GetServiceForStream(uint stream, ref Guid service, ref Guid riid, out IntPtr obj);
            [PreserveSig] int GetPresentationAttribute(uint stream, ref Guid attribute, IntPtr value);
        }

        [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaType
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare();
            [PreserveSig] int GetUINT32(ref Guid key, out int value);
            void GetUINT64(); void GetDouble(); void GetGUID(); void GetStringLength(); void GetString();
            void GetAllocatedString(); void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown();
            void SetItem(); void DeleteItem(); void DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid key, int value);
            void SetUINT64(); void SetDouble();
            [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
            void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore();
            void GetCount(); void GetItemByIndex(); void CopyAllItems();
            // IMFMediaType's own methods follow; not used
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSample
        {
            // IMFAttributes (30 methods)
            void A00(); void A01(); void A02(); void A03(); void A04(); void A05(); void A06(); void A07(); void A08(); void A09();
            void A10(); void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19();
            void A20(); void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29();
            // IMFSample
            void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime(); void SetSampleTime();
            void GetSampleDuration(); void SetSampleDuration(); void GetBufferCount(); void GetBufferByIndex();
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        }

        [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr data, out int maxLength, out int currentLength);
            [PreserveSig] int Unlock();
        }
    }
}
