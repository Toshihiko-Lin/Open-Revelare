using System.Text.Json;

namespace OpenRevelare.Gui.Services;

/// <summary>Owns retained training samples and serializes their background saves.</summary>
// Use from a single owning context. Background I/O returns to that context before changing
// session state or calling the window's callbacks.
internal sealed class DustTrainingSession(
    string initialDirectory,
    Func<IEnumerable<DustTrainingSample>> getExternalWorkspaceUsers,
    Func<long> getBudgetBytes,
    Func<bool> isRetentionEnabled,
    Action onChanged,
    Action<string> onStatus) : IDisposable
{
    private readonly List<DustTrainingSample> _samples = [];
    private readonly HashSet<DustTrainingSample> _pendingSaves = [];
    private DustTrainingSample[]? _exportSamples;
    private DustTrainingStore _store = new(initialDirectory);
    private Task _saveTask = Task.CompletedTask;
    private Task? _loadTask;
    private bool _closed;
    private bool _syncingPreferences;

    public int SampleCount => _samples.Count;
    public bool IsSyncingPreferences => _syncingPreferences;
    public bool IsExportSessionActive => _exportSamples is not null;
    public string StoreRoot => _store.Root;
    public bool IsClosed => _closed;

    public Task StartRestoreAsync() => _closed ? Task.CompletedTask : _loadTask ??= RestoreSamplesAsync();

    public async Task WaitForPendingWorkAsync()
    {
        await (_loadTask ?? Task.CompletedTask);
        Task pending;
        do { pending = _saveTask; await pending; }
        while (pending != _saveTask);
    }

    public DustTrainingSample? FindLastSample(Predicate<DustTrainingSample> match) => _samples.FindLast(match);

    public void RecordAndSave(DustTrainingSample sample)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var previous = _samples.Find(s => s.Identity == sample.Identity);
        if (ReferenceEquals(previous, sample)) return;
        if (previous is not null)
        {
            _samples.Remove(previous);
            previous.Dispose();
        }
        _samples.Add(sample);
        _saveTask = SaveSampleAsync(_saveTask, sample);
    }

    public async Task SyncPreferencesAsync(string configuredDirectory)
    {
        if (_closed || _syncingPreferences) return;
        _syncingPreferences = true;
        try
        {
            onChanged();
            string directory = DustTrainingStore.ResolveDir(configuredDirectory);
            await WaitForPendingWorkAsync();
            if (_closed) return;
            if (!DustTrainingStore.SameDirectory(_store.Root, directory))
            {
                _store = new(directory);
                ClearSamples();
                onChanged();
                _loadTask = null;
                await StartRestoreAsync();
            }
            if (!_closed && isRetentionEnabled()) TrimSamples();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { ReportStatus(Loc.T("无法读取已保留除尘样本：") + ex.Message); }
        finally
        {
            _syncingPreferences = false;
            if (!_closed) onChanged();
        }
    }

    public async Task ClearCacheAsync(string? directory = null)
    {
        directory ??= _store.Root;
        await WaitForPendingWorkAsync();
        bool active = DustTrainingStore.SameDirectory(directory, _store.Root);
        var store = active ? _store : new DustTrainingStore(directory);
        var leased = WorkspaceUsers().Distinct().ToArray();
        try
        {
            store.Clear(leased.Select(sample => sample.Workspace));
            if (active)
            {
                ClearSamples();
                if (!_closed) onChanged();
            }
        }
        finally
        {
            foreach (var sample in leased)
                if (Path.GetDirectoryName(sample.Workspace) is { } parent && DustTrainingStore.SameDirectory(parent, store.Root) &&
                    DustTrainingStore.IsRemoved(sample.Workspace)) sample.DeleteWhenReleased();
            if (active) RemoveUnavailableSamples();
        }
    }

    public bool TryBeginExportSession()
    {
        if (_closed || _syncingPreferences || IsExportSessionActive) return false;
        _exportSamples = [];
        onChanged();
        return true;
    }

    public void SetExportSelection(DustTrainingSample[] selected) => _exportSamples = selected;

    public void EndExportSession()
    {
        _exportSamples = null;
        if (!_closed) onChanged();
    }

    public List<DustTrainingSample> SnapshotExportCandidates(DustTrainingSample? activeDraftSample = null)
    {
        var candidates = _samples.ToList();
        if (activeDraftSample is not null)
        {
            candidates.RemoveAll(s => s.Identity == activeDraftSample.Identity);
            candidates.Add(activeDraftSample);
        }
        return candidates;
    }

    public void Dispose()
    {
        _closed = true;
        ClearSamples();
    }

    private void ClearSamples()
    {
        foreach (var sample in _samples) sample.Dispose();
        _samples.Clear();
    }

    private IEnumerable<DustTrainingSample> WorkspaceUsers() => _pendingSaves
        .Concat(_exportSamples ?? [])
        .Concat(getExternalWorkspaceUsers());

    private void TrimSamples()
    {
        _store.Trim(getBudgetBytes(), WorkspaceUsers().Select(sample => sample.Workspace));
        RemoveUnavailableSamples();
    }

    private void RemoveUnavailableSamples()
    {
        _samples.RemoveAll(sample =>
        {
            if (DustTrainingStore.IsAvailable(sample)) return false;
            sample.Dispose();
            return true;
        });
        if (!_closed) onChanged();
    }

    private async Task RestoreSamplesAsync()
    {
        var store = _store;
        try
        {
            var result = await Task.Run(() =>
            {
                var samples = store.Load(out int unavailable);
                return (Samples: samples, Unavailable: unavailable);
            }).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
            foreach (var sample in result.Samples)
            {
                if (_closed || _samples.Exists(s => s.Identity == sample.Identity)) sample.Dispose();
                else _samples.Add(sample);
            }
            if (result.Unavailable > 0)
                ReportStatus(Loc.T("部分已保留除尘样本无法读取，其余样本仍可导出。"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ReportStatus(Loc.T("无法读取已保留除尘样本：") + ex.Message); }
        if (!_closed) onChanged();
    }

    private async Task SaveSampleAsync(Task previous, DustTrainingSample sample)
    {
        _pendingSaves.Add(sample);
        var store = _store;
        try
        {
            string published;
            using (sample.Acquire())
            {
                await previous;
                await (_loadTask ?? Task.CompletedTask);
                var leased = WorkspaceUsers().Concat(_samples).Select(s => s.Workspace).ToArray();
                published = await Task.Run(() =>
                {
                    store.Save(sample, out string folder, leased);
                    return folder;
                }).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
                if (_closed) return;
                int index = _samples.IndexOf(sample);
                if (index >= 0)
                {
                    _samples[index] = DustTrainingStore.OpenPublishedSample(published, sample);
                    sample.Dispose();
                }
            }
            // Release the completed save's source before pruning. Reviews and exports can still use it.
            _pendingSaves.Remove(sample);
            if (Path.GetDirectoryName(sample.Workspace) is { } parent && DustTrainingStore.SameDirectory(parent, store.Root))
                store.PruneSuperseded(sample.Identity, published, WorkspaceUsers().Select(s => s.Workspace));
            TrimSamples();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        { ReportStatus(Loc.T("除尘修复已应用，但训练样本未能保留；请在退出前导出：") + ex.Message); }
        finally { _pendingSaves.Remove(sample); }
    }

    private void ReportStatus(string status)
    {
        if (!_closed) onStatus(status);
    }
}
