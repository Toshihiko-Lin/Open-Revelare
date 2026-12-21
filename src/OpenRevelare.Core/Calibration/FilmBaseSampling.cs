namespace OpenRevelare.Core;

internal static class FilmBaseSampling
{
    private const double Truncate = 4.0;

    /// <summary>
    /// Is this pixel usable for measuring an ENDPOINT?
    ///
    /// Two independent rejections, because there are two different ways a sample can carry no
    /// endpoint information and each is invisible to the other's test:
    ///
    /// TOTAL density at or above <see cref="FrameParams.RealDensityCeiling"/> — an opaque sprocket
    /// hole, a mask card, a film-frame edge. The whole pixel is light-blocking, so it is rejected
    /// as ONE physical sample rather than per channel; dropping channels independently here would
    /// bias the endpoints against each other, which is the very thing they are supposed to measure.
    ///
    /// ANY SINGLE CHANNEL pinned at <see cref="FrameParams.DensityCeiling"/> — that channel
    /// underflowed to zero transmittance and <see cref="FrameParams.DensityOf"/> clamped it. The
    /// clamp value is a FLOOR ARTEFACT, not a measurement: the real density is unknown and merely
    /// at-least-this. Averaging it into an endpoint states a density the film never had.
    ///
    /// WHY THE TOTAL TEST DOES NOT CATCH THAT. A pixel whose blue underflowed while red and green
    /// are ordinary picture tones scores (1.9 + 1.7 + 4.0)/3 = 2.5, comfortably under the 3.0
    /// ceiling, and is kept — carrying a fabricated 4.0 into the blue endpoint. On a scan whose
    /// blue channel was crushed to code 0 over 11.66% of the frame, the co-sited top tail is made
    /// almost entirely of such pixels, and the blue endpoint came out at 6.8 — a transmittance of
    /// 1/6,800,000, where the file's own bit depth cannot express more than about 2.4. The
    /// no-clip rescale then lifted all three endpoints ~1.75x to clear it, crushing the blue slope
    /// to two thirds of its correct value and throwing the frame yellow.
    ///
    /// The underflow itself is a property of the FILE and cannot be undone here — this only stops
    /// it from being read as a measurement.
    /// </summary>
    internal static bool IsEndpointSample(double d0, double d1, double d2)
    {
        if ((d0 + d1 + d2) / 3.0 >= FrameParams.RealDensityCeiling) return false;
        return d0 < FrameParams.DensityCeiling
            && d1 < FrameParams.DensityCeiling
            && d2 < FrameParams.DensityCeiling;
    }

    /// <summary>
    /// The largest density uncertainty an endpoint sample may carry, in density units.
    ///
    /// A sample's density is only as trustworthy as the quantisation step it sits on, and near
    /// black that step is enormous: on 8-bit, code 1 to 2 is 0.301 D and code 2 to 3 is 0.176.
    /// Samples whose neighbouring code is further away than this in density are not measurements,
    /// they are quantisation — and they always err toward TOO DENSE, because the lowest code maps
    /// to the highest density.
    ///
    /// AN EMPIRICAL VALUE, and worth reading as one. It was swept against a hand-graded reference:
    /// on the scan this was written for (a blue channel crushed to code 0 over 11.6% of the frame)
    /// the detector's blue endpoint lands at B/G slope 0.511 against the user's by-eye 0.493,
    /// where the untreated estimate was 0.333. Tightening from here keeps improving that one
    /// number, so the value is chosen on the conservative side of the best fit rather than at it:
    /// over-rejecting costs a little endpoint accuracy, under-rejecting lets fabricated densities
    /// into the answer.
    ///
    /// IT IS A SAFETY NET, NOT A GENERAL IMPROVEMENT, and the distinction matters for anyone
    /// tuning it. On synthetic negatives at ordinary densities (D_max ~1.9) the darkest sample
    /// still sits around code 3, clear of the cliff, and the threshold changes nothing at any
    /// setting — it only engages once the picture runs into the file's own bit depth. Nor can it
    /// repair one that has: with the blue channel crushed eight codes deep the error is identical
    /// with and without it. What it prevents is quantisation being READ as measurement.
    ///
    /// The R and G endpoints on the reference scan are unchanged across the whole swept range, so
    /// tightening this is safe for healthy channels; it is the crushed one that moves.
    /// </summary>
    private const double MaxDensityUncertainty = 0.10;

    /// <summary>
    /// Is this sample's density RESOLVED, or is it mostly quantisation?
    ///
    /// The uncertainty of a density read off a quantised file is the gap to the adjacent code:
    ///
    ///   ΔD = -log10(L/t_base) + log10((L+step)/t_base) = log10((L+step)/L)
    ///
    /// T_BASE CANCELS. The uncertainty is a property of the CODE ALONE — not of the channel, not
    /// of the film base, not of the exposure — which is what makes one shared threshold the right
    /// shape for this test. The same reasoning says a per-channel density CAP would be the wrong
    /// shape: it states one physical fact (quantisation) as three different numbers derived from
    /// three film-base values, and the three would then have to be kept in step forever.
    ///
    /// WHY THIS MATTERS AT THE ENDPOINT. On 8-bit the step near black is brutal — code 1 to 2 is
    /// 0.301 D, code 2 to 3 is 0.176 — so a channel crushed toward zero reports densities that are
    /// pure quantisation and systematically TOO HIGH (the lowest code always maps to the highest
    /// density). The endpoint is the top tail of exactly that region, so those samples dominate it:
    /// on the scan this was written for, the blue channel's endpoint came out at 5.2 where the
    /// file's own bit depth can express at most 3.0, and the no-clip rescale then dragged all three
    /// endpoints up to clear it, crushing blue's slope and throwing the frame yellow.
    ///
    /// SIXTEEN-BIT IS UNAFFECTED, and that is the point of testing the step rather than the code.
    /// A 16-bit file's step is 1/65535, so even its lowest codes resolve density far finer than
    /// this threshold and every sample passes — the test disappears exactly where it should.
    /// </summary>
    /// <param name="tNorm">Transmittance already normalised by t_base (what DensityOf takes).</param>
    /// <param name="stepNorm">One quantisation step in the same normalised units.</param>
    internal static bool IsResolved(double tNorm, double stepNorm)
        => tNorm > 0 && Math.Log10((tNorm + stepNorm) / tNorm) <= MaxDensityUncertainty;

