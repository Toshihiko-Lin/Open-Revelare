using System.Numerics;

namespace OpenRevelare.Core;

/// <summary>
/// Luminance weights — the Y row of the RGB→XYZ matrix of the space Stage 2 is RUNNING IN,
/// which is the roll's OUTPUT space, not the working space.
///
/// This is the distinction the split makes necessary. Stage 2 happens after step 4, so by the
/// time these ops see a pixel it has already been converted out of ACEScg into the output
/// space; weighting it by ACEScg's 0.2722/0.6741/0.0537 would be measuring luminance in a
/// space the data has left. Rec709 wants sRGB's 0.2126/0.7152/0.0722, and the paper spaces
/// want their own — the whole point of offering them.
///
/// Derived per call rather than cached in a static, because the output space is a per-roll
/// parameter now and a static would pin whichever roll happened to render first.
/// </summary>
internal readonly record struct Stage2Luma(float R, float G, float B)
{
    internal static Stage2Luma For(ColorSpaceDef space)
    {
        double[,] toXyz = space.ToXyz();
        return new Stage2Luma((float)toXyz[1, 0], (float)toXyz[1, 1], (float)toXyz[1, 2]);
    }

    internal float Of(float r, float g, float b) => r * R + g * G + b * B;
}

internal readonly struct Stage2LightScaling
{
    internal bool DoWhiteBalance { get; }
    internal bool DoExposure { get; }
    internal bool HasAny => DoWhiteBalance || DoExposure;
    internal float Wb0 { get; }
    internal float Wb1 { get; }
    internal float Wb2 { get; }
    internal float ExposureGain { get; }

    private Stage2LightScaling(FrameParams cal)
    {
        static bool AllOne(double[] v) => v.All(x => Math.Abs(x - 1.0) <= 1e-8 + 1e-5);

        DoWhiteBalance = !AllOne(cal.WbGains);
        Wb0 = (float)cal.WbGains[0];
        Wb1 = (float)cal.WbGains[1];
        Wb2 = (float)cal.WbGains[2];

        // Slides apply viewing exposure once, in linear light before the output transform.
        DoExposure = !cal.IsPositiveFilm && cal.ExposureEv != 0.0;
        ExposureGain = (float)Math.Pow(2.0, cal.ExposureEv);
    }

    internal static Stage2LightScaling Empty => default;
    internal static Stage2LightScaling From(FrameParams cal, ColorPipelineVersion version = ColorPipelineVersion.ManagedV2) =>
        version == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm ? Empty : new(cal);

    internal static FrameParams WithoutLightScaling(FrameParams cal)
    {
        FrameParams perceptual = cal.Clone();
        perceptual.WbGains = new[] { 1.0, 1.0, 1.0 };
        perceptual.ExposureEv = 0.0;
        perceptual.DisplayReferredStage2 = false;          // run the op bodies, not this wrapper
        return perceptual;
    }
}

