namespace OpenRevelare.Application;

public enum MemoryProfile { Auto = 0, LowMemory = 1, HighPerformance = 2 }
public enum MemoryPressureLevel { Normal = 0, Moderate = 1, Critical = 2 }

public sealed record MemoryLimits(
    long PreviewBytes, long TileRamBytes, long PreparedBytes, int PreparedCount,
    long FilmBytes, int FilmCount, long ParentBytes, long RawSourceBytes,
    int WarmupNeighbors, int WarmupDelayMs, int RollWarmWorkers, int DecodeConcurrencyCap,
    long DecodeReserveBytes, bool AllowGpuResident, long GpuResidentFilmMaxPerSlot,
    bool PreferBoundedExport);

public static class RuntimeMemoryPolicy
{
    private const long MiB = 1L << 20;

    public static MemoryLimits Resolve(MemoryProfile profile, long totalBytes)
    {
        int tier = totalBytes < (12L << 30) ? 8 : totalBytes < (24L << 30) ? 16 : 32;
        return (profile, tier) switch
        {
            // Preview, tile, prepared/count, film/count, parent, RAW, neighbors, workers, cap, reserve (MiB)
            (MemoryProfile.LowMemory, _) => Limits(128, 16, 0, 0, 40, 2, 0, 0, 0, 1, 1, 2048, false, true),
            (MemoryProfile.Auto, 8) => Limits(192, 16, 0, 0, 40, 2, 128, 128, 0, 2, 2, 2048, false),
            (MemoryProfile.Auto, 16) => Limits(448, 32, 64, 1, 48, 3, 256, 192, 1, 3, 4, 2048),
            (MemoryProfile.Auto, _) => Limits(768, 64, 96, 2, 48, 3, 512, 256, 2, 4, 6, 3072),
            (MemoryProfile.HighPerformance, 8) => Limits(256, 32, 64, 1, 48, 3, 128, 128, 1, 2, 3, 2048),
            (MemoryProfile.HighPerformance, 16) => Limits(640, 64, 96, 2, 48, 3, 384, 256, 2, 4, 6, 2048),
            (MemoryProfile.HighPerformance, _) => Limits(1024, 64, 128, 2, 64, 3, 512, 256, 2, 6, 8, 2048),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
    }

    private static MemoryLimits Limits(int preview, int tile, int prepared, int preparedCount,
        int film, int filmCount, int parent, int raw, int neighbors, int workers, int cap,
        int reserve, bool resident = true, bool bounded = false) => checked(new MemoryLimits(
            preview * MiB, tile * MiB, prepared * MiB, preparedCount, film * MiB, filmCount,
            parent * MiB, raw * MiB, neighbors, neighbors switch { 0 => 0, 1 => 500, _ => 350 },
            workers, cap, reserve * MiB, resident, resident ? 32 * MiB : 0, bounded));

    internal static MemoryLimits UnderPressure(MemoryLimits limits, MemoryPressureLevel pressure)
    {
        if (pressure == MemoryPressureLevel.Normal) return limits;
        bool critical = pressure == MemoryPressureLevel.Critical;
        return limits with
        {
            PreviewBytes = critical ? 0 : Math.Min(limits.PreviewBytes / 2, 384 * MiB),
            TileRamBytes = critical ? 0 : limits.TileRamBytes / 2,
            PreparedBytes = 0, PreparedCount = 0, ParentBytes = 0,
            FilmBytes = critical ? 0 : limits.FilmBytes, FilmCount = critical ? 0 : limits.FilmCount,
            RawSourceBytes = critical ? 0 : Math.Min(limits.RawSourceBytes, 64 * MiB),
            WarmupNeighbors = 0, WarmupDelayMs = 0, RollWarmWorkers = critical ? 0 : 1,
            AllowGpuResident = false, GpuResidentFilmMaxPerSlot = 0
        };
    }
}

public sealed record MemoryReleaseResult(long ReleasedEstimateBytes, int ActiveInUseCount, long? AvailableBytesAfter);

public readonly record struct RuntimePoolSnapshot(long Preview = 0, long Tile = 0, long Prepared = 0,
    long Film = 0, long Parent = 0, long FullAndRegion = 0, int InFlightDecodeCount = 0,
    long InFlightDecodeBytes = 0, int ActiveInUseCount = 0);

public sealed record RuntimeMemorySnapshot(MemoryProfile Profile, MemoryLimits Limits, MemoryPressureLevel Pressure,
    long TotalBytes, long? AvailableBytes, long WorkingSetBytes, long EstimatedManagedBytes, long LastGcPinnedBytes,
    long Preview, long Tile, long Prepared, long Film, long Parent, long RawSource, long FullAndRegion,
    int InFlightDecodeCount, long InFlightDecodeBytes, long GpuEstimatedBytes, string GpuState,
    int ActiveInUseCount)
{
    internal long ResidentBytes => Preview + Tile + Prepared + Film + Parent + RawSource + FullAndRegion + GpuEstimatedBytes;
}
