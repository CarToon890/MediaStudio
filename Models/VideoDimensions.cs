namespace MediaStudio.Models;

public sealed record VideoDimensions(int Width, int Height)
{
    public string Display => $"{Width}×{Height}";
    public static int TargetHeight(string quality) => quality switch
    { "4K (2160p)" => 2160, "2K (1440p)" => 1440, "720p" => 720, "480p" => 480, _ => 1080 };
    /// <summary>True when this source is big enough to give a <paramref name="height"/>-class video (by its long or short edge).</summary>
    public bool Reaches(int height)
    {
        var longEdge = Math.Ceiling(height * 16d / 9 / 2) * 2;
        return Math.Max(Width, Height) >= longEdge - 2 || Math.Min(Width, Height) >= height - 2;
    }

    /// <summary>
    /// Which quality targets a clip really offers. Unknown sizes (empty list) leave everything open, and so does a clip smaller than
    /// every target, so a choice is never blocked by a guess.
    /// </summary>
    public static bool[] AvailableTargets(IEnumerable<VideoDimensions> sources, IReadOnlyList<int> heights)
    {
        var list = sources.ToArray();
        var result = heights.Select(h => list.Length == 0 || list.Any(x => x.Reaches(h))).ToArray();
        return result.Any(x => x) ? result : heights.Select(_ => true).ToArray();
    }

    public bool IsNativeFor(int height)
    {
        var longEdge = Math.Ceiling(height * 16d / 9 / 2) * 2;
        return Fit(height) == this && (Width >= Height
            ? Math.Abs(Height - height) <= 2 || Math.Abs(Width - longEdge) <= 2
            : Math.Abs(Width - height) <= 2 || Math.Abs(Height - longEdge) <= 2);
    }
    public VideoDimensions Fit(int height)
    {
        var landscape = Width >= Height;
        var longEdge = Math.Ceiling(height * 16d / 9 / 2) * 2;
        var maxWidth = landscape ? longEdge : height;
        var maxHeight = landscape ? height : longEdge;
        var factor = Math.Min(1, Math.Min(maxWidth / Width, maxHeight / Height));
        return factor >= 1 ? this : new(Math.Max(2, (int)Math.Round(Width * factor / 2, MidpointRounding.AwayFromZero) * 2), Math.Max(2, (int)Math.Round(Height * factor / 2, MidpointRounding.AwayFromZero) * 2));
    }
}

public sealed record VideoInspection(VideoDimensions? Dimensions, bool HasAudio, bool IsHdr, string? AudioCodec, VideoDimensions? PixelDimensions = null);
