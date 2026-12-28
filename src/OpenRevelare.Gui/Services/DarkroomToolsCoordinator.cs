using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Services;

/// <summary>Coalesce proof requests and publish only complete batches for the current negative.</summary>
internal sealed class DarkroomToolsCoordinator(FilmPreviewCache filmPreviews,
    Lazy<IColorManagementEngine> colorManagement, Func<WorkingFrame, bool> isCurrent,
    Action<Bitmap?> retire, Action stepsChanged, Action<Exception> reportFailure) : IDisposable
{
    private bool _disposed;
    internal WallCollection<DarkroomRingAroundTileVm> RingAroundTiles { get; } = [];
    internal WallCollection<DarkroomStripTileVm> TestStripTiles { get; } = [];
    internal WallCollection<DarkroomStripTileVm> GradeStripTiles { get; } = [];
    internal static string GradeLabel(double grade) => grade == -1 ? "00" : FormattableString.Invariant($"{grade:0.#}");

    internal enum ProofTool { Ring, Test, Grade }
    private sealed record TileKey(WorkingFrame Source, SourceStamp? Stamp,
        (double X, double Y, double W, double H)? Roi, ProofTool Tool, RenderCacheKey Render,
        double RingStep, int StepCount, double StepStops, bool SameRoi, double PaperGrade);
    private TileKey? _lastTileKey, _pendingTileKey;
    private CancellationTokenSource? _generation;
    internal Task CurrentTask { get; private set; } = Task.CompletedTask;
    internal Action<WriteableBitmap>? TileRenderedForTest { get; set; }

    internal void Cancel()
    {
        _generation?.Cancel();
        _generation = null;
        _pendingTileKey = null;
    }

    internal void ClearRing()
    {
        if (_lastTileKey?.Tool == ProofTool.Ring) _lastTileKey = null;
        foreach (var tile in RingAroundTiles) retire(tile.Thumbnail);
        RingAroundTiles.Clear();
    }

    internal void ClearStrip(ObservableCollection<DarkroomStripTileVm> strip)
    {
        if (_lastTileKey?.Tool == (strip == TestStripTiles ? ProofTool.Test : ProofTool.Grade)) _lastTileKey = null;
        foreach (var tile in strip) retire(tile.Thumbnail);
        strip.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cancel();
        ClearRing();
        ClearStrip(TestStripTiles);
        ClearStrip(GradeStripTiles);
    }

    internal void Schedule(WorkingFrame source, SourceStamp? stamp, FrameParams p, ColorPipelineVersion pipeline,
        (double X, double Y, double W, double H)? roi, ProofTool tool, double ringStep, int stepCount,
        double stepStops, bool sameRoi, double paperGrade)
    {
        if (_disposed) return;
        p.HdrPeakNits = 0;
        var key = new TileKey(source, stamp, roi, tool, PreviewParametersKey.Render(p, pipeline),
            ringStep, stepCount, stepStops, sameRoi, paperGrade);
        if (_pendingTileKey == key) return;
        Cancel();
        if (_lastTileKey == key) return;
        _pendingTileKey = key;
        _generation = new();
        CurrentTask = RenderDarkroomToolsAsync(key, p.Clone(), _generation);
    }

    private async Task RenderDarkroomToolsAsync(TileKey key, FrameParams p, CancellationTokenSource generation)
    {
        var ct = generation.Token;
        var ring = new List<DarkroomRingAroundTileVm>();
        var strip = new List<DarkroomStripTileVm>();
        bool published = false;
        try
        {
            await Task.Delay(50, ct);
            await Task.Run(() => RenderDarkroomTiles(key, p, ring, strip, ct), ct);
            ct.ThrowIfCancellationRequested();
            void Publish()
            {
                if (_disposed || generation != _generation || ct.IsCancellationRequested ||
                    !isCurrent(key.Source) || key.Stamp is { IsCurrent: false }) return;
                _lastTileKey = key;
                published = true;
                if (key.Tool == ProofTool.Ring)
                {
                    foreach (var tile in RingAroundTiles) retire(tile.Thumbnail);
                    RingAroundTiles.Replace(ring);
                }
                else
                {
                    var target = key.Tool == ProofTool.Test ? TestStripTiles : GradeStripTiles;
                    foreach (var tile in target) retire(tile.Thumbnail);
                    target.Replace(strip);
                    if (key.Tool == ProofTool.Test) stepsChanged();
                }
            }
            if (Dispatcher.UIThread.CheckAccess()) Publish();
            else await Dispatcher.UIThread.InvokeAsync(Publish);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!_disposed && generation == _generation) reportFailure(ex); }
        finally
        {
            if (!published)
            {
                foreach (var tile in ring) tile.Thumbnail?.Dispose();
                foreach (var tile in strip) tile.Thumbnail.Dispose();
            }
            if (_generation == generation)
            {
                _generation = null;
                _pendingTileKey = null;
            }
            generation.Dispose();
        }
    }

    private void RenderDarkroomTiles(TileKey key, FrameParams p, List<DarkroomRingAroundTileVm> ring,
        List<DarkroomStripTileVm> strip, CancellationToken ct)
    {
        var film = filmPreviews.GetOrPrepareFilm(key.Source, p, key.Render.Film.Version, ct, key.Stamp)!;
        p.OutputSpace = "sRGB";
        WriteableBitmap Tile((double X, double Y, double W, double H)? roi)
        {
            ct.ThrowIfCancellationRequested();
            var rendered = DarkroomPreviewHelpers.RenderPreparedTile(film, p, colorManagement.Value, roi, 160);
            ct.ThrowIfCancellationRequested();
            return BitmapConvert.ToBitmap(rendered.Pixels);
        }

        var center = p.DarkroomSettings.EnlargerLogExposure;
        if (key.Tool == ProofTool.Ring)
        {
            foreach (var candidate in DarkroomPreviewHelpers.BuildRingAroundCandidates(center, key.RingStep))
            {
                p.DarkroomSettings.EnlargerLogExposure = candidate.EnlargerLogExposure;
                ring.Add(new(candidate.Label, candidate.EnlargerLogExposure, Tile(key.Roi), candidate.Label == "0"));
                TileRenderedForTest?.Invoke(ring[^1].Thumbnail!);
            }
        }
        else if (key.Tool == ProofTool.Test)
        {
            var head = DarkroomEnlargerMath.ToSubtractiveYmc(center);
            var steps = DarkroomPreviewHelpers.BuildTestStripSteps(head.ExposureStops, key.StepCount, key.StepStops);
            var (x, y, w, h) = key.Roi ?? (0d, 0d, 1d, 1d);
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var roi = key.SameRoi ? key.Roi ?? (.32, .15, .36, .7)
                    : (x + i * w / steps.Count, y, Math.Min(w / steps.Count, 1 - (x + i * w / steps.Count)), h);
                p.DarkroomSettings.EnlargerLogExposure = DarkroomEnlargerMath.FromSubtractiveYmc(
                    step.ExposureStops, head.YellowCc, head.MagentaCc, head.CyanCc);
                string offset = step.OffsetStops == 0 ? Loc.T("当前")
                    : FormattableString.Invariant($"{step.OffsetStops:+0.##;-0.##}").Replace("0.5", "½").Replace("0.25", "¼").Replace("0.75", "¾");
                var label = FormattableString.Invariant($"{offset}{Environment.NewLine}{step.TimerSeconds:0.0} s");
                strip.Add(new(label, Tile(roi), step.OffsetStops == 0, step));
                TileRenderedForTest?.Invoke(strip[^1].Thumbnail);
            }
        }
        else
        {
            for (int grade = -1; grade <= 5; grade++)
            {
                p.DarkroomSettings.PaperGrade = grade;
                strip.Add(new(GradeLabel(grade), Tile(key.Roi), key.PaperGrade == grade, Grade: grade));
                TileRenderedForTest?.Invoke(strip[^1].Thumbnail);
            }
        }
    }
}
