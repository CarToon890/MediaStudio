using System.IO;
using MediaStudio.Services;

// v1.3.0 regressions: unusable output folder at startup, shutdown cancellation, target-size compression.
public static class Release130Regression
{
    public static void RunStorageFallback(string root)
    {
        var appData = Path.Combine(root, "appdata-fallback");
        Directory.CreateDirectory(appData);
        // A drive letter that does not exist: pick one that is currently unused.
        var missing = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => $"{(char)c}:\\").First(d => !Directory.Exists(d));
        File.WriteAllText(Path.Combine(appData, "settings.json"),
            "{\"DownloadDirectory\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(missing, "Videos", "MediaStudio")) + "}");

        var settings = new SettingsService(appData);
        Check(settings.Settings.DownloadDirectory == AppSettings.DefaultDownloadDirectory, "Missing drive falls back to the Downloads folder");
        Check(Directory.Exists(settings.Settings.DownloadDirectory), "Fallback folder is created");
        Check(!string.IsNullOrEmpty(settings.StartupNotice) && settings.StartupNotice.Contains(missing), "Startup notice names the unusable folder");
        Check(new SettingsService(appData).StartupNotice is null, "Fallback is persisted so the notice is shown once");

        var healthy = Path.Combine(root, "appdata-healthy");
        Directory.CreateDirectory(healthy);
        var folder = Path.Combine(root, "chosen-output");
        File.WriteAllText(Path.Combine(healthy, "settings.json"), "{\"DownloadDirectory\":" + System.Text.Json.JsonSerializer.Serialize(folder) + "}");
        var untouched = new SettingsService(healthy);
        Check(untouched.StartupNotice is null && untouched.Settings.DownloadDirectory == folder && Directory.Exists(folder), "A usable folder is kept and created");

