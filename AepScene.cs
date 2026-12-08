using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
using GfdmAudio;

namespace Gitadora.RecolorizationRenderer
{
    sealed partial class AepScene
    {
        public const int Width = 1280, Height = 720, Fps = 60;
        readonly TextureAtlas atlas;
        readonly int legacyEdition;
        readonly Node root;
        readonly Dictionary<string, int> labels;
        public readonly IList<int> CharacterIds;
        readonly Dictionary<string, BitmapSource> tinted = new Dictionary<string, BitmapSource>();
        PreviewRenderer previewRenderer;
        long tintBytes;
        static readonly int[] SkillDivisors = { 1, 10, 100, 1000, 10000, 100000 };
        // game.dll +0x1FB670. The same table is used by the standalone sequence.
        static readonly uint[] Colors = { 0xffffff, 0xff862a, 0xff862a, 0xffd900, 0xffd900,
            0x00c420, 0x00c420, 0x1f85f1, 0x1f85f1, 0xec3aee, 0xec3aee, 0xe50020, 0xe50020,
            0xc46218, 0x9b9b9b, 0xd0a31d, 0xffffff };

        sealed class Node
        {
            public string Name, Symbol, Path;
            public int Width, Height, Start, First, End, Stretch, Kind;
            public uint Fill = 0xffffff;
            public bool Loop;
            public bool Additive;
            public Curve Position, Anchor, Scale, RotateX, RotateY, RotateZ, Opacity;
            public List<Node> Children;
            public Dictionary<string, int> Labels;
            public Dictionary<int, int> Jumps;
        }

        sealed class Curve
        {
            readonly int[] times;
            readonly float[,] values;
            public Curve(byte[] b, int pointer, int count)
            {
                var frames = new List<int>();
                int stride = 4 + 4 * count;
                for (int p = pointer; p > 0 && p <= b.Length - stride && Time(b, p) >= 0; p += stride)
                    frames.Add(p);
                if (frames.Count == 0) throw new InvalidDataException(Texts.Get("badAepKeys"));
                times = new int[frames.Count]; values = new float[frames.Count, count];
                for (int i = 0; i < times.Length; i++)
                {
                    times[i] = Time(b, frames[i]);
                    for (int j = 0; j < count; j++)
                    {
                        float value = BitConverter.ToSingle(b, frames[i] + 4 + 4 * j);
                        if (Single.IsNaN(value) || Single.IsInfinity(value))
                            throw new InvalidDataException(Texts.Get("badAepKey"));
                        values[i, j] = value;
                    }
                }
            }
            static int Time(byte[] b, int p) { return BitConverter.ToInt16(b, p + 2); }
            public double At(int frame, int axis)
            {
                int i = 0;
                while (i + 1 < times.Length && times[i + 1] <= frame) i++;
                if (i + 1 == times.Length || frame <= times[i]) return values[i, axis];
                double fraction = (double)(frame - times[i]) / (times[i + 1] - times[i]);
                return values[i, axis] + (values[i + 1, axis] - values[i, axis]) * fraction;
            }
        }

        sealed class Parser
        {
            readonly byte[] b;
            readonly Dictionary<string, int> definitions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public Parser(byte[] bytes)
            {
                b = bytes;
                for (int i = 0; i + 32 <= b.Length && Bin.Short(b, i + 8) != 0; i += 32)
                    // libaep registers definitions in file order. Its hash replaces an existing key.
                    definitions[Name(Pointer(i))] = i;
            }

            int Pointer(int at)
            {
                long value = BitConverter.ToInt64(b, at);
                if (value < 0 || value >= b.Length) throw new InvalidDataException(Texts.Get("badAepOffset"));
                return (int)value;
            }
            string Name(int at)
            {
                if (at == 0) return String.Empty;
                return Bin.Name(b, at, Math.Min(128, b.Length - at));
            }
            Curve ReadCurve(int at, int dimensions)
            {
                int value = Pointer(at);
                return value == 0 ? null : new Curve(b, value, dimensions);
            }

