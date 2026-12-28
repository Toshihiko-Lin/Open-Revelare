using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>Density arrays are channel-major (R,G,B or one silver channel), sampled before toning.</summary>
public sealed record DarkroomHdPlotData(double[] LogExposure, double[][] Density, double[][] PreflashedDensity,
    double[] MatteFloorDensity, double[] PaperBaseReflectance, double[] DMax)
{
    public double[] ActualFloorDensity { get; init; } = MatteFloorDensity;
}
public sealed record DarkroomTestStripStep(double OffsetStops, double ExposureStops, double TimerSeconds);
public sealed record DarkroomRingAroundCandidate(string Label, double[] EnlargerLogExposure);

public static class DarkroomPreviewHelpers
{
    public static ImageBuffer ApplyPaperBorder(ImageBuffer pixels, DarkroomModeSettings settings,
        bool isMonochrome, ColorSpaceDef outputSpace, int borderPercent)
    {
        if (borderPercent <= 0) return pixels;
        int pad = Math.Max(1, (int)Math.Round(Math.Min(pixels.Width, pixels.Height) * (borderPercent / 100.0)));
        var rgb = PaperBaseDisplayRgb(settings, isMonochrome, outputSpace);
        var sheet = new ImageBuffer(checked(pixels.Width + 2 * pad), checked(pixels.Height + 2 * pad))
            .InheritSourceFrom(pixels);
        int stride = sheet.Width * 3;
        for (int x = 0; x < stride; x += 3)
        {
            sheet.Data[x] = rgb[0];
            sheet.Data[x + 1] = rgb[1];
            sheet.Data[x + 2] = rgb[2];
        }
        for (int y = 1; y < sheet.Height; y++)
            Array.Copy(sheet.Data, 0, sheet.Data, y * stride, stride);
        int row = pixels.Width * 3;
        for (int y = 0; y < pixels.Height; y++)
            Array.Copy(pixels.Data, y * row, sheet.Data, (y + pad) * stride + pad * 3, row);
        return sheet;
    }

    public static DarkroomHdPlotData SampleHdCurve(DarkroomModeSettings settings, bool isMonochrome,
        int sampleCount = 128)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleCount, 2);
        var stock = DarkroomPaperCatalog.Resolve(settings.PaperStock, isMonochrome);
        int count = stock.IsMonochrome ? 1 : 3;
        var axis = new double[sampleCount];
        var density = new double[count][];
        var flashed = new double[count][];
        var matte = new double[count];
        var floor = new double[count];
        var white = new double[count];
        var dMax = new double[count];
        for (int i = 0; i < sampleCount; i++)
            axis[i] = DarkroomPaperCurve.Grey + DarkroomPaperCurve.L * (i / (sampleCount - 1d) - .5);
        for (int c = 0; c < count; c++)
        {
            var response = new PaperResponse(stock, settings, c);
            density[c] = Array.ConvertAll(axis, h => response.Density(h, exact: true, flash: false));
            flashed[c] = Array.ConvertAll(axis, h => response.Density(h, exact: true));
            matte[c] = -Math.Log10(response.MatteBlack);
            floor[c] = -Math.Log10(response.Reflectance(double.PositiveInfinity, exact: true));
            white[c] = response.White;
            dMax[c] = response.Density(double.PositiveInfinity, exact: true);
        }
        return new(axis, density, flashed, matte, white, dMax) { ActualFloorDensity = floor };
    }

    public static float[] PaperBaseDisplayRgb(DarkroomModeSettings settings, bool isMonochrome, ColorSpaceDef outputSpace)
    {
        var stock = DarkroomPaperCatalog.Resolve(settings.PaperStock, isMonochrome);
        var rgb = new float[3];
        for (int c = 0; c < 3; c++) rgb[c] = (float)new PaperResponse(stock, settings, c).White;
        DarkroomRenderer.Encode(rgb, outputSpace);
        return rgb;
    }

    /// <summary>Sample the cached film and its layout mask at the same pixel centres.</summary>
    public static RenderedFrame RenderPreparedTile(PreparedFilmFrame prepared, FrameParams cal,
        IColorManagementEngine cmm, (double X, double Y, double W, double H)? normalizedRoi = null, int maxLongEdge = 320)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLongEdge);
        var (x, y, w, h) = normalizedRoi ?? (0d, 0d, 1d, 1d);
        if (!(x >= 0 && y >= 0 && w > 0 && h > 0 && x + w <= 1 && y + h <= 1))
            throw new ArgumentOutOfRangeException(nameof(normalizedRoi));
        int left = (int)(x * prepared.Width), top = (int)(y * prepared.Height);
        int width = (int)Math.Ceiling((x + w) * prepared.Width) - left;
        int height = (int)Math.Ceiling((y + h) * prepared.Height) - top;
        double scale = Math.Min(1, (double)maxLongEdge / Math.Max(width, height));
        int tw = Math.Max(1, (int)Math.Round(width * scale)), th = Math.Max(1, (int)Math.Round(height * scale));
        if (tw == prepared.Width && th == prepared.Height)
            return Pipeline.RenderPreparedFilm(prepared, cal, ColorPipelineVersion.DiV3, cmm);

        var tile = new ImageBuffer(tw, th).InheritSourceFrom(prepared.Pixels);
        bool[]? mask = prepared.Fill is null ? null : new bool[tw * th];
        for (int row = 0; row < th; row++)
        {
            int sy = top + (int)((row + .5) * height / th);
            for (int col = 0; col < tw; col++)
            {
                int sx = left + (int)((col + .5) * width / tw);
                int src = sy * prepared.Width + sx, dest = row * tw + col;
                prepared.Density.Slice(src * 3, 3).CopyTo(tile.Data.AsSpan(dest * 3));
                if (mask != null) mask[dest] = prepared.FillMask[src];
            }
        }
        return Pipeline.RenderPreparedFilm(new(tile, mask, prepared.PipelineVersion), cal, ColorPipelineVersion.DiV3, cmm);
    }

    public static IReadOnlyList<DarkroomTestStripStep> BuildTestStripSteps(double baseExposureStops,
        int stepCount = 5, double stepStops = .25)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepCount);
        var steps = new DarkroomTestStripStep[stepCount];
        for (int i = 0; i < stepCount; i++)
        {
            double offset = (i - (stepCount - 1) * .5) * stepStops;
            double stops = baseExposureStops + offset;
            steps[i] = new(offset, stops, DarkroomEnlargerMath.Seconds(stops));
        }
        return steps;
    }

    public static IReadOnlyList<DarkroomRingAroundCandidate> BuildRingAroundCandidates(double[] centerLogExposure,
        double stepCc = 20)
    {
        DarkroomRingAroundCandidate Step(string label, double c, double m, double y) =>
            new(label, DarkroomEnlargerMath.ApplyFilterDeltaCc(centerLogExposure, c, m, y));
        return [new("0", [.. centerLogExposure]), Step("+Y", 0, 0, stepCc), Step("-Y", 0, 0, -stepCc),
            Step("+M", 0, stepCc, 0), Step("-M", 0, -stepCc, 0),
            Step("+C", stepCc, 0, 0), Step("-C", -stepCc, 0, 0)];
    }
}
