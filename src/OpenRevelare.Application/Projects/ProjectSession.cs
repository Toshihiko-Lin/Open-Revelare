using OpenRevelare.Core;

namespace OpenRevelare.Application;

public enum ProjectSaveState { None, Pending, Saving, Saved, Failed }

/// <summary>Tracks edits and persistence for the active project on the caller's owning context.</summary>
public sealed class ProjectSession
{
    private readonly IProjectStore _store;
    private readonly Func<DateTime> _now;

    public ProjectSession(IProjectStore? store = null, Func<DateTime>? now = null)
    {
        _store = store ?? FileProjectStore.Instance;
        _now = now ?? (() => DateTime.Now);
    }

    public long Revision { get; private set; }
    public string? SavedRevision { get; private set; }
    public bool IsProjectDirty { get; private set; }
    public bool IsSheetDirty { get; private set; }
    public ProjectSaveState SaveState { get; private set; }
    public string SaveError { get; private set; } = "";
    public DateTime? LastSaved { get; private set; }

    public event Action? StateChanged;

    public void Reset()
    {
        SavedRevision = null;
        IsProjectDirty = false;
        IsSheetDirty = false;
        SetSaveState(ProjectSaveState.None, lastSaved: null);
    }

    public void AdoptLoaded(string loadedRevision, DateTime? lastSaved = null)
    {
        SavedRevision = loadedRevision;
        IsProjectDirty = false;
        IsSheetDirty = false;
        SetSaveState(ProjectSaveState.Saved, lastSaved ?? _now());
    }

    public void BeginNewProject()
    {
        SavedRevision = null;
        IsProjectDirty = true;
        IsSheetDirty = false;
        SetSaveState(ProjectSaveState.Pending, lastSaved: null);
    }

    public void MarkProjectDirty()
    {
        Revision++;
        IsProjectDirty = true;
        IsSheetDirty = true;
        if (SaveState != ProjectSaveState.Failed)
            SetSaveState(ProjectSaveState.Pending, LastSaved);
    }

    public void MarkSheetDirty() => IsSheetDirty = true;

    public bool TryBeginSheetUpdate()
    {
        if (!IsSheetDirty) return false;
        IsSheetDirty = false;
        return true;
    }

    public void MarkSheetRetryNeeded() => IsSheetDirty = true;

    public static bool IsSameProjectPath(string? activeProjectPath, string candidatePath)
        => activeProjectPath is not null && Path.GetFullPath(activeProjectPath).Equals(
            Path.GetFullPath(candidatePath),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public async Task<bool> SaveIfDirtyAsync(
        string projectPath,
        Func<Project.Data> buildData,
        Func<string, Project.Data, string?, Task<string>>? writerOverride = null,
        Action<Project.Data>? onSaved = null,
        CancellationToken ct = default)
    {
        if (!IsProjectDirty) return false;

        Project.Data data = buildData();
        IsProjectDirty = false;
        SetSaveState(ProjectSaveState.Saving, LastSaved);
        try
        {
            SavedRevision = await (writerOverride?.Invoke(projectPath, data, SavedRevision)
                ?? _store.SaveIfUnchangedAsync(projectPath, data, SavedRevision, ct));
        }
        catch (Exception ex)
        {
            IsProjectDirty = true;
            SetSaveState(ProjectSaveState.Failed, LastSaved, ex.Message);
            throw;
        }

        onSaved?.Invoke(data);
        if (IsProjectDirty)
            SetSaveState(ProjectSaveState.Pending, LastSaved);
        else
            SetSaveState(ProjectSaveState.Saved, _now());
        return true;
    }

    public async Task<string> SaveCheckedSnapshotAsync(string projectPath, Project.Data data, CancellationToken ct = default)
    {
        SavedRevision = await _store.SaveIfUnchangedAsync(projectPath, data, SavedRevision, ct);
        return SavedRevision;
    }

    public Task SaveCopyAsync(string path, Project.Data data, CancellationToken ct = default)
        => _store.SaveCopyAsync(path, data, ct);

    public Task<(Project.Data Data, string Revision)> LoadWithRevisionAsync(string path, CancellationToken ct = default)
        => _store.LoadWithRevisionAsync(path, ct);

    public async Task<bool> FlushUntilProjectCleanAsync(Func<Task<bool>> flushAsync)
    {
        do
        {
            if (!await flushAsync()) return false;
        } while (IsProjectDirty);
        return true;
    }

    private void SetSaveState(ProjectSaveState state, DateTime? lastSaved, string error = "")
    {
        if (SaveState == state && LastSaved == lastSaved && SaveError == error) return;

        SaveState = state;
        SaveError = error;
        LastSaved = lastSaved;
        StateChanged?.Invoke();
    }
}