            public Node Read(string name, int row, int depth, string parent = "")
            {
                if (depth > 24) throw new InvalidDataException(Texts.Get("badAepTree"));
                string symbol = name.Substring(name.IndexOf('-') + 1);
                int d;
                bool found = definitions.TryGetValue(symbol, out d);
                // Some AEP layers exist solely to preserve placement for a missing or optional source.
                var node = new Node { Name = name, Symbol = symbol, Path = parent + name, Kind = found ? Bin.Short(b, d + 10) : 2,
                    Width = found ? Bin.Short(b, d + 12) : 0, Height = found ? Bin.Short(b, d + 14) : 0,
                    Stretch = 4096, End = Int32.MaxValue };
                if (row >= 0)
                {
                    int time = Pointer(row + 16);
                    if (time != 0)
                    {
                        node.Start = BitConverter.ToInt16(b, time + 2);
                        node.First = BitConverter.ToInt16(b, time + 4);
                        node.End = BitConverter.ToInt16(b, time + 6);
                        node.Stretch = Math.Max(1, Bin.Short(b, time + 8));
                    }
                    node.Position = ReadCurve(row + 24, 3);
                    node.Anchor = ReadCurve(row + 32, 3);
                    node.Scale = ReadCurve(row + 48, 2);
                    node.Opacity = ReadCurve(row + 56, 1);
                    node.RotateX = ReadCurve(row + 72, 1);
                    node.RotateY = ReadCurve(row + 80, 1);
                    node.RotateZ = ReadCurve(row + 88, 1);
                    node.Additive = (Bin.Short(b, row + 2) & 15) == 4;
                    if (node.Kind == 2)
                    {
                        int solid = Pointer(row + 96), color = Pointer(row + 40);
                        if (solid != 0)
                        {
                            node.Width = Bin.Short(b, solid + 4);
                            node.Height = Bin.Short(b, solid + 6);
                        }
                        if (color != 0) node.Fill = (uint)(b[color + 4] << 16 | b[color + 5] << 8 | b[color + 6]);
                    }
                    int label = Pointer(row + 104);
                    if (label != 0)
                    {
                        node.Labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        node.Jumps = new Dictionary<int, int>();
                        while (BitConverter.ToInt16(b, label + 2) >= 0)
                        {
                            string key = Name(Pointer(label + 8));
                            int frame = BitConverter.ToInt16(b, label + 2), jump = Bin.Int(b, label + 4);
                            if (!node.Labels.ContainsKey(key)) node.Labels.Add(key, frame);
                            if (key.Length != 0 && jump >= 0 && !node.Jumps.ContainsKey(frame))
                                node.Jumps.Add(frame, jump);
                            label += 16;
                        }
                    }
                }
                if (node.Kind == 1)
                {
                    int list = Pointer(d + 16);
                    node.Children = new List<Node>();
                    for (int i = Bin.Short(b, d + 24) - 1; i >= 0; i--)
                    {
                        int child = list + 112 * i;
                        string childName = Name(Pointer(child + 8));
                        if (childName.Length > 0) node.Children.Add(Read(childName, child, depth + 1, node.Path + "/"));
                    }
                    // Runtime layer loop flags are initialized from the instance record.
                    node.Loop = row >= 0 && b[row + 1] != 0 && (b[row + 1] & 1) != 0;
                }
                return node;
            }
        }