    /// <summary>
    /// The source file's quantisation step for this buffer, in its own linear units.
    ///
    /// READ, NOT MEASURED. It is stamped at decode by <see cref="TiffIO"/> or
    /// <see cref="RawDecode"/> and carried through
    /// every geometric transform — see <see cref="ImageBuffer.SourceQuantisationStep"/> for why
    /// measuring it off the pixels is wrong (a box-downsampled preview lands on a finer lattice
    /// and reports float noise, silently disabling every test built on it).
    ///
    /// 0 means unknown or continuous, which makes <see cref="IsResolved"/> admit everything — the
    /// correct no-op for data whose coarseness cannot be established.
    /// </summary>
    internal static double SourceStep(ImageBuffer img) => img.SourceQuantisationStep;

    /// <summary>
    /// Pixels admissible when measuring the HIGH-density end: everything except the light board /
    /// sprockets (bright cut, dilated) and the opaque mask card / film-edge line (dark valley).
    ///
    /// The D_max detectors historically took no mask at all — they percentiled every pixel. That
    /// was survivable while d_max was a scalar SUBTRACTED from the density (an inflated value
    /// shifts the whole frame, and exposure pulls it back), but the endpoint model DIVIDES each
    /// channel by its own value. An opaque edge line inflates the channels unequally, so it turns
    /// into a colour cast that no exposure control can undo. The 99.9th percentile dodges dust; a
    /// film-edge line is a whole column, not dust.
    ///
    /// Same two cuts as <see cref="FilmBase.AutoWbHighFromRoll"/>, on the raw-domain luma where the
    /// sprocket threshold is calibrated.
    ///
    /// Public because it is the ONE definition of "which pixels are film" that every automatic
    /// measurement has to agree on. The bright cut alone is not enough and neither is the dark
    /// one: a copy stand shows the board ABOVE the film and the blocking card BELOW it, so a
    /// single-ended rule always leaves one of the two inside the statistics.
    /// </summary>
    /// <param name="maskFrame">Raw-domain frame — the luma domain the cuts are calibrated in.</param>
    /// <param name="sprocketThreshold">Bright board cut, or null to auto-estimate it from the
    /// frame. Passing null is what lets a caller with no dialog-supplied threshold still get the
    /// board excluded; <see cref="Sprocket.NoBoard"/> maps back to "no bright cut".</param>
    internal static bool[] HighDensityKeepMask(ImageBuffer maskFrame, double? sprocketThreshold)
    {
        int w = maskFrame.Width, h = maskFrame.Height, n = w * h;
        var keep = new bool[n];
        Array.Fill(keep, true);

        float[] d = maskFrame.Data;
        var luma = new double[n];
        for (int p = 0; p < n; p++)
            luma[p] = ((double)d[p * 3] + d[p * 3 + 1] + d[p * 3 + 2]) / 3.0;

        // No caller-supplied cut: measure one. The board is physically there whether or not a
        // dialog asked about it, and leaving it in is what puts a blown-white block at the top of
        // every percentile this mask feeds. NoBoard means the histogram showed no board/base
        // two-peak structure, which is the genuine "nothing to cut" case.
        double? bright = sprocketThreshold;
        if (bright is null)
        {
            double est = Sprocket.EstimateSprocketThreshold(maskFrame);
            if (est < Sprocket.NoBoard) bright = est;
        }

        // Bright end: light board / sprockets, dilated outward to swallow the soft transition
        // ring between the transmissive core and the opaque frame edge. The RING IS MEASURED,
        // not assumed — see BoardShoulderRadius.
        if (bright is double thr)
        {
            var board = new bool[n];
            bool any = false;
            for (int p = 0; p < n; p++) if (luma[p] > thr) { board[p] = true; any = true; }
            if (any)
            {
                board = Dilate(board, w, h, BoardShoulderRadius(maskFrame, board, w, h));
                for (int p = 0; p < n; p++) if (board[p]) keep[p] = false;
            }
        }

        // Dark end: the opaque mask card / edge line — exactly the thing that would otherwise
        // set the endpoint. <= 0 is the "no mask present" sentinel.
        double darkValley = Sprocket.EstimateDarkValley(maskFrame);
        if (darkValley > 0.0)
            for (int p = 0; p < n; p++) if (!(luma[p] > darkValley)) keep[p] = false;

        // Never hand back an empty selection — an all-masked frame should fall back to measuring
        // everything rather than silently dropping out of the roll statistics.
        for (int p = 0; p < n; p++) if (keep[p]) return keep;
        Array.Fill(keep, true);
        return keep;
    }

