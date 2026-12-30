using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

/// <summary>Prepare resident neighbours after an idle interval, yielding the render lane to foreground work.</summary>
internal sealed class PreviewWarmupCoordinator(IList<RollFrame> frames, PreparedPreviewCache cache,
    SemaphoreSlim renderLane, Func<long?> availableBytes, Func<RollFrame?> activeFrame, Func<int> switchToken,
    Func<RollFrame, PreviewWarmupCoordinator.Request?> neighbour,
    Func<PreviewWarmupCoordinator.Request, CancellationToken, CachedPreviewData> prepare) : IDisposable
{
    internal sealed record Request(PreparedPreviewKey Key, WorkingFrame Source, FrameParams Parameters);

    private static readonly bool Enabled = Environment.GetEnvironmentVariable("OPENREVELARE_PREVIEW_WARMUP") != "0";
    private CancellationTokenSource? _pending;
    private volatile bool _disposed;
    private volatile MemoryLimits _limits = RuntimeMemoryCoordinator.Shared.Limits;

    internal void ApplyLimits(MemoryLimits limits)
    {
        if (_limits == limits) return;
        _limits = limits;
        Cancel();
    }

    internal void TrimForPressure() => Cancel();
    internal bool Snapshot() => !CurrentTask.IsCompleted;
    internal Task CurrentTask { get; private set; } = Task.CompletedTask;

    private RollFrame? EligibleFrame => !_disposed && Enabled && _limits.WarmupNeighbors > 0 && activeFrame() is { } active &&
        availableBytes() is not (>= 0 and < (1L << 30)) ? active : null;

    internal void Cancel()
    {
        try { Volatile.Read(ref _pending)?.Cancel(); }
        catch (ObjectDisposedException) { } // The idle job just completed.
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }

    internal void Schedule()
    {
        Cancel();
        CurrentTask = WarmPreviewAsync();
    }

    private async Task WarmPreviewAsync()
    {
        if (EligibleFrame is not { } active) return;
        using var pending = new CancellationTokenSource();
        Volatile.Write(ref _pending, pending);
        var ct = pending.Token;
        long generation = cache.Generation;
        int token = switchToken();
        bool StillCurrent() => token == switchToken() && ReferenceEquals(active, EligibleFrame);
        try
        {
            var limits = _limits;
            await Task.Delay(limits.WarmupDelayMs, ct);
            if (!StillCurrent()) return;
            int index = frames.IndexOf(active);
            if (index < 0) return;
            foreach (int adjacent in new[] { index + 1, index - 1 }.Take(limits.WarmupNeighbors))
            {
                ct.ThrowIfCancellationRequested();
                if (!StillCurrent()) return;
                if ((uint)adjacent >= frames.Count) continue;
                var frame = frames[adjacent];
                if (neighbour(frame) is not { } request || cache.Get(request.Key with { Accurate = true }) is not null
                    || cache.Get(request.Key) is not null) continue;
                if (!await renderLane.WaitAsync(0, ct)) return;
                CachedPreviewData prepared;
                try
                {
                    prepared = await Task.Run(() =>
                    {
                        using var trace = RenderTrace.Scope("preview.warm.prepare");
                        return prepare(request, ct);
                    }, ct);
                }
                finally { renderLane.Release(); }
                ct.ThrowIfCancellationRequested();
                if (!StillCurrent() || !request.Key.Source.IsCurrent || neighbour(frame)?.Key != request.Key)
                {
                    RenderTrace.Count("preview.warm.stale");
                    continue;
                }
                if (cache.Put(request.Key, prepared, generation)) RenderTrace.Count("preview.warm.stored");
            }
        }
        catch (OperationCanceledException) { RenderTrace.Count("preview.warm.cancelled"); }
        catch (Exception) { RenderTrace.Count("preview.warm.failed"); } // Speculation never reports a foreground error.
        finally { Interlocked.CompareExchange(ref _pending, null, pending); }
    }
}
