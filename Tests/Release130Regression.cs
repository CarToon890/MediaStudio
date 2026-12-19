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

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