    /// <summary>
    /// Film-base transmittance from an unexposed (D_min) rect. The returned T_base
    /// encodes D_min removal AND shadow-end WB (the orange mask) at once.
    /// rect = (x, y, w, h) normalised to [0,1]. Returns (3,).
    /// </summary>
    internal static double[] SampleTBase(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                       double blurSigma = 3.0)
        => SampleTransmission(image, rect, blurSigma, quantise: true);

    /// <summary>Average the linear transmission within the manually selected patch.</summary>
    internal static double[] SampleTransmission(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                              double blurSigma = 3.0, bool quantise = false)
    {
        double[] patch = BlurredPatch(image, rect, blurSigma, "Sampling", out int pw, out int ph);
        double[] tBase = PatchMean(patch, pw * ph);
        if (quantise) Quantise(tBase);
        if (tBase.Any(v => v <= 0))
            throw new ArgumentException("Sampled T_base contains non-positive values — check selection area");
        return tBase;
    }

    /// <summary>
    /// The keep-mask for a measurement, or null when there is nothing to mask.
    ///
    /// Guards the size match itself: the mask is built on the raw frame, and a caller that hands
    /// in a differently-sized buffer would otherwise index past the end. Mismatched sizes mean the
    /// two are not the same view of the frame, so masking is skipped rather than misapplied.
    /// </summary>
    internal static bool[]? KeepMaskFor(ImageBuffer image, ImageBuffer? maskFrame,
                                       double? sprocketThreshold)
    {
        if (maskFrame is null) return null;
        if (maskFrame.Width != image.Width || maskFrame.Height != image.Height) return null;
        return HighDensityKeepMask(maskFrame, sprocketThreshold);
    }

    /// <summary>
    /// Scalar D_max from a fully-exposed (shadow) rect: per-channel MEAN density, then the
    /// max across channels so no channel clips. The blur already suppresses dust, so the
    /// typical pixel of the selected "darkest area" inverts to T_pos = 1.0 (white) — which
    /// is what the user picking that area expects. Highlight-end channel balance is
    /// wb_high's job, not this one.
    /// </summary>
    internal static double SampleDMaxFromRect(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                            double[] tBase, double blurSigma = 3.0)
        => SampleDMaxPerChannelFromRect(image, rect, tBase, blurSigma).Max();

    /// <summary>
    /// The same shadow-rect measurement, WITHOUT the collapse to a scalar — the highlight
    /// endpoint of each channel.
    ///
    /// This is not a new measurement. <see cref="SampleDMaxFromRect"/> already computes exactly
    /// this and then discards two of the three numbers with <c>.Max()</c>; the colour information
    /// it throws away is precisely what <c>wb_high</c> re-measures afterwards, from a different
    /// rect, using this same <c>RectMeanDensity</c> helper. One physical quantity, measured
    /// twice, is why the two ends compete and why calibration order changes the answer
    /// (THEORY.md step 5: residual 0.7 versus 0.04 depending on which is solved first).
    ///
    /// Keeping the three values instead is what lets the highlight endpoint and its colour cast
    /// be one fact rather than two — see <see cref="DensityEndpoints"/> for the algebra.
    /// </summary>
    internal static double[] SampleDMaxPerChannelFromRect(
        ImageBuffer image, (double X, double Y, double W, double H) rect,
        double[] tBase, double blurSigma = 3.0)
        => RectMeanDensity(image, rect, tBase, blurSigma, "D_max sampling");

    /// <summary>
    /// The per-channel HIGHLIGHT ENDPOINT from a neutral rect in the highlights — three measured
    /// densities, which is what the inversion's white end is (see <see cref="DensityEndpoints"/>).
    ///
    /// It is the same measurement <see cref="SampleDMaxPerChannelFromRect"/> takes, and that is
    /// the point: highlight white balance and highlight endpoint are ONE quantity. This used to
    /// solve a multiplier <c>wb_high[c] = (max_d - off[c]) / D[c]</c> instead, which normalised
    /// away the very levels it was measuring — the three densities went in, a ratio came out, and
    /// the absolute endpoint had to be re-measured separately. Returning the densities keeps the
    /// endpoint and its colour cast a single fact and lets the caller write one field.
    ///
    /// The neutrality assertion has not gone anywhere; it has moved to where it belongs. Feeding
    /// these three unequal densities to <c>FromMeasured</c> gives each channel a slope that lands
    /// its own highlight on white, which is exactly what "this patch is neutral" means.
    /// </summary>
    internal static double[] SampleWbHighFromRect(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                                double[] tBase, double blurSigma = 3.0)
    {
        double[] meanD = RectMeanDensity(image, rect, tBase, blurSigma, "WB sampling");
        if (meanD.Max() <= 0)
            // Report the numbers: "choose a denser area" is useless when the region IS picture and
            // the real cause is t_base. All three channels being non-positive means the patch is
            // more transmissive than the film base everywhere — on Path A that points at a t_base
            // sampled in the wrong place (or one whose channels the decouple matrix pushed down),
            // not at the rectangle. mean T per channel = t_base · 10^(−D).
            throw new ArgumentException(CoreText.F(
                $"采样区比片基还透光（三通道密度全 ≤ 0） · D = {meanD[0]:F3}, {meanD[1]:F3}, {meanD[2]:F3} · t_base = {tBase[0]:F4}, {tBase[1]:F4}, {tBase[2]:F4} · 若框的已是画面内容，多半是 t_base 偏暗，请重采片基"));

        Quantise(meanD);
        return meanD;
    }

