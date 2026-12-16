using System.Diagnostics.CodeAnalysis;

namespace OpenRevelare.Gui.Services;

/// <summary>Owns stashed drafts until they are taken for review or released.</summary>
internal sealed class DustReviewDraftCache<TKey, TDraft> where TKey : class where TDraft : class
{
    private readonly int _maxEntries;
    private readonly long _maxTotalBytes;
    private readonly Func<TDraft, long>? _sizeOf;
    private readonly Action<TDraft> _release;
    private readonly record struct Entry(TKey Key, TDraft Draft, long Bytes);
    private readonly LinkedList<Entry> _lru = new();
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries;

    public DustReviewDraftCache(int maxEntries, Action<TDraft> release, IEqualityComparer<TKey>? comparer = null,
        long maxTotalBytes = long.MaxValue, Func<TDraft, long>? sizeOf = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxTotalBytes);
        ArgumentNullException.ThrowIfNull(release);
        _maxEntries = maxEntries;
        _maxTotalBytes = maxTotalBytes;
        _sizeOf = sizeOf;
        _release = release;
        _entries = new(comparer ?? ReferenceEqualityComparer.Instance);
    }

    public int Count => _entries.Count;
    public long TotalBytes { get; private set; }
    public IEnumerable<TDraft> Values => _lru.Select(entry => entry.Draft).ToArray();

    public void Put(TKey key, TDraft draft)
    {
        long bytes = Math.Max(0, _sizeOf?.Invoke(draft) ?? 0);
        if (TryTake(key, out var oldDraft) && !ReferenceEquals(oldDraft, draft)) _release(oldDraft);

        while (_lru.First is { } oldest && (Count >= _maxEntries || TotalBytes > _maxTotalBytes - bytes))
            Discard(oldest.Value.Key);
        _entries.Add(key, _lru.AddLast(new Entry(key, draft, bytes)));
        TotalBytes += bytes;
    }

    public bool TryTake(TKey key, [NotNullWhen(true)] out TDraft? draft)
    {
        if (!_entries.Remove(key, out var node))
        {
            draft = null;
            return false;
        }

        _lru.Remove(node);
        TotalBytes -= node.Value.Bytes;
        draft = node.Value.Draft;
        return true;
    }

    public bool Discard(TKey key)
    {
        if (!TryTake(key, out var draft)) return false;
        _release(draft);
        return true;
    }

    public void RetainOnly(IEnumerable<TKey> activeKeys)
    {
        if (Count == 0) return;
        var retained = new HashSet<TKey>(activeKeys, _entries.Comparer);
        foreach (var key in _entries.Keys.Where(key => !retained.Contains(key)).ToArray())
            Discard(key);
    }

    public void Clear()
    {
        while (_lru.First is { } oldest)
            Discard(oldest.Value.Key);
    }
}
