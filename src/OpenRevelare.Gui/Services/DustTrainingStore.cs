using System.IO.Compression;
using System.Text.Json;
using OpenRevelare.Core;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Services;

// Completed samples are immutable local snapshots, independent of the source photo/project.
// Publishing a new directory only after all files are written keeps interrupted saves invisible.
internal sealed class DustTrainingStore(string root)
{
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    private sealed record Mask(int Width, int Height, (double X, double Y, double W, double H) Bounds, DustMask.Run[] Runs)
    {
        public static Mask From(DustMask mask) => new(mask.Width, mask.Height, mask.Bounds, mask.EnumerateRuns().ToArray());
        public DustMask Restore() => new(Width, Height, Bounds, Runs);
    }
    private sealed record Snapshot(int Version, string Identity, long SavedTicks, string Label, MainViewModel.PureNegInput Input,
        PureNegComponent.ReviewImage Detection, Mask Automatic, Mask Final,
        DustReviewProjection.GeometryKey Geometry, int[] VisibleIds, DustMaskEditor.Stroke[] History);

    private const string MetadataFile = "sample.json.gz";
    private const string RemovedMarker = ".removed";
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly EnumerationOptions SampleEnumeration = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    public static string DefaultDir => Path.Combine(Settings.DataDir, "pureneg-training-samples");
    public static string ResolveDir(string? customDirectory = null) =>
        string.IsNullOrWhiteSpace(customDirectory) ? DefaultDir : customDirectory.Trim();
    public static string CurrentDir => ResolveDir(Settings.Current.DustTrainingDirectory);
    public string Root => root;

