namespace OpenRevelare.Core;

/// <summary>Clockwise correction in the detector's transposed (long axis down) space.</summary>
internal static class StripSplitTilt
{
    internal static double Estimate(float[] luma, int length, int across)
    {
        if (across < 32 || length < 1.5 * across) return 0;
        int h = Math.Min(length, 640);
        int w = (int)Math.Round((double)across * h / length);
        if (w < 2) return 0;
        if (length > h)
        {
            var preview = new float[h * w];
            double scale = (double)length / h;
            for (int r = 0; r < h; r++)
                for (int c = 0; c < w; c++)
                    preview[r * w + c] = Sample(luma, across, length,
                        (c + 0.5) * across / w - 0.5, (r + 0.5) * scale - 0.5);
            luma = preview;
        }

        double best = 0, peak = 0;
        void Search(int centre, int step, int radius)
        {
            // Integer tenths keep the search symmetric and the tie break deterministic.
            var scores = new double[2 * radius + 1];
            Parallel.For(0, scores.Length, i =>
            {
                int angle = centre + (i - radius) * step;
                if (Math.Abs(angle) <= 50) scores[i] = Energy(luma, w, h, angle / 10.0);
            });
            for (int i = 0; i < scores.Length; i++)
            {
                double angle = (centre + (i - radius) * step) / 10.0;
                if (scores[i] > peak || (scores[i] == peak && Math.Abs(angle) < Math.Abs(best)))
                    (best, peak) = (angle, scores[i]);
            }
        }

        Search(0, 5, 10);
        Search((int)Math.Round(best * 10), 2, 2);
        return Math.Abs(best) < 0.35 || peak < 1e-8 ? 0 : best;
    }

    private static double Energy(float[] pixels, int w, int h, double degrees)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
        int margin = (int)(w * 0.08);
        // Ignore end rows where the artificial fill edge could win the search.
        int pad = (int)Math.Ceiling(0.044 * w);
        double previous = 0, energy = 0;
        for (int r = pad; r < h - pad; r++)
        {
            double x = cx + (margin - cx) * cos + (r - cy) * sin;
            double y = cy - (margin - cx) * sin + (r - cy) * cos;
            double sum = 0;
            for (int c = margin; c < w - margin; c++, x += cos, y -= sin)
                sum += Sample(pixels, w, h, x, y);
            double mean = sum / (w - 2 * margin);
            if (r > pad) energy += (mean - previous) * (mean - previous);
            previous = mean;
        }
        return energy;
    }

    internal static float[] Rotate(float[] pixels, int h, int w, double degrees)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
        var result = new float[pixels.Length];
        Parallel.For(0, h, r =>
        {
            for (int c = 0; c < w; c++)
                result[r * w + c] = Sample(pixels, w, h,
                    cx + (c - cx) * cos + (r - cy) * sin,
                    cy - (c - cx) * sin + (r - cy) * cos);
        });
        return result;
    }

    private static float Sample(float[] pixels, int w, int h, double x, double y)
    {
        if (x < 0 || x > w - 1 || y < 0 || y > h - 1) return 0;
        int col = Math.Min((int)x, w - 2), row = Math.Min((int)y, h - 2);
        int i = row * w + col;
        double u = x - col, v = y - row;
        double top = pixels[i] * (1 - u) + pixels[i + 1] * u;
        double bottom = pixels[i + w] * (1 - u) + pixels[i + w + 1] * u;
        return (float)(top * (1 - v) + bottom * v);
    }
}
