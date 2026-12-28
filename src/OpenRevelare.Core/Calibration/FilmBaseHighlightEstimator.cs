namespace OpenRevelare.Core;

internal static class FilmBaseHighlightEstimator
{
    /// <summary>
    /// Roll-wide D_max: the per-frame 99.9th density percentile of T / t_base, reduced across
    /// frames by an UPPER percentile rather than by a median or a max.
    ///
    /// D_max is a property of the film and its development — the densest the emulsion goes — not
    /// of any one scene, which is why one value for the roll is the right model. But the frames
    /// are not repeated measurements of it the way they are for t_base: a frame only reaches the
    /// film's true D_max if it actually contains a bright highlight. An underexposed or flat
    /// frame reads low, so a median would be dragged below the film's real ceiling and every
    /// frame that DOES contain a highlight would then clip to white.
    ///
    /// So the reduction is asymmetric on purpose: take a high percentile across frames
    /// (<paramref name="rollPercentile"/>, default 90) — high enough that the well-exposed frames
    /// define the ceiling, but not <c>max</c>, which would hand the whole roll to a single frame
    /// with a dust speck or a specular blowout.
    /// </summary>
    /// <param name="images">Frames in the same domain the inversion divides, already normalised
    /// by t_base is NOT assumed — this divides internally.</param>
    /// <param name="tBase">The roll's film base.</param>
    /// <param name="rollPercentile">Cross-frame percentile, 0-100.</param>
    /// <returns>The roll D_max, or null when no frame could be measured.</returns>
    /// <param name="masks">Raw-domain frames the luma cuts key off, index-aligned with
    /// <paramref name="images"/>. Null → each image masks itself, which is right for a white-light
    /// roll where the two domains coincide.</param>
    /// <param name="sprocketThreshold">Board cut, or null to auto-estimate per frame.</param>
    internal static double? DetectDMaxFromRoll(IReadOnlyList<ImageBuffer> images, double[] tBase,
                                             double rollPercentile = 90.0,
                                             IReadOnlyList<ImageBuffer>? masks = null,
                                             double? sprocketThreshold = null)
    {
        var perFrame = new List<double>();
        for (int f = 0; f < images.Count; f++)
        {
            ImageBuffer img = images[f];
            var norm = new ImageBuffer(img.Width, img.Height);
            for (int p = 0; p < img.PixelCount; p++)
                for (int c = 0; c < 3; c++)
                    norm.Data[p * 3 + c] = (float)(img.Data[p * 3 + c] / Math.Max(tBase[c], 1e-10));
            ImageBuffer maskFrame = masks is not null && f < masks.Count ? masks[f] : img;
            double d = FilmBaseHighlightStats.DetectDMax(norm, maskFrame, sprocketThreshold);
            if (double.IsFinite(d) && d > 0) perFrame.Add(d);
        }
        return perFrame.Count == 0 ? null : FilmBaseSampling.Percentile(perFrame.ToArray(), rollPercentile);
    }

    /// <summary>
    /// <see cref="DetectDMaxFromRoll"/> resolved per channel — the roll's highlight endpoints.
    ///
    /// The cross-frame percentile is taken per channel independently, exactly as the scalar
    /// version takes it over frames: a roll-wide value so a single flat-lit frame is not
    /// stretched on its own, which is what makes "roll-uniform" mean the same thing here as it
    /// does for the scalar d_max.
    /// </summary>
    /// <param name="masks">Raw-domain frames the luma masks key off, where the sprocket
    /// threshold is calibrated. Null = use <paramref name="images"/> for both.</param>
    /// <param name="sprocketThreshold">Bright cut for light board / sprockets; null = no cut.</param>
    /// <param name="edgeInset">
    /// Fraction of each border cropped away before measuring, exactly as
    /// <see cref="AutoWbHighFromRoll"/> does and for the same reason: the film-edge line is a
    /// hard, opaque boundary whose density sits above anything in the picture, and it is not
    /// removed by either luma cut — the bright cut is for the board and the dark valley needs a
    /// cleanly bimodal histogram.
    ///
    /// Without it the endpoints are measured off that line rather than off the scene, and because
    /// they are per-channel divisors the result is a cast. Measured on 图像 001a the uninset
    /// endpoints put the red channel 18.3% away from the balance wb_high's own solve implies for
    /// the same highlight; at any inset from 2% upward the two agree to within 0.5%. The default
    /// matches AutoWbHighFromRoll's so the two ends of the model see the same region.
    /// </param>
    internal static double[]? DetectDMaxPerChannelFromRoll(
        IReadOnlyList<ImageBuffer> images, double[] tBase, double rollPercentile = 90.0,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        double edgeInset = 0.05, bool protectIndependentChannelExtrema = true)
        => DetectDMaxPerChannelFromRollDetailed(
            images, tBase, rollPercentile, masks, sprocketThreshold, edgeInset,
            protectIndependentChannelExtrema)?.Density;

    /// <summary>How much denser the outer band's endpoint must be before it is believed to be
    /// non-picture content (the margin) rather than the picture's own densest tone.</summary>
    private const double BorderEvidenceDelta = 0.15;

    /// <summary>
    /// How far the solved endpoint may sit ABOVE the picture's own densest interior tone before the
    /// wide inset is judged to have cut picture away. 0.30 D ≈ 150 Cineon codes, i.e. gross error.
    ///
    /// NOT a tuned-to-the-sample number: measured on the 81-frame slide roll,
    /// the share of uncropped frames that fall back is 10% at EVERY threshold from 0.05 to 0.80 —
    /// the failures are all ~1 D collapses, so the exact value is not load-bearing anywhere in that
    /// range, and 0.30 sits in the middle of it. What it must catch is the plateau collapse: on a
    /// frame whose picture is a few flat tiers, the tail guard withholds the densest tier and the
    /// wide inset returns a midtone (measured span 0.52 against an interior 1.70). On real
    /// continuous-tone film the solved endpoint sits 0.1–0.3 D DEEPER than the interior, so it does
    /// not fire.
    /// </summary>
    private const double InteriorCredibilityMargin = 0.30;

