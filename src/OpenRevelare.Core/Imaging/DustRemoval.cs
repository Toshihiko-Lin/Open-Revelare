namespace OpenRevelare.Core;

public enum DustSpotMode { Heal = 0, Clone = 1 }

/// <summary>Optically corrected, pre-orientation whole-source coordinates.</summary>
public readonly record struct DustSpot(
    double X, double Y, double Radius, bool Automatic = false, double Confidence = 1.0,
    DustSpotMode Mode = DustSpotMode.Heal, double? SourceX = null, double? SourceY = null,
    double Feather = .22, double Opacity = 1, IReadOnlyList<(double X, double Y)>? Path = null)
{
    public DustSpot Clamped()
    {
        static double Unit(double n) => double.IsNaN(n) ? 0 : Math.Clamp(n, 0, 1);
        static double? Source(double? n) => n is double v && double.IsFinite(v) ? Unit(v) : null;
        var path = Path?.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y))
            .Select(p => (Unit(p.X), Unit(p.Y))).ToArray();
        return this with
        {
            X = Unit(X), Y = Unit(Y), Radius = Math.Clamp(Unit(Radius), .00025, .08),
            Confidence = Unit(Confidence), SourceX = Source(SourceX), SourceY = Source(SourceY),
            Feather = ValidStrength(Feather, .22), Opacity = ValidStrength(Opacity, 1),
            Path = path is { Length: >= 2 } ? path : null,
        };
    }

    internal static double ValidStrength(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, .05, 1) : fallback;
}

/// <summary>
/// Texture-preserving, non-destructive dust repair. Dust locations are deliberately user-selected:
/// single-frame automatic detection cannot reliably distinguish film detail from dust.
/// </summary>
/// <remarks>
/// Some repair improvements were inspired by the design of Film Dust Cleaner
/// (https://gitee.com/filmdust/film-dust-cleaner, MIT; reviewed commit
/// 130340ccd803238a1466554654e1f0b6e8430abd). Independently implemented in C# by
/// OpenRevelare; this is an acknowledgement of design ideas, not a code port or runtime dependency.
/// </remarks>
public static class DustRemoval
{
    /// <summary>
    /// Repair the union of all spots in one pass using nearby texture patches. Overlapping brush
    /// discs contribute to one target pixel only once, rather than repeatedly repairing it.
    /// <paramref name="offsetX"/>/<paramref name="offsetY"/> place a decoded slice in the full
    /// source grid and make regional rendering match the whole-frame path.
    /// </summary>
    public static void Apply(ImageBuffer image, IReadOnlyList<DustSpot> spots,
                             int fullWidth = 0, int fullHeight = 0,
                             int offsetX = 0, int offsetY = 0)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(spots);
        if (spots.Count == 0) return;
        fullWidth = fullWidth > 0 ? fullWidth : image.Width;
        fullHeight = fullHeight > 0 ? fullHeight : image.Height;
        // Defer all writes until every donor has been read from the unchanged source.
        var covered = new Dictionary<int, RepairAccumulator>();
        var shapes = Shapes(spots, fullWidth, fullHeight).ToArray();
        foreach (var shape in shapes)
            shape.RasterizeStroke(image.Width, image.Height, offsetX, offsetY);
        foreach (var shape in shapes)
        {
            if (!shape.Intersects(offsetX, offsetY, image.Width, image.Height)) continue;
            Donor? donor = FindDonor(image, shape, shapes, offsetX, offsetY);
            if (donor is null) continue;
            foreach (var (pixel, distance) in shape.Footprint(image.Width, image.Height, offsetX, offsetY))
            {
                int x = pixel % image.Width, y = pixel / image.Width;
                int sx = Math.Clamp(x + donor.Dx, 0, image.Width - 1);
                int sy = Math.Clamp(y + donor.Dy, 0, image.Height - 1);
                int src = (sy * image.Width + sx) * 3;
                double rx = x + offsetX - shape.X, ry = y + offsetY - shape.Y;
                double t = Math.Clamp((1 - distance / shape.Radius) / shape.Spot.Feather, 0, 1);
                float alpha = (float)(t * t * (3 - 2 * t) * shape.Spot.Opacity);
                if (alpha <= 0) continue;
                covered.TryGetValue(pixel, out RepairAccumulator contribution);
                contribution.Weight += alpha;
                contribution.Alpha = Math.Max(contribution.Alpha, alpha);
                for (int c = 0; c < 3; c++)
                {
                    double correction = donor.ColourPlane[c * 3]
                        + donor.ColourPlane[c * 3 + 1] * rx / shape.Radius
                        + donor.ColourPlane[c * 3 + 2] * ry / shape.Radius;
                    contribution.Add(c, (image.Data[src + c] + correction) * alpha);
                }
                covered[pixel] = contribution;
            }
        }