    /// <summary>
    /// The per-channel SHADOW ENDPOINT from a rect that should reproduce neutral in the positive's
    /// SHADOWS — three measured densities, the black-end partner of
    /// <see cref="SampleWbHighFromRect"/>.
    ///
    /// Absolute densities, like the highlight end, rather than the additive nudge
    /// <c>max_d - D[c]</c> this used to return. And ORDER NO LONGER MATTERS: the old form had to
    /// be sampled before the highlight (darktable's rule) because the two were solved against each
    /// other; two independently measured endpoints cannot compete, so either may be sampled first
    /// or re-sampled alone.
    /// </summary>
    internal static double[] SampleWbOffsetFromRect(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                                  double[] tBase, double blurSigma = 3.0)
    {
        double[] meanD = RectMeanDensity(image, rect, tBase, blurSigma, "WB-offset sampling");
        Quantise(meanD);
        return meanD;
    }

    /// <summary>
    /// One frame's film base: the per-channel mean of its brightest CO-SITED pixels — rank every
    /// kept pixel by luma, take the bright tail, average the three channels over exactly those
    /// pixels. All three components therefore come from the same physical patch of bare base.
    ///
    /// The tail is 2×(100−pct)% deep rather than the point value at pct. For a tail that is
    /// roughly linear — which the film base, being one near-uniform material, is — the mean of
    /// the top 2q% sits at the (100−q)th percentile. That doubling is what stops the switch
    /// from a point percentile to a tail MEAN from shifting the level on its own; without it
    /// the estimate drifts brighter and every downstream density shifts with it.
    ///
    /// Ranking by luma rather than per channel does still move the result, downward: the luma
    /// of a noisy base averages three independent channel noises, so the selected tail sits
    /// ~1/√3 as far above the true base as a per-channel tail would. That is a gain, not a
    /// residual — it is inflation the old estimator was baking in. On a synthetic base of
    /// (0.70, 0.42, 0.20) with σ=0.02 noise, a clipped board and a red object brighter in R
    /// than the base: independent percentiles returned (0.964, 0.458, 0.344), this returns
    /// (0.723, 0.443, 0.223) — the remaining lift is uniform across channels, so it costs a
    /// ~0.013 density offset and no cast.
    /// </summary>
    /// <returns>The (3,) base, or null when the guard rejected every sample.</returns>
    internal static double[]? CoSitedFilmBase(double[] luma, float[] rgb, int count, double pct)
    {
        var keys = new double[count];
        Array.Copy(luma, keys, count);
        var order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        Array.Sort(keys, order);          // ascending — the film base is the BRIGHT end

        double tailFraction = Math.Max(100.0 - pct, 0.0) / 100.0;
        int tailCount = Math.Clamp((int)Math.Ceiling(count * tailFraction * 2.0), 1, count);

        // Spike guard, ported from NexFilm's density_histogram_extremes. Its published
        // constants (skip a bin holding >10% of samples while under 20% accumulated) are
        // stated against a 1% tail, i.e. 10× and 20× the tail depth — expressed that way they
        // carry over to the 0.01% no-board branch, where a fixed 10% would never fire.
        double spike = count * tailFraction * 10.0;
        double guard = count * tailFraction * 20.0;

        // No-guard retry: if a frame is degenerate enough that the guard ate the whole tail,
        // a plateau-contaminated base still beats no base at all.
        return BrightTailMean(keys, order, rgb, count, tailCount, spike, guard)
            ?? BrightTailMean(keys, order, rgb, count, tailCount, double.PositiveInfinity, 0.0);
    }

    /// <summary>
    /// Per-channel mean of the <paramref name="tailCount"/> brightest pixels, walking the
    /// luma-sorted order downward and SKIPPING any plateau of identical quantised luma that
    /// alone supplies more than <paramref name="spike"/> samples while fewer than
    /// <paramref name="guard"/> have been passed. A clipped light-board, a blown specular or a
    /// flat-filled border occupies one level and would otherwise BE the entire tail; real base,
    /// carrying grain and an illumination gradient, spreads across levels and survives.
    /// Skipped plateaus contribute to neither the mean nor the passed count.
    /// </summary>
    private static double[]? BrightTailMean(double[] keys, int[] order, float[] rgb, int count,
                                            int tailCount, double spike, double guard)
    {
        var sum = new double[3];
        int taken = 0;
        double passed = 0;
        int i = count - 1;
        while (i >= 0 && taken < tailCount)
        {
            long level = QuantiseLuma(keys[i]);
            int j = i;
            while (j >= 0 && QuantiseLuma(keys[j]) == level) j--;
            int run = i - j;                              // the plateau occupies (j, i]

            if (run > spike && passed < guard) { i = j; continue; }

            for (int k = i; k > j && taken < tailCount; k--)
            {
                int b = order[k] * 3;
                sum[0] += rgb[b]; sum[1] += rgb[b + 1]; sum[2] += rgb[b + 2];
                taken++;
            }
            passed += run;
            i = j;
        }
        if (taken == 0) return null;
        return new[] { sum[0] / taken, sum[1] / taken, sum[2] / taken };
    }

    /// <summary>
    /// 16-bit levels — the granularity the scans actually carry, and the analogue of NexFilm's
    /// 65536-bin histogram. Everything at or above 1.0 (clipping, and any post-decouple
    /// overshoot) collapses into the top level, which is precisely the plateau the guard exists
    /// to drop.
    /// </summary>
    private static long QuantiseLuma(double luma) => (long)(Math.Clamp(luma, 0.0, 1.0) * 65535.0);