    internal static bool SameDirectory(string first, string second)
    {
        try { return PathComparer.Equals(NormalizePath(first), NormalizePath(second)); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static HashSet<string> LeasedPaths(IEnumerable<string>? leasedWorkspaces) =>
        (leasedWorkspaces ?? []).Select(NormalizePath).ToHashSet(PathComparer);

    public static long TotalBytes(string? directory = null) => SampleFolders(directory ?? CurrentDir)
        .Where(folder => !IsRemoved(folder)).Sum(FolderBytes);

    public void Save(DustTrainingSample sample, IEnumerable<string>? leasedWorkspaces = null) =>
        Save(sample, out _, leasedWorkspaces);

    internal void Save(DustTrainingSample sample, out string published, IEnumerable<string>? leasedWorkspaces = null)
    {
        Directory.CreateDirectory(root);
        string id = Guid.NewGuid().ToString("N");
        string stage = Path.Combine(root, "." + id + ".partial");
        published = Path.Combine(root, "sample-" + id);
        Directory.CreateDirectory(stage);
        try
        {
            File.Copy(sample.Detection.SourcePath, Path.Combine(stage, "source.tiff"));
            File.Copy(sample.Detection.RunsPath, Path.Combine(stage, "runs.bin"));
            if (sample.Detection.FibreMapPath is not null)
                File.Copy(sample.Detection.FibreMapPath, Path.Combine(stage, "fibre-map.u8"));
            var review = sample.Detection with { SourcePath = "source.tiff", RunsPath = "runs.bin",
                FibreMapPath = sample.Detection.FibreMapPath is null ? null : "fibre-map.u8" };
            var snapshot = new Snapshot(1, sample.Identity, DateTime.UtcNow.Ticks, sample.Label, sample.Input, review, Mask.From(sample.Automatic),
                Mask.From(sample.Final), sample.Geometry, sample.VisibleIds.ToArray(), sample.History);
            using (var output = File.Create(Path.Combine(stage, MetadataFile)))
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
                JsonSerializer.Serialize(gzip, snapshot, Json);
            Directory.Move(stage, published);
            PruneSuperseded(sample.Identity, published, leasedWorkspaces);
        }
        finally { PureNegComponent.DeleteTemporaryDirectory(stage); }
    }

    internal void PruneSuperseded(string identity, string published, IEnumerable<string>? leasedWorkspaces)
    {
        var leased = LeasedPaths(leasedWorkspaces);
        long savedTicks = ReadMetadata(published).SavedTicks;
        foreach (string folder in SampleFolders(root))
        {
            if (SameDirectory(folder, published) || leased.Contains(NormalizePath(folder)) || IsRemoved(folder)) continue;
            var older = ReadMetadata(folder);
            if (older.Identity == identity && (older.SavedTicks < savedTicks ||
                (older.SavedTicks == savedTicks && PathComparer.Compare(folder, published) < 0)))
                TryRemove(folder);
        }
    }

    public void Trim(long maxBytes, IEnumerable<string>? leasedWorkspaces = null)
    {
        if (maxBytes <= 0 || !Directory.Exists(root)) return;
        var leased = LeasedPaths(leasedWorkspaces);
        var active = new List<(string Folder, long Bytes)>();
        foreach (string folder in SampleFolders(root))
        {
            if (!IsRemoved(folder)) active.Add((folder, FolderBytes(folder)));
            else if (!leased.Contains(NormalizePath(folder))) TryRemove(folder);
        }

        long totalBytes = active.Sum(entry => entry.Bytes);
        if (totalBytes <= maxBytes) return;
        // Always protect the newest sample, even when its files alone exceed the cap.
        foreach (var entry in active.OrderBy(entry => ReadMetadata(entry.Folder).SavedTicks)
            .ThenBy(entry => entry.Folder, PathComparer).SkipLast(1))
        {
            if (totalBytes <= maxBytes) break;
            if (!leased.Contains(NormalizePath(entry.Folder)) && TryRemove(entry.Folder)) totalBytes -= entry.Bytes;
        }
    }

    internal static bool IsRemoved(string folder) => File.Exists(Path.Combine(folder, RemovedMarker));

    private static string[] SampleFolders(string directory)
    {
        try { return Directory.GetDirectories(directory, "sample-*", SampleEnumeration); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return []; }
    }

    private static long FolderBytes(string folder)
    {
        long bytes = 0;
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }))
            {
                try { bytes += file.Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return bytes;
    }

    private static (string? Identity, long SavedTicks) ReadMetadata(string folder)
    {
        try
        {
            using var input = File.OpenRead(Path.Combine(folder, MetadataFile));
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var document = JsonDocument.Parse(gzip);
            var metadata = document.RootElement;
            string? identity = metadata.TryGetProperty(nameof(Snapshot.Identity), out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString() : null;
            if (metadata.TryGetProperty(nameof(Snapshot.SavedTicks), out var saved) && saved.ValueKind == JsonValueKind.Number &&
                saved.TryGetInt64(out long ticks)) return (identity, ticks);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        try { return (null, Directory.GetLastWriteTimeUtc(folder).Ticks); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, 0); }
    }

    private static bool TryRemove(string folder)
    {
        try
        {
            if (!IsRemoved(folder)) File.WriteAllText(Path.Combine(folder, RemovedMarker), "");
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public List<DustTrainingSample> Load(out int unavailable)
    {
        var samples = new Dictionary<string, (long Saved, DustTrainingSample Sample)>();
        unavailable = 0;
        if (!Directory.Exists(root)) return [];
        foreach (string folder in Directory.EnumerateDirectories(root, "sample-*", SampleEnumeration))
        {
            if (IsRemoved(folder)) continue;
            try
            {
                using var input = File.OpenRead(Path.Combine(folder, MetadataFile));
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                var snapshot = JsonSerializer.Deserialize<Snapshot>(gzip, Json)
                    ?? throw new InvalidDataException("Missing training sample metadata.");
                if (snapshot.Version != 1 || !Guid.TryParseExact(snapshot.Identity, "N", out _) ||
                    snapshot.Input is null || snapshot.Detection is null || snapshot.Automatic is null ||
                    snapshot.Final is null || snapshot.History is null || snapshot.VisibleIds is null)
                    throw new InvalidDataException("Invalid training sample metadata.");
                // Never trust serialized paths: only the known snapshot files belong to the cache.
                var review = StoredReview(folder, snapshot.Detection);
                if (!File.Exists(review.SourcePath) || !File.Exists(review.RunsPath) ||
                    (review.FibreMapPath is not null && !File.Exists(review.FibreMapPath)))
                    throw new InvalidDataException("Incomplete training sample.");
                var sample = new DustTrainingSample(new object(), snapshot.Label, folder, snapshot.Input,
                    review, snapshot.Automatic.Restore(), snapshot.Geometry, snapshot.VisibleIds, keepWorkspace: true, identity: snapshot.Identity);
                sample.UpdateReview(snapshot.Final.Restore(), snapshot.History);
                if (!samples.TryGetValue(snapshot.Identity, out var previous) || previous.Saved < snapshot.SavedTicks ||
                    (previous.Saved == snapshot.SavedTicks && PathComparer.Compare(previous.Sample.Workspace, folder) < 0))
                {
                    previous.Sample?.Dispose();
                    samples[snapshot.Identity] = (snapshot.SavedTicks, sample);
                }
                else sample.Dispose();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
            { unavailable++; }
        }
        return samples.Values.OrderBy(v => v.Saved).Select(v => v.Sample).ToList();
    }

    public void Clear(IEnumerable<string>? leasedWorkspaces = null)
    {
        var leased = LeasedPaths(leasedWorkspaces);
        string[] folders;
        try { folders = Directory.GetDirectories(root, "sample-*", SampleEnumeration); }
        catch (DirectoryNotFoundException) { return; }
        Exception? firstError = null;
        foreach (string folder in folders)
        {
            try
            {
                if (!IsRemoved(folder)) File.WriteAllText(Path.Combine(folder, RemovedMarker), "");
                if (!leased.Contains(NormalizePath(folder))) Directory.Delete(folder, recursive: true);
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { firstError ??= ex; }
        }
        if (firstError is not null) throw firstError;
    }

    internal static bool IsAvailable(DustTrainingSample sample) =>
        File.Exists(sample.Detection.SourcePath) && !IsRemoved(sample.Workspace);

    internal static DustTrainingSample OpenPublishedSample(string folder, DustTrainingSample source)
    {
        var sample = new DustTrainingSample(source.FrameKey, source.Label, folder, source.Input,
            StoredReview(folder, source.Detection), source.Automatic, source.Geometry, source.VisibleIds,
            keepWorkspace: true, identity: source.Identity);
        sample.UpdateReview(source.Final, source.History);
        return sample;
    }

    private static PureNegComponent.ReviewImage StoredReview(string folder, PureNegComponent.ReviewImage review) =>
        review with { SourcePath = Path.Combine(folder, "source.tiff"), RunsPath = Path.Combine(folder, "runs.bin"),
            FibreMapPath = review.FibreMapPath is null ? null : Path.Combine(folder, "fibre-map.u8") };

    // Record equality on lens calibration arrays is reference-based, unlike the persisted value.
    public static bool SameGeometry(DustReviewProjection.GeometryKey a, DustReviewProjection.GeometryKey b) =>
        JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(b, Json);
}