        public AepScene(string product, int legacy = 0)
        {
            if (legacy != 0 || !File.Exists(Path.Combine(product, "aep_x64/namecolor_10.bin")))
            {
                if (legacy == 0) legacy = 4;
                legacyEdition = legacy;
                string models = Path.Combine(product, "d3/model");
                root = new Parser(File.ReadAllBytes(Path.Combine(product, "aep_x64/step_up_" + legacy + ".bin"))).Read("sup_top", -1, 0);
                string rainbow = System.IO.Path.Combine(product, "aep_x64/step_up_re_rainbow.bin");
                if (File.Exists(rainbow) && root.Children != null && !root.Children.Any(n => n.Name == "sup_cp_bg_rnb"))
                {
                    Node retained = new Parser(File.ReadAllBytes(rainbow)).Read("sup_top", -1, 0)
                        .Children.FirstOrDefault(n => n.Name == "sup_cp_bg_rnb");
                    if (retained != null) root.Children.Insert(Math.Min(2, root.Children.Count), retained);
                }
                atlas = new TextureAtlas();
                atlas.Add(Path.Combine(models, "tex_step_up_" + legacy + ".bin"), name => true);
                string japanese = Path.Combine(models, "tex_ja_step_up_" + legacy + ".bin");
                if (File.Exists(japanese)) atlas.Add(japanese, name => true);
                atlas.Add(Path.Combine(models, "tex_common_" + legacy + ".bin"), name => name.StartsWith("COM_NUM", StringComparison.OrdinalIgnoreCase));
                CharacterIds = new int[0];
                reEvolve = new ReEvolveData(root);
                return;
            }
            root = new Parser(File.ReadAllBytes(Path.Combine(product, "aep_x64/namecolor_10.bin"))).Read("top", -1, 0);
            if (root.Width != Width || root.Height != Height || root.Children == null || root.Children.Count != 1)
                throw new InvalidDataException(Texts.Get("badScene"));
            labels = root.Children[0].Labels;
            atlas = new TextureAtlas();
            string model = Path.Combine(product, "d3/model");
            atlas.Add(Path.Combine(model, "tex_namecolor_10.bin"), name => true);
            atlas.Add(Path.Combine(model, "tex_common_10.bin"), name => name.StartsWith("COM_NUM00G_", StringComparison.OrdinalIgnoreCase));
            foreach (string pack in Directory.GetFiles(model, "tex_mychara_*.bin"))
                atlas.Add(pack, name => Regex.IsMatch(name, @"^COM_MCHR\d+_(00|10)$", RegexOptions.IgnoreCase));
            var characterIds = new SortedSet<int>();
            foreach (string name in atlas.Names)
            {
                Match front = Regex.Match(name, @"^COM_MCHR(\d+)_00$", RegexOptions.IgnoreCase);
                int id;
                if (front.Success && Int32.TryParse(front.Groups[1].Value, out id) &&
                    atlas.Get(CharacterTexture(id) + "_10") != null)
                    characterIds.Add(id);
            }
            if (characterIds.Count == 0) throw new InvalidDataException(Texts.Get("badCharacters"));
            CharacterIds = characterIds.ToList().AsReadOnly();
            foreach (var key in new[] { "NAM_TEXT_SKILLUP_DM", "NAM_TEXT_SKILLUP_GF", "COM_NUM00G_00", "NAM_NAMECL_16", "NAM_BG" })
                if (atlas.Get(key) == null) throw new InvalidDataException(Texts.Format("missingTexture", key));
        }

        static string CharacterTexture(int id) { return "com_mchr" + id.ToString("00", CultureInfo.InvariantCulture); }

        public int Label(string name) { return labels[name]; }
        public int ChangeFrame { get { return Label("change00_end") - Label("in00"); } }
        public int OutStart(int holdFrames) { return IsStepUp ? StepUpIntroFrames + holdFrames : ChangeFrame + holdFrames; }
        public int Length(int holdFrames) { return OutStart(holdFrames) + (IsStepUp ? reEvolve.OutLength : Label("out00_end") - Label("out00") + 1); }

        public BitmapSource Frame(int frame, int stage, bool guitar, int holdFrames, int character)
        {
            return RenderFrame(frame, stage, guitar, holdFrames, character, false);
        }

        public BitmapSource PreviewFrame(int frame, int stage, bool guitar, int holdFrames, int character)
        {
            return RenderFrame(frame, stage, guitar, holdFrames, character, true);
        }

        BitmapSource RenderFrame(int frame, int stage, bool guitar, int holdFrames, int character, bool preview)
        {
            var layers = new List<FrameLayer>();
            if (IsStepUp) DrawReEvolve(layers, frame, stage, guitar, holdFrames, preview);
            else DrawModern(layers, frame, stage, guitar, holdFrames, character, preview);
            if (!preview) return FrameLayer.Render(layers, Width, Height);
            if (previewRenderer == null) previewRenderer = new PreviewRenderer();
            return previewRenderer.Render(layers);
        }

        void DrawModern(List<FrameLayer> layers, int frame, int stage, bool guitar, int holdFrames, int character, bool preview,
            Func<Node, bool> include = null)
        {
            int outFrame = OutStart(holdFrames);
            int timeline = Label("in00") + frame;
            if (frame >= outFrame) timeline = Label("out00") + Math.Min(frame - outFrame, Label("out00_end") - Label("out00"));
            else if (timeline > Label("loop01_end"))
                timeline = Label("loop01") + (timeline - Label("loop01")) % (Label("loop01_end") - Label("loop01") + 1);
            Draw(layers, Matrix3D.Identity, root.Children[0], timeline, frame, stage, guitar, CharacterTexture(character), 1, -1, 0xffffff,
                holdFrames, preview, null, include);
        }

