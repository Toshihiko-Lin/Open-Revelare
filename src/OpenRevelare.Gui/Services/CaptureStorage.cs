using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

internal static class CaptureStorage
{
    internal sealed record Reading(int Runs, long Bytes, int Orphans, int Removed, bool Complete);

    internal static Reading Measure(IEnumerable<string> projects, IEnumerable<string> activeFiles, bool clean)
    {
        const string folder = "OpenRevelare-capture";
        var roots = new HashSet<string>(StoragePaths.PathComparer);
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool complete = true;
        void Protect(string path, bool discover = false)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var directory = Directory.GetParent(Path.GetFullPath(path));
            if (directory is null) return;
            if (discover) roots.Add(Path.Combine(directory.FullName, folder));
            for (var child = directory; child?.Parent is { } parent; child = parent)
            {
                if (!parent.Name.Equals(folder, StringComparison.OrdinalIgnoreCase)) continue;
                referenced.Add(child.FullName);
                if (discover) roots.Add(parent.FullName);
                break;
            }
        }

        // Build the entire reference set before touching any root. A project can point into
        // a different roll folder, including when the project itself is stored in the fallback library.
        foreach (string path in activeFiles) Protect(path, discover: true);
        foreach (string project in projects)
        {
            Protect(project, discover: true);
            if (!File.Exists(project)) { complete = false; continue; }
            try
            {
                var data = Project.Load(project);
                foreach (var entry in ProjectDependencies.Inspect(data))
                    if (!entry.IsDirectory) Protect(entry.Path, entry.Roles.Contains(ProjectDependencies.Kind.Original));
                if (data.Meta.CaptureWorkflow is not { } run) continue;
                foreach (var source in run.Sources) { Protect(source.OriginalPath, discover: true); Protect(source.WorkingPath, discover: true); }
                foreach (var reference in run.Profile.References) Protect(reference.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
            {
                complete = false;
            }
        }
        var library = new DeviceCalibrationStore(Path.Combine(Settings.DataDir, "device-calibrations"));
        foreach (var profile in library.LoadAll())
            foreach (var reference in profile.References) Protect(reference.Path);
        complete &= library.LoadErrors.Length == 0;
        int removed = 0;
        if (clean && complete)
            foreach (var root in roots) removed += CaptureWorkflow.CleanupOrphanedRuns(root, referenced);
        var runs = roots.SelectMany(CaptureWorkflow.InspectCaptureDirectory).ToArray();
        return new(runs.Length, runs.Sum(r => r.Bytes), runs.Count(r => r.CanClean && !referenced.Contains(r.DirectoryPath)),
            removed, complete);
    }
}