    /// <summary>
    /// <see cref="DetectDMaxPerChannelFromRollDetailed"/> with the border inset RESOLVED from the
    /// frame instead of assumed, plus a credibility fallback so a wrong choice cannot silently win.
    ///
    /// WHY THIS IS NOT A CONSTANT. Whether the unexposed margin is still in the measured buffer is
    /// a property of the SCAN, not of the film type: a frame cropped to the picture has none, and a
    /// strip capture that still shows rebate and sprocket gaps has a lot. Measured on the real
    /// 81-frame slide roll: uncropped, the solved D_max had median 3.59 against a picture-black of
    /// 2.97 and the picture's own black landed at median Cineon code 287 (95–130 is correct) —
    /// flat, washed-out shadows. At 0.15 the same frames land near 125. But cropped, 0.15 is worse
    /// than 0.05: frames whose black end comes out SHALLOWER than the picture's own black (blacks
    /// clipped) rise from 20% to 33%, because 15% of an already-tight crop is real shadow.
    ///
    /// THE RULE, in two steps:
    ///  1. Solve at the wide inset. If the tight inset's endpoint is not materially denser than the
    ///     wide one, the outer band was carrying nothing but picture — keep the tight, more accurate
    ///     inset. (This is what makes cropped frames, and frames whose picture fills them, keep 0.05.)
    ///  2. Otherwise the band WAS carrying non-picture density, so the wide answer is the candidate —
    ///     but verify it against an independent reference: the densest 0.1% of the frame's CENTRAL
    ///     70%, which cannot see the margin. If the wide endpoint comes out shallower than that
    ///     reference by more than <see cref="InteriorCredibilityMargin"/>, the wide inset cut picture
    ///     content away (the plateau collapse above) and the tight answer is used instead.
    ///
    /// Step 2's inputs are density statistics of the image alone — no sample roll, no film-type
    /// guess — which is what lets it be pinned by a synthetic fixture as well as by real frames.
    /// </summary>
    /// <param name="positiveFilm">False keeps this method exactly equivalent to the tight-inset
    /// detector, so negatives are untouched.</param>
    internal static HighlightEndpointEstimate? DetectDMaxPerChannelResolvingBorderInset(
        IReadOnlyList<ImageBuffer> images, double[] tBase, double rollPercentile = 90.0,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        bool protectIndependentChannelExtrema = true, bool positiveFilm = false)
    {
        HighlightEndpointEstimate? tight = DetectDMaxPerChannelFromRollDetailed(
            images, tBase, rollPercentile, masks, sprocketThreshold, FilmBase.TightBorderInsetForMeasurement,
            protectIndependentChannelExtrema);
        if (!positiveFilm) return tight;

        HighlightEndpointEstimate? wide = DetectDMaxPerChannelFromRollDetailed(
            images, tBase, rollPercentile, masks, sprocketThreshold, FilmBase.WideBorderInsetForMeasurement,
            protectIndependentChannelExtrema);
        if (wide is null) return tight;
        if (tight is null) return wide;

        // Step 1: did excluding the outer band actually change the endpoint?
        double delta = 0.0;
        for (int c = 0; c < 3; c++) delta = Math.Max(delta, tight.Density[c] - wide.Density[c]);
        if (delta <= BorderEvidenceDelta) return tight;

        // Step 2: is the wide answer credible against the picture's own interior?
        double[]? interior = InteriorDensestSpan(images, tBase, masks, sprocketThreshold);
        if (interior is null) return tight;
        for (int c = 0; c < 3; c++)
            if (wide.Density[c] < interior[c] - InteriorCredibilityMargin) return tight;
        return wide;
    }

    /// <summary>
    /// Per frame, the densest 0.1% of the CENTRAL 70% — the picture's own deepest tone, measured
    /// from a window that cannot contain the frame margin. Pooled across frames by per-channel
    /// maximum, because the endpoint must clear the deepest picture content anywhere on the roll:
    /// a frame that goes deeper than the endpoint has its shadows clipped.
    ///
    /// Deliberately does NOT apply the endpoint detector's plateau/tail guard. Its job here is to
    /// be an independent witness of "how dense the picture really gets", and the guard is exactly
    /// what the fallback is meant to catch being wrong.
    ///
    /// Densities are relative to <paramref name="tBase"/>, the same units the detector reports, so
    /// the two are directly comparable.
    /// </summary>
    private static double[]? InteriorDensestSpan(
        IReadOnlyList<ImageBuffer> images, double[] tBase,
        IReadOnlyList<ImageBuffer>? masks, double? sprocketThreshold)
    {
        double[]? worst = null;
        for (int f = 0; f < images.Count; f++)
        {
            ImageBuffer img = images[f];
            ImageBuffer mask = masks is not null && f < masks.Count ? masks[f] : img;

            int w0 = img.Width, h0 = img.Height;
            int yi = FilmBaseSampling.RoundHalfEven(h0 * FilmBase.WideBorderInsetForMeasurement), xi = FilmBaseSampling.RoundHalfEven(w0 * FilmBase.WideBorderInsetForMeasurement);
            if (w0 - 2 * xi < 4 || h0 - 2 * yi < 4) continue;
            ImageBuffer inner = FilmBaseSampling.Crop(img, xi, yi, w0 - 2 * xi, h0 - 2 * yi);

            // NO mask cuts here, deliberately — not even HighDensityKeepMask. This reference has
            // to be independent of the detector's own admission rules, because the failure it
            // exists to catch is those rules going wrong: on a picture made of a few flat tiers the
            // detector's dark-valley cut classifies the DENSEST tier as an opaque card and drops
            // it, and a reference that made the same call would agree with it and never fire. What
            // is kept is only the physically impossible: pixels at the encoding ceiling / clamped
            // (IsEndpointSample), which are not film tones at all.
            double step = FilmBaseSampling.SourceStep(inner);
            var stepN = new double[3];
            for (int c = 0; c < 3; c++) stepN[c] = step / Math.Max(tBase[c], 1e-10);

            var totals = new List<(double Total, double R, double G, double B)>();
            int n = inner.PixelCount;
            for (int p = 0; p < n; p++)
            {
                double t0 = inner.Data[p * 3] / Math.Max(tBase[0], 1e-10);
                double t1 = inner.Data[p * 3 + 1] / Math.Max(tBase[1], 1e-10);
                double t2 = inner.Data[p * 3 + 2] / Math.Max(tBase[2], 1e-10);
                if (step > 0 && !(FilmBaseSampling.IsResolved(t0, stepN[0]) && FilmBaseSampling.IsResolved(t1, stepN[1])
                                  && FilmBaseSampling.IsResolved(t2, stepN[2])))
                    continue;
                double d0 = FrameParams.DensityOf(t0);
                double d1 = FrameParams.DensityOf(t1);
                double d2 = FrameParams.DensityOf(t2);
                if (!FilmBaseSampling.IsEndpointSample(d0, d1, d2)) continue;
                totals.Add(((d0 + d1 + d2) / 3.0, d0, d1, d2));
            }
            if (totals.Count == 0) continue;
            totals.Sort((a, b) => b.Total.CompareTo(a.Total));
            int k = Math.Max(1, (int)Math.Ceiling(totals.Count * 0.001));
            if (k > totals.Count) k = totals.Count;
            var tail = new double[3];
            for (int i = 0; i < k; i++) { tail[0] += totals[i].R; tail[1] += totals[i].G; tail[2] += totals[i].B; }
            for (int c = 0; c < 3; c++) tail[c] /= k;

            worst ??= tail;
            for (int c = 0; c < 3; c++) worst[c] = Math.Max(worst[c], tail[c]);
        }
        return worst;
    }

