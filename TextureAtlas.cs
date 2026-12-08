using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GfdmAudio;

namespace Gitadora.RecolorizationRenderer
{
    sealed class TextureAtlas
    {
        readonly Dictionary<string, BitmapSource> regions = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<string> Names { get { return regions.Keys; } }

        public BitmapSource Get(string name)
        {
            BitmapSource image;
            regions.TryGetValue(name, out image);
            return image;
        }

        public void Add(string path, Predicate<string> use)
        {
            byte[] b = File.ReadAllBytes(path);
            if (!Bin.Is(b, 0, "PXET")) throw new InvalidDataException(Texts.Format("badTexPack", path));
            int rect = Bin.Int(b, 32), table = Bin.Int(b, 60), count = Bin.Int(b, 20);
            if (!Bin.Is(b, rect, "TCER") || count < 1 || count > 1024) throw new InvalidDataException(Texts.Get("badTexCropTable"));
            int names = checked(rect + Bin.Int(b, rect + 20)), rows = checked(rect + Bin.Int(b, rect + 24));
            int total = Bin.Int(b, names + 16);
            if (!Bin.Is(b, names, "PMAN") || total < 1 || total > 65535 || rows < 0 || rows + 12L * total > b.Length)
                throw new InvalidDataException(Texts.Get("badTexNames"));
            var images = new BitmapSource[count];
            for (int i = 0; i < total; i++)
            {
                int label = checked(names + Bin.Int(b, names + 36 + 12 * i));
                int end = Array.IndexOf(b, (byte)0, label);
                if (end < label) throw new InvalidDataException(Texts.Get("badTexName"));
                string name = System.Text.Encoding.ASCII.GetString(b, label, end - label);
                if (!use(name)) continue;
                int id = Bin.Int(b, names + 32 + 12 * i);
                if (id < 0 || id >= total) throw new InvalidDataException(Texts.Get("badTexNameIndex"));
                int row = rows + 12 * id;
                int index = Bin.Int(b, row);
                if (index < 0 || index >= count) throw new InvalidDataException(Texts.Get("badTexIndex"));
                if (images[index] == null) images[index] = Decode(Expand(b, Bin.Int(b, table + 8 + index * 12)));
                var image = images[index];
                int x = Bin.Short(b, row + 4), y = Bin.Short(b, row + 8);
                int w = Bin.Short(b, row + 6) - x, h = Bin.Short(b, row + 10) - y;
                if (w <= 0 || h <= 0 || x + w > image.PixelWidth || y + h > image.PixelHeight)
                    throw new InvalidDataException(Texts.Format("badTexCrop", name));
                var crop = new CroppedBitmap(image, new System.Windows.Int32Rect(x, y, w, h));
                crop.Freeze();
                regions[name] = crop;
            }
        }

        // PXET stores the texture payload in a 4 KiB LZSS window.
        static byte[] Expand(byte[] input, int pos)
        {
            int size = Bin.Big(input, pos), packed = Bin.Big(input, pos + 4);
            pos += 8;
            if (size < 64 || size > 64 * 1024 * 1024 || packed < 0 ||
                pos + (long)(packed == 0 ? size : packed) > input.Length)
                throw new InvalidDataException(Texts.Get("badTexLength"));
            var output = new byte[size];
            if (packed == 0) { Buffer.BlockCopy(input, pos, output, 0, size); return output; }
            int end = pos + packed, written = 0, cursor = 4078;
            var ring = new byte[4096];
            while (pos < end && written < size)
            {
                int flags = input[pos++];
                for (int bit = 0; bit < 8 && pos < end && written < size; bit++)
                {
                    if ((flags & (1 << bit)) != 0)
                    {
                        ring[cursor++ & 4095] = output[written++] = input[pos++];
                        continue;
                    }
                    if (pos + 1 >= end) break;
                    int a = input[pos++], c = input[pos++];
                    int from = a | ((c & 240) << 4), length = Math.Min((c & 15) + 3, size - written);
                    for (int i = 0; i < length; i++)
                        ring[cursor++ & 4095] = output[written++] = ring[from++ & 4095];
                }
            }
            if (written < size - 1) throw new InvalidDataException(Texts.Get("shortTexStream"));
            return output;
        }

