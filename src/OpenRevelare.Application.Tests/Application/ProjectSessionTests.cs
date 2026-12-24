using OpenRevelare.Application;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ProjectSessionTests
{
    private const string ProjectPath = "roll.ncproj";
    private static readonly DateTime SavedAt = new(2025, 1, 2, 3, 4, 5);

    [Fact]
    public async Task Idle_flush_waits_for_the_latest_edit()
    {
        long clock = 0;
        int writes = 0;
        var autosave = new AutoSaveCoordinator(() =>
        {
            writes++;
            return Task.CompletedTask;
        }, idleMs: 100, clockMs: () => clock);

        Assert.Null(autosave.TryStartIdleFlush());
        autosave.MarkDirty();
        clock = 50;
        autosave.MarkDirty();
        clock = 149;
        Assert.Null(autosave.TryStartIdleFlush());
        Assert.Equal(0, writes);

        clock = 150;
        Assert.True(await Assert.IsAssignableFrom<Task<bool>>(autosave.TryStartIdleFlush()));
        Assert.Null(autosave.TryStartIdleFlush());
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task Flush_waits_for_an_idle_write_then_saves_edits_made_during_it()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        var autosave = new AutoSaveCoordinator(() => ++writes == 1 ? gate.Task : Task.CompletedTask, idleMs: 0);

        autosave.MarkDirty();
        var idleWrite = Assert.IsAssignableFrom<Task<bool>>(autosave.TryStartIdleFlush());
        Assert.True(autosave.IsSaving);
        Assert.False(autosave.IsDirty);
        autosave.MarkDirty();
        Assert.True(autosave.IsDirty);
        Assert.Null(autosave.TryStartIdleFlush());

        Task<bool> flush = autosave.FlushAsync();
        Assert.False(flush.IsCompleted);
        gate.SetResult();
        Assert.True(await idleWrite);
        Assert.True(await flush);
        Assert.Equal(2, writes);
        Assert.False(autosave.IsDirty);
        Assert.False(autosave.IsSaving);
    }

    [Fact]
    public async Task Synchronous_completion_allows_the_next_flush()
    {
        int writes = 0;
        var autosave = new AutoSaveCoordinator(() =>
        {
            writes++;
            return Task.CompletedTask;
        });

        autosave.MarkDirty();
        Assert.True(await autosave.FlushAsync());
        Assert.True(await autosave.FlushAsync());
        Assert.Equal(1, writes);
        autosave.MarkDirty();
        Assert.True(await autosave.FlushAsync());
        Assert.Equal(2, writes);
    }

    [Fact]
    public async Task Failed_flush_keeps_the_autosave_dirty()
    {
        var autosave = new AutoSaveCoordinator(() => throw new IOException("locked"));
        autosave.MarkDirty();

        Assert.False(await autosave.FlushAsync());
        Assert.True(autosave.IsDirty);
        Assert.False(autosave.IsSaving);
    }

    [Fact]
    public async Task Discard_clears_pending_autosave()
    {
        int writes = 0;
        var autosave = new AutoSaveCoordinator(() =>
        {
            writes++;
            return Task.CompletedTask;
        }, idleMs: 0);
        autosave.MarkDirty();
        autosave.Discard();

        Assert.False(autosave.IsDirty);
        Assert.Null(autosave.TryStartIdleFlush());
        Assert.True(await autosave.FlushAsync());
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task Failed_in_flight_flush_after_discard_keeps_autosave_clean()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var autosave = new AutoSaveCoordinator(() => gate.Task, idleMs: 0);
        autosave.MarkDirty();
        var write = Assert.IsAssignableFrom<Task<bool>>(autosave.TryStartIdleFlush());
        Assert.True(autosave.IsSaving);

        autosave.Discard();
        gate.SetException(new IOException("locked"));

        Assert.False(await write);
        Assert.False(autosave.IsDirty);
        Assert.False(autosave.IsSaving);
        Assert.Null(autosave.TryStartIdleFlush());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task In_flight_flush_preserves_edits_made_after_discard(bool fail)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        var autosave = new AutoSaveCoordinator(() => ++writes == 1 ? gate.Task : Task.CompletedTask, idleMs: 0);
        autosave.MarkDirty();
        var write = Assert.IsAssignableFrom<Task<bool>>(autosave.TryStartIdleFlush());

        autosave.Discard();
        autosave.MarkDirty();
        if (fail) gate.SetException(new IOException("locked"));
        else gate.SetResult();

        Assert.Equal(!fail, await write);
        Assert.True(autosave.IsDirty);
        Assert.False(autosave.IsSaving);
        Assert.True(await autosave.FlushAsync());
        Assert.Equal(2, writes);
        Assert.False(autosave.IsDirty);
    }

    [Fact]
    public void AdoptLoaded_clears_dirty_flags_and_publishes_the_saved_state()
    {
        var session = new ProjectSession(now: () => SavedAt);
        session.MarkProjectDirty();
        var changes = new List<(ProjectSaveState State, DateTime? Time)>();
        session.StateChanged += () => changes.Add((session.SaveState, session.LastSaved));

        session.AdoptLoaded("loaded");

        Assert.Equal("loaded", session.SavedRevision);
        Assert.Equal(ProjectSaveState.Saved, session.SaveState);
        Assert.Equal(SavedAt, session.LastSaved);
        Assert.False(session.IsProjectDirty);
        Assert.False(session.IsSheetDirty);
        Assert.Equal((ProjectSaveState.Saved, (DateTime?)SavedAt), Assert.Single(changes));

        DateTime diskTime = SavedAt.AddMinutes(-1);
        session.AdoptLoaded("loaded", diskTime);
        Assert.Equal((ProjectSaveState.Saved, (DateTime?)diskTime), changes[1]);
    }

    [Fact]
    public void MarkProjectDirty_increments_revision_and_marks_project_and_sheet_pending()
    {
        var session = new ProjectSession(now: () => SavedAt);
        session.AdoptLoaded("loaded");
        long revision = session.Revision;

        session.MarkProjectDirty();
        Assert.Equal(revision + 1, session.Revision);
        Assert.True(session.IsProjectDirty);
        Assert.True(session.IsSheetDirty);
        Assert.Equal(ProjectSaveState.Pending, session.SaveState);
        Assert.Equal(SavedAt, session.LastSaved);

        session.MarkProjectDirty();
        Assert.Equal(revision + 2, session.Revision);
    }

    [Fact]
    public void Sheet_updates_track_dirty_and_retry_without_dirtying_the_project()
    {
        var session = new ProjectSession();
        Assert.False(session.TryBeginSheetUpdate());

        session.MarkSheetDirty();
        Assert.True(session.TryBeginSheetUpdate());
        Assert.False(session.IsSheetDirty);
        session.MarkSheetRetryNeeded();
        Assert.True(session.IsSheetDirty);
        Assert.False(session.IsProjectDirty);
        Assert.Equal(ProjectSaveState.None, session.SaveState);
    }

    [Fact]
    public async Task Revision_conflict_preserves_edits_and_the_expected_revision_until_retry_succeeds()
    {
        int writes = 0;
        var data = new Project.Data();
        var store = new FakeStore((path, snapshot, expectedRevision) =>
        {
            Assert.Equal(ProjectPath, path);
            Assert.Same(data, snapshot);
            Assert.Equal("loaded", expectedRevision);
            if (++writes == 1) throw new IOException("revision conflict");
            return Task.FromResult("saved");
        });
        DateTime previousSave = SavedAt.AddMinutes(-1);
        var session = new ProjectSession(store, () => SavedAt);
        session.AdoptLoaded("loaded", previousSave);
        Assert.False(await session.SaveIfDirtyAsync(ProjectPath, () => throw new InvalidOperationException()));
        session.MarkProjectDirty();

        await Assert.ThrowsAsync<IOException>(() => session.SaveIfDirtyAsync(ProjectPath, () => data));
        Assert.True(session.IsProjectDirty);
        Assert.Equal(ProjectSaveState.Failed, session.SaveState);
        Assert.Equal("revision conflict", session.SaveError);
        Assert.Equal("loaded", session.SavedRevision);
        Assert.Equal(previousSave, session.LastSaved);

        long revision = session.Revision;
        session.MarkProjectDirty();
        Assert.Equal(revision + 1, session.Revision);
        Assert.Equal(ProjectSaveState.Failed, session.SaveState);
        Assert.Equal("revision conflict", session.SaveError);

        Assert.True(await session.SaveIfDirtyAsync(ProjectPath, () => data, onSaved: snapshot =>
        {
            Assert.Same(data, snapshot);
            Assert.Equal("saved", session.SavedRevision);
        }));
        Assert.False(session.IsProjectDirty);
        Assert.Equal(ProjectSaveState.Saved, session.SaveState);
        Assert.Empty(session.SaveError);
        Assert.Equal(SavedAt, session.LastSaved);
        Assert.Equal(2, writes);
    }

    [Fact]
    public async Task Close_flushes_again_when_a_project_edit_lands_during_the_write()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        var store = new FakeStore((_, _, expectedRevision) =>
        {
            if (++writes == 1)
            {
                Assert.Null(expectedRevision);
                return gate.Task;
            }
            Assert.Equal("first", expectedRevision);
            return Task.FromResult("second");
        });
        var session = new ProjectSession(store, () => SavedAt);
        session.BeginNewProject();
        Assert.Equal(ProjectSaveState.Pending, session.SaveState);
        Assert.False(session.IsSheetDirty);

        Task<bool> closing = session.FlushUntilProjectCleanAsync(async () =>
        {
            bool written = await session.SaveIfDirtyAsync(ProjectPath, () => new Project.Data());
            if (writes == 1)
            {
                Assert.True(session.IsProjectDirty);
                Assert.Equal(ProjectSaveState.Pending, session.SaveState);
                Assert.Null(session.LastSaved);
            }
            return written;
        });
        Assert.Equal(ProjectSaveState.Saving, session.SaveState);
        Assert.False(session.IsProjectDirty);
        session.MarkProjectDirty();

        gate.SetResult("first");
        Assert.True(await closing);
        Assert.Equal(2, writes);
        Assert.Equal("second", session.SavedRevision);
        Assert.False(session.IsProjectDirty);
        Assert.Equal(ProjectSaveState.Saved, session.SaveState);
    }

    [Fact]
    public void IsSameProjectPath_resolves_relative_paths_and_uses_platform_case_comparison()
    {
        string absolutePath = Path.GetFullPath(ProjectPath);
        Assert.True(ProjectSession.IsSameProjectPath(absolutePath, Path.Combine("subfolder", "..", ProjectPath)));
        Assert.Equal(OperatingSystem.IsWindows(), ProjectSession.IsSameProjectPath(absolutePath, "ROLL.NCPROJ"));
        Assert.False(ProjectSession.IsSameProjectPath(absolutePath, "other.ncproj"));
        Assert.False(ProjectSession.IsSameProjectPath(null, ProjectPath));
    }

    [Fact]
    public async Task Checked_snapshot_advances_saved_revision_and_reset_clears_save_status()
    {
        var data = new Project.Data();
        var store = new FakeStore((path, snapshot, expectedRevision) =>
        {
            Assert.Equal(ProjectPath, path);
            Assert.Same(data, snapshot);
            Assert.Equal("loaded", expectedRevision);
            return Task.FromResult("checked");
        });
        var session = new ProjectSession(store, () => SavedAt);
        session.AdoptLoaded("loaded");
        Assert.Equal("checked", await session.SaveCheckedSnapshotAsync(ProjectPath, data));
        Assert.Equal("checked", session.SavedRevision);
        Assert.Equal(ProjectSaveState.Saved, session.SaveState);
        Assert.Equal(SavedAt, session.LastSaved);

        session.MarkProjectDirty();
        await Assert.ThrowsAsync<IOException>(() => session.SaveIfDirtyAsync(ProjectPath, () => data,
            writerOverride: (_, _, _) => throw new IOException("locked")));
        long revision = session.Revision;
        session.Reset();

        Assert.Equal(revision, session.Revision);
        Assert.Null(session.SavedRevision);
        Assert.Null(session.LastSaved);
        Assert.Empty(session.SaveError);
        Assert.Equal(ProjectSaveState.None, session.SaveState);
        Assert.False(session.IsProjectDirty);
        Assert.False(session.IsSheetDirty);
    }

    private sealed class FakeStore(Func<string, Project.Data, string?, Task<string>> save) : IProjectStore
    {
        public Task<(Project.Data Data, string Revision)> LoadWithRevisionAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<string> SaveIfUnchangedAsync(string path, Project.Data data, string? expectedRevision, CancellationToken ct = default)
            => save(path, data, expectedRevision);

        public Task SaveCopyAsync(string path, Project.Data data, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
