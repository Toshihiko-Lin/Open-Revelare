using OpenRevelare.Core;

namespace OpenRevelare.Application;

/// <summary>Controls concurrent decodes by estimated memory use and gives exports exclusive access.</summary>
public sealed class DecodeScheduler
{
    // Default estimates for RAW files with unknown dimensions.
    public const long FullSlotBytes = 1_200L << 20;
    public const long PreviewSlotBytes = 512L << 20;
    public const long ReserveBytes = 2L << 30;
    public const int HardCap = 8;
    public const int LimitRefreshMs = 1500;

    private readonly object _gateLock = new();
    private readonly Func<int> _manualConcurrency;
    private readonly Func<long?> _availableMemoryBytes;
    private readonly Func<long> _totalMemoryBytes;
    private readonly Func<long> _clockMs;
    private readonly int _processorCount;
    private readonly int _waitSliceMs;
    private readonly int _exportWaitSliceMs;
    private readonly AsyncLocal<ExportLease?> _ownsExport = new();
    private int _inFlight;
    private long _inFlightBytes;
    private int _waitingExports;
    private bool _exportActive;
    private long _cachedBudget;
    private bool _budgetKnown;
    private long _budgetStamp;

    public DecodeScheduler(
        Func<int>? manualConcurrency = null,
        Func<long?>? availableMemoryBytes = null,
        Func<long>? totalMemoryBytes = null,
        Func<long>? clockMs = null,
        int? processorCount = null,
        int waitSliceMs = 250,
        int exportWaitSliceMs = 100)
    {
        _manualConcurrency = manualConcurrency ?? (() => 0);
        _availableMemoryBytes = availableMemoryBytes ?? (() =>
            PhysicalMemory.TryGetAvailableBytes(out long bytes) ? bytes : null);
        _totalMemoryBytes = totalMemoryBytes ?? PhysicalMemory.TotalBytes;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
        _processorCount = processorCount ?? Environment.ProcessorCount;
        _waitSliceMs = waitSliceMs;
        _exportWaitSliceMs = exportWaitSliceMs;
    }

    public bool OwnsExport => _ownsExport.Value is { IsActive: true };

    /// <summary>Number of workers to submit. Memory still limits admission.</summary>
    public int PreviewWorkers
    {
        get
        {
            int manual = _manualConcurrency();
            return manual > 0
                ? Math.Clamp(manual, 1, HardCap)
                : Math.Clamp(_processorCount * 2 / 3, 2, HardCap);
        }
    }

    public (int AutoPreview, int AutoFull, long? FreeBytes) AutoConcurrencyInfo()
    {
        long? free = _availableMemoryBytes();
        long budget = AutoBudget(free);
        int cap = Math.Min(_processorCount, HardCap);
        int preview = (int)Math.Clamp(budget / PreviewSlotBytes, 1, cap);
        int full = (int)Math.Clamp(budget / FullSlotBytes, 1, cap);
        return (preview, full, free);
    }

    public static bool CanShareDecodeSlot(int running, int limit, long runningBytes, long required, long budget) =>
        running < limit && required <= budget - runningBytes;

    public T RunDecode<T>(long slotBytes, Func<T> decode, CancellationToken ct = default)
    {
        if (OwnsExport) return decode();

        lock (_gateLock)
        {
            while (!Admits(slotBytes))
            {
                ct.ThrowIfCancellationRequested();
                Monitor.Wait(_gateLock, _waitSliceMs);
            }
            ct.ThrowIfCancellationRequested();
            _inFlight++;
            _inFlightBytes += slotBytes;
        }

        try { return decode(); }
        finally
        {
            lock (_gateLock)
            {
                _inFlight--;
                _inFlightBytes -= slotBytes;
                if (_inFlight == 0) _budgetKnown = false;
                Monitor.PulseAll(_gateLock);
            }
        }
    }

    /// <summary>Drains decodes and holds the gate until the export callback exits.</summary>
    /// <remarks>The callback must finish its export work, including nested decodes, before returning.</remarks>
    public T RunExclusiveExport<T>(CancellationToken ct, Func<T> export)
    {
        var lease = new ExportLease();
        lock (_gateLock)
        {
            _waitingExports++;
            try
            {
                while (_exportActive || _inFlight != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    Monitor.Wait(_gateLock, _exportWaitSliceMs);
                }
                ct.ThrowIfCancellationRequested();
                _exportActive = true;
            }
            finally
            {
                _waitingExports--;
                Monitor.PulseAll(_gateLock);
            }
        }

        try
        {
            _ownsExport.Value = lease;
            return export();
        }
        finally
        {
            lease.Dispose();
            lock (_gateLock)
            {
                _exportActive = false;
                _budgetKnown = false;
                Monitor.PulseAll(_gateLock);
            }
            _ownsExport.Value = null;
        }
    }

    private bool Admits(long slotBytes)
    {
        if (_exportActive || _waitingExports > 0) return false;
        if (_inFlight == 0)
        {
            // Sample before any allocation. An oversized first decode can always proceed.
            _budgetKnown = false;
            _ = CurrentBudget();
            return true;
        }

        int limit = Math.Clamp(_manualConcurrency(), 0, HardCap);
        if (limit == 0) limit = Math.Min(_processorCount, HardCap);
        return CanShareDecodeSlot(_inFlight, limit, _inFlightBytes, slotBytes, CurrentBudget());
    }

    private long CurrentBudget()
    {
        long now = _clockMs();
        if (_budgetKnown && now - _budgetStamp < LimitRefreshMs) return _cachedBudget;

        long budget = AutoBudget(_availableMemoryBytes(), _inFlightBytes);
        // In-flight estimates can overstate allocations on later probes. A wave's budget
        // can shrink while decodes are active and can grow again once the wave drains.
        _cachedBudget = _budgetKnown ? Math.Min(_cachedBudget, budget) : budget;
        _budgetKnown = true;
        _budgetStamp = now;
        return _cachedBudget;
    }

    private long AutoBudget(long? free, long runningBytes = 0)
    {
        // Add back in-flight estimates to express the budget as total capacity for decodes.
        if (free is long available) return available + runningBytes - ReserveBytes;

        // Keep the total-memory fallback conservative when free memory cannot be sampled.
        double gb = _totalMemoryBytes() / (1024.0 * 1024 * 1024);
        int slots = Math.Clamp(Math.Min(gb < 12 ? 1 : gb < 24 ? 2 : 3, _processorCount), 1, HardCap);
        return slots * FullSlotBytes;
    }

    // Captured execution contexts share this lease, so ending the export revokes ownership
    // even in a continuation that still holds a reference to it.
    private sealed class ExportLease : IDisposable
    {
        private volatile bool _active = true;
        public bool IsActive => _active;
        public void Dispose() => _active = false;
    }
}
