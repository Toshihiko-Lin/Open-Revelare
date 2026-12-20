using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

/// <summary>
/// Testable static seam for the CLI's normal image route. Every operation delegates to the same
/// typed managed-v2 boundaries used by other front ends; the caller owns the one process-scoped
/// <see cref="IColorManagementEngine"/> and must dispose it.
/// </summary>
internal static class ManagedCliPipeline
{
    internal const ColorPipelineVersion PipelineVersion = ColorPipelineVersion.ManagedV2;

    internal static WorkingFrame LoadWorking(
        string path,
        TiffInputAssumption tiffInputAssumption,
        IColorManagementEngine colorManagement)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(colorManagement);

        if (!RawDecode.IsRawExtension(path))
        {
            return RasterInput.LoadWorkingFrame(
                path,
                tiffInputAssumption,
                PipelineVersion,
                colorManagement);
        }

        return RawDecode.DecodeRawWorking(
            path,
            RawDecode.RawBackend.LibRaw,
            RawDecode.FbddMode.Off,
            out _);
    }

    internal static RenderedFrame Render(
        WorkingFrame source,
        FrameParams parameters,
        IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(colorManagement);
        return OpenRevelare.Core.Pipeline.Render(
            source,
            parameters,
            PipelineVersion,
            colorManagement);
    }

    internal static (RenderedFrame Master, RenderedFrame? SdrBase) RenderHeic(
        WorkingFrame source,
        FrameParams parameters,
        IColorManagementEngine colorManagement,
        bool adaptive,
        RenderedFrame? benchmarkMaster = null)
    {
        if (parameters.OutputIntent == OutputIntent.None)
            throw new ArgumentException("--intent none produces scene-linear ACEScg, which cannot be exported as HEIC.");

        if (!adaptive || !parameters.ResolvedOutputTarget.IsExtended)
            return (benchmarkMaster ?? Render(source, parameters, colorManagement), null);

        if (benchmarkMaster is null)
            return Pipeline.RenderHdrWithSdrBase(source, parameters, colorManagement, ColorSpaces.Srgb);

        // The benchmark already rendered the master. The SDR rendition is colour-matched.
        return (benchmarkMaster, Pipeline.RenderSdrRendition(
            source, parameters, PipelineVersion, colorManagement, ColorSpaces.Srgb));
    }

    internal static void ExportJpeg(
        RenderedFrame frame,
        string path,
        int quality,
        string? description = null, SourceExif? sourceExif = null)
    {
        // The typed exporter rejects scene-linear frames instead of silently clipping and
        // labelling them sRGB. Exact ICC embedding is the only normal CLI policy.
        JpegIO.ExportJpeg(
            frame,
            path,
            quality,
            description,
            ExportProfilePolicy.EmbedExact, sourceExif);
    }

    internal static void ExportTiff(
        RenderedFrame frame,
        string path,
        TiffIO.CompressionMode compression,
        string? description = null, SourceExif? sourceExif = null)
    {
        TiffIO.ExportTiff(
            frame,
            path,
            compression,
            description,
            ExportProfilePolicy.EmbedExact, sourceExif);
    }
}