    /// <summary>
    /// Detailed form of <see cref="DetectDMaxPerChannelFromRoll"/>. The endpoint remains a
    /// scene-derived proxy for unavailable physical D-max, but now carries colour-consensus,
    /// headroom, clipping and source-quantisation diagnostics.
    /// </summary>
    /// <param name="protectIndependentChannelExtrema">True for broad-spectrum input, where a
    /// channel extreme is density headroom that should not clip. False for Path A: decoupling can
    /// create a near-zero separated channel from ordinary saturated colour, so only co-sited
    /// highlight tails are allowed to set the roll's exposure placement.</param>
    internal static HighlightEndpointEstimate? DetectDMaxPerChannelFromRollDetailed(
        IReadOnlyList<ImageBuffer> images, double[] tBase, double rollPercentile = 90.0,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        double edgeInset = 0.05, bool protectIndependentChannelExtrema = true)
    {
        var perFrame = new List<double[]>();
        var candidateWeights = new List<double>();
        var candidateQuantizationRisk = new List<bool>();
        var sourceFrameIndices = new List<int>();
        // The per-channel MAXIMUM over the same kept pixels, pooled across frames. The co-sited
        // triplet below is measured on pixels ranked by TOTAL density, which is what keeps the
        // three endpoints on one physical highlight and therefore keeps the colour balance
        // honest — but it says nothing about any single channel. A strongly tinted highlight (a
        // sodium lamp, a sunset, red neon) can be dense in ONE channel while its total ranks
        // below the tail, so that channel's own density exceeds the endpoint it will be divided
        // by, and it clips. These maxima are what the uniform rescale after the reduction uses to
        // guarantee it cannot.
        //
        // PER FRAME, paired with that frame's own triplet — NOT pooled across the roll. The
        // reduction below picks ONE frame's endpoint, so the no-clip lift has to be that same
        // frame's maximum or the two describe different negatives. Pooling made the roll's answer
        // depend on frames it did not choose: a single dense frame elsewhere on the strip lifted
        // the winner's triplet, and 单张 on the winning frame — which sees only its own maximum —
        // then disagreed with 整卷 even though both had picked the same highlight. That broke the
        // invariant the two buttons are supposed to share, and it is why every frame came back
        // different.
        var perFrameMax = new List<double[]>();
        for (int i = 0; i < images.Count; i++)
        {
            ImageBuffer img = images[i];
            ImageBuffer mask = masks is not null && i < masks.Count ? masks[i] : img;
            if (mask.Width != img.Width || mask.Height != img.Height)
                throw new ArgumentException("Highlight masks and measured samples must be co-sited.", nameof(masks));

            // Inset both buffers together so the mask still lines up with the pixels it admits.
            if (edgeInset > 0)
            {
                int h0 = img.Height, w0 = img.Width;
                int yi = FilmBaseSampling.RoundHalfEven(h0 * edgeInset), xi = FilmBaseSampling.RoundHalfEven(w0 * edgeInset);
                if (w0 - 2 * xi >= 4 && h0 - 2 * yi >= 4)
                {
                    bool shared = ReferenceEquals(mask, img);
                    img = FilmBaseSampling.Crop(img, xi, yi, w0 - 2 * xi, h0 - 2 * yi);
                    mask = shared ? img : FilmBaseSampling.Crop(mask, xi, yi, w0 - 2 * xi, h0 - 2 * yi);
                }
            }

            bool[] keep = FilmBaseSampling.HighDensityKeepMask(mask, sprocketThreshold);

            int n = img.PixelCount;

            // Density ceiling, same constant and same reason as AutoWbHighFromRoll: an opaque
            // sprocket / film-frame edge is fully light-blocking, so it lands on
            // FrameParams.DensityCeiling (4.0), above any real picture tone (~1–1.5). The dark
            // valley misses it whenever the histogram is not cleanly bimodal — which is exactly
            // the case on rolls that kept the sprockets in frame — so the ceiling is what
            // actually rejects it.
            // Applied on TOTAL density so a pixel is judged as one physical sample, not per
            // channel; dropping channels independently would bias the endpoints against each
            // other, which is the very thing they are supposed to measure. A channel PINNED AT
            // THE CLAMP is the separate case IsEndpointSample also covers — see there.
            // One quantisation step, in each channel's t_base-normalised units — the scale
            // IsResolved compares its uncertainty against.
            double step = FilmBaseSampling.SourceStep(img);
            var stepN = new double[3];
            for (int c = 0; c < 3; c++) stepN[c] = step / Math.Max(tBase[c], 1e-10);

            var dens = new double[3][];
            for (int c = 0; c < 3; c++) dens[c] = new double[n];
            int k = 0;
            int unresolved = 0;
            int resolved = 0;
            for (int p = 0; p < n; p++)
            {
                if (!keep[p]) continue;
                double t0 = img.Data[p * 3] / Math.Max(tBase[0], 1e-10);
                double t1 = img.Data[p * 3 + 1] / Math.Max(tBase[1], 1e-10);
                double t2 = img.Data[p * 3 + 2] / Math.Max(tBase[2], 1e-10);
                // Unresolved in ANY channel disqualifies the whole pixel: the endpoints are read
                // co-sited off one physical sample, so a pixel is either a usable sample or it is
                // not — dropping channels independently would bias them against each other.
                if (step > 0 && !(FilmBaseSampling.IsResolved(t0, stepN[0]) && FilmBaseSampling.IsResolved(t1, stepN[1])
                                  && FilmBaseSampling.IsResolved(t2, stepN[2])))
                {
                    unresolved++;
                    continue;
                }
                resolved++;
                double d0 = FrameParams.DensityOf(t0);
                double d1 = FrameParams.DensityOf(t1);
                double d2 = FrameParams.DensityOf(t2);
                if (!FilmBaseSampling.IsEndpointSample(d0, d1, d2)) continue;
                dens[0][k] = d0; dens[1][k] = d1; dens[2][k] = d2;
                k++;
            }
            if (k == 0) continue;

            // CO-SITED: rank the kept pixels by TOTAL density, then average the top tail's three
            // channels. All three endpoints therefore come from the SAME physical highlight.
            //
            // Three independent per-channel percentiles — what this did before — draw R, G and B
            // from three DIFFERENT pixels, and the endpoints are per-channel DIVISORS, so any
            // difference between those pixels becomes a colour cast baked into the inversion.
            // <see cref="HighlightDensityFromRoll"/> already documents this exact failure at the
            // same end of the scale ("white clouds look yellow") and solves it the same way; this
            // routine simply had not been brought into line. Measured on 图像 001a the independent
            // form put the red endpoint 15% away from what wb_high's own co-sited solve implied
            // for the same highlight, which is a cast no Stage-2 control can remove because it
            // happens inside the inversion.
            //
            // The tail is averaged rather than a single extremum taken, so grain and dust cannot
            // define the white point — the same reasoning behind the percentile it replaces.
            //
            // 0.1% of the kept pixels, matching the 99.9th percentile this replaces, floored so a
            // small frame still averages something and clamped so it cannot swallow the frame.
            const double tailFraction = 0.001;
            int tail = Math.Clamp((int)Math.Ceiling(k * tailFraction), 1, Math.Max(1, k / 2));
            var (spike, guard) = FilmBaseSampling.SpikeThresholds(k, tailFraction);

            var order = new int[k];
            var total = new double[k];
            for (int q = 0; q < k; q++)
            {
                order[q] = q;
                total[q] = (dens[0][q] + dens[1][q] + dens[2][q]) / 3.0;
            }
            Array.Sort(total, order);   // ascending by total density; densest at the end

            // Unguarded retry on total rejection: a plateau-contaminated endpoint still beats
            // dropping the frame.
            int[]? guardedTail = FilmBaseSampling.DenseTailIndices(total, order, k, tail, spike, guard);
            bool guardFallback = guardedTail is null;
            int[] tailIdx = guardedTail
                         ?? FilmBaseSampling.DenseTailIndices(total, order, k, tail, double.PositiveInfinity, 0.0)!;

            var res = new double[3];
            foreach (int src in tailIdx)
                for (int c = 0; c < 3; c++) res[c] += dens[c][src];
            for (int c = 0; c < 3; c++) res[c] /= tailIdx.Length;

            // The no-clip maximum is guarded BY THE SAME RULE as the tail above. Without that the
            // guard achieves nothing: a plateau kept out of the tail still sets chanMax, and
            // RescaleToClearChannelMax then lifts the endpoint back onto it — measured, a
            // 200-pixel flat block at 2.80 was correctly excluded from the tail and the rescale
            // pulled the endpoint from the picture's 2.60 up to 2.80 regardless. The two
            // populations must agree; see MaxChannelDensityFromRoll, which mirrors this exactly.
            var frameMax = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var mkeys = new double[k];
                Array.Copy(dens[c], mkeys, k);
                var morder = new int[k];
                for (int q = 0; q < k; q++) morder[q] = q;
                Array.Sort(mkeys, morder);

                int[] midx = FilmBaseSampling.DenseTailIndices(mkeys, morder, k, 1, spike, guard)
                          ?? FilmBaseSampling.DenseTailIndices(mkeys, morder, k, 1, double.PositiveInfinity, 0.0)!;
                frameMax[c] = dens[c][midx[0]];
            }

            bool ok = true;
            for (int c = 0; c < 3; c++)
                if (!double.IsFinite(res[c]) || res[c] <= 0) { ok = false; break; }
            if (ok)
            {
                // Quality describes measurement evidence, never scene colour or depth. A large,
                // well-resolved tail gets one full vote; a quantisation-limited or guard-rejected
                // candidate remains usable but cannot dominate the roll's chroma medoid.
                double population = Math.Min(1.0, Math.Sqrt(k / 10_000.0));
                double tailSupport = Math.Min(1.0, Math.Sqrt(tailIdx.Length / 32.0));
                // Resolution risk is about source-code precision, so its denominator contains
                // only resolved vs unresolved samples. `k / maskKept` was subtly wrong: k also
                // excludes opaque edges, density-ceiling hits and other non-endpoint samples, so
                // one coarse pixel beside many deliberately excluded pixels could falsely make
                // an otherwise well-resolved frame look quantisation-limited.
                double resolvedShare = resolved + unresolved > 0
                    ? resolved / (double)(resolved + unresolved)
                    : 0.0;
                bool candidateQuantRisk = step > 0 && unresolved > 0
                                       && resolvedShare < 0.98;
                double quality = population * tailSupport;
                if (guardFallback) quality *= 0.55;
                if (candidateQuantRisk) quality *= Math.Max(0.35, resolvedShare);
                quality = Math.Clamp(quality, 0.05, 1.0);

                perFrame.Add(res);
                perFrameMax.Add(frameMax);
                candidateWeights.Add(quality);
                candidateQuantizationRisk.Add(candidateQuantRisk);
                sourceFrameIndices.Add(i);
            }
        }
        if (perFrame.Count == 0) return null;

