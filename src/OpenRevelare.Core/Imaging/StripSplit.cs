namespace OpenRevelare.Core;

/// <summary>
/// Splits a scan holding several negatives into one rect per frame — the import-time
/// pre-pass for scanner TIFFs, where a single file is a whole strip, or several strips laid
/// side by side in a flatbed holder, rather than one photo.
///
/// Detection is scanner-agnostic: it reads the film's own structure and uses no holder
/// catalogue, no assumed scan extent and no DPI. That is deliberate. The X5-Crop route was
/// evaluated first and derives its scale from a known Hasselblad/Imacon holder; every real
/// sample scan tried against it is a strip trimmed in Photoshop whose aspect (≈2.6) is
/// nowhere near a full holder (≈7.2), and it detected nothing at all on any of them.
///
/// The signal used instead is that a gutter — the bare film base between two frames — is
/// FLAT AND BRIGHT. Both halves are load-bearing:
///
/// * Flat alone fails. An overcast sky is as smooth as the base (σ≈0.011 for both on one
///   sample), so flatness on its own reports five frames where there are two.
/// * Bright alone fails. Low-contrast scans put picture mid-tones near the base level.
///
/// Together they separate cleanly, because bare film base is unexposed — on a negative that
/// is the brightest thing on the strip — while carrying no image detail.
///
/// Measured 9 of 11 on real scans from two different scanners, median 20 ms on a
/// downsampled preview. The two misses are mild over-splits (one frame reported as two),
/// which the split dialog lets the user fix by deleting a divider. Callers are expected to
/// present the result for confirmation rather than apply it blind.
/// </summary>
public static class StripSplit
{
    /// <summary>One detected frame: normalised rect in [0,1], origin top-left, in the
    /// SOURCE image's own axes (already un-rotated if the strip ran horizontally).</summary>
    public readonly record struct Rect(double X, double Y, double W, double H);

    /// <summary>
    /// Locate the frames in <paramref name="image"/>, for every strip it holds.
    ///
    /// Returns one list per strip, in the order the strips run across the scan. Empty when the
    /// image holds no recognisable film; a single list of one rect when the scan is one frame.
    /// Callers should treat 0 or 1 total frames as "nothing to split" rather than as an error.
    /// </summary>
    /// <param name="image">Decoded scan, any resolution. A downsampled preview is expected
    /// and sufficient — the rects are normalised, so they apply unchanged at full size.</param>
    /// <param name="minFrameFraction">Spans shorter than this fraction of the strip are
    /// discarded as sprocket gaps or leader rather than kept as frames.</param>
    public static IReadOnlyList<IReadOnlyList<Rect>> DetectStrips(
        ImageBuffer image, double minFrameFraction = 0.05)
    {
        // Work with the strips running down the rows, whatever way round they were scanned;
        // the mapping back to source axes happens at the end.
        bool vertical = image.Height >= image.Width;
        int length = vertical ? image.Height : image.Width;   // along each strip
        int across = vertical ? image.Width : image.Height;
        if (length < 16 || across < 8) return Array.Empty<IReadOnlyList<Rect>>();

        float[] luma = Luma(image, vertical, length, across);

        var strips = new List<IReadOnlyList<Rect>>();
        foreach (var (c0, c1) in StripBands(luma, length, across))
        {
            if (c1 - c0 < 8) continue;
            var spans = DetectInBand(luma, length, across, c0, c1, minFrameFraction, null, out _);
            if (spans.Count > 0) strips.Add(ToRects(spans, vertical, c0, c1, length, across));
        }
        return strips;
    }

    /// <summary>
    /// Backwards-compatible single-strip entry point: the frames of the widest strip only.
    ///
    /// Kept for callers that cannot express more than one strip. Prefer
    /// <see cref="DetectStrips"/>, which does not silently drop the other columns of a
    /// multi-column scan.
    /// </summary>
    public static IReadOnlyList<Rect> Detect(ImageBuffer image, double minFrameFraction = 0.05)
    {
        var strips = DetectStrips(image, minFrameFraction);
        return strips.Count == 0 ? Array.Empty<Rect>() : strips[0];
    }

