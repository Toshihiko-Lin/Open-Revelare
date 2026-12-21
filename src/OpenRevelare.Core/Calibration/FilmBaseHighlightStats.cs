namespace OpenRevelare.Core;

internal static class FilmBaseHighlightStats
{
    /// <summary>
    /// Where the roll's no-clip headroom is read off the per-frame channel maxima.
    ///
    /// This is a ROBUST pooling of a quantity that used to be pooled by plain maximum. The lift
    /// it feeds is applied to every frame of the roll, so a statistic decided by a single frame
    /// lets that frame set the roll's exposure — and the frame a maximum selects is always the
    /// deepest one, which on real film is systematically the most off-colour (depth and cast are
    /// correlated: an off-neutral highlight reads as denser). That is the same failure the
    /// quality-weighted log-chroma medoid already rejects at the triple, arriving through the
    /// rescale instead.
    ///
    /// 95 rather than 100: high enough that ordinary frame-to-frame spread still lifts the
    /// endpoint and the roll's real highlights stay unclipped, low enough that one anomalous
    /// frame in twenty cannot carry the roll. On a 32-frame roll it admits the 30th deepest
    /// frame — every frame at or below it keeps full headroom, and only a lone extreme above it
    /// gives up some highlight detail, recoverable with 单张 on that frame.
    /// </summary>
    /// <summary>
    /// Robust headroom percentile as a continuous function of effective evidence. One reliable
    /// frame stays at the maximum; additional independent frames smoothly approach P95. There is
    /// no population-size branch and therefore no discontinuity between 11 and 12 frames.
    /// </summary>
    internal static double AdaptiveHeadroomPercentile(double effectiveFrames)
    {
        double n = Math.Max(1.0, effectiveFrames);
        return 95.0 + 5.0 * Math.Exp(-(n - 1.0) / 5.0);
    }

