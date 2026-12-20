namespace MediaStudio.Services;

/// <summary>Geometry and rules of the trim timeline, kept free of WPF so they can be tested.</summary>
public static class TrimTimelineMath
{
    /// <summary>Shortest clip the trimmer accepts, in seconds (also the nudge step).</summary>
    public const double MinClipSeconds = 0.1;
    /// <summary>Width reserved on each side of the track for a handle, in device-independent pixels.</summary>
    public const double HandleWidth = 24;
    /// <summary>Drawn width of a handle; the rest of <see cref="HandleWidth"/> is hit area only (24 px is the WCAG 2.2 minimum target size).</summary>
    public const double VisualHandleWidth = 16;
    public const double BigNudgeSeconds = 1.0;
    public const double NudgeSeconds = 0.1;

    public enum Part { Body, Start, End }

    public static double TrackWidth(double controlWidth) => Math.Max(1, controlWidth - 2 * HandleWidth);

    public static double TimeToX(double seconds, double total, double controlWidth)
        => HandleWidth + Math.Clamp(seconds / Math.Max(total, 0.001), 0, 1) * TrackWidth(controlWidth);

    public static double XToTime(double x, double total, double controlWidth)
        => Math.Clamp((x - HandleWidth) / TrackWidth(controlWidth), 0, 1) * Math.Max(total, 0);

    /// <summary>Which handle, if any, is under <paramref name="x"/>. The start handle sits left of the selection and the end handle right of it.</summary>
    public static Part HitTest(double x, double start, double end, double total, double controlWidth)
    {
        var startX = TimeToX(start, total, controlWidth);
        var endX = TimeToX(end, total, controlWidth);
        var inStart = x >= startX - HandleWidth - 4 && x <= startX + 4;
        var inEnd = x >= endX - 4 && x <= endX + HandleWidth + 4;
        if (inStart && inEnd) return Math.Abs(x - startX) <= Math.Abs(x - endX) ? Part.Start : Part.End;
        return inStart ? Part.Start : inEnd ? Part.End : Part.Body;
    }

    /// <summary>m:ss.f, or h:mm:ss.f from one hour, shown on the handles and read out by screen readers.</summary>
    public static string FormatTime(double seconds)
    {
        var tenths = (long)Math.Round(Math.Max(0, seconds) * 10, MidpointRounding.AwayFromZero);
        var h = tenths / 36000; var m = tenths / 600 % 60; var s = tenths / 10 % 60; var f = tenths % 10;
        return h > 0 ? $"{h}:{m:00}:{s:00}.{f}" : $"{m}:{s:00}.{f}";
    }

    /// <summary>New value for a handle after a key press, or null if the key does nothing. <paramref name="part"/> is Start or End.</summary>
    public static double? KeyTarget(Part part, string key, bool shift, double start, double end, double total)
    {
        var step = shift ? BigNudgeSeconds : NudgeSeconds;
        double value = part == Part.Start ? start : end;
        switch (key)
        {
            case "Left": value = Snap(value - step); break;
            case "Right": value = Snap(value + step); break;
            case "Home": value = part == Part.Start ? 0 : start + MinClipSeconds; break;
            case "End": value = part == Part.Start ? end - MinClipSeconds : total; break;
            default: return null;
        }
        return part == Part.Start ? ClampStart(value, end, total) : ClampEnd(value, start, total);
    }

    public static double ClampStart(double seconds, double end, double total)
        => Math.Clamp(seconds, 0, Math.Max(0, Math.Min(end, total) - MinClipSeconds));

    public static double ClampEnd(double seconds, double start, double total)
        => Math.Clamp(seconds, Math.Min(total, start + MinClipSeconds), Math.Max(total, 0));

    /// <summary>Rounds to the nudge step so repeated ±0.1 presses never drift (0.1 + 0.2 style errors).</summary>
    public static double Snap(double seconds) => Math.Round(seconds / NudgeSeconds, MidpointRounding.AwayFromZero) * NudgeSeconds;
}
