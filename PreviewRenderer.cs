using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Gitadora.RecolorizationRenderer
{
    sealed class PreviewRenderer
    {
        const int Width = 480, Height = 270;
        const double Scale = (double)Width / AepScene.Width;
        readonly Dictionary<BitmapSource, int[]> textures = new Dictionary<BitmapSource, int[]>();
        readonly int[] canvas = new int[Width * Height];
        readonly WriteableBitmap bitmap = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Bgr32, null);

        // Preview draws directly into a small raster. Export still uses the full-resolution WPF compositor.
        public BitmapSource Render(List<FrameLayer> layers)
        {
            Array.Clear(canvas, 0, canvas.Length);
            foreach (FrameLayer layer in layers) Draw(layer);
            bitmap.WritePixels(new Int32Rect(0, 0, Width, Height), canvas, Width * 4, 0);
            return bitmap;
        }

        void Draw(FrameLayer layer)
        {
            var matrix = layer.Transform;
            matrix.Scale(Scale, Scale);
            if (!matrix.HasInverse) return;
            Rect target = new MatrixTransform(matrix).TransformBounds(layer.Rectangle);
            target.Intersect(new Rect(0, 0, Width, Height));
            if (target.IsEmpty || target.Width <= 0 || target.Height <= 0) return;

            int sourceWidth = layer.Image.PixelWidth, sourceHeight = layer.Image.PixelHeight;
            int[] pixels;
            if (!textures.TryGetValue(layer.Image, out pixels))
            {
                pixels = new int[sourceWidth * sourceHeight];
                var premultiplied = new FormatConvertedBitmap(layer.Image, PixelFormats.Pbgra32, null, 0);
                premultiplied.CopyPixels(pixels, sourceWidth * 4, 0);
                textures.Add(layer.Image, pixels);
            }

            matrix.Invert();
            double sx = sourceWidth / layer.Rectangle.Width, sy = sourceHeight / layer.Rectangle.Height;
            double stepU = matrix.M11 * sx, stepV = matrix.M12 * sy;
            int left = (int)Math.Floor(target.X), right = (int)Math.Ceiling(target.Right);
            int top = (int)Math.Floor(target.Y), bottom = (int)Math.Ceiling(target.Bottom);
            int opacity = (int)(Math.Min(1, layer.Opacity) * 255 + 0.5);
            int blue = opacity * (byte)layer.Tint;
            int green = opacity * (byte)(layer.Tint >> 8);
            int red = opacity * (byte)(layer.Tint >> 16);
            blue = (blue + 127) / 255; green = (green + 127) / 255; red = (red + 127) / 255;
            bool additive = layer.Additive;
            for (int y = top; y < bottom; y++)
            {
                Point origin = matrix.Transform(new Point(left + 0.5, y + 0.5));
                double u = (origin.X - layer.Rectangle.X) * sx;
                double v = (origin.Y - layer.Rectangle.Y) * sy;
                int output = y * Width + left;
                for (int x = left; x < right; x++, output++, u += stepU, v += stepV)
                {
                    if (u < 0 || v < 0 || u >= sourceWidth || v >= sourceHeight) continue;
                    int pixel = pixels[(int)v * sourceWidth + (int)u];
                    int a = (byte)(pixel >> 24);
                    if (a == 0) continue;
                    if (a == 255 && blue == 255 && green == 255 && red == 255 && !additive)
                    {
                        canvas[output] = pixel;
                        continue;
                    }
                    int b = ((byte)pixel * blue + 127) / 255;
                    int g = ((byte)(pixel >> 8) * green + 127) / 255;
                    int r = ((byte)(pixel >> 16) * red + 127) / 255;
                    int dest = canvas[output];
                    if (additive)
                    {
                        b = Math.Min(255, b + (byte)dest);
                        g = Math.Min(255, g + (byte)(dest >> 8));
                        r = Math.Min(255, r + (byte)(dest >> 16));
                    }
                    else
                    {
                        int remaining = 255 - (a * opacity + 127) / 255;
                        b += ((byte)dest * remaining + 127) / 255;
                        g += ((byte)(dest >> 8) * remaining + 127) / 255;
                        r += ((byte)(dest >> 16) * remaining + 127) / 255;
                    }
                    canvas[output] = r << 16 | g << 8 | b;
                }
            }
        }
    }
}