    /// <summary>
    /// The DENSE end's plateau guard — <see cref="BrightTailMean"/>'s rule pointed the other way.
    ///
    /// Walks a density-sorted order downward from the densest sample and returns the indices of
    /// the tail, SKIPPING any plateau of identical quantised density that alone supplies more
    /// than <paramref name="spike"/> samples while fewer than <paramref name="guard"/> have been
    /// passed. Skipped plateaus contribute to neither the tail nor the passed count.
    ///
    /// WHY THE HIGHLIGHT ENDPOINT NEEDS THIS. The film base end is bounded from above by the
    /// light board, so <see cref="BrightTailMean"/>'s guard is what stops the board's clipped
    /// plateau from BEING the tail. The highlight end has the mirror problem and no equivalent
    /// bound: an opaque sprocket edge, a blocking card, or any region crushed to code 0 lands on
    /// one density level — <see cref="FrameParams.DensityCeiling"/> or near it — and a single
    /// such plateau clears a 0.1% tail on its own. The existing defences each miss a case the
    /// other covers: <see cref="IsEndpointSample"/>'s ceiling test rejects only what reaches
    /// <see cref="FrameParams.RealDensityCeiling"/>, and the luma cuts need a cleanly bimodal
    /// histogram. A flat region sitting BELOW the ceiling but above the picture — an
    /// under-illuminated corner, a partially transmissive card, a scanner surround — passes both
    /// and then defines the roll's white point.
    ///
    /// Real picture tone carries grain and an illumination gradient, so it spreads across levels
    /// and survives; a synthetic flat fill does not, which is the discrimination being made.
    ///
    /// Returns null when the guard consumed everything — callers retry unguarded rather than lose
    /// the frame, matching <see cref="CoSitedFilmBase"/>.
    /// </summary>
    /// <param name="sortedKeys">Ranking values, ASCENDING (densest last).</param>
    /// <param name="order">Sample indices permuted alongside <paramref name="sortedKeys"/>.</param>
    /// <param name="count">Number of valid entries in both arrays.</param>
    /// <param name="tailCount">How many samples the tail should hold.</param>
    /// <param name="spike">Plateau size above which a level is skipped.</param>
    /// <param name="guard">Passed-sample count beyond which skipping stops.</param>
    internal static int[]? DenseTailIndices(double[] sortedKeys, int[] order, int count,
                                           int tailCount, double spike, double guard)
    {
        var taken = new int[tailCount];
        int n = 0;
        double passed = 0;
        int i = count - 1;
        while (i >= 0 && n < tailCount)
        {
            long level = QuantiseDensity(sortedKeys[i]);
            int j = i;
            while (j >= 0 && QuantiseDensity(sortedKeys[j]) == level) j--;
            int run = i - j;                              // the plateau occupies (j, i]

            if (run > spike && passed < guard) { i = j; continue; }

            for (int k = i; k > j && n < tailCount; k--) taken[n++] = order[k];
            passed += run;
            i = j;
        }
        if (n == 0) return null;
        if (n < tailCount) Array.Resize(ref taken, n);
        return taken;
    }

    /// <summary>
    /// Density levels at the granularity a 16-bit scan can actually distinguish, so "identical
    /// value" means the same thing here as <see cref="QuantiseLuma"/> means at the other end.
    ///
    /// Density is unbounded above where luma is not, so the scale is fixed to
    /// <see cref="FrameParams.DensityCeiling"/> rather than to 1.0: everything at or above the
    /// ceiling — every fully light-blocking pixel — collapses into the top level, which is
    /// precisely the plateau the guard exists to drop.
    /// </summary>
    private static long QuantiseDensity(double density)
        => (long)(Math.Clamp(density / FrameParams.DensityCeiling, 0.0, 1.0) * 65535.0);

    /// <summary>
    /// The plateau-size and release thresholds for a tail of <paramref name="tailFraction"/> of
    /// <paramref name="count"/> samples.
    ///
    /// THE THRESHOLD IS THE TAIL ITSELF, not a fixed share of the frame. What makes a plateau
    /// dangerous is that it can fill the tail ALONE — at which point it is the entire measurement
    /// and the picture never gets a vote. That condition is "bigger than the tail", so that is
    /// what is tested, with a 2× margin so an ordinary tone that merely happens to be tail-sized
    /// is not mistaken for a flat fill.
    ///
    /// NexFilm's published constants (skip a bin holding &gt;10% of samples while under 20%
    /// accumulated) are stated against their 1% tail, where 10% of the frame IS ten tails. Read
    /// as a share of the FRAME the rule does not transfer: our highlight tail is 0.1%, so a fixed
    /// 10% would ignore any block up to a hundred times the tail's size — measured, a 300-pixel
    /// flat block against a 40-pixel tail sailed through and took the endpoint (2.80 against the
    /// picture's true 2.60). Read as a share of the TAIL it transfers exactly, which is the form
    /// used here and the one <see cref="CoSitedFilmBase"/> already relies on for its 0.01%
    /// no-board branch.
    ///
    /// The release threshold stays 2× the skip threshold, preserving the ratio NexFilm's 10/20
    /// pair encodes: once enough samples have been passed that the tail is no longer at the
    /// mercy of one level, stop skipping — otherwise a genuinely flat subject could be skipped
    /// indefinitely and the walk would run off the end of the picture.
    /// </summary>
    internal static (double Spike, double Guard) SpikeThresholds(int count, double tailFraction)
    {
        double tail = count * tailFraction;
        return (tail * 2.0, tail * 4.0);
    }