        // Reduce across frames by picking ONE frame's triplet — the densest — rather than taking
        // a per-channel percentile over frames.
        //
        // A per-channel percentile re-introduces exactly the error the co-siting above removes,
        // one level up: each channel's 90th percentile can land on a DIFFERENT frame, so the
        // result is a triplet no single negative ever produced, and the balance between its
        // channels is an artefact of which frames happened to rank where. Measured on 图像 001a it
        // also skews the whole triplet high — every frame's red endpoint sat between 0.98 and
        // 1.09, and the pooled answer came out 1.077 — because a percentile of maxima is not a
        // maximum. The frames' own endpoints were consistent to within 10%; the pooled one was
        // further from any of them than they were from each other.
        //
        // Taking ONE frame keeps the triplet co-sited all the way through: it is one physical
        // highlight, on one piece of film, measured under one exposure. That is the same choice
        // <see cref="AutoWbHighFromRoll"/> makes for the same quantity, and it is what makes the
        // two agree. <paramref name="rollPercentile"/> is retained for API compatibility but no
        // longer selects between frames.
        //
        // WHICH frame is a second question, and "the densest" is the wrong answer to it on its
        // own. Density decides how DEEP the endpoint sits; the ratios between the three channels
        // decide the roll's HIGHLIGHT COLOUR — and those ratios are then applied to every frame,
        // because the endpoints are per-channel divisors. A single frame whose brightest subject
        // is strongly coloured (a sunset, a neon sign, a red wall) can top the roll on total
        // density while its ratios describe that subject rather than the film. Picking it hands
        // its cast to the whole roll, and no Stage-2 control can take it back out.
        //
        // So the pick is by quality-weighted log-chroma CONSENSUS between frames — neither depth
        // nor a fitted trend is allowed to decide.
        //
        // NOTE these triples are PRE-RESCALE: the no-clip lift below is applied to the winner
        // only. The lift is one factor on all three channels, so it cannot change any frame's
        // RATIOS — the colour comparison is unaffected — but it does change totals, so a frame's
        // depth here is not the same number a single-frame solve reports for it.
        //
        // AND THEY ARE RELATIVE TO <paramref name="tBase"/>. Every ratio argument in this method
        // — the co-siting, the pick, the lift preserving colour — is only true of densities
        // measured against the FILM BASE, because the inversion consumes the SPAN
        // dMax_c − dMin_c (DensityEndpoints.FromMeasured), and the colour balance is the ratio
        // between the three spans. Called with a neutral 1,1,1 the triples are absolute, each
        // channel carries its own dMin, and two things go wrong at once: the absolute ratio
        // (dMin_R + s_R)/(dMin_G + s_G) drifts toward the base's own colour as the highlight
        // gets shallower, which is a trend that is NOT in the spans; and lifting the winner by k
        // turns its span into k·s + (k−1)·dMin — a per-channel offset in the base's colour, so
        // the "colour-preserving" lift is a cast in the domain that matters. Measured on 诺日士1089
        // (12 frames, no board): the absolute pick landed on 003a and a 1.549× lift moved its span
        // R/G from 0.866 to 0.767 against 0.905 on a confirmed-neutral frame, and the whole roll
        // came out red. The same numbers measured against the base pick a frame in the neutral
        // cluster and the lift leaves its span ratios untouched. Callers therefore pass the roll's
        // t_base here and add dMin back to the result.
        int bestIdx = FilmBaseHighlightStats.PickQualityWeightedLogChromaMedoid(perFrame, candidateWeights);
        double[] best = perFrame[bestIdx];

