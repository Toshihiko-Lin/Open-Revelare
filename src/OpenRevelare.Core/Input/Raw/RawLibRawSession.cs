using OpenRevelare.Core.NativeRaw;
using System.Drawing;
using static OpenRevelare.Core.RawDecode;

namespace OpenRevelare.Core;

internal static class RawLibRawSession
{
    internal static void ApplyLimit(long bytes) => SourceBytes.SetCapacity(Math.Min(bytes, BufferedReadMaxBytes));
    internal static long EffectiveSourceCacheCapacity => SourceBytes.EffectiveCapacity;

    private const int DefaultRawMemoryMb = 2048;
    private static readonly RawSourceCache SourceBytes = new(BufferedReadMaxBytes,
        () => PhysicalMemory.TryGetAvailableBytes(out long free) ? free : null);

    /// <summary>Release retained source bytes without interrupting active native decoders.</summary>
    internal static void ClearSourceCache() => SourceBytes.Clear();

    internal static (long ResidentBytes, int Entries, long Hits, long Misses, long Joins) SourceCacheStatistics()
        => SourceBytes.Snapshot();

    /// <summary>Read the vendor inset through the native bridge compiled against LibRaw's
    /// headers. No reflection or assumptions about libraw_data_t offsets are needed.</summary>
    internal static Rectangle? CameraInsetCrop(RawContext ctx)
        => ctx.InsetCrop is { } c && c.X >= 0 && c.Y >= 0 && c.X < ctx.Width && c.Y < ctx.Height
            ? c : null;

    internal static (int Width, int Height) ClampedRawFrameSize(
        int width, int height, System.Drawing.Rectangle? crop)
    {
        if (crop is not { } c || c.X < 0 || c.Y < 0 || c.X >= width || c.Y >= height
            || c.Width <= 0 || c.Height <= 0) return (width, height);
        // The camera's crop may be valid against the sensor but extend past LibRaw's visible area.
        // LibRaw clips that crop before halving the pixels. Comparing against the unclipped size
        // then mistakes a half-size preview for the full frame and shifts every sharp patch.
        return (Math.Min(c.Width, width - c.X), Math.Min(c.Height, height - c.Y));
    }

    internal static Rectangle SensorFrame(RawGeometry geometry, Rectangle? crop)
    {
        if (crop is { } c)
        {
            // raw2image_ex rounds these origins down before clipping the size.
            // Ordinary Bayer instead adjusts its filter pattern for the crop origin.
            int period = geometry.Filters switch { 9 => 6, 1 => 16, _ => 1 };
            crop = new Rectangle(c.X / period * period, c.Y / period * period, c.Width, c.Height);
        }
        var (width, height) = ClampedRawFrameSize(geometry.Width, geometry.Height, crop);
        return new Rectangle(crop?.X ?? 0, crop?.Y ?? 0, width, height);
    }

    // LibRaw's flip_index transposes the output coordinates, then reflects the
    // sensor axes. Use half-open bounds so a reflection also accounts for slice size.
    private static Rectangle Orient(Rectangle rect, int width, int height, int flip, bool inverse = false)
    {
        bool transpose = (flip & 4) != 0;
        if (inverse && transpose) rect = Transpose(rect);
        if ((flip & 1) != 0) rect.X = width - rect.Right;
        if ((flip & 2) != 0) rect.Y = height - rect.Bottom;
        return !inverse && transpose ? Transpose(rect) : rect;

        static Rectangle Transpose(Rectangle r) => new(r.Y, r.X, r.Height, r.Width);
    }