    /// <summary>
    /// A high percentile of <paramref name="vals"/> with <see cref="DenseTailIndices"/>' plateau
    /// guard applied — the single-array form of the guarded tail, for the callers that measure
    /// one pooled population rather than co-sited triples.
    ///
    /// Equivalent to <c>Percentile(vals, q)</c> once the guard has nothing to skip, so a frame
    /// with no flat block reads exactly as it did before. The returned value is the guarded
    /// tail's LEAST-dense member, which is where the percentile itself sits: the tail holds the
    /// top (100−q)% and the percentile is its lower boundary.
    /// </summary>
    /// <param name="vals">Densities. Not mutated.</param>
    /// <param name="q">Percentile in [0,100], intended for the dense end.</param>
    internal static double GuardedHighPercentile(double[] vals, double q)
    {
        int n = vals.Length;
        if (n == 0) return 0.0;

        double tailFraction = Math.Max(100.0 - q, 0.0) / 100.0;
        int tail = Math.Clamp((int)Math.Ceiling(n * tailFraction), 1, Math.Max(1, n / 2));

        var keys = (double[])vals.Clone();
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        Array.Sort(keys, order);

        var (spike, guard) = SpikeThresholds(n, tailFraction);
        int[]? idx = DenseTailIndices(keys, order, n, tail, spike, guard);
        // Guard ate everything (a frame that is one flat level end to end): fall back to the
        // plain percentile rather than report a density nothing in the frame has.
        if (idx is null || idx.Length == 0) return Percentile(vals, q);

        double least = double.PositiveInfinity;
        foreach (int i in idx) if (vals[i] < least) least = vals[i];
        return least;
    }

