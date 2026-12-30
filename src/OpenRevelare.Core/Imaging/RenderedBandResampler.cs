using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>
/// Streaming CPU equivalent of <see cref="Resample.ResizeRendered"/>. Supply contiguous,
/// full-width bands from top to bottom. Each band may be reused as soon as AddRows returns.
/// </summary>
public sealed class RenderedBandResampler
{
    private readonly CharacterizedPixelEncoding _encoding;
    private readonly OutputRecipe _recipe;
    private readonly ColorSpaceDef? _transfer;
    private readonly OutputRender.SampleDecoder? _decoder;
    private readonly (int Start, float[] Weights)[]? _xTaps, _yTaps;
    private readonly ImageBuffer _output;
    private float[] _scratch = [];
    private int _nextRow, _firstOutputRow;
    private RenderedFrame? _finished;

    public int SourceWidth { get; }
    public int SourceHeight { get; }
    public int TargetWidth { get; }
    public int TargetHeight { get; }
    public bool IsNoOp => TargetWidth == SourceWidth && TargetHeight == SourceHeight;

    public RenderedBandResampler(int sourceWidth, int sourceHeight, int longEdge, bool allowUpscale,
        CharacterizedPixelEncoding encoding, OutputRecipe recipe)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentNullException.ThrowIfNull(recipe);
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        _encoding = encoding;
        _recipe = recipe;
        (TargetWidth, TargetHeight) = Resample.LongEdgeSize(sourceWidth, sourceHeight, longEdge, allowUpscale);
        _output = new ImageBuffer(TargetWidth, TargetHeight);
        if (IsNoOp) return;

        _transfer = Resample.ResolveTransferSpace(encoding, recipe);
        if (_transfer is { } space) _decoder = new OutputRender.SampleDecoder(space);
        if (TargetWidth != sourceWidth) _xTaps = Resample.AxisTaps(sourceWidth, TargetWidth);
        if (TargetHeight != sourceHeight) _yTaps = Resample.AxisTaps(sourceHeight, TargetHeight);
    }

    public void AddRows(int sourceY, ImageBuffer band)
    {
        ArgumentNullException.ThrowIfNull(band);
        if (sourceY != _nextRow)
            throw new ArgumentOutOfRangeException(nameof(sourceY), $"Expected source row {_nextRow}.");
        if (band.Width != SourceWidth || band.Height <= 0 || band.Height > SourceHeight - sourceY)
            throw new ArgumentException("Expected a full-width band within the remaining source rows.", nameof(band));

        if (sourceY == 0) _output.InheritSourceFrom(band);
        int stride = TargetWidth * 3;
        int count = checked(stride * band.Height);
        float[] rows = band.Data;
        if (_xTaps is not null || _decoder.HasValue)
        {
            if (_scratch.Length < count) _scratch = new float[count];
            rows = _scratch;
            if (_xTaps is not null)
                Resample.FilterAxisInto(band.Data, SourceWidth, band.Height, _xTaps, true, rows, _decoder);
            else if (_decoder is { } decoder)
                for (int i = 0; i < count; i++) rows[i] = decoder.Decode(band.Data[i]);
        }

        if (_yTaps is null)
            Array.Copy(rows, 0, _output.Data, sourceY * stride, count);
        else
            AccumulateRows(rows, stride, sourceY, sourceY + band.Height, _yTaps);
        _nextRow += band.Height;
    }

    private void AccumulateRows(float[] rows, int stride, int first, int end,
        (int Start, float[] Weights)[] taps)
    {
        // Both ends of the tap windows are monotone, including folded Catmull-Rom borders.
        // Skip finished rows once, then visit only windows overlapping this band.
        while (_firstOutputRow < taps.Length &&
               taps[_firstOutputRow].Start + taps[_firstOutputRow].Weights.Length <= first)
            _firstOutputRow++;
        int stop = _firstOutputRow;
        while (stop < taps.Length && taps[stop].Start < end) stop++;

        void Accumulate(int oy)
        {
            var (start, weights) = taps[oy];
            int limit = Math.Min(end, start + weights.Length);
            int dst = oy * stride;
            // Keep the running sum in the output. Adding band subtotals would change rounding.
            for (int sy = Math.Max(first, start); sy < limit; sy++)
            {
                float weight = weights[sy - start];
                if (weight == 0f) continue;
                int src = (sy - first) * stride;
                for (int i = 0; i < stride; i++)
                    _output.Data[dst + i] += rows[src + i] * weight;
            }
        }

        if (stop == _firstOutputRow + 1) Accumulate(_firstOutputRow);
        else ParallelSweep.For(_firstOutputRow, stop, Accumulate);
    }

    /// <summary>Finish once all rows have arrived. An optional matching template preserves
    /// a transient preview's fingerprint policy.</summary>
    public RenderedFrame Finish(RenderedFrame? metadataTemplate = null)
    {
        if (_nextRow != SourceHeight) throw new InvalidOperationException("Source rows are missing.");
        if (metadataTemplate is not null &&
            (metadataTemplate.Encoding != _encoding || metadataTemplate.Recipe != _recipe))
            throw new ArgumentException("Template encoding and recipe must match the bands.", nameof(metadataTemplate));
        if (_finished is not null) return _finished;

        if (_transfer is { } space) OutputRender.Encode(_output.Data, space);
        _scratch = [];
        // Capture only the finished rendition in the deferred fingerprint, never the accumulator.
        var pixels = _output;
        var encoding = _encoding;
        var recipe = _recipe;
        if (metadataTemplate is { HasComputedFingerprint: false })
            return _finished = new RenderedFrame(pixels, encoding, recipe, metadataTemplate.Fingerprint);
        return _finished = recipe.PipelineVersion == ColorPipelineVersion.LegacyV1
            ? new RenderedFrame(pixels, encoding, recipe, new RenderFingerprint.Unavailable(
                FingerprintUnavailableReason.LegacyPipelineHasNoVersionedRecipe))
            : new RenderedFrame(pixels, encoding, recipe,
                () => RenderFingerprint.ComputeManaged(pixels, encoding, recipe));
    }
}