    /// <summary>Locate all strips and frames in the image after applying the returned
    /// clockwise rotation about its centre. The source buffer is left unchanged.</summary>
    public static StripDetectionResult DetectStripsDetailed(ImageBuffer image, StripSplitOptions? options = null)
    {
        options ??= StripSplitOptions.Default;
        bool vertical = image.Height >= image.Width;
        int length = Math.Max(image.Width, image.Height), across = Math.Min(image.Width, image.Height);
        if (length < 16 || across < 8) return new([], 0);

        float[] luma = Luma(image, vertical, length, across);
        if (!luma.AsSpan().ContainsAnyExcept(luma[0])) return new([], 0);
        double tilt = options.EstimateTilt ? StripSplitTilt.Estimate(luma, length, across) : 0;
        if (tilt != 0) luma = StripSplitTilt.Rotate(luma, length, across, tilt);
        // Transposing a horizontal strip reverses the sense of a rotation.
        double correction = vertical ? tilt : -tilt;
        var strips = new List<StripDetectionBand>();
        foreach (var (left, right) in StripBands(luma, length, across, allowFullBleed: true))
        {
            if (right - left < 8) continue;
            var (lo, hi, filmWidth) = options.TrimRebate
                ? StripSplitEdges.TrimRebateBand(luma, length, across, left, right, options.Format)
                : (left, right, right - left);
            if (hi - lo < 8) continue;
            double expected = filmWidth * options.PitchRatio;
            var spans = DetectInBand(luma, length, across, lo, hi, options.MinFrameFraction,
                options, out bool usedDp, expected);
            if (spans.Count > 0)
                strips.Add(new(ToRects(spans, vertical, lo, hi, length, across), correction, usedDp));
        }
        return new(strips, correction);
    }

    private static List<(int Lo, int Hi)> DetectInBand(float[] luma, int length, int across,
        int c0, int c1, double minFrameFraction, StripSplitOptions? options, out bool usedDp, double expected = 0)
    {
        usedDp = false;

        // Central half of the strip only: sprocket holes and the ragged film edges are flat
        // and bright too, and would otherwise read as gutters running the whole length.
        int lo = (int)(c0 + 0.25 * (c1 - c0));
        int hi = (int)(c0 + 0.75 * (c1 - c0));

        // Per-row flatness and level across that band, smoothed along the strip so a single
        // grainy row cannot fragment one gutter into several short runs.
        var (sd, mean, gradient) = RowStats(luma, length, across, lo, hi, options != null);
        // Odd width so the box is symmetric about the row it replaces. An even width would
        // bias every smoothed value half a sample along the strip, which walks the detected
        // boundaries and, near a marginal gutter, changes how many frames come out.
        int window = Math.Max(3, length / 200) | 1;
        Smooth(sd, window);
        Smooth(mean, window);

        bool[] gutter = GutterMask(sd, mean, out bool[] blank);
        if (gutter is null) return [];
        if (options != null && c0 == 0 && c1 == across)
        {
            // Tiny fluctuations on a textured flush crop also have a bottom percentile.
            // Require an actual loss of detail before using those rows as dividers.
            double quiet = 0.75 * NumpyStats.Percentile(sd, 90);
            for (int r = 0; r < length; r++) gutter[r] &= blank[r] || sd[r] <= quiet;
        }

        var (f0, f1) = FilmExtent(sd, length);
        var spans = FrameSpans(gutter, blank, length, minFrameFraction, f0, f1);
        if (options == null) return spans;

        bool fallback = StripSplitDp.NeedsSearch(spans, length, c1 - c0, expected, options.Format);
        if (fallback || (options.TrimBlankEnds && spans.Count > 1))
        {
            Smooth(gradient, window);
            var (activity, gapLike) = StripSplitDp.Profile(sd, gradient, gutter);
            if (fallback)
            {
                var recovered = StripSplitDp.Search(activity, expected, minFrameFraction);
                if (recovered.Count >= 2)
                {
                    spans = recovered;
                    usedDp = true;
                }
            }
            if (options.TrimBlankEnds && spans.Count > 1)
                StripSplitEdges.TrimBlankEndFrames(spans, activity, gapLike);
        }
        return spans;
    }

