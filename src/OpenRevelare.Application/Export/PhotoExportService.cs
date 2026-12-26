using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Application;

public enum PhotoExportContainer { Tiff, Jpeg, Dng, Heic }

public sealed record PhotoExportRequest
{
    public required WorkingFrame Working { get; init; }
    public required FrameParams Parameters { get; init; }
    public required string OutputPath { get; init; }
    public required PhotoExportContainer Container { get; init; }
    public ColorPipelineVersion PipelineVersion { get; init; } = ColorPipelineVersion.ManagedV2;
    public TiffIO.CompressionMode TiffCompression { get; init; } = TiffIO.CompressionMode.Lzw;
    public int JpegQuality { get; init; } = 95;
    public int HeicQuality { get; init; } = 90;
    public bool HeicAdaptiveHdr { get; init; }
    public bool PhotoLabCompatibleDng { get; init; }
    public ColorSpaceDef? DngColorSpace { get; init; }
    public ColorSpaceDef? GainMapBaseSpace { get; init; }
    public bool ExportLinear { get; init; }
    public ExportProfilePolicy ProfilePolicy { get; init; } = ExportProfilePolicy.EmbedExact;
    public bool Downsample { get; init; }
    public int MaxLongEdge { get; init; } = 2048;
    public bool AllowUpscale { get; init; }
    public OutputSharpen.Level Sharpen { get; init; } = OutputSharpen.Level.None;
    public bool ApplySharpen { get; init; }
    public long? MaxFileBytes { get; init; }
    public string? Description { get; init; }
    public SourceExif? SourceExif { get; init; }
    public string? DngCameraModel { get; init; }

    /// <summary>A caller-owned render of the same source and effective parameters.</summary>
    public RenderedFrame? PreRenderedMaster { get; init; }

    /// <summary>Validates source stability at the render and write boundaries.</summary>
    public Action? VerifySourcesCurrent { get; init; }
}

public sealed record PhotoExportResult(RenderedFrame Master, RenderedFrame? SdrBase, JpegIO.JpegFit? Fit);

public static class PhotoExportService
{
    public static PhotoExportResult Export(
        PhotoExportRequest request, IColorManagementEngine colorManagement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(colorManagement);
        ct.ThrowIfCancellationRequested();

        FrameParams ep = request.Parameters;
        if (request.ExportLinear && ep.OutputIntent != OutputIntent.None)
        {
            ep = ep.Clone();
            ep.OutputIntent = OutputIntent.None;
        }

        if (request.Container == PhotoExportContainer.Heic)
            ValidateHeicIntent(ep, request.PipelineVersion);
        if (request.Container == PhotoExportContainer.Dng && request.PipelineVersion == ColorPipelineVersion.DiV3
            && !ep.IsPositiveFilm && ep.OutputIntent == OutputIntent.None)
            throw new ArgumentException("Cineon printing density requires a float32 TIFF handoff.");

        CheckSources(request.VerifySourcesCurrent, ct);
        if (request.Container == PhotoExportContainer.Dng)
        {
            ColorSpaceDef dngSpace = request.DngColorSpace ?? ep.ResolvedOutputSpace;
            RenderedFrame positive = Pipeline.RenderSdrRendition(
                request.Working, ep, request.PipelineVersion, colorManagement, dngSpace);
            ImageBuffer pixels = request.Downsample
                ? Resample.ToLongEdge(positive.Pixels, request.MaxLongEdge, request.AllowUpscale)
                : positive.Pixels;
            CheckSources(request.VerifySourcesCurrent, ct);
            LinearDng.Write(pixels, dngSpace, request.OutputPath, cameraModel: request.DngCameraModel,
                sourceExif: request.SourceExif, markOutputReferred: !request.PhotoLabCompatibleDng);
            return new PhotoExportResult(positive, null, null);
        }

        bool gainMapRequested = (request.Container == PhotoExportContainer.Jpeg
            || (request.Container == PhotoExportContainer.Heic && request.HeicAdaptiveHdr))
            && !request.ExportLinear && ep.OutputIntent != OutputIntent.None;
        ColorSpaceDef baseSpace = request.GainMapBaseSpace ?? ColorSpaces.Srgb;
        var (master, sdrBase) = RenderRenditions(request.Working, ep, request.PipelineVersion,
            colorManagement, gainMapRequested, baseSpace, request.PreRenderedMaster, request.VerifySourcesCurrent, ct);
        ct.ThrowIfCancellationRequested();

        if (sdrBase is null)
        {
            master = PrepareSingleRendition(master, request);
            CheckSources(request.VerifySourcesCurrent, ct);
            var fit = WriteSingleRendition(master, request.Container, request.OutputPath,
                request.TiffCompression, request.JpegQuality, request.HeicQuality, request.MaxFileBytes,
                request.Description, request.ProfilePolicy, request.SourceExif);
            return new PhotoExportResult(master, null, fit);
        }

        if (request.Downsample)
        {
            // Both layers must stay on the same output pixel grid.
            sdrBase = sdrBase.WithPixels(Resample.ToLongEdge(sdrBase.Pixels, request.MaxLongEdge, request.AllowUpscale));
            master = master.WithPixels(Resample.ToLongEdge(master.Pixels, request.MaxLongEdge, request.AllowUpscale));
        }
        CheckSources(request.VerifySourcesCurrent, ct);
        return new PhotoExportResult(master, sdrBase, WriteGainMap(master, sdrBase, baseSpace, ep.ResolvedOutputTarget, request));
    }

