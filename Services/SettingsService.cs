using System;
using System.IO;
using System.Text.Json;

namespace MediaStudio.Services;

public class AppSettings
{
    public static string DefaultDownloadDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MediaStudio");
    public string DownloadDirectory { get; set; } = DefaultDownloadDirectory;
    public bool EnableHardwareAcceleration { get; set; } = true;
    public string PreferredVideoQuality { get; set; } = "1080p";
    public string PreferredAudioFormat { get; set; } = "MP3";
    /// <summary>Check for a newer yt-dlp at startup and install it into the user profile (no admin rights).</summary>
    public bool AutoUpdateYtDlp { get; set; } = true;
    /// <summary>"System" (follow Windows), "Light" or "Dark".</summary>
    public string ThemeMode { get; set; } = "System";
    /// <summary>When the window is activated and the clipboard holds a video link, offer to download it.</summary>
    public bool WatchClipboardLinks { get; set; } = true;
    public bool HasCompletedOnboarding { get; set; }
    public bool HasSeenEnginePrompt { get; set; }
    /// <summary>True once the one-time shortcut question was asked, whatever the answer was.</summary>
    public bool HasSeenShortcutPrompt { get; set; }
    public string LastVisitedTab { get; set; } = "Home";
}

public class SettingsService
{
    private readonly string _settingsFilePath;
    public AppSettings Settings { get; private set; }

    public event Action? OutputDirectoryChanged;

    /// <summary>Set when the saved output folder could not be used at startup and the default Downloads folder replaced it.</summary>
    public string? StartupNotice { get; private set; }

    public SettingsService() : this(null) { }

    public SettingsService(string? appDataDirectory)
    {
        var isolatedDirectory = appDataDirectory ?? Environment.GetEnvironmentVariable("MEDIASTUDIO_APPDATA_DIR");
        var appDataDir = !string.IsNullOrWhiteSpace(isolatedDirectory)
            ? isolatedDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaStudio");
        Directory.CreateDirectory(appDataDir);
        _settingsFilePath = Path.Combine(appDataDir, "settings.json");

        Settings = LoadSettings();
        EnsureDownloadDirectory();
    }

    // A saved folder on a drive that is gone (unplugged USB, disconnected network share) must never stop the app from opening.
    private void EnsureDownloadDirectory()
    {
        var configured = Settings.DownloadDirectory;
        if (TryPrepareDirectory(configured)) return;

        var fallback = AppSettings.DefaultDownloadDirectory;
        if (!TryPrepareDirectory(fallback))
            fallback = Path.Combine(Path.GetTempPath(), "MediaStudio");
        TryPrepareDirectory(fallback);
        Settings.DownloadDirectory = fallback;
        StartupNotice = string.IsNullOrWhiteSpace(configured)
            ? $"ไม่พบโฟลเดอร์บันทึกที่ตั้งไว้ จึงใช้โฟลเดอร์ {fallback} แทน เปลี่ยนได้ในหน้าตั้งค่า"
            : $"ไม่สามารถใช้โฟลเดอร์บันทึก \"{configured}\" ได้ (ไดรฟ์อาจถูกถอดออกหรือไม่มีสิทธิ์เข้าถึง) จึงใช้โฟลเดอร์ {fallback} แทน เปลี่ยนได้ในหน้าตั้งค่า";
        SaveSettings();
    }

    private static bool TryPrepareDirectory(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root) && !Directory.Exists(root)) return false;
            Directory.CreateDirectory(fullPath);
            var probe = Path.Combine(fullPath, ".mediastudio-write-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch { return false; }
    }

    private AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                var json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null) return loaded;
            }
        }
        catch { }

        return new AppSettings();
    }

    public bool TryChangeOutputDirectory(string path, out string error)
    {
        error = string.Empty;
        var previous = Settings.DownloadDirectory;
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!Directory.Exists(fullPath)) throw new DirectoryNotFoundException();
            var probe = Path.Combine(fullPath, ".mediastudio-write-" + Guid.NewGuid().ToString("N"));
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            Settings.DownloadDirectory = fullPath;
            WriteSettingsAtomically();
        }
        catch
        {
            Settings.DownloadDirectory = previous;
            error = "เปลี่ยนโฟลเดอร์ไม่ได้ ตรวจสอบสิทธิ์ พื้นที่ว่าง และไฟล์ตั้งค่าที่อาจถูกใช้งานอยู่ แล้วลองใหม่";
            return false;
        }
        OutputDirectoryChanged?.Invoke();
        return true;
    }

    public void SaveSettings()
    {
        try
        {
            WriteSettingsAtomically();
        }
        catch { }
    }

    private void WriteSettingsAtomically()
    {
        string? staging = null;
        try
        {
            var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
            staging = _settingsFilePath + "." + Guid.NewGuid().ToString("N") + ".partial";
            File.WriteAllText(staging, json);
            File.Move(staging, _settingsFilePath, overwrite: true);
        }
        finally
        {
            try { if (staging != null && File.Exists(staging)) File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