        // ROLL-WIDE headroom, deliberately — not the winner's own.
        //
        // The winner is now chosen for its COLOUR, so it can be a frame of ordinary depth while
        // other frames on the roll go deeper. Its own maximum only clears its own pixels; every
        // deeper frame would then exceed the endpoint it is divided by and clip its highlight,
        // which is an unrecoverable loss of picture. Pooling across frames is what lifts the
        // chosen triple clear of the WHOLE roll, and because the lift is one factor on all three
        // channels it cannot disturb the colour the frame was chosen for.
        //
        // POOLED BY AN UPPER PERCENTILE, NOT BY THE MAXIMUM. This is the same reduction the
        // per-frame tail above already uses, applied one level up, and for the same reason.
        // A plain max is decided by exactly ONE frame — necessarily the deepest on the strip —
        // and depth is correlated with cast, so that frame is systematically the least
        // representative one. The chroma medoid exists precisely to keep such a frame from
        // speaking for the roll; taking a raw max here handed it the roll back through the lift
        // instead of through the triple, which is the same failure wearing a different hat.
        //
        // Measured on the 除碳5219 roll (32 frames, Fuji): DSCF5657 set all three channels of the
        // pool on its own and lifted the chosen triple 1.197×, from DSCF5654's measured
        // [1.323, 1.622, 2.274] to [1.584, 1.942, 2.722]. Every ordinary frame on that roll then
        // rendered against an endpoint ~20% above its own highlight — frame DSCF5635's brightest
        // tone reached only 0.82/0.81/0.77 of the divisor it was applied to, so the whole strip
        // came out flat and dark with 17.6% of its highlight range unreachable. Dropping that one
        // frame moved the roll to [1.344, 1.648, 2.310] and the lift to 1.016. The percentile
        // reaches that answer WITHOUT having to know which frame to drop.
        //
        // The percentile is high enough that ordinary frame-to-frame spread still lifts the
        // endpoint — clipping the roll's genuine highlights is the failure this rescale exists to
        // prevent, and it stays prevented for every frame at or below the percentile. What it
        // gives up is absolute protection for the extreme tail: a lone frame above it can clip.
        // That is the correct trade at this end. Clipping is bounded and local — it costs that
        // one frame some highlight detail, and 单张 on it recovers the full range. An inflated
        // endpoint is neither: it is a per-channel divisor applied to all 32 frames at once.
        //
        // THE COST, STATED PLAINLY: 整卷 no longer equals 单张 on any one frame. Those two now
        // answer different questions — 单张 measures one negative, 整卷 measures a roll and must
        // fit the frames in it — so a roll whose frames differ in depth will not reproduce its
        // answer from any single frame. That is a deliberate trade of a checkable invariant for a
        // correct colour, taken because the invariant was costing the roll its highlight balance:
        // ranking on depth handed an expired Superia 200 roll to its most off-colour frame.
        //
        // The percentile is a continuous function of EFFECTIVE evidence: one reliable frame is
        // P100, then the target smoothly approaches P95 as independent quality-weighted evidence
        // accumulates. Weighted midpoint interpolation below avoids reintroducing a hidden step
        // through the discrete order statistic.
        var chanMax = new double[3];
        double effectiveFrames = FilmBaseHighlightStats.QualityWeightedEffectiveFrames(candidateWeights);
        double headroomPercentile = FilmBaseHighlightStats.AdaptiveHeadroomPercentile(effectiveFrames);
        for (int c = 0; c < 3; c++)
        {
            // A broad-spectrum input can treat each channel's darkest picture sample as genuine
            // density headroom. Path A cannot: decoupling deliberately removes sensor crosstalk,
            // so a saturated colour can drive one separated channel close to zero even though
            // the pixel is nowhere near the photograph's luminance endpoint. Treating that
            // chroma extremum as D-max uniformly lifts all three endpoints and darkens the roll.
            // On that path the co-sited dense-tail triple is the photometric evidence; it still
            // provides roll-wide headroom, but a lone separated channel no longer sets exposure.
            IReadOnlyList<double[]> source = protectIndependentChannelExtrema
                ? perFrameMax
                : perFrame;
            var col = new double[source.Count];
            for (int i = 0; i < source.Count; i++) col[i] = source[i][c];
            chanMax[c] = FilmBaseHighlightStats.WeightedPercentile(col, candidateWeights, headroomPercentile);
        }

