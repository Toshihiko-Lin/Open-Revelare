using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace OpenRevelare.Core;

/// <summary>
/// Stage 1 stores the calibrated density as 10^D. Take log10 before applying
/// any printer lights, scene-linear colour transform or display rendering.
/// DiV3 maps -1.856..0 D to 95..1023 at 0.002 D/code. Grades may extend
/// beyond that interval. V1/V2 retain their original 95..1032 placement.
/// Code 685 denotes diffuse white within the negative's usable latitude.
/// </summary>
public static class LogEncoding
{
    /// <summary>10-bit full scale — the divisor that turns a Cineon code into a normalised
    /// float. NOT 1024: the code range is 0..1023, so 1023 is what maps to 1.0.</summary>
    private const double CodeFullScale = FrameParams.CineonStandardWhiteCode;

    private const float Pivot = (float)FrameParams.CineonGreyCode;
    private const float CodesPerDensity = (float)(1 / DensityPerCode);

    private static (float Red, float Green, float Blue, float Contrast) DiGrade(FrameParams? cal)
    {
        if (cal is null || cal.IsPositiveFilm || cal.RenderWorkflow != RenderWorkflowMode.CinemaDi)
            return (0, 0, 0, 1);
        double exposure = cal.PrintExposureEv * FrameParams.CineonCodesPerStop;
        float Shift(int c) => (float)(exposure + (cal.Monochrome ? 0 : cal.PrinterLights[c])
            * FrameParams.CineonCodesPerPrinterPoint);
        return (Shift(0), Shift(1), Shift(2), MathF.Pow(2f, (float)cal.PrintContrast));
    }

    /// <summary>Encode positive exponential density as signed q/1023. Only cube sampling
    /// limits valid codes to the declared domain.</summary>
    public static void ToCineonDi(float[] data, FrameParams? cal = null)
    {
        var (r, g, b, contrast) = DiGrade(cal);
        // Three vectors advance by exactly eight RGB pixels. Keep the code-space
        // pivot and division in their original order for signed grades and round trips.
        var (rgb, brg, gbr) = FastColorMath.RepeatRgb(r, g, b);
        ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
        {
            int i = from;
            if (Vector256.IsHardwareAccelerated)
            {
                for (; i <= to - 24; i += 24)
                {
                    EncodeEight(data, i, rgb, contrast);
                    EncodeEight(data, i + 8, brg, contrast);
                    EncodeEight(data, i + 16, gbr, contrast);
                }
            }
            for (; i < to; i += 3)
            {
                data[i] = Encode(data[i], r, contrast);
                data[i + 1] = Encode(data[i + 1], g, contrast);
                data[i + 2] = Encode(data[i + 2], b, contrast);
            }
        });
        // This public API also accepts individual samples and partial triples.
        int end = data.Length / 3 * 3;
        if (end < data.Length) data[end] = Encode(data[end], r, contrast);
        if (end + 1 < data.Length) data[end + 1] = Encode(data[end + 1], g, contrast);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Encode(float v, float shift, float contrast)
    {
        if (!float.IsFinite(v) || v <= 0) return 0;
        float code = (float)CodeFullScale + FastColorMath.FastLog10(v) * CodesPerDensity + shift;
        return (Pivot + contrast * (code - Pivot)) / (float)CodeFullScale;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EncodeEight(float[] data, int i, Vector256<float> shift, float contrast)
    {
        var v = Vector256.LoadUnsafe(ref data[i]);
        // One unsigned range check excludes negative, zero, subnormal and non-finite lanes.
        if (!Vector256.LessThanAll(v.AsUInt32() - Vector256.Create(0x00800000u), Vector256.Create(0x7f000000u)))
        {
            for (int j = 0; j < 8; j++) data[i + j] = Encode(data[i + j], shift[j], contrast);
            return;
        }
        var full = Vector256.Create((float)CodeFullScale);
        var pivot = Vector256.Create(Pivot);
        var code = full + FastColorMath.Log10PositiveNormal(v) * CodesPerDensity + shift;
        ((pivot + contrast * (code - pivot)) / full).StoreUnsafe(ref data[i]);
    }

    /// <summary>Undo contrast first, then printer offsets, including signed codes below zero.</summary>
    public static void FromCineonDi(float[] data, FrameParams? cal = null)
    {
        var (r, g, b, contrast) = DiGrade(cal);
        float inverse = 1f / contrast;
        float Decode(float v, float shift)
        {
            float code = Pivot + (v * (float)CodeFullScale - Pivot) * inverse - shift;
            return MathF.Pow(10f, (code - (float)CodeFullScale) * (float)DensityPerCode);
        }
        ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
        {
            for (int i = from; i < to; i += 3)
            {
                data[i] = Decode(data[i], r);
                data[i + 1] = Decode(data[i + 1], g);
                data[i + 2] = Decode(data[i + 2], b);
            }
        });
        int end = data.Length / 3 * 3;
        if (end < data.Length) data[end] = Decode(data[end], r);
        if (end + 1 < data.Length) data[end + 1] = Decode(data[end + 1], g);
    }

