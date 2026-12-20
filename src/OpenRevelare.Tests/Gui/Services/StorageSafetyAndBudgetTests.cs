using System.Diagnostics;
using System.Text.Json;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class StorageSafetyAndBudgetTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("revelare-storage-test-").FullName;

    [Fact]
    public void SheetStoreTrimsAndClearsOnlyOwnedSheets()
    {
        string ordinaryPhoto = Write(_root, "user-export.jpg", "keep this photo");
        string owned = SheetStore.ResolveDir(_root);
        Assert.Equal(Path.Combine(_root, ".revelare-sheets"), owned);
        Assert.Equal(owned, SheetStore.ResolveDir(owned + Path.DirectorySeparatorChar));

        string old = Write(owned, "old.jpg", "1234");
        string current = Write(owned, "current.jpg", "5678");
        string stale = Write(owned, $"{ExportFile.TempPrefix}{int.MaxValue}-1-stale.tmp", "abandoned export staging");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-8));
        string fresh = Write(owned, $"{ExportFile.TempPrefix}{Environment.ProcessId}-2-fresh.jpg", "active export staging");
        string other = Write(owned, "notes.txt", "unrelated");
        Assert.Equal(8, SheetStore.TotalBytes(_root));

        SheetStore.Trim(_root, 4);
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(current));
        Assert.Equal("keep this photo", File.ReadAllText(ordinaryPhoto));

        Assert.Equal(1, SheetStore.Clear(owned));
        Assert.Equal(0, SheetStore.TotalBytes(_root));
        Assert.Equal("keep this photo", File.ReadAllText(ordinaryPhoto));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void DngCacheReportsPersistentUsageBeforeFirstDecodeAndClearsOnlySelectedMode()
    {
        string shared = DngCache.ConfiguredDirectory(_root, persistent: true);
        string session = DngCache.ConfiguredDirectory(_root, persistent: false);
        string persistent = Write(shared, "cached.dng", "12345");
        string temporary = Write(session, "cached.dng", "123");
        string source = Write(_root, "original.dng", "source");
        string live = Write(shared, $"cached.dng.{Environment.ProcessId}.part", "1");
        string locked = Write(shared, "locked.dng", "keep while locked");
        using var active = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(23, DngCache.CurrentBytes(_root, persistent: true));
        Assert.Equal(3, DngCache.CurrentBytes(_root, persistent: false));
        Assert.Equal(1, DngCache.Clear(_root, persistent: true));
        Assert.False(File.Exists(persistent));
        Assert.True(File.Exists(temporary));
        Assert.True(File.Exists(live));
        Assert.True(File.Exists(locked));
        Assert.Equal("source", File.ReadAllText(source));
    }

    [Fact]
    public void DngCacheSweepsEachRootAndRemovesFailedConversionPartials()
    {
        foreach (string location in new[] { Path.Combine(_root, "first"), Path.Combine(_root, "second") })
        {
            string shared = DngCache.ConfiguredDirectory(location, persistent: true);
            string session = DngCache.ConfiguredDirectory(location, persistent: false);
            string deadShared = Write(shared, $"crashed.dng.{int.MaxValue}.part", "abandoned");
            string deadSession = Write(session, $"crashed.dng.{int.MaxValue}.part", "abandoned");
            string deadRoot = Path.Combine(Path.GetDirectoryName(shared)!, $"s-{int.MaxValue}-1");
            Write(deadRoot, "old.dng", "abandoned");
            string live = Write(shared, $"other.dng.{Environment.ProcessId}.part", "working");
            string unknown = Write(shared, "legacy.part", "abandoned");
            File.SetLastWriteTimeUtc(unknown, DateTime.UtcNow.AddDays(-2));
            string source = Write(location, "source.raf", "raw");
            string? partial = null;

            Assert.Null(DngCache.GetOrConvert(source, path =>
            {
                partial = path;
                File.WriteAllText(path, "incomplete");
                throw new OperationCanceledException();
            }, location, persistent: true));

            Assert.NotNull(partial);
            Assert.False(File.Exists(partial));
            Assert.False(File.Exists(deadShared));
            Assert.False(File.Exists(deadSession));
            Assert.False(Directory.Exists(deadRoot));
            Assert.False(File.Exists(unknown));
            Assert.True(File.Exists(live));
        }
    }

    [Fact]
    public void AppTempSweepsDeadAndReusedPidsButPreservesLiveUnverifiableAndLockedWorkspaces()
    {
        var temp = new AppTempStorage(_root);
        using var process = Process.GetCurrentProcess();
        string live = temp.CreateWorkspace("tiles").FullName;
        string dead = WorkspaceWithOwner(temp, int.MaxValue, 1);
        string reused = WorkspaceWithOwner(temp, process.Id, process.StartTime.ToUniversalTime().AddHours(-1).Ticks);
        string unverifiable = temp.CreateWorkspace("tiles").FullName;
        File.WriteAllText(Path.Combine(unverifiable, ".owner.json"), "broken metadata");
        Directory.SetLastWriteTimeUtc(unverifiable, DateTime.UtcNow.AddDays(-2));
        string locked = WorkspaceWithOwner(temp, int.MaxValue, 1);
        string lockedFile = Write(locked, "in-use", "child data");
        string unlockedFile = Write(locked, "other-data", "keep the entire workspace");
        using (File.Open(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            temp.SweepOrphans();
            Assert.True(File.Exists(unlockedFile));
            Assert.True(File.Exists(lockedFile));
        }
        Assert.False(Directory.Exists(dead));
        Assert.False(Directory.Exists(reused));
        Assert.True(Directory.Exists(live));
        Assert.True(Directory.Exists(unverifiable));
        Assert.True(temp.TotalBytes() > 0);

        temp.SweepOrphans();
        Assert.False(Directory.Exists(locked));
        temp.ReleaseWorkspace(live);
        Assert.False(Directory.Exists(live));
        Assert.True(Directory.Exists(unverifiable));
    }

    [Fact]
    public void PureNegCleanupPreservesCurrentRecentStagingAndLockedVersions()
    {
        Write(Path.Combine(_root, "pureneg-current"), "installed", "current");
        Write(Path.Combine(_root, "pureneg-old"), "installed", "obsolete");
        Write(Path.Combine(_root, "other-component"), "installed", "other");
        string recent = Path.Combine(_root, "pureneg-current.install-recent");
        Write(recent, "download", "installing");
        string abandoned = Path.Combine(_root, "pureneg-old.install-abandoned");
        Write(abandoned, "download", "abandoned");
        Directory.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-2));
        string leased = Path.Combine(_root, "pureneg-leased");
        Write(leased, "installed", "live");
        using (File.Open(Write(_root, ".pureneg-leased.lock", ""), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            PureNegComponent.CleanupOldVersions(_root, "pureneg-current");
            Assert.True(Directory.Exists(leased));
        }
        Assert.True(Directory.Exists(Path.Combine(_root, "pureneg-current")));
        Assert.True(Directory.Exists(Path.Combine(_root, "other-component")));
        Assert.True(Directory.Exists(recent));
        Assert.False(Directory.Exists(abandoned));
        Assert.False(Directory.Exists(Path.Combine(_root, "pureneg-old")));

        PureNegComponent.CleanupOldVersions(_root, "pureneg-current");
        Assert.False(Directory.Exists(leased));
    }

    [Fact]
    public void DustReviewDraftCacheEvictsByBytesAndAllowsOneOversizedDraft()
    {
        var evicted = new List<byte[]>();
        var drafts = new DustReviewDraftCache<string, byte[]>(12, evicted.Add, maxTotalBytes: 15,
            sizeOf: draft => draft.LongLength);
        var a = new byte[6];
        var b = new byte[6];
        var c = new byte[6];
        drafts.Put("a", a);
        drafts.Put("b", b);
        drafts.Put("a", a); // Refresh the LRU position without releasing this draft.
        drafts.Put("c", c);
        Assert.Same(b, Assert.Single(evicted));
        Assert.Equal(12, drafts.TotalBytes);

        var large = new byte[16];
        drafts.Put("c", large);
        Assert.Same(large, Assert.Single(drafts.Values));
        Assert.Equal(16, drafts.TotalBytes);
        Assert.True(drafts.TryTake("c", out _));
        Assert.Equal(0, drafts.TotalBytes);
    }

    private static string WorkspaceWithOwner(AppTempStorage temp, int pid, long startTimeTicks)
    {
        string path = temp.CreateWorkspace("tiles").FullName;
        File.WriteAllText(Path.Combine(path, ".owner.json"), JsonSerializer.Serialize(new
        {
            pid, startTimeTicks, createdUtc = DateTime.UtcNow.AddDays(-1),
        }));
        return path;
    }

    private static string Write(string directory, string name, string contents)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
