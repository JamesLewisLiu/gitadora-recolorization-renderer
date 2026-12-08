using System;
using System.IO;
using GfdmAudio;

namespace Gitadora.RecolorizationRenderer
{
    sealed class Performance
    {
        public const int Rate = 48000;
        public readonly AepScene Scene;
        public readonly string Product;
        public readonly bool IsM32007;
        public readonly string Release;
        readonly string bankSuffix;
        static readonly string[] legacyBanks = { "re", "mt", "ec", "nt", "hv", "fu" };
        static readonly string[] legacyReleases = { "Re:EVOLVE", "Matixx", "EXCHAIN", "NEX+AGE", "HIGH-VOLTAGE", "FUZZ UP" };
        public Performance(string path)
        {
            foreach (string candidate in new[] { path, Path.Combine(path, "product"), Path.Combine(path, "data/product"), Path.Combine(path, "contents/data/product") })
            {
                bool namecolor = File.Exists(Path.Combine(candidate, "aep_x64/namecolor_10.bin"));
                int legacy = namecolor ? 0 : FindLegacy(candidate);
                if (namecolor || legacy != 0)
                {
                    Product = candidate;
                    IsM32007 = IsLiveBuild(candidate);
                    Release = namecolor ? (IsM32007 ? "M32-007" : "GALAXY WAVE") : legacyReleases[legacy - 4];
                    bankSuffix = namecolor ? "gwlive" : legacyBanks[legacy - 4];
                    Scene = new AepScene(candidate, legacy);
                    return;
                }
            }
            throw new InvalidDataException(Texts.Get("invalidDataFolder"));
        }

        static int FindLegacy(string product)
        {
            // Some updates retain their predecessor. Re:EVOLVE also carries an early step_up_5.
            for (int version = 9; version >= 4; version--)
            {
                if (version == 5 && File.Exists(Path.Combine(product, "aep_x64/step_up_4.bin"))) continue;
                if (File.Exists(Path.Combine(product, "aep_x64/step_up_" + version + ".bin")) &&
                    File.Exists(Path.Combine(product, "music/system/dm" + legacyBanks[version - 4] + "_v09.va3")) &&
                    File.Exists(Path.Combine(product, "music/system/gf" + legacyBanks[version - 4] + "_v09.va3"))) return version;
            }
            return 0;
        }

        static bool IsLiveBuild(string product)
        {
            for (var folder = new DirectoryInfo(product); folder != null; folder = folder.Parent)
            {
                string name = folder.Name + "-";
                if (name.StartsWith("M32-007-", StringComparison.OrdinalIgnoreCase)) return true;
                if (name.StartsWith("M32-006-", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return File.Exists(Path.Combine(product, "music/system/dmgwlive_v09.va3")) ||
                File.Exists(Path.Combine(product, "music/system/gfgwlive_v09.va3"));
        }

        public Pcm Audio(bool guitar, int hold)
        {
            string prefix = guitar ? "gf" : "dm";
            string system = Path.Combine(Product, "music/system");
            string bankPath = Path.Combine(system, prefix + bankSuffix + "_v09.va3");
            if (!Scene.IsStepUp && !File.Exists(bankPath)) bankPath = Path.Combine(system, prefix + "gw_v09.va3");
            var bank = new Bank(File.ReadAllBytes(bankPath), false);
            int samples = Scene.Length(hold) * (Rate / AepScene.Fps);
            var mix = new float[samples * 2];
            if (Scene.IsStepUp)
            {
                Cue(bank, mix, 0, -AepScene.StepUpIntroTrim);
                int panelCue = 139 - AepScene.StepUpIntroTrim;
                Cue(bank, mix, 5, panelCue);
                string effects = Path.Combine(system, prefix + bankSuffix + "_se.va3");
                if (!File.Exists(effects)) effects = Path.Combine(system, prefix + "xg_se.va3");
                if (File.Exists(effects))
                {
                    var effectsBank = new Bank(File.ReadAllBytes(effects), false);
                    Cue(effectsBank, mix, 51, panelCue);
                }
                Cue(bank, mix, 53, AepScene.StepUpIntroFrames);
                Cue(bank, mix, 49, AepScene.StepUpIntroFrames + 179);
            }
            else
            {
                Cue(bank, mix, 53, 0);
                Cue(bank, mix, 48, Scene.Label("in00_end") - Scene.Label("in00") + 79);
                Cue(bank, mix, 49, Scene.ChangeFrame + 79);
            }
            var result = new short[mix.Length];
            for (int i = 0; i < result.Length; i++) result[i] = (short)Math.Max(-32768, Math.Min(32767, Math.Round(mix[i])));
            return new Pcm(result, Rate, 2);
        }

        static void Cue(Bank bank, float[] destination, int id, int frame)
        {
            Sample entry = bank.FindModern((uint)id);
            if (entry == null) throw new InvalidDataException(Texts.Format("missingCue", id));
            Pcm source = bank.Decode(entry);
            int start = frame * (Rate / AepScene.Fps);
            int count = Math.Min(destination.Length / 2 - start, (int)((long)source.Frames * Rate / source.Rate));
            double volume = entry.Volume / 127.0;
            float gain = (float)(volume * volume);
            for (int i = Math.Max(0, -start); i < count; i++)
            {
                long position = (long)i * source.Rate;
                int index = (int)(position / Rate), next = Math.Min(index + 1, source.Frames - 1);
                float fraction = (position % Rate) / (float)Rate;
                for (int channel = 0; channel < 2; channel++)
                {
                    int offset = source.Channels == 1 ? 0 : channel;
                    float a = source.Samples[index * source.Channels + offset];
                    float b = source.Samples[next * source.Channels + offset];
                    destination[(start + i) * 2 + channel] += (a + (b - a) * fraction) * gain;
                }
            }
        }
    }
}
