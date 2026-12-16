using System.Diagnostics;
using System.Globalization;

namespace OpenRevelare.Gui.Services;

/// <summary>Disk cache for Adobe-converted linear DNGs, beside the source or in a configured directory.</summary>
internal static class DngCache
{
    private const string RootName = ".revelare-cache";
    private const string SharedTag = "shared";
    private static readonly string ProcessTag =
        $"s-{Environment.ProcessId}-{Process.GetCurrentProcess().StartTime.Ticks:x}";

    private static readonly object Gate = new();
    private static readonly object RootsGate = new();
    private static readonly HashSet<string> SweptRoots = new(StoragePaths.PathComparer);
    private static readonly HashSet<string> Roots = new(StoragePaths.PathComparer);
    private static readonly HashSet<string> SourceRoots = new(StoragePaths.PathComparer);

    private static string RootFor(string directory) => Path.Combine(Path.GetFullPath(directory), RootName);
    private static string TagFor(bool persistent) => persistent ? SharedTag : ProcessTag;

    internal static string ConfiguredDirectory(string directory, bool persistent) =>
        Path.Combine(RootFor(directory.Trim()), TagFor(persistent));

    /// <summary>Reuse a cached conversion, or return null so the caller can convert in a temporary workspace.</summary>
    public static string? GetOrConvert(string sourcePath, Action<string> convert)
    {
        var settings = Settings.Current;
        return settings.CacheEnabled
            ? GetOrConvert(sourcePath, convert, settings.CacheDirectory, settings.CachePersistent, settings.CacheBudgetGb)
            : null;
    }

    internal static string? GetOrConvert(string sourcePath, Action<string> convert, string? overrideDir,
        bool persistent, int budgetGb = 5)
    {
        try
        {
            lock (Gate)
            {
                string root = RememberRoot(sourcePath, overrideDir);
                if (SweptRoots.Add(root)) SweepOrphans(root);
                Directory.CreateDirectory(root);
                if (!StoragePaths.IsDirectory(root)) return null;
                string dir = Path.Combine(root, TagFor(persistent));
                Directory.CreateDirectory(dir);
                if (!StoragePaths.IsDirectory(dir)) return null;

                SourceStamp stamp = SourceStamp.Capture(sourcePath);
                string target = Path.Combine(dir, KeyFor(sourcePath, stamp) + ".dng");
                if (File.Exists(target))
                {
                    if (!stamp.IsCurrent) return null;
                    File.SetLastAccessTimeUtc(target, DateTime.UtcNow);
                    return target;
                }

                // A staged conversion never looks like a valid cache hit. The PID keeps
                // persistent-cache writers from sharing a staging file.
                string partial = $"{target}.{Environment.ProcessId}.part";
                try
                {
                    convert(partial);
                    if (!File.Exists(partial) || !stamp.IsCurrent) return null;
                    File.Move(partial, target, overwrite: true);
                    Evict(dir, budgetGb);
                    return File.Exists(target) ? target : null;
                }
                finally { TryDelete(partial); }
            }
        }
        catch
        {
            return null; // Cache failures must never prevent a decode.
        }
    }

    private static string KeyFor(string sourcePath, SourceStamp stamp)
    {
        string raw = stamp.Key + "|adobe-linear-v2"; // Oversized conversions use lossless compression.
        return Path.GetFileNameWithoutExtension(sourcePath) + "-" +
               Convert.ToHexString(System.Security.Cryptography.MD5.HashData(
                   System.Text.Encoding.UTF8.GetBytes(raw)))[..12];
    }

    public static long CurrentBytes() => CurrentBytes(Settings.Current.CacheDirectory, Settings.Current.CachePersistent);

    public static long CurrentBytes(string? overrideDir, bool persistent) =>
        CurrentBreakdown(overrideDir, persistent).Sum(entry => entry.Bytes);