        foreach ((int pixel, RepairAccumulator contribution) in covered)
        {
            int dst = pixel * 3;
            for (int c = 0; c < 3; c++)
                image.Data[dst + c] = image.Data[dst + c] * (1f - contribution.Alpha)
                                    + (float)(contribution.Get(c) / contribution.Weight) * contribution.Alpha;
        }
    }

    private struct RepairAccumulator
    {
        public float Alpha;
        public double Weight;
        public double Red;
        public double Green;
        public double Blue;

        public void Add(int channel, double value)
        {
            if (channel == 0) Red += value;
            else if (channel == 1) Green += value;
            else Blue += value;
        }

        public readonly double Get(int channel) => channel switch
        {
            0 => Red,
            1 => Green,
            _ => Blue,
        };
    }

    private readonly record struct BoundaryPixel(int FullX, int FullY, int Index);
    private sealed record Donor(int Dx, int Dy, double[] ColourPlane);
    private readonly record struct BoundarySample(double X, double Y, double R, double G, double B)
    {
        public double Channel(int c) => c == 0 ? R : c == 1 ? G : B;
    }

    // Split previews have box-relative UVs. Their anchors can be outside the box.
    private static IEnumerable<DustShape> Shapes(IReadOnlyList<DustSpot> spots, int width, int height)
    {
        foreach (var spot in spots.Distinct())
        {
            double radius = Math.Max(1.25, Math.Max(.00025, spot.Radius) * Math.Min(width, height));
            if (!(spot.Radius > 0) || radius > (int.MaxValue - 8) / 6.0) continue;
            var shape = new DustShape(spot, width, height, radius);
            if (shape.Intersects(0, 0, width, height)) yield return shape;
        }
    }

    public static int RequiredHalo(IReadOnlyList<DustSpot> spots, int width, int height)
    {
        double halo = 0;
        foreach (var shape in Shapes(spots, width, height))
        {
            // A single fit uses the entire stroke, even when only one end enters the ROI.
            double reach = shape.Offset is { } d
                ? Math.Max(Math.Abs(d.X), Math.Abs(d.Y)) + 2.5 * shape.Radius + 4
                : (shape.IsStroke ? 7 : 6) * shape.Radius + 8;
            halo = Math.Max(halo, shape.Span + Math.Max(reach, 6 * shape.Radius + 8));
        }
        return (int)Math.Min(Math.Max(width, height), Math.Ceiling(halo));
    }

    internal static void ExpandSourceBounds(IReadOnlyList<DustSpot> spots, int width, int height,
        ref double left, ref double top, ref double right, ref double bottom)
    {
        int x = (int)Math.Floor(left), y = (int)Math.Floor(top);
        int w = (int)Math.Ceiling(right) + 1 - x, h = (int)Math.Ceiling(bottom) + 1 - y;
        foreach (var shape in Shapes(spots, width, height))
        {
            // Always test the original ROI. Accumulation reads the unmodified image, so
            // repairs that only touch a donor need no additional source pixels of their own.
            if (!shape.Intersects(x, y, w, h)) continue;
            var context = shape.ContextBounds();
            left = Math.Min(left, context.Left); top = Math.Min(top, context.Top);
            right = Math.Max(right, context.Right); bottom = Math.Max(bottom, context.Bottom);
        }
    }

    public static bool[] MakeMask(int width, int height, IReadOnlyList<DustSpot> spots)
    {
        var mask = new bool[checked(width * height)];
        foreach (var shape in Shapes(spots, width, height))
        {
            shape.RasterizeStroke(width, height, 0, 0);
            foreach (var (pixel, _) in shape.Footprint(width, height, 0, 0)) mask[pixel] = true;
        }
        return mask;
    }

    private static bool IsMasked(int x, int y, IReadOnlyList<DustShape> shapes)
    {
        foreach (var shape in shapes)
            if (shape.Contains(x, y)) return true;
        return false;
    }

    private static Donor? FindDonor(ImageBuffer image, DustShape target,
        IReadOnlyList<DustShape> shapes, int offsetX, int offsetY)
    {
        bool clone = target.Spot.Mode == DustSpotMode.Clone;
        var fallback = target.Offset is { } manual ? new Donor(manual.X, manual.Y, new double[9]) : null;
        if (clone && fallback is not null) return fallback;
        var boundary = new List<BoundaryPixel>(48);
        void AddBoundary(int fullX, int fullY)
        {
            int x = fullX - offsetX, y = fullY - offsetY;
            if (x < 0 || y < 0 || x >= image.Width || y >= image.Height || IsMasked(fullX, fullY, shapes)) return;
            boundary.Add(new(fullX, fullY, (y * image.Width + x) * 3));
        }
        if (target.IsStroke)
        {
            foreach (var (pixel, distance) in target.StrokePixels)
                if (distance >= target.Radius * 1.25 && distance <= target.Radius * 1.5)
                    AddBoundary(pixel % image.Width + offsetX, pixel / image.Width + offsetY);
            // A narrow annulus can fall entirely between pixel centres.
            if (boundary.Count < 8)
            {
                boundary.Clear();
                foreach (var (pixel, distance) in target.StrokePixels)
                    if (distance >= target.Radius)
                        AddBoundary(pixel % image.Width + offsetX, pixel / image.Width + offsetY);
            }
        }
        else for (int i = 0; i < 48; i++)
        {
            double a = i * Math.PI * 2 / 48;
            AddBoundary((int)Math.Round(target.X + Math.Cos(a) * target.Radius * 1.35),
                (int)Math.Round(target.Y + Math.Sin(a) * target.Radius * 1.35));
        }
        if (boundary.Count < 8) return fallback;
        Span<BoundarySample> samples = new BoundarySample[boundary.Count];
        BoundarySample[]? bestSamples = null;
        int bestDx = 0, bestDy = 0;
        double best = double.MaxValue;
        foreach (var (dx, dy) in target.Candidates())
        {
            if (fallback is null && !target.CleanDonor(dx, dy, shapes, image.Width, image.Height, offsetX, offsetY))
                continue;
            int count = 0;
            double sumR = 0, sumG = 0, sumB = 0;
            for (int i = 0; i < boundary.Count; i++)
            {
                var pixel = boundary[i];
                int fullX = pixel.FullX, fullY = pixel.FullY;
                int x = fullX - offsetX, y = fullY - offsetY;
                int sx = x + dx, sy = y + dy;
                if (sx < 0 || sy < 0 || sx >= image.Width || sy >= image.Height)
                    continue;
                if ((target.IsStroke || fallback is not null) && IsMasked(fullX + dx, fullY + dy, shapes)) continue;
                int p = pixel.Index, q = (sy * image.Width + sx) * 3;
                double r = image.Data[p] - image.Data[q];
                double g = image.Data[p + 1] - image.Data[q + 1];
                double b = image.Data[p + 2] - image.Data[q + 2];
                if (!double.IsFinite(r + g + b)) continue;
                samples[count++] = new((fullX - target.X) / target.Radius,
                    (fullY - target.Y) / target.Radius, r, g, b);
                sumR += r; sumG += g; sumB += b;
            }
            if (count < 8) continue;
            double mr = sumR / count, mg = sumG / count, mb = sumB / count;
            double score = 0;
            for (int i = 0; i < count; i++)
            {
                var s = samples[i];
                score += (s.R - mr) * (s.R - mr) + (s.G - mg) * (s.G - mg) + (s.B - mb) * (s.B - mb);
            }
            // Compare boundary structure independently of exposure. A small colour penalty
            // breaks ties without preferring a flat donor over a matching real edge.
            score = score / count + 0.015 * (mr * mr + mg * mg + mb * mb);
            if (score < best)
            {
                best = score; bestDx = dx; bestDy = dy;
                bestSamples = samples[..count].ToArray();
            }
        }
        return bestSamples is null ? fallback : new(bestDx, bestDy, clone ? new double[9] : FitColourPlane(bestSamples));
    }

    private static double[] FitColourPlane(BoundarySample[] samples)
    {
        // Match low-frequency shading using clean boundary samples; keep the donor's grain.
        var matrix = new double[3, 6];
        Span<double> v = stackalloc double[3];
        foreach (var sample in samples)
        {
            v[0] = 1; v[1] = sample.X; v[2] = sample.Y;
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++) matrix[row, col] += v[row] * v[col];
                for (int c = 0; c < 3; c++) matrix[row, c + 3] += v[row] * sample.Channel(c);
            }
        }
        // Stabilise partially obscured rings without penalising the constant colour offset.
        matrix[1, 1] += samples.Length * 0.05;
        matrix[2, 2] += samples.Length * 0.05;
        for (int pivot = 0; pivot < 3; pivot++)
        {
            double scale = matrix[pivot, pivot];
            for (int col = pivot; col < 6; col++) matrix[pivot, col] /= scale;
            for (int row = 0; row < 3; row++)
            {
                if (row == pivot) continue;
                double factor = matrix[row, pivot];
                for (int col = pivot; col < 6; col++) matrix[row, col] -= factor * matrix[pivot, col];
            }
        }
        var result = new double[9];
        for (int c = 0; c < 3; c++) for (int row = 0; row < 3; row++) result[c * 3 + row] = matrix[row, c + 3];
        return result;
    }
}
