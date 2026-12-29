namespace OpenRevelare.Core;

public sealed record CameraDemosaicDiagnostics(long TotalSamples, long UsableSamples, long AboveOpenSamples,
    long InvalidSamples, long RepairedSamples, long UnrepairedSamples);

public static partial class CaptureWorkflow
{
    // The trial uses the same original lattice and decisions, without allocating an RGB image or a repair plane.
    internal static (float[] Values, int[] Cfa, CameraDemosaicDiagnostics Diagnostics, string? Error) EvaluateLattice(
        CameraTransmissionMeasurement measurement, CameraBadPixelPolicy policy, double limit, bool apply)
    {
        if (!Enum.IsDefined(policy)) throw new ArgumentOutOfRangeException(nameof(policy));
        if (!double.IsFinite(limit) || limit is < 0 or > 0.05) throw new ArgumentOutOfRangeException(nameof(limit));
        int w = measurement.Metadata.Width, h = measurement.Metadata.Height;
        var original = measurement.Transmission;
        var issues = measurement.Issues;
        if (w < 2 || h < 2 || original.LongLength != (long)w * h || issues.Length != original.Length)
            throw new InvalidDataException("Invalid transmission lattice.");
        if (measurement.Metadata.Orientation is not (0 or 3 or 5 or 6))
            throw new NotSupportedException("Unsupported sensor orientation.");
        int[] cfa = measurement.Metadata.BayerChannels.Split(',').Select(int.Parse).Select(c => c == 3 ? 1 : c).ToArray();
        if (cfa.Length != 4 || cfa.Count(c => c == 1) != 2 || !cfa.Contains(0) || !cfa.Contains(2)
            || (Array.IndexOf(cfa, 0) ^ Array.IndexOf(cfa, 2)) != 3)
            throw new NotSupportedException("RGB Bayer required.");

        bool Valid(int i) => float.IsFinite(original[i]) && original[i] > 0
            && (issues[i] & ~CaptureSampleIssue.AboveOpenReference) == 0;
        int Channel(int x, int y) => cfa[(y % 2) * 2 + x % 2];

        int Gather(int x, int y, int channel, bool diagonal, Span<float> neighbors)
        {
            int count = 0;
            for (int yy = Math.Max(0, y - 2); yy <= Math.Min(h - 1, y + 2); yy++)
            for (int xx = Math.Max(0, x - 2); xx <= Math.Min(w - 1, x + 2); xx++)
            {
                if (diagonal && (Math.Abs(xx - x) != 1 || Math.Abs(yy - y) != 1)) continue;
                int j = yy * w + xx;
                if (Channel(xx, yy) == channel && Valid(j)) neighbors[count++] = original[j];
            }
            return count;
        }

        // A clipped highlight can have plenty of valid same-colour neighbours along its boundary.
        bool AdjacentClipping(int x, int y)
        {
            for (int yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++)
            for (int xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++)
                if ((xx != x || yy != y) && (issues[yy * w + xx] & CaptureSampleIssue.SampleSaturated) != 0) return true;
            return false;
        }

        long invalid = 0, above = 0, repaired = 0;
        float[] values = original;
        Span<float> neighbors = stackalloc float[12];
        for (int i = 0; i < original.Length; i++)
        {
            if ((issues[i] & CaptureSampleIssue.AboveOpenReference) != 0) above++;
            if (Valid(i)) continue;
            invalid++;
            if (policy == CameraBadPixelPolicy.StrictZeroTolerance || (issues[i] & CaptureSampleIssue.ReferenceSaturated) != 0) continue;
            int x = i % w, y = i / w, channel = Channel(x, y);
            if ((issues[i] & CaptureSampleIssue.SampleSaturated) != 0 && AdjacentClipping(x, y)) continue;
            int count = channel == 1 ? Gather(x, y, channel, true, neighbors) : 0;
            if (count < 2) count = Gather(x, y, channel, false, neighbors);
            if (count < 2) continue;
            repaired++;
            if (!apply) continue;
            if (ReferenceEquals(values, original)) values = (float[])original.Clone();
            neighbors[..count].Sort();
            values[i] = (float)(((double)neighbors[(count - 1) / 2] + neighbors[count / 2]) / 2);
        }
        long total = original.LongLength, unrepaired = invalid - repaired;
        string? error = null;
        if (unrepaired > 0)
            error = policy == CameraBadPixelPolicy.StrictZeroTolerance
                ? CoreText.F($"有 {invalid} 个 CFA 采样不可用。请检查饱和、非正透射率及暗场和无片场参考。")
                : CoreText.F($"有 {unrepaired} 个采样无法安全修补，请检查连续坏点、高光截断或参考饱和。");
        else if ((double)repaired / total > limit)
            error = CoreText.F($"修补比例 {repaired}/{total} 超过上限 {limit:P3}。请检查曝光和参考文件。");
        return (values, cfa, new(total, total - invalid, above, invalid, repaired, unrepaired), error);
    }
}
