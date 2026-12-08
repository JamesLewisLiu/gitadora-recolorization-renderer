using System;
using System.Runtime.InteropServices;
using System.Threading;
using GfdmAudio;

namespace Gitadora.RecolorizationRenderer
{
    static class WindowsMp4
    {
        const string MajorType = "48eba18e-f8c9-4687-bf11-0a74c9f96a8f";
        const string Subtype = "f7e34c9a-42e8-4714-b74b-cb29d72c35e5";

        public static void Write(string path, int frames, int width, int height, Pcm audio, ExportFrames render,
            CancellationToken cancellation, Action<int, int> progress)
        {
            try
            {
                Marshal.ThrowExceptionForHR(MFStartup(0x00020070, 0));
                try
                {
                    uint video, sound;
                    IMFSinkWriter sink = Open(path, width, height, audio, out video, out sound);
                    try
                    {
                        int stride = width * 4;
                        var pixels = new byte[checked(stride * height)];
                        var nv12 = new byte[checked(width * height * 3 / 2)];
                        int audioCount = audio.Rate / AepScene.Fps * audio.Channels;
                        for (int frame = 0; frame < frames; frame++)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            long start = frame * 10000000L / AepScene.Fps;
                            long duration = (frame + 1) * 10000000L / AepScene.Fps - start;
                            render.Get(frame).CopyPixels(pixels, stride, 0);
                            ConvertToNv12(pixels, nv12, width, height);
                            WriteSample(sink, video, start, duration, nv12.Length, p => Marshal.Copy(nv12, 0, p, nv12.Length));
                            int sampleOffset = frame * audioCount;
                            WriteSample(sink, sound, start, duration, audioCount * 2, p => Marshal.Copy(audio.Samples, sampleOffset, p, audioCount));
                            if (frame % 6 == 0 || frame + 1 == frames) progress(frame + 1, frames);
                        }
                        cancellation.ThrowIfCancellationRequested();
                        sink.Complete();
                    }
                    finally { Release(sink); }
                }
                finally { MFShutdown(); }
            }
            catch (DllNotFoundException error)
            {
                throw new InvalidOperationException(Texts.Get("Windows media components are unavailable. Select AVI or configure FFmpeg."), error);
            }
            catch (COMException error)
            {
                throw new InvalidOperationException(Texts.Format("Windows could not encode {0} × {1} at 60 fps ({2:X8}). Try another resolution, AVI, or FFmpeg.",
                    width, height, error.ErrorCode), error);
            }
        }

