namespace OpenRevelare.Core;

/// <summary>
/// The canonical form of the density-domain inversion: one affine map per channel.
///
/// WHY THIS EXISTS. Steps 3–5 of the inversion apply, per channel, a scan-exposure shift, a
/// multiplicative <c>wb_high</c>, an additive <c>wb_offset</c>, and then a <c>grade</c> rotation
/// about <c>pivot</c> with <c>d_max</c> subtracted. Every one of those is a per-channel affine
/// operation on density, and the composition of per-channel affine maps is a single per-channel
/// affine map. Eight-plus parameters are therefore expressing six degrees of freedom.
///
/// That over-parameterisation is not cosmetic — it is why calibration ORDER matters today. The
/// shadow and highlight ends compete for the same freedom, so solving the highlight first and the
/// shadow second leaves a different answer than the reverse (measured residual 0.7 versus 0.04;
/// see THEORY.md step 5). In canonical form there is nothing to order: each channel states where
/// black sits and where white sits, and those two facts are independent.
///
/// WHAT THE SIX DEGREES OF FREEDOM MEAN. Splitting the per-channel scale and offset into their
/// shared part and their between-channel difference:
///
///   scale  — shared: the density range
///            between-channel: the highlight colour cast
///   offset — shared: the black level
///            between-channel: the shadow colour cast
///
/// So white balance keeps all four of its colour degrees of freedom. What changes is that it is
/// READ OFF the endpoints rather than applied as a separate stage after them.
///
/// Which is why the two ends are stated as ABSOLUTE per-channel densities — the highlight triple
/// in <see cref="FrameParams.DMaxPerChannel"/>, the shadow triple in
/// <see cref="FrameParams.WbOffset"/>. A correction factor (the old multiplicative <c>wb_high</c>,
/// neutral at 1,1,1) describes the cast only RELATIVE to some other statement of the same
/// endpoint, so it needs that other statement to exist — and then the two compete, which is the
/// bug the endpoint model was introduced to kill. A measured density needs nothing else, and it
/// is also what the user should see: "this channel's white sits at 2.31", not "×0.93".
///
/// This is now the ONLY inversion model. It replaced a grade/pivot chain that described the same
/// two ends with a scalar gamma plus a separately-solved wb_high. See <see cref="For"/>.
/// </summary>
public readonly struct DensityEndpoints
{
    /// <summary>Per-channel slope applied to density. Its between-channel differences ARE the
    /// highlight colour balance.</summary>
    public double[] Scale { get; }

    /// <summary>Per-channel offset added after scaling.</summary>
    public double[] Offset { get; }

    public DensityEndpoints(double[] scale, double[] offset)
    {
        if (scale.Length != 3 || offset.Length != 3)
            throw new ArgumentException("DensityEndpoints requires 3 channels");
        Scale = scale;
        Offset = offset;
    }

    /// <summary>
    /// The canonical map for one channel: <c>D_adj = Scale_c · D + Offset_c</c>, where D is the
    /// film-base-normalised density <c>-log10(T / t_base)</c>.
    /// </summary>
    public double Apply(int channel, double density) => Scale[channel] * density + Offset[channel];

    /// <summary>
    /// The endpoint form proper: each channel's measured highlight density mapped onto the
    /// output range, with the film base already at zero.
    ///
    /// Each channel is normalised by its OWN measured SPAN, so both ends are pinned:
    ///
    /// <code>
    ///   Scale_c  = outRange / (dMax_c - dMin_c)
    ///   Offset_c = -outRange - Scale_c · dMin_c
    /// </code>
    ///
    /// so <c>dMin_c</c> → <c>-outRange</c> (black) and <c>dMax_c</c> → 0 (white), FOR EVERY
    /// CHANNEL — that identity is what the Cineon encoding relies on. In Cineon terms the
    /// two ends are codes 95 and 1023 (1032 in v1/v2). The slope
    /// IS the endpoint relationship, and the between-channel differences in that slope are the
    /// highlight colour balance. This is the DaVinci/Cineon shape — decode, invert, set the two
    /// endpoints — with contrast left to the output transform rather than folded in here.
    ///
    /// <paramref name="outRange"/> is roll-uniform, matching how <see cref="FrameParams.DMax"/>
    /// is established across a roll today, so a flat-lit frame is not stretched on its own.
    ///
    /// BOTH ARGUMENTS ARE ABSOLUTE DENSITIES, in the same units, read off the same picture. There
    /// is no multiplier and no nudge anywhere in here: a channel states where its black is and
    /// where its white is, and the affine map between them follows. That symmetry is the whole
    /// point — it is what makes the two ends independent, so solving one cannot disturb the other
    /// and calibration order stops mattering.
    /// </summary>
    /// <param name="dMaxPerChannel">Per-channel HIGHLIGHT density for negative film (the white end),
    /// or SHADOW density for positive film (the black end). Absolute.</param>
    /// <param name="dMinPerChannel">Per-channel SHADOW density for negative film (the black end),
    /// or HIGHLIGHT density for positive film (the white end), null = all zero. Absolute.</param>
    /// <param name="isPositiveFilm">Whether the film is positive (slide/reversal). When true,
    /// dMin maps to Cineon white (0.0, white) and dMax maps to Cineon 95 (-outRange, black).</param>
    public static DensityEndpoints FromMeasured(double[] dMaxPerChannel, double outRange,
                                                double[]? dMinPerChannel = null,
                                                bool isPositiveFilm = false)
    {
        var scale = new double[3];
        var offset = new double[3];
        for (int c = 0; c < 3; c++)
        {
            double dMin = dMinPerChannel is { Length: 3 } ? dMinPerChannel[c] : 0.0;
            double dMax = dMaxPerChannel[c];
            // Deriving the slope from the SPAN is what keeps both ends pinned:
            // Negative: dMin lands at -outRange and dMax at 0.
            // Positive: dMin lands at 0 and dMax at -outRange.
            // Subtracting a constant instead would drag the white end along with the black one,
            // turning a colour control into a per-channel gain.
            double span = Math.Max(dMax - dMin, 1e-6);
            if (isPositiveFilm)
            {
                scale[c] = -outRange / span;
                offset[c] = -scale[c] * dMin;
            }
            else
            {
                scale[c] = outRange / span;
                offset[c] = -outRange - scale[c] * dMin;
            }
        }
        return new DensityEndpoints(scale, offset);
    }

    /// <summary>
    /// The endpoints the post-LUT inversion slot should use: the roll's two measured ends, one
    /// pair per channel, and nothing else. <see cref="FrameParams.DMaxPerChannel"/> is the white
    /// end (for negative) or black end (for positive), and <see cref="FrameParams.DMinPerChannel"/>
    /// is the black end (for negative) or white end (for positive) — both absolute
    /// densities, so each simply IS its endpoint and there is no second parameter left to double
    /// it with. The range is a constant, so it cannot compete with them either.
    /// </summary>
    public static DensityEndpoints For(FrameParams cal) =>
        For(cal, ColorPipelineVersion.ManagedV2);

    public static DensityEndpoints For(FrameParams cal, ColorPipelineVersion version) =>
        FromMeasured(cal.DMaxPerChannel, FrameParams.OutputRangeFor(version), cal.DMinPerChannel, cal.IsPositiveFilm);

    /// <summary>
    /// The Cineon code an absolute density lands on in one channel — <see cref="Apply"/> read in
    /// the encoding's units (<see cref="LogEncoding"/>: <c>code = white + D_adj / 0.002</c>). This is
    /// what a neutral-grey pick reports back, so the user can see where their card sits against
    /// the standard's <see cref="FrameParams.CineonGreyCode"/>.
    /// </summary>
    public double CodeOf(int channel, double density) =>
        CodeOf(channel, density, ColorPipelineVersion.ManagedV2);

    public double CodeOf(int channel, double density, ColorPipelineVersion version) =>
        FrameParams.CineonWhiteCodeFor(version) + Apply(channel, density) / FrameParams.CineonDensityPerCode;

    /// <summary>
    /// The highlight endpoint that lands a measured NEUTRAL patch on one Cineon code in every
    /// channel — the grey card pinned to the standard's 18% grey
    /// (<see cref="FrameParams.CineonGreyCode"/>), or to any other code the caller names.
    ///
    /// With the black end pinned by the film base, each channel has one degree of freedom left:
    /// its span <c>s_c = dMax_c − dMin_c</c>. "This patch is neutral" fixes the RATIOS between the
    /// spans; landing it on a NAMED code spends the shared factor too, so the card decides both
    /// balance AND placement — the picture's brightness moves to where the standard says a card
    /// belongs. That is the LAD-style absolute anchor: the one input a roll can have that is
    /// entitled to set exposure, because unlike a net's prior a card is a measurement of the scene.
    /// It makes D_max a placement derived from the card rather than the film's measured density
    /// ceiling, which is what a card is for.
    ///
    /// This is <see cref="FilmBase.SampleWbHighFromRect"/>'s measurement moved from the white
    /// end to the mid-tones: sampling a highlight asserts neutrality at the white endpoint, sampling a card
    /// asserts it at 470. The two are ALTERNATIVES, not a pair — one neutral point per channel
    /// determines the affine, so whichever is written last wins, and on a stock whose three dye
    /// curves are not parallel a card-balanced roll can still carry a residual cast at the very
    /// top (or a highlight-balanced one in the mid-tones). Skin and mid-tones sit next to the
    /// card; that is the trade a card buys.
    ///
    /// Algebra: the card must sit at <c>D_adj = −(white − code)·0.002</c>, i.e.
    /// <c>outRange·x_c/s_c − outRange = −(white − code)·0.002</c>, so
    /// <c>s_c = x_c · outRange / (outRange − (white − code)·0.002)</c>. For 470 the factor is
    /// 1.856/0.750 in DiV3 or 1.874/0.750 in v1/v2 — a typical C-41 card at 0.6–0.9 above base gives spans of 1.5–2.2,
    /// the same range roll calibration measures.
    ///
    /// For positive film, the card sits at D_adj = −dropBelowWhite, so
    /// <c>−outRange · x_c / s_c = −(white − code)·0.002</c>, yielding
    /// <c>s_c = x_c · outRange / ((white − code)·0.002)</c>.
    /// </summary>
    public static double[] HighlightFromNeutralAtCode(double[] dGrey, double[] dMin, double code,
                                                     bool isPositiveFilm = false,
                                                     ColorPipelineVersion version = ColorPipelineVersion.ManagedV2)
    {
        double white = FrameParams.CineonWhiteCodeFor(version);
        double range = FrameParams.OutputRangeFor(version);
        double dropBelowWhite = (white - code) * FrameParams.CineonDensityPerCode;
        if (!(code > FrameParams.CineonBlackCode && code < white))
            throw new ArgumentOutOfRangeException(nameof(code), code,
                $"target code must lie inside the Cineon domain (95, {white})");
        double[] x = SpanAbove(dGrey, dMin);
        var dMax = new double[3];
        if (isPositiveFilm)
        {
            if (dropBelowWhite <= 1e-6)
                throw new ArgumentOutOfRangeException(nameof(code), code,
                    $"target code must lie below Cineon white code ({white})");
            double factor = range / dropBelowWhite;
            for (int c = 0; c < 3; c++) dMax[c] = dMin[c] + factor * x[c];
        }
        else
        {
            double denom = range - dropBelowWhite;
            if (denom <= 1e-6)
                throw new ArgumentOutOfRangeException(nameof(code), code,
                    $"target code must lie inside the Cineon domain (95, {white})");
            double factor = range / denom;
            for (int c = 0; c < 3; c++) dMax[c] = dMin[c] + factor * x[c];
        }
        return dMax;
    }

    /// <summary>
    /// Give BOTH ends one shared span, so the endpoint pair carries colour at the WHITE end only.
    ///
    /// NEGATIVE FILM NEEDS THE PER-CHANNEL SPANS. The three dye layers sit behind an orange mask
    /// whose density differs per channel, so "each channel's span" is exactly the mask + highlight
    /// balance being solved — dividing them out is the 去色罩 this model exists to do.
    ///
    /// POSITIVE FILM DOES NOT. There is no mask: the clear base is the neutral reference, and it is
    /// already pinned by D_min at Cineon white, per channel, in <see cref="FromMeasured"/>. What is
    /// left over in the measured D_max triple is NOT a film property — the densest content on a
    /// slide is dense dye (not a neutral), mixed with whatever the frame's frame margin and the
    /// scene's own colour happen to be. Feeding those differences in as per-channel contrast tints
    /// every tone between the ends.
    ///
    /// Measured on the real slide roll, frame DSC02015 solved spans of
    /// (0.61, 0.93, 1.73) — blue nearly 3x red — and rendered a deep cyan-blue wash; the same frame
    /// with a shared span (1.09) renders as an ordinary neutral interior. Frame DSC02016 was the
    /// mild case (spans 2.70, 2.66, 2.62) where the two answers coincide.
    ///
    /// The shared value is the MEAN of the measured spans: it is the least-squares estimate of the
    /// one contrast the film really has, and it neither inflates the range (which would clip the
    /// deepest shadow) nor shrinks it (which would flatten the picture) the way max/min would.
    ///
    /// A grey card does NOT go through here: <see cref="HighlightFromNeutralAtCode"/> solves
    /// per-channel spans from a measured neutral, which is a real colour measurement and must be
    /// kept.
    /// </summary>
    /// <param name="dMaxPerChannel">Absolute black-end densities.</param>
    /// <param name="dMinPerChannel">Absolute white-end densities, the anchor the span is added to.</param>
    /// <param name="isPositiveFilm">False returns the input untouched, so negatives keep their
    /// per-channel mask solve.</param>
    public static double[] SharedSpanEndpoints(double[] dMaxPerChannel, double[] dMinPerChannel,
                                               bool isPositiveFilm)
    {
        if (!isPositiveFilm) return (double[])dMaxPerChannel.Clone();
        if (dMaxPerChannel.Length != 3 || dMinPerChannel.Length != 3)
            throw new ArgumentException("DensityEndpoints requires 3 channels");
        double mean = 0.0;
        for (int c = 0; c < 3; c++) mean += dMaxPerChannel[c] - dMinPerChannel[c];
        mean /= 3.0;
        var res = new double[3];
        for (int c = 0; c < 3; c++) res[c] = dMinPerChannel[c] + mean;
        return res;
    }

    /// <summary>A patch's density above the black end, per channel; rejects a patch that is not
    /// denser than the base in every channel (a rect that landed on the base, or a black end
    /// sampled from picture content).</summary>
    private static double[] SpanAbove(double[] d, double[] dMin)
    {
        if (d.Length != 3 || dMin.Length != 3)
            throw new ArgumentException("DensityEndpoints requires 3 channels");
        var x = new double[3];
        for (int c = 0; c < 3; c++)
        {
            x[c] = d[c] - dMin[c];
            if (!(x[c] > 1e-3))
                throw new ArgumentException(CoreText.F(
                    $"采样区不比黑端浓（D = {d[0]:F3}, {d[1]:F3}, {d[2]:F3} · D_min = {dMin[0]:F3}, {dMin[1]:F3}, {dMin[2]:F3}）· 请框画面里的灰卡，并确认黑端已标定为片基"));
        }
        return x;
    }

    /// <summary>
    /// Inverse of <see cref="Apply"/>: recovers the pre-step-5 density from an adjusted one.
    /// The Deep-WB solve needs this to reason backwards from a rendered positive
    /// (see <see cref="WhiteBalance.SrgbToPreStep4Density"/>), and it stays a closed form
    /// because the map is affine — which is the property that lets grade be retired without
    /// giving up the solver.
    /// </summary>
    public double Invert(int channel, double adjusted) => (adjusted - Offset[channel]) / Scale[channel];
}
