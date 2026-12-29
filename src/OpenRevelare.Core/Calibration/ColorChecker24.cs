namespace OpenRevelare.Core;

/// <summary>ColorChecker Classic, row-major. DiVERE cc24data, linear AP1/D60 (see THIRD_PARTY_NOTICES).</summary>
public static class ColorChecker24
{
    public sealed record Patch(string Id, string Name, double R, double G, double B)
    {
        public double[] AcesCg => [R, G, B];
    }

    public static IReadOnlyList<Patch> Patches { get; } = Array.AsReadOnly<Patch>(
    [
        new("A1", "Dark skin", 0.13573531854972634, 0.08509454660016365, 0.05818091296977241),
        new("A2", "Light skin", 0.45419618109911997, 0.3005911887185065, 0.23056476681878726),
        new("A3", "Blue sky", 0.14604600928945485, 0.19163968957532757, 0.31570280461990446),
        new("A4", "Foliage", 0.11835394238509173, 0.145321384649497, 0.06360852347134777),
        new("A5", "Blue flower", 0.22561242364409737, 0.2168092086408718, 0.40278685801778763),
        new("A6", "Bluish green", 0.26636108794532953, 0.4840914140545176, 0.4183598281993795),
        new("B1", "Orange", 0.507756363464606, 0.22532850916029634, 0.0574209525496454),
        new("B2", "Purplish blue", 0.09119711872180948, 0.10575135068819774, 0.3559002271520922),
        new("B3", "Moderate red", 0.3808612196127808, 0.11713281566147782, 0.12297318965071784),
        new("B4", "Purple", 0.08772787210447246, 0.048002694227224724, 0.1269957916565752),
        new("B5", "Yellow green", 0.38030307309881195, 0.4828442901382052, 0.09981661401486625),
        new("B6", "Orange yellow", 0.5934898520659214, 0.379672362212243, 0.07100511788406394),
        new("C1", "Blue", 0.041764947734080765, 0.05360479936383886, 0.2627153310727044),
        new("C2", "Green", 0.13229876571943336, 0.2685841257484805, 0.08852655041181165),
        new("C3", "Red", 0.29750432856715076, 0.057500729748212985, 0.04835748433317811),
        new("C4", "Yellow", 0.7241308836800651, 0.5838485722897149, 0.08423494481303871),
        new("C5", "Magenta", 0.3632891081530243, 0.1166283585875548, 0.27638048029485424),
        new("C6", "Cyan", 0.07024816550698874, 0.21613131676066444, 0.35276458682832246),
        new("D1", "White", 0.8791659208479877, 0.8839434183435292, 0.8406780578397479),
        new("D2", "Neutral 8", 0.5870410260356339, 0.5915166708093237, 0.5852753533736028),
        new("D3", "Neutral 6.5", 0.3612024750311301, 0.36638865397264525, 0.3652800852085389),
        new("D4", "Neutral 5", 0.19032426940108513, 0.19079466371435785, 0.1899197126975993),
        new("D5", "Neutral 3.5", 0.08705690445471057, 0.0885514781782821, 0.08960006756735624),
        new("D6", "Black", 0.03144509844559294, 0.03149652513787528, 0.032209519343816474),
    ]);
    public const int NeutralStart = 18;
    public static ReadOnlySpan<int> NeutralIndices => [18, 19, 20, 21, 22, 23];

    /// <summary>Square-to-quad homography shared with the interactive overlay. Output is normalized.</summary>
    public static Func<double, double, (double X, double Y)> Projection((double X, double Y)[] corners)
    {
        if (corners is not { Length: 4 } || corners.Any(p => !(p.X >= 0 && p.X <= 1 && p.Y >= 0 && p.Y <= 1)))
            throw new ArgumentException(CoreText.T("需要四个归一化的色卡顶点。"), nameof(corners));
        double sign = 0;
        for (int i = 0; i < 4; i++)
        {
            var p = corners[i];
            var q = corners[(i + 1) % 4];
            var r = corners[(i + 2) % 4];
            double cross = (q.X - p.X) * (r.Y - q.Y) - (q.Y - p.Y) * (r.X - q.X);
            if (Math.Abs(cross) < 1e-9 || cross * sign < 0)
                throw new ArgumentException(CoreText.T("色卡四角必须构成非退化的凸四边形。"), nameof(corners));
            sign = cross;
        }
        var a = corners[0]; var b = corners[1]; var c = corners[2]; var d = corners[3];
        double bx = b.X - c.X, by = b.Y - c.Y, dx = d.X - c.X, dy = d.Y - c.Y;
        double x = a.X - b.X + c.X - d.X, y = a.Y - b.Y + c.Y - d.Y;
        double det = bx * dy - by * dx;
        double g = (x * dy - y * dx) / det, h = (bx * y - by * x) / det;
        return (u, v) =>
        {
            u /= 6; v /= 4;
            double w = 1 + g * u + h * v;
            return ((a.X + ((1 + g) * b.X - a.X) * u + ((1 + h) * d.X - a.X) * v) / w,
                    (a.Y + ((1 + g) * b.Y - a.Y) * u + ((1 + h) * d.Y - a.Y) * v) / w);
        };
    }

