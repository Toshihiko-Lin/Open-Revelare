using Avalonia.Media.Imaging;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

/// <summary>Debounce the visible stock gallery and share one physical preparation across stocks.</summary>
internal sealed class CinemaGalleryCoordinator(Lazy<IColorManagementEngine> colorManagement,
    Func<RenderedFrame, Bitmap> buildBitmap, Func<string, LutOutputEncoding> prefillOutput,
    Func<WorkingFrame, bool> canPublish, Action previewsChanged) : IDisposable
{
    private bool _disposed;
    private sealed record GalleryKey(WorkingFrame Source, RollFrame? Frame, RenderCacheKey Grade, string Paths);
    private GalleryKey? _galleryKey;
    private CancellationTokenSource? _galleryRender;
    internal Task CurrentTask { get; private set; } = Task.CompletedTask;
    internal Bitmap?[] Previews { get; private set; } = [];

    private void ReplaceGallery(Bitmap?[] images)
    {
        var previous = Previews;
        Previews = images;
        try { previewsChanged(); }
        finally { foreach (var image in previous) image?.Dispose(); }
    }

    internal bool IsVisible { get; private set; } = true;

    internal void SetVisible(bool visible)
    {
        IsVisible = visible;
        if (!visible) Pause();
    }

    internal void Pause()
    {
        if (_galleryRender is null) return;
        _galleryRender.Cancel();
        _galleryRender = null;
        _galleryKey = null; // the cancelled key never reached the screen
    }

    internal void Clear()
    {
        Pause();
        _galleryKey = null;
        if (Previews.Length != 0) ReplaceGallery([]);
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

    internal void Schedule(WorkingFrame source, RollFrame? frame, FrameParams p,
        ColorPipelineVersion version, IReadOnlyList<string> paths, int custom)
    {
        if (_disposed || !IsVisible) return;
        var key = new GalleryKey(source, frame, PreviewParametersKey.Render(p, version), string.Join(char.MinValue, paths));
        if (_galleryKey == key) return;
        if (_galleryKey?.Source != source || _galleryKey.Paths != key.Paths) Clear();
        _galleryRender?.Cancel();
        _galleryKey = key;
        _galleryRender = new CancellationTokenSource();
        CurrentTask = RenderGalleryAsync(source, p, version, paths.Take(paths.Count - 1).ToArray(), custom, _galleryRender);
    }

    private async Task RenderGalleryAsync(WorkingFrame source, FrameParams p, ColorPipelineVersion version,
        string[] paths, int custom, CancellationTokenSource generation)
    {
        var token = generation.Token;
        Bitmap?[] images = [];
        try
        {
            await Task.Delay(70, token);
            images = new Bitmap?[paths.Length];
            await Task.Run(() =>
            {
                var tile = source.WithPixels(Resample.ToLongEdge(source.Pixels, 160, allowUpscale: false));
                var grade = EffectiveFrameParameters.Resolve(
                    ThumbnailRenderer.ForSize(p, tile.Pixels.Width, tile.Pixels.Height), version);
                token.ThrowIfCancellationRequested();
                var film = Pipeline.PrepareFilm(tile, grade, version);
                string declared = p.PrintLutOutput;
                for (int i = 0; i < paths.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        grade.PrintLut = paths[i];
                        if (i != 0 && PrintLuts.Resolve(paths[i]) is null) continue;
                        grade.PrintLutOutput = i == 0 ? string.Empty : i == custom ? declared : prefillOutput(paths[i]).ToString();
                        images[i] = buildBitmap(RenderStock(film, grade, version, colorManagement.Value));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                    {
                        System.Diagnostics.Debug.WriteLine($"LUT preview unavailable for {paths[i]}: {ex}");
                    }
                }
            }, token);
            if (_galleryRender != generation || token.IsCancellationRequested ||
                !IsVisible || !canPublish(source)) return;
            var completed = images;
            images = [];
            ReplaceGallery(completed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_galleryRender == generation)
            {
                _galleryKey = null;
                System.Diagnostics.Debug.WriteLine($"Stock gallery unavailable: {ex}");
            }
        }
        finally
        {
            foreach (var image in images) image?.Dispose();
            if (_galleryRender == generation) _galleryRender = null;
            generation.Dispose();
        }
    }

    // Same master/template contract as Pipeline.RenderSdrRendition. Both finishes
    // must leave the shared preparation intact for the next stock.
    internal static RenderedFrame RenderStock(PreparedFilmFrame film, FrameParams grade,
        ColorPipelineVersion version, IColorManagementEngine cmm)
    {
        var master = Pipeline.RenderPreparedFilm(film, grade, version, cmm);
        if (master.Encoding.Range != NumericRange.Extended ||
            (version == ColorPipelineVersion.DiV3 && grade.OutputIntent == OutputIntent.None)) return master;
        var template = Pipeline.RenderPreparedFilm(film, grade.SdrRendition(ColorSpaces.Srgb, version), version, cmm);
        return HdrGainMap.ColourMatchedSdrBase(template, master, ColorSpaces.Srgb);
    }

    public void Dispose()
    {
        _disposed = true;
        Clear();
    }
}