        // UNIFORM RESCALE SO NO CHANNEL CLIPS.
        //
        // The triplet above is co-sited and therefore correctly BALANCED, but it is the density of
        // one highlight — nothing guarantees that every other pixel's red, green and blue each sit
        // below their own channel's entry. A tinted highlight whose total density ranked below the
        // tail can still be denser in one channel than that channel's endpoint, and since the
        // endpoints are per-channel divisors, that channel clips.
        //
        // The fix is one ratio applied to all three, not three independent per-channel maxima.
        // Taking the maxima directly would let R, G and B come from three different pixels, which
        // is exactly the error the co-siting above exists to prevent — a triplet no negative ever
        // produced, whose channel ratios are an artefact of which pixel ranked where, baked into
        // the inversion as a cast no Stage-2 control can remove. Scaling all three by the SAME
        // factor leaves every ratio between them untouched, so the balance survives intact and
        // only the placement moves. RescaleToClearChannelMax is that one ratio, kept as its own
        // public method so the lift can be read and tested apart from the measurement around it.
        //
        // It returns a fresh array rather than scaling in place — `best` still aliases an entry in
        // perFrame, and mutating it would leave that list holding a value it never measured.
        double[] endpoint = FilmBaseHighlightStats.RescaleToClearChannelMax(best, chanMax);
        var absoluteMax = new double[3];
        foreach (double[] maximum in perFrameMax)
            for (int c = 0; c < 3; c++) absoluteMax[c] = Math.Max(absoluteMax[c], maximum[c]);
        bool percentileClippingRisk = Enumerable.Range(0, 3)
            .Any(c => absoluteMax[c] > endpoint[c] * 1.005);
        // Values at 2.999x are not meaningfully different from the 3.0-D guard that rejects
        // opaque borders / scanner black. They commonly arise when a scanner has already pinned
        // its black end (measured on the 44-frame FOMA TIFF roll: four candidates at 2.9994-
        // 3.0000). The old strict >=3 test admitted them and then reported "no clipping risk".
        // Mark proximity to the guard as risk; keep the endpoint itself unchanged so this remains
        // a diagnostic, not an unasked-for exposure adjustment.
        const double CeilingRiskMargin = 0.02;
        bool ceilingClippingRisk = endpoint.Any(
            d => d >= FrameParams.RealDensityCeiling - CeilingRiskMargin);
        bool clippingRisk = percentileClippingRisk || ceilingClippingRisk;

        double dispersion = FilmBaseHighlightStats.WeightedLogChromaDispersion(perFrame, candidateWeights, bestIdx);
        double agreement = Math.Exp(-dispersion / 0.08);
        double support = 1.0 - Math.Exp(-effectiveFrames / 4.0);
        double clippingPenalty = ceilingClippingRisk ? 0.65
            : percentileClippingRisk ? 0.85 : 1.0;
        double confidence = Math.Clamp(
            candidateWeights[bestIdx] * agreement * support * clippingPenalty,
            0.05, 0.98);
        double totalWeight = candidateWeights.Sum();
        double riskyWeight = 0.0;
        for (int i = 0; i < candidateWeights.Count; i++)
            if (candidateQuantizationRisk[i]) riskyWeight += candidateWeights[i];
        bool quantizationRisk = candidateQuantizationRisk[bestIdx]
                             || (totalWeight > 0 && riskyWeight / totalWeight > 0.25);

