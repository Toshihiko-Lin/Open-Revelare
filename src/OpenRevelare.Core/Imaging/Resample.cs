using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>
/// Integer box-average previews and exact long-edge resizing for raw buffers and rendered frames.
///
/// The box factor rule is exposed separately from the pixel loop because two
/// call sites have to agree exactly: <see cref="Box"/> itself, which averages an
/// already-decoded float frame, and <see cref="RawDecode"/>'s downsampling decode, which averages
/// straight off LibRaw's 16-bit buffer so the full-resolution float frame is never allocated at
/// all. Those two must produce identical dimensions AND identical pixels — every Stage-1
/// measurement (t_base, wb_high, d_max, film base) is taken on the preview, so a discrepancy would
/// silently move the numbers depending on which path decoded the frame.
/// </summary>
public static class Resample
{
    /// <summary>
    /// The integer factor that brings the long edge to <paramref name="maxEdge"/> or below, or 1
    /// when the image is already small enough. Ceiling division: a factor that only just misses
    /// would leave the preview over budget.
    /// </summary>
    public static int BoxFactor(int width, int height, int maxEdge)
    {
        int longEdge = Math.Max(width, height);
        if (longEdge <= maxEdge) return 1;
        int factor = 1 + (longEdge - 1) / maxEdge;
        // A factor that would collapse either axis to nothing is not usable.
        return width / factor < 1 || height / factor < 1 ? 1 : factor;
    }

    /// <summary>
    /// Box-average <paramref name="src"/> by an integer factor so the preview render stays cheap on
    /// a 60 MP frame. Averaging happens in linear light (correct), and only when the long edge
    /// exceeds <paramref name="maxEdge"/> — otherwise the original is returned UNCHANGED (callers
    /// rely on that reference identity to skip work).
    /// </summary>
    public static ImageBuffer Box(ImageBuffer src, int maxEdge)
    {
        int factor = BoxFactor(src.Width, src.Height, maxEdge);
        if (factor == 1) return src;

        return ReduceBox(src, new(0, 0, src.Width, src.Height), factor);
    }

    /// <summary>Same samples and accumulation order as cropping then boxing, with the original row stride.</summary>
    public static ImageBuffer BoxRegion(ImageBuffer src, (double X, double Y, double W, double H) rect, int maxEdge)
    {
        if (rect == (0, 0, 1, 1)) return maxEdge > 0 ? Box(src, maxEdge) : src;
        var window = SourceRegion.Resolve(rect, src.Width, src.Height).Pixels;
        int factor = maxEdge > 0 ? BoxFactor(window.Width, window.Height, maxEdge) : 1;
        return factor == 1 ? Geometry.ApplyCrop(src, rect) : ReduceBox(src, window, factor);
    }

    private static ImageBuffer ReduceBox(ImageBuffer src, System.Drawing.Rectangle window, int factor)
    {
        int sw = src.Width;
        int ow = window.Width / factor, oh = window.Height / factor;
        var dst = new ImageBuffer(ow, oh);
        float[] s = src.Data, d = dst.Data;
        float inv = 1.0f / (factor * factor);
        ParallelSweep.For(0, oh, oy =>
        {
            for (int ox = 0; ox < ow; ox++)
            {
                float r = 0f, g = 0f, b = 0f;
                for (int fy = 0; fy < factor; fy++)
                {
                    int sy = window.Y + oy * factor + fy;
                    int rowBase = (sy * sw + window.X + ox * factor) * 3;
                    for (int fx = 0; fx < factor; fx++)
                    {
                        int i = rowBase + fx * 3;
                        r += s[i]; g += s[i + 1]; b += s[i + 2];
                    }
                }
                int di = (oy * ow + ox) * 3;
                d[di] = r * inv; d[di + 1] = g * inv; d[di + 2] = b * inv;
            }
        });
        // The SOURCE lattice, not the averaged one: box-averaging factor² samples moves the values
        // onto a finer grid without recovering any information the file did not have.
        return dst.InheritSourceFrom(src);
    }