    /// <summary>
    /// An opened LibRaw context together with the file bytes it is reading from.
    ///
    /// For files up to the source-cache capacity, LibRaw is handed a pinned buffer. Its own file stream reads
    /// in 4 KB pieces, and on a DRAM-less SATA SSD that pattern ran at 9 MB/s on a file the OS
    /// had not cached yet — an 80 MP ORF took 17.5 s to unpack cold against 1.9 s warm, and a
    /// 487 MB linear DNG 50 s against 1.8 s. One sequential read of the file goes at the
    /// drive's real speed (the same ORF: 190 ms), after which the unpack is pure CPU. So the
    /// import pays the disk once, at full bandwidth, instead of per 4 KB.
    ///
    /// <c>libraw_open_buffer</c> keeps a pointer into the buffer and reads from it during unpack,
    /// so the array is allocated on the pinned heap and held here for as long as the context
    /// lives. Larger files use LibRaw's file stream with no managed source buffer.
    /// </summary>
    internal sealed class RawSession(
        RawContext context, byte[]? bytes, Rectangle frame, bool halfSize, Rectangle? region,
        double sourceQuantisationStep, double rawQuantisationStep, Rectangle? sourceCrop)
        : IDisposable
    {
        public RawContext Context { get; } = context;
        public Rectangle Frame { get; } = frame;
        public bool HalfSize { get; } = halfSize;
        public Rectangle? Region { get; } = region;
        public double SourceQuantisationStep { get; } = sourceQuantisationStep;
        public double RawQuantisationStep { get; } = rawQuantisationStep;
        public System.Drawing.Rectangle? SourceCrop { get; } = sourceCrop;
        private byte[]? _bytes = bytes;   // kept alive, and pinned, until the context is gone

        public void Dispose()
        {
            Context.Dispose();
            _bytes = null;
        }
    }