        static double At(Curve curve, int frame, int axis, double fallback)
        {
            return curve == null ? fallback : curve.At(frame, axis);
        }
        static string GradeKind(int grade)
        {
            return grade == 16 ? "rainbow" : grade == 15 ? "gold" : grade == 14 ? "silver" : grade == 13 ? "bronze" : "normal";
        }
        static bool Pulse(int grade) { return grade >= 2 && grade <= 12 && grade % 2 == 0; }
        static uint Shade(uint rgb, double factor)
        {
            return ((uint)Math.Round((rgb >> 16) * factor) << 16)
                | ((uint)Math.Round(((rgb >> 8) & 255) * factor) << 8)
                | (uint)Math.Round((rgb & 255) * factor);
        }
        static uint Rainbow(int frame)
        {
            int p = frame % 180, rise = (p % 60) * 255 / 60, fall = 255 - rise;
            return p < 60 ? (uint)(0xff0000 | rise << 8 | fall) : p < 120 ?
                (uint)(fall << 16 | 0xff00 | rise) : (uint)(rise << 16 | fall << 8 | 255);
        }

        void Draw(List<FrameLayer> layers, Matrix3D parent, Node node, int parentFrame, int frame, int stage, bool guitar, string character,
            double alpha, int grade, uint inherited, int hold, bool preview, int? cutInFrame = null, Func<Node, bool> include = null)
        {
            if (include != null && node.Children == null && !include(node)) return;
            int t = parentFrame - node.Start;
            if (node.Kind == 1) t = t * 4096 / node.Stretch;
            if (cutInFrame.HasValue) t = cutInFrame.Value;
            int? independentFrame = IsStepUp ? reEvolve.IndependentFrame(node, frame, hold) : null;
            if (independentFrame.HasValue)
                t = independentFrame.Value;
            if (node.Loop && node.End > node.First && t >= node.End)
                t = node.First + (t - node.First) % (node.End - node.First);
            // Frame labels move playback, while the authored layer range still controls visibility.
            if ((!cutInFrame.HasValue && parentFrame < node.Start && !IsStepUp) || t < node.First || t >= node.End) return;
            string name = node.Name.ToLowerInvariant();
            string symbol = node.Symbol.ToLowerInvariant();
            if (IsStepUp && !reEvolve.Show(node, stage, guitar)) return;
            if (symbol == "nam_skl_all" && name.Length > 2 && name[2] == '-')
                grade = Math.Max(0, Math.Min(Colors.Length - 1, stage - 2 + (name[1] - '0')));
            if (name.StartsWith("nam_skl_", StringComparison.Ordinal) && node.Kind == 1 && grade >= 0 &&
                (name == "nam_skl_normal" || name == "nam_skl_rainbow" || name == "nam_skl_gold" ||
                 name == "nam_skl_silver" || name == "nam_skl_bronze") && name != "nam_skl_" + GradeKind(grade))
                return;
            if (name == "nam_bg_rainbow" && stage != 16) return;
            alpha *= Math.Max(0, Math.Min(1, At(node.Opacity, t, 0, 100) / 100));
            if (alpha < 0.002) return;
            uint rgb = inherited;
            int before = stage - 1;
            double pulse = (Math.Abs(frame % 50 / 50.0 - 0.5) + 0.5) * 0.4 + 0.6;
            if (name.StartsWith("bf00-nam_", StringComparison.Ordinal) && name != "bf00-nam_namecl_00.png")
                rgb = Shade(Colors[before], Pulse(before) ? pulse : 1);
            if (name.StartsWith("af00-nam_", StringComparison.Ordinal) && name != "af00-nam_namecl_00.png" ||
                name.StartsWith("nam_kuma_color", StringComparison.Ordinal))
                rgb = stage == 16 ? Rainbow(frame) : Shade(Colors[stage], Pulse(stage) ? pulse : 1);
            if (symbol == "nam_skl_color00.png" && grade >= 0) rgb = Colors[Math.Min(16, grade)];

            BitmapSource image = null;
            string texture = Path.GetFileNameWithoutExtension(symbol);
            if (IsStepUp) reEvolve.Appearance(node, frame, stage, ref texture, ref rgb, ref alpha);
            if (node.Kind == 0)
            {
                if (symbol == "nam_text_skillup.png") texture += guitar ? "_gf" : "_dm";
                else if (symbol == "com_mchr_dummy00.png") texture = character + (name == "bg-com_mchr_dummy00.png" ? "_10" : "_00");
                else if (symbol == "nam_namecl_00.png") texture = "nam_namecl_" + (name.StartsWith("bf", StringComparison.Ordinal) ? before : stage).ToString("00");
                else if (symbol == "com_num00g_00.png" && name.Length > 2 && name[2] == '-')
                {
                    int slot = name[1] - '0', raw = (500 + stage * 500) * 100;
                    texture = "com_num00g_" + (raw / SkillDivisors[slot] % 10).ToString("00");
                }
                else if (symbol == "nam_skl_grd00.png" && grade >= 0 && Pulse(grade)) texture = "nam_skl_grd01";
                image = atlas.Get(texture);
            }
            else if (IsStepUp && node.Kind == 2 && node.Width > 0 && node.Height > 0)
            {
                image = ReEvolveData.White;
                rgb = Multiply(rgb, node.Fill);
            }

            double w = image == null || node.Kind == 2 ? node.Width : image.PixelWidth;
            double h = image == null || node.Kind == 2 ? node.Height : image.PixelHeight;
            double ax = At(node.Anchor, t, 0, 50) * w / 100, ay = At(node.Anchor, t, 1, 50) * h / 100;
            if (node.Kind != 1) { ax -= w / 2; ay -= h / 2; }
            double x = At(node.Position, t, 0, 0), y = At(node.Position, t, 1, 0);
            var transform = Matrix3D.Identity;
            transform.Translate(new Vector3D(-ax, -ay, 0));
            transform.Scale(new Vector3D(At(node.Scale, t, 0, 100) / 100, At(node.Scale, t, 1, 100) / 100, 1));
            if (node.RotateZ != null) transform.Rotate(new Quaternion(new Vector3D(0, 0, 1), node.RotateZ.At(t, 0)));
            if (node.RotateY != null) transform.Rotate(new Quaternion(new Vector3D(0, 1, 0), -node.RotateY.At(t, 0)));
            if (node.RotateX != null) transform.Rotate(new Quaternion(new Vector3D(1, 0, 0), -node.RotateX.At(t, 0)));
            transform.Translate(new Vector3D(x, y, -At(node.Position, t, 2, 0)));
            transform.Append(parent);
            if (node.Children != null)
                foreach (Node child in node.Children)
                    Draw(layers, transform, child, t, frame, stage, guitar, character, alpha, grade, rgb, hold, preview, null, include);
            else if (image != null)
            {
                var plane = new Matrix(transform.M11, transform.M12, transform.M21, transform.M22, transform.OffsetX, transform.OffsetY);
                if (!preview) image = Tint(texture, image, rgb);
                layers.Add(new FrameLayer(image, new Rect(-w / 2, -h / 2, w, h), plane, alpha, node.Additive, rgb));
            }
        }

        BitmapSource Tint(string name, BitmapSource image, uint rgb)
        {
            if (rgb == 0xffffff) return image;
            string key = name + "/" + rgb.ToString("x6", CultureInfo.InvariantCulture);
            BitmapSource cached;
            if (tinted.TryGetValue(key, out cached)) return cached;
            int stride = image.PixelWidth * 4;
            var bytes = new byte[stride * image.PixelHeight];
            image.CopyPixels(bytes, stride, 0);
            for (int i = 0; i < bytes.Length; i += 4)
            {
                bytes[i] = (byte)(bytes[i] * (rgb & 255) / 255);
                bytes[i + 1] = (byte)(bytes[i + 1] * ((rgb >> 8) & 255) / 255);
                bytes[i + 2] = (byte)(bytes[i + 2] * (rgb >> 16) / 255);
            }
            if (tintBytes + bytes.Length > 128 * 1024 * 1024) { tinted.Clear(); tintBytes = 0; }
            cached = BitmapSource.Create(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Bgra32, null, bytes, stride);
            cached.Freeze(); tinted[key] = cached; tintBytes += bytes.Length;
            return cached;
        }
    }
}