    /// <summary>Mean luma, transposed if needed so index [row * across + col] walks along
    /// the strip in <c>row</c> and across it in <c>col</c>.</summary>
    private static float[] Luma(ImageBuffer image, bool vertical, int length, int across)
    {
        var luma = new float[length * across];
        float[] d = image.Data;
        int w = image.Width;
        Parallel.For(0, length, r =>
        {
            for (int c = 0; c < across; c++)
            {
                // vertical: (row, col) = (r, c); horizontal: the image is walked transposed.
                int px = vertical ? (r * w + c) : (c * w + r);
                int b = px * 3;
                float value = (d[b] + d[b + 1] + d[b + 2]) / 3.0f;
                luma[r * across + c] = float.IsFinite(value) ? value : 0;
            }
        });
        return luma;
    }

    /// <summary>
    /// The column bands spanned by film, discarding the black surround — one band per strip.
    ///
    /// The cut is placed low — a fraction of the way from the dark end to the median — and
    /// NOT midway between min and max. A sprocket hole is bare light source and far brighter
    /// than the film (0.75 against ≈0.36 on one sample); a min/max midpoint therefore lands
    /// above the film itself and selects only the sprockets, 30 columns out of 486.
    ///
    /// EVERY sufficiently wide run above the cut is returned, not just the widest one. Flatbed
    /// scans routinely lay several strips side by side in the holder — a 6×12 sheet is two
    /// columns of six — and taking the widest run alone silently discarded every frame outside
    /// the first column: on a two-column sample it reported 6 frames where there were 12.
    ///
    /// Runs narrower than a fraction of the widest are rejected rather than kept as more
    /// strips. Strips on one scan are cut from the same film and so are the same width to
    /// within the holder's tolerance; anything much narrower is a sliver of leader, a strip of
    /// carrier caught by the light, or a bright edge artefact, and admitting it would put a
    /// spurious column of "frames" into the split dialog.
    /// </summary>
    private static IReadOnlyList<(int Lo, int Hi)> StripBands(float[] luma, int length, int across,
        bool allowFullBleed = false)
    {
        var col = new float[across];
        for (int c = 0; c < across; c++)
        {
            double acc = 0;
            for (int r = 0; r < length; r++) acc += luma[r * across + c];
            col[c] = (float)(acc / length);
        }

        double dark = NumpyStats.Percentile(col, 5.0);
        double mid = NumpyStats.Median(col);
        // Without scanner borders the cut can fragment a flush crop on tiny changes
        // of column brightness. Retain its whole width, but never bridge a black divider.
        if (allowFullBleed && mid > 0 && col.Min() > SurroundOfFilm * mid)
            return [(0, across)];
        double cut = dark + 0.45 * (mid - dark);

        var runs = new List<(int Lo, int Hi)>();
        int curLo = -1;
        for (int c = 0; c < across; c++)
        {
            bool lit = col[c] > cut;
            if (lit && curLo < 0) curLo = c;
            else if (!lit && curLo >= 0) { runs.Add((curLo, c)); curLo = -1; }
        }
        if (curLo >= 0) runs.Add((curLo, across));
        if (runs.Count == 0) return runs;

        int widest = runs.Max(r => r.Hi - r.Lo);
        var wide = runs.Where(r => r.Hi - r.Lo >= SiblingStripWidth * widest).ToList();
        if (wide.Count <= 1) return wide;

        // Extra bands are admitted only when what separates them is genuine SURROUND, judged
        // against the FILM'S OWN LEVEL rather than against the cut.
        //
        // The cut is not usable for this. It sits close to the film by construction — a fraction
        // of the way from the dark end to the median — so an already-cropped single frame, which
        // has no base, no surround and nothing but picture, still produces several runs wherever
        // a broad dark passage in the photograph crosses it, and those gaps dip just under the
        // cut like a real one. Measured on two samples the cut cannot tell them apart (gap 0.365
        // vs cut 0.389 for the picture; 0.049 vs 0.183 for real black) but the ratio to the film
        // level is not close: 0.86 for the picture against 0.03 for the surround. The surround is
        // the scanner lid, essentially unlit, while a photograph's darkest column still carries
        // most of the base density through it.
        var inside = new List<double>();
        foreach (var (lo, hi) in wide)
            for (int c = lo; c < hi; c++) inside.Add(col[c]);
        double film = NumpyStats.Median(inside.Select(v => (float)v).ToArray());
        double surround = SurroundOfFilm * film;
        // If both outer borders show the scanner bed, a divider should approach its
        // measured black level. A shadow can be much darker than the average film.
        if (allowFullBleed && col[0] <= surround && col[^1] <= surround)
            surround = Math.Min(surround, Math.Max(0.15 * film, 2 * Math.Max(col[0], col[^1])));

        var kept = new List<(int Lo, int Hi)> { wide[0] };
        for (int i = 1; i < wide.Count; i++)
        {
            double deepest = double.MaxValue;
            for (int c = kept[^1].Hi; c < wide[i].Lo; c++) deepest = Math.Min(deepest, col[c]);
            // Not surround: the two runs are one piece of film with a dark band across it, so
            // rejoin them rather than dropping the second and losing that part of the strip.
            if (deepest > surround) kept[^1] = (kept[^1].Lo, wide[i].Hi);
            else kept.Add(wide[i]);
        }
        return kept;
    }

