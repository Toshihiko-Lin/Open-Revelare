namespace OpenRevelare.Core;

/// <summary>What physical evidence the automatic roll-base estimate actually used.</summary>
public enum FilmBaseEvidence
{
    /// <summary>A stable dense film-side mode isolated below a measured light-board cut.</summary>
    PhysicalMode,
    /// <summary>A separated bare-carrier cluster detected along a frame edge.</summary>
    PhysicalEdgeSliver,
    /// <summary>No bare carrier was found; the brightest picture content is only a proxy.</summary>
    ContentInference,
}

/// <summary>An automatic film-base value together with auditable evidence and uncertainty.</summary>
public sealed record FilmBaseEstimate(
    double[] TBase,
    FilmBaseEvidence Evidence,
    double Confidence,
    int SupportingFrames,
    int TotalFrames,
    double LogDispersion,
    bool QuantizationRisk);

/// <summary>The roll's scene-derived white endpoint and the risks hidden by a bare RGB triple.</summary>
public sealed record HighlightEndpointEstimate(
    double[] Density,
    double Confidence,
    int CandidateFrames,
    int TotalFrames,
    double EffectiveFrames,
    int RepresentativeFrame,
    double LogChromaDispersion,
    double HeadroomPercentile,
    bool ClippingRisk,
    bool QuantizationRisk);

/// <summary>
/// Film-base / D_max / white-balance sampling — port of negative/film_base.py.
///
/// These produce the SCALAR + (3,) parameters the inversion consumes
/// (<see cref="FrameParams.TBase"/>, <see cref="FrameParams.DMaxPerChannel"/>, wb_high/wb_offset):
/// the caller samples them once from user-selected rects (or a whole roll) and then
/// feeds them to every frame.
///
/// Sampling ORDER matters: the inversion applies D_corr[c] = D[c]*wb_high[c] + wb_offset[c],
/// so wb_offset (additive, shadow end) must be sampled BEFORE wb_high (multiplicative,
/// highlight end) — wb_high is then solved with the offset folded in. Doing it the other
/// way makes the two fight each other. See the Python docstrings for the derivation.
/// </summary>
public static class FilmBase
{
    /// <inheritdoc cref="FilmBaseRollEstimator.EstimateTBaseFromEdgeSliver"/>
    public static double[]? EstimateTBaseFromEdgeSliver(ImageBuffer image,
                                                        ImageBuffer? valueImage = null,
                                                        bool allowNeutralCarrier = false,
                                                        double? upperLumaCut = null)
        => FilmBaseRollEstimator.EstimateTBaseFromEdgeSliver(image, valueImage, allowNeutralCarrier, upperLumaCut);

    /// <inheritdoc cref="FilmBaseRollEstimator.EstimateTBaseByMode"/>
    public static double[]? EstimateTBaseByMode(ImageBuffer image,
                                                double? sprocketThreshold = null,
                                                ImageBuffer? valueImage = null)
        => FilmBaseRollEstimator.EstimateTBaseByMode(image, sprocketThreshold, valueImage);

    /// <inheritdoc cref="FilmBaseRollEstimator.EstimateTBaseByModeFromRoll"/>
    public static double[]? EstimateTBaseByModeFromRoll(IReadOnlyList<ImageBuffer> images,
                                                        double? sprocketThreshold = null,
                                                        IReadOnlyList<ImageBuffer>? valueImages = null)
        => FilmBaseRollEstimator.EstimateTBaseByModeFromRoll(images, sprocketThreshold, valueImages);

    /// <inheritdoc cref="FilmBaseRollEstimator.EstimateTBaseFromEdgeSliverFromRoll"/>
    public static double[]? EstimateTBaseFromEdgeSliverFromRoll(
        IReadOnlyList<ImageBuffer> images, IReadOnlyList<ImageBuffer>? valueImages = null,
        bool allowNeutralCarrier = false, double? upperLumaCut = null)
        => FilmBaseRollEstimator.EstimateTBaseFromEdgeSliverFromRoll(
            images, valueImages, allowNeutralCarrier, upperLumaCut);