    /// <summary>The whole file, in one sequential read, on the pinned object heap (see
    /// <see cref="RawSession"/>).</summary>
    private static byte[] ReadFilePinned(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                      bufferSize: 1, FileOptions.SequentialScan);
        long length = fs.Length;
        if (length > BufferedReadMaxBytes)
            throw new IOException("The RAW exceeds the 256 MiB buffered-read limit. Retry to open it directly from disk.");
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length, pinned: true);
        int read = 0;
        while (read < bytes.Length)
        {
            int n = fs.Read(bytes, read, bytes.Length - read);
            if (n <= 0) throw new EndOfStreamException(path);
            read += n;
        }
        return bytes;
    }

    internal static int ComputeRawMemoryLimitMb(long pixels, long? availableBytes)
    {
        const long mib = 1L << 20;
        const int bytesPerPixel = 10, headroomMb = 512, maxMb = 6144;
        ArgumentOutOfRangeException.ThrowIfNegative(pixels);
        if (pixels > (maxMb - headroomMb) * mib / bytesPerPixel)
            throw new OutOfMemoryException($"LibRaw unpack exceeds the supported {maxMb} MiB memory budget. Use a smaller source.");
        long requiredMb = (pixels * bytesPerPixel + mib - 1) / mib + headroomMb;
        if (requiredMb <= DefaultRawMemoryMb) return DefaultRawMemoryMb;
        if (availableBytes is null || availableBytes < requiredMb * mib)
            throw new OutOfMemoryException($"LibRaw needs {requiredMb} MiB of available memory to unpack this RAW. Free memory and retry.");
        return (int)requiredMb;
    }

    /// <summary>Open + unpack + dcraw_process on the shared UniWB baseline. The caller owns
    /// the returned session and pulls the processed image out of its context.</summary>
    internal static RawSession OpenAndProcess(string path, FbddMode fbdd, bool halfSize, bool requireSourceFrame = true)
        => TryOpenAndProcess(path, fbdd, halfSize, requireSourceFrame: requireSourceFrame)
            ?? throw new InvalidOperationException("LibRaw did not process a full-frame request.");

    private static RawSession? TryOpenAndProcess(string path, FbddMode fbdd, bool halfSize,
                                                Rectangle? region = null, int whiteLevel = 0,
                                                bool requireSourceFrame = true)
    {
        // Ahead of the read, not after it: a file LibRaw would silently get wrong must not reach
        // the decoder at all (see UnsupportedRawReason).
        if (RawFormatProbe.UnsupportedRawReason(path) is { } unsupported) throw new NotSupportedException(unsupported);

        var revision = RawSourceCache.Revision.Capture(path);
        byte[]? bytes = null;
        using (var trace = Diagnostics.StartActivity("raw.read"))
        {
            string status = "direct";
            if (revision.Length > 0 && revision.Length <= EffectiveSourceCacheCapacity)
                bytes = SourceBytes.Read(revision, path, ReadFilePinned, out status);
            else
                SourceBytes.DiscardOtherRevisions(revision);
            trace?.SetTag("raw.source-cache", status);
            trace?.SetTag("raw.source-bytes", revision.Length);
        }
        RawContext ctx;
        using (Diagnostics.StartActivity("raw.open"))
            ctx = bytes is null ? RawContext.OpenFile(path) : RawContext.FromBuffer(bytes);
        bool transferred = false;
        try
        {
            if (bytes is null) revision.RequireCurrent(path);
            long pixels = Math.Max((long)ctx.RawWidth * ctx.RawHeight, (long)ctx.Width * ctx.Height);
            int limitMb = ComputeRawMemoryLimitMb(pixels,
                PhysicalMemory.TryGetAvailableBytes(out long free) ? free : null);
            if (limitMb > DefaultRawMemoryMb && !ctx.TrySetMaxMemoryMb(limitMb))
                throw new NotSupportedException("This RAW needs a higher unpack memory limit. Update the OpenRevelare native RAW bridge and retry.");
            using (Diagnostics.StartActivity("raw.unpack")) ctx.Unpack();
            if (bytes is null) revision.RequireCurrent(path);

            // Preserve the SENSOR lattice before dcraw_process scales it into a 16-bit output.
            // Use native per-channel black/white evidence when the extended bridge exposes it;
            // the most coarsely sampled channel bounds the source lattice. This records precision,
            // not an extra black subtraction: dcraw_process already performs that correction.
            int rawMaximum = ctx.ColorMaximum;
            RawLevelMetadata? levels = ctx.Levels;
            double sourceQuantisationStep = levels is { QuantisationStep: > 0 }
                ? levels.QuantisationStep
                : rawMaximum > 0 ? 1.0 / rawMaximum : 1.0 / 65535.0;
            using (var levelTrace = Diagnostics.StartActivity("raw.levels"))
            {
                levelTrace?.SetTag("raw.black", levels?.Black);
                levelTrace?.SetTag("raw.white", levels?.White);
                levelTrace?.SetTag("raw.source-step", sourceQuantisationStep);
                levelTrace?.SetTag("raw.warnings", levels?.Warnings);
                levelTrace?.SetTag("raw.levels-available", levels is not null);
                if (levels is not null)
                {
                    levelTrace?.SetTag("raw.maximum-adjustment-threshold", levels.MaximumAdjustmentThreshold);
                    levelTrace?.SetTag("raw.highlight-mode", levels.HighlightMode);
                    levelTrace?.SetTag("raw.black-pattern-max", levels.PatternMaximum);
                    for (int c = 0; c < 4; c++)
                    {
                        levelTrace?.SetTag($"raw.channel-black.{c}", levels.ChannelBlack[c]);
                        levelTrace?.SetTag($"raw.channel-white.{c}", levels.ChannelWhite[c]);
                    }
                }
            }

            // The inset crop is applied under half-size too. LibRaw takes params.cropbox in
            // full-resolution sensor coordinates whatever the shrink, and halves it itself:
            // verified on an 80 MP ORF that a half-size decode with the crop is bit-identical
            // to the uncropped half-size decode shifted by half the crop origin (0 of 60 M
            // samples differ). So a preview covers exactly the frame the export covers, at
            // half the pixels — which is what the crop overlay and the sharp patch assume.
            Rectangle? cropbox = CameraInsetCrop(ctx);
            RawGeometry? geometry = ctx.Geometry;
            Rectangle frame = default;
            Rectangle sensorFrame = default;
            bool rectangular = geometry is { Rectangular: true, Orientation: >= 0 and <= 7 };
            if (rectangular && geometry is { } sizes)
            {
                sensorFrame = SensorFrame(sizes, cropbox);
                frame = Orient(new Rectangle(Point.Empty, sensorFrame.Size),
                    sensorFrame.Width, sensorFrame.Height, sizes.Orientation);
            }
            // Linear RAW already comes back at full resolution. Mark it accordingly so
            // the shared preview/full path can derive both outputs from one processed image.
            halfSize &= geometry is not { Filters: 0 } && (rectangular || !requireSourceFrame);
            if (region is { } requested)
            {
                if (!rectangular || geometry is not { } before || !frame.Contains(requested)) return null;
                var unrotated = Orient(requested, sensorFrame.Width, sensorFrame.Height, before.Orientation, inverse: true);
                int period = before.Filters switch { 0 => 1, 1 => 16, 9 => 6, >= 1000 => 2, _ => 0 };
                int minimum = before.MinimumCropSize;
                if (period == 0 || sensorFrame.Width < minimum || sensorFrame.Height < minimum) return null;
                // X-Trans interpolation requires at least a full native tile per axis.
                // Near the far edge, move the aligned origin back to make room for it.
                int left = Math.Min(unrotated.X, sensorFrame.Width - minimum) / period * period;
                int top = Math.Min(unrotated.Y, sensorFrame.Height - minimum) / period * period;
                cropbox = new Rectangle(sensorFrame.X + left, sensorFrame.Y + top,
                    Math.Max(minimum, unrotated.Right - left), Math.Max(minimum, unrotated.Bottom - top));
            }

            // Mirror rawpy.postprocess(..) from _decode_rawpy: UniWB, raw colour,
            // linear gamma, 16-bit, no auto-bright, AHD demosaic, FBDD per preference.
            double rawQuantisationStep = sourceQuantisationStep;
            using (Diagnostics.StartActivity(halfSize ? "raw.process.preview" : "raw.process.full"))
                if (!ctx.TryProcess((int)fbdd, halfSize, cropbox, whiteLevel)) return null;

            Rectangle? actual = null;
            if (region is { } required && geometry is { } original)
            {
                if (ctx.Geometry is not { Rectangular: true } applied || applied.Orientation != original.Orientation
                    || applied.Width != applied.IWidth || applied.Height != applied.IHeight) return null;
                var sensorRegion = new Rectangle(applied.LeftMargin - original.LeftMargin - sensorFrame.X,
                    applied.TopMargin - original.TopMargin - sensorFrame.Y, applied.Width, applied.Height);
                Rectangle oriented = Orient(sensorRegion, sensorFrame.Width, sensorFrame.Height, original.Orientation);
                if (!frame.Contains(oriented) || !oriented.Contains(required)) return null;
                actual = oriented;
            }
            // Maximum adjustment can change the scale after unpack. Keep the precision bound
            // conservative against that effective normalization too, without touching pixels.
            var after = ctx.Levels;
            if (after is { White: > 0 }) sourceQuantisationStep = Math.Max(sourceQuantisationStep, 1d / after.White);
            if (Diagnostics.HasListeners())
            {
                using var processed = Diagnostics.StartActivity("raw.levels.processed");
                processed?.SetTag("raw.black", after?.Black);
                processed?.SetTag("raw.white", after?.White);
                processed?.SetTag("raw.data-maximum", after?.DataMaximum);
                processed?.SetTag("raw.source-step", sourceQuantisationStep);
                processed?.SetTag("raw.warnings", after?.Warnings);
            }
            var session = new RawSession(ctx, bytes, frame, halfSize, actual,
                sourceQuantisationStep, rawQuantisationStep, cropbox);
            transferred = true;
            return session;
        }
        finally { if (!transferred) ctx.Dispose(); }
    }

    /// <summary>
    /// The finished 16-bit image plus the size of the full-resolution frame it was decoded from.
    /// The two differ under half-size, where the image is the frame at half the pixels, and on
    /// the DNG backend's linear sources, where LibRaw ignores the half-size request.
    /// </summary>
    internal readonly struct Decoded(
        ProcessedImage image, int frameWidth, int frameHeight, double sourceQuantisationStep, int whiteLevel,
        Rectangle? region)
        : IDisposable
    {
        public ProcessedImage Image { get; } = image;
        public int FrameWidth { get; } = frameWidth;
        public int FrameHeight { get; } = frameHeight;
        public double SourceQuantisationStep { get; } = sourceQuantisationStep;
        public int WhiteLevel { get; } = whiteLevel;
        public Rectangle? Region { get; } = region;
        public void Dispose() => Image.Dispose();
    }

    /// <summary>
    /// Run the decode and hand back ONLY the finished 16-bit image, with the LibRaw context already
    /// torn down.
    ///
    /// The context holds its own copies of the frame — the file bytes, the unpacked Bayer data
    /// plus the demosaiced 4-channel working image, together roughly twice the size of the result
    /// — and <c>MakeDcrawMemoryImage</c> returns an independently allocated buffer that outlives
    /// it. So disposing here, BEFORE the caller allocates its output, keeps those from being
    /// resident at the same time. With several decodes in flight during an import that ordering
    /// is worth hundreds of megabytes of peak.
    /// </summary>
    internal static Decoded Process(string path, FbddMode fbdd, bool halfSize,
                                   Demosaic demosaic = Demosaic.Full)
    {
        using RawSession session = OpenAndProcess(path, fbdd, halfSize || demosaic == Demosaic.Preview);
        return CopyDecoded(session);
    }

    internal static Decoded? TryProcessRegion(string path, FbddMode fbdd, Rectangle requested,
                                             int frameWidth, int frameHeight, int whiteLevel = 0)
    {
        try
        {
            using RawSession? session = TryOpenAndProcess(path, fbdd, halfSize: false, requested, whiteLevel);
            if (session?.Region is not { } actual || session.Frame.Width != frameWidth || session.Frame.Height != frameHeight)
                return null;
            Decoded decoded = CopyDecoded(session);
            if (decoded.Image.Width == actual.Width && decoded.Image.Height == actual.Height
                && (whiteLevel <= 0 || decoded.WhiteLevel == whiteLevel)) return decoded;
            decoded.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is LibRawException or NotSupportedException) { return null; }
    }

    internal static Decoded CopyDecoded(RawSession session)
    {
        int white = session.Context.ColorMaximum;
        using var trace = Diagnostics.StartActivity("raw.output-copy");
        ProcessedImage image = session.Context.MakeDcrawMemoryImage();
        bool useSourceFrame = session.HalfSize || session.Region is not null;
        return new Decoded(image, useSourceFrame ? session.Frame.Width : image.Width,
            useSourceFrame ? session.Frame.Height : image.Height, session.SourceQuantisationStep, white, session.Region);
    }

    internal static float[] ConvertRawPixels(ProcessedImage image)
    {
        int pixels = checked(image.Width * image.Height);
        int channels = image.Channels;
        var data = new float[checked(pixels * 3)];
        const float scale = 1f / 65535f;
        ParallelSweep.Over(pixels, (from, to) =>
        {
            ReadOnlySpan<ushort> source = image.AsSpan<ushort>();
            if (channels == 3)
            {
                SampleConversion.ToFloat(source.Slice(from * 3, (to - from) * 3),
                    data.AsSpan(from * 3, (to - from) * 3), scale);
                return;
            }
            for (int p = from; p < to; p++)
            {
                int si = p * channels, di = p * 3;
                if (channels == 1)
                    data[di] = data[di + 1] = data[di + 2] = source[si] * scale;
                else
                {
                    data[di] = source[si] * scale;
                    data[di + 1] = source[si + 1] * scale;
                    data[di + 2] = source[si + 2] * scale;
                }
            }
        });
        return data;
    }
}
