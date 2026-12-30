using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>Streams full-resolution output bands into the export resampler in display order.</summary>
public static class BoundedDownsampleRenderer
{
    public const int DefaultBandRows = 256;
    private const long MaxSlicePixels = 24_000_000;

    /// <summary>The reader returns exactly the requested half-open rectangle in source coordinates.</summary>
    public static RenderedFrame Render(int sourceWidth, int sourceHeight,
        Func<(int X0, int Y0, int X1, int Y1), WorkingFrame> readSourceSlice,
        FrameParams parameters, ColorPipelineVersion version, IColorManagementEngine colorManagement,
        int maxLongEdge, CancellationToken ct = default, int bandRows = DefaultBandRows)
    {
        ArgumentNullException.ThrowIfNull(readSourceSlice);
        return ExportExecution.RunLowMemory(() => RenderBands(sourceWidth, sourceHeight, readSourceSlice, null, parameters, version,
            colorManagement, maxLongEdge, ct, bandRows));
    }

    /// <summary>Borrow an exact decode. RegionRender copies only the required window before editing it.</summary>
    public static RenderedFrame Render(WorkingFrame exactWorking, FrameParams parameters,
        ColorPipelineVersion version, IColorManagementEngine colorManagement, int maxLongEdge,
        CancellationToken ct = default, int bandRows = DefaultBandRows)
    {
        ArgumentNullException.ThrowIfNull(exactWorking);
        return ExportExecution.RunLowMemory(() => RenderBands(exactWorking.Pixels.Width, exactWorking.Pixels.Height, null, exactWorking,
            parameters, version, colorManagement, maxLongEdge, ct, bandRows));
    }

    private static RenderedFrame RenderBands(int sourceWidth, int sourceHeight,
        Func<(int X0, int Y0, int X1, int Y1), WorkingFrame>? readSourceSlice, WorkingFrame? resident,
        FrameParams parameters, ColorPipelineVersion version, IColorManagementEngine colorManagement,
        int maxLongEdge, CancellationToken ct, int bandRows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bandRows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLongEdge);
        ct.ThrowIfCancellationRequested();
        var (width, height) = RegionRender.DisplayedSize(sourceWidth, sourceHeight, parameters);
        RenderedBandResampler? resampler = null;
        for (int y = 0; y < height;)
        {
            ct.ThrowIfCancellationRequested();
            int rows = Math.Min(bandRows, height - y);
            var rect = (0, y, width, y + rows);
            var b = RegionRender.RequiredSourceBoundsForRect(sourceWidth, sourceHeight, parameters, rect);
            // A rotated band can span the full source height. Bound by area, including
            // distortion and remote dust donors, before decoding or allocating anything.
            while ((long)(b.X1 - b.X0) * (b.Y1 - b.Y0) > MaxSlicePixels || (long)width * rows > MaxSlicePixels)
            {
                if (rows <= 32) throw new InsufficientMemoryException("The required source window exceeds the preview budget.");
                rows = Math.Max(32, rows / 2);
                rect = (0, y, width, y + rows);
                b = RegionRender.RequiredSourceBoundsForRect(sourceWidth, sourceHeight, parameters, rect);
            }

            ct.ThrowIfCancellationRequested();
            var slice = resident ?? readSourceSlice!(b);
            ct.ThrowIfCancellationRequested();
            if (resident is null && (slice.Pixels.Width != b.X1 - b.X0 || slice.Pixels.Height != b.Y1 - b.Y0))
                throw new InvalidDataException("The decoded source window does not match the requested pixel grid.");
            var band = RegionRender.RenderRectFromSlice(slice, resident is null ? b.X0 : 0, resident is null ? b.Y0 : 0,
                sourceWidth, sourceHeight, parameters, rect, version, colorManagement);
            ct.ThrowIfCancellationRequested();
            resampler ??= new(width, height, maxLongEdge, false, band.Encoding, band.Recipe);
            resampler.AddRows(y, band.Pixels);
            y += rows;
        }
        ct.ThrowIfCancellationRequested();
        return resampler!.Finish();
    }
}