    /// <inheritdoc cref="FilmBaseRollEstimator.EstimateTBaseFromRollDetailed"/>
    public static FilmBaseEstimate EstimateTBaseFromRollDetailed(
        IReadOnlyList<ImageBuffer> images,
        double? sprocketThreshold = null,
        IReadOnlyList<ImageBuffer>? valueImages = null,
        bool allowNeutralCarrier = false)
        => FilmBaseRollEstimator.EstimateTBaseFromRollDetailed(
            images, sprocketThreshold, valueImages, allowNeutralCarrier);

    /// <inheritdoc cref="FilmBaseHighlightEstimator.DetectDMaxFromRoll"/>
    public static double? DetectDMaxFromRoll(IReadOnlyList<ImageBuffer> images, double[] tBase,
                                             double rollPercentile = 90.0,
                                             IReadOnlyList<ImageBuffer>? masks = null,
                                             double? sprocketThreshold = null)
        => FilmBaseHighlightEstimator.DetectDMaxFromRoll(images, tBase, rollPercentile, masks, sprocketThreshold);

    /// <inheritdoc cref="FilmBaseHighlightStats.AdaptiveHeadroomPercentile"/>
    public static double AdaptiveHeadroomPercentile(double effectiveFrames)
        => FilmBaseHighlightStats.AdaptiveHeadroomPercentile(effectiveFrames);

    /// <inheritdoc cref="FilmBaseHighlightEstimator.DetectDMaxPerChannelFromRoll"/>
    public static double[]? DetectDMaxPerChannelFromRoll(
        IReadOnlyList<ImageBuffer> images, double[] tBase, double rollPercentile = 90.0,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        double edgeInset = 0.05, bool protectIndependentChannelExtrema = true)
        => FilmBaseHighlightEstimator.DetectDMaxPerChannelFromRoll(
            images, tBase, rollPercentile, masks, sprocketThreshold, edgeInset,
            protectIndependentChannelExtrema);

    /// <summary>
    /// The two border insets the endpoint detector chooses between. 0.05 is the long-standing
    /// value and is right for a NEGATIVE: its frame margin is the brightest thing on the film
    /// (bare orange base), so it never competes for the densest-content endpoint, and the inset only
    /// has to clear the hard film-edge line. A POSITIVE is the opposite — reversal processing fogs
    /// the unexposed margin, making the rebate the DENSEST thing in the frame, denser than any
    /// shadow in the picture — so a scan that still contains that margin needs a wider inset.
    /// </summary>
    public const double TightBorderInsetForMeasurement = 0.05;   // clears the film-edge line

    public const double WideBorderInsetForMeasurement = 0.15;    // also clears a slide's unexposed margin

    /// <inheritdoc cref="FilmBaseHighlightEstimator.DetectDMaxPerChannelResolvingBorderInset"/>
    public static HighlightEndpointEstimate? DetectDMaxPerChannelResolvingBorderInset(
        IReadOnlyList<ImageBuffer> images, double[] tBase, double rollPercentile = 90.0,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        bool protectIndependentChannelExtrema = true, bool positiveFilm = false)
        => FilmBaseHighlightEstimator.DetectDMaxPerChannelResolvingBorderInset(
            images, tBase, rollPercentile, masks, sprocketThreshold, protectIndependentChannelExtrema,
            positiveFilm);

    /// <inheritdoc cref="FilmBaseHighlightEstimator.DetectDMaxPerChannelFromRollDetailed"/>
    public static HighlightEndpointEstimate? DetectDMaxPerChannelFromRollDetailed(
        IReadOnlyList<ImageBuffer> images, double[] tBase, double rollPercentile = 90.0,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        double edgeInset = 0.05, bool protectIndependentChannelExtrema = true)
        => FilmBaseHighlightEstimator.DetectDMaxPerChannelFromRollDetailed(
            images, tBase, rollPercentile, masks, sprocketThreshold, edgeInset,
            protectIndependentChannelExtrema);

    /// <inheritdoc cref="FilmBaseHighlightStats.PickQualityWeightedLogChromaMedoid"/>
    public static int PickQualityWeightedLogChromaMedoid(
        IReadOnlyList<double[]> perFrame,
        IReadOnlyList<double>? qualityWeights = null)
        => FilmBaseHighlightStats.PickQualityWeightedLogChromaMedoid(perFrame, qualityWeights);

