using System.IO;
using MediaStudio.Models;
using MediaStudio.Services;
using MediaStudio.ViewModels;

static class ImprovementRegression
{
    public static async Task RunAsync(string root, string source, FFmpegService ffmpeg, DependencyService dependency)
    {
        var appData = Directory.CreateDirectory(Path.Combine(root, "improvement-appdata")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(root, "improvement-output")).FullName;
        await File.WriteAllTextAsync(Path.Combine(appData, "settings.json"),
            System.Text.Json.JsonSerializer.Serialize(new AppSettings { DownloadDirectory = output }));
        var settings = new SettingsService(appData);
        var workspace = new MediaWorkspace(Path.Combine(appData, "workspace.json"));

        // 1. AudioTrimmerViewModel: CanTrim must become true right after LoadFileAsync succeeds,
        // and RefreshOutputAvailability() must detect externally deleted output files.
        var audioVm = new AudioTrimmerViewModel(ffmpeg, settings, dependency, workspace);
        await audioVm.LoadFileAsync(source);
        Check(audioVm.HasLoadedFile, "AudioTrimmerViewModel.HasLoadedFile should be true after load");
        Check(audioVm.CanTrim, "AudioTrimmerViewModel.CanTrim should be true after load");
        await audioVm.StartTrimCommand.ExecuteAsync(null);
        Check(audioVm.HasOutput && File.Exists(audioVm.LastOutputPath), "AudioTrimmer output should exist after trim");
        File.Delete(audioVm.LastOutputPath);
        audioVm.RefreshOutputAvailability();
        Check(!audioVm.HasOutput, "AudioTrimmerViewModel.HasOutput should refresh to false when output is deleted");

        // 2. TrimmerViewModel: HasLastTrimmedPath checks File.Exists and RefreshOutputAvailability updates it.
        var trimmerVm = new TrimmerViewModel(ffmpeg, settings, dependency, workspace);
        await trimmerVm.LoadFileAsync(source);
        Check(trimmerVm.HasLoadedFile && trimmerVm.CanEdit, "TrimmerViewModel should be ready after load");
        trimmerVm.StartSeconds = 0;
        trimmerVm.EndSeconds = Math.Min(0.5, trimmerVm.TotalSeconds);
        await trimmerVm.StartTrimCommand.ExecuteAsync(null);
        Check(trimmerVm.HasLastTrimmedPath && File.Exists(trimmerVm.LastTrimmedPath), "Trimmer output should exist after trim");
        File.Delete(trimmerVm.LastTrimmedPath);
        trimmerVm.RefreshOutputAvailability();
        Check(!trimmerVm.HasLastTrimmedPath, "TrimmerViewModel.HasLastTrimmedPath should refresh to false when output is deleted");

        // 3. SettingsService: SaveSettings writes atomically without leaving .partial files.
        settings.Settings.LastVisitedTab = "Trimmer";
        settings.SaveSettings();
        Check(!Directory.EnumerateFiles(appData, "*.partial").Any(), "SaveSettings must not leave .partial files");
        var reloaded = new SettingsService(appData);
        Check(reloaded.Settings.LastVisitedTab == "Trimmer", "SaveSettings must persist updated settings");

        // 4. MediaWorkspace: PruneMissingFiles removes entries whose files were deleted externally.
        var tempFile = Path.Combine(root, "temp-asset.mp4");
        File.Copy(source, tempFile, true);
        var asset = workspace.Register(tempFile, "Test");
        Check(asset != null && workspace.Assets.Any(a => a.FilePath == Path.GetFullPath(tempFile)), "Asset should be registered");
        File.Delete(tempFile);
        var pruned = workspace.PruneMissingFiles();
        Check(pruned >= 1 && !workspace.Assets.Any(a => a.FilePath == Path.GetFullPath(tempFile)), "PruneMissingFiles should remove deleted asset");

        // 5. OperationCoordinator: HasActiveWork reflects active worker and maintenance leases.
        var coordinator = new OperationCoordinator();
        Check(!coordinator.HasActiveWork, "Coordinator should start idle");
        using (var work = coordinator.TryBeginWork(out var lease) ? lease : null)
        {
            Check(work != null && coordinator.HasActiveWork, "HasActiveWork should be true while work lease is active");
        }
        Check(!coordinator.HasActiveWork, "HasActiveWork should be false after work lease is disposed");

        // 6. FFmpegService: GetDurationAsync returns TimeSpan.Zero for missing file.
        var missingDuration = await ffmpeg.GetDurationAsync(Path.Combine(root, "does-not-exist.mp4"));
        Check(missingDuration == TimeSpan.Zero, "GetDurationAsync should return TimeSpan.Zero for missing file");

        Console.WriteLine("PASS: audio CanTrim readiness, stale output/workspace pruning, atomic SaveSettings and coordinator HasActiveWork");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
