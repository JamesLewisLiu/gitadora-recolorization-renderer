using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using GfdmAudio;

namespace Gitadora.RecolorizationRenderer
{
    enum ExportMode { Auto, WindowsMp4, Avi }

    static class VideoExport
    {
        public static bool ValidSize(int width, int height)
        {
            return width >= 16 && height >= 16 && width <= 8192 && height <= 8192 && (width & 1) == 0 && (height & 1) == 0;
        }

        public static string FindFfmpeg()
        {
            string settings = SettingsPath;
            if (File.Exists(settings))
            {
                try
                {
                    string configured = File.ReadAllText(settings).Trim();
                    if (File.Exists(configured)) return configured;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            string[] directories = (AppDomain.CurrentDomain.BaseDirectory + ";" +
                Environment.GetEnvironmentVariable("PATH")).Split(';');
            foreach (string directory in directories)
            {
                string value = directory.Trim().Trim('"');
                if (String.IsNullOrEmpty(value)) continue;
                string candidate = Path.Combine(value, "ffmpeg.exe");
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            return String.Empty;
        }

        static string SettingsPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg-path.txt"); } }
        public static void SaveFfmpeg(string path) { File.WriteAllText(SettingsPath, path); }

        public static void Write(string ffmpeg, string path, AepScene scene, int stage, bool guitar, int hold, int character,
            Pcm audio, int width, int height, CancellationToken cancellation, Action<int, int> progress, ExportMode mode = ExportMode.Auto)
        {
            if (!ValidSize(width, height)) throw new ArgumentOutOfRangeException("width", Texts.Get("Width and height must be even numbers from 16 to 8192."));
            int frames = scene.Length(hold);
            if ((long)audio.Frames * AepScene.Fps != (long)frames * audio.Rate)
                throw new InvalidDataException(Texts.Get("Video and audio durations do not match."));
            string key = Guid.NewGuid().ToString("N");
            string extension = mode == ExportMode.Avi ? ".avi" : ".mp4";
            string temporary = path + "." + key + ".part" + extension;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (mode == ExportMode.Auto && File.Exists(ffmpeg))
                    WriteFfmpeg(ffmpeg, temporary, key, scene, stage, guitar, hold, character, audio, frames, width, height, cancellation, progress);
                else
                {
                    var render = new ExportFrames(frame => scene.Frame(frame, stage, guitar, hold, character), width, height);
                    if (mode == ExportMode.Avi)
                        AviExport.Write(temporary, frames, width, height, audio, render, cancellation, progress);
                    else
                        WindowsMp4.Write(temporary, frames, width, height, audio, render, cancellation, progress);
                }
                cancellation.ThrowIfCancellationRequested();
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        static void WriteFfmpeg(string ffmpeg, string temporary, string key, AepScene scene, int stage, bool guitar, int hold,
            int character, Pcm audio, int frames, int width, int height, CancellationToken cancellation, Action<int, int> progress)
        {
            string wavePath = Path.Combine(Path.GetTempPath(), "recolorization-renderer-" + key + ".wav");
            try
            {
                cancellation.ThrowIfCancellationRequested();
                audio.WriteWave(wavePath);
                string size = String.Format(CultureInfo.InvariantCulture, "{0}x{1}", width, height);
                bool useNvenc = SupportsNvenc(ffmpeg, size, cancellation);
                string codec = useNvenc ? "-c:v h264_nvenc -preset p4 -rc vbr -cq 19 -b:v 0" :
                    "-c:v libx264 -preset veryfast -crf 18";
                string source = String.Format(CultureInfo.InvariantCulture, "{0}x{1}", AepScene.Width, AepScene.Height);
                string filter = String.Format(CultureInfo.InvariantCulture,
                    "scale={0}:{1}:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos,pad={0}:{1}:(ow-iw)/2:(oh-ih)/2,setsar=1",
                    width, height);
                string args = "-f rawvideo -pixel_format bgra -video_size " + source + " -framerate " + AepScene.Fps +
                    " -i pipe:0 -i \"" + wavePath + "\" -map 0:v:0 -map 1:a:0 -vf " + filter + " " + codec +
                    " -pix_fmt yuv420p -c:a aac -b:a 256k -movflags +faststart -f mp4 \"" + temporary + "\"";
                var errors = new Queue<string>();
                using (var encoder = Start(ffmpeg, args, true, errors))
                using (cancellation.Register(() => Stop(encoder)))
                {
                    IOException pipeError = null;
                    try
                    {
                        int stride = AepScene.Width * 4;
                        var pixels = new byte[stride * AepScene.Height];
                        using (var input = encoder.StandardInput.BaseStream)
                        {
                            for (int frame = 0; frame < frames; frame++)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                scene.Frame(frame, stage, guitar, hold, character).CopyPixels(pixels, stride, 0);
                                input.Write(pixels, 0, pixels.Length);
                                if (frame % 6 == 0 || frame + 1 == frames) progress(frame + 1, frames);
                            }
                        }
                    }
                    catch (IOException error) { pipeError = error; }
                    finally
                    {
                        if (cancellation.IsCancellationRequested) Stop(encoder);
                    }
                    encoder.WaitForExit();
                    cancellation.ThrowIfCancellationRequested();
                    if (encoder.ExitCode != 0 || pipeError != null)
                    {
                        string detail = String.Join(Environment.NewLine, errors.ToArray());
                        if (detail.Length == 0 && pipeError != null) detail = pipeError.Message;
                        throw new IOException(Texts.Get("FFmpeg encoding failed.") + Environment.NewLine + detail, pipeError);
                    }
                }
            }
            finally { if (File.Exists(wavePath)) File.Delete(wavePath); }
        }

        static bool SupportsNvenc(string ffmpeg, string size, CancellationToken cancellation)
        {
            using (var probe = Start(ffmpeg, "-f lavfi -i color=black:s=" + size + ":r=60 -frames:v 1 -c:v h264_nvenc -f null NUL",
                false, new Queue<string>()))
            using (cancellation.Register(() => Stop(probe)))
            {
                if (!probe.WaitForExit(5000))
                {
                    Stop(probe);
                    probe.WaitForExit();
                }
                cancellation.ThrowIfCancellationRequested();
                return probe.ExitCode == 0;
            }
        }

        static Process Start(string path, string args, bool input, Queue<string> errors)
        {
            var process = new Process { StartInfo = new ProcessStartInfo(path, "-hide_banner -nostdin -loglevel error " + args) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = input, RedirectStandardError = true
            } };
            process.ErrorDataReceived += (sender, e) =>
            {
                if (String.IsNullOrEmpty(e.Data)) return;
                if (errors.Count == 8) errors.Dequeue();
                errors.Enqueue(e.Data);
            };
            try
            {
                process.Start();
                process.BeginErrorReadLine();
                return process;
            }
            catch { process.Dispose(); throw; }
        }

        static void Stop(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
}