        return new HighlightEndpointEstimate(
            endpoint, confidence, perFrame.Count, images.Count, effectiveFrames,
            sourceFrameIndices[bestIdx], dispersion,
            headroomPercentile, clippingRisk, quantizationRisk);
    }

    /// <summary>
    /// Auto-estimate the per-channel HIGHLIGHT ENDPOINT by finding the roll's brightest
    /// highlight — the negative's DENSEST (darkest) real picture pixel — and taking that point's
    /// three densities as the white end. Physics: on a negative the densest pixel is the scene's
    /// brightest highlight (most light → most dye → most opaque); assuming it should reproduce as
    /// neutral white, the inversion maps each channel's own density there onto white, which
    /// balances the channels at that point. This is the auto counterpart to box-selecting a
    /// neutral highlight for <see cref="FilmBase.SampleWbHighFromRect"/> — only the region is found
    /// automatically, and both return the same quantity so auto and manual agree.
    ///
    /// Returns absolute densities, not a multiplier: the endpoint and its colour cast are one
    /// fact (see <see cref="DensityEndpoints"/>), so this writes
    /// <see cref="FrameParams.DMaxPerChannel"/> directly.
    ///
    /// Per frame the pick is guarded against three contaminants that are denser/brighter
    /// than any real picture tone: the light-board / sprockets (bright end, cut by
    /// <paramref name="sprocketThreshold"/>), the opaque mask card / film-edge line (dark
    /// end, cut by <see cref="Sprocket.EstimateDarkValley"/>), and the film-edge line at the
    /// border (cut by <paramref name="edgeInset"/>).
    ///
    /// Aggregation: each frame contributes its highlight; the roll's highlight is the frame
    /// whose highlight is DENSEST — the truest "brightest scene point across the whole roll".
    /// </summary>
    /// <param name="images">Raw-domain (pre-decouple) frames — used for the luma masks, where
    /// sprocketThreshold and the dark valley are calibrated.</param>
    /// <param name="tBase">The film-base fulcrum (img / t_base → density), the same array the
    /// inversion divides by.</param>
    /// <param name="valueImages">Optional, index-aligned with <paramref name="images"/>. Given →
    /// masks key off <paramref name="images"/> (raw luma) but the sampled VALUES come from here
    /// (the post-decouple domain on Path A) — the same convention
    /// <see cref="FilmBase.EstimateTBaseFromRoll"/> uses. Null → values come from the frames themselves.</param>
    internal static double[] AutoWbHighFromRoll(IReadOnlyList<ImageBuffer> images,
                                              double[] tBase,
                                              double? sprocketThreshold = null,
                                              IReadOnlyList<ImageBuffer>? valueImages = null,
                                              double edgeInset = 0.05,
                                              double highlightPct = 99.5)
    {
        double[] bestDensity = HighlightDensityFromRoll(images, tBase, sprocketThreshold,
                                                        valueImages, edgeInset, highlightPct);
        FilmBaseSampling.Quantise(bestDensity);
        return bestDensity;
    }

    /// <summary>
    /// The roll's highlight-end density vector: the per-channel density of the ONE physical
    /// highlight <see cref="AutoWbHighFromRoll"/> balances on, with the same masking (light-board
    /// dilation, dark valley, edge inset, opaque-edge rejection) and the same same-source pick.
    ///
    /// Split out because the Deep-WB solve needs exactly this vector as its anchor — both for its
    /// geometric starting wb_high and as the divisor that turns the net's log-gains into a
    /// density-slope delta. Sharing it is what keeps 智能色偏修正 and 自动亮部 WB from starting in
    /// two different places; a private per-channel percentile is precisely the failure this
    /// method's same-source pick exists to avoid (see the comment inside).
    /// </summary>
    internal static double[] HighlightDensityFromRoll(IReadOnlyList<ImageBuffer> images,
                                                    double[] tBase,
                                                    double? sprocketThreshold = null,
                                                    IReadOnlyList<ImageBuffer>? valueImages = null,
                                                    double edgeInset = 0.05,
                                                    double highlightPct = 99.5)
    {
        if (images.Count == 0)
            throw new ArgumentException("AutoWbHighFromRoll: empty image list");
        IReadOnlyList<ImageBuffer> valImages = valueImages ?? images;

        var tb = new double[3];
        for (int c = 0; c < 3; c++) tb[c] = Math.Max(tBase[c], 1e-10);

        // Every frame's highlight triple; the choice between them happens after the loop.
        var candidates = new List<double[]>();

        int frames = Math.Min(images.Count, valImages.Count);
        for (int f = 0; f < frames; f++)
        {
            ImageBuffer img = images[f], val = valImages[f];
            int h = img.Height, w = img.Width;

            // Edge inset: crop each border inward to drop the film-edge line.
            int yi = FilmBaseSampling.RoundHalfEven(h * edgeInset), xi = FilmBaseSampling.RoundHalfEven(w * edgeInset);
            if (h - 2 * yi < 4 || w - 2 * xi < 4) { yi = 0; xi = 0; }   // too small to inset
            int cw = w - 2 * xi, ch = h - 2 * yi;

            ImageBuffer inset = FilmBaseSampling.Crop(img, xi, yi, cw, ch);
            ImageBuffer insetVal = ReferenceEquals(img, val) ? inset : FilmBaseSampling.Crop(val, xi, yi, cw, ch);

            // NOTE: float64 luma here, unlike Sprocket's float32 one — Python does
            // .astype(np.float64).mean(axis=2) for the masks but hands the float32 frame to
            // estimate_dark_valley, which computes its own float32 luma internally. Two
            // different precisions on purpose; keep both.
            int n = cw * ch;
            var luma = new double[n];
            float[] id = inset.Data;
            for (int p = 0; p < n; p++)
                luma[p] = ((double)id[p * 3] + id[p * 3 + 1] + id[p * 3 + 2]) / 3.0;

            var keep = new bool[n];
            Array.Fill(keep, true);

            // 1. Bright end: drop light-board / sprockets, DILATED outward ~5%. The bare cut
            //    catches the sprocket's transmissive core, but the soft TRANSITION ring
            //    between that core and the opaque black frame edge sits below the cut — and
            //    those pixels are what slam the density into the -log10 clamp and poison the
            //    white point. Dilating by ~5% of the short edge swallows the ring.
            if (sprocketThreshold is double thr)
            {
                var board = new bool[n];
                bool any = false;
                for (int p = 0; p < n; p++) if (luma[p] > thr) { board[p] = true; any = true; }
                if (any)
                {
                    int radius = Math.Max(1, FilmBaseSampling.RoundHalfEven(Math.Min(ch, cw) * 0.05));
                    board = FilmBaseSampling.Dilate(board, cw, ch, radius);
                }
                for (int p = 0; p < n; p++) if (board[p]) keep[p] = false;
            }
            // 2. Dark end: drop the opaque mask / edge line. The valley is computed on the
            //    RAW inset frame, where it is calibrated; <= 0 means "no mask" → keep all.
            double darkValley = Sprocket.EstimateDarkValley(inset);
            if (darkValley > 0.0)
                for (int p = 0; p < n; p++) if (!(luma[p] > darkValley)) keep[p] = false;

            int keptCount = 0;
            for (int p = 0; p < n; p++) if (keep[p]) keptCount++;
            if (keptCount == 0) continue;

            // Density of every kept pixel relative to t_base; the highlight is the densest
            // end. The white point must come from ONE physical highlight, so pick pixels by
            // LUMA (total density = brightest scene point) and take their per-channel MEAN —
            // a same-source white point. Taking a per-channel percentile independently would
            // draw R, G and B from three DIFFERENT pixels; on an RGB-decouple roll the matrix
            // systematically lifts one channel's density, so that channel's independent
            // extreme is inflated and gets locked as the wb_high base, leaving the positive's
            // highlights cast ("white clouds look yellow"). Python hit exactly this.
            var dens = new double[keptCount * 3];
            var totalD = new double[keptCount];
            float[] vd = insetVal.Data;
            int k = 0;
            // One quantisation step in each channel's normalised units, as in the detector.
            double step = FilmBaseSampling.SourceStep(insetVal);
            var stepN = new double[3];
            for (int c = 0; c < 3; c++) stepN[c] = step / tb[c];

            for (int p = 0; p < n; p++)
            {
                if (!keep[p]) continue;
                double sum = 0;
                bool clamped = false;
                for (int c = 0; c < 3; c++)
                {
                    double tc = vd[p * 3 + c] / tb[c];
                    double dc = FrameParams.DensityOf(tc);
                    // A channel pinned at the clamp underflowed to zero transmittance: the value
                    // is a floor artefact, not a density, and this method's whole output is a
                    // per-channel MEAN over the top tail, so one fabricated 4.0 lands directly in
                    // the answer. Marked here rather than tested after the fact because the
                    // rejection below ranks on TOTAL density, which a single clamped channel does
                    // not lift past the ceiling — see IsEndpointSample.
                    if (dc >= FrameParams.DensityCeiling) clamped = true;
                    // And a channel too coarsely quantised to resolve its own density is the same
                    // kind of non-measurement one step short of the clamp — see IsResolved.
                    if (step > 0 && !FilmBaseSampling.IsResolved(tc, stepN[c])) clamped = true;
                    dens[k * 3 + c] = dc;
                    sum += dc;
                }
                // Route it into the existing rejection rather than adding a second pass: that
                // filter already drops everything at or above RealDensityCeiling, so pushing the
                // total to the clamp marks this sample without duplicating the compaction below.
                totalD[k] = clamped ? FrameParams.DensityCeiling : sum / 3.0;
                k++;
            }

            // Reject opaque sprocket / film-frame BLACK edges before picking the highlight.
            // These are fully light-blocking (t_norm → 0), so their density lands on
            // FrameParams.DensityCeiling (4.0), above any real picture tone (~1–1.5). Both the
            // bright cut and the dark valley miss them on rolls where the user kept the sprockets
            // in frame and the valley returned its no-op sentinel — and "pick max density" then
            // locks onto dead black instead of the highlight.
            int realCount = 0;
            for (int i = 0; i < keptCount; i++) if (totalD[i] < FrameParams.RealDensityCeiling) realCount++;
            if (realCount > 0 && realCount < keptCount)
            {
                var d2 = new double[realCount * 3];
                var t2 = new double[realCount];
                int j = 0;
                for (int i = 0; i < keptCount; i++)
                {
                    if (!(totalD[i] < FrameParams.RealDensityCeiling)) continue;
                    d2[j * 3] = dens[i * 3]; d2[j * 3 + 1] = dens[i * 3 + 1]; d2[j * 3 + 2] = dens[i * 3 + 2];
                    t2[j] = totalD[i];
                    j++;
                }
                dens = d2; totalD = t2; keptCount = realCount;
            }

            double thresh = FilmBaseSampling.Percentile(totalD, highlightPct);
            double[]? hiD = FilmBaseSampling.MeanOfRowsAtOrAbove(dens, totalD, keptCount, thresh)
                         ?? FilmBaseSampling.MeanOfRowsAtOrAbove(dens, totalD, keptCount, FilmBaseSampling.Percentile(totalD, highlightPct - 1.0));
            if (hiD is null) continue;

            candidates.Add(hiD);
        }

        if (candidates.Count == 0)
            throw new ArgumentException("AutoWbHighFromRoll: all pixels were masked out");

        // Same choice, same reasoning, same helper as DetectDMaxPerChannelFromRoll: the densest
        // frame whose highlight COLOUR agrees with the roll. Picking on density alone let one
        // frame with a strongly coloured highlight set the whole roll's channel ratios. These two
        // estimators answer the same question and feed the same field, so they must not disagree
        // about which frame speaks for the roll.
        return candidates[FilmBaseHighlightStats.PickQualityWeightedLogChromaMedoid(candidates)];
    }
}
