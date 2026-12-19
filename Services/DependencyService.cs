using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;

namespace MediaStudio.Services;

public enum EngineSetupMode
{
    InstallMissing,
    RefreshAll
}

public sealed record YtDlpUpdateInfo(string Current, string Latest, string Url, string Hash)
{
    public bool IsNewer => DependencyService.IsNewerVersion(Latest, Current);
}

public class DependencyService
{
    public OperationCoordinator Operations { get; } = new();
    private readonly string _binDirectory;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    public bool IsBusy => _semaphore.CurrentCount == 0;

    public string YtDlpPath { get; private set; } = string.Empty;
    public string FFmpegPath { get; private set; } = string.Empty;
    public bool IsReady => File.Exists(YtDlpPath) && File.Exists(FFmpegPath);

    public event Action<string, double>? DownloadProgressChanged;
    public event Action? AvailabilityChanged;

    /// <summary>Where an automatically updated yt-dlp lives: per-user, so no administrator rights are needed.</summary>
    public string UserEngineDirectory { get; }

    public DependencyService(HttpClient? httpClient = null, string? userEngineDirectory = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        if (httpClient is null) _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MediaStudio/1.0 (Windows NT 10.0; Win64; x64)");
        var isolated = Environment.GetEnvironmentVariable("MEDIASTUDIO_APPDATA_DIR");
        UserEngineDirectory = userEngineDirectory ?? Path.Combine(
            string.IsNullOrWhiteSpace(isolated) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaStudio") : isolated, "engines");

        _binDirectory = ResolveBinDirectory();

        YtDlpPath = Path.Combine(_binDirectory, "yt-dlp.exe");
        FFmpegPath = Path.Combine(_binDirectory, "ffmpeg.exe");

        // Check if existing in PATH or local
        if (!File.Exists(YtDlpPath))
        {
            var pathYt = FindInPath("yt-dlp.exe");
            if (!string.IsNullOrEmpty(pathYt)) YtDlpPath = pathYt;
        }

        if (!File.Exists(FFmpegPath))
        {
            var pathFf = FindInPath("ffmpeg.exe");
            if (!string.IsNullOrEmpty(pathFf)) FFmpegPath = pathFf;
        }

        // A yt-dlp installed by the automatic updater is only ever written after its checksum was verified.
        var updated = Path.Combine(UserEngineDirectory, "yt-dlp.exe");
        if (File.Exists(updated)) YtDlpPath = updated;
    }

    protected virtual string ValidationArgument => "--version";

    public static bool IsNewerVersion(string latest, string current)
    {
        if (string.IsNullOrWhiteSpace(latest)) return false;
        if (string.IsNullOrWhiteSpace(current)) return true; // current engine cannot report a version: replace it
        static int[] Parts(string v) => v.Trim().TrimStart('v').Split('.', '-', '+').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
        var a = Parts(latest); var b = Parts(current);
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0; var y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }

    protected virtual async Task<string?> ReadYtDlpVersionAsync(string path, CancellationToken ct)
    {
        try
        {
            var output = new System.Text.StringBuilder();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            var result = await Cli.Wrap(path).WithArguments("--version").WithValidation(CommandResultValidation.None)
                .WithStandardOutputPipe(PipeTarget.ToStringBuilder(output)).ExecuteAsync(linked.Token);
            var line = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return result.ExitCode == 0 && !string.IsNullOrEmpty(line) ? line : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Compares the installed yt-dlp with the latest GitHub release. Null when yt-dlp is not installed.</summary>
    public async Task<YtDlpUpdateInfo?> CheckYtDlpUpdateAsync(CancellationToken ct = default)
    {
        if (!File.Exists(YtDlpPath)) return null;
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(ct, Operations.ShutdownToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token, timeout.Token);
        var current = await ReadYtDlpVersionAsync(YtDlpPath, linked.Token) ?? "";
        var release = await EngineIntegrity.ResolveReleaseAsync(_httpClient, "yt-dlp/yt-dlp", "yt-dlp.exe", linked.Token);
        return new YtDlpUpdateInfo(current, release.Tag, release.Url, release.Hash);
    }

    /// <summary>
    /// Downloads yt-dlp into a staging folder, checks its SHA-256 and that it starts, then swaps it into the user's engine folder.
    /// Returns false (nothing changed) when tools are busy; the swap needs exclusive access.
    /// </summary>
    public async Task<bool> InstallYtDlpUpdateAsync(YtDlpUpdateInfo update, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(update.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com"
            || !uri.AbsolutePath.StartsWith("/yt-dlp/yt-dlp/releases/download/", StringComparison.Ordinal)
            || update.Hash.Length != 64 || !update.Hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("แหล่งดาวน์โหลด yt-dlp ไม่ถูกต้อง");
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(ct, Operations.ShutdownToken);
        ct = shutdown.Token;
        await _semaphore.WaitAsync(ct);
        string? staging = null;
        try
        {
            Directory.CreateDirectory(UserEngineDirectory);
            staging = Path.Combine(UserEngineDirectory, ".update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var staged = Path.Combine(staging, "yt-dlp.exe");
            await DownloadFileCoreAsync(update.Url, staged, "yt-dlp", ct, silent: true);
            await EngineIntegrity.VerifyAsync(staged, update.Hash, ct);
            if (!await ValidateExecutableAsync(staged, ValidationArgument, ct))
                throw new InvalidDataException("yt-dlp ที่ดาวน์โหลดไม่สามารถเริ่มทำงานได้");

            if (!Operations.TryBeginMaintenance(out var lease)) return false;
            using (lease)
            {
                var target = Path.Combine(UserEngineDirectory, "yt-dlp.exe");
                var backup = target + ".backup." + Guid.NewGuid().ToString("N");
                var hadTarget = File.Exists(target);
                try
                {
                    if (hadTarget) File.Move(target, backup);
                    File.Move(staged, target);
                }
                catch
                {
                    TryDelete(target);
                    if (hadTarget && File.Exists(backup)) File.Move(backup, target);
                    throw;
                }
                TryDelete(backup);
                YtDlpPath = target;
            }
            AvailabilityChanged?.Invoke();
            return true;
        }
        finally
        {
            _semaphore.Release();
            try { if (staging != null && Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        }
    }

    // The folder next to the executable may be read-only or on a drive that is gone; the app must still start.
    private static string ResolveBinDirectory()
    {
        var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
        try { Directory.CreateDirectory(local); return local; }
        catch { }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MediaStudio", "bin");
        try { Directory.CreateDirectory(fallback); } catch { }
        return fallback;
    }

    public async Task<bool> EnsureDependenciesAsync(IProgress<string>? progress = null, CancellationToken ct = default,
        EngineSetupMode mode = EngineSetupMode.InstallMissing)
    {
        using var shutdownLink = CancellationTokenSource.CreateLinkedTokenSource(ct, Operations.ShutdownToken);
        ct = shutdownLink.Token;
        await _semaphore.WaitAsync(ct);
        try
        {
            if (mode == EngineSetupMode.RefreshAll)
                return await RefreshAllAsync(progress, ct);

            // 1. Ensure yt-dlp
            if (!File.Exists(YtDlpPath))
            {
                progress?.Report("กำลังดาวน์โหลดเอนจิน yt-dlp...");
                var targetPath = Path.Combine(_binDirectory, "yt-dlp.exe");
                await DownloadVerifiedEngineAsync("yt-dlp/yt-dlp", "yt-dlp.exe", targetPath, "yt-dlp", ct);
                YtDlpPath = targetPath;
            }

            // 2. Ensure ffmpeg
            if (!File.Exists(FFmpegPath))
            {
                progress?.Report("กำลังดาวน์โหลดเอนจิน FFmpeg...");
                var tempZip = Path.Combine(_binDirectory, "ffmpeg_temp.zip");
                await DownloadVerifiedEngineAsync("yt-dlp/FFmpeg-Builds", "ffmpeg-master-latest-win64-gpl.zip", tempZip, "FFmpeg", ct);

                progress?.Report("กำลังแตกไฟล์ FFmpeg...");
                using (var archive = ZipFile.OpenRead(tempZip))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            var targetFf = Path.Combine(_binDirectory, "ffmpeg.exe");
                            var partialFf = targetFf + "." + Guid.NewGuid().ToString("N") + ".partial";
                            try
                            {
                                entry.ExtractToFile(partialFf);
                                ct.ThrowIfCancellationRequested();
                                File.Move(partialFf, targetFf, true);
                            }
                            finally
                            {
                                if (File.Exists(partialFf)) File.Delete(partialFf);
                            }
                            FFmpegPath = targetFf;
                            break;
                        }
                    }
                }

                if (File.Exists(tempZip)) File.Delete(tempZip);
            }

            progress?.Report("เอนจินพร้อมใช้งานเรียบร้อยแล้ว");
            AvailabilityChanged?.Invoke();
            return IsReady;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            progress?.Report($"เกิดข้อผิดพลาดในการโหลดเอนจิน: {ex.Message}");
            return false;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private async Task<bool> RefreshAllAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var stagingDirectory = Path.Combine(_binDirectory, ".engine-update-" + Guid.NewGuid().ToString("N"));
        var stagedYtDlp = Path.Combine(stagingDirectory, "yt-dlp.exe");
        var stagedZip = Path.Combine(stagingDirectory, "ffmpeg.zip");
        var stagedFfmpeg = Path.Combine(stagingDirectory, "ffmpeg.exe");
        var localYtDlp = Path.Combine(_binDirectory, "yt-dlp.exe");
        var localFfmpeg = Path.Combine(_binDirectory, "ffmpeg.exe");
        Directory.CreateDirectory(stagingDirectory);
        try
        {
            progress?.Report("กำลังดาวน์โหลด yt-dlp รุ่นล่าสุด...");
            await DownloadVerifiedEngineAsync("yt-dlp/yt-dlp", "yt-dlp.exe", stagedYtDlp, "yt-dlp", ct);
            progress?.Report("กำลังดาวน์โหลด FFmpeg รุ่นล่าสุด...");
            await DownloadVerifiedEngineAsync("yt-dlp/FFmpeg-Builds", "ffmpeg-master-latest-win64-gpl.zip", stagedZip, "FFmpeg", ct);
            progress?.Report("กำลังตรวจสอบไฟล์เอนจิน...");
            using (var archive = ZipFile.OpenRead(stagedZip))
            {
                var entry = archive.Entries.FirstOrDefault(x => x.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("ไม่พบ ffmpeg.exe ในไฟล์ที่ดาวน์โหลด");
                entry.ExtractToFile(stagedFfmpeg);
            }

            if (!await ValidateExecutableAsync(stagedYtDlp, "--version", ct) ||
                !await ValidateExecutableAsync(stagedFfmpeg, "-version", ct))
                throw new InvalidDataException("ไฟล์เอนจินที่ดาวน์โหลดไม่สามารถเริ่มทำงานได้");

            ReplaceEnginesAtomically(stagedYtDlp, stagedFfmpeg, localYtDlp, localFfmpeg);
            // A manual full refresh is the newest source of truth: drop the older automatically updated copy.
            TryDelete(Path.Combine(UserEngineDirectory, "yt-dlp.exe"));
            YtDlpPath = localYtDlp;
            FFmpegPath = localFfmpeg;
            progress?.Report("อัปเดตเอนจินเรียบร้อยแล้ว");
            AvailabilityChanged?.Invoke();
            return true;
        }
        finally
        {
            try { if (Directory.Exists(stagingDirectory)) Directory.Delete(stagingDirectory, true); }
            catch { }
        }
    }

    private static async Task<bool> ValidateExecutableAsync(string path, string argument, CancellationToken ct)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path, argument)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null) return false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try { await process.WaitForExitAsync(linked.Token); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                await process.WaitForExitAsync(CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                return false;
            }
            ct.ThrowIfCancellationRequested();
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private static void ReplaceEnginesAtomically(string stagedYtDlp, string stagedFfmpeg, string localYtDlp, string localFfmpeg)
    {
        var backupId = Guid.NewGuid().ToString("N");
        var backupYtDlp = localYtDlp + ".backup." + backupId;
        var backupFfmpeg = localFfmpeg + ".backup." + backupId;
        var movedYt = false; var movedFf = false;
        var installedYt = false; var installedFf = false;
        try
        {
            if (File.Exists(localYtDlp)) { File.Move(localYtDlp, backupYtDlp); movedYt = true; }
            if (File.Exists(localFfmpeg)) { File.Move(localFfmpeg, backupFfmpeg); movedFf = true; }
            File.Move(stagedYtDlp, localYtDlp); installedYt = true;
            File.Move(stagedFfmpeg, localFfmpeg); installedFf = true;
        }
        catch
        {
            // Never delete a pre-existing engine that has not been backed up.
            if (installedYt) TryDelete(localYtDlp);
            if (installedFf) TryDelete(localFfmpeg);
            if (movedYt) File.Move(backupYtDlp, localYtDlp);
            if (movedFf) File.Move(backupFfmpeg, localFfmpeg);
            throw;
        }
        TryDelete(backupYtDlp);
        TryDelete(backupFfmpeg);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }

    private async Task DownloadVerifiedEngineAsync(string repository, string asset, string destination, string label, CancellationToken ct)
    {
        var manifest = await EngineIntegrity.ResolveAsync(_httpClient, repository, asset, ct);
        var verified = destination + ".verify-" + Guid.NewGuid().ToString("N");
        try
        {
            await DownloadFileAsync(manifest.Url, verified, label, ct);
            await EngineIntegrity.VerifyAsync(verified, manifest.Hash, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(verified, destination, true);
        }
        finally { TryDelete(verified); }
    }

    private Task DownloadFileAsync(string url, string destinationPath, string name, CancellationToken ct)
        => DownloadFileCoreAsync(url, destinationPath, name, ct, silent: false);

    private async Task DownloadFileCoreAsync(string url, string destinationPath, string name, CancellationToken ct, bool silent)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
        var partialPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var fileStream = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
            {
                var buffer = new byte[8192];
                var totalRead = 0L;
                int bytesRead;

                while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer, 0, bytesRead, ct);
                    totalRead += bytesRead;

                    if (totalBytes > 0 && !silent)
                    {
                        var percentage = (double)totalRead / totalBytes * 100;
                        DownloadProgressChanged?.Invoke(name, percentage);
                    }
                }

                if (totalBytes >= 0 && totalRead != totalBytes)
                    throw new IOException("ดาวน์โหลดไฟล์เอนจินไม่ครบ");
            }

            ct.ThrowIfCancellationRequested();
            File.Move(partialPath, destinationPath, true);
        }
        finally
        {
            if (File.Exists(partialPath)) File.Delete(partialPath);
        }
    }

    private static string? FindInPath(string filename)
    {
        var paths = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? Array.Empty<string>();
        foreach (var path in paths)
        {
            var fullPath = Path.Combine(path.Trim(), filename);
            if (File.Exists(fullPath)) return fullPath;
        }
        return null;
    }
}
