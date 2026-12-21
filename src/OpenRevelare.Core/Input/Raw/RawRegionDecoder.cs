using OpenRevelare.Core.NativeRaw;
using System.Drawing;
using static OpenRevelare.Core.RawDecode;
using Decoded = OpenRevelare.Core.RawLibRawSession.Decoded;
using RawSession = OpenRevelare.Core.RawLibRawSession.RawSession;

namespace OpenRevelare.Core;

internal static class RawRegionDecoder
{
    /// <summary>
    /// Demosaic needs neighbours, and a cropped decode has none at its edges. Measured on a
    /// 60 MP ARW against the same region cut out of a full decode: with this border discarded
    /// the interior is BIT-IDENTICAL (0 differing samples out of 2.5 M), while the border itself
    /// reaches 1119 levels of difference. LibRaw handles the CFA phase for odd offsets by
    /// itself, so no alignment is required — only the margin.
    /// </summary>
    private const int RegionDemosaicMargin = 48;

    // NOTE: there is deliberately no public half-size FULL-FRAME decode entry point
    // (raw_decode.py::decode_raw_fast has no live C# counterpart). Half-size is reached only
    // through <see cref="Demosaic.Preview"/> — every preview decode takes it, so whether the
    // warm-up or a frame switch got there first cannot change which pixels a Stage-1
    // measurement is taken on — and inside RoiMeanProbe, whose result feeds nothing but an
    // argmax.

    internal static ImageBuffer DecodeLibRaw(string path, FbddMode fbdd, bool halfSize)
    {
        using Decoded decoded = RawLibRawSession.Process(path, fbdd, halfSize);
        using var conversionTrace = Diagnostics.StartActivity("raw.rgb-float");
        ProcessedImage img = decoded.Image;
        int w = img.Width, h = img.Height;

        float[] data = RawLibRawSession.ConvertRawPixels(img);

        return new ImageBuffer(w, h, data)
        {
            SourceQuantisationStep = decoded.SourceQuantisationStep,
            RawWhiteLevel = decoded.WhiteLevel,
        };
    }

    /// <summary>Produce the normal half-size preview and full AHD image from one unpack.
    /// The context is private to this operation and is released before full float conversion.</summary>
    internal static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawWithPreview(
        string path, RawBackend backend, FbddMode fbdd, int maxEdge,
        Action<ImageBuffer, int, int>? previewReady = null)
        => DecodeRawWithPreview(path, backend, fbdd, maxEdge, out _, previewReady);

    internal static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawWithPreview(
        string path, RawBackend backend, FbddMode fbdd, int maxEdge, out bool dngFellBack,
        Action<ImageBuffer, int, int>? previewReady = null)
    {
        if (maxEdge <= 0) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        var result = RawDngBackend.WithBackend(path, backend, p => DecodeLibRawWithPreview(p, fbdd, maxEdge,
            backend == RawBackend.Dng ? null : previewReady), out dngFellBack);
        // An explicit Adobe conversion may fall back to LibRaw. Publish only the chosen
        // backend's pixels, after that decision is final.
        if (backend == RawBackend.Dng) previewReady?.Invoke(result.Preview, result.SourceWidth, result.SourceHeight);
        return result;
    }

