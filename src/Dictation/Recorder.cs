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
    // ------------------------------------------------------------------ microphone (winmm, no dependencies)
    class Recorder : IDisposable
    {
        public const int SampleRate = 16000;
        const int BufferMs = 100;
        const int BufferBytes = SampleRate * 2 * BufferMs / 1000;
        const int NumBuffers = 10;
        const int CALLBACK_EVENT = 0x00050000;
        public const uint WAVE_MAPPER = 0xFFFFFFFF;
        const int WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag, nChannels;
            public uint nSamplesPerSec, nAvgBytesPerSec;
            public ushort nBlockAlign, wBitsPerSample, cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength, dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags, dwLoops;
            public IntPtr lpNext, reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WAVEINCAPS
        {
            public ushort wMid, wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint dwFormats;
            public ushort wChannels, wReserved1;
        }

        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW", CharSet = CharSet.Unicode)]
        static extern int waveInGetDevCaps(UIntPtr id, ref WAVEINCAPS caps, int size);
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

        public static string[] ListDevices()
        {
            List<string> names = new List<string>();
            int n = waveInGetNumDevs();
            for (int i = 0; i < n; i++)
            {
                WAVEINCAPS c = new WAVEINCAPS();
                if (waveInGetDevCaps(new UIntPtr((uint)i), ref c, Marshal.SizeOf(typeof(WAVEINCAPS))) == 0)
                    names.Add(c.szPname ?? ("Mic " + i));
                else
                    names.Add("Mic " + i);
            }
            return names.ToArray();
        }

        // Device id for a saved mic name; falls back to the Windows default if it is unplugged.
        public static uint FindDevice(string name)
        {
            if (string.IsNullOrEmpty(name)) return WAVE_MAPPER;
            string[] names = ListDevices();
            for (int i = 0; i < names.Length; i++)
                if (names[i] == name) return (uint)i;
            return WAVE_MAPPER;
        }

        public event Action<short[]> ChunkReady;

        readonly uint deviceId;
        IntPtr hWaveIn;
        IntPtr[] headers = new IntPtr[NumBuffers];
        readonly int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        readonly int flagsOffset = Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags").ToInt32();
        readonly AutoResetEvent evt = new AutoResetEvent(false);
        Thread thread;
        volatile bool running;

        public Recorder(uint deviceId) { this.deviceId = deviceId; }

        public void Start()
        {
            WAVEFORMATEX f = new WAVEFORMATEX();
            f.wFormatTag = 1; f.nChannels = 1; f.nSamplesPerSec = SampleRate; f.wBitsPerSample = 16;
            f.nBlockAlign = 2; f.nAvgBytesPerSec = SampleRate * 2; f.cbSize = 0;
            int r = waveInOpen(out hWaveIn, deviceId, ref f, evt.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
            if (r != 0)
            {
                hWaveIn = IntPtr.Zero;
                throw new Exception("تعذر فتح الميكروفون (" + r + ")\nCould not open the microphone.");
            }

            for (int i = 0; i < NumBuffers; i++)
            {
                WAVEHDR h = new WAVEHDR();
                h.lpData = Marshal.AllocHGlobal(BufferBytes);
                h.dwBufferLength = BufferBytes;
                headers[i] = Marshal.AllocHGlobal(hdrSize);
                Marshal.StructureToPtr(h, headers[i], false);
                waveInPrepareHeader(hWaveIn, headers[i], hdrSize);
                waveInAddBuffer(hWaveIn, headers[i], hdrSize);
            }
            running = true;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Start();
            waveInStart(hWaveIn);
        }

        void Loop()
        {
            int next = 0;
            while (running)
            {
                evt.WaitOne(200, false);
                while (running)
                {
                    int flags = Marshal.ReadInt32(headers[next], flagsOffset);
                    if ((flags & WHDR_DONE) == 0) break;
                    WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(headers[next], typeof(WAVEHDR));
                    int n = (int)h.dwBytesRecorded / 2;
                    if (n > 0)
                    {
                        short[] s = new short[n];
                        Marshal.Copy(h.lpData, s, 0, n);
                        Action<short[]> cb = ChunkReady;
                        if (cb != null) { try { cb(s); } catch { } }
                    }
                    Marshal.WriteInt32(headers[next], flagsOffset, flags & ~WHDR_DONE);
                    waveInAddBuffer(hWaveIn, headers[next], hdrSize);
                    next = (next + 1) % NumBuffers;
                }
            }
        }

        public void Dispose()
        {
            if (hWaveIn == IntPtr.Zero) return;
            running = false;
            evt.Set();
            if (thread != null) thread.Join(1000);
            waveInReset(hWaveIn);
            for (int i = 0; i < NumBuffers; i++)
            {
                if (headers[i] == IntPtr.Zero) continue;
                waveInUnprepareHeader(hWaveIn, headers[i], hdrSize);
                WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(headers[i], typeof(WAVEHDR));
                Marshal.FreeHGlobal(h.lpData);
                Marshal.FreeHGlobal(headers[i]);
                headers[i] = IntPtr.Zero;
            }
            waveInClose(hWaveIn);
            hWaveIn = IntPtr.Zero;
        }
    }
}
