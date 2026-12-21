namespace OpenRevelare.Core;

internal static class FilmBasePositiveEstimator
{
    /// <summary>
    /// The white end for a POSITIVE roll, measured where the reference actually lives: on the
    /// CROPPED picture, pooled across the roll, with gross outliers skipped.
    ///
    /// THE ROLE REVERSAL, STATED. A negative measures its base on the UNCROPPED frame, because a
    /// negative's base is the bare orange margin that a crop removes (see the roll pass's own note:
    /// "the base lives in the margin a crop removes"). A positive is the mirror image: its
    /// unexposed margin develops to DENSE black, so it is not a white reference at all — the white
    /// reference is the clear/transparent highlight INSIDE the picture. Measuring a positive the
    /// negative's way therefore points the estimator at exactly the content it must ignore: light
    /// board, sprocket gaps and rebate, all of which sit outside the frame the user cropped to.
    ///
    /// WHY POOLED, NOT PER FRAME. A roll is one strip of one film under one light, so its white end
    /// is one number; a per-frame answer makes the same film render bright on one frame and dark on
    /// the next, which is the inconsistency reported as "自动分析的白点不准确". Pooling by MEDIAN is
    /// the same rule <see cref="FilmBase.EstimateTBaseFromRoll"/> already uses for negatives.
    ///
    /// WHY OUTLIERS ARE SKIPPED. A leader frame (fogged, or shot off the film entirely) reads as one
    /// bright nothing; letting it vote drags the whole roll. A frame whose bright end deviates from
    /// the roll median by more than <paramref name="outlierFactor"/> is dropped and the median is
    /// taken again — the median already resists a single bad frame, and this keeps a roll with
    /// several from drifting.
    /// </summary>
    /// <param name="pictures">Per-frame buffers of the KEPT PICTURE (cropped where a crop exists).</param>
    /// <param name="outlierFactor">A frame votes only if its bright end is within this factor of the
    /// roll median, per channel.</param>
    internal static double[]? EstimatePositiveWhiteEndFromRoll(
        IReadOnlyList<ImageBuffer> pictures, double outlierFactor = 1.6)
    {
        if (pictures.Count == 0) return null;
        var picks = new List<double[]>();
        for (int f = 0; f < pictures.Count; f++)
        {
            if (pictures[f] is not { } pic || pic.PixelCount == 0) continue;
            try { picks.Add(FilmBaseRollEstimator.EstimateTBaseFromRoll(new[] { pic })); }
            catch (ArgumentException) { /* no usable bright end in this frame */ }
        }
        if (picks.Count == 0) return null;

        double[] MedianOf(List<double[]> set)
        {
            var m = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var vals = set.Select(p => p[c]).OrderBy(v => v).ToArray();
                m[c] = vals[vals.Length / 2];
            }
            return m;
        }

