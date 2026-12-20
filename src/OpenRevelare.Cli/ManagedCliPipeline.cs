using OpenRevelare.Application;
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
        => PhotoExportService.RenderHeic(source, parameters, PipelineVersion, colorManagement, adaptive, benchmarkMaster);

    internal static PhotoExportResult Export(
        PhotoExportRequest request, IColorManagementEngine colorManagement, CancellationToken ct = default)
        => PhotoExportService.Export(request with { PipelineVersion = PipelineVersion }, colorManagement, ct);

    internal static void ExportJpeg(
        RenderedFrame frame,
        string path,
        int quality,
        string? description = null, SourceExif? sourceExif = null)
        => PhotoExportService.WriteSingleRendition(frame, PhotoExportContainer.Jpeg, path,
            jpegQuality: quality, description: description, sourceExif: sourceExif);

    internal static void ExportTiff(
        RenderedFrame frame,
        string path,
        TiffIO.CompressionMode compression,
        string? description = null, SourceExif? sourceExif = null)
        => PhotoExportService.WriteSingleRendition(frame, PhotoExportContainer.Tiff, path,
            tiffCompression: compression, description: description, sourceExif: sourceExif);
}