        File.WriteAllText(Path.Combine(healthy, "settings.json"), "{\"DownloadDirectory\":\"\"}");
        Check(new SettingsService(healthy).StartupNotice != null, "A blank saved folder falls back too");
        Console.WriteLine("PASS: unusable output folder falls back to Downloads with a notice");
    }

    public static async Task RunCompressionAsync(string root, string ffmpegPath, DependencyService dependency)
    {
        // Budget maths: audio and container overhead come out of the target, impossible targets are reported.
        var withAudio = CompressionBudget.Plan(10, 60, true);
        var silent = CompressionBudget.Plan(10, 60, false);
        Check(withAudio.Feasible && silent.Feasible && silent.VideoKbps - withAudio.VideoKbps is >= 120 and <= 130, "Audio bitrate is reserved only when the source has audio");
        Check(withAudio.VideoKbps * 1000d * 60 / 8 + 128_000d * 60 / 8 < CompressionBudget.TargetBytes(10), "Budgeted size stays under the target");
        Check(!CompressionBudget.Plan(5, 3 * 3600, true).Feasible && CompressionBudget.Plan(5, 3 * 3600, true).Message.Contains("เล็กเกินไป"), "Impossible target is reported");
        Check(!CompressionBudget.Plan(10, 0, true).Feasible, "Unknown duration is never guessed");
        Check(CompressionBudget.Tighten(1000, 12_000_000, 10, 60) is { } t && t < 1000, "Oversize result lowers the bitrate");
        Check(CompressionBudget.Tighten(60, 50_000_000, 10, 60) is null, "No bitrate can satisfy a hopeless overshoot");

        var work = Path.Combine(root, "compress");
        Directory.CreateDirectory(work);
        var ffmpeg = new FFmpegService(dependency);
        foreach (var audio in new[] { true, false })
        {
            // Noise is the worst case for rate control and overshoots a naive bitrate estimate.
            var source = Path.Combine(work, audio ? "noise-audio.mp4" : "noise-silent.mp4");
            var gen = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "nullsrc=size=640x360:rate=25,geq=random(1)*255:128:128" };
            if (audio) gen.AddRange(new[] { "-f", "lavfi", "-i", "sine=frequency=440" });
            gen.AddRange(new[] { "-t", "12", "-c:v", "libx264", "-crf", "10", "-pix_fmt", "yuv420p" });
            if (audio) gen.AddRange(new[] { "-c:a", "aac" });
            gen.Add(source);
            var info = new System.Diagnostics.ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var a in gen) info.ArgumentList.Add(a);
            using (var p = System.Diagnostics.Process.Start(info)!) { await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); Check(p.ExitCode == 0, "generate noise clip"); }

            foreach (var format in new[] { "MP4", "MKV" })
            {
                var output = Path.Combine(work, "out-" + format + audio);
                var item = new MediaStudio.Models.ConversionItem { SourceFilePath = source, TargetFormat = format, FileName = "n", CompressVideo = true, TargetSizeMb = 1 };
                var result = await ffmpeg.ConvertAsync(item, output, false);
                Check(result.Success, $"{format} audio={audio}: {item.StatusMessage}");
                var size = new FileInfo(item.OutputPath).Length;
                Check(size <= CompressionBudget.TargetBytes(1), $"{format} audio={audio}: {size} bytes is over the 1 MB target");
                Check(size > CompressionBudget.TargetBytes(1) / 4, $"{format} audio={audio}: {size} bytes wastes most of the budget");
            }
        }

        // Unknown length: report it instead of guessing one second.
        var unknown = new UnknownDurationFFmpeg(dependency);
        var blocked = new MediaStudio.Models.ConversionItem { SourceFilePath = Path.Combine(work, "noise-audio.mp4"), TargetFormat = "MP4", FileName = "n", CompressVideo = true, TargetSizeMb = 5 };
        var outFolder = Path.Combine(work, "unknown");
        var failed = await unknown.ConvertAsync(blocked, outFolder, false);
        Check(!failed.Success && blocked.Status == MediaStudio.Models.TaskState.Failed && blocked.StatusMessage.Contains("ความยาว"), "Unknown duration fails with a clear message: " + blocked.StatusMessage);
        Check(!Directory.Exists(outFolder) || Directory.GetFiles(outFolder).Length == 0, "No output is written when the length is unknown");
        var plain = new MediaStudio.Models.ConversionItem { SourceFilePath = Path.Combine(work, "noise-audio.mp4"), TargetFormat = "MP3", FileName = "n" };
        Check((await unknown.ConvertAsync(plain, outFolder, false)).Success, "Non-size jobs still run when the length is unknown: " + plain.StatusMessage);
        Console.WriteLine("PASS: target-size compression stays under the target (audio/silent, MP4/MKV) and unknown length is reported");
    }

    private sealed class UnknownDurationFFmpeg(DependencyService dependency) : FFmpegService(dependency)
    {
        public override Task<TimeSpan> GetDurationAsync(string inputFilePath, CancellationToken ct = default) => Task.FromResult(TimeSpan.Zero);
    }

    public static async Task RunShutdownAsync(string root, string ffmpegPath)
    {
        // Separate dependency/coordinator: the shutdown token is permanently cancelled by design.
        var dependency = new DependencyService();
        typeof(DependencyService).GetProperty(nameof(DependencyService.FFmpegPath))!.SetValue(dependency, ffmpegPath);
        typeof(DependencyService).GetProperty(nameof(DependencyService.YtDlpPath))!.SetValue(dependency, ffmpegPath);
        var ffmpeg = new FFmpegService(dependency);
        var work = Path.Combine(root, "shutdown");
        Directory.CreateDirectory(work);

        var source = Path.Combine(work, "long.mp4");
        var gen = new System.Diagnostics.ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-t", "90", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", source })
            gen.ArgumentList.Add(arg);
        using (var p = System.Diagnostics.Process.Start(gen)!) { await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); Check(p.ExitCode == 0, "generate long clip"); }

        var output = Path.Combine(work, "out");
        Directory.CreateDirectory(output);
        var item = new MediaStudio.Models.ConversionItem { SourceFilePath = source, TargetFormat = "MP4", FileName = "long.mp4" };
        Check(dependency.Operations.TryBeginWork(out var lease), "lease");
        Check(dependency.Operations.HasWorkers, "HasWorkers while a job runs");
        var job = Task.Run(async () => { using (lease) return await ffmpeg.ConvertAsync(item, output, false); });
        for (var i = 0; i < 200 && item.Progress <= 0; i++) await Task.Delay(50);
        Check(item.Progress > 0 && !job.IsCompleted, "conversion is running before shutdown");

        var stopped = await dependency.Operations.ShutdownAsync(TimeSpan.FromSeconds(20));
        Check(stopped && job.IsCompleted, "shutdown waits until the job stopped and released its lease");
        Check(item.Status == MediaStudio.Models.TaskState.Cancelled, "item reported as cancelled, was " + item.Status);
        Check(Directory.GetFiles(output).Length == 0, "partial output removed: " + string.Join(", ", Directory.GetFiles(output)));
        Check(!dependency.Operations.TryBeginWork(out _), "no new work after shutdown");
        Check(System.Diagnostics.Process.GetProcessesByName("ffmpeg").All(p => { try { return !string.Equals(p.MainModule?.FileName, ffmpegPath, StringComparison.OrdinalIgnoreCase) || p.HasExited; } catch { return true; } }), "ffmpeg process stopped");

        // A download cancelled by shutdown must not leave the downloaded original or staging folder behind.
        var downloads = Path.Combine(work, "downloads");
        var yt = new ShutdownYtDlp(dependency);
        var dl = new MediaStudio.Models.DownloadItem { Url = "https://example.invalid/v", IsAudioOnly = true, RequestedFileName = "clip", Quality = "MP3" };
        var result = await yt.DownloadAsync(dl, downloads, CancellationToken.None);
        Check(!result.Success && dl.Status == MediaStudio.Models.TaskState.Cancelled, "download cancelled by shutdown");
        Check(string.IsNullOrEmpty(dl.RetainedSourcePath), "no retained original on shutdown");
        Check(Directory.GetFileSystemEntries(downloads).Length == 0, "download folder is clean: " + string.Join(", ", Directory.GetFileSystemEntries(downloads)));
        Console.WriteLine("PASS: closing the app stops running jobs, deletes partial output and blocks new work");
    }

    private sealed class ShutdownYtDlp(DependencyService dependency) : YtDlpService(dependency)
    {
        protected override Task<MediaStudio.Models.MediaOperationResult> DownloadCoreAsync(MediaStudio.Models.DownloadItem item, string outputFolder, CancellationToken ct = default)
        {
            var file = Path.Combine(outputFolder, "clip.mp3");
            File.WriteAllText(file, "downloaded");
            return Task.FromResult(MediaStudio.Models.MediaOperationResult.Completed(file));
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