    /// <summary>
    /// Frozen v1/v2 white endpoint, the code
    /// <see cref="FrameParams.DMaxPerChannel"/> maps to by definition.
    ///
    /// D_max is the FILM's density ceiling, not the picture's white. A well-exposed frame's
    /// highlight sits below it, and therefore below 1032; raising D_max slides the picture down
    /// the code axis, which is how a user places their white where a downstream print stock wants
    /// it (around 685, the 90% diffuse white those cubes are characterised against). That
    /// placement is a calibration decision and belongs to the user, so it is NOT baked in here.
    /// </summary>
    private const double WhiteCode = FrameParams.CineonWhiteCode;

    /// <summary>
    /// The code the roll's BLACK end lands on — the bottom of the Cineon domain, and the code
    /// <see cref="FrameParams.DMinPerChannel"/> maps to by definition.
    /// </summary>
    private const double BlackCode = FrameParams.CineonBlackCode;

    /// <summary>
    /// Density per code — Cineon's defining step, shared with
    /// <see cref="FrameParams.OutputRange"/> so the two cannot disagree about the scale.
    /// </summary>
    private const double DensityPerCode = FrameParams.CineonDensityPerCode;

    /// <summary>
    /// Normalised Cineon value for the black end, <c>D_adj = -OutputRange</c>. ≈ 0.0929.
    ///
    /// THIS IS NOT DISPLAY BLACK. Code 95 is where the film base sits once the roll is calibrated,
    /// and in the log domain a calibrated base reads as a grey, not as zero. It only becomes black
    /// when a display rendering — <see cref="ColorPipeline.CineonToDisplay"/>, or a print-film
    /// cube — takes it there.
    /// </summary>
    public static readonly float Black = (float)(BlackCode / CodeFullScale);

    /// <summary>Normalised Cineon value for the white end, <c>D_adj = 0</c>. ≈ 1.0088.
    ///
    /// Frozen v1/v2 value. DiV3 places the calibrated white endpoint at 1.0.</summary>
    public static readonly float White = (float)(WhiteCode / CodeFullScale);

    /// <summary>
    /// Normalised Cineon value for an 18% scene grey — code <see cref="FrameParams.CineonGreyCode"/>
    /// (470). Reported for diagnostics rather than used by the transform; the anchors above
    /// define the mapping on their own.
    ///
    /// This used to be computed as <c>1032 + log10(0.18)/0.002</c> ≈ code 660, which treats the
    /// encoding ceiling as the scene's 100% white and density as scene log-exposure at gamma 1.
    /// Neither holds: 1032 is the FILM's density ceiling (picture white sits at 685) and the
    /// rendering divides by a 0.6 print response. Under that rendering 18% grey is at 470, the
    /// standard's own number, so it is read from the one constant rather than re-derived here.
    /// </summary>
    public static readonly float MidGrey = (float)(FrameParams.CineonGreyCode / CodeFullScale);

    /// <summary>
    /// Converts the linear positive Stage 1 produces into normalised Cineon code values, in
    /// place.
    ///
    /// THE INPUT IS <c>10^D_adj</c>, straight from Stage 1. It used to be
    /// <c>(10^D_adj - floor)/(1 - floor)</c> — Stage 1 normalised the sampled base to linear zero
    /// before handing over — and this function undid that normalisation before taking its
    /// logarithm. Both halves are gone: the normalisation was Stage 1 deciding, on the display
    /// rendering's behalf, that the film base is black, which is a decision the Cineon domain does
    /// not get to make. See <see cref="Pipeline.ProcessFrame"/>.
    ///
    /// Values at or below zero (sprocket cores, scan borders, RAW padding) would take the log to
    /// -infinity, so they clamp to the encoding's black rather than running off the bottom.
    /// </summary>
    public static void ToCineon(float[] data)
    {
        const float invDensityPerCode = (float)(1.0 / (DensityPerCode * CodeFullScale));
        const float whiteNorm = (float)(WhiteCode / CodeFullScale);
        const float blackNorm = (float)(BlackCode / CodeFullScale);

        ParallelSweep.Over(data.Length, (from, to) =>
        {
            for (int i = from; i < to; i++)
            {
                float v = data[i];
                data[i] = v > 0.0f
                    ? MathF.Max(whiteNorm + MathF.Log10(v) * invDensityPerCode, blackNorm)
                    : blackNorm;
            }
        });
    }

    /// <summary>
    /// The inverse of <see cref="ToCineon"/> — normalised Cineon back to the linear positive
    /// <c>10^D_adj</c>.
    ///
    /// Exact rather than approximate: the pair is a logarithm and its exponential about the same
    /// two constants, so a round trip is accurate to ~1e-7 relative in float32 — four orders below
    /// a cube's own 33³ interpolation error. The clamp at black is not inverted, by design: it
    /// discards nothing a picture contains, only the -infinity that T=0 would produce.
    /// </summary>
    public static void FromCineon(float[] data)
    {
        const float densityPerCodeScaled = (float)(DensityPerCode * CodeFullScale);
        const float whiteNorm = (float)(WhiteCode / CodeFullScale);

        ParallelSweep.Over(data.Length, (from, to) =>
        {
            for (int i = from; i < to; i++)
                data[i] = MathF.Pow(10.0f, (data[i] - whiteNorm) * densityPerCodeScaled);
        });
    }
}
