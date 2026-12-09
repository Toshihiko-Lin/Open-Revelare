namespace OpenRevelare.Core;

/// <summary>
/// LCC (Lens Cast Correction) flat-field correction — port of negative/lcc.py.
///
/// Unlike the manual radial vignette (which *models* the copy-lens darkening with
/// a formula), LCC uses a real *measurement*: the user shoots one flat, featureless
/// light frame that records this specific lens+stand's per-pixel brightness AND
/// colour non-uniformity. Correction is a per-channel divide by the mean-normalised
/// flat field, so both corner darkening and any corner colour cast are flattened.
/// A perfectly even flat field is an exact pass-through.
///
/// The flat field MUST be decoded on the same UniWB baseline as the content frames
/// (RAW → <see cref="RawDecode"/> UniWB; TIFF → <see cref="TiffIO"/>). Correction
/// runs in the linear domain, before inversion, upstream of the manual vignette.
/// </summary>
public static class Lcc
{
    // Guard so a near-black pixel in the flat field cannot explode the divide
    // (corrected = raw / ff → ∞ as ff → 0). A real flat field is nowhere near zero;
    // this only defends against dead pixels / decode glitches. Mirrors lcc.py._MIN_FF.
    private const float MinFf = 1e-3f;

    // scipy.ndimage.gaussian_filter default truncation: kernel radius = int(4·σ+0.5).
    private const double Truncate = 4.0;

    /// <summary>
    /// Long-edge cap the flat field is decoded and stored at.
    ///
    /// The field is a SMOOTH signal by construction: <see cref="LoadFlatField"/> deliberately
    /// low-passes it at σ = 0.5% of the short edge to stop the per-pixel divide amplifying grain,
    /// so nothing above ~1/60 cycles/px survives anyway. Keeping 60 MP of it stores a fraction of
    /// a percent of real information and costs the load its entire runtime: at full resolution
    /// σ ≈ 32 px → a 255-tap kernel over 60 M pixels × 3 channels × 2 passes ≈ 9·10^10 multiply-
    /// adds, i.e. minutes. Decoding to 2048 px first cuts that by ~100× (σ and the kernel shrink
    /// with the image, so the work falls with the SQUARE of the scale, times the tap count) while
    /// the blurred result is unchanged to well inside float noise — the downsample is low-passing
    /// a signal already band-limited far below the reduced Nyquist.
    ///
    /// Used on EVERY path including export: <see cref="Apply"/> bilinearly upsamples back to the
    /// frame, which is exactly what a mismatched-resolution flat field has always done here.
    /// </summary>
    public const int MaxEdge = 2048;

    /// <summary>
    /// Decode a flat-field reference file to a mean-normalised (H, W, 3) field.
    ///
    /// RAW inputs decode on the UniWB baseline (matching decode_raw(no_wb=True));
    /// TIFF inputs load through <see cref="TiffIO.LoadTiff"/>. The field is lightly
    /// Gaussian-blurred (σ ≈ 0.5% of the short edge, min 1 px) to remove sensor/grain
    /// noise so the divide is smooth, then each channel is divided by its own mean →
    /// a mean-1 field encoding only the non-uniformity. Values floor at 1e-3.
    ///
    /// The result is capped at <see cref="MaxEdge"/> on the long edge — see there for why that
    /// is lossless in practice and what it buys. <see cref="Apply"/> upsamples back to whatever
    /// frame it is handed, so callers still just pass the returned field and nothing downstream
    /// needs to know what resolution it was stored at.
    /// </summary>
    /// <param name="tiffIsLinear">For TIFF inputs: true = already linear, false = sRGB-gamma
    /// (inverse-TRC on load). Ignored for RAW.</param>
    public static ImageBuffer LoadFlatField(string path, bool tiffIsLinear)
    {
        // Decode straight to <= MaxEdge. RAW never materialises the full-resolution float frame
        // (the box average is taken off LibRaw's 16-bit buffer); PPG rather than AHD because a
        // featureless diffuse field has no edges for an edge-adaptive demosaic to protect, and
        // this one is about to be blurred and downsampled regardless.
        ImageBuffer ff;
        if (RawDecode.IsRawExtension(path))
        {
            var (outs, _, _) = RawDecode.DecodeRawDownsampled(             // UniWB baseline
                path, RawDecode.FbddMode.Off, new[] { MaxEdge }, RawDecode.Demosaic.Preview);
            ff = outs[0];
        }
        else
        {
            ff = Resample.Box(RasterInput.LoadLinear(path, inputIsSrgb: !tiffIsLinear), MaxEdge);
        }

        return FromDecoded(ff);
    }

