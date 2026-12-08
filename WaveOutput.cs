using System;
using System.Runtime.InteropServices;

namespace GfdmAudio
{
    sealed class WaveOutput : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct Format
        {
            public ushort Tag, Channels;
            public uint Rate, BytesPerSecond;
            public ushort BlockAlign, Bits, Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public IntPtr Data;
            public uint Length, Recorded;
            public UIntPtr User;
            public uint Flags, Loops;
            public IntPtr Next;
            public UIntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Time
        {
            public uint Type, Value, Padding;
        }

        [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr handle, uint id, ref Format format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, uint length);
        [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint length);
        [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr handle, IntPtr header, uint length);
        [DllImport("winmm.dll")] static extern uint waveOutPause(IntPtr handle);
        [DllImport("winmm.dll")] static extern uint waveOutRestart(IntPtr handle);
        [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr handle);
        [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr handle);
        [DllImport("winmm.dll")] static extern uint waveOutGetPosition(IntPtr handle, ref Time time, uint length);
        [DllImport("winmm.dll")] static extern uint waveOutSetVolume(IntPtr handle, uint volume);

        static readonly uint HeaderSize = (uint)Marshal.SizeOf(typeof(Header));
        static readonly int FlagsOffset = Marshal.OffsetOf(typeof(Header), "Flags").ToInt32();
        IntPtr handle, header;
        GCHandle pin;
        bool prepared;
        int origin;
        public Pcm Audio { get; private set; }
        public bool Paused { get; private set; }
        public bool Active { get { return handle != IntPtr.Zero; } }
        public bool Finished { get { return Active && (Marshal.ReadInt32(header, FlagsOffset) & 1) != 0; } }
        public int Volume { get; private set; }

        public void Load(Pcm audio) { Release(); Audio = audio; origin = 0; }

        public void Start(int frame, bool paused)
        {
            Release();
            origin = Math.Max(0, Math.Min(Audio.Frames, frame));
            if (origin == Audio.Frames)
                return;
            int alignment = Audio.Channels * 2;
            var format = new Format { Tag = 1, Channels = (ushort)Audio.Channels, Rate = (uint)Audio.Rate,
                BytesPerSecond = (uint)(Audio.Rate * alignment), BlockAlign = (ushort)alignment, Bits = 16 };
            try
            {
                Check(waveOutOpen(out handle, UInt32.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0));
                SetVolume(Volume);
                pin = GCHandle.Alloc(Audio.Samples, GCHandleType.Pinned);
                var buffer = new Header { Data = IntPtr.Add(pin.AddrOfPinnedObject(), origin * alignment),
                    Length = (uint)((Audio.Frames - origin) * alignment) };
                header = Marshal.AllocHGlobal((int)HeaderSize);
                Marshal.StructureToPtr(buffer, header, false);
                Check(waveOutPrepareHeader(handle, header, HeaderSize));
                prepared = true;
                if (paused)
                    Pause(true);
                Check(waveOutWrite(handle, header, HeaderSize));
            }
            catch
            {
                Release();
                throw;
            }
        }

        public void Pause(bool pause)
        {
            if (!Active) return;
            Check(pause ? waveOutPause(handle) : waveOutRestart(handle));
            Paused = pause;
        }

        public int Position
        {
            get
            {
                if (!Active) return origin;
                if (Finished) return Audio.Frames;
                var time = new Time { Type = 2 };
                if (waveOutGetPosition(handle, ref time, (uint)Marshal.SizeOf(typeof(Time))) != 0)
                    return origin;
                long frames = time.Type == 2 ? time.Value
                    : time.Type == 4 ? time.Value / (Audio.Channels * 2)
                    : time.Type == 1 ? (long)time.Value * Audio.Rate / 1000 : 0;
                return (int)Math.Min(Audio.Frames, origin + frames);
            }
        }

        public void SetVolume(int percentage)
        {
            Volume = percentage;
            if (Active)
            {
                uint volume = (uint)(percentage * 65535 / 100);
                Check(waveOutSetVolume(handle, volume | (volume << 16)));
            }
        }

        public void Stop() { Release(); origin = 0; }

        void Release()
        {
            if (handle != IntPtr.Zero)
            {
                Check(waveOutReset(handle));
                if (prepared)
                {
                    Check(waveOutUnprepareHeader(handle, header, HeaderSize));
                    prepared = false;
                }
                Check(waveOutClose(handle));
                handle = IntPtr.Zero;
            }
            if (header != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(header);
                header = IntPtr.Zero;
            }
            if (pin.IsAllocated)
                pin.Free();
            Paused = false;
        }

        public void Dispose() { Release(); }

        static void Check(uint error)
        {
            if (error != 0)
                throw new InvalidOperationException(Gitadora.RecolorizationRenderer.Texts.Format("windowsAudioError", error));
        }
    }
}
