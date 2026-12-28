namespace OpenRevelare.Core;

/// <summary>One calibrated channel of a paper or integer grade. X increases towards paper white.</summary>
public sealed class DarkroomPaperCurve
{
    public static readonly double L = Math.Log10(65536);
    internal const double Grey = (FrameParams.CineonStandardWhiteCode - FrameParams.CineonGreyCode)
        * FrameParams.CineonDensityPerCode;
    private readonly Func<double, double> _evaluate;
    internal const int TableSize = 4096;
    private readonly float[] _lut = new float[TableSize];
    internal ReflectanceTable Reflectance { get; }
    public double ZeroPoint { get; }
    public double ToeExposure { get; }
    public double DMin { get; }
    public double DMax { get; }
    public double White { get; }
    public double Black { get; }

    internal DarkroomPaperCurve(Func<double, double> evaluate)
    {
        _evaluate = evaluate;
        DMin = (1 - Evaluate(1)) * L;
        DMax = (1 - Evaluate(0)) * L;
        White = Math.Pow(10, -DMin);
        Black = Math.Pow(10, -DMax);
        ZeroPoint = ExposureAtDensity(-Math.Log10(.18)) - Grey;
        ToeExposure = Math.Pow(10, ExposureAtDensity(DMin + .04));
        for (int i = 0; i < _lut.Length; i++) _lut[i] = (float)Evaluate(i / (double)(_lut.Length - 1));
        Reflectance = new(-ZeroPoint, L - ZeroPoint, h => Math.Pow(10, -Density(h, 0, false)));
    }

    public double Evaluate(double x) => _evaluate(Math.Clamp(x, 0, 1));

    private double ExposureAtDensity(double density)
    {
        double low = 0, high = 1, target = 1 - density / L;
        for (int i = 0; i < 54; i++)
        {
            double mid = (low + high) / 2;
            if (Evaluate(mid) < target) low = mid;
            else high = mid;
        }
        return (1 - high) * L;
    }

    internal double Density(double relativeExposure, double flash, bool exact)
    {
        double h = relativeExposure + ZeroPoint;
        // Add independent exposures in linear light. Above L the paper is saturated.
        if (flash > 0 && h < L) h = Math.Log10(Math.Pow(10, h) + flash * ToeExposure);
        double x = 1 - Math.Clamp(h / L, 0, 1);
        if (exact) return (1 - Evaluate(x)) * L;
        double index = x * (_lut.Length - 1);
        int i = Math.Min((int)index, _lut.Length - 2);
        double y = _lut[i] + (index - i) * (_lut[i + 1] - _lut[i]);
        if (y == _lut[^1]) return DMin;
        if (y == _lut[0]) return DMax;
        return Math.Clamp((1 - y) * L, DMin, DMax);
    }

    internal static Func<double, double> Sanitize(double[][] points)
    {
        var sorted = points.OrderBy(p => p[0]).ToArray();
        var xs = new List<double>();
        var ys = new List<double>();
        for (int i = 0; i < sorted.Length;)
        {
            double x = sorted[i][0], sum = 0;
            int start = i;
            do { sum += sorted[i++][1]; }
            while (i < sorted.Length && sorted[i][0] - x <= 1e-9);
            xs.Add(x);
            ys.Add(Math.Clamp(sum / (i - start), 0, 1));
        }
        if (xs.Count < 2) throw new InvalidDataException("Paper curve requires two distinct abscissas.");

        // Pool adjacent violators. Each block represents its original number of distinct knots.
        var blocks = new Stack<(double Mean, int Count)>();
        foreach (double y in ys)
        {
            double mean = y;
            int count = 1;
            while (blocks.TryPeek(out var previous) && previous.Mean > mean)
            {
                blocks.Pop();
                mean = (mean * count + previous.Mean * previous.Count) / (count + previous.Count);
                count += previous.Count;
            }
            blocks.Push((mean, count));
        }
        int end = ys.Count;
        foreach (var block in blocks)
            for (int i = 0; i < block.Count; i++) ys[--end] = block.Mean;
        var spline = new Pchip(xs.ToArray(), ys.ToArray());
        return x => spline.Eval(Math.Clamp(x, xs[0], xs[^1]));
    }
}