    /// <summary>
    /// The size <see cref="ToLongEdge"/> would produce: the long edge EXACTLY on
    /// <paramref name="longEdge"/> with the aspect ratio kept, or the source size unchanged when the
    /// picture is already smaller and <paramref name="allowUpscale"/> is false.
    ///
    /// Exposed so a dialog can state the outcome before the render runs, and so the two halves of a
    /// paired render (a gain-map JPEG's SDR base and its HDR layer) cannot disagree about it.
    /// </summary>
    public static (int Width, int Height) LongEdgeSize(int width, int height, int longEdge,
                                                      bool allowUpscale)
    {
        if (width <= 0 || height <= 0 || longEdge <= 0) return (Math.Max(1, width), Math.Max(1, height));
        int source = Math.Max(width, height);
        if (longEdge >= source && !allowUpscale) return (width, height);

        // The long edge lands on the requested value by construction rather than by rounding, so
        // "long edge 2048" means 2048 and not 2047. The short edge is the rounded one.
        return width >= height
            ? (longEdge, Math.Max(1, (int)Math.Round(height * (double)longEdge / width)))
            : (Math.Max(1, (int)Math.Round(width * (double)longEdge / height)), longEdge);
    }

    /// <summary>
    /// Scale <paramref name="src"/> so its long edge is exactly <paramref name="longEdge"/>, keeping
    /// the aspect ratio. Returns the source UNCHANGED (the same reference) when there is nothing to
    /// do — it is already that size, or it is smaller and <paramref name="allowUpscale"/> is false.
    ///
    /// WHY THIS EXISTS ALONGSIDE <see cref="Box"/>. Box averages by an INTEGER factor, which is
    /// exactly right for a preview — it has to match the downsampling decode sample for sample — and
    /// wrong for a delivery file: asked for 2048 it lands whereever ceil(edge / 2048) puts it, 1943 px
    /// on a 5832 px frame, and an export that quietly misses the size it was given is a bug report
    /// waiting to happen. Here the size is the requirement and the filter follows from it.
    ///
    /// DOWNSCALE is an exact area average: each output pixel is the mean of the source rectangle it
    /// covers, with edge samples weighted by how much of them that rectangle contains. It is the
    /// same operation Box performs, generalised to a fractional factor — so an integer request
    /// reproduces Box, and every other request keeps the property that matters: no source pixel is
    /// dropped and none is counted twice.
    ///
    /// UPSCALE is Catmull-Rom, the usual choice for photographic enlargement: it interpolates (the
    /// output passes through the source samples) and its slight overshoot at an edge reads as
    /// sharpness rather than as the softness of a bilinear enlargement. It cannot invent detail,
    /// which is why <paramref name="allowUpscale"/> is off by default and stated as a choice.
    ///
    /// Both filter the raw float values directly. For a <see cref="RenderedFrame"/>, use
    /// <see cref="ResizeRendered"/> to filter encoded display samples in linear light.
    /// </summary>
    public static ImageBuffer ToLongEdge(ImageBuffer src, int longEdge, bool allowUpscale)
    {
        var (dw, dh) = LongEdgeSize(src.Width, src.Height, longEdge, allowUpscale);
        if (dw == src.Width && dh == src.Height) return src;

        float[] Cpu() => ResizeOnCpu(src, dw, dh);
        float[] both = GpuAcceleration.TryResize(src, dw, dh, Cpu, out float[] accelerated) ? accelerated : Cpu();
        return new ImageBuffer(dw, dh, both).InheritSourceFrom(src);
    }

    /// <summary>Filter a finished rendition in linear light, preserving its encoding and recipe.
    /// Linear carriers, log handoffs and unknown profiles retain their original sample domain.</summary>
    public static RenderedFrame ResizeRendered(RenderedFrame frame, int longEdge, bool allowUpscale)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var src = frame.Pixels;
        var (dw, dh) = LongEdgeSize(src.Width, src.Height, longEdge, allowUpscale);
        if (dw == src.Width && dh == src.Height) return frame;

        if (ResolveTransferSpace(frame.Encoding, frame.Recipe) is not { } space ||
            space.Transfer == TransferFunction.Linear)
            return frame.WithPixels(ToLongEdge(src, longEdge, allowUpscale));

