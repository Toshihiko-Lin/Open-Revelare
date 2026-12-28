using OpenRevelare.Core;

namespace OpenRevelare.Application;

public interface IRuntimeMemoryParticipant
{
    void ApplyLimits(MemoryLimits limits);
    void TrimForPressure();
    void ReleaseRuntimeCaches() => TrimForPressure();
    RuntimePoolSnapshot Snapshot();
}

/// <summary>Process policy and RAM-only reclamation. Participant calls always run outside the state lock.</summary>
public sealed class RuntimeMemoryCoordinator
{
    private const long GiB = 1L << 30;
    private readonly object _gate = new();
    private readonly List<IRuntimeMemoryParticipant> _participants = new();
    private readonly Func<long?> _available;
    private readonly Func<long> _clock;
    private readonly Action? _reclaim;
    private readonly long _total;
    private long? _recoveringSince;
    private bool _process;
    private int _trimming;
    private sealed record State(MemoryProfile Profile, MemoryPressureLevel Pressure, MemoryLimits Limits);
    private volatile State _state;

    // A coordinator with injected probes never owns process-wide Core state.
    public static RuntimeMemoryCoordinator Shared => ProcessInstance.Value;
    private static class ProcessInstance
    {
        internal static readonly RuntimeMemoryCoordinator Value = Create();
        private static RuntimeMemoryCoordinator Create()
        {
            var memory = new RuntimeMemoryCoordinator { _process = true };
            RawDecode.SetSourceCacheCapacity(memory.Limits.RawSourceBytes);
            GpuAcceleration.MemoryGate = memory.GpuGate;
            return memory;
        }
    }

    public RuntimeMemoryCoordinator(Func<long?>? availableMemoryBytes = null,
        Func<long>? totalMemoryBytes = null, Func<long>? clockMs = null, Action? reclaimMemory = null)
    {
        _available = availableMemoryBytes ?? (() => PhysicalMemory.TryGetAvailableBytes(out long bytes) ? bytes : null);
        _total = (totalMemoryBytes ?? PhysicalMemory.TotalBytes)();
        _clock = clockMs ?? (() => Environment.TickCount64);
        _reclaim = reclaimMemory;
        _state = new(MemoryProfile.Auto, MemoryPressureLevel.Normal,
            RuntimeMemoryPolicy.Resolve(MemoryProfile.Auto, _total));
    }

    public MemoryProfile Profile => _state.Profile;
    public MemoryLimits Limits => _state.Limits;
    public MemoryPressureLevel Pressure => _state.Pressure;
    public int ParticipantCount { get { lock (_gate) return _participants.Count; } }

    private GpuMemoryGate GpuGate()
    {
        var state = _state;
        return new(state.Pressure != MemoryPressureLevel.Critical, state.Limits.AllowGpuResident,
            state.Pressure != MemoryPressureLevel.Normal, state.Limits.GpuResidentFilmMaxPerSlot);
    }

    public IDisposable Register(IRuntimeMemoryParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        lock (_gate) _participants.Add(participant);
        var registration = new Registration(this, participant);
        try { ApplyCurrent(participant); }
        catch { registration.Dispose(); throw; }
        return registration;
    }

