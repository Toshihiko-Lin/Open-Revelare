namespace OpenRevelare.Gui.Services;

internal enum StorageSegmentKind { OtherUsed, DngCache, SheetCache, DustTraining, AiModels, TempWorkspace, FreeSpace }

internal readonly record struct StoragePathEntry(StorageSegmentKind Kind, string Path, long Bytes);
internal readonly record struct DriveVolumeInfo(string VolumeKey, string DisplayName, long TotalBytes, long AvailableFreeBytes);
internal readonly record struct DriveBarSegment(StorageSegmentKind Kind, long Bytes, double ExactFraction, double DisplayFraction);
internal readonly record struct DriveStorageBar(string VolumeKey, string DisplayName, long? TotalBytes,
    long? AvailableFreeBytes, long AppBytes, DriveBarSegment[] Segments);

internal static class StorageBreakdown
{
    private static readonly StorageSegmentKind[] SegmentKinds = Enum.GetValues<StorageSegmentKind>();

    internal static DriveStorageBar[] BuildDriveBars(IReadOnlyList<StoragePathEntry> entries,
        Func<string, DriveVolumeInfo?>? probeVolume = null, double minVisibleFraction = 0.014)
    {
        if (entries.Count == 0) return [];

        string[] mounts = probeVolume is null && !OperatingSystem.IsWindows() ? UnixMounts() : [];
        var probedVolumes = new Dictionary<string, DriveVolumeInfo?>(StoragePaths.PathComparer);
        var volumes = entries.Select(entry =>
        {
            DriveVolumeInfo? volume = probeVolume?.Invoke(entry.Path);
            string key = volume?.VolumeKey ?? VolumeRoot(entry.Path, mounts);
            if (probeVolume is null && !probedVolumes.TryGetValue(key, out volume))
            {
                volume = ProbeVolume(key);
                probedVolumes.Add(key, volume);
            }
            return (Entry: entry, Key: key, Volume: volume);
        }).GroupBy(item => item.Key, StoragePaths.PathComparer)
            .Select(group => (
                Bar: BuildBar(group.Key, group.First().Volume, group.Select(item => item.Entry), minVisibleFraction),
                HostsTemp: group.Any(item => item.Entry.Kind == StorageSegmentKind.TempWorkspace)))
            .OrderBy(item => item.Bar.DisplayName, StoragePaths.PathComparer)
            .ToArray();

        var primary = volumes.OrderByDescending(item => item.HostsTemp)
            .ThenByDescending(item => item.Bar.AppBytes).First().Bar;
        return [primary, .. volumes.Select(item => item.Bar)
            .Where(bar => !StoragePaths.PathComparer.Equals(bar.VolumeKey, primary.VolumeKey))];
    }

    private static DriveStorageBar BuildBar(string key, DriveVolumeInfo? volume, IEnumerable<StoragePathEntry> entries,
        double minVisibleFraction)
    {
        var bytes = new long[SegmentKinds.Length];
        foreach (var entry in entries)
        {
            if (entry.Kind is >= StorageSegmentKind.DngCache and <= StorageSegmentKind.TempWorkspace)
                bytes[(int)entry.Kind] += Math.Max(0, entry.Bytes);
        }

        long appBytes = bytes.Sum();
        if (volume is not { TotalBytes: > 0 } disk)
        {
            var appSegments = SegmentKinds.Where(kind => bytes[(int)kind] > 0)
                .Select(kind => CreateSegment(kind, bytes[(int)kind], appBytes)).ToArray();
            return new(key, volume?.DisplayName ?? DisplayName(key), null, null, appBytes, appSegments);
        }

        long free = Math.Clamp(disk.AvailableFreeBytes, 0, disk.TotalBytes);
        bytes[(int)StorageSegmentKind.OtherUsed] = Math.Max(0, disk.TotalBytes - free - appBytes);
        bytes[(int)StorageSegmentKind.FreeSpace] = free;
        // Quotas and snapshots can make logical file sizes exceed reported disk usage.
        double denominator = Math.Max(disk.TotalBytes, (double)appBytes + free);
        var segments = SegmentKinds.Select(kind => CreateSegment(kind, bytes[(int)kind], denominator)).ToArray();
        ApplyVisibilityFloor(segments, minVisibleFraction);
        return new(key, disk.DisplayName, disk.TotalBytes, free, appBytes, segments);
    }

    private static DriveBarSegment CreateSegment(StorageSegmentKind kind, long bytes, double denominator)
    {
        double fraction = bytes / denominator;
        return new(kind, bytes, fraction, fraction);
    }

    private static void ApplyVisibilityFloor(DriveBarSegment[] segments, double minVisibleFraction)
    {
        if (!(minVisibleFraction > 0)) return;

        int[] positive = Enumerable.Range(0, segments.Length).Where(i => segments[i].Bytes > 0)
            .OrderBy(i => segments[i].Bytes).ToArray();
        double floor = Math.Min(minVisibleFraction, 0.5 / positive.Length);
        double spaceLeft = 1;
        double remainingBytes = positive.Sum(i => (double)segments[i].Bytes);
        // Reserve the minimum for the smallest segments first, then divide the remaining width by byte share.
        foreach (int i in positive)
        {
            var segment = segments[i];
            double proportionalWidth = spaceLeft * segment.Bytes / remainingBytes;
            double width = Math.Max(floor, proportionalWidth);
            segments[i] = segment with { DisplayFraction = width };
            spaceLeft -= width;
            remainingBytes -= segment.Bytes;
        }
    }

    private static string[] UnixMounts()
    {
        try
        {
            return DriveInfo.GetDrives().Select(drive => Path.TrimEndingDirectorySeparator(drive.Name))
                .OrderByDescending(mount => mount.Length).ToArray();
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { return []; }
    }

    private static string VolumeRoot(string path, string[] mounts)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            return mounts.FirstOrDefault(mount => fullPath == mount ||
                fullPath.StartsWith(Path.EndsInDirectorySeparator(mount) ? mount : mount + '/', StringComparison.Ordinal))
                ?? Path.GetPathRoot(fullPath) ?? path;
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { return path; }
    }

    private static DriveVolumeInfo? ProbeVolume(string root)
    {
        if (OperatingSystem.IsWindows() && (root.Length != 3 || root[1] != ':')) return null;
        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady ? new(root, DisplayName(root), drive.TotalSize, drive.AvailableFreeSpace) : null;
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { return null; }
    }

    private static string DisplayName(string root) => OperatingSystem.IsWindows()
        ? root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        : root;

    internal static string FormatBytes(long bytes) => bytes switch
    {
        < (1L << 30) => Loc.F($"{bytes / 1048576.0:F1} MB"),
        < (1L << 40) => Loc.F($"{bytes / 1073741824.0:F1} GB"),
        _ => Loc.F($"{bytes / 1099511627776.0:F2} TB"),
    };
}