    /// <inheritdoc cref="FilmBaseHighlightStats.QualityWeightedEffectiveFrames"/>
    public static double QualityWeightedEffectiveFrames(IReadOnlyList<double> weights)
        => FilmBaseHighlightStats.QualityWeightedEffectiveFrames(weights);

    /// <inheritdoc cref="FilmBaseHighlightStats.WeightedPercentile"/>
    public static double WeightedPercentile(
        IReadOnlyList<double> values,
        IReadOnlyList<double> weights,
        double percentile)
        => FilmBaseHighlightStats.WeightedPercentile(values, weights, percentile);

    /// <inheritdoc cref="FilmBaseHighlightStats.RescaleToClearChannelMax"/>
    public static double[] RescaleToClearChannelMax(double[] endpoint, double[] channelMax)
        => FilmBaseHighlightStats.RescaleToClearChannelMax(endpoint, channelMax);

    /// <inheritdoc cref="FilmBaseHighlightStats.MaxChannelDensityFromRoll"/>
    public static double[] MaxChannelDensityFromRoll(
        IReadOnlyList<ImageBuffer> images, double[] tBase,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        double edgeInset = 0.05)
        => FilmBaseHighlightStats.MaxChannelDensityFromRoll(images, tBase, masks, sprocketThreshold, edgeInset);

    /// <inheritdoc cref="FilmBaseSampling.HighDensityKeepMask"/>
    public static bool[] HighDensityKeepMask(ImageBuffer maskFrame, double? sprocketThreshold)
        => FilmBaseSampling.HighDensityKeepMask(maskFrame, sprocketThreshold);

    /// <inheritdoc cref="FilmBaseSampling.SampleTBase"/>
    public static double[] SampleTBase(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                       double blurSigma = 3.0)
        => FilmBaseSampling.SampleTBase(image, rect, blurSigma);

    /// <inheritdoc cref="FilmBaseSampling.SampleTransmission"/>
    public static double[] SampleTransmission(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                              double blurSigma = 3.0, bool quantise = false)
        => FilmBaseSampling.SampleTransmission(image, rect, blurSigma, quantise);

    /// <inheritdoc cref="FilmBaseHighlightStats.DetectDMax(ImageBuffer)"/>
    public static double DetectDMax(ImageBuffer image)
        => FilmBaseHighlightStats.DetectDMax(image);

    /// <inheritdoc cref="FilmBaseHighlightStats.DetectDMax(ImageBuffer, ImageBuffer, double?)"/>
    public static double DetectDMax(ImageBuffer image, ImageBuffer? maskFrame,
                                    double? sprocketThreshold)
        => FilmBaseHighlightStats.DetectDMax(image, maskFrame, sprocketThreshold);

    /// <inheritdoc cref="FilmBaseHighlightStats.DetectDMaxPerChannel(ImageBuffer)"/>
    public static double[] DetectDMaxPerChannel(ImageBuffer image)
        => FilmBaseHighlightStats.DetectDMaxPerChannel(image);

    /// <inheritdoc cref="FilmBaseHighlightStats.DetectDMaxPerChannel(ImageBuffer, ImageBuffer, double?)"/>
    public static double[] DetectDMaxPerChannel(ImageBuffer image, ImageBuffer? maskFrame,
                                                double? sprocketThreshold)
        => FilmBaseHighlightStats.DetectDMaxPerChannel(image, maskFrame, sprocketThreshold);

    /// <inheritdoc cref="FilmBaseSampling.SampleDMaxFromRect"/>
    public static double SampleDMaxFromRect(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                            double[] tBase, double blurSigma = 3.0)
        => FilmBaseSampling.SampleDMaxFromRect(image, rect, tBase, blurSigma);

    /// <inheritdoc cref="FilmBaseSampling.SampleDMaxPerChannelFromRect"/>
    public static double[] SampleDMaxPerChannelFromRect(
        ImageBuffer image, (double X, double Y, double W, double H) rect,
        double[] tBase, double blurSigma = 3.0)
        => FilmBaseSampling.SampleDMaxPerChannelFromRect(image, rect, tBase, blurSigma);