    internal static (RenderedFrame Master, RenderedFrame? SdrBase) RenderHeic(
        WorkingFrame working, FrameParams parameters, ColorPipelineVersion version,
        IColorManagementEngine colorManagement, bool adaptive, RenderedFrame? preRenderedMaster)
    {
        ValidateHeicIntent(parameters, version);
        return RenderRenditions(working, parameters, version, colorManagement, adaptive,
            ColorSpaces.Srgb, preRenderedMaster, null, default);
    }

    private static void ValidateHeicIntent(FrameParams parameters, ColorPipelineVersion version)
    {
        if (parameters.OutputIntent == OutputIntent.None)
            throw new ArgumentException(version == ColorPipelineVersion.DiV3 && !parameters.IsPositiveFilm
                ? "--intent none produces DI Cineon printing density log, which cannot be exported as HEIC."
                : "--intent none produces scene-linear ACEScg, which cannot be exported as HEIC.");
    }

    private static (RenderedFrame Master, RenderedFrame? SdrBase) RenderRenditions(
        WorkingFrame working, FrameParams ep, ColorPipelineVersion version, IColorManagementEngine colorManagement,
        bool gainMapRequested, ColorSpaceDef baseSpace, RenderedFrame? preRenderedMaster,
        Action? verifySourcesCurrent, CancellationToken ct)
    {
        // A display preview supplied alongside ExportLinear cannot stand in for a DI handoff.
        if (version == ColorPipelineVersion.DiV3 && preRenderedMaster is not null
            && (preRenderedMaster.Recipe.PipelineVersion != version ||
                preRenderedMaster.Recipe.OmitIccOnExport != (ep.OutputIntent == OutputIntent.None && !ep.IsPositiveFilm)))
            preRenderedMaster = null;

        if (gainMapRequested && version is (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3)
            && ep.ResolvedOutputTarget.IsExtended)
        {
            if (preRenderedMaster is null)
                return Pipeline.RenderHdrWithSdrBase(working, ep, version, colorManagement, baseSpace, ct);

            // The benchmark already supplied a master. The SDR rendition is already colour-matched.
            CheckSources(verifySourcesCurrent, ct);
            return (preRenderedMaster, Pipeline.RenderSdrRendition(working, ep, version, colorManagement, baseSpace));
        }

        var master = preRenderedMaster ?? Pipeline.Render(working, ep, version, colorManagement);
        if (!gainMapRequested || master.Encoding.Range != NumericRange.Extended)
            return (master, null);

        CheckSources(verifySourcesCurrent, ct);
        var template = Pipeline.Render(working, ep.SdrRendition(baseSpace, version), version, colorManagement);
        return (master, HdrGainMap.ColourMatchedSdrBase(template, master, baseSpace));
    }