    /// <summary>Per-channel mean of the rows whose total density is &gt;= thresh; null if none.</summary>
    internal static double[]? MeanOfRowsAtOrAbove(double[] dens, double[] totalD, int count, double thresh)
    {
        var sum = new double[3];
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            if (totalD[i] < thresh) continue;
            sum[0] += dens[i * 3]; sum[1] += dens[i * 3 + 1]; sum[2] += dens[i * 3 + 2];
            n++;
        }
        if (n == 0) return null;
        return new[] { sum[0] / n, sum[1] / n, sum[2] / n };
    }

    internal static ImageBuffer Crop(ImageBuffer src, int x0, int y0, int cw, int ch)
    {
        var outImg = new ImageBuffer(cw, ch);
        float[] s = src.Data, o = outImg.Data;
        for (int y = 0; y < ch; y++)
            Array.Copy(s, ((y0 + y) * src.Width + x0) * 3, o, y * cw * 3, cw * 3);
        return outImg.InheritSourceFrom(src);
    }

    /// <summary>
    /// How far the light board's contaminated band actually reaches, in pixels, MEASURED off this
    /// frame rather than assumed.
    ///
    /// WHY THIS REPLACED A CONSTANT. The dilation used to be a flat 5% of the short edge — a
    /// guess about an optical property, tied to a quantity (the frame's pixel dimensions) that the
    /// property does not depend on. The same physical scan therefore dilated differently at
    /// preview and full resolution. Measuring makes it resolution-correct for free.
    ///
    /// WHAT IS BEING MEASURED, AND WHY IT IS NOT BRIGHTNESS. The first version of this walked
    /// outward watching the median LUMA settle, on the reasoning that the penumbra is a
    /// brightness gradient. That reads the wrong quantity and stops far too early. Measured on
    /// 图像 001a at 873×1120, per distance ring:
    ///
    /// <code>
    ///   ring   median luma   max density
    ///      1        0.095        1.78
    ///      2        0.038        2.61      ← luma already looks like film
    ///      3        0.039        2.91
    ///      4        0.043        2.68
    ///      5        0.045        2.97
    ///      6        0.047        1.44      ← density finally drops to the film's own level
    ///     48        0.046        1.48
    /// </code>
    ///
    /// Rings 2–5 have the luma of film and the density of the opaque frame edge. A median cannot
    /// see that: the contaminating pixels are a small minority of each ring, so they never move
    /// its centre, and the luma test declared the shoulder over at 2 px. The endpoint solve then
    /// took its highlight from those rings and the frame's white end moved from 1.63 to 2.97 —
    /// set by the edge of the film holder rather than by any photograph.
    ///
    /// So the ring is judged by its DENSITY EXTREME, which is exactly what the endpoint consumes:
    /// walk outward until a ring's peak density comes back down to what the far field reaches.
    /// The transition is sharp — 2.97 to 1.44 between rings 5 and 6 — so the stopping point is
    /// not sensitive to the tolerance.
    ///
    /// A minimum of 1 keeps the immediate boundary pixel out regardless, and the cap keeps a
    /// pathological frame from dilating half the picture away.
    /// </summary>
    /// <param name="frame">The frame the densities are read from.</param>
    /// <param name="board">Board mask — true where luma cleared the bright cut.</param>
    private static int BoardShoulderRadius(ImageBuffer frame, bool[] board, int w, int h)
    {
        int n = w * h;
        int[] dist = DistanceFrom(board, w, h);

        // Bucket every pixel's DENSITY EXTREME by its ring, in ONE pass. Scanning the frame once
        // per candidate radius is O(n·maxR) — on a 24 MP frame with a 5% cap that is billions of
        // comparisons, and this runs inside the interactive auto-calibrate.
        //
        // Density, not luma, and the ring's MAXIMUM, not its median — see the remarks.
        int maxR = Math.Max(1, (int)(Math.Min(w, h) * MaxShoulderFraction));
        var peak = new double[maxR + 1];
        var seen = new bool[maxR + 1];
        float[] d = frame.Data;
        for (int p = 0; p < n; p++)
        {
            int r = dist[p];
            if (r < 1 || r > maxR) continue;
            seen[r] = true;
            for (int c = 0; c < 3; c++)
            {
                double density = FrameParams.DensityOf(d[p * 3 + c]);
                if (density > peak[r]) peak[r] = density;
            }
        }

        // The far field's own peak: what an uncontaminated ring of this frame looks like. Taken
        // from the outermost rings the cap allows, which are past any plausible penumbra.
        double reference = 0;
        int refFrom = Math.Max(1, maxR - maxR / 4);
        for (int r = refFrom; r <= maxR; r++) if (seen[r] && peak[r] > reference) reference = peak[r];
        if (reference <= 0) return 1;

        // Walk outward and stop at the first ring whose peak has come down to what the far field
        // reaches. Everything before it is still carrying the opaque edge.
        for (int r = 1; r <= maxR; r++)
        {
            if (!seen[r]) break;                          // ran out of frame
            if (peak[r] <= reference * (1.0 + ShoulderSettleTolerance))
                return Math.Max(1, r - 1);
        }
        return maxR;
    }

    /// <summary>
    /// How far above the far field's own density peak a ring may still reach and count as clean,
    /// as a fraction of that peak. The contaminated rings on 图像 001a peak at 2.6–3.0 against a
    /// far field of ~1.48 — 75% to 100% above it — while clean rings sit within a couple of
    /// percent of each other all the way out. 15% separates them with a wide margin on both
    /// sides.
    /// </summary>
    private const double ShoulderSettleTolerance = 0.15;

    /// <summary>Ceiling on the measured shoulder, as a fraction of the short edge — the old fixed
    /// rule, kept only as a backstop for a frame whose luma never settles.</summary>
    private const double MaxShoulderFraction = 0.05;

    /// <summary>Chebyshev distance to the nearest true pixel — the two-pass transform
    /// <see cref="Dilate"/> already used, split out so both can share it.</summary>
    private static int[] DistanceFrom(bool[] mask, int w, int h)
    {
        const int Inf = int.MaxValue / 4;
        var dist = new int[w * h];
        for (int i = 0; i < dist.Length; i++) dist[i] = mask[i] ? 0 : Inf;

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (y > 0) dist[i] = Math.Min(dist[i], dist[i - w] + 1);
                if (x > 0) dist[i] = Math.Min(dist[i], dist[i - 1] + 1);
            }
        for (int y = h - 1; y >= 0; y--)
            for (int x = w - 1; x >= 0; x--)
            {
                int i = y * w + x;
                if (y < h - 1) dist[i] = Math.Min(dist[i], dist[i + w] + 1);
                if (x < w - 1) dist[i] = Math.Min(dist[i], dist[i + 1] + 1);
            }
        return dist;
    }

    /// <summary>
    /// scipy.ndimage.binary_dilation(mask, iterations=radius) with the default structure —
    /// the 4-neighbour cross, so N iterations reach every pixel within MANHATTAN distance N.
    /// Computed as an exact city-block distance transform (two chamfer passes, O(n)) rather
    /// than N dilation passes, which would be O(n·N).
    /// </summary>
    internal static bool[] Dilate(bool[] mask, int w, int h, int radius)
    {
        int[] dist = DistanceFrom(mask, w, h);
        var outMask = new bool[w * h];
        for (int i = 0; i < outMask.Length; i++) outMask[i] = dist[i] <= radius;
        return outMask;
    }

    // ── shared rect → blurred patch → density pipeline ────────────────────────────

    /// <summary>Per-channel mean density of a blurred rect, relative to t_base. Shape (3,).</summary>
    private static double[] RectMeanDensity(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                            double[] tBase, double blurSigma, string what)
    {
        double[] patch = BlurredPatch(image, rect, blurSigma, what, out int pw, out int ph);
        int n = pw * ph;
        var tb = new double[3];
        for (int c = 0; c < 3; c++) tb[c] = Math.Max(tBase[c], 1e-10);

        var sum = new double[3];
        for (int p = 0; p < n; p++)
            for (int c = 0; c < 3; c++)
                sum[c] += FrameParams.DensityOf(patch[p * 3 + c] / tb[c]);
        return new[] { sum[0] / n, sum[1] / n, sum[2] / n };
    }

    /// <summary>
    /// Crop the normalised rect (numpy semantics: banker's-rounded bounds clipped to the image)
    /// and Gaussian-blur each channel in double precision, matching the Python float64 path.
    /// </summary>
    private static double[] BlurredPatch(ImageBuffer image, (double X, double Y, double W, double H) rect,
                                         double blurSigma, string what, out int pw, out int ph)
    {
        int h = image.Height, w = image.Width;
        int x0 = Math.Max(0, RoundHalfEven(rect.X * w));
        int y0 = Math.Max(0, RoundHalfEven(rect.Y * h));
        int x1 = Math.Min(w, RoundHalfEven((rect.X + rect.W) * w));
        int y1 = Math.Min(h, RoundHalfEven((rect.Y + rect.H) * h));
        if (x1 <= x0 || y1 <= y0)
            throw new ArgumentException(
                $"{what} rect ({rect.X},{rect.Y},{rect.W},{rect.H}) yields empty region for image {w}×{h}");

        pw = x1 - x0; ph = y1 - y0;
        var patch = new double[pw * ph * 3];
        float[] d = image.Data;
        for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
                for (int c = 0; c < 3; c++)
                    patch[(y * pw + x) * 3 + c] = d[((y0 + y) * w + (x0 + x)) * 3 + c];

        BlurEachChannel(patch, pw, ph, blurSigma);
        return patch;
    }

    private static double[] PatchMean(double[] patch, int n)
    {
        var sum = new double[3];
        for (int p = 0; p < n; p++) { sum[0] += patch[p * 3]; sum[1] += patch[p * 3 + 1]; sum[2] += patch[p * 3 + 2]; }
        return new[] { sum[0] / n, sum[1] / n, sum[2] / n };
    }

    // ── scipy-compatible separable Gaussian (mode='reflect', truncate=4.0), float64 ──
    private static void BlurEachChannel(double[] data, int w, int h, double sigma)
    {
        double[] kernel = GaussianKernel1D(sigma);
        int r = kernel.Length / 2;
        var plane = new double[w * h];
        var tmp = new double[w * h];
        for (int c = 0; c < 3; c++)
        {
            for (int i = 0; i < plane.Length; i++) plane[i] = data[i * 3 + c];
            Parallel.For(0, h, y =>
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    double acc = 0;
                    for (int t = -r; t <= r; t++)
                        acc += plane[row + Reflect(x + t, w)] * kernel[t + r];
                    tmp[row + x] = acc;
                }
            });
            Parallel.For(0, w, x =>
            {
                for (int y = 0; y < h; y++)
                {
                    double acc = 0;
                    for (int t = -r; t <= r; t++)
                        acc += tmp[Reflect(y + t, h) * w + x] * kernel[t + r];
                    plane[y * w + x] = acc;
                }
            });
            for (int i = 0; i < plane.Length; i++) data[i * 3 + c] = plane[i];
        }
    }

    private static double[] GaussianKernel1D(double sigma)
    {
        int radius = (int)(Truncate * sigma + 0.5);
        double sigma2 = sigma * sigma;
        var k = new double[2 * radius + 1];
        double sum = 0;
        for (int x = -radius; x <= radius; x++)
        {
            double v = Math.Exp(-0.5 / sigma2 * x * x);
            k[x + radius] = v;
            sum += v;
        }
        for (int i = 0; i < k.Length; i++) k[i] /= sum;
        return k;
    }

    // scipy 'reflect' boundary (half-sample symmetric, period 2n): (…c b a | a b c…).
    private static int Reflect(int i, int n)
    {
        if (n == 1) return 0;
        int p = 2 * n;
        i %= p;
        if (i < 0) i += p;
        return i < n ? i : p - 1 - i;
    }

    // ── numpy helpers ─────────────────────────────────────────────────────────────

    // Python's round() is half-to-even, and so is Math.Round's default — keep both.
    internal static int RoundHalfEven(double v) => (int)Math.Round(v, MidpointRounding.ToEven);

    // numpy order statistics live in NumpyStats (float32/float64 split documented there).
    internal static double Percentile(double[] vals, double q) => NumpyStats.Percentile(vals, q);

    internal static double Median(double[] vals) => NumpyStats.Median(vals);

    // Python returns these as float32; round-trip so the caller sees the same value it would.
    internal static void Quantise(double[] v)
    {
        for (int i = 0; i < v.Length; i++) v[i] = (float)v[i];
    }

    /// <summary>
    /// The largest transmittance a film base can physically have: 1.0, i.e. "fully transmissive".
    /// A value above it is not a base — it is a saturated highlight, a RAW overshoot above clip, or
    /// two different estimates spliced together — and <c>D_min = -log10(t)</c> turns it into a
    /// NEGATIVE density, which puts the white end above every real pixel.
    ///
    /// This is not hypothetical. Read out of a real user project (42 cropped frames, "自动（整卷）"):
    ///
    ///   D_min = [0.297, -0.045, 0.180]  ->  t_base = [0.505, 1.109, 0.661]
    ///
    /// Green is 2.2x red and above unity. A neutral base cannot do that, and the whole picture then
    /// sits above its own white end: the overexposure and the cast arrive together. 39 of those 42
    /// frames had at least one channel below zero, with a median channel spread of 0.342.
    ///
    /// The estimators below all checked only <c>&lt;= 0</c>. Clamping here is the one place that
    /// cannot be bypassed, and it is deliberately applied to NEGATIVE rolls too: their base is a
    /// real transmittance just like a slide's, and the same impossibility applies.
    /// </summary>
    internal static void ClampToPhysicalBase(double[] tBase)
    {
        // A channel that reached the ceiling was CLIPPED, not measured: the sensor had nothing left
        // to report, so its value is a lower bound on t_base rather than a reading. Such a channel
        // carries no colour information, and keeping its ceiling value while the unclipped channels
        // report their real base manufactures a channel spread the film never had — measured on the
        // real roll, 4 of 8 frames hit the ceiling (the ones with 12-23% clipped pixels) and their
        // spread reached 0.495 D, i.e. a strong cast.
        //
        // So the colour of a clipped channel is taken from the reliable ones: all reliable channels
        // are set to their geometric mean, keeping the LEVEL (which is what a clipped channel still
        // bounds from below) while dropping a colour it cannot have measured.
        int clipped = 0, reliable = 0;
        for (int c = 0; c < tBase.Length; c++)
        {
            if (!(tBase[c] > 0)) continue;                      // rejected by the caller's own check
            if (tBase[c] >= 1.0) { tBase[c] = 1.0; clipped++; }
            else reliable++;
        }
        if (clipped == 0 || reliable == 0) return;

        double logSum = 0;
        for (int c = 0; c < tBase.Length; c++)
            if (tBase[c] > 0 && tBase[c] < 1.0) logSum += Math.Log(tBase[c]);
        double neutral = Math.Exp(logSum / reliable);
        for (int c = 0; c < tBase.Length; c++)
            if (tBase[c] > 0 && tBase[c] < 1.0) tBase[c] = neutral;
    }
}
