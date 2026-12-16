using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MediaStudio.Services;

/// <summary>One video packet in decode order. Pts is in seconds from the start of the file.</summary>
public readonly record struct VideoPacketInfo(double Pts, bool IsKey);

public enum VideoTrimStrategy
{
    /// <summary>Head and/or tail are re-encoded, everything between two keyframes is stream-copied.</summary>
    SmartCut,
    /// <summary>The whole range is re-encoded (no usable keyframes inside it, or an unsafe GOP layout).</summary>
    FullReencode
}

/// <summary>
/// Frame-accurate cut plan. A stream copy can only start on a keyframe, so the part before the
/// first keyframe (head) and after the last keyframe (tail) is re-encoded and joined with the
/// copied middle. Times are seconds from the start of the file.
/// </summary>
public sealed class VideoTrimPlan
{
    public VideoTrimStrategy Strategy { get; init; }
    public double Start { get; init; }
    public double End { get; init; }
    /// <summary>First copied keyframe. A head [Start, CopyStart) is encoded when HasHead.</summary>
    public double CopyStart { get; init; }
    /// <summary>Exclusive end of the copied part: the last keyframe used, or End when copying to the end of the file.</summary>
    public double CopyEnd { get; init; }
    /// <summary>Number of video packets to copy from CopyStart (decode order).</summary>
    public int CopyPacketCount { get; init; }
    public bool HasHead { get; init; }
    /// <summary>A tail [CopyEnd, End) is encoded when HasTail.</summary>
    public bool HasTail { get; init; }
    public string Reason { get; init; } = string.Empty;

    public static VideoTrimPlan Full(double start, double end, string reason) => new()
    { Strategy = VideoTrimStrategy.FullReencode, Start = start, End = end, Reason = reason };
}

public static class VideoTrimPlanner
{
    public static VideoTrimPlan Plan(IReadOnlyList<VideoPacketInfo> packets, double start, double end, double fileDuration)
    {
        if (end <= start) throw new ArgumentException("End must be after start.", nameof(end));
        if (packets.Count == 0) return VideoTrimPlan.Full(start, end, "no video packets");

        var tolerance = FrameInterval(packets) / 2;
        var first = -1;
        for (var i = 0; i < packets.Count; i++)
            if (packets[i].IsKey && packets[i].Pts >= start - tolerance) { first = i; break; }
        if (first < 0 || packets[first].Pts >= end - tolerance) return VideoTrimPlan.Full(start, end, "no keyframe inside range");

        var copyStart = packets[first].Pts;
        var hasHead = copyStart > start + tolerance;
        var toEndOfFile = fileDuration > 0 && end >= fileDuration - tolerance;

        int last;           // exclusive packet index of the copied part
        double copyEnd;
        bool hasTail;
        if (toEndOfFile)
        {
            last = packets.Count;
            copyEnd = end;
            hasTail = false;
        }
        else
        {
            var lastKey = -1;
            for (var i = packets.Count - 1; i > first; i--)
                if (packets[i].IsKey && packets[i].Pts <= end + tolerance) { lastKey = i; break; }
            if (lastKey < 0) return VideoTrimPlan.Full(start, end, "only one keyframe inside range");
            last = lastKey;
            copyEnd = packets[lastKey].Pts;
            hasTail = copyEnd < end - tolerance;
        }

        // Closed GOPs only: every copied frame must be displayed inside [copyStart, copyEnd).
        // Open-GOP leading frames would reference pictures that are not copied.
        for (var i = first; i < last; i++)
        {
            var pts = packets[i].Pts;
            if (double.IsNaN(pts) || pts < copyStart - tolerance || (!toEndOfFile && pts >= copyEnd - tolerance))
                return VideoTrimPlan.Full(start, end, "open GOP or unordered timestamps");
        }

        return new VideoTrimPlan
        {
            Strategy = VideoTrimStrategy.SmartCut,
            Start = start,
            End = end,
            CopyStart = copyStart,
            CopyEnd = copyEnd,
            CopyPacketCount = last - first,
            HasHead = hasHead,
            HasTail = hasTail
        };
    }

    /// <summary>Typical distance between frames, used as the timing tolerance. Defaults to 1/60 s.</summary>
    public static double FrameInterval(IReadOnlyList<VideoPacketInfo> packets)
    {
        var sorted = packets.Select(p => p.Pts).Where(p => !double.IsNaN(p)).OrderBy(p => p).ToArray();
        var gaps = new List<double>();
        for (var i = 1; i < sorted.Length && gaps.Count < 400; i++)
        {
            var gap = sorted[i] - sorted[i - 1];
            if (gap > 0.0005) gaps.Add(gap);
        }
        if (gaps.Count == 0) return 1 / 60d;
        gaps.Sort();
        return Math.Clamp(gaps[gaps.Count / 2], 0.002, 0.5);
    }

    private static readonly Regex TimeBaseRegex = new(@"^#tb\s+0:\s*(\d+)/(\d+)", RegexOptions.Compiled);

    /// <summary>
    /// Parses FFmpeg framecrc output for a single stream. <paramref name="offsetSeconds"/> is added to
    /// every timestamp (the input seek position, because stream copy rebases timestamps to it).
    /// A packet is a keyframe when it has no F= field (flags == KEY) or the KEY bit is set.
    /// </summary>
    public static List<VideoPacketInfo> ParseFrameCrc(IEnumerable<string> lines, double offsetSeconds)
    {
        var result = new List<VideoPacketInfo>();
        double timeBase = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line[0] == '#')
            {
                var tb = TimeBaseRegex.Match(line);
                if (tb.Success)
                    timeBase = double.Parse(tb.Groups[1].Value, CultureInfo.InvariantCulture) / double.Parse(tb.Groups[2].Value, CultureInfo.InvariantCulture);
                continue;
            }
            var fields = line.Split(',');
            if (fields.Length < 6 || fields[0].Trim() != "0" || timeBase <= 0) continue;
            if (!long.TryParse(fields[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pts)) continue;
            var isKey = true;
            for (var i = 6; i < fields.Length; i++)
            {
                var field = fields[i].Trim();
                if (!field.StartsWith("F=0x", StringComparison.Ordinal)) continue;
                isKey = int.TryParse(field[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags) && (flags & 1) != 0;
                break;
            }
            // AV_NOPTS_VALUE: the container has no presentation timestamps, so no safe plan is possible.
            var seconds = pts == long.MinValue ? double.NaN : pts * timeBase + offsetSeconds;
            result.Add(new VideoPacketInfo(seconds, isKey));
        }
        return result;
    }
}
