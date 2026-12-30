using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private readonly PreparedPreviewCache _preparedPreviews;
    private readonly FilmPreviewCache _filmPreviews;
    private readonly Func<long?> _previewAvailableBytes;
    private readonly PreviewWarmupCoordinator _previewWarmup;
    internal Task PreviewWarmupTask => _previewWarmup.CurrentTask;
    private readonly SemaphoreSlim _previewRenderLane = new(1, 1);

    private PreparedPreviewKey? PreparedKey(RollFrame? frame, SourceStamp? source, string? region, FrameParams p)
    {
        CalibrationSources.RequireCurrent(p);
        string? path = p.OutputIntent != OutputIntent.None && p.UsesCreativeLut(_colorPipelineVersion)
            ? p.CinemaDiSettings.DigitalCreativeLut : p.AllowsPrintLut(_colorPipelineVersion) ? p.PrintLut : null;
        PrintLuts.RequireCurrent(path);
        if (frame is null || source is null || region is null) return null;
        SourceStamp? lut = null;
        if (!string.IsNullOrWhiteSpace(path) && !PrintLuts.IsBuiltin(path))
        {
            lut = SourceStamp.TryCapture(path);
        }
        return new(frame, source, region, PreviewParametersKey.Render(p, _colorPipelineVersion), _colorPipelineVersion, lut);
    }

    private CachedPreviewData PrepareDisplayData(WorkingFrame source, FrameParams p,
        ColorPipelineVersion pipeline, CancellationToken ct, SourceStamp? sourceStamp = null, bool reuseFilm = false)
    {
        // Speculative neighbour preparation must not evict the foreground's normal/drag film
        // stages. It already stores its complete rendered result in the separate bounded cache.
        ct.ThrowIfCancellationRequested();
        RenderedFrame rendered = RenderTrace.Measure("preview.pipeline",
            () => reuseFilm && FilmPreviewCacheEnabled
                ? _filmPreviews.Render(source, p, pipeline, ColorManagement, ct, sourceStamp)
                : Pipeline.Render(source, p, pipeline, ColorManagement));
        return PrepareRenderedData(rendered, p, ct);
    }

    private CachedPreviewData PrepareRenderedData(RenderedFrame rendered, FrameParams p, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        PresentationScene scene = RenderTrace.Measure("preview.scene", () => ConvertPreviewScene(rendered));
        ct.ThrowIfCancellationRequested();
        HistogramData histogram = RenderTrace.Measure("preview.histogram", () =>
            HistogramData.FromFrame(rendered, p.ResolvedOutputTarget.HighlightHeadroom));
        return new(rendered, scene, histogram);
    }

    private static readonly bool FilmPreviewCacheEnabled = Environment.GetEnvironmentVariable("OPENREVELARE_FILM_CACHE") != "0";
    private bool MayWarmPreview => !_disposed && !_interacting && !_showingNegative && !_showingBeforeEdits && !ShowLogView
        && !_cropEditing && !RollAnalysisPending && !ShowProgress && _paramsLoaded;

    private void SchedulePreviewWarmup() => _previewWarmup.Schedule();

    private PreviewWarmupCoordinator.Request? PreviewNeighbour(RollFrame frame)
    {
        var margin = SplitCropOf(frame);
        string region = PreviewKey(frame.Path, margin);
        // Never launch a RAW decode for speculative work or wait behind import jobs.
        if (_previews.Get(region) is not { Source: { } stamp } entry) return null;
        var p = ForRegion(frame.Params.Clone(), frame, margin);
        return PreparedKey(frame, stamp, region, p) is { } key ? new(key, entry.Working, p) : null;
    }
}