    private static void CheckSources(Action? verifySourcesCurrent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        verifySourcesCurrent?.Invoke();
        ct.ThrowIfCancellationRequested();
    }

    private static RenderedFrame PrepareSingleRendition(RenderedFrame master, PhotoExportRequest request)
    {
        // Resize the finished render so Stage 1 still measures the original pixels.
        if (request.Downsample && request.ApplySharpen && request.Sharpen != OutputSharpen.Level.None)
            return master.WithPixels(OutputSharpen.ResizeAndApply(
                master.Pixels, request.MaxLongEdge, request.AllowUpscale, request.Sharpen));

        var output = request.Downsample
            ? master.WithPixels(Resample.ToLongEdge(master.Pixels, request.MaxLongEdge, request.AllowUpscale))
            : master;
        if (request.ApplySharpen)
        {
            if (ReferenceEquals(output, request.PreRenderedMaster) && request.Sharpen != OutputSharpen.Level.None)
            {
                // A benchmark render can still be held by the caller.
                var pixels = output.Pixels;
                output = output.WithPixels(
                    new ImageBuffer(pixels.Width, pixels.Height, (float[])pixels.Data.Clone()).InheritSourceFrom(pixels));
            }
            OutputSharpen.Apply(output.Pixels, request.Sharpen);
        }
        return output;
    }

    internal static JpegIO.JpegFit? WriteSingleRendition(
        RenderedFrame output, PhotoExportContainer container, string path,
        TiffIO.CompressionMode tiffCompression = TiffIO.CompressionMode.Lzw,
        int jpegQuality = 95, int heicQuality = 90, long? maxFileBytes = null, string? description = null,
        ExportProfilePolicy profilePolicy = ExportProfilePolicy.EmbedExact, SourceExif? sourceExif = null)
    {
        switch (container)
        {
            case PhotoExportContainer.Heic:
                return HeicIO.ExportHeic(output, path, heicQuality, maxFileBytes, sourceExif);
            case PhotoExportContainer.Jpeg:
                if (maxFileBytes is { } ceiling)
                    return JpegIO.ExportJpeg(output, path, jpegQuality, ceiling, description, profilePolicy, sourceExif);
                JpegIO.ExportJpeg(output, path, jpegQuality, description, profilePolicy, sourceExif);
                return null;
            case PhotoExportContainer.Tiff:
                TiffIO.ExportTiff(output, path, tiffCompression, description, profilePolicy, sourceExif);
                return null;
            default:
                throw new ArgumentOutOfRangeException(nameof(container), container, "Unsupported single-rendition container.");
        }
    }

    private static JpegIO.JpegFit? WriteGainMap(
        RenderedFrame master, RenderedFrame sdrBase, ColorSpaceDef baseSpace, OutputTarget target,
        PhotoExportRequest request)
    {
        if (request.Container == PhotoExportContainer.Heic)
            return HeicIO.ExportGainMapHeic(sdrBase, master, baseSpace, target, request.OutputPath,
                request.HeicQuality, request.MaxFileBytes, request.SourceExif);
        if (request.MaxFileBytes is { } ceiling)
            return JpegIO.ExportGainMapJpeg(sdrBase, master, baseSpace, target, request.OutputPath,
                request.JpegQuality, ceiling, request.Description, request.ProfilePolicy, request.SourceExif);

        JpegIO.ExportGainMapJpeg(sdrBase, master, baseSpace, target, request.OutputPath,
            request.JpegQuality, request.Description, request.ProfilePolicy, request.SourceExif);
        return null;
    }
}
