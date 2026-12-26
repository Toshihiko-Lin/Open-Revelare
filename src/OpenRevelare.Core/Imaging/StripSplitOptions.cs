namespace OpenRevelare.Core;

public enum StripFormatPreset
{
    Auto,
    Film135,
    Film135Half,
    Film120_645,
    Film120_6x6,
    Film120_6x7,
    Film120_6x9,
    Film120_6x12,
    Film120_6x17,
}

public sealed record StripSplitOptions(
    StripFormatPreset Format = StripFormatPreset.Auto,
    double MinFrameFraction = 0.05,
    bool EstimateTilt = false,
    bool TrimRebate = true,
    bool TrimBlankEnds = true)
{
    public static StripSplitOptions Default { get; } = new();

    /// <summary>Read a roll's format label. A bare 120 roll has no implied gate size.</summary>
    public static StripFormatPreset ParseFormat(string? formatText)
    {
        if (string.IsNullOrWhiteSpace(formatText)) return StripFormatPreset.Auto;
        string label = string.Concat(formatText.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c)))
            .Replace('×', 'x').Replace('*', 'x').Replace(',', '.');
        if (label.Contains("half") || label.Contains("半格") || label.Contains("18x24"))
            return StripFormatPreset.Film135Half;
        if (label.Contains("645") || label.Contains("6x4.5") || label.Contains("4.5x6"))
            return StripFormatPreset.Film120_645;
        if (label.Contains("6x6")) return StripFormatPreset.Film120_6x6;
        if (label.Contains("6x7")) return StripFormatPreset.Film120_6x7;
        if (label.Contains("6x9")) return StripFormatPreset.Film120_6x9;
        if (label.Contains("6x12")) return StripFormatPreset.Film120_6x12;
        if (label.Contains("6x17")) return StripFormatPreset.Film120_6x17;
        if (label.Contains("135") || label.Contains("35mm") || label.Contains("24x36"))
            return StripFormatPreset.Film135;
        return StripFormatPreset.Auto;
    }

    // Measure pitch across the whole film, including any trimmed rebate.
    internal double PitchRatio => Format switch
    {
        StripFormatPreset.Film135 => 1.085,
        StripFormatPreset.Film135Half => 0.545,
        StripFormatPreset.Film120_645 => 0.74,
        StripFormatPreset.Film120_6x7 => 1.25,
        StripFormatPreset.Film120_6x9 => 1.50,
        StripFormatPreset.Film120_6x12 => 2.00,
        StripFormatPreset.Film120_6x17 => 3.00,
        _ => 1.0,
    };
}

/// <summary>Frame coordinates refer to the image after applying the clockwise correction.</summary>
public sealed record StripDetectionBand(
    IReadOnlyList<StripSplit.Rect> Frames,
    double EstimatedAngleDegrees,
    bool UsedDpFallback);

/// <summary>All strips share one clockwise correction, compatible with FrameParams.Rotation.</summary>
public sealed record StripDetectionResult(
    IReadOnlyList<StripDetectionBand> Strips,
    double EstimatedAngleDegrees);
