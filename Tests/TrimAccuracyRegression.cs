using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using MediaStudio.Services;

// v1.2.2: the video trimmer must produce the requested length. v1.2.1 stream-copied from the
// keyframe before the start, so 5-15 s of a video-only clip came out 15 s long and 10-20 s came out 11.8 s.
public static class TrimAccuracyRegression
{
    public static async Task RunAsync(string root, string ffmpegPath, DependencyService dependency)
    {
        CheckPlanner();
        await CheckRealCutsAsync(root, ffmpegPath, dependency);
        Console.WriteLine("PASS: video trims match the requested range (smart cut, full re-encode, rotation)");
    }

    private static void CheckPlanner()
    {
        // 20 s at 10 fps, keyframe every 5 s, closed GOPs.
        var packets = Enumerable.Range(0, 200).Select(i => new VideoPacketInfo(i / 10d, i % 50 == 0)).ToList();

        var plan = VideoTrimPlanner.Plan(packets, 6.3, 17.2, 20);
        Check(plan.Strategy == VideoTrimStrategy.SmartCut && plan.HasHead && plan.HasTail && Near(plan.CopyStart, 10) && Near(plan.CopyEnd, 15)
            && plan.CopyPacketCount == 50, "Mid-GOP range uses head + copy + tail");

        plan = VideoTrimPlanner.Plan(packets, 3, 17, 20);
        Check(plan.Strategy == VideoTrimStrategy.SmartCut && Near(plan.CopyStart, 5) && Near(plan.CopyEnd, 15) && plan.CopyPacketCount == 100,
            "Copy runs from the first keyframe after start to the last keyframe before end");

        plan = VideoTrimPlanner.Plan(packets, 5, 15, 20);
        Check(plan.Strategy == VideoTrimStrategy.SmartCut && !plan.HasHead && !plan.HasTail && plan.CopyPacketCount == 100,
            "Keyframe-aligned range is copied without re-encoding");

        plan = VideoTrimPlanner.Plan(packets, 10, 20, 20);
        Check(plan.Strategy == VideoTrimStrategy.SmartCut && !plan.HasHead && !plan.HasTail && plan.CopyPacketCount == 100,
            "Range to the end of the file is copied to EOF");

        plan = VideoTrimPlanner.Plan(packets, 6, 9, 20);
        Check(plan.Strategy == VideoTrimStrategy.FullReencode, "Range without a keyframe is fully re-encoded");

        plan = VideoTrimPlanner.Plan(packets, 6, 14, 20);
        Check(plan.Strategy == VideoTrimStrategy.FullReencode, "Range with a single keyframe is fully re-encoded");

        // Open GOP: a leading frame after the keyframe is displayed before it.
        var open = packets.ToList();
        open[51] = new VideoPacketInfo(4.9, false);
        plan = VideoTrimPlanner.Plan(open, 3, 17, 20);
        Check(plan.Strategy == VideoTrimStrategy.FullReencode, "Open GOP is never stream-copied");

        var parsed = VideoTrimPlanner.ParseFrameCrc(new[]
        {
            "#tb 0: 1/15360",
            "0,     -20992,     -19968,      512,    10516, 0x88236f33",
            "0,     -20480,     -18432,      512,     4000, 0x12345678, F=0x0",
            "0,      55808,      56832,      512,    10594, 0xdca6cac7, S=1, Skip Samples,       10, 0x00240004",
            "0,      55808,      57344,      512,    10594, 0xdca6cac7, F=0x5"
        }, 6.3);
        Check(parsed.Count == 4 && parsed[0].IsKey && !parsed[1].IsKey && parsed[2].IsKey && parsed[3].IsKey, "framecrc key flags");
        Check(Near(parsed[0].Pts, 5) && Near(parsed[2].Pts, 10), "framecrc timestamps are rebased to the seek position");
    }

