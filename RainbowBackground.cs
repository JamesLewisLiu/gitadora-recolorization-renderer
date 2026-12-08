using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace Gitadora.RecolorizationRenderer
{
    sealed partial class AepScene
    {
        const string LegacyRainbowWord = "SUP_TXT_CLR_09";
        static readonly string[] RainbowLocalePacks = { "ja", "en", "ko", "c1", "c2" };
        static readonly string[] RainbowLocales = { "ja", "en", "ko", "zh-Hans", "zh-Hant" };

        public IEnumerable<KeyValuePair<string, BitmapSource>> RainbowBackgrounds(string product)
        {
            var background = new List<FrameLayer>();
            var word = new List<FrameLayer>();
            if (IsStepUp)
            {
                // Sample the settled artwork during the color card, before any exit effects.
                int frame = StepUpIntroFrames + 126;
                DrawReEvolve(background, frame, 16, true, 541, false, LegacyRainbowArtwork);
                DrawReEvolve(word, frame, 16, true, 541, false,
                    node => node.Symbol == "sup_txt_clr_00.png" && InLayer(node, "sup_top/sup_cp_clr_chng/"));
            }
            else
            {
                int frame = Label("loop01") - Label("in00") + 40;
                DrawModern(background, frame, 16, true, 360, -1, false,
                    node => InLayer(node, "top/all/nam_bg/") || InLayer(node, "top/all/nam_bg_rainbow/"));
                DrawModern(word, frame, 16, true, 360, -1, false,
                    node => node.Path == "top/all/nam_center/nam_plate/af00-nam_namecl_00.png");
            }

            if (background.Count == 0 || word.Count == 0)
                throw new InvalidDataException(Texts.Get("missingRainbowArtwork"));
            yield return new KeyValuePair<string, BitmapSource>("background", FrameLayer.Render(background, Width, Height));
            if (!IsStepUp)
            {
                yield return new KeyValuePair<string, BitmapSource>("rainbow-en",
                    FrameLayer.Render(background.Concat(word).ToList(), Width, Height));
                yield break;
            }

            yield return new KeyValuePair<string, BitmapSource>("rainbow-ja",
                FrameLayer.Render(background.Concat(word).ToList(), Width, Height));
            string model = Path.Combine(product, "d3/model");
            for (int index = 1; index < RainbowLocales.Length; index++)
            {
                string pack = Path.Combine(model, "tex_" + RainbowLocalePacks[index] + "_step_up_" + legacyEdition + ".bin");
                if (!File.Exists(pack)) continue;
                var localized = new TextureAtlas();
                localized.Add(pack, name => name.Equals(LegacyRainbowWord, StringComparison.OrdinalIgnoreCase));
                BitmapSource image = localized.Get(LegacyRainbowWord);
                if (image == null) continue;

                string locale = RainbowLocales[index];
                var translated = word.Select(layer => new FrameLayer(
                    Tint(LegacyRainbowWord + "/" + locale, image, layer.Tint), layer.Rectangle,
                    layer.Transform, layer.Opacity, layer.Additive));
                yield return new KeyValuePair<string, BitmapSource>("rainbow-" + locale,
                    FrameLayer.Render(background.Concat(translated).ToList(), Width, Height));
            }
        }

        static bool LegacyRainbowArtwork(Node node)
        {
            return InLayer(node, "sup_top/sup_cp_bg_all/") ||
                InLayer(node, "sup_top/sup_cp_bg_dec/") ||
                InLayer(node, "sup_top/sup_cp_bg_rnb/") ||
                InLayer(node, "sup_top/sup_cp_clr_chng/sup_cp_flwr_10/");
        }

        static bool InLayer(Node node, string path)
        {
            return node.Path.StartsWith(path, StringComparison.Ordinal);
        }
    }

    static class BackgroundExport
    {
        public static string Write(string parent, Performance performance, int width, int height)
        {
            string release = String.Join("-", performance.Release.Split(Path.GetInvalidFileNameChars()));
            string name = release + "-8500-" + width + "x" + height;
            string pending = Path.Combine(parent, "." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pending);
            try
            {
                foreach (var image in performance.Scene.RainbowBackgrounds(performance.Product))
                {
                    var frames = new ExportFrames(frame => image.Value, width, height);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(frames.Get(0)));
                    using (var output = File.Create(Path.Combine(pending, image.Key + ".png")))
                        png.Save(output);
                }

                string destination = Path.Combine(parent, name);
                for (int copy = 2; Directory.Exists(destination) || File.Exists(destination); copy++)
                    destination = Path.Combine(parent, name + "-" + copy);
                Directory.Move(pending, destination);
                return destination;
            }
            finally
            {
                if (Directory.Exists(pending)) Directory.Delete(pending, true);
            }
        }
    }
}