    /// <summary>How narrow a second strip may be, relative to the widest, and still count as
    /// film rather than as an artefact of the surround.</summary>
    private const double SiblingStripWidth = 0.6;

    /// <summary>How dark, as a fraction of the film's own column level, the gap between two
    /// candidate strips must go before it counts as surround rather than as picture content.
    /// Measured 0.03 for real surround and 0.86 for a dark passage in a photograph.</summary>
    private const double SurroundOfFilm = 0.35;

    /// <summary>Per-row standard deviation and mean over the band [lo, hi).</summary>
    private static (double[] Sd, double[] Mean, double[] Gradient) RowStats(float[] luma,
        int length, int across, int lo, int hi, bool measureGradient)
    {
        var sd = new double[length];
        var mean = new double[length];
        double[] gradient = measureGradient ? new double[length] : [];
        int n = hi - lo;
        Parallel.For(0, length, r =>
        {
            int b = r * across;
            double sum = 0, sumSq = 0;
            for (int c = lo; c < hi; c++)
            {
                double v = luma[b + c];
                sum += v;
                sumSq += v * v;
            }
            double m = sum / n;
            mean[r] = m;
            sd[r] = Math.Sqrt(Math.Max(sumSq / n - m * m, 0.0));
            if (measureGradient)
            {
                double energy = 0;
                for (int c = lo + 1; c < hi; c++)
                {
                    double delta = (double)luma[b + c] - luma[b + c - 1];
                    energy += delta * delta;
                }
                gradient[r] = Math.Sqrt(energy / (n - 1));
            }
        });
        return (sd, mean, gradient);
    }

    /// <summary>Centred box mean of width <paramref name="window"/>, in place, edge-clamped.</summary>
    private static void Smooth(double[] v, int window)
    {
        var src = (double[])v.Clone();
        int half = window / 2;
        for (int i = 0; i < v.Length; i++)
        {
            double acc = 0;
            int count = 0;
            for (int t = -half; t <= half; t++)
            {
                int j = i + t;
                if (j < 0 || j >= src.Length) continue;
                acc += src[j];
                count++;
            }
            v[i] = acc / count;
        }
    }

