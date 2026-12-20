namespace MediaStudio.Services;

/// <summary>Turns a target file size into a video bitrate, leaving room for audio and container overhead.</summary>
public sealed record CompressionBudget(bool Feasible, int VideoKbps, string Message)
{
    public const int AudioBitsPerSecond = 128_000;
    public const int MinVideoKbps = 50;
    private const double Usable = 0.97;          // muxing overhead and rate-control drift
    private const long FixedOverheadBits = 64L * 1024 * 8; // headers, index/moov

    public static long TargetBytes(int targetMb) => targetMb * 1024L * 1024L;

    public static CompressionBudget Plan(int targetMb, double seconds, bool hasAudio)
    {
        if (targetMb <= 0 || seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
            return new(false, 0, "ไม่ทราบความยาวของคลิป จึงคำนวณบิตเรตให้ได้ขนาดเป้าหมายไม่ได้");
        var audio = hasAudio ? AudioBitsPerSecond : 0;
        var usableBits = TargetBytes(targetMb) * 8d * Usable - FixedOverheadBits;
        var videoKbps = (int)Math.Floor((usableBits / seconds - audio) / 1000d);
        if (videoKbps >= MinVideoKbps) return new(true, videoKbps, string.Empty);
        var minMb = Math.Ceiling(((MinVideoKbps * 1000d + audio) * seconds + FixedOverheadBits) / Usable / 8d / 1024d / 1024d);
        return new(false, 0, $"ขนาดเป้าหมาย {targetMb} MB เล็กเกินไปสำหรับคลิปความยาว {TimeSpan.FromSeconds(Math.Round(seconds)):hh\\:mm\\:ss} (ต้องตั้งอย่างน้อย {minMb} MB)");
    }

    /// <summary>Video bitrate for another attempt after the file came out larger than the target; null when it cannot get small enough.</summary>
    public static int? Tighten(int currentVideoKbps, long actualBytes, int targetMb, double seconds)
    {
        var excessBits = (actualBytes - TargetBytes(targetMb)) * 8d;
        var next = currentVideoKbps - (int)Math.Ceiling(excessBits * 1.1 / seconds / 1000d) - 2;
        return next >= MinVideoKbps ? next : null;
    }
}