internal readonly struct Stage2OpPlan
{
    private const float HsGammaStrength = 1.2f;

    internal Stage2LightScaling LightScaling { get; }
    internal bool DoLevels { get; }
    internal float Black { get; }
    internal float LevelsScale { get; }
    internal bool DoContrast { get; }
    internal float ContrastGain { get; }
    internal bool DoHighlightsShadows { get; }
    internal float Highlights { get; }
    internal float Shadows { get; }
    internal float ShadowGamma { get; }
    internal float HighlightGamma { get; }
    internal float ShadowAmount { get; }
    internal float HighlightAmount { get; }
    internal float[]? LutM { get; }
    internal float[]? LutR { get; }
    internal float[]? LutG { get; }
    internal float[]? LutB { get; }
    internal bool DoCurves { get; }
    internal bool PreserveHue { get; }
    internal bool DoSaturation { get; }
    internal float SaturationFactor { get; }

    internal bool HasDisplayReferredAdjustments =>
        DoLevels || DoContrast || DoHighlightsShadows || DoCurves || DoColorBalance || DoSaturation || Vibrance != 0;

    internal bool HasAnyOp => LightScaling.HasAny || HasDisplayReferredAdjustments;

    internal bool DoColorBalance { get; }
    internal Vector2 BalanceShadows { get; }
    internal Vector2 BalanceMidtones { get; }
    internal Vector2 BalanceHighlights { get; }
    internal static bool UsesColorBalance(FrameParams cal, ColorPipelineVersion version) =>
        !cal.Monochrome && cal.RenderWorkflow switch
        {
            RenderWorkflowMode.Modern => cal.ModernSettings.HasColorBalance,
            RenderWorkflowMode.CinemaDi => version == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm &&
                cal.CinemaDiSettings.ActiveFinish.HasColorBalance,
            _ => false,
        };

    internal float Vibrance { get; }
    internal float SoftContrastAmount { get; }

    private Stage2OpPlan(FrameParams cal, ColorPipelineVersion version, bool lightAlreadyApplied)
    {
        // ── Hoisted enables + per-op constants ───────────────────────────────────
        LightScaling = lightAlreadyApplied ? Stage2LightScaling.Empty : Stage2LightScaling.From(cal, version);
        var display = EffectiveFrameParameters.Display(cal, version);
        var finish = display.Finish;
        Vibrance = (float)display.Vibrance;
        DoColorBalance = UsesColorBalance(cal, version);
        if (DoColorBalance)
        {
            static Vector2 Shift(double[] pair) => new(.14f * (float)pair[0], .14f * (float)pair[1]);
            bool cinema = cal.RenderWorkflow == RenderWorkflowMode.CinemaDi;
            BalanceShadows = Shift(cinema ? finish.ColorBalanceShadows : cal.ModernSettings.ColorBalanceShadows);
            BalanceMidtones = Shift(cinema ? finish.ColorBalanceMidtones : cal.ModernSettings.ColorBalanceMidtones);
            BalanceHighlights = Shift(cinema ? finish.ColorBalanceHighlights : cal.ModernSettings.ColorBalanceHighlights);
        }
        SoftContrastAmount = Math.Clamp((float)display.Contrast * .9f, -.95f, .95f);

        // Levels' own degenerate guard (black >= white) folds into the enable flag.
        DoLevels = (finish.BlackPoint != 0.0 || finish.WhitePoint != 1.0)
                   && finish.BlackPoint < finish.WhitePoint;
        Black = (float)finish.BlackPoint;
        LevelsScale = DoLevels ? (float)(1.0 / (finish.WhitePoint - finish.BlackPoint)) : 1.0f;

        DoContrast = display.Contrast != 0.0;
        ContrastGain = (float)Math.Pow(2.0, display.Contrast);

        DoHighlightsShadows = finish.Highlights != 0.0 || finish.Shadows != 0.0;
        Highlights = (float)finish.Highlights;
        Shadows = (float)finish.Shadows;
        // These two are constant for the whole frame. They used to be evaluated INSIDE
        // HsTargetLuma, i.e. twice per pixel — 3.4 million redundant double-precision Pow
        // calls on a 1.7 MP preview, which made highlights/shadows cost more than the entire
        // density inversion. Narrowed to float here exactly as the original did, so the value
        // fed to Pow below is unchanged.
        ShadowGamma = (float)Math.Pow(2.0, -Shadows * HsGammaStrength);
        HighlightGamma = (float)Math.Pow(2.0, Highlights * HsGammaStrength);
        ShadowAmount = Math.Abs(Shadows);
        HighlightAmount = Math.Abs(Highlights);

        bool curveEnds = finish.CurveHasEndpoints;
        LutM = Stage2CurveLut.Build(finish.CurvePointsM, curveEnds);
        LutR = display.SkipChannelCurves ? null : Stage2CurveLut.Build(finish.CurvePointsR, curveEnds);
        LutG = display.SkipChannelCurves ? null : Stage2CurveLut.Build(finish.CurvePointsG, curveEnds);
        LutB = display.SkipChannelCurves ? null : Stage2CurveLut.Build(finish.CurvePointsB, curveEnds);
        DoCurves = LutM != null || LutR != null || LutG != null || LutB != null;
        PreserveHue = finish.CurvePreserveHue;

        DoSaturation = finish.Saturation != 0.0;
        SaturationFactor = 1.0f + (float)finish.Saturation;
    }

    internal static Stage2OpPlan From(FrameParams cal, ColorPipelineVersion version = ColorPipelineVersion.ManagedV2,
        bool lightAlreadyApplied = false) => new(cal, version, lightAlreadyApplied);
}

internal static class Stage2CurveLut
{
    internal const int Size = 256;

