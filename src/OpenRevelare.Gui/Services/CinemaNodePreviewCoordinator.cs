using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Services;

/// <summary>Renders the visible serial graph from one thumbnail-sized film preparation.</summary>
internal sealed class CinemaNodePreviewCoordinator(Lazy<IColorManagementEngine> colorManagement,
    Func<RenderedFrame, Bitmap> buildBitmap, Func<WorkingFrame, bool> canPublish,
    Action previewsChanged) : IDisposable
{
    private sealed record NodePreviewKey(WorkingFrame Source, RollFrame? Frame, RenderCacheKey Grade,
        CinemaDiBypassState Bypass);

    private NodePreviewKey? _publishedKey;
    private NodePreviewKey? _pendingKey;
    private CancellationTokenSource? _render;
    private bool _disposed;

    internal Bitmap?[] Previews { get; private set; } = new Bitmap?[4];
    internal bool IsVisible { get; private set; }
    private Task CurrentTask { get; set; } = Task.CompletedTask;

    internal void SetVisible(bool visible)
    {
        IsVisible = visible;
        if (!visible) Pause();
    }

    internal void Pause()
    {
        _render?.Cancel();
        _render = null;
        _pendingKey = null;
    }

    internal void Clear()
    {
        Pause();
        if (_publishedKey is null) return;
        _publishedKey = null;
        ReplacePreviews(new Bitmap?[4]);
    }

    internal void Schedule(WorkingFrame source, RollFrame? frame, FrameParams previewParams,
        CinemaDiBypassState bypass, ColorPipelineVersion version)
    {
        if (_disposed || !IsVisible) return;
        var key = new NodePreviewKey(source, frame, PreviewParametersKey.Render(previewParams, version), bypass);
        if (_pendingKey == key) return;
        Pause();
        if (_publishedKey == key) return;
        var generation = new CancellationTokenSource();
        _render = generation;
        _pendingKey = key;
        CurrentTask = RenderAsync(key, previewParams, version, generation);
    }

    internal async Task EnsureForTestAsync()
    {
        Task pending;
        do
        {
            pending = CurrentTask;
            await pending;
        } while (pending != CurrentTask);
    }

    private async Task RenderAsync(NodePreviewKey key, FrameParams p, ColorPipelineVersion version,
        CancellationTokenSource generation)
    {
        var token = generation.Token;
        var images = new Bitmap?[4];
        bool published = false;
        try
        {
            await Task.Delay(70, token);
            await Task.Run(() =>
            {
                var source = key.Source;
                var tile = source.WithPixels(Resample.ToLongEdge(source.Pixels, 180, allowUpscale: false));
                var grade = EffectiveFrameParameters.Resolve(
                    ThumbnailRenderer.ForSize(p, tile.Pixels.Width, tile.Pixels.Height), version);
                token.ThrowIfCancellationRequested();
                var film = Pipeline.PrepareFilm(tile, grade, version);
                images[(int)DiNodeId.FilmCal] = buildBitmap(CineonMonitorPreview.Render(film, null, version, token).Frame);
                images[(int)DiNodeId.PrinterLights] = buildBitmap(CineonMonitorPreview.Render(film,
                    key.Bypass.Lights ? null : grade, version, token).Frame);
                token.ThrowIfCancellationRequested();
                var cmm = colorManagement.Value;
                images[(int)DiNodeId.PrintFilm] = buildBitmap(CinemaGalleryCoordinator.RenderStock(film,
                    (key.Bypass with { Trim = true }).ApplyPreviewBypass(grade), version, cmm));
                token.ThrowIfCancellationRequested();
                images[(int)DiNodeId.OutputTrim] = buildBitmap(CinemaGalleryCoordinator.RenderStock(film,
                    key.Bypass.ApplyPreviewBypass(grade), version, cmm));
            }, token);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_render != generation || token.IsCancellationRequested || !IsVisible || !canPublish(key.Source)) return;
                _publishedKey = key;
                published = true;
                ReplacePreviews(images);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Cinema node previews unavailable: {ex}");
        }
        finally
        {
            if (!published) foreach (var image in images) image?.Dispose();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_render == generation)
                {
                    _render = null;
                    _pendingKey = null;
                }
                generation.Dispose();
            });
        }
    }

    private void ReplacePreviews(Bitmap?[] images)
    {
        var previous = Previews;
        Previews = images;
        try { previewsChanged(); }
        finally { foreach (var image in previous) image?.Dispose(); }
    }

    public void Dispose()
    {
        _disposed = true;
        Clear();
    }
}
