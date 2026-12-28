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
    private readonly Func<MemoryLimits> _policy;
    private readonly Action<long>? _preTrim;
    private readonly Action _reclaim;
    private bool _preparing;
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
        int exportWaitSliceMs = 100,
        Func<MemoryLimits>? policyProvider = null,
        Action<long>? preTrim = null,
        Action? reclaimMemory = null)
    {
        _manualConcurrency = manualConcurrency ?? (() => 0);
        _availableMemoryBytes = availableMemoryBytes ?? (() =>
            PhysicalMemory.TryGetAvailableBytes(out long bytes) ? bytes : null);
        _totalMemoryBytes = totalMemoryBytes ?? PhysicalMemory.TotalBytes;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
        _processorCount = Math.Max(1, processorCount ?? Environment.ProcessorCount);
        _waitSliceMs = waitSliceMs;
        _exportWaitSliceMs = exportWaitSliceMs;
        if (policyProvider is null)
        {
            var defaults = RuntimeMemoryPolicy.Resolve(MemoryProfile.Auto, _totalMemoryBytes());
            policyProvider = () => defaults;
        }
        _policy = policyProvider;
        _preTrim = preTrim;
        _reclaim = reclaimMemory ?? CachePressureCoordinator.Reclaim;
    }

    public bool OwnsExport => _ownsExport.Value is { IsActive: true };

    /// <summary>Number of workers to submit. Memory still limits admission.</summary>
    public int PreviewWorkers
    {
        get
        {
            int manual = _manualConcurrency();
            return EffectiveConcurrencyCap(_policy(), manual > 0 ? manual : Math.Max(_processorCount * 2 / 3, 2), _processorCount);
        }
    }

    public (int AutoPreview, int AutoFull, long? FreeBytes) AutoConcurrencyInfo()
    {
        long? free = _availableMemoryBytes();
        var (preview, full) = EstimateConcurrency(_policy(), free, free is null ? _totalMemoryBytes() : 0, _processorCount);
        return (preview, full, free);
    }

    /// <summary>Preview a policy without applying it or touching any decode pools.</summary>
    public static (int Preview, int Full) EstimateConcurrency(MemoryLimits policy, long? free, long totalBytes,
        int? processorCount = null)
    {
        int processors = processorCount ?? Environment.ProcessorCount;
        long budget = AutoBudget(free, policy, totalBytes, processors);
        int cap = EffectiveConcurrencyCap(policy, 0, processors);
        int preview = (int)Math.Clamp(budget / PreviewSlotBytes, 1, cap);
        int full = (int)Math.Clamp(budget / FullSlotBytes, 1, cap);
        return (preview, full);
    }

    public static bool CanShareDecodeSlot(int running, int limit, long runningBytes, long required, long budget) =>
        running < limit && required <= budget - runningBytes;

    public T RunDecode<T>(long slotBytes, Func<T> decode, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slotBytes);
        bool trimmed = false, reclaimed = false;
        using var wake = ct.Register(() => { lock (_gateLock) Monitor.PulseAll(_gateLock); });
        while (true)
        {
            bool reclaim;
            lock (_gateLock)
            {
                ct.ThrowIfCancellationRequested();
                if (_preparing || !OwnsExport && (_exportActive || _waitingExports > 0))
                {
                    Monitor.Wait(_gateLock, _waitSliceMs);
                    continue;
                }

                var policy = _policy();
                long? free = _availableMemoryBytes();
                ct.ThrowIfCancellationRequested();
                bool tight = free is long available && slotBytes > Math.Max(0, available - policy.DecodeReserveBytes);
                bool large = slotBytes >= (1L << 30);
                int limit = EffectiveConcurrencyCap(policy, _manualConcurrency(), _processorCount);
                if (_inFlight > 0 && (tight || !CanShareDecodeSlot(_inFlight, limit,
                    _inFlightBytes, slotBytes, CurrentBudget(free, policy))))
                {
                    Monitor.Wait(_gateLock, _waitSliceMs);
                    continue;
                }

                reclaim = tight && large && !reclaimed;
                if (!reclaim && (trimmed || !large && !tight))
                {
                    if (large && tight)
                        throw new InsufficientMemoryException(
                            $"Decode needs {slotBytes >> 20:N0} MiB plus {policy.DecodeReserveBytes >> 20:N0} MiB reserve. " +
                            $"Only {free >> 20:N0} MiB is available after trimming caches. Free memory and retry.");
                    if (_inFlight == 0) _ = CurrentBudget(free, policy);
                    _inFlight++;
                    _inFlightBytes += slotBytes;
                    break;
                }
                _preparing = true;
            }

            try
            {
                if (!trimmed) _preTrim?.Invoke(slotBytes);
                trimmed = true;
                ct.ThrowIfCancellationRequested();
                if (reclaim) { _reclaim(); reclaimed = true; }
            }
            finally
            {
                lock (_gateLock)
                {
                    _preparing = false;
                    Monitor.PulseAll(_gateLock);
                }
            }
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
                while (_exportActive || _preparing || _inFlight != 0)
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

    public (int Count, long Bytes) Snapshot()
    {
        lock (_gateLock) return (_inFlight, _inFlightBytes);
    }

    public static int EffectiveConcurrencyCap(MemoryLimits policy, int manual, int? processorCount = null) =>
        Math.Min(Math.Max(1, processorCount ?? Environment.ProcessorCount),
            Math.Min(policy.DecodeConcurrencyCap, manual > 0 ? Math.Min(manual, HardCap) : HardCap));

    private long CurrentBudget(long? free, MemoryLimits policy)
    {
        long now = _clockMs();
        if (_budgetKnown && now - _budgetStamp < LimitRefreshMs) return _cachedBudget;

        long budget = AutoBudget(free, policy, free is null ? _totalMemoryBytes() : 0, _processorCount, _inFlightBytes);
        // In-flight estimates can overstate allocations on later probes. A wave's budget
        // can shrink while decodes are active and can grow again once the wave drains.
        _cachedBudget = _budgetKnown ? Math.Min(_cachedBudget, budget) : budget;
        _budgetKnown = true;
        _budgetStamp = now;
        return _cachedBudget;
    }

    private static long AutoBudget(long? free, MemoryLimits policy, long totalBytes, int processors, long runningBytes = 0)
    {
        // Add back in-flight estimates to express the budget as total capacity for decodes.
        if (free is long available) return available - policy.DecodeReserveBytes + runningBytes;

        // Keep the total-memory fallback conservative when free memory cannot be sampled.
        double gb = totalBytes / (1024.0 * 1024 * 1024);
        int slots = Math.Clamp(Math.Min(gb < 12 ? 1 : gb < 24 ? 2 : 3, processors), 1, HardCap);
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
