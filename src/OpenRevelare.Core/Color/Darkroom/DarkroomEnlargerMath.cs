namespace OpenRevelare.Core;

public readonly record struct AdditiveRgb(double[] Stops, double[] Seconds);
public readonly record struct SubtractiveYmc(double ExposureStops, double TimerSeconds,
    double YellowCc, double MagentaCc, double CyanCc);

public static class DarkroomEnlargerMath
{
    public const double Log10Of2 = .3010299956639812;
    public const double BaseExposureSeconds = 10;
    public const double CcPerLog10 = 100;
    public const double CcUnitsPerLog10 = CcPerLog10;

    internal static double Mean(double[] u) => u[0] == u[1] && u[1] == u[2] ? u[0] : (u[0] + u[1] + u[2]) / 3;
    internal static double Seconds(double stops) => BaseExposureSeconds * Math.Pow(2, stops);
    private static double Luma(double[] rgb) => .2126 * rgb[0] + .7152 * rgb[1] + .0722 * rgb[2];

    public static AdditiveRgb ToAdditiveRgb(double[] u)
    {
        WorkflowValidation.Triple(u, nameof(u));
        var stops = Array.ConvertAll(u, x => x / Log10Of2);
        return new(stops, Array.ConvertAll(stops, Seconds));
    }

    public static double[] FromAdditiveRgb(double[] stops)
    {
        WorkflowValidation.Triple(stops, nameof(stops));
        return Array.ConvertAll(stops, x => x * Log10Of2);
    }

    public static SubtractiveYmc ToSubtractiveYmc(double[] u)
    {
        WorkflowValidation.Triple(u, nameof(u));
        double mean = Mean(u), stops = mean / Log10Of2;
        return new(stops, Seconds(stops), (mean - u[2]) * CcPerLog10,
            (mean - u[1]) * CcPerLog10, (mean - u[0]) * CcPerLog10);
    }

    public static double[] FromSubtractiveYmc(double exposureStops, double yellowCc, double magentaCc, double cyanCc)
    {
        double c = cyanCc / CcPerLog10, m = magentaCc / CcPerLog10, y = yellowCc / CcPerLog10;
        double meanD = (c + m + y) / 3, meanU = exposureStops * Log10Of2;
        return [meanU - (c - meanD), meanU - (m - meanD), meanU - (y - meanD)];
    }

    public static double[] ApplyFilterDeltaCc(double[] u, double dC, double dM, double dY,
        bool compensateLuminance = true)
    {
        WorkflowValidation.Triple(u, nameof(u));
        double[] delta = [-dC / CcPerLog10, -dM / CcPerLog10, -dY / CcPerLog10];
        double compensation = compensateLuminance ? Luma(delta) : 0;
        for (int c = 0; c < 3; c++) delta[c] = u[c] + (delta[c] - compensation);
        return delta;
    }

    /// <summary>Balance a Stage-1 sample before any decorative toning or display finish.
    /// Preserve print luminance within the achievable common range unless anchoring to 18%.</summary>
    public static double[] SolveNeutralGreyFilter(double[] sample, DarkroomModeSettings settings,
        DarkroomPaperStock paper, bool anchorMidGrey = false)
    {
        WorkflowValidation.Triple(sample, nameof(sample));
        var h = Array.ConvertAll(sample, DarkroomRenderer.NegativeExposure);
        var u = settings.EnlargerLogExposure;
        if (paper.IsMonochrome)
        {
            double mono = anchorMidGrey ? Invert(new(paper, settings, 1), .18) - Luma(h) : Mean(u);
            return [mono, mono, mono];
        }

        var responses = new PaperResponse[3];
        var values = new double[3];
        double min = 0, max = 1;
        for (int c = 0; c < 3; c++)
        {
            var response = responses[c] = new(paper, settings, c);
            values[c] = response.Reflectance(h[c] + u[c], exact: true);
            min = Math.Max(min, response.Reflectance(8, exact: true));
            max = Math.Min(max, response.Reflectance(-8, exact: true));
        }
        double target = Math.Clamp(anchorMidGrey ? .18 : Luma(values), min, max);
        for (int c = 0; c < 3; c++) values[c] = Invert(responses[c], target) - h[c];
        return values;
    }

    private static double Invert(PaperResponse response, double target)
    {
        // Bounds cover the entire measured interval plus the channel zero-point offset.
        double low = -8, high = 8;
        for (int i = 0; i < 54; i++)
        {
            double mid = (low + high) / 2;
            if (response.Reflectance(mid, exact: true) > target) low = mid;
            else high = mid;
        }
        return high;
    }

    /// <summary>Estimate a chroma-only correction from corresponding interleaved, encoded sRGB pixels.</summary>
    public static double[] ComputeSmartFilterDeltaFromSrgbPair(ReadOnlySpan<float> input,
        ReadOnlySpan<float> corrected, DarkroomModeSettings settings, DarkroomPaperStock paper)
    {
        if (input.Length != corrected.Length || input.Length % 3 != 0)
            throw new ArgumentException("Expected matching RGB buffers.");
        var delta = new double[3];
        if (paper.IsMonochrome) return delta;
        int count = 0;
        static bool Mid(float x) => x is >= .06f and <= .92f;
        for (int p = 0; p < input.Length; p += 3)
        {
            if (!Mid(input[p]) || !Mid(input[p + 1]) || !Mid(input[p + 2]) ||
                !Mid(corrected[p]) || !Mid(corrected[p + 1]) || !Mid(corrected[p + 2])) continue;
            for (int c = 0; c < 3; c++)
                delta[c] += Math.Log10(Srgb.SrgbToLinear(input[p + c]) / Srgb.SrgbToLinear(corrected[p + c]));
            count++;
        }
        if (count == 0) return delta;
        double brightness = Luma(delta);
        const double grey = DarkroomPaperCurve.Grey, step = .001;
        for (int c = 0; c < 3; c++)
        {
            var response = new PaperResponse(paper, settings, c);
            double gamma = Math.Log10(response.Reflectance(grey - step, true) /
                response.Reflectance(grey + step, true)) / (2 * step);
            delta[c] = (delta[c] - brightness) / (count * Math.Max(1, gamma));
        }
        double compensation = Luma(delta);
        for (int c = 0; c < 3; c++) delta[c] -= compensation;
        return delta;
    }
}