    internal static (string Path, long Bytes)[] CurrentBreakdown(string? overrideDir, bool persistent)
    {
        var entries = new List<(string Path, long Bytes)>();
        try
        {
            foreach (string root in SelectedRoots(overrideDir))
            {
                string dir = Path.Combine(root, TagFor(persistent));
                try
                {
                    if (StoragePaths.IsDirectory(root) && StoragePaths.IsDirectory(dir))
                    {
                        entries.Add((dir, CacheFiles(dir).Sum(f => f.Length)));
                        continue;
                    }
                }
                catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
                // Keep a configured drive visible even before its first conversion.
                if (!string.IsNullOrWhiteSpace(overrideDir)) entries.Add((dir, 0));
            }
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
        return entries.ToArray();
    }

    public static int Clear(string? overrideDir, bool persistent)
    {
        lock (Gate)
        {
            int removed = 0;
            foreach (string root in SelectedRoots(overrideDir))
            {
                try
                {
                    if (StoragePaths.IsDirectory(root))
                        removed += DeleteEntries(Path.Combine(root, TagFor(persistent)), includeDng: true);
                }
                catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
            }
            return removed;
        }
    }

    private static string[] SelectedRoots(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir)) return [RootFor(overrideDir.Trim())];
        lock (RootsGate) return SourceRoots.ToArray();
    }

    private static IEnumerable<FileInfo> CacheFiles(string dir) => new DirectoryInfo(dir).EnumerateFiles()
        .Where(file => (file.Extension is ".dng" or ".part") && (file.Attributes & FileAttributes.ReparsePoint) == 0);

    private static bool CanDeletePart(FileInfo file) =>
        int.TryParse(Path.GetExtension(Path.GetFileNameWithoutExtension(file.Name)).TrimStart('.'), out int pid) && pid > 0
            ? StoragePaths.IsProcessGone(pid) : file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1);

    private static int DeleteEntries(string dir, bool includeDng)
    {
        int removed = 0;
        try
        {
            if (!StoragePaths.IsDirectory(dir)) return 0;
            foreach (var file in CacheFiles(dir))
            {
                if (!(file.Extension == ".part" ? CanDeletePart(file) : includeDng)) continue;
                if (TryDelete(file.FullName)) removed++;
            }
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
        return removed;
    }

    private static bool TryDelete(string path)
    {
        try
        {
            // Check for active I/O before deleting on platforms that allow unlinking open files.
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { return false; }
    }

    private static void Evict(string dir, int budgetGb)
    {
        long budget = budgetGb * (1L << 30);
        var files = CacheFiles(dir).Where(f => f.Extension == ".dng").OrderBy(f => f.LastAccessTimeUtc).ToList();
        long total = files.Sum(f => f.Length);
        foreach (FileInfo file in files)
        {
            if (total <= budget) break;
            long bytes = file.Length;
            if (TryDelete(file.FullName)) total -= bytes;
        }
    }

    /// <summary>Reclaim abandoned sessions and incomplete conversions in both cache modes.</summary>
    internal static void SweepOrphans(string root)
    {
        try
        {
            if (Path.GetFileName(root) != RootName || !StoragePaths.IsDirectory(root)) return;
            DeleteEntries(Path.Combine(root, SharedTag), includeDng: false);
            foreach (string dir in Directory.EnumerateDirectories(root, "s-*"))
            {
                string[] parts = Path.GetFileName(dir).Split('-');
                if (parts.Length != 3 || parts[0] != "s" || !int.TryParse(parts[1], out int pid) ||
                    !long.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) continue;
                bool dead = StoragePaths.IsProcessGone(pid);
                DeleteEntries(dir, includeDng: dead);
                if (dead) RemoveEmptyDirectory(dir);
            }
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
    }

    internal static void SweepConfiguredRoot()
    {
        string? directory = Settings.Current.CacheDirectory;
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            string root = RootFor(directory.Trim());
            lock (Gate)
            {
                if (SweptRoots.Add(root)) SweepOrphans(root);
            }
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
    }

    private static void RemoveEmptyDirectory(string path)
    {
        try { if (StoragePaths.IsDirectory(path)) Directory.Delete(path, recursive: false); }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
    }

    /// <summary>Remove this process's session caches, irrespective of the current persistence setting.</summary>
    public static void Cleanup()
    {
        lock (Gate)
        {
            string[] roots;
            lock (RootsGate) roots = Roots.ToArray();
            foreach (string root in roots)
            {
                try
                {
                    if (!StoragePaths.IsDirectory(root)) continue;
                    string dir = Path.Combine(root, ProcessTag);
                    DeleteEntries(dir, includeDng: true);
                    RemoveEmptyDirectory(dir);
                    RemoveEmptyDirectory(root);
                }
                catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
            }
        }
    }

    public static string DirectoryFor(string sourcePath) => Path.Combine(
        RememberRoot(sourcePath, Settings.Current.CacheDirectory), TagFor(Settings.Current.CachePersistent));

    private static string RememberRoot(string sourcePath, string? overrideDir)
    {
        bool followsSource = string.IsNullOrWhiteSpace(overrideDir);
        string root = RootFor(followsSource ? Path.GetDirectoryName(Path.GetFullPath(sourcePath))! : overrideDir!.Trim());
        lock (RootsGate)
        {
            Roots.Add(root);
            if (followsSource) SourceRoots.Add(root);
        }
        return root;
    }
}
