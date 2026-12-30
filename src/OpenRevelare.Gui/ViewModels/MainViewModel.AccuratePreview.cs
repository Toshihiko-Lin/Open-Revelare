using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public enum PreviewAccuracyState { Proxy, Settling, Accurate, ProxyMemoryLimited }

public partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewAccuracyStatus), nameof(PreviewAccuracyStatusText), nameof(PreviewAccuracyToolTip))]
    private PreviewAccuracyState _previewAccuracy = PreviewAccuracyState.Proxy;

    public bool HasPreviewAccuracyStatus => HasImage && !_showingNegative && !_showingBeforeEdits && !ShowLogView
        && PreviewAccuracy != PreviewAccuracyState.Proxy;

    public string PreviewAccuracyStatusText => PreviewAccuracy switch
    {
        PreviewAccuracyState.Settling => Loc.T("精渲中…"),
        PreviewAccuracyState.Accurate => Loc.T("精确预览"),
        PreviewAccuracyState.ProxyMemoryLimited => Loc.T("代理预览（内存受限）"),
        _ => ""
    };

    public string PreviewAccuracyToolTip => PreviewAccuracy switch
    {
        PreviewAccuracyState.Settling => Loc.T("正在用原片生成精确预览，仍可继续编辑。"),
        PreviewAccuracyState.Accurate => Loc.T("按导出流程渲染原片后缩小，不含输出锐化和相纸边框。"),
        PreviewAccuracyState.ProxyMemoryLimited => Loc.T("可用内存不足，暂时显示代理预览。"),
        _ => ""
    };

    private static bool AccuratePreviewEnabled => Environment.GetEnvironmentVariable("OPENREVELARE_ACCURATE_PREVIEW") != "0";
    private bool MayRunAccurateSettle => AccuratePreviewEnabled && MayWarmPreview && !_photoExportActive &&
        !HasDustPreviewOverride && PreviewBypass == default && DiMonitorNode != DiNodeId.PrintFilm &&
        !IsCalibrationDiagnosticNeutralPreview;

    private sealed class AccurateSettleRun(CancellationTokenSource cts)
    {
        public readonly CancellationTokenSource Cts = cts;
        public volatile bool MemoryLimited;
    }

    private readonly bool _hasCustomMemoryProbe;
    private (int Width, int Height) _previewSourceSize;
    private readonly SemaphoreSlim _accurateSettleLane = new(1, 1);
    private AccurateSettleRun? _accurateSettleRun;
    internal Task AccurateSettleTask { get; private set; } = Task.CompletedTask;
    internal int AccurateSettleDelayMs { get; set; } = 150;

    private bool IsPreviewMemoryCritical =>
        (!_hasCustomMemoryProbe && Memory.Pressure == MemoryPressureLevel.Critical) ||
        _previewAvailableBytes() is >= 0 and < (1L << 30);

    private bool IsExactPreviewSource(WorkingFrame working, PreparedPreviewKey key) =>
        key.Source.IsTiff && _previewMargin is null &&
        working.Admission is WorkingAdmission.ExplicitUncharacterizedPassthrough or WorkingAdmission.LegacyUncharacterizedPassthrough &&
        _previewSourceSize == (working.Pixels.Width, working.Pixels.Height) &&
        Math.Max(working.Pixels.Width, working.Pixels.Height) <= PreviewMaxEdge;

    private void CancelAccurateSettle(bool memoryLimited = false)
    {
        var run = Interlocked.Exchange(ref _accurateSettleRun, null);
        if (run is not null)
        {
            run.MemoryLimited = memoryLimited;
            try { run.Cts.Cancel(); }
            catch (ObjectDisposedException) { } // The worker just finished.
            return;
        }
        if (_disposed || memoryLimited) return;
        void Reset()
        {
            if (_disposed || _accurateSettleRun is not null) return;
            PreviewAccuracy = PreviewAccuracyState.Proxy;
        }
        if (Dispatcher.UIThread.CheckAccess()) Reset();
        else Dispatcher.UIThread.Post(Reset);
    }

    private void StartAccurateSettle(PreparedPreviewKey key, WorkingFrame proxy, FrameParams fileParameters,
        FrameParams previewParameters, PresentationCacheKey presentation, bool wantThumbnail, CancellationToken parent)
    {
        var run = new AccurateSettleRun(CancellationTokenSource.CreateLinkedTokenSource(parent));
        _accurateSettleRun = run;
        var request = new FullRequest(key.Source, key.Pipeline, _tiffInputAssumption, SplitCropOf(key.Frame),
            Settings.Current.DecodeBackend, Settings.Current.FbddMode);
        if (IsDarkroomWorkflow) fileParameters.HdrPeakNits = 0;
        AccurateSettleTask = RunAsync();

        async Task RunAsync()
        {
            var ct = run.Cts.Token;
            PreviewPublication? pending = null;
            bool published = false;
            bool memoryLimited = false;
            bool Current() => !ct.IsCancellationRequested && ReferenceEquals(run, _accurateSettleRun)
                && MayRunAccurateSettle && ReferenceEquals(key.Frame, CurrentFrame) && ReferenceEquals(proxy, _previewWorking)
                && key.Pipeline == _colorPipelineVersion && request.Assumption == _tiffInputAssumption
                && key.Region == _previewKey && key.Source == _previewStamp && key.Source.IsCurrent && key.Lut?.IsCurrent != false;
            try
            {
                await Task.Delay(AccurateSettleDelayMs, ct);
                if (!Current()) return;
                PreviewAccuracy = PreviewAccuracyState.Settling;
                int plot = AnalysisPlotIndex;
                pending = await Task.Run(async () =>
                {
                    await _accurateSettleLane.WaitAsync(ct);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        var rendered = RenderAccuratePreview(request, fileParameters, ct);
                        var data = PrepareRenderedData(rendered, previewParameters, ct);
                        CalibrationSources.RequireCurrent(fileParameters);
                        key.Source.RequireCurrent();
                        ct.ThrowIfCancellationRequested();
                        return PreparePublication(data, null, plot, presentation.ShowClipping, true, ct);
                    }
                    finally { _accurateSettleLane.Release(); }
                }, ct);

                Task thumbnail = Task.CompletedTask;
                void Apply()
                {
                    if (!Current()) return;
                    _preparedPreviews.Put(key with { Accurate = true }, pending.Data, _preparedPreviews.Generation);
                    if (presentation != new PresentationCacheKey(key.Parameters, ShowClipping,
                        ClipShadowLevel, ClipHighlightLevel, ShowSprocketMask))
                    {
                        // Only presentation changed. Rebuild overlays from the cache hit.
                        ScheduleRender(markEdit: false);
                        return;
                    }
                    var result = pending;
                    pending = null;
                    published = true;
                    Publish(result, PreviewAccuracyState.Accurate);
                    if (wantThumbnail)
                    {
                        key.Frame.PositiveThumbnailKey = null;
                        thumbnail = QueueThumbnail(key.Frame, proxy, key.Source, _previewMargin,
                            previewParameters, ct, result.Data.Rendered);
                    }
                }
                if (Dispatcher.UIThread.CheckAccess()) Apply();
                else await Dispatcher.UIThread.InvokeAsync(Apply);
                await thumbnail;
            }
            catch (OperationCanceledException)
            {
                memoryLimited = run.MemoryLimited;
            }
            catch (OutOfMemoryException)
            {
                ClearAccurateSource();
                memoryLimited = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Keeping proxy preview: {ex}");
                RenderTrace.Count("preview.accurate.failed");
            }
            finally
            {
                pending?.Discard();
                Interlocked.CompareExchange(ref _accurateSettleRun, null, run);
                if (!published && !_disposed && Volatile.Read(ref _accurateSettleRun) is null)
                {
                    var next = memoryLimited ? PreviewAccuracyState.ProxyMemoryLimited : PreviewAccuracyState.Proxy;
                    void FinishState()
                    {
                        if (!_disposed && Volatile.Read(ref _accurateSettleRun) is null &&
                            (memoryLimited || PreviewAccuracy == PreviewAccuracyState.Settling))
                            PreviewAccuracy = next;
                    }
                    if (Dispatcher.UIThread.CheckAccess()) FinishState();
                    else await Dispatcher.UIThread.InvokeAsync(FinishState);
                }
                run.Cts.Dispose();
            }
        }
    }

    private sealed record AccurateSource(FullRequest Key, WorkingFrame Working, SourceRegion Region);
    private volatile AccurateSource? _accurateSourceSlot;
    [ThreadStatic] private static MainViewModel? _admittingAccurateSource;

    private void ClearAccurateSource()
    {
        lock (_fullSlotGate) _accurateSourceSlot = null;
    }

    private void RequirePreviewMemory(long bytes)
    {
        if (IsPreviewMemoryCritical ||
            _previewAvailableBytes() is long free && free < bytes + Math.Min(Memory.Limits.DecodeReserveBytes, 1L << 30))
            throw new InsufficientMemoryException();
    }

    private RenderedFrame RenderAccuratePreview(FullRequest request, FrameParams p, CancellationToken ct)
    {
        var stamp = request.Stamp;
        string path = stamp.Path;
        stamp.RequireCurrent();
        SetSlideCameraWhiteBalance(p, path);
        RequirePreviewMemory(64L << 20);
        if (stamp.IsTiff)
        {
            var (w, h) = RasterInput.ReadSize(path);
            var region = SourceRegion.Resolve(request.Box ?? (0, 0, 1, 1), w, h);
            if (request.Box.HasValue) p = ForBox(p, region.Bounds, (w, h));
            var window = region.Pixels;
            return BoundedDownsampleRenderer.Render(window.Width, window.Height, b =>
            {
                stamp.RequireCurrent();
                int width = b.X1 - b.X0, height = b.Y1 - b.Y0;
                RequirePreviewMemory(checked((64L << 20) + 60L * width * height));
                _admittingAccurateSource = this;
                try
                {
                    return ImageIo.LoadWorkingTiffPixelRectExact(path, window.X + b.X0, window.Y + b.Y0,
                        width, height, w, h, request.Pipeline, ColorManagement, request.Assumption, ct);
                }
                finally { _admittingAccurateSource = null; }
            }, p, request.Pipeline, ColorManagement, PreviewMaxEdge, ct);
        }

        var exact = ExactPreviewSource(request, ct);
        if (request.Box.HasValue)
            p = ForBox(p, exact.Region.Bounds, (exact.Region.FullWidth, exact.Region.FullHeight));
        return BoundedDownsampleRenderer.Render(exact.Working, p, request.Pipeline, ColorManagement, PreviewMaxEdge, ct);
    }

    private AccurateSource ExactPreviewSource(FullRequest key, CancellationToken ct)
    {
        lock (_fullSlotGate)
        {
            if (_fullSlot is { } full && full.Source == key.Stamp && full.Box == key.Box &&
                full.PipelineVersion == key.Pipeline && full.TiffInputAssumption == key.Assumption &&
                full.Backend == key.Backend && full.Fbdd == key.Fbdd)
            {
                _accurateSourceSlot = null;
                var pixels = full.Working.Pixels;
                var bounds = _fullSlotBounds;
                var region = SourceRegion.Resolve(bounds, (int)Math.Round(pixels.Width / bounds.W),
                    (int)Math.Round(pixels.Height / bounds.H));
                return new(key, full.Working, region);
            }
            if (_accurateSourceSlot is { } hit && hit.Key == key) return hit;
            _accurateSourceSlot = null;
        }

        string path = key.Stamp.Path;
        bool raw = key.Stamp.IsRaw;
        long count;
        if (raw) count = RawDecode.EstimateDecodePixels(path);
        else
        {
            var (w, h) = RasterInput.ReadSize(path);
            count = (long)w * h;
        }
        long bytes = checked(count * (raw ? 40L : 24L));
        RequirePreviewMemory(checked(bytes + count * 12));
        ct.ThrowIfCancellationRequested();
        AccurateSource source;
        _admittingAccurateSource = this;
        try
        {
            var (working, region) = ImageIo.LoadExactPreviewSource(path, key.Box, key.Pipeline,
                ColorManagement, key.Assumption, key.Backend, key.Fbdd, bytes, ct);
            source = new(key, working, region);
        }
        finally { _admittingAccurateSource = null; }
        ct.ThrowIfCancellationRequested();
        key.Stamp.RequireCurrent();
        long exactBytes = source.Working.Pixels.Data.LongLength * sizeof(float);
        lock (_fullSlotGate)
        {
            ct.ThrowIfCancellationRequested();
            if (!_disposed && (_hasCustomMemoryProbe || Memory.Pressure == MemoryPressureLevel.Normal)
                && !Memory.Limits.PreferBoundedExport
                && exactBytes <= Math.Max(Memory.Limits.ParentBytes, 384L << 20)
                && (_previewAvailableBytes() is not long free || free >= (2L << 30) + exactBytes))
                _accurateSourceSlot = source;
        }
        return source;
    }
}
