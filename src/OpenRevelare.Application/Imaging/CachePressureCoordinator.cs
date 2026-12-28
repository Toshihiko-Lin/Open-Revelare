using OpenRevelare.Core;

namespace OpenRevelare.Application;

/// <summary>Coordinates cache invalidation and reclaims memory before an export under pressure.</summary>
public sealed class CachePressureCoordinator
{
    private readonly Action _clearAll;
    private readonly Action<long, long> _trimForPressure;
    private readonly Func<long?> _availableMemoryBytes;
    private readonly Action _reclaimMemory;

    public CachePressureCoordinator(
        Action clearAll,
        Action trimForPressure,
        Func<long?>? availableMemoryBytes = null,
        Action? reclaimMemory = null)
        : this(clearAll, (_, _) => trimForPressure(), availableMemoryBytes, reclaimMemory) { }

    public CachePressureCoordinator(
        Action clearAll,
        Action<long, long> trimForPressure,
        Func<long?>? availableMemoryBytes = null,
        Action? reclaimMemory = null)
    {
        _clearAll = clearAll;
        _trimForPressure = trimForPressure;
        _availableMemoryBytes = availableMemoryBytes ?? (() =>
            PhysicalMemory.TryGetAvailableBytes(out long bytes) ? bytes : null);
        _reclaimMemory = reclaimMemory ?? Reclaim;
    }

    internal static void Reclaim() =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);

    public void ClearAll() => _clearAll();

    public static long RequiredExportHeadroom(long estimatedBytes) =>
        estimatedBytes <= 0 ? 0 : estimatedBytes + Math.Min(estimatedBytes / 4, 512L << 20);

    public void EnsureExportMemory(long estimatedBytes, string insufficientMemoryMessage, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (estimatedBytes <= 0) return;

        long required = RequiredExportHeadroom(estimatedBytes);
        if (_availableMemoryBytes() is not long free || free >= required) return;

        _trimForPressure(estimatedBytes, required - estimatedBytes);
        // Reclaim the previous frame's unreachable buffers before allocating another frame.
        _reclaimMemory();
        ct.ThrowIfCancellationRequested();
        if (_availableMemoryBytes() is long remaining && remaining < required)
            throw new InsufficientMemoryException(insufficientMemoryMessage);
    }
}