    public static double[][] ExtractPatches(ImageBuffer linearImage, (double X, double Y)[] cornersNormalized,
        double innerMargin = .30)
    {
        if (!(innerMargin >= 0 && innerMargin < .5)) throw new ArgumentOutOfRangeException(nameof(innerMargin));
        var project = Projection(cornersNormalized);
        var result = new double[24][];
        int width = linearImage.Width, height = linearImage.Height;
        var pixels = linearImage.Data;
        var samples = new double[3 * 81];
        for (int i = 0; i < 24; i++)
        {
            for (int j = 0; j < 81; j++)
            {
                var p = project(i % 6 + innerMargin + j % 9 * (1 - 2 * innerMargin) / 8,
                                i / 6 + innerMargin + j / 9 * (1 - 2 * innerMargin) / 8);
                double x = Math.Clamp(p.X, 0, 1) * (width - 1), y = Math.Clamp(p.Y, 0, 1) * (height - 1);
                int n = ((int)y * width + (int)x) * 3;
                int right = (int)x < width - 1 ? 3 : 0, down = (int)y < height - 1 ? 3 * width : 0;
                double fx = x - (int)x, fy = y - (int)y;
                for (int k = n; k < n + 3; k++)
                    samples[(k - n) * 81 + j] =
                        (1 - fy) * ((1 - fx) * pixels[k] + fx * pixels[k + right]) +
                        fy * ((1 - fx) * pixels[k + down] + fx * pixels[k + down + right]);
            }
            result[i] = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var channel = samples.AsSpan(c * 81, 81);
                channel.Sort();
                double sum = 0;
                foreach (double sample in channel[8..^8]) sum += sample;
                if (!double.IsFinite(sum) || sum <= 0)
                    throw new InvalidOperationException(CoreText.F($"色块 {Patches[i].Id} 的透射率非正或无效。"));
                result[i][c] = sum / 65;
            }
        }
        return result;
    }

    private static readonly double[,] Xyz = ColorPipeline.Working.ToXyz();
    private static readonly double[] White = ColorSpaces.Apply(Xyz, [1, 1, 1]);
    internal static double Luminance(double r, double g, double b) => Xyz[1, 0] * r + Xyz[1, 1] * g + Xyz[1, 2] * b;

    public static (double L, double A, double B) AcesCgToLab(double r, double g, double b)
    {
        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (841.0 / 108) * t + 4.0 / 29;
        if (r == g && g == b) return (116 * F(g) - 16, 0, 0);
        double x = F((Xyz[0, 0] * r + Xyz[0, 1] * g + Xyz[0, 2] * b) / White[0]);
        double y = F(Luminance(r, g, b) / White[1]);
        double z = F((Xyz[2, 0] * r + Xyz[2, 1] * g + Xyz[2, 2] * b) / White[2]);
        return (116 * y - 16, 500 * (x - y), 200 * (y - z));
    }

    // Sharma, Wu & Dalal (2005), equations 2–22. All angular quantities in degrees.
    public static double DeltaE00((double L, double A, double B) lab1, (double L, double A, double B) lab2)
    {
        const double rad = Math.PI / 180;
        static double Sq(double x) => x * x;
        static double Chroma(double a, double b) => Math.Sqrt(a * a + b * b);
        static double Hue(double a, double b)
        {
            if (a == 0 && b == 0) return 0;
            double h = Math.Atan2(b, a) / rad;
            return h < 0 ? h + 360 : h;
        }
        static double Ratio(double c)
        {
            double c7 = c * Sq(c * c * c);
            return Math.Sqrt(c7 / (c7 + 6103515625.0));
        }
        var (l1, a1, b1) = lab1; var (l2, a2, b2) = lab2;
        double g = .5 * (1 - Ratio((Chroma(a1, b1) + Chroma(a2, b2)) / 2));
        a1 *= 1 + g; a2 *= 1 + g;
        double c1 = Chroma(a1, b1), c2 = Chroma(a2, b2);
        double h1 = Hue(a1, b1), h2 = Hue(a2, b2);
        double dh = h2 - h1, h = (h1 + h2) / 2;
        if (c1 * c2 == 0) { dh = 0; h = h1 + h2; }
        else if (Math.Abs(dh) > 180 + 1e-12)
        {
            dh += dh > 0 ? -360 : 360;
            h += h < 180 ? 180 : -180;
        }
        double t = 1 - .17 * Math.Cos((h - 30) * rad) + .24 * Math.Cos(2 * h * rad)
                     + .32 * Math.Cos((3 * h + 6) * rad) - .20 * Math.Cos((4 * h - 63) * rad);
        double l = Sq((l1 + l2) / 2 - 50), c = (c1 + c2) / 2;
        double dl = (l2 - l1) / (1 + .015 * l / Math.Sqrt(20 + l));
        double dc = (c2 - c1) / (1 + .045 * c);
        double dH = 2 * Math.Sqrt(c1 * c2) * Math.Sin(dh * rad / 2) / (1 + .015 * c * t);
        double rt = -2 * Ratio(c) * Math.Sin(60 * rad * Math.Exp(-Sq((h - 275) / 25)));
        return Math.Sqrt(dl * dl + dc * dc + dH * dH + rt * dc * dH);
    }
}