    /// <summary>
    /// Build the mean-normalised field from pixels already decoded through the caller's input
    /// contract. The GUI uses this for TIFF so the flat and the roll go through the same ICC/TRC
    /// admission instead of silently treating every flat TIFF as linear. The input may already be
    /// downsampled to <see cref="MaxEdge"/>; if it is larger, it is boxed here so non-GUI callers
    /// get the same storage bound.
    /// </summary>
    public static ImageBuffer FromDecoded(ImageBuffer decoded)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        // Never blur the caller's decode in place. The GUI may keep the same preview buffer in
        // its cache, and mutating it here makes a later render depend on whether an LCC field was
        // loaded first. Large inputs are boxed; already bounded inputs still need an inexpensive
        // data copy so FromDecoded has the same non-mutating contract at every size.
        ImageBuffer ff = Math.Max(decoded.Width, decoded.Height) > MaxEdge
            ? Resample.Box(decoded, MaxEdge)
            : new ImageBuffer(decoded.Width, decoded.Height, (float[])decoded.Data.Clone());

        int w = ff.Width, h = ff.Height;

        // Smooth away noise so the per-pixel divide doesn't amplify grain/read noise.
        // σ scales with the short side, so it covers the same FRACTION of the frame whatever
        // resolution the field is stored at: the box downsample above shrank the image and σ
        // shrinks with it, leaving the blur's physical extent — and so the corrected result —
        // unchanged, while the tap count falls with it. Floored at 1 px.
        double sigma = Math.Max(1.0, Math.Min(h, w) * 0.005);
        BlurEachChannel(ff.Data, w, h, sigma);

        // Normalise each channel to mean 1 → removes overall exposure, keeps shape.
        double sum0 = 0, sum1 = 0, sum2 = 0;
        float[] d = ff.Data;
        for (int i = 0; i < d.Length; i += 3) { sum0 += d[i]; sum1 += d[i + 1]; sum2 += d[i + 2]; }
        int n = w * h;
        float m0 = (float)(sum0 / n), m1 = (float)(sum1 / n), m2 = (float)(sum2 / n);
        if (!(m0 > MinFf)) m0 = 1.0f;
        if (!(m1 > MinFf)) m1 = 1.0f;
        if (!(m2 > MinFf)) m2 = 1.0f;

