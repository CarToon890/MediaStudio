using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaStudio.Models;

namespace MediaStudio.Services;

/// <summary>One finished download. Kept so the user can find, reopen or repeat it after the queue is gone.</summary>
public sealed class DownloadHistoryEntry : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string Quality { get; set; } = string.Empty;
    public bool IsAudioOnly { get; set; }
    public long SizeBytes { get; set; }
    public DateTime CompletedAt { get; set; } = DateTime.Now;

    /// <summary>Heading under which an entry is listed: today, yesterday, this week (last 7 days) or older.</summary>
    public static string DateGroupOf(DateTime completed, DateTime now)
    {
        var days = (now.Date - completed.Date).Days;
        return days <= 0 ? "วันนี้" : days == 1 ? "เมื่อวาน" : days < 7 ? "สัปดาห์นี้" : "เก่ากว่า";
    }

    private bool _fileExists = true;
    [JsonIgnore] public bool FileExists { get => _fileExists; set { if (SetProperty(ref _fileExists, value)) OnPropertyChanged(nameof(MissingNote)); } }
    [JsonIgnore] public string MissingNote => FileExists ? string.Empty : "ไฟล์ไม่อยู่ในเครื่องแล้ว (ย้ายหรือลบ) — ยังกด \"โหลดอีกครั้ง\" ได้";
    [JsonIgnore] public string DateGroup => DateGroupOf(CompletedAt, DateTime.Now);
    [JsonIgnore] public string KindLabel => IsAudioOnly ? "เสียง" : "วิดีโอ";
    [JsonIgnore] public string CompletedAtText => CompletedAt.ToString("dd/MM/yyyy HH:mm");
    [JsonIgnore] public string SizeText => SizeBytes <= 0 ? string.Empty : SizeBytes >= 1L << 30 ? $"{SizeBytes / (double)(1L << 30):F2} GB" : $"{SizeBytes / (double)(1L << 20):F1} MB";
    [JsonIgnore] public string Detail => string.Join("  |  ", new[] { KindLabel, Quality, SizeText, CompletedAtText }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

public sealed class DownloadHistoryService : ObservableObject
{
    public const int MaxEntries = 200;
    private readonly string? _path;
    private bool _unreadable;
    private string _warning = string.Empty;

    public ObservableCollection<DownloadHistoryEntry> Entries { get; } = new();
    public string Warning { get => _warning; private set { if (SetProperty(ref _warning, value)) OnPropertyChanged(nameof(HasWarning)); } }
    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    /// <summary>With no path the history lives in %APPDATA%\MediaStudio (or MEDIASTUDIO_APPDATA_DIR); <paramref name="persist"/> false keeps it in memory only.</summary>
    public DownloadHistoryService(string? historyPath = null, bool persist = true)
    {
        if (!persist) return;
        if (string.IsNullOrWhiteSpace(historyPath))
        {
            var appData = Environment.GetEnvironmentVariable("MEDIASTUDIO_APPDATA_DIR");
            if (string.IsNullOrWhiteSpace(appData)) appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaStudio");
            historyPath = Path.Combine(appData, "download-history.json");
        }
        _path = historyPath;
        Load();
    }

    public DownloadHistoryEntry Add(DownloadItem item, string outputPath)
    {
        long size = 0;
        try { size = new FileInfo(outputPath).Length; } catch { }
        var entry = new DownloadHistoryEntry
        {
            Title = string.IsNullOrWhiteSpace(item.Title) ? Path.GetFileNameWithoutExtension(outputPath) : item.Title,
            Url = item.Url, FilePath = Path.GetFullPath(outputPath), Quality = item.IsAudioOnly ? string.Empty : item.Quality,
            IsAudioOnly = item.IsAudioOnly, SizeBytes = size, CompletedAt = DateTime.Now
        };
        // The same file downloaded again replaces its older record instead of listing twice.
        foreach (var old in Entries.Where(x => string.Equals(x.FilePath, entry.FilePath, StringComparison.OrdinalIgnoreCase)).ToList()) Entries.Remove(old);
        Entries.Insert(0, entry);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(Entries.Count - 1);
        Save();
        return entry;
    }

    public void Remove(DownloadHistoryEntry? entry) { if (entry != null && Entries.Remove(entry)) Save(); }
    public void Clear() { if (Entries.Count == 0) return; Entries.Clear(); Save(); }
    public void RefreshFileState() { foreach (var e in Entries) e.FileExists = File.Exists(e.FilePath); }

    private void Load()
    {
        if (_path == null) return;
        try
        {
            var items = JsonSerializer.Deserialize<List<DownloadHistoryEntry>>(File.ReadAllText(_path)) ?? throw new JsonException("empty");
            foreach (var e in items.Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Url)).Take(MaxEntries)) { e.FileExists = File.Exists(e.FilePath); Entries.Add(e); }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception)
        {
            _unreadable = true; // never overwrite a history file we could not read
            Warning = "อ่านประวัติดาวน์โหลดไม่ได้ (ไฟล์เสียหายหรือเข้าถึงไม่ได้) เก็บไฟล์เดิมไว้แล้ว รายการใหม่จะยังไม่ถูกบันทึก";
        }
    }

    private void Save()
    {
        if (_path == null || _unreadable) return;
        string? temp = null;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path))!;
            Directory.CreateDirectory(dir);
            temp = Path.Combine(dir, $"download-history-{Guid.NewGuid():N}.partial");
            File.WriteAllText(temp, JsonSerializer.Serialize(Entries, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
            Warning = string.Empty;
        }
        catch (Exception) { Warning = "บันทึกประวัติดาวน์โหลดไม่ได้ ตรวจสอบสิทธิ์หรือพื้นที่จัดเก็บ ไฟล์ที่ดาวน์โหลดยังใช้งานได้ตามปกติ"; }
        finally { try { if (temp != null && File.Exists(temp)) File.Delete(temp); } catch { } }
    }
}
