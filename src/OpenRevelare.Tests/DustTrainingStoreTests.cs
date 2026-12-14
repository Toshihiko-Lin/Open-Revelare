using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class DustTrainingStoreTests
{
    [Fact]
    public void Retention_is_opt_in_for_new_and_existing_settings()
    {
        var legacy = JsonSerializer.Deserialize<Settings.Model>("{\"CachePersistent\":true}");
        Assert.NotNull(legacy);
        foreach (var settings in new[] { new Settings.Model(), legacy })
        {
            Assert.False(settings.DustTrainingRetentionEnabled);
            Assert.Equal("", settings.DustTrainingDirectory);
            Assert.Equal(2, settings.DustTrainingBudgetGb);
        }
    }

    [Fact]
    public void Directory_resolution_uses_the_existing_default_or_a_trimmed_override()
    {
        string custom = Path.Combine(Path.GetTempPath(), "custom-training-store");
        Assert.Equal(Path.Combine(Settings.DataDir, "pureneg-training-samples"), DustTrainingStore.DefaultDir);
        Assert.Equal(DustTrainingStore.DefaultDir, DustTrainingStore.ResolveDir());
        Assert.Equal(DustTrainingStore.DefaultDir, DustTrainingStore.ResolveDir(""));
        Assert.Equal(DustTrainingStore.DefaultDir, DustTrainingStore.ResolveDir("  \t"));
        Assert.Equal(custom, DustTrainingStore.ResolveDir($"  {custom}  "));
        Assert.Equal(custom, new DustTrainingStore(custom).Root);
    }

    [Fact]
    public void Total_bytes_counts_only_files_in_active_sample_folders()
    {
        string root = Directory.CreateTempSubdirectory("training-usage-").FullName;
        try
        {
            string first = MakeSizedFolder(root, "sample-first", 10);
            MakeSizedFolder(first, "nested", 20);
            MakeSizedFolder(root, "sample-second", 30);
            string removed = MakeSizedFolder(root, "sample-removed", 40);
            File.WriteAllText(Path.Combine(removed, ".removed"), "");
            MakeSizedFolder(root, ".unfinished.partial", 50);
            File.WriteAllBytes(Path.Combine(root, "unrelated.bin"), new byte[60]);

            Assert.Equal(60, DustTrainingStore.TotalBytes(root));
            Assert.Equal(0, DustTrainingStore.TotalBytes(Path.Combine(root, "missing")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Restart_restores_complete_samples_and_exports_after_original_workspace_is_deleted()
    {
        string root = Directory.CreateTempSubdirectory("training-restart-").FullName;
        try
        {
            var store = new DustTrainingStore(Path.Combine(root, "cache"));
            var sample = MakeSample(root);
            var editor = new DustMaskEditor(sample.Automatic);
            Assert.True(editor.Paint([new(8, 6, 2, 0, 0, 2)], false));
            sample.UpdateReview(editor.Mask, editor.History);
            string expected = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sample.Detection.SourcePath)));
            var geometry = sample.Geometry;
            store.Save(sample, out string published);
            using var sessionCopy = DustTrainingStore.OpenPublishedSample(published, sample);
            sample.Dispose();
            Assert.False(Directory.Exists(sample.Workspace));
            Assert.Equal(sample.FrameKey, sessionCopy.FrameKey);
            Assert.Equal(sample.Final.ContentHash, sessionCopy.Final.ContentHash);
            Assert.True(DustTrainingStore.IsAvailable(sessionCopy));
            Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sessionCopy.Detection.SourcePath))));

            var restored = Assert.Single(new DustTrainingStore(Path.Combine(root, "cache")).Load(out int unavailable));
            Assert.Equal(0, unavailable);
            Assert.Equal(sample.Identity, restored.Identity);
            Assert.Equal(sample.Input.Stamp, restored.Input.Stamp);
            Assert.Equal(sample.Input.Bounds, restored.Input.Bounds);
            Assert.Equal(sample.Input.ThumbnailPng, restored.Input.ThumbnailPng);
            Assert.True(DustTrainingStore.SameGeometry(geometry, restored.Geometry));
            Assert.Equal(sample.Final.ContentHash, restored.Final.ContentHash);
            Assert.Single(restored.History);
            using (var batch = new DustTrainingBatch([new(restored, new(true, false), true)]))
            {
                restored.Dispose(); // Simulates a window closing while export holds its lease.
                string exported = batch.Export(root, CancellationToken.None);
                string pack = Assert.Single(Directory.GetDirectories(exported));
                Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(pack, "source.tiff")))));
                Assert.True(File.Exists(Path.Combine(pack, "strokes.json")));
                Assert.True(File.Exists(Path.Combine(pack, "fibre-map.u8.gz")));
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(pack, "pack.json")));
                Assert.True(json.RootElement.GetProperty("openRevelare").GetProperty("manualChanges").GetBoolean());
            }
            Assert.Single(store.Load(out _)); // Disposing a restored sample never deletes its cache.
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Revised_samples_restore_only_the_latest_version_and_keep_unrelated_samples()
    {
        string root = Directory.CreateTempSubdirectory("training-versions-").FullName;
        try
        {
            var store = new DustTrainingStore(Path.Combine(root, "cache"));
            using var original = MakeSample(root);
            store.Save(original);
            string originalFolder = Assert.Single(Directory.GetDirectories(store.Root));
            var edit = new DustMaskEditor(original.Automatic);
            Assert.True(edit.Paint([new(6, 6, 2, 0, 0, 2)], false));
            using var revision = original.ForkReview(edit.Mask, edit.History);
            store.Save(revision);
            Assert.False(Directory.Exists(originalFolder));
            using var other = MakeSample(root);
            store.Save(other);
            Assert.Equal(2, Directory.GetDirectories(store.Root, "sample-*").Length);
            var loaded = store.Load(out int unavailable);
            Assert.Equal(0, unavailable);
            Assert.Equal(2, loaded.Count);
            Assert.Equal(edit.Mask.ContentHash, loaded.Single(s => s.Identity == original.Identity).Final.ContentHash);
            foreach (var sample in loaded) sample.Dispose();
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Saving_a_revision_preserves_its_leased_predecessor_until_it_can_be_pruned()
    {
        string root = Directory.CreateTempSubdirectory("training-leased-revision-").FullName;
        try
        {
            var store = new DustTrainingStore(Path.Combine(root, "cache"));
            using var original = MakeSample(root);
            store.Save(original);
            using var retained = Assert.Single(store.Load(out _));
            using var review = retained.ForkReview(retained.Final, retained.History);

            store.Save(review, [retained.Workspace + Path.DirectorySeparatorChar]);
            Assert.Equal(2, Directory.GetDirectories(store.Root, "sample-*").Length);
            Assert.True(File.Exists(retained.Detection.SourcePath));
            Assert.False(File.Exists(Path.Combine(retained.Workspace, ".removed")));
            using (var latest = Assert.Single(store.Load(out _))) Assert.NotEqual(retained.Workspace, latest.Workspace);

            review.Dispose();
            retained.Dispose();
            store.Save(original);
            Assert.Single(Directory.GetDirectories(store.Root, "sample-*"));
            Assert.False(Directory.Exists(retained.Workspace));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Trim_evicts_oldest_first_and_preserves_leases_and_the_newest_sample()
    {
        string root = Directory.CreateTempSubdirectory("training-trim-").FullName;
        try
        {
            var store = new DustTrainingStore(root);
            var date = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string leased = MakeSizedFolder(root, "sample-leased", 40);
            WriteSavedTime(leased, date);
            string oldest = MakeSizedFolder(root, "sample-oldest", 40);
            File.WriteAllText(Path.Combine(oldest, "sample.json.gz"), "invalid gzip");
            Directory.SetLastWriteTimeUtc(oldest, date.AddDays(1));
            string middle = MakeSizedFolder(root, "sample-middle", 40);
            WriteSavedTime(middle, date.AddDays(2));
            string newest = MakeSizedFolder(root, "sample-newest", 200);
            WriteSavedTime(newest, date.AddDays(3));
            // Deliberately invert the directory timestamps for valid snapshots.
            Directory.SetLastWriteTimeUtc(middle, date.AddDays(-1));
            Directory.SetLastWriteTimeUtc(newest, date.AddDays(-2));
            string stale = MakeSizedFolder(root, "sample-stale", 40);
            File.WriteAllText(Path.Combine(stale, ".removed"), "");
            string staleLeased = MakeSizedFolder(root, "sample-stale-leased", 40);
            File.WriteAllText(Path.Combine(staleLeased, ".removed"), "");

            store.Trim(0);
            Assert.True(Directory.Exists(oldest));
            store.Trim(DustTrainingStore.TotalBytes(root) - 1, [leased, staleLeased]);
            Assert.False(Directory.Exists(oldest));
            Assert.False(Directory.Exists(stale));
            Assert.True(Directory.Exists(staleLeased));
            Assert.True(Directory.Exists(middle));
            Assert.True(Directory.Exists(leased));

            store.Trim(1, [leased]);
            Assert.False(Directory.Exists(middle));
            Assert.False(Directory.Exists(staleLeased));
            Assert.True(Directory.Exists(leased));
            store.Trim(1);
            Assert.Equal(newest, Assert.Single(Directory.GetDirectories(root)));
            Assert.True(DustTrainingStore.TotalBytes(root) > 1);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Incomplete_and_corrupt_snapshots_do_not_hide_good_samples_and_failed_saves_leave_no_partial_entry()
    {
        string root = Directory.CreateTempSubdirectory("training-corrupt-").FullName;
        try
        {
            string cache = Path.Combine(root, "cache");
            var store = new DustTrainingStore(cache);
            using var sample = MakeSample(root);
            store.Save(sample);
            string bad = Directory.CreateDirectory(Path.Combine(cache, "sample-broken")).FullName;
            File.WriteAllText(Path.Combine(bad, "sample.json.gz"), "invalid gzip");
            Directory.CreateDirectory(Path.Combine(cache, ".unfinished.partial"));
            var loaded = store.Load(out int unavailable);
            Assert.Single(loaded); Assert.Equal(1, unavailable);
            foreach (var entry in loaded) entry.Dispose();
            File.Delete(sample.Detection.RunsPath);
            Assert.Throws<FileNotFoundException>(() => store.Save(sample));
            Assert.Single(Directory.GetDirectories(cache, ".*.partial")); // Only the pre-existing interrupted entry.
            store.Clear();
            Assert.Empty(store.Load(out unavailable)); Assert.Equal(0, unavailable);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Clear_hides_retained_samples_immediately_without_breaking_an_active_review_or_export()
    {
        string root = Directory.CreateTempSubdirectory("training-clear-").FullName;
        try
        {
            var store = new DustTrainingStore(Path.Combine(root, "cache"));
            using var source = MakeSample(root);
            store.Save(source);
            var retained = Assert.Single(store.Load(out _));
            using var review = retained.ForkReview(retained.Final, retained.History);
            retained.Dispose();
            using (var export = new DustTrainingBatch([new(review, new(), true)]))
            {
                store.Clear([review.Workspace]);
                review.DeleteWhenReleased();
                Assert.Empty(store.Load(out _));
                Assert.True(Directory.Exists(review.Workspace));
                Assert.True(Directory.Exists(export.Export(root, CancellationToken.None)));
                review.Dispose();
                Assert.True(Directory.Exists(review.Workspace));
            }
            Assert.False(Directory.Exists(retained.Workspace));
            Assert.True(File.Exists(source.Detection.SourcePath));
        }
        finally { Directory.Delete(root, true); }
    }

    private static string MakeSizedFolder(string root, string name, int bytes)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        File.WriteAllBytes(Path.Combine(folder, "source.tiff"), new byte[bytes]);
        return folder;
    }

    private static void WriteSavedTime(string folder, DateTime date)
    {
        using var file = File.Create(Path.Combine(folder, "sample.json.gz"));
        using var gzip = new GZipStream(file, CompressionMode.Compress);
        JsonSerializer.Serialize(gzip, new { SavedTicks = date.Ticks });
    }

    private static DustTrainingSample MakeSample(string root)
    {
        string workspace = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        string source = Path.Combine(workspace, "source.tiff");
        TiffIO.ExportTiff16(new ImageBuffer(16, 12, Enumerable.Repeat(.25f, 16 * 12 * 3).ToArray()), source);
        string runs = Path.Combine(workspace, "runs.bin");
        using (var writer = new BinaryWriter(File.Create(runs)))
        {
            writer.Write("FDRUNS01"u8); writer.Write(0); writer.Write(16); writer.Write(12); writer.Write(0);
        }
        string map = Path.Combine(workspace, "map.u8"); File.WriteAllBytes(map, new byte[16 * 12]);
        var metadata = JsonSerializer.SerializeToElement(new { settings = new { sensitivity = 1 }, timings = new { }, marks = new { }, inference = new { provider = "test" } });
        var detection = new PureNegComponent.ReviewImage(source, runs, 16, 12, [], false,
            TrainingMetadata: metadata, FibreMapPath: map, FibreMapSha256: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(map))));
        var mask = new DustMask(16, 12, (.1, .2, .7, .6), []);
        return new(new object(), "sample", workspace, new MainViewModel.PureNegInput(SourceStamp.Capture(source), 16, 12, mask.Bounds, [1, 2, 3]),
            detection, mask, new(16, 12, (.1, .2, .7, .6), new EmbeddedLensCalibration("test", DistortionKnots: [1, 1]),
            null, .01, 1, true, false, 2, (.1, .1, .8, .8)), []);
    }
}
