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
            var crop = Geometry.ApplyCrop(Frame.Pixels, rect);
            return (Frame.WithPixels(maxEdge > 0 ? Resample.Box(crop, maxEdge) : crop), region);
        }
    }

    private readonly object _gate = new();
    private readonly long _limit;
    private readonly Func<long?> _available;
    private Key _key;
    private Lazy<Parent>? _slot;

    internal ParentDecodeCache(long limit = MaxBytes, Func<long?>? available = null)
    {
        _limit = Math.Min(limit, MaxBytes);
        _available = available ?? (() => PhysicalMemory.TryGetAvailableBytes(out long free) ? free : null);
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
            slot = _slot ??= new Lazy<Parent>(decode);
        }
        try
        {
            var parent = slot.Value;
            if (parent.Frame.Pixels.Data.LongLength * sizeof(float) <= _limit) return parent;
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