        // Divide by the per-channel mean, then floor to avoid divide-by-near-zero
        // when this field is later used as a divisor.
        for (int i = 0; i < d.Length; i += 3)
        {
            d[i]     = Math.Max(d[i]     / m0, MinFf);
            d[i + 1] = Math.Max(d[i + 1] / m1, MinFf);
            d[i + 2] = Math.Max(d[i + 2] / m2, MinFf);
        }
        return ff;
    }

    /// <summary>
    /// Divide a linear (H, W, 3) image in place by a mean-normalised flat field.
    /// The flat field is bilinearly resized to the image dimensions when they differ
    /// (content and flat may be shot/cropped at different resolutions, and the stored
    /// field is capped at <see cref="MaxEdge"/>, so this is the normal case rather than
    /// the exception). Resizes are memoised per (field, size) — a preview render would
    /// otherwise rebuild the same buffer on every frame. A perfectly even flat field
    /// (all ones) is an exact pass-through.
    /// </summary>
    public static void Apply(float[] data, int w, int h, ImageBuffer ffNorm)
        => Apply(data, w, h, ffNorm, FrameRegion.Whole(w, h));

    /// <param name="region">Where this buffer sits in the frame. The flat field describes the
    /// WHOLE frame's illumination, so a slice has to read its own window of it — stretching the
    /// entire field across the slice would divide the middle of a crop by the corner falloff.</param>
    public static void Apply(float[] data, int w, int h, ImageBuffer ffNorm, FrameRegion region)
    {
        int fw = (int)region.FrameWidth, fh = (int)region.FrameHeight;
        bool exactSize = ffNorm.Width == fw && ffNorm.Height == fh;

        // A full-resolution frame is intentionally outside the resize cache (one 60 MP float
        // field is ~720 MB), but RegionRender usually hands us only a 1-8 MP slice of it. Building
        // that uncached WHOLE-frame field for every slice was both wasted work and an easy OOM.
        // Sample the compact field directly at the slice's global coordinates instead. This is
        // the exact same align-corners bilinear interpolation as ResizeFlatField; it merely
        // fuses resize + divide and therefore allocates O(w+h), not O(frameW*frameH).
        if (!exactSize && Math.Max(fw, fh) > MaxCachedEdge)
        {
            ApplyResampled(data, w, h, ffNorm, region);
            return;
        }

        // Small interactive frames keep the memoised fast path. If dimensions already match,
        // no interpolation is needed regardless of size.
        float[] ff = exactSize ? ffNorm.Data : ResizeCached(ffNorm, fw, fh);

        if (region.IsWhole(w, h))
        {
            ParallelSweep.For(0, h, y =>
            {
                int b = y * w * 3;
                for (int x = 0; x < w * 3; x++)
                    data[b + x] /= ff[b + x];
            });
            return;
        }

        int ox = (int)region.OffsetX, oy = (int)region.OffsetY;
        ParallelSweep.For(0, h, y =>
        {
            int b = y * w * 3;
            int fb = ((oy + y) * fw + ox) * 3;
            for (int x = 0; x < w * 3; x++)
                data[b + x] /= ff[fb + x];
        });
    }

    /// <summary>
    /// Fused align-corners bilinear resize and divide for a region of a large frame. Keeping this
    /// mathematically identical to <see cref="ResizeFlatField"/> matters: switching between fit
    /// preview and high-resolution patch must not reveal an LCC seam.
    /// </summary>
    private static void ApplyResampled(float[] data, int w, int h, ImageBuffer ffNorm,
                                       FrameRegion region)
    {
        int fw = Math.Max(1, (int)region.FrameWidth);
        int fh = Math.Max(1, (int)region.FrameHeight);
        int ox = (int)region.OffsetX, oy = (int)region.OffsetY;
        int sw = ffNorm.Width, sh = ffNorm.Height;
        float[] src = ffNorm.Data;

        double sx = fw > 1 ? (double)(sw - 1) / (fw - 1) : 0.0;
        double sy = fh > 1 ? (double)(sh - 1) / (fh - 1) : 0.0;

        // Every row shares the same horizontal taps. Precomputing them turns each pixel into the
        // same four source reads and lerps ResizeFlatField performs, without repeated floor/clamp.
        var x0 = new int[w];
        var x1 = new int[w];
        var wx = new double[w];
        for (int x = 0; x < w; x++)
        {
            double fx = Math.Clamp(ox + x, 0, fw - 1) * sx;
            int ix = (int)Math.Floor(fx);
            x0[x] = Math.Clamp(ix, 0, sw - 1);
            x1[x] = Math.Clamp(ix + 1, 0, sw - 1);
            wx[x] = fx - ix;
        }

        ParallelSweep.For(0, h, y =>
        {
            double fy = Math.Clamp(oy + y, 0, fh - 1) * sy;
            int iy = (int)Math.Floor(fy);
            int y0 = Math.Clamp(iy, 0, sh - 1);
            int y1 = Math.Clamp(iy + 1, 0, sh - 1);
            double wy = fy - iy;
            int row0 = y0 * sw * 3, row1 = y1 * sw * 3;
            int dst = y * w * 3;
            for (int x = 0; x < w; x++)
            {
                int i00 = row0 + x0[x] * 3, i10 = row0 + x1[x] * 3;
                int i01 = row1 + x0[x] * 3, i11 = row1 + x1[x] * 3;
                double tx = wx[x];
                for (int c = 0; c < 3; c++)
                {
                    double top = src[i00 + c] * (1.0 - tx) + src[i10 + c] * tx;
                    double bot = src[i01 + c] * (1.0 - tx) + src[i11 + c] * tx;
                    float divisor = Math.Max((float)(top * (1.0 - wy) + bot * wy), MinFf);
                    data[dst + x * 3 + c] /= divisor;
                }
            }
        });
    }

    // ── Resize memoisation ───────────────────────────────────────────────────────
    //
    // The stored field is capped at MaxEdge, so it is now SMALLER than essentially every frame it
    // is applied to and the resize path runs on every single call. A preview render at 1600 px
    // would otherwise rebuild a 7.7 M-float buffer per frame — per slider tick, during a drag.
    //
    // Keyed on the field instance AND the target size: a roll can hold one field but render at
    // several sizes (1600 px preview, 320 px tile), and a project reload swaps the instance.
    // ConditionalWeakTable ties each cache to its field's lifetime, so dropping the field (LCC
    // unloaded, project closed) releases the resizes with it — no eviction policy needed and no
    // leak across rolls.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageBuffer,
        Dictionary<(int, int), float[]>> ResizeCache = new();

    // Only PREVIEW-scale resizes are worth keeping. The region renderer asks for the field at the
    // WHOLE FRAME's size even when correcting one small slice, so caching without a bound would
    // pin ~700 MB for a 60 MP export — and an export asks once per frame, so there is nothing to
    // amortise there anyway. Above this, build transiently and let it be collected, exactly as
    // the pre-cache code did. 4096 keeps every interactive size (1600 preview, 320 tile, and
    // headroom) while excluding full-resolution frames.
    private const int MaxCachedEdge = 4096;

    private static float[] ResizeCached(ImageBuffer ffNorm, int W, int H)
    {
        if (Math.Max(W, H) > MaxCachedEdge) return ResizeFlatField(ffNorm, W, H);

        Dictionary<(int, int), float[]> bySize = ResizeCache.GetOrCreateValue(ffNorm);
        lock (bySize)
        {
            if (bySize.TryGetValue((W, H), out float[]? hit)) return hit;
        }
        // Built OUTSIDE the lock: exports run frames in parallel, and two sizes must not
        // serialise on each other. A duplicate build under a race is wasted work, never a wrong
        // result — the resize is pure — so the insert simply keeps whichever arrived first.
        float[] built = ResizeFlatField(ffNorm, W, H);
        lock (bySize)
        {
            if (bySize.TryGetValue((W, H), out float[]? raced)) return raced;
            bySize[(W, H)] = built;
            return built;
        }
    }

    // ── scipy-compatible separable Gaussian (mode='reflect', truncate=4.0) ────────
    private static void BlurEachChannel(float[] data, int w, int h, double sigma)
    {
        double[] kernel = GaussianKernel1D(sigma);
        int r = kernel.Length / 2;
        var plane = new float[w * h];
        var tmp = new float[w * h];
        for (int c = 0; c < 3; c++)
        {
            for (int i = 0; i < plane.Length; i++) plane[i] = data[i * 3 + c];
            // Horizontal pass → tmp, then vertical pass → plane.
            //
            // Each pass splits into edge | interior | edge. Only the edges can read outside the
            // image, so only they pay Reflect() (a modulo plus branches, per tap); the interior —
            // all but 2r of each row/column — indexes straight into the buffer. Same arithmetic,
            // same order, same results; it just stops multiplying the tap count by a modulo.
            ParallelSweep.For(0, h, y =>
            {
                int row = y * w;
                int lo = Math.Min(r, w), hi = Math.Max(lo, w - r);
                for (int x = 0; x < lo; x++)
                {
                    double acc = 0;
                    for (int t = -r; t <= r; t++)
                        acc += plane[row + Reflect(x + t, w)] * kernel[t + r];
                    tmp[row + x] = (float)acc;
                }
                for (int x = lo; x < hi; x++)
                {
                    double acc = 0;
                    int b = row + x - r;
                    for (int t = 0; t < kernel.Length; t++)
                        acc += plane[b + t] * kernel[t];
                    tmp[row + x] = (float)acc;
                }
                for (int x = hi; x < w; x++)
                {
                    double acc = 0;
                    for (int t = -r; t <= r; t++)
                        acc += plane[row + Reflect(x + t, w)] * kernel[t + r];
                    tmp[row + x] = (float)acc;
                }
            });
            ParallelSweep.For(0, w, x =>
            {
                int lo = Math.Min(r, h), hi = Math.Max(lo, h - r);
                for (int y = 0; y < lo; y++)
                {
                    double acc = 0;
                    for (int t = -r; t <= r; t++)
                        acc += tmp[Reflect(y + t, h) * w + x] * kernel[t + r];
                    plane[y * w + x] = (float)acc;
                }
                for (int y = lo; y < hi; y++)
                {
                    double acc = 0;
                    int b = (y - r) * w + x;
                    for (int t = 0; t < kernel.Length; t++)
                        acc += tmp[b + t * w] * kernel[t];
                    plane[y * w + x] = (float)acc;
                }
                for (int y = hi; y < h; y++)
                {
                    double acc = 0;
                    for (int t = -r; t <= r; t++)
                        acc += tmp[Reflect(y + t, h) * w + x] * kernel[t + r];
                    plane[y * w + x] = (float)acc;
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

    // scipy.ndimage.zoom order=1, grid_mode=False: endpoints align exactly, so the
    // effective input coordinate for output o is o·(in-1)/(out-1) — align-corners
    // bilinear. Coordinates stay in-bounds; clamp guards float overshoot only.
    private static float[] ResizeFlatField(ImageBuffer ffNorm, int W, int H)
    {
        int w = ffNorm.Width, h = ffNorm.Height;
        float[] src = ffNorm.Data;
        var outp = new float[W * H * 3];
        double sy = h > 1 ? (double)(h - 1) / (H - 1) : 0.0;
        double sx = w > 1 ? (double)(w - 1) / (W - 1) : 0.0;

        ParallelSweep.For(0, H, oy =>
        {
            double fy = oy * sy;
            int y0 = (int)Math.Floor(fy);
            double wy = fy - y0;
            int y0c = Math.Clamp(y0, 0, h - 1), y1c = Math.Clamp(y0 + 1, 0, h - 1);
            for (int ox = 0; ox < W; ox++)
            {
                double fx = ox * sx;
                int x0 = (int)Math.Floor(fx);
                double wx = fx - x0;
                int x0c = Math.Clamp(x0, 0, w - 1), x1c = Math.Clamp(x0 + 1, 0, w - 1);
                int i00 = (y0c * w + x0c) * 3, i10 = (y0c * w + x1c) * 3;
                int i01 = (y1c * w + x0c) * 3, i11 = (y1c * w + x1c) * 3;
                int od = (oy * W + ox) * 3;
                for (int c = 0; c < 3; c++)
                {
                    double top = src[i00 + c] * (1 - wx) + src[i10 + c] * wx;
                    double bot = src[i01 + c] * (1 - wx) + src[i11 + c] * wx;
                    outp[od + c] = Math.Max((float)(top * (1 - wy) + bot * wy), MinFf);
                }
            }
        });
        return outp;
    }
}