    private static async Task CheckRealCutsAsync(string root, string ffmpegPath, DependencyService dependency)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "trim-accuracy")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(folder, "out")).FullName;
        var ffmpeg = new FFmpegService(dependency);

        // 20 s, 30 fps, keyframe exactly every 5 s, B-frames on: the layout that exposed the bug.
        var av = Path.Combine(folder, "av.mp4");
        await Run(ffmpegPath, "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "20", "-c:v", "libx264", "-g", "150", "-keyint_min", "150", "-sc_threshold", "0", "-bf", "2", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-shortest", av);
        var videoOnly = Path.Combine(folder, "video_only.mp4");
        await Run(ffmpegPath, "-i", av, "-an", "-c", "copy", videoOnly);
        var mkv = Path.Combine(folder, "av.mkv");
        await Run(ffmpegPath, "-i", av, "-c", "copy", mkv);

        // Cases from the v1.2.1 manual test (5-15 video-only, 10-20) plus head-only, tail-only, no-keyframe and aligned cuts.
        var cases = new (string Source, double Start, double End)[]
        {
            (videoOnly, 5, 15), (av, 10, 20), (av, 6.3, 13.2), (av, 6.3, 17.2), (av, 0, 7.4), (av, 12.5, 20), (av, 1, 3), (av, 5, 15), (mkv, 2.5, 17.5)
        };
        foreach (var (source, start, end) in cases)
        {
            var label = $"{Path.GetFileName(source)} {start}-{end}";
            var result = await ffmpeg.TrimVideoAsync(source, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), output);
            Check(result.Success && File.Exists(result.OutputPath), $"{label}: trim failed: {result.ErrorMessage}");
            Check(!result.Detail.Contains("keyframe"), $"{label}: fell back to keyframe copy ({result.Detail})");
            var info = await Inspect(ffmpegPath, result.OutputPath);
            var expectedFrames = (int)Math.Round((end - start) * 30);
            Check(info.VideoFrames == expectedFrames, $"{label}: {info.VideoFrames} video frames, expected {expectedFrames}");
            var duration = (await ffmpeg.GetDurationAsync(result.OutputPath)).TotalSeconds;
            Check(Math.Abs(duration - (end - start)) <= 0.1, $"{label}: duration {duration:0.###} s, expected {end - start} s");
            if (source != videoOnly)
                Check(Math.Abs(info.AudioSeconds - (end - start)) <= 0.1, $"{label}: audio {info.AudioSeconds:0.###} s, expected {end - start} s");
            Check(info.DecodeErrors.Length == 0, $"{label}: output does not decode cleanly: {info.DecodeErrors}");
        }

        // Phone videos carry rotation metadata; re-encoded pieces must not be turned sideways.
        var rotated = Path.Combine(folder, "rotated.mp4");
        if (await TryRun(ffmpegPath, "-display_rotation", "90", "-i", av, "-c", "copy", rotated))
        {
            var result = await ffmpeg.TrimVideoAsync(rotated, TimeSpan.FromSeconds(6.3), TimeSpan.FromSeconds(17.2), output);
            Check(result.Success, "Rotated trim failed: " + result.ErrorMessage);
            var info = await Inspect(ffmpegPath, result.OutputPath);
            Check(info.VideoFrames == 327 && info.Rotation is 90 or -270, $"Rotated trim: {info.VideoFrames} frames, rotation {info.Rotation}");
            Check(info.Width == 320 && info.Height == 180, $"Rotated trim stored frames must stay 320x180 with metadata, got {info.Width}x{info.Height}");
        }
    }

    private sealed record OutputInfo(int VideoFrames, double AudioSeconds, string DecodeErrors, double Rotation, int Width, int Height);

    private static async Task<OutputInfo> Inspect(string ffmpegPath, string path)
    {
        var (_, frames, log) = await Exec(ffmpegPath, "-hide_banner", "-i", path, "-map", "0:v:0", "-c", "copy", "-f", "framecrc", "-");
        var videoFrames = frames.Split('\n').Count(l => l.StartsWith("0,", StringComparison.Ordinal));
        var (_, audioCrc, _) = await Exec(ffmpegPath, "-hide_banner", "-i", path, "-map", "0:a:0?", "-c", "copy", "-f", "framecrc", "-");
        double audioSeconds = 0, audioTb = 0;
        foreach (var line in audioCrc.Split('\n'))
        {
            var tb = Regex.Match(line, @"^#tb 0: (\d+)/(\d+)");
            if (tb.Success) audioTb = double.Parse(tb.Groups[1].Value, CultureInfo.InvariantCulture) / double.Parse(tb.Groups[2].Value, CultureInfo.InvariantCulture);
            var fields = line.Split(',');
            if (fields.Length > 3 && fields[0] == "0" && long.TryParse(fields[2].Trim(), out var pts) && long.TryParse(fields[3].Trim(), out var dur))
                audioSeconds = Math.Max(audioSeconds, (pts + dur) * audioTb);
        }
        var (_, _, decode) = await Exec(ffmpegPath, "-v", "error", "-i", path, "-f", "null", "-");
        var rotation = Regex.Match(log, @"rotation of (-?\d+(?:\.\d+)?) degrees", RegexOptions.IgnoreCase);
        var size = Regex.Match(log, @"Video: .*?, (\d{2,5})x(\d{2,5})");
        return new OutputInfo(videoFrames, audioSeconds, decode.Trim(),
            rotation.Success ? double.Parse(rotation.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            size.Success ? int.Parse(size.Groups[1].Value) : 0, size.Success ? int.Parse(size.Groups[2].Value) : 0);
    }

    private static async Task Run(string ffmpegPath, params string[] args)
    {
        var (code, _, error) = await Exec(ffmpegPath, new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args).ToArray());
        Check(code == 0, "Generate trim media: " + error);
    }

    private static async Task<bool> TryRun(string ffmpegPath, params string[] args)
        => (await Exec(ffmpegPath, new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args).ToArray())).Code == 0;

    private static async Task<(int Code, string Output, string Error)> Exec(string ffmpegPath, params string[] args)
    {
        var start = new ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.001;
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
