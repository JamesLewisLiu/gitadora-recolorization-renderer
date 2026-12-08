using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GfdmAudio;

namespace Gitadora.RecolorizationRenderer
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 4 && args[0] == "--verify") return Verify(args[1], args[2], args[3] == "full");
            var app = new Application();
            using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("studio.xaml"))
            {
                var window = (Window)XamlReader.Load(xaml);
                new Studio(window, args.Length == 1 ? args[0] : null);
                return app.Run(window);
            }
        }

        static int Verify(string data, string output, bool full)
        {
            Directory.CreateDirectory(output);
            string log = Path.Combine(output, "verify.txt");
            try
            {
                var loaded = new Performance(data);
                int hold = loaded.Scene.IsStepUp ? (full ? 541 : 241) : (full ? 600 : Studio.ShortHold);
                int character = loaded.Scene.CharacterIds.Count == 0 ? -1 : loaded.Scene.CharacterIds[0];
                foreach (bool guitar in new[] { false, true })
                {
                    string part = guitar ? "GF" : "DM";
                    Pcm audio = loaded.Audio(guitar, hold);
                    audio.WriteWave(Path.Combine(output, part + ".wav"));
                    foreach (int stage in new[] { 1, 4, 13, 14, 15, 16 })
                    foreach (int frame in new[] { 30, 100, 180, 220, 260, 290, 395, 520 }.Where(f => f < loaded.Scene.Length(hold)))
                    {
                        var bitmap = loaded.Scene.Frame(frame, stage, guitar, hold, character);
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(bitmap));
                        using (var file = File.Create(Path.Combine(output, part + "-" + (500 + 500 * stage) + "-" + frame + ".png")))
                            png.Save(file);
                    }
                    if (full)
                        VideoExport.Write(VideoExport.FindFfmpeg(), Path.Combine(output, part + "-8500.mp4"),
                            loaded.Scene, 16, guitar, hold, character, audio,
                            loaded.IsM32007 ? 3840 : 1280, loaded.IsM32007 ? 2160 : 720, CancellationToken.None, (frame, total) => { });
                }
                File.WriteAllText(log, "OK");
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(log, error.ToString());
                return 1;
            }
        }
    }

    sealed class Studio
    {
        internal const int ShortHold = 360;
        readonly Window window;
        readonly Image preview;
        readonly TextBox gamePath, ffmpegPath, customWidth, customHeight;
        readonly ComboBox instrument, threshold, character, hold, resolution, exportFormat;
        readonly FrameworkElement customSize;
        readonly TextBlock status, time, change, outputInfo;
        readonly Slider scrub;
        readonly Button browse, chooseFfmpeg, play, restart, export, exportBackground;
        readonly WaveOutput audio = new WaveOutput();
        Performance performance;
        Pcm soundtrack;
        CancellationTokenSource exportCancellation;
        Task<string> backgroundJob;
        bool busy, syncing, playing;
        int frame, painted = -1;
        string statusKey = "selectData";
        object[] statusArgs = new object[0];

        public Studio(Window window, string startingPath)
        {
            this.window = window;
            Texts.Apply(window);
            preview = Find<Image>("Preview"); gamePath = Find<TextBox>("GamePath"); instrument = Find<ComboBox>("Instrument");
            threshold = Find<ComboBox>("Threshold"); character = Find<ComboBox>("Character"); hold = Find<ComboBox>("Hold");
            resolution = Find<ComboBox>("Resolution"); customSize = Find<FrameworkElement>("CustomSize");
            exportFormat = Find<ComboBox>("ExportFormat");
            customWidth = Find<TextBox>("CustomWidth"); customHeight = Find<TextBox>("CustomHeight");
            ffmpegPath = Find<TextBox>("FfmpegPath"); outputInfo = Find<TextBlock>("OutputInfo");
            chooseFfmpeg = Find<Button>("ChooseFfmpeg");
            status = Find<TextBlock>("Status");
            time = Find<TextBlock>("Time"); change = Find<TextBlock>("Change"); scrub = Find<Slider>("Scrub");
            browse = Find<Button>("Browse"); play = Find<Button>("Play"); restart = Find<Button>("Restart"); export = Find<Button>("Export");
            exportBackground = Find<Button>("ExportBackground");
            for (int n = 1000; n <= 8500; n += 500) threshold.Items.Add(n.ToString("0.00"));
            threshold.SelectedIndex = 0;
            browse.Click += (sender, e) => Browse();
            var language = Find<Button>("Language");
            language.Click += (sender, e) => OpenLanguages(language);
            chooseFfmpeg.Click += (sender, e) => BrowseFfmpeg();
            play.Click += (sender, e) => Toggle();
            restart.Click += (sender, e) => { Pause(); SetFrame(0); Start(); };
            export.Click += (sender, e) => Export();
            exportBackground.Click += (sender, e) => ExportRainbowBackground();
            instrument.SelectionChanged += (sender, e) => Refresh(true);
            threshold.SelectionChanged += (sender, e) => Refresh(false);
            character.SelectionChanged += (sender, e) =>
            {
                if (busy || performance == null || character.SelectedIndex < 0) return;
                painted = -1;
                SetFrame(frame);
            };
            hold.SelectionChanged += (sender, e) => Refresh(true);
            resolution.SelectionChanged += (sender, e) => UpdateControls();
            exportFormat.SelectionChanged += (sender, e) => UpdateControls();
            customWidth.TextChanged += (sender, e) => UpdateControls();
            customHeight.TextChanged += (sender, e) => UpdateControls();
            ffmpegPath.Text = VideoExport.FindFfmpeg();
            SetStatus("selectData");
            UpdateControls();
            scrub.ValueChanged += (sender, e) =>
            {
                if (syncing || performance == null) return;
                Pause();
                SetFrame((int)scrub.Value);
            };
            window.Closing += (sender, e) =>
            {
                if (backgroundJob != null && !backgroundJob.IsCompleted) e.Cancel = true;
                if (exportCancellation != null)
                {
                    e.Cancel = true;
                    exportCancellation.Cancel();
                    SetStatus("cancellingExport");
                }
            };
            window.Closed += (sender, e) => { CompositionTarget.Rendering -= Tick; audio.Dispose(); };
            if (!String.IsNullOrWhiteSpace(startingPath))
                window.Loaded += (sender, e) => Load(startingPath);
        }

        T Find<T>(string name) where T : class { return (T)window.FindName(name); }
        int Stage { get { return threshold.SelectedIndex + 1; } }
        int Skill { get { return 500 + 500 * Stage; } }
        bool Guitar { get { return instrument.SelectedIndex == 1; } }
        int CharacterId { get { return character.SelectedIndex < 0 ? -1 : performance.Scene.CharacterIds[character.SelectedIndex]; } }
        int HoldFrames
        {
            get
            {
                return performance != null && performance.Scene.IsStepUp ?
                    (hold.SelectedIndex == 1 ? 541 : 241) : (hold.SelectedIndex == 1 ? 600 : ShortHold);
            }
        }
        int LastFrame { get { return performance.Scene.Length(HoldFrames) - 1; } }

        void SetStatus(string key, params object[] args)
        {
            statusKey = key;
            statusArgs = args;
            status.Text = Texts.Format(key, args);
        }

        void OpenLanguages(Button button)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                Style = (Style)window.FindResource("LanguageMenu"), Foreground = window.Foreground,
                FontFamily = window.FontFamily, Language = window.Language };
            for (int index = 0; index < Texts.LanguageNames.Length; index++)
            {
                int language = index;
                var option = new MenuItem { Header = Texts.LanguageNames[index], IsCheckable = true, IsChecked = index == Texts.Current };
                option.Click += (sender, e) =>
                {
                    bool saved = Texts.Select(language, window);
                    if (performance != null)
                        for (int item = 0; item < character.Items.Count; item++)
                            ((ComboBoxItem)character.Items[item]).Content = Texts.Format("characterNumber", performance.Scene.CharacterIds[item]);
                    play.Content = Texts.Get(playing ? "pause" : "play");
                    if (saved) SetStatus(statusKey, statusArgs);
                    else SetStatus("languageSession");
                    UpdateControls();
                };
                menu.Items.Add(option);
            }
            button.ContextMenu = menu;
            menu.IsOpen = true;
        }

        void Browse()
        {
            try
            {
                string selected = FolderPicker.Show(new WindowInteropHelper(window).Handle, gamePath.Text);
                if (selected != null) Load(selected);
            }
            catch (COMException error) { SetStatus("folderFailed", error.Message); }
        }

        void BrowseFfmpeg()
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = Texts.Get("ffmpegFilter"),
                CheckFileExists = true, FileName = Path.GetFileName(ffmpegPath.Text) };
            if (File.Exists(ffmpegPath.Text)) picker.InitialDirectory = Path.GetDirectoryName(ffmpegPath.Text);
            if (picker.ShowDialog(window) != true) return;
            ffmpegPath.Text = picker.FileName;
            UpdateControls();
            try { VideoExport.SaveFfmpeg(picker.FileName); }
            catch (IOException) { SetStatus("ffmpegSession"); }
            catch (UnauthorizedAccessException) { SetStatus("ffmpegSession"); }
        }

        async void Load(string path)
        {
            if (busy) return;
            Pause(); busy = true; UpdateControls();
            SetStatus("loading");
            try
            {
                bool guitar = Guitar; bool full = hold.SelectedIndex == 1;
                var result = await Task.Run(() =>
                {
                    var candidate = new Performance(path);
                    int holdFrames = candidate.Scene.IsStepUp ? 541 : (full ? 600 : ShortHold);
                    return Tuple.Create(candidate, candidate.Audio(guitar, holdFrames));
                });
                int previous = performance == null ? -1 : CharacterId;
                performance = result.Item1; soundtrack = result.Item2;
                if (performance.Scene.IsStepUp) hold.SelectedIndex = 1;
                resolution.SelectedIndex = performance.IsM32007 ? 2 : 0;
                character.Items.Clear();
                foreach (int id in performance.Scene.CharacterIds) character.Items.Add(new ComboBoxItem { Content = Texts.Format("characterNumber", id) });
                if (character.Items.Count > 0)
                    character.SelectedIndex = Math.Max(0, performance.Scene.CharacterIds.IndexOf(previous));
                audio.Load(soundtrack); audio.SetVolume(100);
                gamePath.Text = path; painted = -1;
                SetFrame(0); SetStatus("loaded", performance.Release);
                busy = false; UpdateControls(); Start();
            }
            catch (Exception error) { SetStatus("loadFailed", error.Message); }
            finally { busy = false; UpdateControls(); }
        }

        void Refresh(bool rebuildAudio)
        {
            if (performance == null || busy) return;
            Pause();
            try
            {
                if (rebuildAudio)
                {
                    soundtrack = performance.Audio(Guitar, HoldFrames);
                    audio.Load(soundtrack); audio.SetVolume(100);
                }
                painted = -1; SetFrame(0); Start();
            }
            catch (Exception error)
            {
                soundtrack = null;
                SetStatus("soundFailed", error.Message);
                UpdateControls();
            }
        }

        void SetFrame(int value)
        {
            int last = LastFrame;
            frame = Math.Max(0, Math.Min(last, value));
            if (painted == frame) return;
            syncing = true;
            scrub.Maximum = last;
            scrub.Value = frame;
            syncing = false;
            time.Text = FormatTime(frame) + " / " + FormatTime(last + 1);
            change.Text = (Skill - 0.01).ToString("0.00") + " → " + Skill.ToString("0.00");
            var bitmap = performance.Scene.PreviewFrame(frame, Stage, Guitar, HoldFrames, CharacterId);
            if (!ReferenceEquals(preview.Source, bitmap)) preview.Source = bitmap;
            painted = frame;
        }

        static string FormatTime(int value)
        {
            return TimeSpan.FromSeconds(value / 60.0).ToString(@"mm\:ss\.fff");
        }

        void Toggle()
        {
            if (playing) { Pause(); return; }
            if (frame == LastFrame) SetFrame(0);
            Start();
        }

        void Start()
        {
            if (busy || playing || soundtrack == null) return;
            try
            {
                audio.Start(frame * (soundtrack.Rate / AepScene.Fps), false);
                playing = true; play.Content = Texts.Get("pause");
                CompositionTarget.Rendering += Tick;
            }
            catch (Exception error) { SetStatus("audioDeviceFailed", error.Message); }
        }

        void Pause()
        {
            CompositionTarget.Rendering -= Tick;
            if (playing) audio.Pause(true);
            playing = false;
            play.Content = Texts.Get("play");
        }

        void Tick(object sender, EventArgs e)
        {
            if (audio.Finished) { SetFrame(LastFrame); Pause(); }
            else SetFrame(audio.Position / (soundtrack.Rate / AepScene.Fps));
        }

        void UpdateControls()
        {
            bool ready = performance != null && soundtrack != null && !busy;
            browse.IsEnabled = instrument.IsEnabled = threshold.IsEnabled = hold.IsEnabled = !busy;
            character.IsEnabled = performance != null && character.Items.Count > 0 && !busy;
            play.IsEnabled = restart.IsEnabled = scrub.IsEnabled = ready;
            chooseFfmpeg.IsEnabled = resolution.IsEnabled = customSize.IsEnabled = exportFormat.IsEnabled = !busy;
            customSize.Visibility = resolution.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            int width, height;
            bool valid = OutputSize(out width, out height);
            ExportMode mode = (ExportMode)exportFormat.SelectedIndex;
            string encoder = mode == ExportMode.Avi ? "aviEncoder" :
                mode == ExportMode.Auto && File.Exists(ffmpegPath.Text) ? "ffmpegEncoder" : "windowsEncoder";
            outputInfo.Text = valid ? Texts.Format("exportInfo", width, height, Texts.Get(encoder)) :
                Texts.Get("Width and height must be even numbers from 16 to 8192.");
            export.IsEnabled = (ready && valid) || exportCancellation != null;
            exportBackground.IsEnabled = performance != null && valid && !busy;
            export.Content = Texts.Get(exportCancellation != null ? "cancelExport" : mode == ExportMode.Avi ? "exportAvi" : "exportMp4");
        }

        bool OutputSize(out int width, out int height)
        {
            if (resolution.SelectedIndex == 3)
            {
                bool widthOk = Int32.TryParse(customWidth.Text, out width);
                bool heightOk = Int32.TryParse(customHeight.Text, out height);
                return widthOk && heightOk && VideoExport.ValidSize(width, height);
            }
            height = resolution.SelectedIndex == 2 ? 2160 : resolution.SelectedIndex == 1 ? 1080 : 720;
            width = height * 16 / 9;
            return true;
        }

        async void ExportRainbowBackground()
        {
            int width, height;
            if (busy || performance == null || !OutputSize(out width, out height)) return;
            try
            {
                var owner = new WindowInteropHelper(window);
                string folder = FolderPicker.Show(owner.Handle, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    "saveRainbowFolder", "folderChoose");
                if (folder == null) return;

                Pause();
                busy = true;
                UpdateControls();
                SetStatus("exportingRainbowBackground");
                var loaded = performance;
                backgroundJob = RenderOnSta(() => BackgroundExport.Write(folder, loaded, width, height));
                SetStatus("exported", await backgroundJob);
            }
            catch (Exception error) { SetStatus("exportFailed", error.Message); }
            finally { backgroundJob = null; busy = false; UpdateControls(); }
        }

        static Task<T> RenderOnSta<T>(Func<T> render)
        {
            var work = new TaskCompletionSource<T>();
            var worker = new Thread(() =>
            {
                try { work.SetResult(render()); }
                catch (Exception error) { work.SetException(error); }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return work.Task;
        }

        async void Export()
        {
            if (exportCancellation != null) { exportCancellation.Cancel(); return; }
            int width, height;
            string ffmpeg = ffmpegPath.Text;
            if (!OutputSize(out width, out height)) { UpdateControls(); return; }
            ExportMode mode = (ExportMode)exportFormat.SelectedIndex;
            bool avi = mode == ExportMode.Avi;
            string extension = avi ? ".avi" : ".mp4";
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = Texts.Get(avi ? "aviFilter" : "mp4Filter"),
                Title = Texts.Get("saveVideo"), DefaultExt = extension, AddExtension = true,
                FileName = (Guitar ? "GF" : "DM") + "-Skill-" + Skill + "-" + width + "x" + height + extension };
            if (dialog.ShowDialog(window) != true) return;
            if (!String.Equals(Path.GetExtension(dialog.FileName), extension, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("extensionRequired", extension);
                return;
            }
            Pause(); busy = true;
            var job = new CancellationTokenSource();
            exportCancellation = job; UpdateControls();
            string path = dialog.FileName;
            var scene = performance.Scene; var wave = soundtrack;
            int stage = Stage, holdFrames = HoldFrames, characterId = CharacterId; bool guitar = Guitar;
            var cancellation = job.Token;
            SetStatus("exportingFile", Path.GetFileName(path));
            try
            {
                await RenderOnSta(() =>
                {
                    VideoExport.Write(ffmpeg, path, scene, stage, guitar, holdFrames, characterId, wave, width, height, cancellation, (done, total) =>
                        window.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ReferenceEquals(exportCancellation, job) && !cancellation.IsCancellationRequested) SetStatus("exportProgress", done, total);
                        })), mode);
                    return true;
                });
                SetStatus("exported", path);
            }
            catch (OperationCanceledException) { SetStatus("exportCancelled"); }
            catch (Exception error) { SetStatus("exportFailed", error.Message); }
            finally { job.Dispose(); exportCancellation = null; busy = false; UpdateControls(); }
        }
    }
}
