using System.Diagnostics;
using System.Text.Json;

namespace OpenRevelare.Gui.Services;

internal sealed class AppTempStorage(string root)
{
    internal static AppTempStorage Default { get; set; } = new(Path.Combine(Path.GetTempPath(), "OpenRevelare"));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Owner CurrentOwner = GetCurrentOwner();
    private const string OwnerFile = ".owner.json";

    public string Root { get; } = Path.GetFullPath(root);
    private string Workspaces => Path.Combine(Root, "workspaces");

    private sealed record Owner(int Pid, long StartTimeTicks, DateTime CreatedUtc, string? WorkerDirectory = null);

    private static Owner GetCurrentOwner()
    {
        using var process = Process.GetCurrentProcess();
        return new(process.Id, process.StartTime.ToUniversalTime().Ticks, DateTime.UtcNow);
    }

    public DirectoryInfo CreateWorkspace(string prefix, string? workerDirectory = null)
    {
        if (prefix.Length == 0 || prefix.Any(c => c is not (>= 'a' and <= 'z' or '-')))
            throw new ArgumentException("Invalid workspace prefix.", nameof(prefix));
        Directory.CreateDirectory(Root);
        if (!StoragePaths.IsDirectory(Root)) throw new IOException("The temporary storage root is a link.");
        Directory.CreateDirectory(Workspaces);
        if (!StoragePaths.IsDirectory(Workspaces)) throw new IOException("The temporary workspaces directory is a link.");
        var workspace = Directory.CreateDirectory(Path.Combine(Workspaces, $"{prefix}-{Guid.NewGuid():N}"));
        try
        {
            using var lease = new FileStream(Path.Combine(workspace.FullName, OwnerFile), FileMode.CreateNew);
            JsonSerializer.Serialize(lease, CurrentOwner with
            {
                CreatedUtc = DateTime.UtcNow, WorkerDirectory = workerDirectory,
            }, Json);
            return workspace;
        }
        catch
        {
            try { workspace.Delete(recursive: true); }
            catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
            throw;
        }
    }

    public void ReleaseWorkspace(string path) => TryReleaseWorkspace(path);

    // Some PURE Neg samples share the existing cleanup function with non-temp directories.
    internal bool TryReleaseWorkspace(string path)
    {
        if (!StoragePaths.PathComparer.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Workspaces)) return false;
        TryDeleteWorkspace(path, orphan: false);
        return true;
    }

    public void SweepOrphans()
    {
        try
        {
            if (!StoragePaths.IsDirectory(Root) || !StoragePaths.IsDirectory(Workspaces)) return;
            foreach (string path in Directory.EnumerateDirectories(Workspaces)) TryDeleteWorkspace(path, orphan: true);
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
    }

    private void TryDeleteWorkspace(string path, bool orphan)
    {
        try
        {
            if (!StoragePaths.IsDirectory(Root) || !StoragePaths.IsDirectory(Workspaces) || !StoragePaths.IsDirectory(path)) return;
            string name = Path.GetFileName(path);
            int separator = name.LastIndexOf('-');
            if (separator <= 0 || !Guid.TryParseExact(name[(separator + 1)..], "N", out _)) return;
            string leasePath = Path.Combine(path, OwnerFile);
            if ((File.GetAttributes(leasePath) & FileAttributes.ReparsePoint) != 0) return;
            Owner? owner;
            using (var lease = File.OpenRead(leasePath)) owner = JsonSerializer.Deserialize<Owner>(lease, Json);
            if (owner is null || owner.Pid <= 0 || owner.StartTimeTicks <= 0 || owner.CreatedUtc == default) return;

            if (orphan)
            {
                if (!StoragePaths.IsProcessGone(owner.Pid, owner.StartTimeTicks)) return;
                // The owner can die between starting a worker and recording its PID. Conservatively
                // keep workspaces for that worker family until all its processes have exited.
                string prefix = name[..separator];
                if (((prefix is "pureneg" or "pureneg-repair") &&
                    StoragePaths.AnyWorker(IsPureNegWorker, owner.WorkerDirectory)) ||
                    (prefix == "dng" && StoragePaths.AnyWorker(IsAdobeWorker))) return;
            }
            else if (owner.Pid != CurrentOwner.Pid || owner.StartTimeTicks != CurrentOwner.StartTimeTicks) return;

            if (StoragePaths.CanDeleteTree(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex) || ex is JsonException) { }
    }

    internal static bool IsPureNegWorker(string name) => name.Equals("node", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("image-codec", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("pureneg-model-h", StringComparison.OrdinalIgnoreCase);

    private static bool IsAdobeWorker(string name) => name.StartsWith("Adobe DNG Conve", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("DNGConverter", StringComparison.OrdinalIgnoreCase);

    public long TotalBytes() => StoragePaths.DirectoryBytes(Root);
}
