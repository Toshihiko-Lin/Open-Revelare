using System.Threading.Channels;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class DustTrainingSessionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("training-session-").FullName;
    private string Cache => Path.Combine(_root, "cache");

    [Fact]
    public async Task Restore_loads_one_sample_per_identity()
    {
        var store = new DustTrainingStore(Cache);
        using var original = MakeSample("original");
        store.Save(original, out string published);
        using var revision = MakeSample("revision", original.Identity);
        store.Save(revision, [published]);
        using var other = MakeSample("other");
        store.Save(other);
        Assert.Equal(3, Directory.GetDirectories(Cache).Length);

        using var session = NewSession();
        await session.StartRestoreAsync();

        Assert.Equal(2, session.SampleCount);
        Assert.Equal(new[] { original.Identity, other.Identity }.Order(),
            session.SnapshotExportCandidates().Select(sample => sample.Identity).Order());
    }

    [Fact]
    public Task Restore_ignores_results_and_callbacks_after_dispose() => RunInSessionContextAsync(async () =>
    {
        var store = new DustTrainingStore(Cache);
        using var original = MakeSample("retained");
        store.Save(original, out string published);
        Directory.CreateDirectory(Path.Combine(Cache, "sample-incomplete"));
        int changes = 0;
        var statuses = new List<string>();
        using var session = new DustTrainingSession(Cache, () => [], () => long.MaxValue, () => true,
            () => changes++, statuses.Add);

        Task restore = session.StartRestoreAsync();
        Assert.False(restore.IsCompleted);
        session.Dispose();
        await session.WaitForPendingWorkAsync();

        Assert.True(restore.IsCompletedSuccessfully);
        Assert.True(session.IsClosed);
        Assert.Empty(session.SnapshotExportCandidates());
        Assert.Equal(0, changes);
        Assert.Empty(statuses);
        Assert.True(Directory.Exists(published));
    });

    [Fact]
    public Task Save_holds_replaced_source_and_wait_drains_work_queued_after_it_started() => RunInSessionContextAsync(async () =>
    {
        using var session = NewSession();
        using var original = MakeSample("original");
        using var revision = MakeSample("revision", original.Identity);
        session.RecordAndSave(original);
        Task drain = session.WaitForPendingWorkAsync();
        Assert.False(drain.IsCompleted);

        session.RecordAndSave(revision);
        Assert.Same(revision, Assert.Single(session.SnapshotExportCandidates()));
        Assert.True(Directory.Exists(original.Workspace));
        await drain;

        Assert.False(Directory.Exists(original.Workspace));
        Assert.False(Directory.Exists(revision.Workspace));
        var retained = Assert.Single(session.SnapshotExportCandidates());
        Assert.Equal(revision.Identity, retained.Identity);
        Assert.Equal("revision", retained.Label);
        Assert.Equal(Cache, Path.GetDirectoryName(retained.Workspace));
        Assert.Equal(retained.Workspace, Assert.Single(Directory.GetDirectories(Cache)));
        using var restored = Assert.Single(new DustTrainingStore(Cache).Load(out int unavailable));
        Assert.Equal(0, unavailable);
        Assert.Equal(retained.Label, restored.Label);
    });

    [Fact]
    public async Task Preference_sync_switches_directories_and_trims_when_retention_is_enabled()
    {
        using var old = MakeSample("old directory");
        new DustTrainingStore(Cache).Save(old, out string oldWorkspace);
        var newStore = new DustTrainingStore(Path.Combine(_root, "new-cache"));
        using var first = MakeSample("first in new directory");
        using var second = MakeSample("second in new directory");
        newStore.Save(first);
        newStore.Save(second);
        bool retention = false;
        using var session = NewSession(budget: 1, isRetentionEnabled: () => retention);
        await session.StartRestoreAsync();
        var oldSample = Assert.Single(session.SnapshotExportCandidates());

        await session.SyncPreferencesAsync(newStore.Root);

        Assert.Equal(newStore.Root, session.StoreRoot);
        Assert.False(session.IsSyncingPreferences);
        Assert.Throws<ObjectDisposedException>(() => oldSample.Acquire());
        Assert.True(Directory.Exists(oldWorkspace));
        Assert.Equal(2, session.SampleCount);
        Assert.All(session.SnapshotExportCandidates(), sample => Assert.Equal(newStore.Root, Path.GetDirectoryName(sample.Workspace)));

        retention = true;
        await session.SyncPreferencesAsync(newStore.Root);

        Assert.False(session.IsSyncingPreferences);
        Assert.Equal(Assert.Single(Directory.GetDirectories(newStore.Root)),
            Assert.Single(session.SnapshotExportCandidates()).Workspace);
        Assert.True(Directory.Exists(oldWorkspace));
    }

    [Fact]
    public async Task Clear_removes_unleased_workspaces_and_defers_removing_draft_and_export_workspaces()
    {
        var store = new DustTrainingStore(Cache);
        using var unleased = MakeSample("unleased");
        using var draftSource = MakeSample("draft");
        using var exportSource = MakeSample("export");
        store.Save(unleased, out string unleasedWorkspace);
        store.Save(draftSource);
        store.Save(exportSource);
        DustTrainingSample? draft = null;
        using var session = NewSession(getExternalWorkspaceUsers: () => draft is null ? [] : [draft]);
        await session.StartRestoreAsync();
        var retained = session.SnapshotExportCandidates().Single(sample => sample.Identity == draftSource.Identity);
        using var review = retained.ForkReview(retained.Final, retained.History);
        draft = review;
        var exporting = session.SnapshotExportCandidates().Single(sample => sample.Identity == exportSource.Identity);
        using var exportLease = exporting.Acquire();
        Assert.True(session.TryBeginExportSession());
        Assert.False(session.TryBeginExportSession());
        session.SetExportSelection([exporting]);

        await session.ClearCacheAsync();

        Assert.Equal(0, session.SampleCount);
        Assert.False(Directory.Exists(unleasedWorkspace));
        Assert.True(File.Exists(review.Detection.SourcePath));
        Assert.True(File.Exists(exporting.Detection.SourcePath));
        Assert.True(DustTrainingStore.IsRemoved(review.Workspace));
        Assert.True(DustTrainingStore.IsRemoved(exporting.Workspace));
        Assert.Empty(store.Load(out _));

        review.Dispose();
        exportLease.Dispose();
        session.EndExportSession();
        Assert.False(session.IsExportSessionActive);
        Assert.False(Directory.Exists(review.Workspace));
        Assert.False(Directory.Exists(exporting.Workspace));
    }

    [Fact]
    public async Task Export_snapshot_overlays_active_draft_by_identity()
    {
        using var original = MakeSample("retained");
        using var other = MakeSample("unrelated");
        using var draft = MakeSample("draft", original.Identity);
        var store = new DustTrainingStore(Cache);
        store.Save(original);
        store.Save(other);
        using var session = NewSession();
        await session.StartRestoreAsync();

        var candidates = session.SnapshotExportCandidates(draft);

        Assert.Equal(2, candidates.Count);
        Assert.Same(draft, candidates.Single(sample => sample.Identity == original.Identity));
        Assert.Contains(candidates, sample => sample.Identity == other.Identity);
        Assert.Equal("retained", session.SnapshotExportCandidates().Single(sample => sample.Identity == original.Identity).Label);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private DustTrainingSession NewSession(long budget = long.MaxValue, Func<bool>? isRetentionEnabled = null,
        Func<IEnumerable<DustTrainingSample>>? getExternalWorkspaceUsers = null) =>
        new(Cache, getExternalWorkspaceUsers ?? (() => []), () => budget, isRetentionEnabled ?? (() => true),
            () => { }, status => Assert.Fail(status));

    private DustTrainingSample MakeSample(string label, string? identity = null)
    {
        string workspace = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))).FullName;
        string source = Path.Combine(workspace, "source.tiff");
        string runs = Path.Combine(workspace, "runs.bin");
        File.WriteAllText(source, label);
        File.WriteAllBytes(runs, [0]);
        var mask = new DustMask(2, 2, (0, 0, 1, 1), []);
        return new(new object(), label, workspace, new(SourceStamp.Capture(source), 2, 2, mask.Bounds),
            new(source, runs, 2, 2, [], false), mask, new(2, 2, null, null, null, 0, 0, false, false, 0, null),
            [], identity: identity);
    }

    private static async Task RunInSessionContextAsync(Func<Task> test)
    {
        // Hold background continuations until the initial calls finish, as on the window's UI context.
        var context = new SessionContext();
        Task pending = context.Run(test);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!pending.IsCompleted)
        {
            var callback = await context.Callbacks.Reader.ReadAsync(timeout.Token);
            context.Run(callback);
        }
        await pending;
    }

    private sealed class SessionContext : SynchronizationContext
    {
        public Channel<Action> Callbacks { get; } = Channel.CreateUnbounded<Action>();

        public override void Post(SendOrPostCallback callback, object? state) =>
            Callbacks.Writer.TryWrite(() => callback(state));

        public Task Run(Func<Task> action)
        {
            Task pending = Task.CompletedTask;
            Run(() => { pending = action(); });
            return pending;
        }

        public void Run(Action action)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { action(); }
            finally { SetSynchronizationContext(previous); }
        }
    }
}
