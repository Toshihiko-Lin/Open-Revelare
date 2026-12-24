using System.Collections.Concurrent;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.ViewModels;

internal readonly record struct PrintLutSummary(string Title, LutOutputEncoding OutputEncoding);

internal static class PrintLutMetadata
{
    private readonly record struct FileStamp(long Length, long ModifiedTicks, long CreatedTicks);
    private static readonly ConcurrentDictionary<string, (FileStamp Stamp, PrintLutSummary Summary)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static PrintLutSummary? Read(string path)
    {
        try
        {
            if (PrintLuts.IsBuiltin(path))
                return PrintLuts.Resolve(path) is { } builtin
                    ? new PrintLutSummary(builtin.Title, builtin.OutputEncoding) : null;

            var info = new FileInfo(path);
            string fullPath = info.FullName;
            if (!info.Exists) { Cache.TryRemove(fullPath, out _); return null; }

            var stamp = new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
            if (Cache.TryGetValue(fullPath, out var cached) && cached.Stamp == stamp)
                return cached.Summary;

            CubeLut lut = PrintLuts.ReadDetached(fullPath);
            var summary = new PrintLutSummary(lut.Title, lut.OutputEncoding);
            Cache[fullPath] = (stamp, summary);
            return summary;
        }
        catch { return null; }
    }
}
