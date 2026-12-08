using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Gitadora.RecolorizationRenderer
{
    // The same rendered canvas feeds both local encoders. Preserve aspect ratio with black padding.
    sealed class ExportFrames
    {
        readonly Func<int, BitmapSource> source;
        readonly int width, height;
        readonly Rect video, canvas;

        public ExportFrames(Func<int, BitmapSource> source, int width, int height)
        {
            this.source = source;
            this.width = width;
            this.height = height;
            double scale = Math.Min(width / (double)AepScene.Width, height / (double)AepScene.Height);
            double w = AepScene.Width * scale, h = AepScene.Height * scale;
            video = new Rect((width - w) / 2, (height - h) / 2, w, h);
            canvas = new Rect(0, 0, width, height);
        }

        public BitmapSource Get(int frame)
        {
            BitmapSource bitmap = source(frame);
            if (width == AepScene.Width && height == AepScene.Height) return bitmap;
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.Black, null, canvas);
                drawing.DrawImage(bitmap, video);
            }
            var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            result.Render(visual);
            return result;
        }
    }
}
