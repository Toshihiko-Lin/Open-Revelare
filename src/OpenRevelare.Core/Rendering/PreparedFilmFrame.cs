namespace OpenRevelare.Core;

/// <summary>
/// Owned, unexposed Stage-1 pixels after source corrections, inversion and geometry, plus the
/// matching layout-fill mask. Finishing always copies the pixels, so repeated creative edits
/// cannot mutate the preparation. Rebuild after any source, calibration or geometry change.
/// </summary>
public sealed class PreparedFilmFrame
{
    private static long _nextGpuId;
    internal long ResidentGpuId { get; } = Interlocked.Increment(ref _nextGpuId);
    public ColorPipelineVersion PipelineVersion { get; }
    internal ImageBuffer Pixels { get; }
    internal bool[]? Fill { get; }
    // Diagnostic consumers may inspect the cached film but cannot edit it in place.
    public int Width => Pixels.Width;
    public int Height => Pixels.Height;
    public ReadOnlySpan<float> Density => Pixels.Data;
    public ReadOnlySpan<bool> FillMask => Fill;
    public long ResidentBytes => (long)Pixels.Data.Length * sizeof(float) + (Fill?.LongLength ?? 0);

    internal PreparedFilmFrame(ImageBuffer pixels, bool[]? fill, ColorPipelineVersion version)
    {
        PipelineVersion = version;
        Pixels = pixels;
        Fill = fill;
    }
}
