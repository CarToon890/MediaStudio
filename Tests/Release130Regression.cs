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
