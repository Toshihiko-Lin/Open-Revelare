namespace OpenRevelare.Core;

public readonly record struct AdditiveRgb(double[] Stops, double[] Seconds);
public readonly record struct SubtractiveYmc(double ExposureStops, double TimerSeconds,
    double YellowCc, double MagentaCc, double CyanCc);

public readonly record struct MeterPatch(double R, double G, double B, int Count,
    double Mad, double ClippedFraction)
{
    internal double[] Channels(bool mono, bool green)
    {
        if (!mono) return [R, G, B];
        double h = green ? G : .2126 * R + .7152 * G + .0722 * B;
        return [h, h, h];
    }

    public static MeterPatch Measure(IEnumerable<(double R, double G, double B)> exposures,
        bool mono = false, bool green = false)
    {
        var samples = exposures.Where(x => double.IsFinite(x.R + x.G + x.B)).ToArray();
        if (samples.Length == 0) return default;
        static double Median(double[] a)
        {
            Array.Sort(a);
            return .5 * (a[a.Length / 2] + a[(a.Length - 1) / 2]);
        }
        double mad = 0;
        double Channel(Func<(double R, double G, double B), double> select)
        {
            var a = samples.Select(select).ToArray();
            double median = Median(a);
            mad = Math.Max(mad, Median(Array.ConvertAll(a, v => Math.Abs(v - median))));
            return median;
        }
        double g = Channel(x => mono && !green ? .2126*x.R + .7152*x.G + .0722*x.B : x.G);
        return new(mono ? g : Channel(x => x.R), g, mono ? g : Channel(x => x.B),
            samples.Length, mad, samples.Count(x => Math.Max(x.R, Math.Max(x.G, x.B)) >= 4 ||
                Math.Min(x.R, Math.Min(x.G, x.B)) <= 0) / (double)samples.Length);
    }
}

public enum PaperFitPolicy { ExposureOnly, PreferPhysicalGrade, AllowDigitalSlope }

public sealed record PaperFitRequest(MeterPatch GreyH, MeterPatch ShadowH,
    double GreyReflectance = .18, double TargetDensityFraction = .95,
    PaperFitPolicy Policy = PaperFitPolicy.PreferPhysicalGrade, bool MonochromeSource = false, double MaxSlope = 2)
{
    public bool FilterNeutral { get; init; }
    public IReadOnlyList<MeterPatch>? ProofSamples { get; init; }
}

