using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

/// <summary>
/// Testable static seam for the CLI's normal image route. Every operation delegates to the same
/// typed managed boundaries used by other front ends; the caller owns the one process-scoped
/// <see cref="IColorManagementEngine"/> and must dispose it.
/// </summary>
internal static class ManagedCliPipeline
{
    internal const ColorPipelineVersion PipelineVersion = ColorPipelineVersion.DiV3;

    internal static WorkingFrame LoadWorking(
        string path,
        TiffInputAssumption tiffInputAssumption,
        IColorManagementEngine colorManagement,
        ColorPipelineVersion version = PipelineVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(colorManagement);

        if (!RawDecode.IsRawExtension(path))
        {
            return RasterInput.LoadWorkingFrame(
                path,
                tiffInputAssumption,
                version,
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
        IColorManagementEngine colorManagement,
        ColorPipelineVersion version = PipelineVersion,
        ExportDeliveryIntent? deliveryIntent = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (deliveryIntent is { } intent)
            return Pipeline.RenderForDelivery(source, parameters, version, colorManagement, intent);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(colorManagement);
        return OpenRevelare.Core.Pipeline.Render(
            source,
            parameters,
            version,
            colorManagement);
    }

    internal static (RenderedFrame Master, RenderedFrame? SdrBase) RenderHeic(
        WorkingFrame source,
        FrameParams parameters,
        IColorManagementEngine colorManagement,
        bool adaptive,
        RenderedFrame? benchmarkMaster = null,
        ColorPipelineVersion version = PipelineVersion)
        => PhotoExportService.RenderHeic(source, parameters, version, colorManagement, adaptive, benchmarkMaster);

    internal static PhotoExportResult Export(
        PhotoExportRequest request, IColorManagementEngine colorManagement, CancellationToken ct = default,
        ColorPipelineVersion version = PipelineVersion)
        => PhotoExportService.Export(request with { PipelineVersion = version }, colorManagement, ct);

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
