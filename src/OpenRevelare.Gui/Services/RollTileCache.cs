using System.Runtime.InteropServices;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

/// <summary>Exact linear thumbnail inputs with a bounded hot set and a temporary file per roll.</summary>
internal sealed class RollTileCache(long residentLimit, Func<long?> availableBytes,
    long maxDiskBytes = RollTileCache.DefaultMaxDiskBytes, AppTempStorage? tempStorage = null) : IDisposable
{
    internal const long DefaultMaxDiskBytes = 512L << 20;
    private sealed record StoredTile(long Offset, int Width, int Height, double SourceStep,
        WorkingSpaceId Space, WorkingAdmission Admission, SourceDescriptor Source, SourceStamp Stamp);

    private readonly object _gate = new();
    private readonly PreviewCache _resident = new(residentLimit, availableBytes, probeIntervalMs: 2_000);
    private readonly Dictionary<string, StoredTile> _index = new(StringComparer.Ordinal);
    private readonly AppTempStorage _tempStorage = tempStorage ?? AppTempStorage.Default;
    private readonly long _maxDiskBytes = Math.Max(0, maxDiskBytes);
    private FileStream? _file;
    private DirectoryInfo? _workspace;
    private long _fileLength;
    private long _generation;
    private bool _disposed;

    internal long Generation { get { lock (_gate) return _generation; } }
    internal long ResidentBytes => _resident.ResidentBytes;
    internal long DiskBytes { get { lock (_gate) return _fileLength; } }

    internal bool Contains(string key)
    {
        lock (_gate) return _index.ContainsKey(key) || _resident.Get(key, promote: false) is not null;
    }

    internal void Protect(IEnumerable<string> keys, string? currentKey = null) => _resident.Protect(keys, currentKey);
    internal void ApplyLimits(long bytes) => _resident.ApplyLimits(bytes);
    internal (long ResidentBytes, int Count) Snapshot() => _resident.Snapshot();
    internal void TrimForPressure(bool currentOnly = false) => _resident.TrimForPressure(currentOnly);
    internal void TrimResident() => _resident.TrimToProtected();

    internal void Put(string key, WorkingFrame tile, SourceStamp stamp, long generation)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation || !stamp.IsCurrent || Contains(key)) return;
            ImageBuffer pixels = tile.Pixels;
            var bytes = MemoryMarshal.AsBytes(pixels.Data.AsSpan());
            try
            {
                if (bytes.Length <= _maxDiskBytes - _fileLength)
                {
                    _file ??= OpenTemporaryFile();
                    RandomAccess.Write(_file.SafeFileHandle, bytes, _fileLength);
                    _index.Add(key, new StoredTile(_fileLength, pixels.Width, pixels.Height,
                        pixels.SourceQuantisationStep, tile.Space, tile.Admission, tile.Source, stamp));
                    _fileLength += bytes.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Temp storage is optional. Keep only the normal in-memory working set.
            }
            _resident.PutIfCurrent(key, tile, pixels.Width, pixels.Height, _resident.Generation, stamp);
        }
    }

    internal WorkingFrame? Get(string key, long generation, bool promote = true)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation) return null;
            if (_resident.Get(key, promote) is { } hit) return hit.Working;
            if (_file is null || !_index.TryGetValue(key, out StoredTile? tile) || !tile.Stamp.IsCurrent)
                return null;

            var pixels = new ImageBuffer(tile.Width, tile.Height) { SourceQuantisationStep = tile.SourceStep };
            var bytes = MemoryMarshal.AsBytes(pixels.Data.AsSpan());
            try
            {
                for (int offset = 0; offset < bytes.Length;)
                {
                    int read = RandomAccess.Read(_file.SafeFileHandle, bytes[offset..], tile.Offset + offset);
                    if (read == 0) throw new EndOfStreamException();
                    offset += read;
                }
            }
            catch (IOException)
            {
                _index.Remove(key);
                return null;
            }
            if (!tile.Stamp.IsCurrent) return null;
            var restored = DecodedSources.Track(new WorkingFrame(pixels, tile.Space, tile.Admission, tile.Source), tile.Stamp);
            if (promote)
                _resident.PutIfCurrent(key, restored, tile.Width, tile.Height, _resident.Generation, tile.Stamp);
            return restored;
        }
    }

    internal void InvalidateSource(string fullPath)
    {
        lock (_gate)
        {
            _generation++;
            _resident.InvalidateSource(fullPath);
            foreach (var key in _index.Where(pair => pair.Value.Stamp.Path == fullPath).Select(pair => pair.Key).ToArray())
                _index.Remove(key);
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _generation++;
            _resident.Clear();
            _index.Clear();
            _file?.Dispose();
            _file = null;
            if (_workspace is { } workspace) _tempStorage.ReleaseWorkspace(workspace.FullName);
            _workspace = null;
            _fileLength = 0;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
        }
    }

    private FileStream OpenTemporaryFile()
    {
        _workspace ??= _tempStorage.CreateWorkspace("tiles");
        string path = Path.Combine(_workspace.FullName, "tiles.tmp");
        // No managed buffering: the index addresses individual tiles by byte offset.
        return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.Read | FileShare.Delete, bufferSize: 1, FileOptions.RandomAccess | FileOptions.DeleteOnClose);
    }
}
