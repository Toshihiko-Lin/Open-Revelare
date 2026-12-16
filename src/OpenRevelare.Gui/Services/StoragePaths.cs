using System.ComponentModel;
using System.Diagnostics;

namespace OpenRevelare.Gui.Services;

internal static class StoragePaths
{
    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static bool IsFileSystemError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    internal static bool IsDirectory(string path) => Directory.Exists(path) &&
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    internal static long DirectoryBytes(string path)
    {
        try
        {
            if (!IsDirectory(path)) return 0;
            return new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            }).Sum(file => file.Length);
        }
        catch (Exception ex) when (IsFileSystemError(ex)) { return 0; }
    }

    // Probe everything before a recursive delete, which can otherwise delete part of a locked tree.
    internal static bool CanDeleteTree(string path)
    {
        if (!IsDirectory(path)) return false;
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            if (entry is DirectoryInfo directory)
            {
                if (!CanDeleteTree(directory.FullName)) return false;
            }
            else
            {
                using var probe = File.Open(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.None);
            }
        }
        return true;
    }

    // Errors while inspecting an existing PID are inconclusive and must preserve its files.
    internal static bool IsProcessGone(int pid, long? startTimeTicks = null)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited || (startTimeTicks is { } ticks && process.StartTime.ToUniversalTime().Ticks != ticks);
        }
        catch (ArgumentException) { return true; }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { return false; }
    }

    internal static bool AnyWorker(Func<string, bool> matchesName, string? executableDirectory = null)
    {
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch (Win32Exception) { return true; }
        try
        {
            foreach (var process in processes)
            {
                string name;
                try { name = process.ProcessName; }
                catch (InvalidOperationException) { continue; }
                if (!matchesName(name) || process.HasExited) continue;
                if (executableDirectory is null || process.MainModule?.FileName is not { Length: > 0 } path ||
                    Path.GetRelativePath(executableDirectory, path) is var relative &&
                    !Path.IsPathRooted(relative) && relative != ".." &&
                    !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { return true; }
        finally { foreach (var process in processes) process.Dispose(); }
    }
}