        double[] first = MedianOf(picks);
        var kept = picks.Where(p => Enumerable.Range(0, 3).All(c =>
            p[c] > 0 && p[c] <= first[c] * outlierFactor && p[c] >= first[c] / outlierFactor)).ToList();
        double[] tBase = kept.Count > 0 ? MedianOf(kept) : first;
        FilmBaseSampling.Quantise(tBase);
        FilmBaseSampling.ClampToPhysicalBase(tBase);
        if (tBase.Any(x => x <= 0)) return null;
        // Picture highlights are not a neutral colour reference. Use one exposure anchor so
        // a coloured subject cannot white-balance the whole slide; only measured lamp/reference
        // light may supply different channel gains. Max keeps the brightest channel in range.
        double white = tBase.Max();
        return new[] { white, white, white };
    }

    /// <summary>
    /// The white end for a POSITIVE roll, measured where the reference physically is: through the
    /// perforations.
    ///
    /// A positive's white end is <c>D_min</c>, the clearest material on the strip. The picture's
    /// own brightest patch is the wrong witness — it is whatever was in front of the camera (a
    /// white wall, fog, a specular highlight), it changes from frame to frame, and it may be
    /// coloured. The perforations are punched through the film, so the light recorded in them saw
    /// no dye at all, and every frame of a roll saw the same lamp through the same holes. That is a
    /// white reference by construction, and it is roll-constant without any pooling argument.
    ///
    /// The frames must be UNCROPPED previews. A 3:2 crop removes the perforations entirely, and
    /// that is the same reason a negative's base is measured before the crop: the reference lives
    /// in the margin the crop takes away.
    ///
    /// Values are camera-native and therefore NOT equal across channels — see
    /// <see cref="FilmPerforations"/>; the channel ratios are the lamp's colour as the sensor
    /// recorded it, and they are what the inversion divides out.
    ///
    /// Frames without a perforation pair are skipped. If none has one the method returns null and
    /// the caller keeps the picture-based estimator; that is the fallback for a cropped scan or a
    /// camera whose holder hid the edges. Pooling and gross-outlier rejection are the same rules
    /// <see cref="EstimatePositiveWhiteEndFromRoll"/> uses, so the two answers are interchangeable
    /// in level and only differ in where they were measured.
    /// </summary>
    /// <param name="uncroppedFrames">Per-frame buffers BEFORE any crop; crop removes the holes.</param>
    /// <param name="outlierFactor">A frame votes only if every channel is within this factor of the
    /// first roll median.</param>
    internal static double[]? EstimateWhiteEndFromPerforations(
        IReadOnlyList<ImageBuffer> uncroppedFrames, double outlierFactor = 1.6)
    {
        ArgumentNullException.ThrowIfNull(uncroppedFrames);
        if (uncroppedFrames.Count == 0) return null;
        var picks = new List<double[]>();
        for (int f = 0; f < uncroppedFrames.Count; f++)
        {
            if (uncroppedFrames[f] is not { } frame || frame.PixelCount == 0) continue;
            try
            {
                if (FilmPerforations.MeasureWhiteEnd(frame) is { } pick) picks.Add(pick);
            }
            catch (ArgumentException) { /* no usable perforation pair in this frame */ }
        }
        if (picks.Count == 0) return null;

        double[] MedianOf(List<double[]> set)
        {
            var m = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var vals = set.Select(p => p[c]).OrderBy(v => v).ToArray();
                m[c] = vals[vals.Length / 2];
            }
            return m;
        }

        double[] first = MedianOf(picks);
        var kept = picks.Where(p => Enumerable.Range(0, 3).All(c =>
            p[c] > 0 && p[c] <= first[c] * outlierFactor && p[c] >= first[c] / outlierFactor)).ToList();
        double[] tBase = kept.Count > 0 ? MedianOf(kept) : first;
        FilmBaseSampling.Quantise(tBase);
        FilmBaseSampling.ClampToPhysicalBase(tBase);
        return tBase.Any(x => !(x > 0) || !double.IsFinite(x)) ? null : tBase;
    }

    /// <summary>
    /// The black end for a POSITIVE roll, measured as the unexposed film between the perforations:
    /// the density distance from the white end down to the middle of that bridge, pooled across
    /// the roll. The lip outside the holes is not part of the sample — a holder or the gap beside
    /// the strip is darker than the emulsion and would otherwise set the black end.
    ///
    /// <para>WHY THE EDGE AND NOT THE PICTURE. On a reversal film the unexposed area outside the
    /// camera gate is the film's true D_max: the densest material on the strip. The picture's own
    /// darkest patch is scene content, and on a strip that still shows the gaps between frames or
    /// the black surround it is the GAP, not the film, that wins — which is the "black end dragged
    /// to 2.9–3.2" failure. The film bridges between the perforations are known to be unexposed
    /// and are locked to the row geometry, so they are the physical reference.</para>
    ///
    /// <para>THE SPAN IS RELATIVE, NOT ABSOLUTE. Both the hole light and the edge are scaled by
    /// the copy-stand exposure, so their ratio is a film property that survives exposure drift
    /// across a roll. The returned values are densities ABOVE the white end; the caller adds its
    /// roll D_min. That is the same unit <see cref="FilmBase.DetectDMaxPerChannelFromRoll"/> reports, so the
    /// two are directly comparable.</para>
    ///
    /// <para>THE DATA DECIDES WHETHER THE EDGE IS UNEXPOSED. A clear (negative) edge, a fogged
    /// edge, or one lifted by stray light is not a black reference. Each frame is gated by
    /// <see cref="FilmPerforations.MeasureBlackSpan"/> — genuinely dark complement, at least
    /// <see cref="FilmPerforations.MinBlackSpanD"/> below white, channels within
    /// <see cref="FilmPerforations.MaxBlackSpanSpread"/> — and the roll is rejected if the pooled
    /// result fails the same tests. On the real 81-frame folder those tests keep a 43-frame
    /// positive segment (2.85/2.80/2.78 D, spread 1.04) and reject a 38-frame clear-edge segment
    /// (1.19/1.22/1.30 D) instead of reporting it as black.</para>
    ///
    /// <para>The frames must be UNCROPPED: a 3:2 crop removes the perforation band. The roll path
    /// measures it on the same uncropped Stage-1 buffers as the white end (the 512 px analysis
    /// preview on the sample). The gate is not resolution-fragile here: on the sample it kept the
    /// same 43 positive frames at 512 and 1600 px, and the pooled span differed by 0.004 D.</para>
    /// </summary>
    internal static double[]? EstimateBlackSpanFromPerforations(
        IReadOnlyList<ImageBuffer> uncroppedFrames, double outlierFactor = 1.6)
    {
        ArgumentNullException.ThrowIfNull(uncroppedFrames);
        var picks = new List<double[]>();
        for (int f = 0; f < uncroppedFrames.Count; f++)
        {
            if (uncroppedFrames[f] is not { } frame || frame.PixelCount == 0) continue;
            try
            {
                if (FilmPerforations.MeasureBlackSpan(frame) is { } pick) picks.Add(pick);
            }
            catch (ArgumentException) { /* no usable perforation band in this frame */ }
        }
        return PoolBlackSpans(picks, outlierFactor);
    }

    /// <summary>
    /// Pool already-measured relative black spans (see
    /// <see cref="EstimateBlackSpanFromPerforations"/>). Exposed so a caller that already holds
    /// per-frame spans can pool them without measuring again.
    /// </summary>
    internal static double[]? PoolBlackSpans(
        IReadOnlyList<double[]> blackSpans, double outlierFactor = 1.6)
    {
        ArgumentNullException.ThrowIfNull(blackSpans);
        var picks = blackSpans.Where(p => p is { Length: >= 3 }).ToList();
        if (picks.Count == 0) return null;

        double[] MedianOf(List<double[]> set)
        {
            var m = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var vals = set.Select(p => p[c]).OrderBy(v => v).ToArray();
                m[c] = vals[vals.Length / 2];
            }
            return m;
        }

        double[] first = MedianOf(picks);
        var kept = picks.Where(p => Enumerable.Range(0, 3).All(c =>
            p[c] > 0 && p[c] <= first[c] * outlierFactor && p[c] >= first[c] / outlierFactor)).ToList();
        double[] span = kept.Count > 0 ? MedianOf(kept) : first;
        FilmBaseSampling.Quantise(span);
        if (span.Any(x => !(x > 0) || !double.IsFinite(x))) return null;
        if (span.Min() < FilmPerforations.MinBlackSpanD) return null;
        if (span.Max() / span.Min() > FilmPerforations.MaxBlackSpanSpread) return null;
        return span;
    }

    /// <summary>
    /// Keep a POSITIVE's white end at or above the frame's own bright end.
    ///
    /// The base estimators were written for negatives, where the frame margin is bare orange base:
    /// the BRIGHTEST material on the film, and therefore the natural thing to find. On a positive
    /// the margin is unexposed and therefore DENSE, so the brightest material is the picture's own
    /// highlight (or the light table). That inverts the assumption the board cut rests on: the cut
    /// is supposed to remove the light table, but on a slide the table and the film's clear areas
    /// are within a stop of each other, so the estimator can place the cut BELOW the film's clear
    /// base and then report some dense interior as "the base".
    ///
    /// When that happens the white end lands INSIDE the picture, which is overexposure by
    /// construction: every film density from there up to the real bright end is at or above Cineon
    /// white and clips. Measured on the real slide roll, frame DSC02016 read
    /// t_base 0.066 where its film's bright end is 0.485 — a white end of D_min 1.183 against 0.31,
    /// and the rendered picture came back with a median luminance of 0.99. With the clamp it is
    /// 0.48 and the highlights carry tone again.
    ///
    /// The clamp can only RAISE the white end toward the frame's bright end; it never moves it
    /// below what the estimator measured, so a roll whose base really is darker than its highlights
    /// (nothing in frame brighter than the picture) is left alone.
    /// </summary>
    /// <param name="tBase">The estimated base transmittance, for a positive roll.</param>
    /// <param name="image">The frame the base was measured on.</param>
    internal static double[] KeepWhiteEndAtBrightEnd(double[] tBase, ImageBuffer image)
    {
        ArgumentNullException.ThrowIfNull(tBase);
        ArgumentNullException.ThrowIfNull(image);
        double[] bright = FilmBaseRollEstimator.EstimateTBaseFromRoll(new[] { image });

        // ONE TRIPLE OR THE OTHER, never a mix. Both candidates are CO-SITED — three channels read
        // off one physical patch of film — and that is the property that makes them meaningful:
        // their channel RATIOS are what the white end's colour balance is. Taking a per-channel max
        // of two co-sited triples produces a third triple that corresponds to NO patch of film at
        // all, and a neutral base can come out with a large channel spread purely from the splice.
        // (Measured: base [0.50, 0.30, 0.66] against bright [0.32, 0.69, 0.41] splices to
        // [0.50, 0.69, 0.66] — a spread the film never had.)
        //
        // Which one wins is decided by a single scalar over the whole triple: whichever is
        // brighter overall. The bright-tail estimate is only used to rescue a base that landed
        // inside the picture (which is what the overexposure was), and "brighter overall" is the
        // same question asked once instead of three times.
        double totalBright = bright.Take(3).Sum();
        double totalBase = tBase.Take(3).Sum();
        var res = (double[])(totalBright > totalBase ? bright : tBase).Clone();
        FilmBaseSampling.ClampToPhysicalBase(res);
        return res;
    }
}