        static IMFSinkWriter Open(string path, int width, int height, Pcm audio, out uint video, out uint sound)
        {
            IMFSinkWriter sink;
            Marshal.ThrowExceptionForHR(MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out sink));
            try
            {
                video = AddStream(sink, type => SetVideo(type, width, height, true), type => SetVideo(type, width, height, false));
                sound = AddStream(sink, type => SetAudio(type, audio, true), type => SetAudio(type, audio, false));
                sink.BeginWriting();
                return sink;
            }
            catch { Release(sink); throw; }
        }

        static uint AddStream(IMFSinkWriter sink, Action<IMFAttributes> output, Action<IMFAttributes> input)
        {
            IMFMediaType encoded, source;
            Marshal.ThrowExceptionForHR(MFCreateMediaType(out encoded));
            try
            {
                output((IMFAttributes)encoded);
                uint stream;
                sink.AddStream(encoded, out stream);
                Marshal.ThrowExceptionForHR(MFCreateMediaType(out source));
                try { input((IMFAttributes)source); sink.SetInputMediaType(stream, source, IntPtr.Zero); }
                finally { Release(source); }
                return stream;
            }
            finally { Release(encoded); }
        }

        static void SetVideo(IMFAttributes type, int width, int height, bool encoded)
        {
            Set(type, MajorType, "73646976");
            Set(type, Subtype, encoded ? "34363248" : "3231564e"); // H264 / NV12
            Set(type, "e2724bb8-e676-4806-b4b2-a8d6efb44ccd", 2u); // Progressive
            Pair(type, "1652c33d-d6b2-4012-b834-72030849a37d", (uint)width, (uint)height);
            Pair(type, "c459a2e8-3d2c-4e44-b132-fee5156c7bb0", AepScene.Fps, 1);
            Pair(type, "c6376a1e-8d0a-4027-be45-6d9a0ad39bb6", 1, 1);
            Set(type, "3e23d450-2c75-4d25-a00e-b91670d12327", 1u); // BT.709 matrix
            Set(type, "dbfbe4d7-0740-4ee0-8192-850ab0e21935", 2u); // BT.709 primaries
            Set(type, "5fb0fce9-be5c-4935-a811-ec838f8eed93", 5u); // BT.709 transfer
            Set(type, "c21b8ee5-b956-4071-8daf-325edf5cab11", 2u); // Studio range
            if (encoded)
            {
                uint rate = (uint)Math.Max(1500000, Math.Min(80000000, (long)width * height * 7));
                Set(type, "20332624-fb0d-4d9e-bd0d-cbf6786c102e", rate);
                Set(type, "ad76a80b-2d5c-4e0b-b375-64e520137036", 100u); // H.264 High
            }
            else Set(type, "644b4e48-1e02-4516-b0eb-c01ca9d49ac6", (uint)width);
        }

        // The Windows H.264 encoder accepts NV12 directly. Convert here to avoid driver-dependent RGB transforms.
        static void ConvertToNv12(byte[] input, byte[] output, int width, int height)
        {
            int stride = width * 4;
            int chroma = width * height;
            for (int y = 0; y < height; y += 2)
            {
                int top = y * width;
                int bottom = top + width;
                for (int x = 0; x < width; x += 2)
                {
                    int p = (top + x) * 4;
                    int q = p + stride;
                    int b0 = input[p], g0 = input[p + 1], r0 = input[p + 2];
                    int b1 = input[p + 4], g1 = input[p + 5], r1 = input[p + 6];
                    int b2 = input[q], g2 = input[q + 1], r2 = input[q + 2];
                    int b3 = input[q + 4], g3 = input[q + 5], r3 = input[q + 6];
                    output[top + x] = Luma(r0, g0, b0);
                    output[top + x + 1] = Luma(r1, g1, b1);
                    output[bottom + x] = Luma(r2, g2, b2);
                    output[bottom + x + 1] = Luma(r3, g3, b3);
                    int r = r0 + r1 + r2 + r3, g = g0 + g1 + g2 + g3, b = b0 + b1 + b2 + b3;
                    output[chroma++] = (byte)(128 + ((-26 * r - 86 * g + 112 * b + 512) >> 10));
                    output[chroma++] = (byte)(128 + ((112 * r - 102 * g - 10 * b + 512) >> 10));
                }
            }
        }

        static byte Luma(int r, int g, int b) { return (byte)(16 + ((47 * r + 157 * g + 15 * b + 128) >> 8)); }

        static void SetAudio(IMFAttributes type, Pcm audio, bool encoded)
        {
            Set(type, MajorType, "73647561");
            Set(type, Subtype, encoded ? "00001610" : "00000001"); // AAC / PCM
            Set(type, "37e48bf5-645e-4c5b-89de-ada9e29b696a", (uint)audio.Channels);
            Set(type, "5faeeae7-0290-4c31-9e8a-c534f68d9dba", (uint)audio.Rate);
            Set(type, "f2deb57f-40fa-4764-aa33-ed4f2d1ff669", 16u);
            Set(type, "1aab75c8-cfef-451c-ab95-ac034b8e1731", encoded ? 24000u : (uint)(audio.Rate * audio.Channels * 2));
            if (!encoded) Set(type, "322de230-9eeb-43bd-ab7a-ff412251541d", (uint)(audio.Channels * 2));
        }

        static void WriteSample(IMFSinkWriter sink, uint stream, long time, long duration, int size, Action<IntPtr> fill)
        {
            IMFMediaBuffer buffer;
            Marshal.ThrowExceptionForHR(MFCreateMemoryBuffer(size, out buffer));
            try
            {
                IntPtr bytes;
                buffer.Lock(out bytes, IntPtr.Zero, IntPtr.Zero);
                try { fill(bytes); }
                finally { buffer.Unlock(); }
                buffer.SetCurrentLength(size);
                IMFSample sample;
                Marshal.ThrowExceptionForHR(MFCreateSample(out sample));
                try
                {
                    sample.AddBuffer(buffer);
                    sample.SetSampleTime(time);
                    sample.SetSampleDuration(duration);
                    sink.WriteSample(stream, sample);
                }
                finally { Release(sample); }
            }
            finally { Release(buffer); }
        }

        static void Set(IMFAttributes type, string key, uint value) { var id = new Guid(key); type.SetUINT32(ref id, value); }
        static void Set(IMFAttributes type, string key, string fourcc)
        {
            var id = new Guid(key); var value = new Guid(fourcc + "-0000-0010-8000-00aa00389b71");
            type.SetGUID(ref id, ref value);
        }
        static void Pair(IMFAttributes type, string key, uint upper, uint lower)
        {
            var id = new Guid(key); type.SetUINT64(ref id, ((ulong)upper << 32) | lower);
        }
        static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }

        [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFShutdown();
        [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);
        [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFCreateSample(out IMFSample sample);
        [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int MFCreateSinkWriterFromURL(string path, IntPtr stream, IntPtr attributes, out IMFSinkWriter writer);

        // Unused slots keep these partial declarations aligned with the SDK vtables.
        [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFAttributes
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64();
            void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize();
            void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
            void SetUINT32(ref Guid key, uint value);
            void SetUINT64(ref Guid key, ulong value);
            void SetDouble();
            void SetGUID(ref Guid key, ref Guid value);
        }

        [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaType { }

        [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaBuffer
        {
            void Lock(out IntPtr bytes, IntPtr maximumLength, IntPtr currentLength);
            void Unlock();
            void GetCurrentLength();
            void SetCurrentLength(int length);
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSample
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64();
            void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize();
            void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
            void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID(); void SetString(); void SetBlob(); void SetUnknown();
            void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex(); void CopyAllItems();
            void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
            void SetSampleTime(long time);
            void GetSampleDuration();
            void SetSampleDuration(long duration);
            void GetBufferCount(); void GetBufferByIndex(); void ConvertToContiguousBuffer();
            void AddBuffer(IMFMediaBuffer buffer);
        }

        [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSinkWriter
        {
            void AddStream(IMFMediaType type, out uint index);
            void SetInputMediaType(uint index, IMFMediaType type, IntPtr parameters);
            void BeginWriting();
            void WriteSample(uint index, IMFSample sample);
            void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
            void Complete();
        }
    }
}