    /// <summary>Rows that are gutter (or blank leader), by the flat-and-bright rule.</summary>
    private static bool[] GutterMask(double[] sd, double[] mean, out bool[] blank)
    {
        int n = sd.Length;

        // Blank scanner output — clipped white with no grain whatsoever — is not film and
        // must not set the scale for anything. Real film base always carries grain, so an
        // exactly-zero deviation identifies the blank region without touching real frames.
        // Left in, such a block lifts the brightness bar above the genuine gutters and every
        // one of them is missed.
        blank = new bool[n];
        var live = new List<double>(n);
        for (int i = 0; i < n; i++)
        {
            blank[i] = mean[i] > 0.99 && sd[i] < 1e-4;
            if (!blank[i]) live.Add(mean[i]);
        }
        if (live.Count == 0) return null!;

        double p5 = NumpyStats.Percentile(sd, 5.0);
        double p95 = NumpyStats.Percentile(sd, 95.0);
        double flatCut = p5 + 0.30 * (p95 - p5);

        // Two independent readings of the base level, combined by taking the lower. p98 of
        // live rows is the simple one, but where the picture fills most of the strip it lands
        // in bright picture content and sets the bar too high, merging two frames into one.
        // The level of the flattest live rows targets the base directly, but alone it sits
        // too low elsewhere and splits frames. The lower of the two is the safer bar.
        double[] liveArr = live.ToArray();
        double med = NumpyStats.Median(liveArr);
        double top = NumpyStats.Percentile(liveArr, 98.0);

        double sdQuiet = NumpyStats.Percentile(sd, 20.0);
        var calm = new List<double>();
        for (int i = 0; i < n; i++)
            if (!blank[i] && sd[i] <= sdQuiet) calm.Add(mean[i]);
        if (calm.Count > 0)
            top = Math.Min(top, NumpyStats.Percentile(calm.ToArray(), 90.0));

        double brightBar = (med + Math.Max(top, med)) / 2.0;

        var mask = new bool[n];
        for (int i = 0; i < n; i++)
            mask[i] = blank[i] || (sd[i] < flatCut && mean[i] > brightBar);
        return mask;
    }

    /// <summary>
    /// How far the FILM runs along the strip: the dark surround before it and the blank scanner
    /// output after it are not part of any photograph.
    ///
    /// This is <see cref="StripBounds"/> turned ninety degrees, and it exists because without it
    /// the outermost frames are declared to run to the file edge whatever is there. Measured over
    /// the sample scans that was the detector's one systematic error — interior dividers land on
    /// real film base almost every time, while the two ends were pinned to row 0 and row length-1:
    /// eight of fifteen scans began the first frame in the black surround and four ended the last
    /// one in blank white, on one file leaving 25% of the strip outside the box.
    ///
    /// Judged on VARIANCE alone, deliberately. Both non-film regions are machine-flat — the
    /// surround at level ≈0.05 and the blank at 1.00 both measure σ≈0.0000 — while real film never
    /// is: even bare base carries grain at σ≈0.002, an order of magnitude up. A brightness rule
    /// cannot express that (the two regions sit at opposite ends of the scale, with the film
    /// between them), and a brightness PERCENTILE is worse still: picture rows dominate the
    /// distribution, so the cut lands mid-picture and truncates the film. That was tried first and
    /// collapsed 3.tif from six frames to two.
    /// </summary>
    private static (int Lo, int Hi) FilmExtent(double[] sd, int length)
    {
        // Absolute, not a percentile: this separates "a machine wrote this" from "light passed
        // through film", and that boundary does not move with the content of the scan.
        const double dead = 5e-4;

        int bestLo = 0, bestHi = 0, curLo = -1;
        for (int i = 0; i <= length; i++)
        {
            bool isFilm = i < length && sd[i] > dead;
            if (isFilm) { if (curLo < 0) curLo = i; }
            else if (curLo >= 0)
            {
                if (i - curLo > bestHi - bestLo) { bestLo = curLo; bestHi = i; }
                curLo = -1;
            }
        }

        // Widest run, not the first: a speck in the surround or a sliver of leader must not claim
        // the strip. Nothing separable (a scan trimmed flush to the film, which is common) leaves
        // the whole image, which is the old behaviour and correct for that case.
        return bestHi - bestLo < length / 20 ? (0, length) : (bestLo, bestHi);
    }