    /// <summary>
    /// Which frame's highlight triple should stand for the roll: the one whose highlight colour
    /// the most OTHER frames agree with.
    ///
    /// Two properties of a triple matter and they are independent. Its ratios say what COLOUR the
    /// highlight is — and because the endpoints are per-channel divisors applied to every frame,
    /// that colour becomes the whole roll's. Its total density says how DEEP it is — but depth is
    /// repairable (the no-clip rescale lifts the winner) and colour is not, so colour decides.
    ///
    /// WHY CONSENSUS. The frames of a roll are repeated measurements of one film's highlight only
    /// where the brightest subject was actually neutral — a white wall, a cloud, a blown sky. Those
    /// frames all report the same ratios, to within grain, and there are typically several of
    /// them. A frame whose brightest subject was coloured (a sunset, a lamp, a red wall) reports
    /// that subject, and no two such frames report the same thing. So the film's colour is where
    /// the triples PILE UP, and a subject's colour is wherever one triple sits on its own. Ranking
    /// each frame by its distance to its nearest few neighbours finds the pile without knowing
    /// any frame's content. Measured on 诺日士1089 (12 frames): five well-exposed frames sit within
    /// ±1.5% of each other in R/G and ±2.5% in B/G, the seven shallow ones scatter over 17% and
    /// 40%, and the three tightest frames are the ones a person had picked as reference.
    ///
    /// WHY NOT DEPTH. A frame whose highlight is off-neutral reads as denser, since its strong
    /// channel inflates the total; whichever frame depth favours is systematically the one least
    /// representative in colour. Measured on an expired Superia 200 roll, the deepest frame was
    /// also the worst colour match and took the roll with it.
    ///
    /// WHY NOT THE MEDIAN. The median of the ratios assumes the frames scatter about the film's
    /// colour, so an asymmetric spread of coloured subjects pulls it off the cluster; and ranking
    /// by distance to a point a roll never produced can prefer a lone frame that happens to sit
    /// near that point over any member of the cluster. Consensus asks each frame how many others
    /// back it, which is the question actually being asked.
    ///
    /// WHY NOT A DEPTH TREND. An earlier revision fitted the roll's ratio-versus-depth line and
    /// read the colour off its shallow end, on the theory that a shallow highlight carries least
    /// of its subject. The trend it was fitting was an artefact of measuring ABSOLUTE densities:
    /// R/G = (dMin_R + s_R)/(dMin_G + s_G) tends to the base's own ratio as the span s shrinks,
    /// so on any orange-masked film R/G rises and B/G falls with depth whether or not the spans
    /// change at all — exactly the anti-correlated pair recorded on 除碳5219. Measured against the
    /// base, that roll-wide correlation on 诺日士1089 went from +0.76 to −0.14. Extrapolating the
    /// artefact to the shallow end pushed the endpoint toward the base's colour, the frame it
    /// picked was one of the scattered shallow ones, and the three best-ranked candidates were
    /// within 0.002 of each other, so the answer changed with the crop. The triples this sees are
    /// base-relative now (see the caller), and there is no trend left to fit.
    ///
    /// The result is still ONE frame's co-sited measurement — nothing about the triple is
    /// synthetic, which is the property the whole reduction exists to preserve.
    ///
    /// Under three frames there are no neighbours to consult: one odd frame out of two is
    /// indistinguishable from one out of one, and depth is the honest answer.
    /// </summary>
    internal static int PickQualityWeightedLogChromaMedoid(
        IReadOnlyList<double[]> perFrame,
        IReadOnlyList<double>? qualityWeights = null)
    {
        static double Total(double[] t) => t[0] + t[1] + t[2];

        if (perFrame.Count == 0)
            throw new ArgumentException("At least one highlight candidate is required.", nameof(perFrame));
        if (qualityWeights is not null && qualityWeights.Count != perFrame.Count)
            throw new ArgumentException("Quality weights must align with candidates.", nameof(qualityWeights));

        int densest = 0;
        for (int i = 1; i < perFrame.Count; i++)
            if (Total(perFrame[i]) > Total(perFrame[densest])) densest = i;

        int n = perFrame.Count;
        if (n < 3) return densest;

        // Log ratios are symmetric: doubling and halving a ratio are equally far apart. Raw
        // relative differences were asymmetric and changed their scale depending on which frame
        // happened to be under consideration.
        var logRg = new double[n];
        var logBg = new double[n];
        var weights = new double[n];
        for (int i = 0; i < n; i++)
        {
            double g = Math.Max(perFrame[i][1], 1e-9);
            logRg[i] = Math.Log(Math.Max(perFrame[i][0], 1e-9) / g);
            logBg[i] = Math.Log(Math.Max(perFrame[i][2], 1e-9) / g);
            double supplied = qualityWeights?[i] ?? 1.0;
            weights[i] = double.IsFinite(supplied) ? Math.Clamp(supplied, 0.01, 1.0) : 0.01;
        }

        // Tie-break on depth, toward the roll's MIDDLE. Frames of one cluster can be backed
        // equally well; the one nearest the roll's typical depth is the one least likely to be an
        // outlier in the other property, and the choice does not depend on frame order. Not the
        // deepest: on a roll of frames that agree exactly, that would hand the endpoint to a
        // lone deep frame — the case the headroom percentile below exists to keep out.
        var depths = new double[n];
        for (int i = 0; i < n; i++) depths[i] = Total(perFrame[i]);
        double midDepth = FilmBaseSampling.Median((double[])depths.Clone());

        int best = 0;
        double bestSupport = double.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            double support = 0.0;
            for (int j = 0; j < n; j++)
            {
                if (j == i) continue;
                double dr = logRg[j] - logRg[i];
                double db = logBg[j] - logBg[i];
                support += weights[j] * Math.Sqrt(dr * dr + db * db);
            }
            // The weights above say how strongly every observation should pull the consensus.
            // They do not, on their own, say whether candidate i is trustworthy enough to BE the
            // representative: a quantised/guard-fallback point sitting exactly between two sound
            // measurements can have the smallest geometric sum even though its own coordinates
            // are the least reliable. Dividing by sqrt(quality) adds that missing eligibility
            // term without making a modest 0.8-vs-1.0 quality difference overwhelm real chroma
            // agreement. Equal qualities cancel, preserving the ordinary medoid.
            support /= Math.Sqrt(weights[i]);
            if (support < bestSupport
                || (support == bestSupport
                    && (weights[i] > weights[best]
                        || (weights[i] == weights[best]
                            && Math.Abs(depths[i] - midDepth) < Math.Abs(depths[best] - midDepth)))))
            {
                bestSupport = support;
                best = i;
            }
        }
        return best;
    }

    internal static double WeightedLogChromaDispersion(
        IReadOnlyList<double[]> candidates,
        IReadOnlyList<double> weights,
        int centre)
    {
        double cg = Math.Max(candidates[centre][1], 1e-9);
        double cr = Math.Log(Math.Max(candidates[centre][0], 1e-9) / cg);
        double cb = Math.Log(Math.Max(candidates[centre][2], 1e-9) / cg);
        var distance = new double[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            double g = Math.Max(candidates[i][1], 1e-9);
            double dr = Math.Log(Math.Max(candidates[i][0], 1e-9) / g) - cr;
            double db = Math.Log(Math.Max(candidates[i][2], 1e-9) / g) - cb;
            distance[i] = Math.Sqrt(dr * dr + db * db);
        }
        return WeightedPercentile(distance, weights, 50.0);
    }

    /// <summary>
    /// How many full-quality independent frames a set of quality votes represents.
    ///
    /// Kish effective sample size by itself is scale invariant: twenty equally poor 0.05 votes
    /// look exactly like twenty perfect 1.0 votes.  That is useful for survey weights but wrong
    /// for measurement quality.  The usable evidence is therefore bounded by BOTH Kish ESS
    /// (one dominant frame cannot masquerade as a roll) and the sum of the absolute quality votes
    /// (many equally weak frames cannot masquerade as strong evidence). One candidate remains one
    /// frame so the adaptive endpoint stays at P100 rather than becoming numerically undefined.
    /// </summary>
    internal static double QualityWeightedEffectiveFrames(IReadOnlyList<double> weights)
    {
        double sum = 0.0, squares = 0.0;
        foreach (double raw in weights)
        {
            double w = double.IsFinite(raw) ? Math.Max(raw, 0.0) : 0.0;
            sum += w;
            squares += w * w;
        }
        if (!(squares > 0)) return 1.0;
        double kish = sum * sum / squares;
        return Math.Max(1.0, Math.Min(sum, kish));
    }

    /// <summary>
    /// A linearly interpolated weighted percentile using each observation's weight midpoint.
    /// Zero/invalid weights do not vote. Midpoint interpolation matters here: changing an adaptive
    /// target smoothly must not merely move a discrete order-statistic switch to another frame
    /// count.
    /// </summary>
    internal static double WeightedPercentile(
        IReadOnlyList<double> values,
        IReadOnlyList<double> weights,
        double percentile)
    {
        if (values.Count == 0 || values.Count != weights.Count)
            throw new ArgumentException("Values and weights must be non-empty and aligned.");
        var pairs = new List<(double Value, double Weight)>(values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            if (!double.IsFinite(values[i])) continue;
            double w = double.IsFinite(weights[i]) ? Math.Max(0.0, weights[i]) : 0.0;
            if (w > 0) pairs.Add((values[i], w));
        }
        if (pairs.Count == 0) throw new ArgumentException("No finite positively weighted values.");
        pairs.Sort((a, b) => a.Value.CompareTo(b.Value));
        if (pairs.Count == 1) return pairs[0].Value;

        // Interpolation must not bridge a clearly separated extreme into a value no frame ever
        // supported.  Estimate ordinary spacing robustly, then treat a gap six times larger as a
        // population boundary. This is what lets twenty tightly grouped frames reject one deep
        // frame while still making the percentile continuous inside the ordinary population.
        var positiveGaps = new List<double>(pairs.Count - 1);
        for (int i = 1; i < pairs.Count; i++)
        {
            double gap = pairs[i].Value - pairs[i - 1].Value;
            if (gap > 0) positiveGaps.Add(gap);
        }
        double ordinaryGap = positiveGaps.Count >= 3
            ? FilmBaseSampling.Median(positiveGaps.ToArray())
            // With four or more observations, one or two distinct jumps amid repeated values are
            // population boundaries, not enough evidence for a spacing to interpolate across.
            : pairs.Count >= 4 ? 0.0 : double.PositiveInfinity;

        double total = pairs.Sum(x => x.Weight);
        double target = Math.Clamp(percentile, 0.0, 100.0) / 100.0;
        double cumulative = 0.0;
        double previousPosition = 0.0;
        double previousValue = pairs[0].Value;
        for (int i = 0; i < pairs.Count; i++)
        {
            double position = (cumulative + 0.5 * pairs[i].Weight) / total;
            if (target <= position)
            {
                if (i == 0) return pairs[i].Value;
                double valueGap = pairs[i].Value - previousValue;
                if (valueGap > Math.Max(ordinaryGap * 6.0, 1e-9)) return previousValue;
                double span = Math.Max(position - previousPosition, 1e-12);
                double t = Math.Clamp((target - previousPosition) / span, 0.0, 1.0);
                return previousValue + t * (pairs[i].Value - previousValue);
            }
            cumulative += pairs[i].Weight;
            previousPosition = position;
            previousValue = pairs[i].Value;
        }
        return pairs[^1].Value;
    }

    /// <summary>
    /// The uniform no-clip rescale, on its own: lift a co-sited highlight triple until every
    /// channel's own densest kept pixel sits at or below its endpoint, moving all three by ONE
    /// factor so the ratios between them — the colour balance — survive untouched.
    ///
    /// "Untouched" holds for densities measured AGAINST THE FILM BASE, which is what the
    /// inversion's spans are. On absolute densities the same factor adds (k−1)·dMin to each
    /// channel's span, a cast in the base's colour — see the caller's note on tBase.
    ///
    /// Split out of <see cref="FilmBase.DetectDMaxPerChannelFromRoll"/>, which is currently its only
    /// caller. THIS IS A CALIBRATION STEP, not a general safety net: it belongs where the
    /// endpoints are being chosen from scratch and an endpoint under a channel's own maximum would
    /// bake a clipped channel into the whole roll. Do not reach for it to "protect" a triple some
    /// later stage has already placed — the lift is >= 1 by construction, so it can only push the
    /// endpoints up, and on an already-placed triple that reads as an unasked-for exposure change.
    /// 智能色偏修正 used to call it for exactly that reason and had to stop; see AutoWbAiAsync step 3.
    ///
    /// The factor is the largest overshoot across the three channels, so the worst offender lands
    /// exactly on its endpoint and the other two stay below theirs. It is never less than 1: a
    /// triple that already clears every channel is returned unchanged.
    /// </summary>
    /// <param name="endpoint">Co-sited per-channel highlight densities. Not mutated.</param>
    /// <param name="channelMax">Per-channel maximum density over the same kept pixels the
    /// endpoint was measured on — see <see cref="MaxChannelDensityFromRoll"/>.</param>
    internal static double[] RescaleToClearChannelMax(double[] endpoint, double[] channelMax)
    {
        double scale = 1.0;
        for (int c = 0; c < 3; c++)
        {
            if (endpoint[c] <= 0 || !double.IsFinite(channelMax[c])) continue;
            double need = channelMax[c] / endpoint[c];
            if (need > scale) scale = need;
        }
        return new[] { endpoint[0] * scale, endpoint[1] * scale, endpoint[2] * scale };
    }

    /// <summary>
    /// Per-channel MAXIMUM density over the pixels <see cref="FilmBase.DetectDMaxPerChannelFromRoll"/>
    /// would keep — same edge inset, same keep mask, same real-density ceiling, same t_base.
    ///
    /// This is the second half of what the detector's no-clip rescale needs, and it exists as its
    /// own entry point so "does this triple clear the frame?" can be asked — and tested — apart
    /// from the detector's own measurement pass. Deliberately NOT co-sited: the whole question is whether any
    /// single channel anywhere overshoots, so each channel's own extreme is the right statistic —
    /// which is safe here precisely because the result is only ever used as a uniform scale factor
    /// (see <see cref="RescaleToClearChannelMax"/>), never as an endpoint triple in its own right.
    /// </summary>
    /// <returns>Three maxima, or all-zero when no pixel survived the masks.</returns>
    internal static double[] MaxChannelDensityFromRoll(
        IReadOnlyList<ImageBuffer> images, double[] tBase,
        IReadOnlyList<ImageBuffer>? masks = null, double? sprocketThreshold = null,
        double edgeInset = 0.05)
    {
        var chanMax = new double[3];
        for (int i = 0; i < images.Count; i++)
        {
            ImageBuffer img = images[i];
            ImageBuffer mask = masks is not null && i < masks.Count ? masks[i] : img;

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

            // The plateau guard has to run HERE TOO, on the same population and by the same rule.
            // The rescale lifts the detector's endpoint until it clears this maximum, so a flat
            // block excluded from the endpoint's tail but still counted here is re-admitted
            // through the back door: measured, a 200-pixel block at 2.80 was correctly kept out
            // of the tail, and the rescale then pulled the endpoint from the picture's 2.60 up to
            // 2.80 anyway — the guard bought exactly nothing. The two populations must agree,
            // which is the invariant the IsEndpointSample comments below already state for the
            // per-sample tests; the plateau rule is now part of it.
            var chanDens = new double[3][];
            for (int c = 0; c < 3; c++) chanDens[c] = new double[n];
            int kept = 0;
            // Same resolution test as the detector, and it MUST stay the same — see the ceiling
            // note below for why this maximum and that endpoint have to be drawn from one and the
            // same population.
            double step = FilmBaseSampling.SourceStep(img);
            var stepN = new double[3];
            for (int c = 0; c < 3; c++) stepN[c] = step / Math.Max(tBase[c], 1e-10);
            for (int p = 0; p < n; p++)
            {
                if (!keep[p]) continue;
                double t0 = img.Data[p * 3] / Math.Max(tBase[0], 1e-10);
                double t1 = img.Data[p * 3 + 1] / Math.Max(tBase[1], 1e-10);
                double t2 = img.Data[p * 3 + 2] / Math.Max(tBase[2], 1e-10);
                if (step > 0 && !(FilmBaseSampling.IsResolved(t0, stepN[0]) && FilmBaseSampling.IsResolved(t1, stepN[1])
                                  && FilmBaseSampling.IsResolved(t2, stepN[2]))) continue;
                double d0 = FrameParams.DensityOf(t0);
                double d1 = FrameParams.DensityOf(t1);
                double d2 = FrameParams.DensityOf(t2);
                // Same test as the detector, and it MUST stay the same: this maximum is what the
                // no-clip rescale compares the detector's endpoint against, so a pixel counted
                // here but rejected there would demand headroom for a sample the endpoint was
                // never allowed to see — which is precisely how a clamped blue channel dragged the
                // whole triple up by 1.75x.
                if (!FilmBaseSampling.IsEndpointSample(d0, d1, d2)) continue;
                chanDens[0][kept] = d0; chanDens[1][kept] = d1; chanDens[2][kept] = d2;
                kept++;
            }
            if (kept == 0) continue;

            // The guarded maximum is the densest sample that is not part of a skipped plateau —
            // a tail of one, walked by the same rule as the endpoint's tail.
            var (spike, guard) = FilmBaseSampling.SpikeThresholds(kept, MaxChannelTailFraction);
            for (int c = 0; c < 3; c++)
            {
                var keys = new double[kept];
                Array.Copy(chanDens[c], keys, kept);
                var order = new int[kept];
                for (int q = 0; q < kept; q++) order[q] = q;
                Array.Sort(keys, order);

                int[] idx = FilmBaseSampling.DenseTailIndices(keys, order, kept, 1, spike, guard)
                         ?? FilmBaseSampling.DenseTailIndices(keys, order, kept, 1, double.PositiveInfinity, 0.0)!;
                double d = chanDens[c][idx[0]];
                if (d > chanMax[c]) chanMax[c] = d;
            }
        }
        return chanMax;
    }

    /// <summary>
    /// The tail depth the no-clip maximum's plateau guard is scaled against.
    ///
    /// It matches <see cref="FilmBase.DetectDMaxPerChannelFromRoll"/>'s 0.1%, deliberately: the two
    /// measurements are compared against each other by the rescale, so they must call the same
    /// thing a plateau. The maximum itself is still a single sample — only the threshold is
    /// borrowed.
    /// </summary>
    private const double MaxChannelTailFraction = 0.001;

    /// <summary>
    /// Maximum optical density (most opaque region) as the 99.9th density percentile,
    /// which suppresses dust / hot-pixel outliers.
    /// Must be called on the T_norm image (T / T_base), NOT on raw T.
    /// </summary>
    internal static double DetectDMax(ImageBuffer image) => DetectDMax(image, null, null);

    /// <summary>
    /// <see cref="DetectDMax(ImageBuffer)"/> restricted to the pixels that are actually film.
    ///
    /// D_max is the DENSEST point, so it is precisely the measurement an opaque blocking card
    /// steals: the card is darker than any exposed area, so it wins the 99.9th density percentile
    /// outright and the roll's white end is set by a piece of cardboard. The bright board matters
    /// less here (it is the low-density end) but is excluded for consistency — one definition of
    /// "film" across every automatic measurement.
    /// </summary>
    /// <param name="maskFrame">RAW-domain frame the cuts key off, since the valleys are calibrated
    /// on raw luma while <paramref name="image"/> is already T_norm. Null → no masking.</param>
    /// <param name="sprocketThreshold">Board cut, or null to auto-estimate.</param>
    internal static double DetectDMax(ImageBuffer image, ImageBuffer? maskFrame,
                                    double? sprocketThreshold)
    {
        float[] d = image.Data;
        bool[]? keep = FilmBaseSampling.KeepMaskFor(image, maskFrame, sprocketThreshold);

        var density = new double[keep is null ? d.Length : image.PixelCount * 3];
        int n = 0;
        for (int p = 0; p < image.PixelCount; p++)
        {
            if (keep is not null && !keep[p]) continue;
            for (int c = 0; c < 3; c++)
                density[n++] = FrameParams.DensityOf(d[p * 3 + c]);
        }
        if (n == 0) return 0.0;
        var used = new double[n];
        Array.Copy(density, used, n);
        return FilmBaseSampling.GuardedHighPercentile(used, 99.9);
    }

    /// <summary>
    /// <see cref="DetectDMax(ImageBuffer)"/> resolved PER CHANNEL — each channel's own 99.9th density
    /// percentile rather than one percentile over all three pooled together.
    ///
    /// Pooling answers "how deep does this frame go", which is the right question for a scalar
    /// d_max. It is the wrong question for endpoints: the three channels reach different
    /// densities in the darkest area (that difference IS the highlight colour balance), and
    /// pooling averages it away before it can be measured.
    /// Must be called on the T_norm image (T / T_base), NOT on raw T.
    /// </summary>
    internal static double[] DetectDMaxPerChannel(ImageBuffer image)
        => DetectDMaxPerChannel(image, null, null);

    /// <summary>
    /// <see cref="DetectDMaxPerChannel(ImageBuffer)"/> restricted to film pixels — see
    /// <see cref="DetectDMax(ImageBuffer, ImageBuffer, double?)"/> for why the cut matters.
    ///
    /// It matters MORE per channel than for the scalar. A neutral blocking card sets all three
    /// endpoints to the same value, so the inversion — which divides each channel by its own
    /// endpoint — reads the roll's highlight balance off the card instead of off the film, and
    /// the highlight cast the per-channel model exists to capture is flattened away.
    /// </summary>
    internal static double[] DetectDMaxPerChannel(ImageBuffer image, ImageBuffer? maskFrame,
                                                double? sprocketThreshold)
    {
        float[] d = image.Data;
        int n = image.PixelCount;
        bool[]? keep = FilmBaseSampling.KeepMaskFor(image, maskFrame, sprocketThreshold);

        var res = new double[3];
        var col = new double[n];
        for (int c = 0; c < 3; c++)
        {
            int k = 0;
            for (int p = 0; p < n; p++)
            {
                if (keep is not null && !keep[p]) continue;
                col[k++] = FrameParams.DensityOf(d[p * 3 + c]);
            }
            if (k == 0) return DetectDMaxPerChannel(image);   // all masked out → measure everything
            var used = new double[k];
            Array.Copy(col, used, k);
            res[c] = FilmBaseSampling.GuardedHighPercentile(used, 99.9);
        }
        return res;
    }
}
