using System.Diagnostics.CodeAnalysis;

namespace OpenRevelare.Gui.Services;

/// <summary>Owns stashed drafts until they are taken for review or released.</summary>
internal sealed class DustReviewDraftCache<TKey, TDraft> where TKey : class where TDraft : class
{
    private readonly int _maxEntries;
    private readonly Action<TDraft> _release;
    private readonly LinkedList<(TKey Key, TDraft Draft)> _lru = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TDraft Draft)>> _entries;

    public DustReviewDraftCache(int maxEntries, Action<TDraft> release, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        ArgumentNullException.ThrowIfNull(release);
        _maxEntries = maxEntries;
        _release = release;
        _entries = new(comparer ?? ReferenceEqualityComparer.Instance);
    }

    public int Count => _entries.Count;
    public IEnumerable<TDraft> Values => _lru.Select(entry => entry.Draft).ToArray();

    public void Put(TKey key, TDraft draft)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            var oldDraft = existing.Value.Draft;
            existing.Value = (key, draft);
            _lru.Remove(existing);
            _lru.AddLast(existing);
            if (!ReferenceEquals(oldDraft, draft)) _release(oldDraft);
            return;
        }

        _entries.Add(key, _lru.AddLast((key, draft)));
        while (Count > _maxEntries)
            Discard(_lru.First!.Value.Key);
    }

    public bool TryTake(TKey key, [NotNullWhen(true)] out TDraft? draft)
    {
        if (!_entries.Remove(key, out var node))
        {
            draft = null;
            return false;
        }

        _lru.Remove(node);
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