public sealed record PaperFitResult(double[] U, double Grade, double Slope, double[] GreyRgb,
    double[] ShadowDensityFraction, double[] ShadowDisplayRgb, double GreyError, double WorstShortfall,
    string[] Warnings, bool CanApply)
{
    public double RequiredSlope { get; init; }
    public double HighlightBefore { get; init; }
    public double HighlightAfter { get; init; }
}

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
        var h = Array.ConvertAll(sample, v => Adjust(DarkroomRenderer.NegativeExposure(v), settings.PrePaperContrast));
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

    private static double Adjust(double h, double k) =>
        k == 1 ? h : DarkroomPaperCurve.Grey + k * (h - DarkroomPaperCurve.Grey);

    public static PaperFitResult SolveGreyShadow(PaperFitRequest request, DarkroomPaperStock stock,
        DarkroomModeSettings current)
    {
        var grey = request.GreyH.Channels(stock.IsMonochrome, request.MonochromeSource);
        var shadow = request.ShadowH.Channels(stock.IsMonochrome, request.MonochromeSource);
        var delta = shadow.Zip(grey, (s, g) => s - g).ToArray();
        static double Variance(MeterPatch p) => Math.Pow(1.253 * 1.4826 * p.Mad, 2) / p.Count;
        static bool Invalid(MeterPatch p) => p.Count < 25 || !(p.Mad >= 0) ||
            !double.IsFinite(p.R + p.G + p.B + p.Mad) || p.ClippedFraction is not (>= 0 and <= 1);
        PaperFitResult Reject(string reason) => new([.. current.EnlargerLogExposure], current.PaperGrade,
            current.PrePaperContrast, [], [], [], 1, 1, [reason], false);
        if (Invalid(request.GreyH) || Invalid(request.ShadowH)) return Reject("invalid-patch");
        if (request.TargetDensityFraction is not (> 0 and <= 1) || request.GreyReflectance is not (> 0 and < 1)
            || !double.IsFinite(request.MaxSlope) || request.MaxSlope < 1 || !Enum.IsDefined(request.Policy))
            return Reject("invalid-target");
        if (delta.Min() < Math.Max(.02, 3 * Math.Sqrt(Variance(request.GreyH) + Variance(request.ShadowH))))
            return Reject("reversed-or-noisy");
        if (grey.Max() - grey.Min() > .15 && !request.FilterNeutral) return Reject("non-neutral-grey");

        var settings = current.Clone();
        double ClipFraction(DarkroomModeSettings s)
        {
            if (request.ProofSamples is not { Count: > 0 } proof) return 0;
            var limits = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var p = new PaperResponse(stock, s, c);
                limits[c] = DensityExposure(p, p.Density(double.NegativeInfinity, true, false) + .04)
                    - (stock.IsMonochrome ? Mean(s.EnlargerLogExposure) : s.EnlargerLogExposure[c]);
            }
            return proof.Count(sample => sample.Channels(stock.IsMonochrome, request.MonochromeSource)
                .Where((h, c) => Adjust(h, s.PrePaperContrast) < limits[c]).Any()) / (double)proof.Count;
        }
        double before = ClipFraction(current);
        PaperFitResult Fit(double grade)
        {
            settings.PaperGrade = grade;
            var warnings = new List<string>();
            if (Math.Max(request.GreyH.ClippedFraction, request.ShadowH.ClippedFraction) > .01)
                warnings.Add("clipped-patch");
            if (Math.Max(request.GreyH.Mad, request.ShadowH.Mad) > .05) warnings.Add("structured-patch");
            var response = new PaperResponse[3];
            double[] eg = new double[3], max = new double[3], u = new double[3], fraction = new double[3],
                rgb = new double[3], black = new double[3];
            double required = 0;
            for (int c = 0; c < 3; c++)
            {
                var p = response[c] = new(stock, settings, c);
                eg[c] = Invert(p, request.GreyReflectance);
                max[c] = p.Density(double.PositiveInfinity, true);
                double es = DensityExposure(p, request.TargetDensityFraction * max[c]);
                required = Math.Max(required, (es - eg[c]) / delta[c]);
            }
            double k = request.Policy switch
            {
                PaperFitPolicy.ExposureOnly => current.PrePaperContrast,
                PaperFitPolicy.AllowDigitalSlope => Math.Clamp(required, 1, Math.Min(3, request.MaxSlope)),
                _ => 1
            };
            for (int c = 0; c < 3; c++)
            {
                u[c] = eg[c] - Adjust(grey[c], k);
                double e = Adjust(shadow[c], k) + u[c];
                rgb[c] = response[c].Reflectance(Adjust(grey[c], k) + u[c], true);
                fraction[c] = response[c].Density(e, true) / max[c];
                black[c] = response[c].Reflectance(e, true);
            }
            settings.EnlargerLogExposure = u;
            settings.PrePaperContrast = k;
            double after = ClipFraction(settings);
            if (after - before > .01) warnings.Add("highlight-clipping");
            double error = rgb.Max(r => Math.Abs(r - request.GreyReflectance));
            double shortfall = Math.Max(0, request.TargetDensityFraction - fraction.Min());
            if (error > 1e-5) warnings.Add("unreachable-grey");
            if (shortfall > 1e-9) warnings.Add("shadow-shortfall");
            if (fraction.Max() - fraction.Min() > .04) warnings.Add("shadow-tint");
            if (stock.IsMonochrome)
                (black[0], black[1], black[2]) = PaperAppearance.Tone(black[1],
                    response[1].Reflectance(double.NegativeInfinity, true), PaperAppearance.Toning(settings.BwToning));
            var display = PaperAppearance.Create(stock, settings).Apply(black[0], black[1], black[2]);
            return new(u, grade, k, rgb, fraction, [display.R, display.G, display.B], error, shortfall,
                [.. warnings], error <= 1e-5 && shortfall <= 1e-9)
                { RequiredSlope = required, HighlightBefore = before, HighlightAfter = after };
        }
        if (!stock.IsMonochrome || request.Policy != PaperFitPolicy.PreferPhysicalGrade)
            return Fit(current.PaperGrade);
        return Enumerable.Range(-2, 13).Select(i => Fit(i * .5))
            .OrderByDescending(x => x.CanApply).ThenBy(x => x.CanApply ? x.Grade : x.WorstShortfall)
            .ThenBy(x => Math.Abs(x.Grade - current.PaperGrade)).ThenBy(x => x.Grade).First();
    }

    private static double DensityExposure(PaperResponse response, double target)
    {
        double low = -8, high = 8;
        for (int i = 0; i < 54; i++)
        {
            double mid = (low + high) / 2;
            if (response.Density(mid, true) < target) low = mid;
            else high = mid;
        }
        return high;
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