    private sealed class Registration(RuntimeMemoryCoordinator owner, IRuntimeMemoryParticipant participant) : IDisposable
    {
        private IRuntimeMemoryParticipant? _participant = participant;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _participant, null) is { } item)
                lock (owner._gate) owner._participants.Remove(item);
        }
    }

    private IRuntimeMemoryParticipant[] Participants()
    {
        lock (_gate) return _participants.ToArray();
    }

    public void ApplyProfile(MemoryProfile profile)
    {
        var limits = RuntimeMemoryPolicy.Resolve(profile, _total);
        lock (_gate)
            _state = new(profile, Pressure, RuntimeMemoryPolicy.UnderPressure(limits, Pressure));
        NotifyLimits();
    }

    public MemoryPressureLevel SamplePressure()
    {
        long? free = _available();
        long now = _clock();
        lock (_gate)
        {
            var next = Pressure;
            if (free is null) { _recoveringSince = null; return Pressure; }
            if (free < GiB) next = MemoryPressureLevel.Critical;
            else if (Pressure == MemoryPressureLevel.Normal && free < 2 * GiB)
                next = MemoryPressureLevel.Moderate;
            else if (Pressure != MemoryPressureLevel.Normal &&
                free >= (Pressure == MemoryPressureLevel.Critical ? 3 : 5) * GiB / 2)
            {
                _recoveringSince ??= now;
                if (now - _recoveringSince >= 5000) next--;
            }
            else _recoveringSince = null;

            if (next == Pressure)
            {
                if (free < GiB) _recoveringSince = null;
                return Pressure;
            }
            _recoveringSince = null;
            _state = new(Profile, next, RuntimeMemoryPolicy.UnderPressure(
                RuntimeMemoryPolicy.Resolve(Profile, _total), next));
        }
        NotifyLimits();
        if (Pressure == MemoryPressureLevel.Critical) Trim();
        return Pressure;
    }

    private void NotifyLimits()
    {
        if (_process)
        {
            State state;
            do
            {
                state = _state;
                RawDecode.SetSourceCacheCapacity(state.Limits.RawSourceBytes);
                if (!state.Limits.AllowGpuResident) GpuAcceleration.RequestReleaseResources();
            } while (state != _state);
        }
        foreach (var participant in Participants()) ApplyCurrent(participant);
    }

    private void ApplyCurrent(IRuntimeMemoryParticipant participant)
    {
        State state;
        do
        {
            state = _state;
            participant.ApplyLimits(state.Limits);
        } while (state != _state);
    }

    // Admission owns the post-trim resample and any blocking GC. A concurrent trim
    // already visits all pools, so speculative callers need not queue more work.
    public void PreLargeDecodeTrim(long requiredBytes, long reserveBytes)
    {
        if (Interlocked.CompareExchange(ref _trimming, 1, 0) != 0) return;
        try { Trim(); }
        finally { Volatile.Write(ref _trimming, 0); }
    }

    private void Trim(bool manual = false)
    {
        foreach (var participant in Participants())
        {
            if (manual) participant.ReleaseRuntimeCaches();
            else participant.TrimForPressure();
        }
        if (!_process) return;
        RawDecode.ClearSourceCache();
        GpuAcceleration.RequestReleaseResources();
    }

    public MemoryReleaseResult ReleaseRuntimeCaches()
    {
        long before = CaptureSnapshot().ResidentBytes;
        Trim(manual: true);
        // Manual release drops references on the UI thread. Leave blocking GC to admission under pressure.
        _reclaim?.Invoke();
        var after = CaptureSnapshot();
        return new(Math.Max(0, before - after.ResidentBytes), after.ActiveInUseCount, after.AvailableBytes);
    }

    public RuntimeMemorySnapshot CaptureSnapshot()
    {
        var state = _state;
        var pools = Participants().Select(p => p.Snapshot()).ToArray();
        var generations = GC.GetGCMemoryInfo().GenerationInfo;
        long pinned = generations.Length > 4 ? generations[4].SizeAfterBytes : 0;
        int active = pools.Sum(p => p.InFlightDecodeCount);
        return new(state.Profile, state.Limits, state.Pressure, _total, _available(),
            Environment.WorkingSet, GC.GetTotalMemory(false), pinned,
            pools.Sum(p => p.Preview), pools.Sum(p => p.Tile), pools.Sum(p => p.Prepared),
            pools.Sum(p => p.Film), pools.Sum(p => p.Parent),
            _process ? RawDecode.SourceCacheStatistics().ResidentBytes : 0,
            pools.Sum(p => p.FullAndRegion), active, pools.Sum(p => p.InFlightDecodeBytes),
            _process ? GpuAcceleration.EstimatedResidentBytes : 0,
            _process && GpuAcceleration.IsSessionActive ? "active" : "idle",
            active + pools.Sum(p => p.ActiveInUseCount));
    }
}
