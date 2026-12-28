using System.Security.Cryptography;
using System.Text;

namespace OpenRevelare.Core;

internal static class ProjectStore
{
    internal static string SaveCore(string path, Project.Data d, string? expectedRevision, bool checkRevision)
    {
        // Build the JSON tree before touching the filesystem, as in the original save path.
        var root = ProjectCodec.BuildJson(d);
        string? dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        string json = ProjectCodec.SerializeJson(root, d.UseRelativePaths, dir);
        using var gate = ProjectGate(path);
        EnterProjectGate(gate);
        try
        {
            if (checkRevision && !string.Equals(ReadRevision(path), expectedRevision, StringComparison.Ordinal))
                throw new IOException(CoreText.T("工程已被另一窗口或程序修改。请另存恢复副本，或重新打开工程后再编辑。"));
            // Temp file + atomic replace, not a direct overwrite: the GUI autosaves this file on every
            // idle pause, and a process killed mid-write would otherwise leave a truncated project —
            // i.e. lose the whole roll's edit rather than the last few seconds of it.
            AtomicFile.WriteAllText(path, json);
            d.LoadedFormatVersion = root["version"]!.GetValue<int>();
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }
        finally { gate.ReleaseMutex(); }
    }

    internal static (Project.Data Data, string Revision) LoadWithRevision(string path)
    {
        byte[] bytes;
        using (var gate = ProjectGate(path))
        {
            EnterProjectGate(gate);
            try { bytes = File.ReadAllBytes(path); }
            finally { gate.ReleaseMutex(); }
        }
        string revision = Convert.ToHexString(SHA256.HashData(bytes));
        return (ProjectCodec.DeserializeJson(bytes, path), revision);
    }

    private static Mutex ProjectGate(string path)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant();
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)));
        return new Mutex(false, "OpenRevelare.Project." + name);
    }

    private static void EnterProjectGate(Mutex gate)
    {
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(30)))
                throw new IOException(CoreText.T("等待工程文件写入超时。"));
        }
        catch (AbandonedMutexException) { /* prior writer stopped; inspect the file below */ }
    }

    private static string? ReadRevision(string path)
        => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null;
}
