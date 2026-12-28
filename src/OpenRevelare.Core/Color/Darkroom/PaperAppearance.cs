namespace OpenRevelare.Core;

/// <summary>One media floor per print, measured in linear sRGB before the output transform.</summary>
internal readonly record struct PaperAppearance(double Black)
{
    internal const double Pivot = .18, Delta = .001;

    internal static PaperAppearance Create(DarkroomPaperStock paper, DarkroomModeSettings settings)
    {
        if (settings.BlackPointMode == DarkroomBlackPointMode.PaperProof) return default;
        double Floor(int channel) =>
            new PaperResponse(paper, settings, channel).Reflectance(double.PositiveInfinity, exact: true);
        if (!paper.IsMonochrome) return new(Luma(Floor(0), Floor(1), Floor(2)));
        double white = new PaperResponse(paper, settings, 1).Reflectance(double.NegativeInfinity, exact: true);
        var (r, g, b) = Tone(Floor(1), white, Toning(settings.BwToning));
        return new(Luma(r, g, b));
    }

    internal static (double R, double G, double B) Toning(string toning)
    {
        (double red, double blue) = toning switch
        {
            "warm" => (.08, -.12),
            "selenium" => (.035, .075),
            _ => (0d, 0d)
        };
        return (red, -(.2126 * red + .0722 * blue) / .7152, blue);
    }

    internal static (double, double, double) Tone(double r, double white, (double R, double G, double B) offsets)
    {
        double tint = r * (1 - r / white);
        return (r + tint * offsets.R, r + tint * offsets.G, r + tint * offsets.B);
    }

    private static double Luma(double r, double g, double b) => .2126 * r + .7152 * g + .0722 * b;

    internal (double R, double G, double B) Apply(double r, double g, double b)
    {
        if (Black <= 0 || Black >= Pivot) return (r, g, b);
        double y = Luma(r, g, b);
        if (y <= Black) return default;
        if (y >= Pivot) return (r, g, b);
        double t = (y - Black) / (Pivot - Black);
        double q = Math.Max(0, y - Black * (1 - t) * (1 - t));
        double v = Math.Min(1, q / Delta);
        double scale = q * v * (2 - v) / y;
        return (r * scale, g * scale, b * scale);
    }
}