    private static (ImageBuffer Full, ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeLibRawWithPreview(
        string path, FbddMode fbdd, int maxEdge, Action<ImageBuffer, int, int>? previewReady)
    {
        ImageBuffer? preview = null;
        ProcessedImage fullNative;
        double fullStep;
        int fullWhite;
        try
        {
            using (RawSession session = RawLibRawSession.OpenAndProcess(path, fbdd, halfSize: true))
            {
                if (session.HalfSize)
                {
                    using ProcessedImage half = session.Context.MakeDcrawMemoryImage();
                    preview = BoxFromRaw(half, half.Width, half.Height, half.Channels,
                        Resample.BoxFactor(half.Width, half.Height, maxEdge), session.SourceQuantisationStep);
                    preview.RawWhiteLevel = session.Context.ColorMaximum;
                    previewReady?.Invoke(preview, session.Frame.Width, session.Frame.Height);
                    // raw2image_start restores the unpacked sensor geometry for the full pass.
                    using (Diagnostics.StartActivity("raw.process.full"))
                        session.Context.Process((int)fbdd, halfSize: false, session.SourceCrop);
                }
                fullStep = session.RawQuantisationStep;
                fullWhite = session.Context.ColorMaximum;
                if (session.Context.Levels is { White: > 0 } levels) fullStep = Math.Max(fullStep, 1d / levels.White);
                using (Diagnostics.StartActivity("raw.output-copy")) fullNative = session.Context.MakeDcrawMemoryImage();
            }
        }
        catch (LibRawException) when (preview is not null)
        {
            // Some decoder types may decline a second process. The preview is still valid;
            // preserve the normal full-quality route rather than losing board analysis.
            var independent = DecodeLibRaw(path, fbdd, halfSize: false);
            return (independent, preview, independent.Width, independent.Height);
        }
        using (fullNative)
        {
            if (preview is null)
            {
                preview = BoxFromRaw(fullNative, fullNative.Width, fullNative.Height, fullNative.Channels,
                    Resample.BoxFactor(fullNative.Width, fullNative.Height, maxEdge), fullStep);
                preview.RawWhiteLevel = fullWhite;
                previewReady?.Invoke(preview, fullNative.Width, fullNative.Height);
            }
            using var conversion = Diagnostics.StartActivity("raw.rgb-float");
            var full = new ImageBuffer(fullNative.Width, fullNative.Height, RawLibRawSession.ConvertRawPixels(fullNative))
                { SourceQuantisationStep = fullStep, RawWhiteLevel = fullWhite };
            return (full, preview, full.Width, full.Height);
        }
    }

    /// <summary>
    /// Decode ONE RECTANGLE of a RAW at full resolution, without ever materialising the whole
    /// frame — the sharp-patch path.
    ///
    /// The rectangle is in the coordinates of the inset-cropped frame (what
    /// <see cref="RawDecode.DecodeRaw(string, RawBackend, FbddMode, out bool)"/> would return), and is
    /// grown by <see cref="RegionDemosaicMargin"/> before being handed to LibRaw so the pixels
    /// the caller asked for are all interior. Measured on a 60 MP ARW: 137 MB and 1.14 s for a
    /// 1200x800 patch, against 989 MB and 3.03 s for the whole frame.
    ///
    /// The unpack stage is whole-file and irreducible (~1.07 s of that 1.14 s) — only the
    /// demosaic and output shrink. So this is worth caching, not repeating per pan.
    /// </summary>
    /// <param name="frameWidth">Inset-cropped frame width, for clamping.</param>
    /// <param name="frameHeight">Inset-cropped frame height, for clamping.</param>
    /// <returns>The slice plus the frame-space origin it actually starts at — the request is
    /// clamped at the frame edges, so the caller must use what came back, not what it asked
    /// for. Null when the backend cannot do a region decode (see remarks).</returns>
    /// <remarks>
    /// Works on the DNG-Converter backend too, by cropping the CONVERTED linear DNG. That file's
    /// geometry is Adobe's rather than the sensor's — but so is the geometry of the preview and
    /// the export on that backend, because they all go through the same conversion and the same
    /// <see cref="RawLibRawSession.CameraInsetCrop"/> applied to the same file. The frame coordinates therefore
    /// line up as long as the caller's frame size came from the same backend, which it does (it
    /// comes from the decoded preview). Only worth doing because
    /// <see cref="RawDecodeHostOptions.LinearDngCache"/> keeps that conversion off the per-decode path.
    /// The slice uses full demosaicing even when the source preview used half-size processing.
    /// </remarks>
    internal static (ImageBuffer Slice, int X0, int Y0)? DecodeRawRegion(
        string path, RawBackend backend, FbddMode fbdd,
        int x, int y, int width, int height, int frameWidth, int frameHeight,
        Demosaic demosaic = Demosaic.Full, int whiteLevel = 0)
        => RawDngBackend.WithBackend(path, backend,
                       p => DecodeRegionLibRaw(p, fbdd, x, y, width, height, frameWidth, frameHeight, whiteLevel),
                       out _);

    /// <summary>Full-quality split cell, excluding the native demosaic guard band.</summary>
    internal static (ImageBuffer Pixels, SourceRegion Region) DecodeRawRegionExact(
        string path, RawBackend backend, FbddMode fbdd, (double X, double Y, double W, double H) rect,
        out bool dngFellBack)
        => RawDngBackend.WithBackend(path, backend, p =>
        {
            // A highlight outside the cell can change LibRaw's automatic white. Measure it
            // on the same inset-cropped, oriented frame as preview, on the chosen backend.
            SourceRegion region;
            int white;
            using (var session = RawLibRawSession.OpenAndProcess(p, fbdd, halfSize: true))
            {
                if (!session.HalfSize)
                {
                    // Linear RAW and unsupported half-size geometries are already full quality.
                    using var full = RawLibRawSession.CopyDecoded(session);
                    return CropNative(full);
                }
                region = SourceRegion.Resolve(rect, session.Frame.Width, session.Frame.Height);
                white = session.Context.ColorMaximum;
            }

            var r = region.Pixels;
            if (DecodeRegionLibRaw(p, fbdd, r.X, r.Y, r.Width, r.Height,
                region.FullWidth, region.FullHeight, white) is { } decoded)
            {
                var slice = decoded.Slice;
                var local = new SourceRegion(new Rectangle(r.X - decoded.X0, r.Y - decoded.Y0,
                    r.Width, r.Height), slice.Width, slice.Height);
                return (Geometry.ApplyCrop(slice, local.Bounds), region);
            }

            using var fallback = RawLibRawSession.Process(p, fbdd, halfSize: false);
            return CropNative(fallback);

            (ImageBuffer, SourceRegion) CropNative(Decoded full)
            {
                var img = full.Image;
                var window = SourceRegion.Resolve(rect, img.Width, img.Height);
                var pixels = BoxFromRaw(img, img.Width, img.Height, img.Channels, 1,
                    full.SourceQuantisationStep, window.Pixels);
                pixels.RawWhiteLevel = full.WhiteLevel;
                return (pixels, window);
            }
        }, out dngFellBack);

    private static (ImageBuffer Slice, int X0, int Y0)? DecodeRegionLibRaw(
        string path, FbddMode fbdd,
        int x, int y, int width, int height, int frameWidth, int frameHeight, int whiteLevel)
    {
        int left = Math.Max(0, x), top = Math.Max(0, y);
        long right = Math.Min(frameWidth, (long)x + width), bottom = Math.Min(frameHeight, (long)y + height);
        if (right <= left || bottom <= top) return null;
        var requested = Rectangle.FromLTRB(Math.Max(0, left - RegionDemosaicMargin),
            Math.Max(0, top - RegionDemosaicMargin),
            (int)Math.Min(frameWidth, right + RegionDemosaicMargin),
            (int)Math.Min(frameHeight, bottom + RegionDemosaicMargin));

        if (RawLibRawSession.TryProcessRegion(path, fbdd, requested, frameWidth, frameHeight, whiteLevel) is not { } decoded)
            return null;
        using (decoded)
        {
            using var conversionTrace = Diagnostics.StartActivity("raw.region-rgb-float");
            Rectangle actual = decoded.Region!.Value;
            var buf = new ImageBuffer(actual.Width, actual.Height, RawLibRawSession.ConvertRawPixels(decoded.Image))
            {
                SourceQuantisationStep = decoded.SourceQuantisationStep,
                RawWhiteLevel = decoded.WhiteLevel,
            };
            return (buf, actual.X, actual.Y);
        }
    }

    /// <summary>
    /// Decode a RAW straight to one or more BOX-DOWNSAMPLED buffers, never materialising the
    /// full-resolution float frame.
    ///
    /// Same UniWB baseline and same camera crop as <see cref="RawDecode.DecodeRaw(string, FbddMode)"/>, but
    /// the box average is accumulated off LibRaw's 16-bit buffer. The per-sample arithmetic and
    /// summation order match <see cref="Resample.Box"/> exactly (each sample scaled to float by
    /// 1/65535 first, then summed, then divided by factor²). Under <see cref="Demosaic.Full"/>
    /// the result is therefore bit-identical to a frame decoded whole and downsampled afterwards;
    /// under <see cref="Demosaic.Preview"/> the first 2× of the reduction is LibRaw's own quad
    /// binning and the box factor is chosen from the half-size buffer, so the total reduction
    /// rounds up to an even factor (an 80 MP frame lands at 1296 px instead of 1481 for a
    /// 1600 px request). Every preview takes the same route, so all Stage-1 measurements are
    /// still taken on the same pixels.
    ///
    /// Several edges in one call because the import needs two sizes of the same frame (the cached
    /// preview and a smaller chroma-measurement buffer). RGB16 output shares conversion and
    /// box accumulation in cache-sized tiles when all box grids permit parallel bands; other
    /// layouts and incompatible grids keep independent output-row-parallel boxing.
    /// </summary>
    /// <returns>One buffer per entry of <paramref name="maxEdges"/>, plus the FULL-RESOLUTION
    /// frame dimensions — what a full decode would produce, whatever size the buffer LibRaw
    /// handed back — so crop overlays and region requests keep working in frame pixels.</returns>
    internal static (ImageBuffer[] Previews, int SourceWidth, int SourceHeight) DecodeRawDownsampled(
        string path, FbddMode fbdd, IReadOnlyList<int> maxEdges, Demosaic demosaic = Demosaic.Full)
    {
        ArgumentNullException.ThrowIfNull(maxEdges);
        if (maxEdges.Count == 0) throw new ArgumentException("At least one preview edge is required.", nameof(maxEdges));
        if (maxEdges.Any(edge => edge <= 0)) throw new ArgumentOutOfRangeException(nameof(maxEdges), "Preview edges must be positive.");
        using Decoded decoded = RawLibRawSession.Process(path, fbdd, halfSize: false, demosaic);
        ProcessedImage img = decoded.Image;
        int w = img.Width, h = img.Height, ch = img.Channels;

        int[] factors = maxEdges.Select(edge => Resample.BoxFactor(w, h, edge)).ToArray();
        if (factors.Length > 1)
        {
            using var trace = Diagnostics.StartActivity("raw.preview-box-shared");
            ImageBuffer[]? shared = RawPreviewResampler.TryBoxMany(img.AsSpan<ushort>, w, h, ch,
                factors, decoded.SourceQuantisationStep);
            if (shared is not null)
            {
                foreach (var image in shared) image.RawWhiteLevel = decoded.WhiteLevel;
                return (shared, decoded.FrameWidth, decoded.FrameHeight);
            }
        }
        var outs = new ImageBuffer[maxEdges.Count];
        for (int e = 0; e < maxEdges.Count; e++)
        {
            outs[e] = BoxFromRaw(
                img, w, h, ch, factors[e],
                decoded.SourceQuantisationStep);
            outs[e].RawWhiteLevel = decoded.WhiteLevel;
        }
        return (outs, decoded.FrameWidth, decoded.FrameHeight);
    }

    /// <summary>Preview one file-space region, cropped before box averaging. Source dimensions
    /// describe the region at full resolution, even when LibRaw uses half-size demosaicing.</summary>
    internal static (ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawRegionDownsampled(
        string path, RawBackend backend, FbddMode fbdd,
        (double X, double Y, double W, double H) rect, int maxEdge)
        => RawDngBackend.WithBackend(path, backend, p => DecodeRawRegionPreview(p, fbdd, rect, maxEdge), out _);

    internal static (ImageBuffer Preview, int SourceWidth, int SourceHeight) DecodeRawRegionPreview(
        string path, FbddMode fbdd, (double X, double Y, double W, double H) rect, int maxEdge)
    {
        using Decoded decoded = RawLibRawSession.Process(path, fbdd, halfSize: false, Demosaic.Preview);
        return RegionPreview(decoded, rect, maxEdge);
    }

    /// <summary>Decode a shared RAW source once for several independent preview crops.</summary>
    internal static (ImageBuffer Preview, int SourceWidth, int SourceHeight)[] DecodeRawPreviewBatch(
        string path, RawBackend backend, FbddMode fbdd,
        (double X, double Y, double W, double H)?[] rects, int maxEdge)
    {
        ArgumentNullException.ThrowIfNull(rects);
        if (rects.Length == 0) throw new ArgumentException("At least one crop is required.", nameof(rects));
        if (maxEdge <= 0) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        // Snapshot requests before backend conversion or native decoding begins.
        var requests = rects.ToArray();
        return RawDngBackend.WithBackend(path, backend, p =>
        {
            using Decoded decoded = RawLibRawSession.Process(p, fbdd, halfSize: false, Demosaic.Preview);
            var results = new (ImageBuffer, int, int)[requests.Length];
            for (int i = 0; i < requests.Length; i++)
                results[i] = RegionPreview(decoded, requests[i] ?? (0, 0, 1, 1), maxEdge);
            return results;
        }, out _);
    }

    private static (ImageBuffer Preview, int SourceWidth, int SourceHeight) RegionPreview(
        Decoded decoded, (double X, double Y, double W, double H) rect, int maxEdge)
    {
        ProcessedImage img = decoded.Image;
        var region = SourceRegion.Resolve(rect, img.Width, img.Height).Pixels;
        var source = SourceRegion.Resolve(rect, decoded.FrameWidth, decoded.FrameHeight).Pixels;
        var preview = BoxFromRaw(img, img.Width, img.Height, img.Channels,
            Resample.BoxFactor(region.Width, region.Height, maxEdge), decoded.SourceQuantisationStep, region);
        preview.RawWhiteLevel = decoded.WhiteLevel;
        return (preview, source.Width, source.Height);
    }

    /// <summary>Box-average LibRaw's 16-bit output into a linear float buffer.</summary>
    private static ImageBuffer BoxFromRaw(
        ProcessedImage img, int w, int h, int ch, int factor,
        double sourceQuantisationStep, System.Drawing.Rectangle? region = null)
    {
        using var conversionTrace = Diagnostics.StartActivity("raw.preview-box");
        const float Inv = 1.0f / 65535.0f;
        int strideWidth = w;
        int x0 = region?.X ?? 0, y0 = region?.Y ?? 0;
        w = region?.Width ?? w;
        h = region?.Height ?? h;
        int ow = w / factor, oh = h / factor;
        var dst = new ImageBuffer(ow, oh)
        {
            SourceQuantisationStep = sourceQuantisationStep,
        };
        float[] d = dst.Data;
        float invN = 1.0f / (factor * factor);

        Parallel.For(0, oh, oy =>
        {
            // Re-acquired per row: a span cannot be hoisted into a lambda, and the view is a
            // pointer + length over LibRaw's unmanaged buffer, so this is free.
            ReadOnlySpan<ushort> s = img.AsSpan<ushort>();
            if (factor == 1 && ch == 3)
            {
                SampleConversion.ToFloat(s.Slice(checked(((y0 + oy) * strideWidth + x0) * 3), ow * 3),
                    d.AsSpan(checked(oy * ow * 3), ow * 3), Inv);
                return;
            }
            for (int ox = 0; ox < ow; ox++)
            {
                float r = 0f, g = 0f, b = 0f;
                for (int fy = 0; fy < factor; fy++)
                {
                    int sy = y0 + oy * factor + fy;
                    int rowBase = checked((sy * strideWidth + x0 + ox * factor) * ch);
                    for (int fx = 0; fx < factor; fx++)
                    {
                        int i = rowBase + fx * ch;
                        if (ch == 1) { float v = s[i] * Inv; r += v; g += v; b += v; }
                        else { r += s[i] * Inv; g += s[i + 1] * Inv; b += s[i + 2] * Inv; }
                    }
                }
                int di = (oy * ow + ox) * 3;
                d[di] = r * invN; d[di + 1] = g * invN; d[di + 2] = b * invN;
            }
        });
        return dst;
    }

    /// <summary>
    /// Centre-ROI (40–60%) channel means of a RAW file, on the same UniWB baseline as
    /// <see cref="RawDecode.DecodeRaw(string, FbddMode)"/> but decoded half-size and accumulated
    /// straight off LibRaw's buffer — no full-frame float image is ever materialised.
    ///
    /// This is a *probe*, not a decode: it exists for cheap content classification (which
    /// calibration frame is red / green / blue), where only the relative ordering of the
    /// three means matters. Half-size changes the per-channel values slightly versus a full
    /// AHD decode, so never feed this into the decouple matrix — that still wants
    /// <see cref="DecoupleCalibration.RoiMean"/> over a full <see cref="RawDecode.DecodeRaw(string, FbddMode)"/>.
    /// </summary>
    internal static double[] RoiMeanProbe(string path)
    {
        using RawSession session = RawLibRawSession.OpenAndProcess(path, FbddMode.Off, halfSize: true, requireSourceFrame: false);
        using ProcessedImage img = session.Context.MakeDcrawMemoryImage();
        if (img.Bits != 16)
            throw new NotSupportedException($"expected 16-bit RAW output, got {img.Bits}-bit");

        int w = img.Width, h = img.Height, ch = img.Channels;
        int r0 = (int)(h * 0.4), r1 = (int)(h * 0.6);
        int c0 = (int)(w * 0.4), c1 = (int)(w * 0.6);
        if (r0 >= r1 || c0 >= c1) { r0 = 0; r1 = h; c0 = 0; c1 = w; }

        ReadOnlySpan<ushort> span = img.AsSpan<ushort>();
        double s0 = 0, s1 = 0, s2 = 0;
        for (int y = r0; y < r1; y++)
        {
            int row = checked(y * w * ch);
            for (int x = c0; x < c1; x++)
            {
                int i = row + x * ch;
                if (ch == 1) { double v = span[i]; s0 += v; s1 += v; s2 += v; }
                else { s0 += span[i]; s1 += span[i + 1]; s2 += span[i + 2]; }
            }
        }

        double n = (double)(r1 - r0) * (c1 - c0) * 65535.0;
        return new[] { s0 / n, s1 / n, s2 / n };
    }

    internal static double[] RoiMeanFullLibRaw(string path, FbddMode fbdd)
    {
        // Matrix calibration consumes only the central 40–60% rectangle. Demosaic that
        // rectangle with the same guard band as the sharp-patch path instead of spending
        // AHD and a 16-bit output allocation on the other 96% of a high-resolution scan.
        int fullW = 0, fullH = 0;
        using (RawContext probe = RawContext.OpenFile(path))
        {
            if (probe.Geometry is { Rectangular: true, Orientation: >= 0 and <= 7 } sizes)
            {
                Rectangle sensor = RawLibRawSession.SensorFrame(sizes, RawLibRawSession.CameraInsetCrop(probe));
                (fullW, fullH) = (sizes.Orientation & 4) != 0
                    ? (sensor.Height, sensor.Width) : (sensor.Width, sensor.Height);
            }
        }
        int wantedX0 = (int)(fullW * 0.4), wantedX1 = (int)(fullW * 0.6);
        int wantedY0 = (int)(fullH * 0.4), wantedY1 = (int)(fullH * 0.6);
        int x0 = Math.Max(0, wantedX0 - RegionDemosaicMargin);
        int y0 = Math.Max(0, wantedY0 - RegionDemosaicMargin);
        int x1 = Math.Min(fullW, wantedX1 + RegionDemosaicMargin);
        int y1 = Math.Min(fullH, wantedY1 + RegionDemosaicMargin);
        // Retain the established full-image noise-reduction context when FBDD is requested.
        bool canCrop = fbdd == FbddMode.Off && wantedX1 > wantedX0 && wantedY1 > wantedY0
                       && (x1 - x0 < fullW || y1 - y0 < fullH);
        Decoded? region = canCrop
            ? RawLibRawSession.TryProcessRegion(path, fbdd, Rectangle.FromLTRB(x0, y0, x1, y1), fullW, fullH)
            : null;
        using Decoded decoded = region ?? RawLibRawSession.Process(path, fbdd, halfSize: false);
        ProcessedImage img = decoded.Image;
        int w = img.Width, h = img.Height, ch = img.Channels;
        const float Inv = 1.0f / 65535.0f;

        var (c0, r0, c1, r1) = decoded.Region is { } actual
            ? (wantedX0 - actual.X, wantedY0 - actual.Y, wantedX1 - actual.X, wantedY1 - actual.Y)
            : ((int)(w * 0.4), (int)(h * 0.4), (int)(w * 0.6), (int)(h * 0.6));
        if (r0 >= r1 || c0 >= c1) { r0 = 0; r1 = h; c0 = 0; c1 = w; }

        ReadOnlySpan<ushort> s = img.AsSpan<ushort>();
        float s0 = 0, s1 = 0, s2 = 0;
        int n = 0;
        for (int y = r0; y < r1; y++)          // row-major, matching DecoupleCalibration.RoiMean
        {
            int row = checked(y * w * ch);
            for (int x = c0; x < c1; x++)
            {
                int i = row + x * ch;
                if (ch == 1) { float v = s[i] * Inv; s0 += v; s1 += v; s2 += v; }
                else { s0 += s[i] * Inv; s1 += s[i + 1] * Inv; s2 += s[i + 2] * Inv; }
                n++;
            }
        }
        return new double[] { s0 / (float)n, s1 / (float)n, s2 / (float)n };
    }
}
