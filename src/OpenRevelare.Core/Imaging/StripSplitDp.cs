namespace OpenRevelare.Core;

internal static class StripSplitDp
{
    internal static bool NeedsSearch(List<(int Lo, int Hi)> spans, int length, int width,
        double expected, StripFormatPreset format)
    {
        bool known = format != StripFormatPreset.Auto;
        if (spans.Count <= 1) return length >= 2.2 * width || (known && length >= 2 * expected);
        if (!known) return false;
        double[] sizes = spans.Select(s => (double)(s.Hi - s.Lo)).ToArray();
        return sizes.Max() > 1.75 * expected || NumpyStats.Median(sizes) < 0.55 * expected
            || spans.Count * expected < 0.70 * (spans[^1].Hi - spans[0].Lo);
    }

    // The two measurements have different scales. Normalise each against textured rows
    // on this strip, with an absolute noise floor for nearly uniform scanner output.
    internal static (double[] Activity, bool[] GapLike) Profile(double[] sd, double[] gradient, bool[] gutter)
    {
        double contrast = Math.Max(0.005, NumpyStats.Percentile(sd, 90));
        double detail = Math.Max(0.005, NumpyStats.Percentile(gradient, 90));
        var activity = new double[sd.Length];
        var gapLike = new bool[sd.Length];
        for (int i = 0; i < sd.Length; i++)
        {
            activity[i] = Math.Min(1, 0.65 * sd[i] / contrast + 0.35 * gradient[i] / detail);
            // A quiet picture may still have fine detail. Require both measurements
            // to be near the grain floor for a non-bright row to count as bare film.
            gapLike[i] = gutter[i] || (sd[i] < 0.15 * contrast && gradient[i] < 0.15 * detail);
        }
        return (activity, gapLike);
    }

    private static double Otsu(double[] activity)
    {
        const int bins = 256;
        var histogram = new int[bins];
        double total = 0;
        foreach (double value in activity)
        {
            int bin = (int)Math.Round(value * (bins - 1));
            histogram[bin]++;
            total += bin;
        }

        double best = 0, sum = 0, threshold = 0;
        int count = 0;
        for (int i = 0; i < bins; i++)
        {
            count += histogram[i];
            sum += i * histogram[i];
            int rest = activity.Length - count;
            if (count == 0 || rest == 0) continue;
            double low = sum / count, high = (total - sum) / rest;
            double variance = count * rest * (high - low) * (high - low);
            if (variance > best)
            {
                best = variance;
                threshold = (low + high) / (2 * (bins - 1));
            }
        }
        return Math.Max(0.025, threshold);
    }

    internal static List<(int Lo, int Hi)> Search(double[] activity, double expected, double minFraction)
    {
        int length = activity.Length, n = Math.Min(length, 400);
        int Row(int i) => (int)Math.Round((double)i * length / n);
        var profile = new double[n];
        for (int i = 0; i < n; i++)
        {
            int lo = Row(i), hi = Row(i + 1);
            for (int r = lo; r < hi; r++) profile[i] += activity[r];
            profile[i] /= hi - lo;
        }

        double pitch = expected * n / length;
        int min = Math.Max((int)Math.Ceiling(0.52 * pitch), (int)Math.Ceiling(minFraction * n));
        int max = (int)Math.Floor(1.60 * pitch);
        if (min > max || min > n / 2) return [];
        int maxCount = Math.Clamp(n / min, 1, 12);
        double threshold = Otsu(profile);
        var prefix = new double[n + 1];
        var valley = new double[n + 1];
        for (int i = 0; i < n; i++)
        {
            prefix[i + 1] = prefix[i] + profile[i] - threshold;
            if (i > 0) valley[i] = Math.Max(0, 1 - Math.Min(profile[i - 1], profile[i]) / threshold);
        }

        // dp[k,end] is the best net gain for up to k frames in [0,end). Skipping
        // rows is free so a dead leader need not be covered to reach the first frame.
        var previous = new double[n + 1];
        var current = new double[n + 1];
        var start = new int[maxCount + 1, n + 1];
        var penalty = new double[Math.Min(max, n) + 1];
        for (int size = min; size < penalty.Length; size++)
            penalty[size] = 0.5 * (size - pitch) * (size - pitch) / pitch;

        for (int count = 1; count <= maxCount; count++)
        {
            for (int end = min; end <= n; end++)
            {
                double best = current[end - 1];
                int choice = -1;
                for (int lo = Math.Max(0, end - max); lo <= end - min; lo++)
                {
                    double gain = prefix[end] - prefix[lo];
                    if (gain <= 0) continue;
                    double score = previous[lo] + gain - penalty[end - lo]
                        + 0.10 * pitch * (valley[lo] + valley[end]);
                    if (score <= best) continue;
                    best = score;
                    choice = lo;
                }
                current[end] = best;
                start[count, end] = choice;
            }
            (previous, current) = (current, previous);
        }

        var spans = new List<(int Lo, int Hi)>();
        int k = maxCount;
        for (int end = n; end >= min && k > 0;)
        {
            int lo = start[k, end];
            if (lo < 0) { end--; continue; }
            spans.Add((Row(lo), Row(end)));
            k--;
            end = lo;
        }
        spans.Reverse();
        // Pitch alone can tile a long continuous photograph. Demand corroboration
        // from a real valley between successive pieces before replacing stage one.
        for (int i = 1; i < spans.Count; i++)
        {
            int a = Math.Max(0, spans[i - 1].Hi - 1), b = Math.Min(length - 1, spans[i].Lo);
            double lowest = activity[a];
            for (int r = a + 1; r <= b; r++) lowest = Math.Min(lowest, activity[r]);
            if (lowest > 0.85 * threshold) return [];
        }
        return spans;
    }
}
