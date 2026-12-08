using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Gitadora.RecolorizationRenderer
{
    sealed partial class AepScene
    {
        readonly ReEvolveData reEvolve;
        public bool IsStepUp { get { return reEvolve != null; } }

        BitmapSource ReEvolveFrame(int frame, int stage, bool guitar, int hold)
        {
            var layers = new List<FrameLayer>();
            foreach (Node node in root.Children)
            {
                int? localFrame = reEvolve.LayerFrame(node, frame, hold, stage);
                if (localFrame.HasValue)
                    Draw(layers, Matrix3D.Identity, node, 0, frame, stage, guitar, "", 1, -1, 0xffffff, hold, localFrame);
            }
            return FrameLayer.Render(layers, Width, Height);
        }

        static uint Multiply(uint a, uint b)
        {
            return (((a >> 16) * (b >> 16) / 255) << 16) |
                (((a >> 8 & 255) * (b >> 8 & 255) / 255) << 8) | ((a & 255) * (b & 255) / 255);
        }

        sealed class ReEvolveData
        {
            static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
            readonly uint[][] flat = new uint[9][];
            readonly Dictionary<string, Binding> bindings = new Dictionary<string, Binding>(StringComparer.OrdinalIgnoreCase);
            public readonly int OutLength;
            public static readonly BitmapSource White = WhiteTexture();

            struct Binding { public bool ChangesColor; public int Palette, Shade; }

            public ReEvolveData(Node root)
            {
                if (root.Kind != 1 || root.Width != Width || root.Height != Height || root.Children == null)
                    throw new InvalidDataException(Texts.Get("badLegacyScene"));
                Node cutIn = root.Children.First(n => n.Name == "sup_cp_clr_chng");
                OutLength = cutIn.Labels["end"] - cutIn.Labels["out"] + 1;
                using (var data = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("re-evolve-colors.tsv")))
                {
                    string line;
                    while ((line = data.ReadLine()) != null)
                    {
                        string[] fields = line.Split('\t');
                        if (fields[0] == "layer")
                            bindings[fields[1]] = new Binding { ChangesColor = fields[2] == "1" || fields[3] == "1",
                                Palette = Int32.Parse(fields[4], Invariant), Shade = Int32.Parse(fields[5], Invariant) };
                        else
                        {
                            flat[Int32.Parse(fields[1], Invariant)] = fields[2].Split(' ').Select(c =>
                                UInt32.Parse(c, NumberStyles.HexNumber, Invariant)).ToArray();
                        }
                    }
                }
            }

            static BitmapSource WhiteTexture()
            {
                var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
                    new byte[] { 255, 255, 255, 255 }, 4);
                image.Freeze();
                return image;
            }

            public int? LayerFrame(Node node, int frame, int hold, int stage)
            {
                switch (node.Name)
                {
                    case "sup_cp_clr_chng":
                        return frame < hold ? Advance(node, "in", frame) : Advance(node, "out", frame - hold);
                    case "sup_cp_clr_chg_eff1":
                        return Advance(node, "in", frame);
                    case "sup_cp_sp_all":
                        return Advance(node, "out6", frame);
                    case "sup_cp_txtbd1":
                        return Advance(node, "out", frame);
                    case "sup_cp_dec":
                        return frame < hold ? Advance(node, "out2", 301 + frame) : Advance(node, "out", frame - hold);
                    case "sup_cp_bg_rnb":
                        return stage == 16 ? (int?)Advance(node, "in", frame) : null;
                    case "sup_cp_bg_all":
                    case "sup_cp_bg_dec":
                    case "sup_cp_gr_pts_all":
                        return Advance(node, "in", 721 + frame);
                    default:
                        return null;
                }
            }

            public int WaveFrame(Node node, int frame, int hold)
            {
                int exit = hold + 30;
                return frame >= exit && node.Labels.ContainsKey("out") ? Advance(node, "out", frame - exit) : Advance(node, "in", frame);
            }

            static int Advance(Node node, string label, int delta)
            {
                int value;
                if (node.Labels == null || !node.Labels.TryGetValue(label, out value)) return delta;
                if (node.Jumps == null || node.Jumps.Count == 0) return value + delta;
                for (int i = 0; i < delta; i++)
                {
                    int next;
                    value = node.Jumps.TryGetValue(value, out next) ? next : value + 1;
                }
                return value;
            }

            static int Tier(int stage) { return stage >= 13 ? stage - 7 : Math.Max(0, (stage - 1) / 2); }

            public bool Show(Node node, int stage, bool guitar)
            {
                if (node.Name == "sup_rio") return guitar;
                if (node.Name == "sup_kyoka") return !guitar;
                if (node.Path.StartsWith("sup_top/sup_cp_clr_chng/sup_cp_flwr_", StringComparison.Ordinal) &&
                    node.Path.Count(c => c == '/') == 2)
                    return node.Name == "sup_cp_flwr_" + (Tier(stage) + 1).ToString("00", Invariant);
                if (node.Symbol == "sup_txt_gr.png")
                    return stage >= 2 && stage <= 12 && stage % 2 == 0;
                if (node.Symbol == "com_num01c_00.png" && node.Path.StartsWith("sup_top/sup_cp_sp_all/sup_cp_sp/", StringComparison.Ordinal)
                    && node.Name.Length > 2 && node.Name[2] == '-')
                {
                    int slot = node.Name[1] - '0';
                    return slot <= 2 || (500 + 500 * stage) * 100 / SkillDivisors[slot] > 0;
                }
                return true;
            }

            public void Appearance(Node node, int frame, int stage, ref string texture, ref uint rgb, ref double alpha)
            {
                if (node.Symbol.StartsWith("sup_txt_clr_", StringComparison.Ordinal))
                    texture = "sup_txt_clr_" + Tier(node.Symbol == "sup_txt_clr_05.png" ? stage - 1 : stage).ToString("00", Invariant);
                if (node.Symbol == "com_num01c_00.png" && node.Path.StartsWith("sup_top/sup_cp_sp_all/sup_cp_sp/", StringComparison.Ordinal)
                    && node.Name.Length > 2 && node.Name[2] == '-')
                {
                    int slot = node.Name[1] - '0', rawSkill = (500 + 500 * stage) * 100;
                    texture = "com_num01c_" + (rawSkill / SkillDivisors[slot] % 10).ToString("00", Invariant);
                }

                string key = node.Path.Substring("sup_top/".Length);
                Binding binding;
                if (!bindings.TryGetValue(key, out binding) &&
                    !(node.Symbol == "sup_x_pln_bg" && bindings.TryGetValue("sup_cp_clr_chng/ts-sup_x_pln_bg", out binding)
                      && key == "sup_cp_clr_chng/sup_x_pln_bg")) return;

                int grade = binding.ChangesColor ? stage : stage - 1;
                uint color = flat[binding.Palette][grade];
                if (grade == 16 && binding.Shade >= 5) color = Rainbow(frame + (binding.Shade - 5) * 8) << 8 | 255;
                int shade = binding.Shade < 5 ? binding.Shade : binding.Shade - 5;
                rgb = Lighten(color >> 8, grade == 16 && binding.Shade >= 5 ? 0 : 5 * shade);
                alpha *= (color & 255) / 255.0;
            }

            static uint Lighten(uint rgb, int add)
            {
                return (uint)(Math.Min(255, (int)(rgb >> 16) + add) << 16 |
                    Math.Min(255, (int)((rgb >> 8) & 255) + add) << 8 |
                    Math.Min(255, (int)(rgb & 255) + add));
            }

        }
    }
}