    /// <summary>
    /// Fast predicate matching <see cref="Build"/>'s null/non-null contract (including NaN and
    /// unsorted-point handling) without allocating a PCHIP spline, 256-entry LUT, or heap sort
    /// buffer for ordinary curve sizes.
    /// </summary>
    internal static bool HasValidCurve(List<(double X, double Y)> points, bool hasEndpoints)
    {
        int n = points.Count;
        if (n == 0) return false;

        bool hasNaN = false;
        bool sortedNonNaN = true;
        double minNonNaN = double.PositiveInfinity;
        double maxNonNaN = double.NegativeInfinity;
        int nonNaNCount = 0;
        double prevNonNaN = double.NegativeInfinity;

        for (int i = 0; i < n; i++)
        {
            double x = points[i].X;
            if (double.IsNaN(x))
            {
                hasNaN = true;
                continue;
            }
            if (nonNaNCount > 0)
            {
                if (x == prevNonNaN) return false;
                if (x < prevNonNaN) sortedNonNaN = false;
            }
            prevNonNaN = x;
            if (x < minNonNaN) minNonNaN = x;
            if (x > maxNonNaN) maxNonNaN = x;
            nonNaNCount++;
        }

        if (!sortedNonNaN)
        {
            Span<double> buf = nonNaNCount <= 64
                ? stackalloc double[nonNaNCount]
                : new double[nonNaNCount];
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                double x = points[i].X;
                if (!double.IsNaN(x)) buf[k++] = x;
            }
            buf.Sort();
            for (int i = 1; i < nonNaNCount; i++)
                if (buf[i] <= buf[i - 1]) return false;
        }

        // Match Build's corner-anchor checks on OrderBy's sorted sequence [NaNs..., nonNaNs...]:
        //   xs[0] > 0.0  iff !hasNaN && nonNaNCount > 0 && minNonNaN > 0.0
        //   xs[^1] < 1.0 iff nonNaNCount > 0 && maxNonNaN < 1.0
        int knots = n;
        if (!hasEndpoints && nonNaNCount > 0)
        {
            if (!hasNaN && minNonNaN > 0.0) knots++;
            if (maxNonNaN < 1.0) knots++;
        }
        return knots >= 2;
    }

    internal static float Sample(float[] lut, float x)
    {
        float idxF = x * (Size - 1);
        int lo = (int)idxF;
        if (lo < 0) lo = 0; else if (lo > Size - 2) lo = Size - 2;
        float frac = idxF - lo;
        return lut[lo] * (1.0f - frac) + lut[lo + 1] * frac;
    }

    /// <summary>
    /// Build a 256-entry LUT from control points via monotone PCHIP; null = identity.
    ///
    /// <paramref name="hasEndpoints"/> says the first and last point are the curve's OWN black and
    /// white point (see <see cref="FrameParams.CurveHasEndpoints"/>). Those are not anchored to the
    /// corners and the value is held beyond them, so a black point actually clips. Without it the
    /// ends are interior points with the corners implied, and the curve ramps on to (0,0)/(1,1) as
    /// it always did.
    /// </summary>
    internal static float[]? Build(List<(double X, double Y)> points, bool hasEndpoints)
    {
        if (points.Count == 0) return null;
        var pts = points.OrderBy(p => p.X).ToList();
        var xs = pts.Select(p => p.X).ToList();
        var ys = pts.Select(p => p.Y).ToList();

        // Anchor to the corners only for a curve WITHOUT its own endpoints — an S-curve whose
        // shadows and highlights have always ramped on to (0,0) and (1,1).
        //
        // Anchoring a user-placed endpoint is wrong twice over. It defeats the black point (the
        // shadows ramp up out of the origin instead of clipping), and the flat segment it creates
        // forces the shape-preserving derivative to zero AT the endpoint, which bends the straight
        // line the user drew between the two ends — measured up to 0.21 off.
        //
        // With the anchor skipped the user's own points are the only knots, and two knots are
        // exactly a straight line. The flat shoulders come from the hold below, which is not a
        // knot and therefore cannot bend anything — the reason they must not be added as points.
        if (!hasEndpoints)
        {
            if (xs[0] > 0.0) { xs.Insert(0, 0.0); ys.Insert(0, 0.0); }
            if (xs[^1] < 1.0) { xs.Add(1.0); ys.Add(1.0); }
        }
        if (xs.Count < 2) return null;
        for (int i = 1; i < xs.Count; i++)
            if (xs[i] <= xs[i - 1]) return null; // need strictly increasing x

        // Pchip.Eval EXTRAPOLATES outside its knots — it continues the end interval's cubic — so
        // the hold has to be explicit here rather than left to Eval. CurveCanvas samples its
        // preview through the same rule, so what is drawn is what renders.
        double x0 = xs[0], x1 = xs[^1];
        float y0 = (float)Math.Clamp(ys[0], 0.0, 1.0), y1 = (float)Math.Clamp(ys[^1], 0.0, 1.0);

        var pchip = new Pchip(xs.ToArray(), ys.ToArray());
        var lut = new float[Size];
        for (int i = 0; i < Size; i++)
        {
            double t = (double)i / (Size - 1);
            lut[i] = t <= x0 ? y0
                   : t >= x1 ? y1
                   : Math.Clamp((float)pchip.Eval(t), 0.0f, 1.0f);
        }
        return lut;
    }
}
