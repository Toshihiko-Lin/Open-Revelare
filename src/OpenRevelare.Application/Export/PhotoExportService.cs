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
    public ExportDeliveryIntent? DeliveryIntent { get; init; }
    public bool IncludeDarkroomPaperBorder { get; init; } = true;
    public bool IncludeDiPrintGradeInHandoff { get; init; } = true;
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

        var intent = ResolveDeliveryIntent(request);
        var ep = EffectiveFrameParameters.Resolve(request.Parameters, request.PipelineVersion);
        if (request.DeliveryIntent == ExportDeliveryIntent.Finished) ep.OutputIntent = OutputIntent.Basic;
        else if (request.ExportLinear) ep.OutputIntent = OutputIntent.None;
        CheckSources(request.VerifySourcesCurrent, ct);
        if (intent != ExportDeliveryIntent.Finished)
            return ExportHandoff(request, ep, intent, colorManagement, ct);

        void VerifyBeforeWriting()
        {
            CheckSources(request.VerifySourcesCurrent, ct);
            if (ep.OutputIntent == OutputIntent.None) return;
            var di = ep.CinemaDiSettings;
            bool creative = ep.UsesCreativeLut(request.PipelineVersion);
            string? expected = creative ? di.DigitalCreativeContract!.FileSha256 :
                ep.AllowsPrintLut(request.PipelineVersion) ? di.ExternalContract?.FileSha256 : null;
            if (expected == null) return;
            // The filesystem timestamp can survive an in-place replace. Verify the
            // bytes once at delivery, without reparsing the cube for every preview.
            using var stream = File.OpenRead(creative ? di.DigitalCreativeLut : ep.PrintLut);
            var digest = System.Security.Cryptography.SHA256.HashData(stream);
            if (!Convert.ToHexString(digest).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException("LUT changed during export. Relink the file and try again.");
            ct.ThrowIfCancellationRequested();
        }

        if (request.Container == PhotoExportContainer.Heic)
            ValidateHeicIntent(ep, request.PipelineVersion);
        if (ep.OutputIntent != OutputIntent.None && ExportDependencyCheck.RequiresPrintLut(ep, request.PipelineVersion, intent)
            && request.PipelineVersion != ColorPipelineVersion.LegacyV1)
            _ = ColorPipeline.PrintLutFor(ep, ep.ResolvedOutputTarget, request.PipelineVersion);
        if (request.Container == PhotoExportContainer.Dng)
        {
            ColorSpaceDef dngSpace = request.DngColorSpace ?? ep.ResolvedOutputSpace;
            RenderedFrame positive = Pipeline.RenderSdrRendition(
                request.Working, ep, request.PipelineVersion, colorManagement, dngSpace);
            ImageBuffer pixels = request.Downsample
                ? Resample.ToLongEdge(positive.Pixels, request.MaxLongEdge, request.AllowUpscale)
                : positive.Pixels;
            VerifyBeforeWriting();
            LinearDng.Write(pixels, dngSpace, request.OutputPath, cameraModel: request.DngCameraModel,
                sourceExif: request.SourceExif, markOutputReferred: !request.PhotoLabCompatibleDng);
            return new PhotoExportResult(positive, null, null);
        }

        bool gainMapRequested = (request.Container == PhotoExportContainer.Jpeg
            || (request.Container == PhotoExportContainer.Heic && request.HeicAdaptiveHdr))
            && ep.OutputIntent != OutputIntent.None;
        ColorSpaceDef baseSpace = request.GainMapBaseSpace ?? ColorSpaces.Srgb;
        var (master, sdrBase) = RenderRenditions(request.Working, ep, request.PipelineVersion,
            colorManagement, gainMapRequested, baseSpace, request.PreRenderedMaster, request.VerifySourcesCurrent, ct);
        ct.ThrowIfCancellationRequested();

        if (sdrBase is null)
        {
            master = PrepareSingleRendition(master, request);
            if (request.IncludeDarkroomPaperBorder && ep.RenderWorkflow == RenderWorkflowMode.Darkroom &&
                ep.OutputIntent != OutputIntent.None && ep.DarkroomSettings.PaperBorderPercent > 0)
                master = master.WithPaperBorder(DarkroomPreviewHelpers.ApplyPaperBorder(master.Pixels,
                    ep.DarkroomSettings, ep.Monochrome, ep.ResolvedOutputSpace, ep.DarkroomSettings.PaperBorderPercent));
            VerifyBeforeWriting();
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
        VerifyBeforeWriting();
        return new PhotoExportResult(master, sdrBase, WriteGainMap(master, sdrBase, baseSpace, ep.ResolvedOutputTarget, request));
    }

    public static ExportDeliveryIntent ResolveDeliveryIntent(PhotoExportRequest request)
    {
        var p = request.Parameters;
        bool negative = request.PipelineVersion == ColorPipelineVersion.DiV3 && !p.IsPositiveFilm;
        var intent = request.DeliveryIntent ?? (!negative || (!request.ExportLinear && p.OutputIntent != OutputIntent.None)
            ? ExportDeliveryIntent.Finished
            : request.IncludeDiPrintGradeInHandoff && p.RenderWorkflow == RenderWorkflowMode.CinemaDi
                ? ExportDeliveryIntent.CineonGraded : ExportDeliveryIntent.CineonBase);
        if (!Enum.IsDefined(intent)) throw new ArgumentOutOfRangeException(nameof(request.DeliveryIntent));
        if (intent == ExportDeliveryIntent.Finished) return intent;
        if (!negative) throw new ArgumentException("Scientific delivery requires a DiV3 negative.");
        if (intent == ExportDeliveryIntent.SceneLinearDng)
        {
            if (request.Container != PhotoExportContainer.Dng)
                throw new ArgumentException("Scene-linear DNG requires a DNG container.");
        }
        else
        {
            if (request.Container != PhotoExportContainer.Tiff)
                throw new ArgumentException("--intent none produces DI Cineon printing density log and requires a float32 TIFF handoff.");
            if (intent == ExportDeliveryIntent.CineonGraded && p.RenderWorkflow != RenderWorkflowMode.CinemaDi)
                throw new ArgumentException("A graded Cineon handoff requires Cinema DI.");
        }
        return intent;
    }

    private static PhotoExportResult ExportHandoff(PhotoExportRequest request, FrameParams ep,
        ExportDeliveryIntent intent, IColorManagementEngine cmm, CancellationToken ct)
    {
        bool scene = intent == ExportDeliveryIntent.SceneLinearDng;
        var signal = scene ? RenderSignalKind.ReconstructedSceneLinear : RenderSignalKind.CineonPrintingDensityLog;
        var master = request.PreRenderedMaster;
        if (master is null || master.Recipe.PipelineVersion != request.PipelineVersion ||
            master.Recipe.SignalKind != signal || master.Recipe.OmitIccOnExport != !scene ||
            master.Recipe.DeliveryIntent != intent || master.Encoding.Range != NumericRange.Extended)
            master = Pipeline.RenderForDelivery(request.Working, ep, request.PipelineVersion, cmm, intent);
        if (request.Downsample)
            master = master.WithPixels(Resample.ToLongEdge(master.Pixels, request.MaxLongEdge, request.AllowUpscale));
        CheckSources(request.VerifySourcesCurrent, ct);
        if (scene)
        {
            ep.RenderWorkflow = RenderWorkflowMode.Modern;
            ep.ModernSettings = new();
            ep.OutputIntent = OutputIntent.Basic;
            ep.HdrPeakNits = 0;
            ep.OutputSpace = ColorSpaces.Srgb.Name;
            var preview = Pipeline.RenderSdrRendition(request.Working, ep, request.PipelineVersion, cmm);
            CheckSources(request.VerifySourcesCurrent, ct);
            LinearDng.WriteSceneLinear(master.Pixels, preview.Pixels, ColorPipeline.Working, ColorSpaces.Srgb,
                request.OutputPath, request.DngCameraModel, request.SourceExif);
        }
        else
            TiffIO.ExportTiff(master, request.OutputPath, request.TiffCompression, request.Description,
                request.ProfilePolicy, request.SourceExif);
        return new PhotoExportResult(master, null, null);
    }

    internal static (RenderedFrame Master, RenderedFrame? SdrBase) RenderHeic(
        WorkingFrame working, FrameParams parameters, ColorPipelineVersion version,
        IColorManagementEngine colorManagement, bool adaptive, RenderedFrame? preRenderedMaster)
    {
        parameters = EffectiveFrameParameters.Resolve(parameters, version);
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
        var signal = ep.OutputIntent == OutputIntent.None
            ? version == ColorPipelineVersion.DiV3 ? RenderSignalKind.PositiveSceneLinear : RenderSignalKind.LegacyOrAssumedWorking
            : version != ColorPipelineVersion.LegacyV1 && ep.ResolvedOutputTarget.IsExtended
                ? RenderSignalKind.ExtendedLinearCarrier : RenderSignalKind.DisplayReferred;
        if (preRenderedMaster is not null && (preRenderedMaster.Recipe.PipelineVersion != version ||
            preRenderedMaster.Recipe.DeliveryIntent != ExportDeliveryIntent.Finished ||
            preRenderedMaster.Recipe.OmitIccOnExport || preRenderedMaster.Recipe.SignalKind != signal))
            preRenderedMaster = null;

        if (preRenderedMaster?.CinemaStamp is { } stamp)
        {
            var plan = EffectiveFrameParameters.ResolvePlan(ep, version);
            if (stamp.Matches(working, plan, preRenderedMaster))
            {
                if (!gainMapRequested || !ep.ResolvedOutputTarget.IsExtended) return (preRenderedMaster, null);
                CheckSources(verifySourcesCurrent, ct);
                return Pipeline.RenderHdrWithSdrBase(working, plan, colorManagement, baseSpace, ct, preRenderedMaster);
            }
            preRenderedMaster = null;
        }

        if (gainMapRequested && version is (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3)
            && ep.ResolvedOutputTarget.IsExtended)
        {
            CheckSources(verifySourcesCurrent, ct);
            var pair = Pipeline.RenderHdrWithSdrBase(working, ep, version, colorManagement, baseSpace, ct);
            return (Verified(pair.Master), pair.SdrBase);
        }

        // Unstamped frames can originate outside this pipeline and their buffers are mutable.
        // Verify the complete image and recipe, including the effective LUT revision, before reuse.
        RenderedFrame Verified(RenderedFrame expected) =>
            preRenderedMaster is { } candidate && candidate.Recipe == expected.Recipe &&
            candidate.Encoding == expected.Encoding && candidate.Pixels.Width == expected.Pixels.Width &&
            candidate.Pixels.Height == expected.Pixels.Height &&
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(candidate.Pixels.Data.AsSpan())
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.Pixels.Data.AsSpan()))
                ? candidate : expected;

        var master = Verified(Pipeline.Render(working, ep, version, colorManagement));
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
