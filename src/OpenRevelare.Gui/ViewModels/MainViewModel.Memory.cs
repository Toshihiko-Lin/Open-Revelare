using OpenRevelare.Application;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel : IRuntimeMemoryParticipant
{
    private static RuntimeMemoryCoordinator Memory => RuntimeMemoryCoordinator.Shared;
    private readonly IDisposable? _memoryRegistration;

    void IRuntimeMemoryParticipant.ApplyLimits(MemoryLimits limits)
    {
        if (_disposed) return;
        _previewWarmup.ApplyLimits(limits);
        _thumbnails.ApplyLimits(limits);
        _previews.ApplyLimits(limits.PreviewBytes);
        _tiles.ApplyLimits(limits.TileRamBytes);
        _preparedPreviews.ApplyLimits(limits.PreparedBytes, limits.PreparedCount);
        _filmPreviews.ApplyLimits(limits.FilmBytes, limits.FilmCount);
    }

    void IRuntimeMemoryParticipant.TrimForPressure() => TrimRuntimeCaches(currentOnly: false);
    void IRuntimeMemoryParticipant.ReleaseRuntimeCaches() => TrimRuntimeCaches(currentOnly: true);

    private void TrimRuntimeCaches(bool currentOnly)
    {
        if (_disposed) return;
        // A decode admission synchronously trims idle caches before decoding. Only abort
        // an in-flight accurate settle on manual release or genuine critical memory pressure,
        // never when that same settle pass is admitting a bounded band or exact source.
        if (currentOnly || (_admittingAccurateSource != this && IsPreviewMemoryCritical))
            CancelAccurateSettle(memoryLimited: !currentOnly);
        ClearAccurateSource();
        _previewWarmup.TrimForPressure();
        _thumbnails.TrimForPressure();
        _previews.TrimForPressure(currentOnly);
        _tiles.TrimForPressure(currentOnly);
        _preparedPreviews.TrimForPressure();
        _filmPreviews.TrimForPressure();
        if (!_patchRunning && Patch is null)
        {
            lock (_fullSlotGate) _fullSlot = null;
            _regionSlot = null;
        }
    }

    private void ClearZoomSlots()
    {
        CancelAccurateSettle();
        lock (_fullSlotGate)
        {
            _accurateSourceSlot = null;
            _pendingFull = null;
            _fullSlot = null;
            _regionSlot = null;
        }
    }

    RuntimePoolSnapshot IRuntimeMemoryParticipant.Snapshot()
    {
        var full = _fullSlot?.Working.Pixels.Data;
        var region = _regionSlot?.Working.Pixels.Data;
        long pixels = (full?.LongLength ?? 0) + (ReferenceEquals(full, region) ? 0 : region?.LongLength ?? 0);
        var exact = _accurateSourceSlot?.Working.Pixels.Data;
        if (!ReferenceEquals(exact, full) && !ReferenceEquals(exact, region)) pixels += exact?.LongLength ?? 0;
        return new(Preview: _previews.Snapshot().ResidentBytes, Tile: _tiles.Snapshot().ResidentBytes,
            Prepared: _preparedPreviews.Snapshot().ResidentBytes, Film: _filmPreviews.Snapshot().ResidentBytes,
            FullAndRegion: pixels * sizeof(float), ActiveInUseCount: _thumbnails.Snapshot() + (_accurateSettleLane.CurrentCount == 0 ? 1 : 0) +
                (_previewWarmup.Snapshot() ? 1 : 0) + (_patchRunning || Patch is not null ? 1 : 0));
    }
}