    /// <summary>Frames are what lies between gutters, after pitch-based repair.</summary>
    /// <param name="filmLo">First row of film — where the first frame starts, rather than row 0.</param>
    /// <param name="filmHi">One past the last row of film — where the last frame ends.</param>
    private static List<(int Lo, int Hi)> FrameSpans(bool[] gutter, bool[] blank, int length,
                                                     double minFrameFraction, int filmLo, int filmHi)
    {
        int minGutter = Math.Max(3, length / 250);
        var cuts = new List<int> { filmLo };
        int runLo = -1;
        // Confined to the film: a flat, bright run out in the blank tail is not a boundary between
        // two photographs, and treating it as one is what produced a final "frame" of pure white.
        for (int i = filmLo; i < filmHi; i++)
        {
            if (gutter[i]) { if (runLo < 0) runLo = i; }
            else if (runLo >= 0)
            {
                if (i - runLo >= minGutter) cuts.Add((runLo + i) / 2);
                runLo = -1;
            }
        }
        if (runLo >= 0 && filmHi - runLo >= minGutter) cuts.Add((runLo + filmHi) / 2);
        cuts.Add(filmHi);

        int minLen = (int)(minFrameFraction * length);
        var spans = new List<(int Lo, int Hi)>();
        for (int i = 0; i < cuts.Count - 1; i++)
        {
            int s = cuts[i], e = cuts[i + 1];
            if (e - s < minLen) continue;
            // A span that is mostly blank holds no photograph — it is the unexposed tail
            // past the last frame. Without this it is reported as one more frame.
            int blankCount = 0;
            for (int r = s; r < e; r++) if (blank[r]) blankCount++;
            if (blankCount * 2 >= e - s) continue;
            spans.Add((s, e));
        }
        return MergeToPitch(spans);
    }

    /// <summary>
    /// Glue fragments back together so every span is about one frame pitch long.
    ///
    /// Frames on a strip are evenly pitched, so the true frame length is the median span
    /// length — fragments cannot outvote it as long as most frames survive intact. Anything
    /// much shorter is a piece of a frame split by a false gutter (a blown highlight band
    /// inside the picture), so it is absorbed into its neighbour.
    /// </summary>
    private static List<(int Lo, int Hi)> MergeToPitch(List<(int Lo, int Hi)> spans)
    {
        if (spans.Count < 3) return spans;

        var lengths = spans.Select(s => s.Hi - s.Lo).OrderBy(v => v).ToArray();
        int pitch = lengths[lengths.Length / 2];
        if (pitch <= 0) return spans;

        var merged = new List<(int Lo, int Hi)>();
        foreach (var (s, e) in spans)
        {
            if (merged.Count > 0 && merged[^1].Hi - merged[^1].Lo < 0.6 * pitch)
                merged[^1] = (merged[^1].Lo, e);
            else
                merged.Add((s, e));
        }
        // A trailing fragment has no successor to absorb it; fold it backwards.
        if (merged.Count > 1 && merged[^1].Hi - merged[^1].Lo < 0.6 * pitch)
        {
            merged[^2] = (merged[^2].Lo, merged[^1].Hi);
            merged.RemoveAt(merged.Count - 1);
        }

        // A second pass against the merged pitch. The first measures pitch on fragmented
        // spans, so where one frame was cut into three the median is itself a fragment and
        // the pieces survive. Re-measuring after the merge gives the true frame length.
        if (merged.Count >= 2)
        {
            var merged2 = merged.Select(s => s.Hi - s.Lo).OrderBy(v => v).ToArray();
            int pitch2 = merged2[merged2.Length / 2];
            var outSpans = new List<(int Lo, int Hi)>();
            foreach (var (s, e) in merged)
            {
                if (outSpans.Count > 0 && e - s < 0.65 * pitch2)
                    outSpans[^1] = (outSpans[^1].Lo, e);
                else
                    outSpans.Add((s, e));
            }
            if (outSpans.Count > 1 && outSpans[^1].Hi - outSpans[^1].Lo < 0.65 * pitch2)
            {
                outSpans[^2] = (outSpans[^2].Lo, outSpans[^1].Hi);
                outSpans.RemoveAt(outSpans.Count - 1);
            }
            merged = outSpans;
        }
        return merged;
    }

    /// <summary>Map spans back to normalised rects in the SOURCE image's axes.</summary>
    private static IReadOnlyList<Rect> ToRects(List<(int Lo, int Hi)> spans, bool vertical,
                                               int c0, int c1, int length, int across)
    {
        var rects = new List<Rect>(spans.Count);
        foreach (var (s, e) in spans)
        {
            double alongPos = (double)s / length, alongSize = (double)(e - s) / length;
            double crossPos = (double)c0 / across, crossSize = (double)(c1 - c0) / across;
            rects.Add(vertical
                ? new Rect(crossPos, alongPos, crossSize, alongSize)
                : new Rect(alongPos, crossPos, alongSize, crossSize));
        }
        return rects;
    }
}
