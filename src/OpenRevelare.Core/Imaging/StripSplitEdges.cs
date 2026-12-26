namespace OpenRevelare.Core;

internal static class StripSplitEdges
{
    private readonly record struct Column(double Mean, double Sd, double P10, double Median,
        double P60, double P95, double DarkRatio)
    {
        internal bool Backlight(double film) => P10 > Math.Max(0.80, 1.15 * film) && Sd < 0.04;
        internal bool Surround(double film) => P95 < 0.35 * film && Sd < 0.035;

        internal bool Rebate(double film)
        {
            bool dark = DarkRatio >= 0.75 && Mean < 0.75 * film;
            bool lettering = Median < 0.55 * film && P60 < 0.65 * film && P95 > Median + 0.10;
            return dark || lettering;
        }
    }

    internal static (int Lo, int Hi, int FilmWidth) TrimRebateBand(float[] luma, int length, int across,
        int left, int right, StripFormatPreset format)
    {
        int width = right - left;
        int samples = Math.Min(length, 512);
        var values = new float[samples];
        for (int i = 0; i < samples; i++)
        {
            int row = (int)((long)i * length / samples);
            int col = left + width / 4 + i % (width / 2);
            values[i] = luma[row * across + col];
        }
        double film = NumpyStats.Median(values);
        if (film <= 0) return (left, right, width);

        Column Stats(int col)
        {
            double sum = 0, squares = 0;
            int dark = 0;
            for (int i = 0; i < samples; i++)
            {
                int row = (int)((long)i * length / samples);
                float value = luma[row * across + col];
                values[i] = value;
                sum += value;
                squares += (double)value * value;
                if (value < 0.55 * film) dark++;
            }
            Array.Sort(values);
            double mean = sum / samples;
            return new(mean, Math.Sqrt(Math.Max(0, squares / samples - mean * mean)),
                values[samples / 10], values[samples / 2], values[samples * 6 / 10],
                values[samples * 95 / 100], (double)dark / samples);
        }

        int filmWidth = width;
        int Trim(int edge, int step)
        {
            // Continuous white backlight can be part of the lit run found by StripBands.
            int pos = edge;
            while (Math.Abs(pos - edge) < width / 5 && Stats(pos).Backlight(film)) pos += step;
            bool white = pos != edge;
            filmWidth -= Math.Abs(pos - edge);
            if (!white)
            {
                int outside = edge - step;
                if (outside < 0 || outside >= across) return edge;
                Column border = Stats(outside);
                white = border.Backlight(film);
                if (!white && !border.Surround(film)) return edge;
            }
            bool is135 = format is StripFormatPreset.Film135 or StripFormatPreset.Film135Half;
            double fraction = is135 ? 0.16 : white ? 0.14 : 0.06;
            int limit = Math.Min(width / 5, Math.Abs(pos - edge) + (int)(fraction * width));
            while (Math.Abs(pos - edge) < limit && Stats(pos).Rebate(film)) pos += step;
            return pos;
        }

        int lo = Trim(left, 1), hi = Trim(right - 1, -1) + 1;
        return (lo, hi, filmWidth);
    }

    internal static void TrimBlankEndFrames(List<(int Lo, int Hi)> spans, double[] activity, bool[] gapLike)
    {
        var levels = new double[spans.Count];
        var mostlyGap = new bool[spans.Count];
        for (int i = 0; i < spans.Count; i++)
        {
            var (lo, hi) = spans[i];
            int inset = (int)(0.12 * (hi - lo));
            lo += inset;
            hi -= inset;
            levels[i] = NumpyStats.Percentile(activity[lo..hi], 75);
            int gaps = 0;
            for (int r = lo; r < hi; r++)
                if (gapLike[r]) gaps++;
            mostlyGap[i] = gaps * 2 >= hi - lo;
        }

        double cutoff = levels.Max() * 0.25;
        int first = 0, last = spans.Count - 1;
        while (first < last && levels[first] < cutoff && mostlyGap[first]) first++;
        while (last > first && levels[last] < cutoff && mostlyGap[last]) last--;
        spans.RemoveRange(last + 1, spans.Count - 1 - last);
        spans.RemoveRange(0, first);
    }
}
