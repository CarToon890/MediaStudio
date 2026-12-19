using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.EventStream;
using MediaStudio.Models;

namespace MediaStudio.Services;

public class FFmpegService : IDisposable
{
    private readonly DependencyService _dependencyService;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _previews = new();
    public void Dispose()
    {
        _lifetime.Cancel();
        foreach (var path in _previews.Keys) TryDeleteOutput(path);
    }

    private static readonly Regex DurationRegex = new(@"Duration:\s+(\d+):(\d+):(\d+\.\d+)", RegexOptions.Compiled);
    private static readonly Regex TimeProgressRegex = new(@"time=(\d+):(\d+):(\d+\.\d+)", RegexOptions.Compiled);

    public GpuCapabilityService GpuCapabilities { get; }

    public FFmpegService(DependencyService dependencyService, GpuCapabilityService? gpuCapabilities = null)
    {
        _dependencyService = dependencyService;
        GpuCapabilities = gpuCapabilities ?? new GpuCapabilityService();
    }

    public virtual async Task<TimeSpan> GetDurationAsync(string inputFilePath, CancellationToken ct = default)
    {
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath)) return TimeSpan.Zero;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            var output = new System.Text.StringBuilder();
            var cmd = Cli.Wrap(_dependencyService.FFmpegPath)
                .WithArguments(new[] { "-i", inputFilePath })
                .WithValidation(CommandResultValidation.None);

            await foreach (var cmdEvent in cmd.ListenAsync(linked.Token))
            {
                if (cmdEvent is StandardErrorCommandEvent stdErr)
                {
                    output.AppendLine(stdErr.Text);
                }
            }

            var match = DurationRegex.Match(output.ToString());
            if (match.Success)
            {
                var hours = int.Parse(match.Groups[1].Value);
                var minutes = int.Parse(match.Groups[2].Value);
                var seconds = double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                return TimeSpan.FromSeconds(hours * 3600 + minutes * 60 + seconds);
            }
        }
        catch { }

        return TimeSpan.Zero;
    }

    public async Task<MediaOperationResult> ConvertAsync(ConversionItem item, string outputFolder, bool useNvenc, CancellationToken ct = default)
    {
        using var shutdownLink = CancellationTokenSource.CreateLinkedTokenSource(ct, _dependencyService.Operations.ShutdownToken);
        ct = shutdownLink.Token;
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(item.SourceFilePath))
        {
            item.Status = TaskState.Failed;
            item.StatusMessage = "ไม่พบไฟล์ต้นทางหรือเอนจิน FFmpeg";
            return MediaOperationResult.Failed(item.StatusMessage);
        }

        string? outputFilePath = null;
        try
        {
            Directory.CreateDirectory(outputFolder);
            item.Status = TaskState.Converting;
            item.StatusMessage = "กำลังเริ่มแปลงไฟล์...";
            item.Progress = 0;

            item.UsedEncoder = string.Empty;
            item.EncoderNotice = string.Empty;
            ct.ThrowIfCancellationRequested();
            var streams = await VideoInspectionService.InspectAsync(_dependencyService.FFmpegPath, item.SourceFilePath, ct);
            var needsVideoEncoder = streams.Dimensions != null && (item.TargetFormat.Equals("MP4", StringComparison.OrdinalIgnoreCase)
                || (item.CompressVideo && item.TargetSizeMb > 0 && item.TargetFormat.Equals("MKV", StringComparison.OrdinalIgnoreCase)));
            useNvenc = useNvenc && needsVideoEncoder;
            if (useNvenc)
            {
                var capability = await GpuCapabilities.CheckAsync(_dependencyService.FFmpegPath, ct: ct);
                useNvenc = capability.Availability == EncoderAvailability.Available;
                if (!useNvenc) item.EncoderNotice = capability.Message;
            }
            var duration = await GetDurationAsync(item.SourceFilePath, ct);
            ct.ThrowIfCancellationRequested();
            // 0 means unknown: never guess a length. Size-targeted compression needs it; other jobs just show indeterminate progress.
            var totalSeconds = duration.TotalSeconds > 0 ? duration.TotalSeconds : 0;
            item.SourceHasAudio = streams.HasAudio;
            if (totalSeconds <= 0 && item.CompressVideo && item.TargetSizeMb > 0 && item.TargetFormat.ToLowerInvariant() is "mp4" or "mkv")
            {
                item.Status = TaskState.Failed;
                item.StatusMessage = "อ่านความยาวของคลิปไม่ได้ จึงบีบให้ได้ขนาดเป้าหมายไม่ได้ ลองปิดการบีบอัดหรือตรวจสอบว่าไฟล์เล่นได้ปกติ";
                return MediaOperationResult.Failed(item.StatusMessage);
            }

            var baseName = Path.GetFileNameWithoutExtension(item.SourceFilePath);
            var ext = item.TargetFormat.ToLowerInvariant();
            outputFilePath = ReserveOutputPath(outputFolder, $"{baseName}_converted", ext);

            var (success, error) = await ExecuteConversionAsync(item, outputFilePath, totalSeconds, useNvenc, ct);

            // If hardware acceleration failed, attempt fallback to software CPU encoding
            if (!success && useNvenc && !ct.IsCancellationRequested)
            {
                item.EncoderNotice = "GPU เข้ารหัสงานนี้ไม่สำเร็จ จึงเปลี่ยนมาใช้ CPU";
                item.StatusMessage = item.EncoderNotice;
                useNvenc = false;
                (success, error) = await ExecuteConversionAsync(item, outputFilePath, totalSeconds, false, ct);
            }

            ct.ThrowIfCancellationRequested();
            if (success && File.Exists(outputFilePath) && new FileInfo(outputFilePath).Length > 0)
            {
                item.Progress = 100;
                item.Status = TaskState.Completed;
                if (string.IsNullOrEmpty(item.UsedEncoder)) item.UsedEncoder = streams.Dimensions == null && ext is "mp4" or "mkv"
                    ? (ext == "mkv" && !item.CompressVideo ? "copy" : "aac") : ext switch
                {
                    "mp4" => useNvenc ? "h264_nvenc" : "libx264",
                    "mkv" when item.CompressVideo && item.TargetSizeMb > 0 => useNvenc ? "h264_nvenc" : "libx264",
                    "mkv" => "copy", "mp3" => "libmp3lame", "wav" => "pcm_s16le", "flac" => "flac", "gif" => "gif", _ => "libx264"
                };
                item.StatusMessage = $"แปลงไฟล์เสร็จสมบูรณ์ • {item.UsedEncoder}";
                if (!string.IsNullOrEmpty(item.EncoderNotice)) item.StatusMessage += $" • {item.EncoderNotice}";
                item.OutputPath = outputFilePath;
                return MediaOperationResult.Completed(outputFilePath);
            }

            item.Status = TaskState.Failed;
            item.StatusMessage = !string.IsNullOrWhiteSpace(error) 
                ? $"แปลงไฟล์ไม่สำเร็จ: {error}" 
                : "การแปลงไฟล์ล้มเหลว";
            TryDeleteOutput(outputFilePath);
            return MediaOperationResult.Failed(item.StatusMessage);
        }
        catch (OperationCanceledException)
        {
            TryDeleteOutput(outputFilePath);
            item.Status = TaskState.Cancelled;
            item.StatusMessage = "ยกเลิกการแปลงไฟล์";
            return MediaOperationResult.Failed(item.StatusMessage);
        }
        catch (Exception ex)
        {
            TryDeleteOutput(outputFilePath);
            item.Status = TaskState.Failed;
            item.StatusMessage = $"เกิดข้อผิดพลาด: {ex.Message}";
            return MediaOperationResult.Failed(item.StatusMessage);
        }
    }

    private static string ReserveOutputPath(string outputFolder, string baseName, string extension)
    {
        for (var suffix = 0; ; suffix++)
        {
            var name = suffix == 0 ? baseName : $"{baseName} ({suffix})";
            var path = Path.Combine(outputFolder, $"{name}.{extension}");
            try
            {
                // Reserve atomically so concurrent conversions cannot select the same name.
                using var reservation = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                return path;
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path))
            {
                // Keep existing results and try the next name.
            }
        }
    }

    protected virtual async Task<(bool Success, string? Error)> ExecuteConversionAsync(ConversionItem item, string outputFilePath, double totalSeconds, bool useNvenc, CancellationToken ct)
    {
        var ext = item.TargetFormat.ToLowerInvariant();
        var args = new System.Collections.Generic.List<string>
        {
            "-y",
            "-i", item.SourceFilePath
        };

        if (item.CompressVideo && item.TargetSizeMb > 0 && ext is "mp4" or "mkv")
            return await ExecuteSizeTargetedAsync(item, outputFilePath, totalSeconds, useNvenc, args, ct);

        // Normal conversion
        switch (ext)
        {
            case "mp3":
                args.AddRange(new[] { "-vn", "-c:a", "libmp3lame", "-q:a", "2" });
                break;
            case "wav":
                args.AddRange(new[] { "-vn", "-c:a", "pcm_s16le" });
                break;
            case "flac":
                args.AddRange(new[] { "-vn", "-c:a", "flac" });
                break;
            case "gif":
                args.AddRange(new[] { "-vf", "fps=15,scale=480:-1:flags=lanczos" });
                break;
            case "mp4":
                if (useNvenc)
                    args.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-cq", "23", "-c:a", "aac" });
                else
                    args.AddRange(new[] { "-c:v", "libx264", "-crf", "22", "-preset", "medium", "-c:a", "aac" });
                break;
            case "mkv":
                args.AddRange(new[] { "-c:v", "copy", "-c:a", "copy" });
                break;
            default:
                args.AddRange(new[] { "-c:v", "libx264", "-c:a", "aac" });
                break;
        }

        args.Add(outputFilePath);
        return await RunConversionAsync(item, args, totalSeconds, ct);
    }

    // Average-bitrate encoding only approximates the size, so measure the result and tighten the bitrate until it fits.
    private async Task<(bool Success, string? Error)> ExecuteSizeTargetedAsync(ConversionItem item, string outputFilePath, double totalSeconds,
        bool useNvenc, List<string> inputArgs, CancellationToken ct)
    {
        var budget = CompressionBudget.Plan(item.TargetSizeMb, totalSeconds, item.SourceHasAudio);
        if (!budget.Feasible) return (false, budget.Message);

        var videoK = budget.VideoKbps;
        const int maxAttempts = 4;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var args = new List<string>(inputArgs);
            args.AddRange(useNvenc
                ? new[] { "-c:v", "h264_nvenc" }
                : new[] { "-c:v", "libx264", "-preset", "fast" });
            args.AddRange(new[] { "-b:v", $"{videoK}k", "-maxrate", $"{videoK}k", "-bufsize", $"{videoK * 2}k" });
            args.AddRange(item.SourceHasAudio ? new[] { "-c:a", "aac", "-b:a", "128k" } : new[] { "-an" });
            args.Add(outputFilePath);

            if (attempt > 1) item.StatusMessage = $"ไฟล์ยังเกินเป้าหมาย กำลังบีบใหม่ (รอบที่ {attempt}/{maxAttempts})";
            var run = await RunConversionAsync(item, args, totalSeconds, ct);
            if (!run.Success) return run;

            var size = new FileInfo(outputFilePath).Length;
            if (size <= CompressionBudget.TargetBytes(item.TargetSizeMb)) return (true, null);

            var next = CompressionBudget.Tighten(videoK, size, item.TargetSizeMb, totalSeconds);
            if (next is null || attempt == maxAttempts)
                return (false, $"บีบแล้วไฟล์ยังใหญ่กว่า {item.TargetSizeMb} MB ลองเพิ่มขนาดเป้าหมาย");
            videoK = next.Value;
        }
        return (false, null);
    }

    private async Task<(bool Success, string? Error)> RunConversionAsync(ConversionItem item, List<string> args, double totalSeconds, CancellationToken ct)
    {
        var cmd = Cli.Wrap(_dependencyService.FFmpegPath)
            .WithArguments(args)
            .WithValidation(CommandResultValidation.None);

        var actualEncoders = new List<string>();
        string? lastError = null;
        int exitCode = 0;

        await foreach (var cmdEvent in cmd.ListenAsync(ct))
        {
            if (cmdEvent is StandardErrorCommandEvent stdErr)
            {
                var text = stdErr.Text;
                var mapping = Regex.Match(text, @"->\s*([a-zA-Z0-9_]+)\s*\(([a-zA-Z0-9_]+)\)");
                if (mapping.Success)
                {
                    var encoder = mapping.Groups[2].Value == "native" ? mapping.Groups[1].Value : mapping.Groups[2].Value;
                    if (!actualEncoders.Contains(encoder)) actualEncoders.Add(encoder);
                }
                var match = TimeProgressRegex.Match(text);
                if (match.Success)
                {
                    var hours = int.Parse(match.Groups[1].Value);
                    var minutes = int.Parse(match.Groups[2].Value);
                    var seconds = double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                    var currentSec = hours * 3600 + minutes * 60 + seconds;
                    if (totalSeconds > 0)
                    {
                        var pct = Math.Min(99.0, (currentSec / totalSeconds) * 100);
                        item.Progress = Math.Round(pct, 1);
                        item.StatusMessage = $"กำลังประมวลผล: {item.Progress}%";
                    }
                    else item.StatusMessage = $"กำลังประมวลผล: {TimeSpan.FromSeconds(currentSec):hh\\:mm\\:ss}";
                }
                else if (!string.IsNullOrWhiteSpace(text) && !text.StartsWith("frame=", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("size=", StringComparison.OrdinalIgnoreCase))
                {
                    lastError = text.Trim();
                }
            }
            else if (cmdEvent is ExitedCommandEvent exited)
            {
                exitCode = exited.ExitCode;
            }
        }

        if (exitCode == 0 && actualEncoders.Count > 0) item.UsedEncoder = string.Join(", ", actualEncoders);
        return (exitCode == 0, lastError);
    }

    /// <summary>
    /// Cuts [start, end) so the result matches the requested range. Only the frames before the first
    /// keyframe and after the last keyframe inside the range are re-encoded; everything between them
    /// is stream-copied, and audio is copied. Falls back to a full re-encode when that is not possible,
    /// and to a keyframe-aligned stream copy as a last resort.
    /// </summary>
    public virtual async Task<MediaOperationResult> TrimVideoAsync(string inputFilePath, TimeSpan start, TimeSpan end, string outputFolder, CancellationToken ct = default)
    {
        using var shutdownLink = CancellationTokenSource.CreateLinkedTokenSource(ct, _dependencyService.Operations.ShutdownToken);
        ct = shutdownLink.Token;
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath))
            return MediaOperationResult.Failed("ไม่พบไฟล์ต้นทางหรือเอนจิน FFmpeg");
        if (end <= start) return MediaOperationResult.Failed("เวลาสิ้นสุดต้องมากกว่าเวลาเริ่มต้น");

        string? outputFilePath = null;
        var work = Path.Combine(Path.GetTempPath(), $"mediastudio-trim-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(outputFolder);
            Directory.CreateDirectory(work);

            var baseName = Path.GetFileNameWithoutExtension(inputFilePath);
            var ext = Path.GetExtension(inputFilePath).TrimStart('.');
            outputFilePath = ReserveOutputPath(outputFolder, $"{baseName}_trimmed", ext);

            var s = start.TotalSeconds;
            var e = end.TotalSeconds;
            var source = await ProbeTrimSourceAsync(inputFilePath, s, e, ct);

            if (source.Encoder != null && source.Packets.Count > 0)
            {
                var plan = VideoTrimPlanner.Plan(source.Packets, s, e, source.Duration);
                if (plan.Strategy == VideoTrimStrategy.SmartCut
                    && await SmartCutAsync(inputFilePath, outputFilePath, plan, source, work, ct)
                    && HasContent(outputFilePath))
                    return MediaOperationResult.Completed(outputFilePath, plan.HasHead || plan.HasTail
                        ? "ตรงวินาที (เข้ารหัสใหม่เฉพาะรอยตัด)" : "ตรงวินาที (ไม่เข้ารหัสใหม่)");
                ct.ThrowIfCancellationRequested();
            }

            if (await ReencodeRangeAsync(inputFilePath, outputFilePath, s, e, source, ct) && HasContent(outputFilePath))
                return MediaOperationResult.Completed(outputFilePath, "ตรงวินาที (เข้ารหัสใหม่ทั้งช่วง)");
            ct.ThrowIfCancellationRequested();

            // Last resort: the pre-1.2.2 behaviour. Starts at the keyframe before the requested start,
            // so the caller reports the real length instead of the requested one.
            if (await RunFfmpegAsync(new[] { "-y", "-ss", Seconds(s), "-t", Seconds(e - s), "-i", inputFilePath,
                    "-c", "copy", "-avoid_negative_ts", "make_zero", outputFilePath }, ct) == 0 && HasContent(outputFilePath))
                return MediaOperationResult.Completed(outputFilePath, "ตัดตาม keyframe (อาจยาวกว่าที่เลือก)");

            TryDeleteOutput(outputFilePath);
            return MediaOperationResult.Failed("FFmpeg ไม่สามารถตัดไฟล์นี้ได้");
        }
        catch (OperationCanceledException)
        {
            TryDeleteOutput(outputFilePath);
            return MediaOperationResult.Failed("ยกเลิกการตัดไฟล์");
        }
        catch (Exception ex)
        {
            TryDeleteOutput(outputFilePath);
            return MediaOperationResult.Failed(ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    private sealed class TrimSource
    {
        public double Duration { get; init; }
        public bool HasAudio { get; init; }
        public double Rotation { get; init; }
        public string Codec { get; init; } = string.Empty;
        public TrimEncoder? Encoder { get; init; }
        public IReadOnlyList<VideoPacketInfo> Packets { get; init; } = Array.Empty<VideoPacketInfo>();
    }

    /// <param name="Arguments">Encoder arguments that reproduce the source stream format.</param>
    /// <param name="SegmentFormat">Container for the pieces. MPEG-TS keeps H.264/HEVC parameter sets in-band so pieces with different encoder settings join cleanly.</param>
    private sealed record TrimEncoder(string[] Arguments, string SegmentFormat, string SegmentExtension);

    private static readonly Regex VideoStreamRegex = new(@"Stream #0:\d+[^:]*: Video:\s*([a-z0-9_]+)(?:\s*\(([^)]*)\))?[^,]*,\s*([a-z0-9_]+)", RegexOptions.Compiled);
    private static readonly Regex StartRegex = new(@"Duration:[^,]*,\s*start:\s*(-?\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex RotationRegex = new(@"rotation of (-?\d+(?:\.\d+)?) degrees", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private async Task<TrimSource> ProbeTrimSourceAsync(string inputFilePath, double start, double end, CancellationToken ct)
    {
        // Stream-copy the video packets of the range into framecrc: no decoding, so this is fast for any codec.
        // Copy rebases timestamps to the seek position, which ParseFrameCrc adds back.
        var stdout = new List<string>();
        var stderr = new System.Text.StringBuilder();
        var args = new List<string> { "-hide_banner", "-nostdin" };
        if (start > 0) args.AddRange(new[] { "-ss", Seconds(start) });
        args.AddRange(new[] { "-i", inputFilePath, "-map", "0:v:0", "-c", "copy", "-t", Seconds(end - start + 2), "-f", "framecrc", "-" });
        var result = await Cli.Wrap(_dependencyService.FFmpegPath)
            .WithArguments(args)
            .WithStandardOutputPipe(PipeTarget.ToDelegate(line => stdout.Add(line)))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(stderr))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);

        var log = stderr.ToString();
        var duration = DurationRegex.Match(log);
        var video = VideoStreamRegex.Match(log);
        var rotation = RotationRegex.Match(log);
        var codec = video.Success ? video.Groups[1].Value : string.Empty;
        return new TrimSource
        {
            Duration = duration.Success
                ? int.Parse(duration.Groups[1].Value) * 3600 + int.Parse(duration.Groups[2].Value) * 60 + double.Parse(duration.Groups[3].Value, CultureInfo.InvariantCulture)
                : 0,
            HasAudio = Regex.IsMatch(log, @"Stream #0:\d+[^:]*: Audio:"),
            Rotation = rotation.Success ? double.Parse(rotation.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            Codec = codec,
            Encoder = video.Success ? EncoderFor(codec, video.Groups[2].Value, video.Groups[3].Value) : null,
            Packets = result.ExitCode == 0 ? VideoTrimPlanner.ParseFrameCrc(stdout, start) : Array.Empty<VideoPacketInfo>()
        };
    }

    private static TrimEncoder? EncoderFor(string codec, string profile, string pixelFormat)
    {
        var pix = new[] { "-pix_fmt", pixelFormat };
        switch (codec)
        {
            case "h264":
                var args = new List<string> { "-c:v", "libx264", "-preset", "veryfast", "-crf", "16" };
                var x264Profile = profile.Trim().ToLowerInvariant() switch
                {
                    "baseline" or "constrained baseline" => "baseline",
                    "main" => "main",
                    "high" => "high",
                    "high 10" => "high10",
                    "high 4:2:2" => "high422",
                    "high 4:4:4 predictive" => "high444",
                    _ => null
                };
                if (x264Profile != null) args.AddRange(new[] { "-profile:v", x264Profile });
                args.AddRange(pix);
                return new TrimEncoder(args.ToArray(), "mpegts", "ts");
            case "hevc":
                return new TrimEncoder(new[] { "-c:v", "libx265", "-preset", "veryfast", "-crf", "18", "-x265-params", "log-level=error" }.Concat(pix).ToArray(), "mpegts", "ts");
            case "vp9":
                return new TrimEncoder(new[] { "-c:v", "libvpx-vp9", "-deadline", "good", "-cpu-used", "4", "-row-mt", "1", "-crf", "20", "-b:v", "0" }.Concat(pix).ToArray(), "matroska", "mkv");
            default:
                return null;
        }
    }

    private async Task<bool> SmartCutAsync(string input, string output, VideoTrimPlan plan, TrimSource source, string work, CancellationToken ct)
    {
        var encoder = source.Encoder!;
        // Seek a hair past/before exact keyframes so decimal rounding never lands on the previous GOP.
        const double nudge = 0.0005;
        var list = new System.Text.StringBuilder();
        void Add(string name, double? duration)
        {
            list.Append("file '").Append(name).Append("'\n");
            if (duration != null) list.Append("duration ").Append(Seconds(duration.Value)).Append('\n');
        }

        if (plan.HasHead)
        {
            var name = "head." + encoder.SegmentExtension;
            var args = new List<string> { "-y", "-noautorotate", "-ss", Seconds(plan.Start), "-i", input,
                "-t", Seconds(plan.CopyStart - plan.Start - nudge), "-map", "0:v:0", "-an", "-sn", "-dn", "-fps_mode", "passthrough" };
            args.AddRange(encoder.Arguments);
            args.AddRange(new[] { "-f", encoder.SegmentFormat, Path.Combine(work, name) });
            if (await RunFfmpegAsync(args, ct) != 0) return false;
            Add(name, plan.CopyStart - plan.Start);
        }

        var middle = "middle." + encoder.SegmentExtension;
        if (await RunFfmpegAsync(new[] { "-y", "-ss", Seconds(plan.CopyStart + nudge), "-i", input,
                "-map", "0:v:0", "-an", "-sn", "-dn", "-c:v", "copy", "-frames:v", plan.CopyPacketCount.ToString(CultureInfo.InvariantCulture),
                "-f", encoder.SegmentFormat, Path.Combine(work, middle) }, ct) != 0) return false;
        Add(middle, plan.HasTail ? plan.CopyEnd - plan.CopyStart : null);

        if (plan.HasTail)
        {
            var name = "tail." + encoder.SegmentExtension;
            var seek = plan.CopyEnd - nudge;
            var args = new List<string> { "-y", "-noautorotate", "-ss", Seconds(seek), "-i", input,
                "-t", Seconds(plan.End - seek - nudge), "-map", "0:v:0", "-an", "-sn", "-dn", "-fps_mode", "passthrough" };
            args.AddRange(encoder.Arguments);
            args.AddRange(new[] { "-f", encoder.SegmentFormat, Path.Combine(work, name) });
            if (await RunFfmpegAsync(args, ct) != 0) return false;
            Add(name, null);
        }

        var listPath = Path.Combine(work, "list.txt");
        await File.WriteAllTextAsync(listPath, list.ToString(), ct);

        string? audioPath = null;
        if (source.HasAudio)
        {
            // Audio packets are all keyframes: seek a little early, then drop packets before the start
            // with an output seek so the audio begins at the requested time instead of the video keyframe.
            audioPath = Path.Combine(work, "audio.mka");
            var preRoll = Math.Min(plan.Start, 5);
            var args = new List<string> { "-y" };
            if (plan.Start - preRoll > 0) args.AddRange(new[] { "-ss", Seconds(plan.Start - preRoll) });
            args.AddRange(new[] { "-i", input });
            if (preRoll > 0) args.AddRange(new[] { "-ss", Seconds(preRoll) });
            args.AddRange(new[] { "-t", Seconds(plan.End - plan.Start), "-map", "0:a", "-vn", "-sn", "-dn", "-c", "copy", audioPath });
            if (await RunFfmpegAsync(args, ct) != 0) return false;
        }

        var mux = new List<string> { "-y" };
        // Re-encoded pieces are written without the display matrix; restore it on the joined stream.
        if (Math.Abs(source.Rotation) > 0.01) mux.AddRange(new[] { "-display_rotation:v:0", Seconds(source.Rotation) });
        mux.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", listPath });
        if (audioPath != null) mux.AddRange(new[] { "-i", audioPath });
        mux.AddRange(new[] { "-map", "0:v:0" });
        if (audioPath != null) mux.AddRange(new[] { "-map", "1:a" });
        mux.AddRange(new[] { "-c", "copy" });
        if (IsMp4Family(output)) mux.AddRange(new[] { "-movflags", "+faststart" });
        mux.Add(output);
        return await RunFfmpegAsync(mux, ct) == 0;
    }

    private async Task<bool> ReencodeRangeAsync(string input, string output, double start, double end, TrimSource source, CancellationToken ct)
    {
        var ext = Path.GetExtension(output).ToLowerInvariant();
        var args = new List<string> { "-y", "-ss", Seconds(start), "-i", input, "-t", Seconds(end - start), "-map", "0:v:0", "-map", "0:a?" };
        if (source.Encoder != null) args.AddRange(source.Encoder.Arguments);
        else if (ext == ".webm") args.AddRange(new[] { "-c:v", "libvpx-vp9", "-deadline", "good", "-cpu-used", "4", "-row-mt", "1", "-crf", "30", "-b:v", "0" });
        else args.AddRange(new[] { "-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p" });
        args.AddRange(ext switch
        {
            ".webm" => new[] { "-c:a", "libopus", "-b:a", "160k" },
            ".avi" => new[] { "-c:a", "libmp3lame", "-q:a", "2" },
            _ => new[] { "-c:a", "aac", "-b:a", "192k" }
        });
        if (IsMp4Family(output)) args.AddRange(new[] { "-movflags", "+faststart" });
        args.Add(output);
        return await RunFfmpegAsync(args, ct) == 0;
    }

    private async Task<int> RunFfmpegAsync(IEnumerable<string> args, CancellationToken ct)
    {
        var result = await Cli.Wrap(_dependencyService.FFmpegPath)
            .WithArguments(new[] { "-hide_banner", "-nostdin", "-loglevel", "error" }.Concat(args))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);
        return result.ExitCode;
    }

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static bool HasContent(string path) => File.Exists(path) && new FileInfo(path).Length > 0;
    private static bool IsMp4Family(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mov" or ".m4v";

    public virtual async Task<AudioWaveformResult> AnalyzeAudioAsync(string inputFilePath, int peakCount = 900, CancellationToken ct = default)
    {
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath))
            return new AudioWaveformResult { ErrorMessage = "ไม่พบไฟล์ต้นทางหรือเอนจิน FFmpeg" };

        using var analysis = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token, _dependencyService.Operations.ShutdownToken);
        ct = analysis.Token;
        var tempPath = Path.Combine(Path.GetTempPath(), $"mediastudio-waveform-{Guid.NewGuid():N}.pcm");
        var previewPath = Path.Combine(Path.GetTempPath(), $"mediastudio-preview-{Guid.NewGuid():N}.mp3");
        _previews.TryAdd(previewPath, 0);
        try
        {
            var result = await Cli.Wrap(_dependencyService.FFmpegPath)
                .WithArguments(new[] { "-y", "-i", inputFilePath,
                    "-map", "0:a:0", "-ac", "1", "-ar", "8000", "-f", "s16le", tempPath,
                    "-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-q:a", "5", previewPath })
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(ct);
            if (result.ExitCode != 0 || !File.Exists(tempPath) || new FileInfo(tempPath).Length < 2 || !File.Exists(previewPath))
            {
                if (File.Exists(previewPath)) File.Delete(previewPath);
                return new AudioWaveformResult { ErrorMessage = "ไฟล์นี้ไม่มีแทร็กเสียงที่รองรับ" };
            }

            var duration = await GetDurationAsync(inputFilePath, ct);
            var peaks = await ReadPeaksAsync(tempPath, peakCount, ct);
            return new AudioWaveformResult { Success = true, Duration = duration, Peaks = peaks, PreviewPath = previewPath };
        }
        catch (OperationCanceledException) { if (File.Exists(previewPath)) File.Delete(previewPath); throw; }
        catch (Exception ex) { if (File.Exists(previewPath)) File.Delete(previewPath); return new AudioWaveformResult { ErrorMessage = ex.Message }; }
        finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
    }

    // Reduces 16-bit mono PCM to at most ~peakCount loudness peaks (0..1).
    private static async Task<List<double>> ReadPeaksAsync(string pcmPath, int peakCount, CancellationToken ct)
    {
        var totalSamples = new FileInfo(pcmPath).Length / 2;
        var samplesPerPeak = Math.Max(1L, totalSamples / Math.Max(1, peakCount));
        var peaks = new List<double>(peakCount);
        await using var stream = new FileStream(pcmPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        var buffer = new byte[65536];
        long inBucket = 0;
        var maximum = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            for (var i = 0; i + 1 < read; i += 2)
            {
                var value = Math.Abs((int)BitConverter.ToInt16(buffer, i));
                if (value > maximum) maximum = value;
                inBucket++;
                if (inBucket < samplesPerPeak) continue;
                peaks.Add(maximum / 32768d);
                inBucket = 0;
                maximum = 0;
            }
        }
        if (inBucket > 0) peaks.Add(maximum / 32768d);
        return peaks;
    }

    /// <summary>Loudness peaks of the first audio track for the video trimmer's timeline. Empty when there is no audio; never throws except on cancellation.</summary>
    public virtual async Task<IReadOnlyList<double>> ComputeWaveformPeaksAsync(string inputFilePath, int peakCount = 600, CancellationToken ct = default)
    {
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath)) return Array.Empty<double>();
        using var analysis = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token, _dependencyService.Operations.ShutdownToken);
        var tempPath = Path.Combine(Path.GetTempPath(), $"mediastudio-timeline-{Guid.NewGuid():N}.pcm");
        try
        {
            var result = await Cli.Wrap(_dependencyService.FFmpegPath)
                .WithArguments(new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", inputFilePath, "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "8000", "-f", "s16le", tempPath })
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(analysis.Token);
            if (result.ExitCode != 0 || !File.Exists(tempPath) || new FileInfo(tempPath).Length < 2) return Array.Empty<double>();
            return await ReadPeaksAsync(tempPath, peakCount, analysis.Token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Array.Empty<double>(); }
        finally { try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { } }
    }

    /// <summary>Small JPEG frames spread evenly over the clip for the timeline strip. Entries are null where a frame could not be read.</summary>
    public virtual async Task<IReadOnlyList<byte[]?>> ExtractFilmstripAsync(string inputFilePath, double durationSeconds, int count = 14, CancellationToken ct = default)
    {
        if (count < 1 || durationSeconds <= 0 || !File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath)) return Array.Empty<byte[]?>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token, _dependencyService.Operations.ShutdownToken);
        var frames = new byte[]?[count];
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(Enumerable.Range(0, count).Select(async i =>
        {
            await gate.WaitAsync(linked.Token);
            try
            {
                var at = durationSeconds * (i + 0.5) / count;
                const string filter = "scale=-2:72:flags=fast_bilinear,format=yuvj420p";
                frames[i] = await ExtractFrameAsync(inputFilePath, at, filter, linked.Token)
                    // Seeking past the last decodable frame yields nothing: step back and try once more.
                    ?? (at > 0.3 ? await ExtractFrameAsync(inputFilePath, at - 0.3, filter, linked.Token) : null);
            }
            finally { gate.Release(); }
        }));
        return frames;
    }

    private async Task<byte[]?> ExtractFrameAsync(string inputFilePath, double seconds, string filter, CancellationToken ct)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            using var output = new MemoryStream();
            var result = await Cli.Wrap(_dependencyService.FFmpegPath)
                .WithArguments(new[] { "-hide_banner", "-loglevel", "error", "-ss", Seconds(Math.Max(0, seconds)), "-i", inputFilePath,
                    "-frames:v", "1", "-vf", filter, "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "6", "-" })
                .WithStandardOutputPipe(PipeTarget.ToStream(output))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(linked.Token);
            return result.ExitCode == 0 && output.Length > 0 ? output.ToArray() : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public const double FadeSeconds = 0.02;

    public virtual async Task<MediaOperationResult> TrimAudioAsync(string inputFilePath, TimeSpan start, TimeSpan end,
        string outputFolder, string outputFormat, double volumePercent = 100, bool fadeEdges = false, CancellationToken ct = default)
    {
        using var shutdownLink = CancellationTokenSource.CreateLinkedTokenSource(ct, _dependencyService.Operations.ShutdownToken);
        ct = shutdownLink.Token;
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath))
            return MediaOperationResult.Failed("ไม่พบไฟล์ต้นทางหรือเอนจิน FFmpeg");
        if (end <= start) return MediaOperationResult.Failed("เวลาสิ้นสุดต้องมากกว่าเวลาเริ่มต้น");

        Directory.CreateDirectory(outputFolder);
        var ext = outputFormat.ToLowerInvariant();
        if (ext is not ("mp3" or "wav" or "flac")) ext = "mp3";
        volumePercent = Math.Clamp(volumePercent, 0, 200);
        var outputPath = ReserveOutputPath(outputFolder, $"{Path.GetFileNameWithoutExtension(inputFilePath)}_audio_trimmed", ext);
        try
        {
            var codecArgs = ext switch
            {
                "wav" => new[] { "-c:a", "pcm_s16le" },
                "flac" => new[] { "-c:a", "flac" },
                _ => new[] { "-c:a", "libmp3lame", "-q:a", "2" }
            };
            var args = new List<string>
            {
                "-y", "-ss", start.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture),
                "-t", (end - start).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture),
                "-i", inputFilePath, "-map", "0:a:0", "-vn"
            };
            var filters = new List<string>();
            if (Math.Abs(volumePercent - 100) > .001)
            {
                var factor = (volumePercent / 100d).ToString("0.####", CultureInfo.InvariantCulture);
                filters.Add(volumePercent > 100 ? $"volume={factor},alimiter=limit=0.95" : $"volume={factor}");
            }
            if (fadeEdges)
            {
                // Removes the click from cutting mid-waveform. Never longer than half the clip.
                var length = (end - start).TotalSeconds;
                var fade = Math.Min(FadeSeconds, length / 2);
                filters.Add($"afade=t=in:st=0:d={Seconds(fade)}");
                filters.Add($"afade=t=out:st={Seconds(length - fade)}:d={Seconds(fade)}");
            }
            if (filters.Count > 0) args.AddRange(new[] { "-af", string.Join(",", filters) });
            args.AddRange(codecArgs);
            args.Add(outputPath);
            var result = await Cli.Wrap(_dependencyService.FFmpegPath).WithArguments(args)
                .WithValidation(CommandResultValidation.None).ExecuteAsync(ct);
            if (result.ExitCode == 0 && new FileInfo(outputPath).Length > 0)
                return MediaOperationResult.Completed(outputPath);
            TryDeleteOutput(outputPath);
            return MediaOperationResult.Failed("ไม่สามารถตัดเสียงจากไฟล์นี้ได้");
        }
        catch (OperationCanceledException) { TryDeleteOutput(outputPath); return MediaOperationResult.Failed("ยกเลิกการตัดเสียง"); }
        catch (Exception ex) { TryDeleteOutput(outputPath); return MediaOperationResult.Failed(ex.Message); }
    }

    public virtual async Task<byte[]?> ExtractPreviewFrameAsync(string inputFilePath, TimeSpan position, CancellationToken ct = default)
    {
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath)) return null;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            using var output = new MemoryStream();
            var posStr = Math.Max(0, position.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture);

            var result = await Cli.Wrap(_dependencyService.FFmpegPath)
                .WithArguments(new[]
                {
                    "-hide_banner", "-loglevel", "error",
                    "-ss", posStr,
                    "-i", inputFilePath,
                    "-frames:v", "1",
                    "-vf", "scale=640:-2:flags=fast_bilinear",
                    "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "5", "-"
                })
                .WithStandardOutputPipe(PipeTarget.ToStream(output))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(linked.Token);

            return result.ExitCode == 0 && output.Length > 0 ? output.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }

    public virtual async Task StreamPreviewFramesAsync(string inputFilePath, TimeSpan startPosition, double fps, Func<byte[], int, Task> onFrame, CancellationToken ct = default)
    {
        using var shutdownLink = CancellationTokenSource.CreateLinkedTokenSource(ct, _dependencyService.Operations.ShutdownToken);
        ct = shutdownLink.Token;
        if (!File.Exists(_dependencyService.FFmpegPath) || !File.Exists(inputFilePath)) return;

        var posStr = Math.Max(0, startPosition.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture);
        var fpsStr = Math.Clamp(fps, 1, 30).ToString("0.#", CultureInfo.InvariantCulture);
        var startInfo = new System.Diagnostics.ProcessStartInfo(_dependencyService.FFmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[]
        {
            "-hide_banner", "-loglevel", "error",
            "-re", "-ss", posStr,
            "-i", inputFilePath,
            "-an",
            "-vf", $"fps={fpsStr},scale=640:-2:flags=fast_bilinear",
            "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "6", "-"
        }) startInfo.ArgumentList.Add(arg);

        using var process = System.Diagnostics.Process.Start(startInfo);
        if (process == null) return;

        using var cancelRegistration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        try
        {
            var stream = process.StandardOutput.BaseStream;
            var readBuffer = new byte[16384];
            using var frameBuffer = new MemoryStream(65536);
            int frameIndex = 0;
            bool inFrame = false;
            int prevByte = -1;

            int bytesRead;
            while (!ct.IsCancellationRequested && (bytesRead = await stream.ReadAsync(readBuffer, ct)) > 0)
            {
                for (int i = 0; i < bytesRead; i++)
                {
                    byte b = readBuffer[i];
                    if (!inFrame)
                    {
                        if (prevByte == 0xFF && b == 0xD8)
                        {
                            inFrame = true;
                            frameBuffer.SetLength(0);
                            frameBuffer.WriteByte(0xFF);
                            frameBuffer.WriteByte(0xD8);
                        }
                    }
                    else
                    {
                        frameBuffer.WriteByte(b);
                        if (prevByte == 0xFF && b == 0xD9)
                        {
                            inFrame = false;
                            frameIndex++;
                            await onFrame(frameBuffer.ToArray(), frameIndex);
                        }
                    }
                    prevByte = b;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        }
    }

    // The encoder may still be releasing the file right after it is killed, so retry briefly.
    private static void TryDeleteOutput(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try { if (File.Exists(path)) File.Delete(path); return; }
            catch (IOException) { Thread.Sleep(100); }
            catch { return; }
        }
    }
}
