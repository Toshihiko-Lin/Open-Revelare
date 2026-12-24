namespace OpenRevelare.Application;

/// <summary>Coordinates debounced writes on the caller's owning context.</summary>
public sealed class AutoSaveCoordinator
{
    private readonly Func<Task> _flush;
    private readonly int _idleMs;
    private readonly Func<long> _clockMs;
    private long _lastEdit;
    private long _generation;
    private bool _dirty;
    private bool _saving;
    private Task<bool>? _inFlight;

    public AutoSaveCoordinator(Func<Task> flush, int idleMs = 4000, Func<long>? clockMs = null)
    {
        _flush = flush;
        _idleMs = idleMs;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
    }

    public bool IsDirty => _dirty;
    public bool IsSaving => _saving;

    public void MarkDirty()
    {
        _lastEdit = _clockMs();
        _dirty = true;
    }

    public void Discard()
    {
        _generation++;
        _dirty = false;
    }

    public async Task<bool> FlushAsync()
    {
        // A timer tick can start a new write before this continuation resumes.
        while (_inFlight is { } running) await running;
        // One write lets callers flush even while the cover is still warming up.
        return !_dirty || await SaveAsync();
    }

    public Task<bool>? TryStartIdleFlush()
    {
        if (!_dirty || _saving || _clockMs() - _lastEdit < _idleMs) return null;
        return SaveAsync();
    }

    private Task<bool> SaveAsync()
    {
        Task<bool> write = RunFlush();
        // A synchronous write has already cleared _inFlight in its finally block.
        if (!write.IsCompleted) _inFlight = write;
        return write;
    }

    private async Task<bool> RunFlush()
    {
        // Clear before the write so an edit made during the await stays dirty.
        _dirty = false;
        _saving = true;
        long writeGeneration = _generation;
        try
        {
            await _flush();
            return true;
        }
        catch
        {
            if (_generation == writeGeneration) _dirty = true;
            return false;
        }
        finally
        {
            _saving = false;
            _inFlight = null;
        }
    }
}