    /// <inheritdoc cref="FilmBaseSampling.SampleWbHighFromRect"/>
    public static double[] SampleWbHighFromRect(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                                double[] tBase, double blurSigma = 3.0)
        => FilmBaseSampling.SampleWbHighFromRect(image, rect, tBase, blurSigma);

    /// <inheritdoc cref="FilmBaseSampling.SampleWbOffsetFromRect"/>
    public static double[] SampleWbOffsetFromRect(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                                  double[] tBase, double blurSigma = 3.0)
        => FilmBaseSampling.SampleWbOffsetFromRect(image, rect, tBase, blurSigma);

    /// <inheritdoc cref="FilmBasePositiveEstimator.EstimatePositiveWhiteEndFromRoll"/>
    public static double[]? EstimatePositiveWhiteEndFromRoll(
        IReadOnlyList<ImageBuffer> pictures, double outlierFactor = 1.6)
        => FilmBasePositiveEstimator.EstimatePositiveWhiteEndFromRoll(pictures, outlierFactor);

    /// <inheritdoc cref="FilmBasePositiveEstimator.EstimateWhiteEndFromPerforations"/>
    public static double[]? EstimateWhiteEndFromPerforations(
        IReadOnlyList<ImageBuffer> uncroppedFrames, double outlierFactor = 1.6)
        => FilmBasePositiveEstimator.EstimateWhiteEndFromPerforations(uncroppedFrames, outlierFactor);

    /// <inheritdoc cref="FilmBasePositiveEstimator.EstimateBlackSpanFromPerforations"/>
    public static double[]? EstimateBlackSpanFromPerforations(
        IReadOnlyList<ImageBuffer> uncroppedFrames, double outlierFactor = 1.6)
        => FilmBasePositiveEstimator.EstimateBlackSpanFromPerforations(uncroppedFrames, outlierFactor);

    /// <inheritdoc cref="FilmBasePositiveEstimator.PoolBlackSpans"/>
    public static double[]? PoolBlackSpans(
        IReadOnlyList<double[]> blackSpans, double outlierFactor = 1.6)
        => FilmBasePositiveEstimator.PoolBlackSpans(blackSpans, outlierFactor);

    /// <inheritdoc cref="FilmBasePositiveEstimator.KeepWhiteEndAtBrightEnd"/>
    public static double[] KeepWhiteEndAtBrightEnd(double[] tBase, ImageBuffer image)
        => FilmBasePositiveEstimator.KeepWhiteEndAtBrightEnd(tBase, image);

    /// <inheritdoc cref="FilmBaseRollEstimator.EstimateTBaseFromRoll"/>
    public static double[] EstimateTBaseFromRoll(IReadOnlyList<ImageBuffer> images,
                                                 double? sprocketThreshold = null,
                                                 IReadOnlyList<ImageBuffer>? valueImages = null)
        => FilmBaseRollEstimator.EstimateTBaseFromRoll(images, sprocketThreshold, valueImages);

    /// <inheritdoc cref="FilmBaseHighlightEstimator.AutoWbHighFromRoll"/>
    public static double[] AutoWbHighFromRoll(IReadOnlyList<ImageBuffer> images,
                                              double[] tBase,
                                              double? sprocketThreshold = null,
                                              IReadOnlyList<ImageBuffer>? valueImages = null,
                                              double edgeInset = 0.05,
                                              double highlightPct = 99.5)
        => FilmBaseHighlightEstimator.AutoWbHighFromRoll(
            images, tBase, sprocketThreshold, valueImages, edgeInset, highlightPct);

    /// <inheritdoc cref="FilmBaseHighlightEstimator.HighlightDensityFromRoll"/>
    public static double[] HighlightDensityFromRoll(IReadOnlyList<ImageBuffer> images,
                                                    double[] tBase,
                                                    double? sprocketThreshold = null,
                                                    IReadOnlyList<ImageBuffer>? valueImages = null,
                                                    double edgeInset = 0.05,
                                                    double highlightPct = 99.5)
        => FilmBaseHighlightEstimator.HighlightDensityFromRoll(
            images, tBase, sprocketThreshold, valueImages, edgeInset, highlightPct);
}
