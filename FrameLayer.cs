using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Gitadora.RecolorizationRenderer
{
    sealed class FrameLayer
    {
        readonly BitmapSource image;
        readonly Rect rectangle;
        readonly Matrix transform;
        readonly double opacity;
        readonly bool additive;

        public FrameLayer(BitmapSource image, Rect rectangle, Matrix transform, double opacity, bool additive)
        {
            this.image = image; this.rectangle = rectangle; this.transform = transform;
            this.opacity = opacity; this.additive = additive;
        }

        public static BitmapSource Render(List<FrameLayer> layers, int width, int height)
        {
            var canvas = new byte[width * height * 4];
            for (int start = 0; start < layers.Count;)
            {
                int end = start + 1;
                bool add = layers[start].additive;
                if (!add)
                    while (end < layers.Count && !layers[end].additive) end++;

                var bounds = Rect.Empty;
                for (int i = start; i < end; i++)
                {
                    FrameLayer layer = layers[i];
                    bounds.Union(new MatrixTransform(layer.transform).TransformBounds(layer.rectangle));
                }
                bounds.Intersect(new Rect(0, 0, width, height));
                if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
                {
                    int x = (int)Math.Floor(bounds.Left), y = (int)Math.Floor(bounds.Top);
                    int w = (int)Math.Ceiling(bounds.Right) - x, h = (int)Math.Ceiling(bounds.Bottom) - y;
                    var visual = new DrawingVisual();
                    RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Linear);
                    using (DrawingContext drawing = visual.RenderOpen())
                    {
                        for (int i = start; i < end; i++)
                        {
                            FrameLayer layer = layers[i];
                            Matrix matrix = layer.transform;
                            matrix.Translate(-x, -y);
                            drawing.PushTransform(new MatrixTransform(matrix));
                            drawing.PushOpacity(layer.opacity);
                            drawing.DrawImage(layer.image, layer.rectangle);
                            drawing.Pop(); drawing.Pop();
                        }
                    }
                    var composite = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    composite.Render(visual);
                    var pixels = new byte[w * h * 4];
                    composite.CopyPixels(pixels, w * 4, 0);
                    Blend(canvas, width, pixels, x, y, w, h, add, start == 0);
                }
                start = end;
            }
            for (int i = 3; i < canvas.Length; i += 4) canvas[i] = 255;
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, canvas, width * 4);
            result.Freeze();
            return result;
        }

        static void Blend(byte[] output, int stride, byte[] input, int x, int y, int width, int height, bool additive, bool first)
        {
            for (int row = 0; row < height; row++)
            {
                int source = row * width * 4, destination = ((y + row) * stride + x) * 4;
                int end = source + width * 4;
                if (first)
                {
                    Buffer.BlockCopy(input, source, output, destination, width * 4);
                    continue;
                }
                for (; source < end; source += 4, destination += 4)
                {
                    int coverage = input[source + 3];
                    if (coverage == 0) continue;
                    if (additive)
                    {
                        output[destination] = (byte)Math.Min(255, output[destination] + input[source]);
                        output[destination + 1] = (byte)Math.Min(255, output[destination + 1] + input[source + 1]);
                        output[destination + 2] = (byte)Math.Min(255, output[destination + 2] + input[source + 2]);
                    }
                    else
                    {
                        int remain = 255 - coverage;
                        output[destination] = (byte)(input[source] + (output[destination] * remain + 127) / 255);
                        output[destination + 1] = (byte)(input[source + 1] + (output[destination + 1] * remain + 127) / 255);
                        output[destination + 2] = (byte)(input[source + 2] + (output[destination + 2] * remain + 127) / 255);
                    }
                }
            }
        }
    }
}
