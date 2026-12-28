using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

/// <summary>One parent, shared even during decode. Clearing drops the lazy slot without
/// waiting for native code or allowing an old completion to repopulate it.</summary>
internal sealed class ParentDecodeCache
{
    internal const long MaxBytes = 512L << 20;
    internal readonly record struct Key(SourceStamp Stamp, ColorPipelineVersion Version,
        TiffInputAssumption Assumption, RawDecode.RawBackend Backend, RawDecode.FbddMode Fbdd, int MaxEdge);
    internal sealed record Parent(WorkingFrame Frame, int FullWidth, int FullHeight)
    {
        internal (WorkingFrame Working, SourceRegion Region) Slice(
            (double X, double Y, double W, double H) rect, int maxEdge)
        {
            var region = SourceRegion.Resolve(rect, FullWidth, FullHeight);
            var slice = Resample.BoxRegion(Frame.Pixels, rect, maxEdge);
            // A whole-frame, factor-one request may alias the source. Never expose mutable parent pixels.
            if (ReferenceEquals(slice, Frame.Pixels)) slice = Geometry.ApplyCrop(Frame.Pixels, rect);
            return (Frame.WithPixels(slice), region);
        }
    }

    private readonly object _gate = new();
    private long _limit;
    private long _estimatedBytes;
    private long _residentBytes;
    private readonly Func<long?> _available;
    private Key _key;
    private Lazy<Parent>? _slot;

    internal ParentDecodeCache(long limit = MaxBytes, Func<long?>? available = null)
    {
        _limit = Math.Min(limit, MaxBytes);
        _available = available ?? (() => PhysicalMemory.TryGetAvailableBytes(out long free) ? free : null);
    }

    internal long Limit { get { lock (_gate) return _limit; } }

    internal void ApplyLimit(long limit)
    {
        lock (_gate)
        {
            _limit = Math.Clamp(limit, 0, MaxBytes);
            if (_estimatedBytes > _limit || Snapshot().ResidentBytes > _limit) _slot = null;
        }
    }

    internal (long ResidentBytes, bool Pending) Snapshot()
    {
        lock (_gate) return _slot is { IsValueCreated: true }
            ? (_residentBytes, false)
            : (0, _slot is not null);
    }

    internal void TrimForPressure()
    {
        // Keep an active factory joinable. Its callers already own scheduler slots.
        lock (_gate)
            if (_slot is { IsValueCreated: true }) _slot = null;
    }

    internal void Clear()
    {
        lock (_gate) _slot = null;
    }

    internal void SwitchSource(string path)
    {
        lock (_gate)
            if (_slot is not null && !string.Equals(_key.Stamp.Path, Path.GetFullPath(path),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                _slot = null;
    }

    internal Parent? GetOrDecode(Key key, long estimatedBytes, Func<Parent> decode)
    {
        Lazy<Parent> slot;
        lock (_gate)
        {
            if (_key != key) _slot = null;
            if (estimatedBytes <= 0 || estimatedBytes > _limit ||
                _available() is long free && free < (512L << 20) + 3 * estimatedBytes)
            {
                _slot = null;
                return null;
            }
            _key = key;
            _estimatedBytes = estimatedBytes;
            if (_slot is null) _residentBytes = 0;
            slot = _slot ??= new Lazy<Parent>(decode);
        }
        try
        {
            var parent = slot.Value;
            long bytes = parent.Frame.Pixels.Data.LongLength * sizeof(float);
            lock (_gate)
            {
                if (ReferenceEquals(slot, _slot)) _residentBytes = bytes;
                if (bytes <= _limit) return parent;
            }
        }
        catch
        {
            Evict(slot);
            throw;
        }
        Evict(slot);
        return null;
    }

    private void Evict(Lazy<Parent> slot)
    {
        lock (_gate)
            if (ReferenceEquals(slot, _slot)) _slot = null;
    }
}
