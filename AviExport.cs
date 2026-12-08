using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using GfdmAudio;

namespace Gitadora.RecolorizationRenderer
{
    static class AviExport
    {
        public static void Write(string path, int frames, int width, int height, Pcm audio, ExportFrames render,
            CancellationToken cancellation, Action<int, int> progress)
        {
            int samplesPerFrame = audio.Rate / AepScene.Fps;
            var pcm = new byte[samplesPerFrame * audio.Channels * 2];
            using (var writer = new BinaryWriter(File.Create(path)))
            using (var jpeg = new MemoryStream())
            {
                var avi = new Mux(writer, frames, width, height, audio);
                for (int frame = 0; frame < frames; frame++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    jpeg.SetLength(0);
                    var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                    encoder.Frames.Add(BitmapFrame.Create(render.Get(frame)));
                    encoder.Save(jpeg);
                    Buffer.BlockCopy(audio.Samples, frame * pcm.Length, pcm, 0, pcm.Length);
                    avi.WriteFrame(jpeg.GetBuffer(), checked((int)jpeg.Length), pcm);
                    if (frame % 6 == 0 || frame + 1 == frames) progress(frame + 1, frames);
                }
                cancellation.ThrowIfCancellationRequested();
                avi.Finish();
            }
        }

        sealed class Mux
        {
            const long SegmentLimit = 128L * 1024 * 1024;
            readonly BinaryWriter writer;
            readonly int samplesPerFrame;
            readonly long videoSuper, audioSuper, firstFrames;
            readonly List<Chunk> video = new List<Chunk>(), audio = new List<Chunk>();
            int segment;
            long riff, movi;

            struct Chunk
            {
                public readonly long Start;
                public readonly int Length;
                public Chunk(long start, int length) { Start = start; Length = length; }
            }

            public Mux(BinaryWriter writer, int frames, int width, int height, Pcm pcm)
            {
                this.writer = writer;
                samplesPerFrame = pcm.Rate / AepScene.Fps;
                int block = pcm.Channels * 2;
                riff = Begin("RIFF", "AVI ");
                long hdrl = Begin("LIST", "hdrl");
                long avih = Begin("avih");
                writer.Write(1000000 / AepScene.Fps); writer.Write(0); writer.Write(0); writer.Write(0x110);
                firstFrames = Position;
                writer.Write(frames); writer.Write(0); writer.Write(2); writer.Write(0); writer.Write(width); writer.Write(height);
                writer.Write(new byte[16]); End(avih);

                long stream = Begin("LIST", "strl");
                StreamHeader("vids", "MJPG", 1, AepScene.Fps, frames, 0, width, height);
                long format = Begin("strf");
                writer.Write(40); writer.Write(width); writer.Write(height); writer.Write((short)1); writer.Write((short)24);
                Code("MJPG"); writer.Write(width * height * 3); writer.Write(new byte[16]); End(format);
                videoSuper = SuperIndex("00dc", frames); End(stream);

                stream = Begin("LIST", "strl");
                StreamHeader("auds", "\0\0\0\0", block, pcm.Rate * block, pcm.Frames, block, 0, 0);
                format = Begin("strf");
                writer.Write((short)1); writer.Write((short)pcm.Channels); writer.Write(pcm.Rate);
                writer.Write(pcm.Rate * block); writer.Write((short)block); writer.Write((short)16); End(format);
                audioSuper = SuperIndex("01wb", frames); End(stream);

                long odml = Begin("LIST", "odml");
                long dmlh = Begin("dmlh"); writer.Write(frames); writer.Write(new byte[244]); End(dmlh); End(odml);
                End(hdrl);
                movi = Begin("LIST", "movi");
            }

            public void WriteFrame(byte[] jpeg, int length, byte[] pcm)
            {
                if (video.Count > 0 && Position - riff + length + pcm.Length > SegmentLimit)
                {
                    EndSegment();
                    riff = Begin("RIFF", "AVIX");
                    movi = Begin("LIST", "movi");
                }
                video.Add(WriteChunk("00dc", jpeg, length));
                audio.Add(WriteChunk("01wb", pcm, pcm.Length));
            }

            public void Finish()
            {
                EndSegment();
                At(videoSuper, () => writer.Write(segment));
                At(audioSuper, () => writer.Write(segment));
            }

            void EndSegment()
            {
                End(movi);
                StandardIndex("ix00", "00dc", video, videoSuper, 1);
                StandardIndex("ix01", "01wb", audio, audioSuper, samplesPerFrame);
                if (segment == 0)
                {
                    At(firstFrames, () => writer.Write(video.Count));
                    long idx = Begin("idx1");
                    for (int i = 0; i < video.Count; i++)
                    {
                        LegacyIndex("00dc", video[i]);
                        LegacyIndex("01wb", audio[i]);
                    }
                    End(idx);
                }
                End(riff);
                segment++;
                video.Clear(); audio.Clear();
            }

            void StreamHeader(string type, string handler, int scale, int rate, int length, int sampleSize, int width, int height)
            {
                long chunk = Begin("strh");
                Code(type); Code(handler); writer.Write(0); writer.Write(0); writer.Write(0);
                writer.Write(scale); writer.Write(rate); writer.Write(0); writer.Write(length);
                writer.Write(0); writer.Write(-1); writer.Write(sampleSize);
                writer.Write((short)0); writer.Write((short)0); writer.Write((short)width); writer.Write((short)height); End(chunk);
            }

            long SuperIndex(string tag, int capacity)
            {
                long chunk = Begin("indx");
                writer.Write((short)4); writer.Write((byte)0); writer.Write((byte)0);
                long count = Position;
                writer.Write(0); Code(tag); writer.Write(new byte[12 + capacity * 16]); End(chunk);
                return count;
            }

            void StandardIndex(string index, string tag, List<Chunk> chunks, long super, int duration)
            {
                long start = Position;
                long chunk = Begin(index);
                writer.Write((short)2); writer.Write((byte)0); writer.Write((byte)1);
                writer.Write(chunks.Count); Code(tag); writer.Write(movi + 4); writer.Write(0);
                foreach (Chunk item in chunks)
                {
                    writer.Write(checked((int)(item.Start + 8 - (movi + 4))));
                    writer.Write(item.Length);
                }
                End(chunk);
                int size = checked((int)(Position - start));
                At(super + 20 + segment * 16L, () => { writer.Write(start); writer.Write(size); writer.Write(chunks.Count * duration); });
            }

            void LegacyIndex(string tag, Chunk chunk)
            {
                Code(tag); writer.Write(0x10); writer.Write(checked((int)(chunk.Start - (movi + 4)))); writer.Write(chunk.Length);
            }

            Chunk WriteChunk(string tag, byte[] bytes, int length)
            {
                long start = Position;
                Code(tag); writer.Write(length); writer.Write(bytes, 0, length);
                if ((length & 1) != 0) writer.Write((byte)0);
                return new Chunk(start, length);
            }

            long Position { get { return writer.BaseStream.Position; } }
            void Code(string value) { writer.Write(Encoding.ASCII.GetBytes(value)); }
            long Begin(string tag, string form = null)
            {
                Code(tag); long size = Position; writer.Write(0);
                if (form != null) Code(form);
                return size;
            }
            void End(long size)
            {
                int length = checked((int)(Position - size - 4));
                At(size, () => writer.Write(length));
                if ((length & 1) != 0) writer.Write((byte)0);
            }
            void At(long position, Action patch)
            {
                long resume = Position;
                writer.BaseStream.Position = position;
                patch();
                writer.BaseStream.Position = resume;
            }
        }
    }
}