        // Decode only in the first active pass, without a full-size linear copy.
        var decoder = new OutputRender.SampleDecoder(space);
        float[] dst;
        if (dw != src.Width)
        {
            var horizontal = FilterAxis(src.Data, src.Width, src.Height, AxisTaps(src.Width, dw),
                horizontally: true, decoder: decoder);
            dst = ResampleAxis(horizontal, dw, src.Height, dh, horizontally: false);
        }
        else
        {
            dst = FilterAxis(src.Data, src.Width, src.Height, AxisTaps(src.Height, dh),
                horizontally: false, decoder: decoder);
        }
        OutputRender.Encode(dst, space);
        return frame.WithPixels(new ImageBuffer(dw, dh, dst).InheritSourceFrom(src));
    }

    internal static ColorSpaceDef? ResolveTransferSpace(CharacterizedPixelEncoding encoding, OutputRecipe recipe)
    {
        if (encoding.Transfer != TransferState.ProfileEncoded ||
            recipe.SignalKind == RenderSignalKind.CineonPrintingDensityLog) return null;

        if (encoding.Profile.Source is ProfileSource.BuiltIn builtIn)
            return builtIn.Id switch
            {
                BuiltInProfileId.Srgb => ColorSpaces.Srgb,
                BuiltInProfileId.DisplayP3 => ColorSpaces.DisplayP3,
                BuiltInProfileId.AdobeRgb1998 => ColorSpaces.AdobeRgb,
                BuiltInProfileId.Rec709 => ColorSpaces.Rec709,
                BuiltInProfileId.DciP3 => ColorSpaces.DciP3,
                _ => null,
            };

        // Legacy output can carry a different curve from the requested display profile.
        var identity = encoding.Profile.Identity;
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3, ColorSpaces.AdobeRgb,
                                      ColorSpaces.Rec709, ColorSpaces.DciP3 })
        {
            if (identity == BuiltInColorProfiles.LegacyPrintLutOutput(space).Identity) return ColorSpaces.Rec709;
            if (identity == BuiltInColorProfiles.LegacyLinearStage2Output(space).Identity)
                return space.Transfer == TransferFunction.Linear ? null : space;
        }
        return null;
    }

    /// <summary>Compute a rectangle of the downscaled image on the same sampling grid as
    /// ToLongEdge. Resizing a rounded source crop independently shifts fractional edge taps.</summary>
    public static ImageBuffer ToLongEdgeRegion(ImageBuffer src, int longEdge, int x, int y, int width, int height)
    {
        var (dw, dh) = LongEdgeSize(src.Width, src.Height, longEdge, allowUpscale: false);
        if (width <= 0 || height <= 0 || x < 0 || y < 0 || x > dw - width || y > dh - height)
            throw new ArgumentOutOfRangeException(nameof(width), "Region outside the resized image.");
        if (dw == src.Width && dh == src.Height)
        {
            var slice = new ImageBuffer(width, height);
            for (int row = 0; row < height; row++)
                Array.Copy(src.Data, ((y + row) * dw + x) * 3, slice.Data, row * width * 3, width * 3);
            return slice.InheritSourceFrom(src);
        }

        var columns = AreaTaps(src.Width, dw, x, width);
        var rows = AreaTaps(src.Height, dh, y, height);
        int first = rows[0].Start, end = rows[^1].Start + rows[^1].Weights.Length;
        for (int i = 0; i < rows.Length; i++) rows[i].Start -= first;
        var horizontal = FilterAxis(src.Data, src.Width, end - first, columns, true, first);
        var pixels = FilterAxis(horizontal, width, end - first, rows, false);
        return new ImageBuffer(width, height, pixels).InheritSourceFrom(src);
    }

    internal static float[] ResizeOnCpu(ImageBuffer src, int dw, int dh)
    {
        // Horizontal first, into a full-height intermediate, then vertical: two 1-D passes cost
        // (dw·h + dw·dh) weighted samples against the (dw·dh·taps²) of a single 2-D pass.
        float[] horizontal = ResampleAxis(src.Data, src.Width, src.Height, dw, horizontally: true);
        return ResampleAxis(horizontal, dw, src.Height, dh, horizontally: false);
    }

    /// <summary>
    /// Resample one axis of an RGB float image to <paramref name="length"/> samples.
    /// <paramref name="horizontally"/> selects which axis; the other is carried through untouched.
    /// </summary>
    private static float[] ResampleAxis(float[] src, int width, int height, int length,
                                        bool horizontally)
    {
        int srcLength = horizontally ? width : height;
        if (srcLength == length) return src;

        return FilterAxis(src, width, height, AxisTaps(srcLength, length), horizontally);
    }

    private static float[] FilterAxis(float[] src, int width, int height,
        (int Start, float[] Weights)[] taps, bool horizontally, int firstRow = 0,
        OutputRender.SampleDecoder? decoder = null)
    {
        int dstWidth = horizontally ? taps.Length : width;
        int dstHeight = horizontally ? height : taps.Length;
        var dst = new float[checked(dstWidth * dstHeight * 3)];
        FilterAxisInto(src, width, height, taps, horizontally, dst, decoder, firstRow);
        return dst;
    }

    internal static void FilterAxisInto(float[] src, int width, int height,
        (int Start, float[] Weights)[] taps, bool horizontally, float[] dst,
        OutputRender.SampleDecoder? decoder, int firstRow = 0)
    {
        int length = taps.Length;
        int dstWidth = horizontally ? length : width;
        int lines = horizontally ? height : width;
        void FilterLine(int line)
        {
            for (int i = 0; i < length; i++)
            {
                var (start, weights) = taps[i];
                float r = 0f, g = 0f, b = 0f;
                for (int t = 0; t < weights.Length; t++)
                {
                    float w = weights[t];
                    if (w == 0f) continue;
                    int si = horizontally
                        ? ((line + firstRow) * width + (start + t)) * 3
                        : ((start + t) * width + line) * 3;
                    if (decoder is { } trc)
                    {
                        r += trc.Decode(src[si]) * w;
                        g += trc.Decode(src[si + 1]) * w;
                        b += trc.Decode(src[si + 2]) * w;
                    }
                    else
                    {
                        r += src[si] * w; g += src[si + 1] * w; b += src[si + 2] * w;
                    }
                }
                int di = horizontally
                    ? (line * dstWidth + i) * 3
                    : (i * dstWidth + line) * 3;
                dst[di] = r; dst[di + 1] = g; dst[di + 2] = b;
            }
        }
        if (lines == 1) FilterLine(0);
        else ParallelSweep.For(0, lines, FilterLine);
    }

    internal static (int Start, float[] Weights)[] AxisTaps(int source, int destination) => destination < source
        ? AreaTaps(source, destination, 0, destination) : CatmullRomTaps(source, destination);

    /// <summary>
    /// Exact area-average weights: output sample <c>i</c> covers the source interval
    /// <c>[i·s, (i+1)·s)</c> where <c>s = srcLength / length</c>, and each source sample contributes
    /// the fraction of itself that falls inside it. The weights of one output sample sum to 1, so a
    /// flat field keeps its value.
    /// </summary>
    private static (int Start, float[] Weights)[] AreaTaps(int srcLength, int length, int offset, int count)
    {
        double scale = (double)srcLength / length;
        var taps = new (int, float[])[count];
        for (int i = 0; i < count; i++)
        {
            double from = (offset + i) * scale, to = (offset + i + 1) * scale;
            int first = Math.Clamp((int)Math.Floor(from), 0, srcLength - 1);
            int last = Math.Clamp((int)Math.Ceiling(to) - 1, first, srcLength - 1);
            var weights = new float[last - first + 1];
            double total = 0d;
            for (int s = first; s <= last; s++)
            {
                double covered = Math.Max(0d, Math.Min(to, s + 1) - Math.Max(from, s));
                weights[s - first] = (float)covered;
                total += covered;
            }
            Normalise(weights, total);
            taps[i] = (first, weights);
        }
        return taps;
    }

    /// <summary>
    /// Catmull-Rom weights for enlargement, sampling the source at output-pixel CENTRES
    /// (<c>(i + 0.5)·s - 0.5</c>) so the picture is not shifted by half a pixel. Four taps; a tap
    /// that falls outside the image is folded onto the border sample, which repeats the border
    /// instead of darkening towards it.
    /// </summary>
    private static (int Start, float[] Weights)[] CatmullRomTaps(int srcLength, int length)
    {
        double scale = (double)srcLength / length;
        var taps = new (int, float[])[length];
        for (int i = 0; i < length; i++)
        {
            double centre = (i + 0.5) * scale - 0.5;
            int first = (int)Math.Floor(centre) - 1;
            int lo = Math.Clamp(first, 0, srcLength - 1);
            int hi = Math.Clamp(first + 3, 0, srcLength - 1);
            var weights = new float[hi - lo + 1];
            double total = 0d;
            for (int t = 0; t < 4; t++)
            {
                double w = CatmullRom(centre - (first + t));
                weights[Math.Clamp(first + t, lo, hi) - lo] += (float)w;
                total += w;
            }
            Normalise(weights, total);
            taps[i] = (lo, weights);
        }
        return taps;
    }

    /// <summary>Scale <paramref name="weights"/> to sum to 1. A zero total cannot happen for either
    /// kernel, and is left alone rather than turned into a division by zero.</summary>
    private static void Normalise(float[] weights, double total)
    {
        if (total == 0d) return;
        for (int t = 0; t < weights.Length; t++) weights[t] = (float)(weights[t] / total);
    }

    /// <summary>The Catmull-Rom kernel (a = -0.5), zero outside |x| ≥ 2.</summary>
    private static double CatmullRom(double x)
    {
        x = Math.Abs(x);
        if (x >= 2d) return 0d;
        return x <= 1d
            ? 1.5 * x * x * x - 2.5 * x * x + 1d
            : -0.5 * x * x * x + 2.5 * x * x - 4d * x + 2d;
    }
}
