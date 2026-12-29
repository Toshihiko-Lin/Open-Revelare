namespace OpenRevelare.Core;

public sealed record CaptureDirectoryRun(string DirectoryPath, long Bytes, bool CanClean);

public static partial class CaptureWorkflow
{
    /// <summary>Only direct run children. Never follow links, descend into nested folders, or remove project data.</summary>
    public static CaptureDirectoryRun[] InspectCaptureDirectory(string captureRoot)
    {
        var root = new DirectoryInfo(captureRoot);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
        var runs = new List<CaptureDirectoryRun>();
        foreach (var dir in root.EnumerateDirectories())
        {
            if (!Guid.TryParseExact(dir.Name, "N", out _) && !Guid.TryParseExact(dir.Name, "D", out _)) continue;
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var entries = dir.GetFileSystemInfos();
            runs.Add(new(dir.FullName, entries.OfType<FileInfo>().Sum(f => f.Length), entries.All(IsWorkingFile)));
        }
        return runs.ToArray();
    }

    private static bool IsWorkingFile(FileSystemInfo entry) => entry is FileInfo
        && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
        && (entry.Name == "capture-workflow.json" || entry.Extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || entry.Extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase));

    public static int CleanupOrphanedRuns(string captureRoot, IReadOnlySet<string> referencedDirectories)
    {
        var keep = referencedDirectories.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int removed = 0;
        foreach (var run in InspectCaptureDirectory(captureRoot))
        {
            if (!run.CanClean || keep.Contains(run.DirectoryPath)) continue;
            var dir = new DirectoryInfo(run.DirectoryPath);
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var entries = dir.GetFileSystemInfos();
            if (!entries.All(IsWorkingFile)) continue;
            foreach (var file in entries) file.Delete();
            dir.Delete(recursive: false);
            removed++;
        }
        return removed;
    }
}
