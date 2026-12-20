namespace MediaStudio.Services;

/// <summary>
/// Per-file upload limits used by the Converter's one-click size presets.
/// These are the limits for free accounts as of 2026-12 and change over time; update them here only.
/// </summary>
public sealed record UploadLimit(string App, int Megabytes, string Source)
{
    /// <summary>Discord, accounts without Nitro: 20 MB (raised from 10 MB in Aug 2026). Source: Discord Support "Attachments FAQ"
    /// as quoted by a web search summary; the official page returned HTTP 403 to an automated fetch, so it was not read directly.</summary>
    public static UploadLimit Discord { get; } = new("Discord", 20, "Discord Support: Attachments FAQ (free accounts), not read directly");

    /// <summary>LINE publishes no per-file limit we could find, and third-party sources disagree (200 MB, 1 GB, "no limit").
    /// 100 MB is the largest target the Converter slider allows and was chosen by the project owner.</summary>
    public static UploadLimit Line { get; } = new("LINE", 100, "chosen by the project owner; no official LINE figure found");
}