        static BitmapSource Decode(byte[] b)
        {
            if (!Bin.Is(b, 0, "TDXT") && !Bin.Is(b, 0, "TXDT")) throw new InvalidDataException(Texts.Get("badTexData"));
            int width = Bin.Short(b, 16), height = Bin.Short(b, 18);
            if (width < 1 || width > 4096 || height < 1 || height > 4096) throw new InvalidDataException(Texts.Get("badTexSize"));
            var pixels = new byte[width * height * 4];
            int type = b[Bin.Is(b, 0, "TDXT") ? 20 : 23];
            if (type == 0x10 && b.Length == 64 + pixels.Length)
            {
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = b[i + 66]; pixels[i + 1] = b[i + 65];
                    pixels[i + 2] = b[i + 64]; pixels[i + 3] = b[i + 67];
                }
            }
            else if (type == 0x0e)
            {
                int stride = b.Length - 64 == width * height * 3 ? width * 3 : (width * 3 + 3) & ~3;
                if (b.Length - 64 < stride * height) throw new InvalidDataException(Texts.Get("shortRgb24"));
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int source = 64 + y * stride + x * 3, dest = (y * width + x) * 4;
                    pixels[dest] = b[source + 2]; pixels[dest + 1] = b[source + 1];
                    pixels[dest + 2] = b[source]; pixels[dest + 3] = 255;
                }
            }
            else if (type == 0x0d && b.Length == 64 + width * height * 2)
            {
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    int rgba = Bin.Short(b, 64 + i / 2);
                    pixels[i] = (byte)(((rgba >> 4) & 15) * 17);
                    pixels[i + 1] = (byte)(((rgba >> 8) & 15) * 17);
                    pixels[i + 2] = (byte)((rgba >> 12) * 17);
                    pixels[i + 3] = (byte)((rgba & 15) * 17);
                }
            }
            else if (type == 0x1a && b.Length == 64 + ((width + 3) / 4) * ((height + 3) / 4) * 16)
            {
                DecodeBc3(b, pixels, width, height);
            }
            else throw new InvalidDataException(Texts.Format("badTexFormat", type));
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            image.Freeze();
            return image;
        }

        static void DecodeBc3(byte[] b, byte[] pixels, int width, int height)
        {
            var alpha = new int[8];
            var color = new int[4, 3];
            int block = 64;
            for (int y = 0; y < height; y += 4)
            for (int x = 0; x < width; x += 4, block += 16)
            {
                alpha[0] = b[block]; alpha[1] = b[block + 1];
                int steps = alpha[0] > alpha[1] ? 7 : 5;
                for (int i = 1; i < steps; i++) alpha[i + 1] = ((steps - i) * alpha[0] + i * alpha[1]) / steps;
                if (steps == 5) { alpha[6] = 0; alpha[7] = 255; }
                ulong indices = BitConverter.ToUInt64(b, block) >> 16;
                int first = Bin.Short(b, block + 8), second = Bin.Short(b, block + 10);
                color[0, 0] = (first & 31) * 255 / 31;
                color[0, 1] = ((first >> 5) & 63) * 255 / 63;
                color[0, 2] = (first >> 11) * 255 / 31;
                color[1, 0] = (second & 31) * 255 / 31;
                color[1, 1] = ((second >> 5) & 63) * 255 / 63;
                color[1, 2] = (second >> 11) * 255 / 31;
                for (int c = 0; c < 3; c++)
                {
                    color[2, c] = (2 * color[0, c] + color[1, c]) / 3;
                    color[3, c] = (color[0, c] + 2 * color[1, c]) / 3;
                }
                uint colors = Bin.UInt(b, block + 12);
                for (int i = 0; i < 16; i++)
                {
                    int dx = x + i % 4, dy = y + i / 4;
                    if (dx >= width || dy >= height) continue;
                    int dest = (dy * width + dx) * 4, shade = (int)((colors >> (i * 2)) & 3);
                    pixels[dest] = (byte)color[shade, 0]; pixels[dest + 1] = (byte)color[shade, 1];
                    pixels[dest + 2] = (byte)color[shade, 2]; pixels[dest + 3] = (byte)alpha[(indices >> (3 * i)) & 7];
                }
            }
        }
    }
}
