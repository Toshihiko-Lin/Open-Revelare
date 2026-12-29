// SPDX-License-Identifier: Apache-2.0
// Copyright Contributors to the ACES Project.
// Managed forward-only adaptation of aces-core 069b0bc3, OutputTransform and Tonescale.
// Column vectors, double precision and zero-based tables with a repeated endpoint.
using System.Collections.Concurrent;
using static System.Math;
using static OpenRevelare.Core.NegativeSceneAdapter;
using Triple = (double X, double Y, double Z);

namespace OpenRevelare.Core;

public sealed class Aces2Output
{
    private static readonly ConcurrentDictionary<(double, ColorSpaceDef), Lazy<Aces2Output>> Cache = new();
    public static Aces2Output For(double peakNits, ColorSpaceDef limitingPrimaries) =>
        Cache.GetOrAdd((peakNits, limitingPrimaries), key => new(() => new(key.Item1, key.Item2))).Value;

    private static readonly double Gamma = .59 * (1.48 + Sqrt(.2));
    private static readonly double K4 = Pow(501, -4);
    private static readonly double Fl = 100 * K4 + .1 * Pow(1 - K4, 2) * Cbrt(500);
    private static readonly double Aw = Cone(Fl);
    // Extract coefficients once. Keep the CTL multiply/add order, including the AP1 clamp.
    private readonly struct Matrix(double[,] m)
    {
        private readonly double _a = m[0,0], _b = m[0,1], _c = m[0,2];
        private readonly double _d = m[1,0], _e = m[1,1], _f = m[1,2];
        private readonly double _g = m[2,0], _h = m[2,1], _i = m[2,2];

        public Triple Apply(Triple v) =>
            (_a*v.X + _b*v.Y + _c*v.Z, _d*v.X + _e*v.Y + _f*v.Z, _g*v.X + _h*v.Y + _i*v.Z);
    }

    private static readonly Matrix Ap1FromAp0 = new(ToAp1), Ap0FromAp1 = new(ToAp0);
    private static readonly double[,] OpponentCoefficients =
    {
        { 2 / (3.05 * Aw), 1 / (3.05 * Aw), .05 / (3.05 * Aw) },
        { 15480, -15480 * 12d / 11, 15480d / 11 },
        { 1720, 1720, -3440 }
    };
    private static readonly Matrix Opponent = new(OpponentCoefficients);
    private static readonly Matrix InverseOpponent = new(ColorSpaces.Invert3(OpponentCoefficients));
    private static readonly double[,] Cam16 = new ColorSpaceDef("CAM16", (.8336,.1735), (2.3854,-1.4659),
        (.087,-.125), (.333,.333)).FromXyz();
    private static readonly Matrix Input = new(Adapt(Ap0));
    private static readonly double[,] ReachCoefficients = Adapt(ColorSpaces.AcesCg);
    private static readonly Matrix Reach = new(ReachCoefficients);
    private static readonly Matrix ReachInverse = new(ColorSpaces.Invert3(ReachCoefficients));
    private static readonly Matrix Carrier = new(ColorSpaces.Convert(ColorSpaces.Rec2020, ColorSpaces.Srgb));

    private readonly Matrix _limit, _inverse;
    private readonly double _peak, _maxJ, _midJ, _distance, _lower, _scale, _sat, _threshold, _compression;
    private readonly double _forwardLimit, _s, _m;
    private readonly double[] _reach = new double[361], _hues = new double[361], _upper = new double[361];
    private readonly Cusp[] _cusps = new Cusp[361];
    private readonly record struct Cusp(double J, double M);
    private readonly record struct Line(double Intercept, double Slope, double CuspIntercept);

    private Aces2Output(double peak, ColorSpaceDef space)
    {
        if (peak is not (>= 100 and <= 10000)) throw new ArgumentOutOfRangeException(nameof(peak));
        _peak = peak / 100;
        var limit = Adapt(space);
        _limit = new(limit);
        _inverse = new(ColorSpaces.Invert3(limit));
        double log = Log10(_peak), hit = 128 + 384 * log, grey = .10013 * (1 + .14 * Log2(_peak));
        static double InverseToe(double x) => .5 * (x + Sqrt(x * (x + .16)));
        double m1 = InverseToe(_peak), m = m1 / Pow(hit / (hit + m1), 1.15);
        double z = Pow(InverseToe(grey) / m, 1 / 1.15);
        _s = .18 * (1 - z) / z;
        _m = m1 / Pow(hit / (hit + _s), 1.15);
        _forwardLimit = 8 * hit;
        _maxJ = Lightness(_peak);
        _midJ = Lightness(grey);
        _distance = 1.35 * (1 + 1.75 * log);
        _lower = 1 / (1.14 + .07 * log);
        _scale = Pow(.03379 * peak, .30596) - .45135;
        _sat = Max(.2, 1.3 * (1 - .69 * log));
        _threshold = .5 / peak;
        _compression = 2.4 * (1 + 3.3 * log);
        BuildTables();
    }

    private static double[,] Adapt(ColorSpaceDef space)
    {
        var m = ColorSpaces.Mul(Cam16, space.ToXyz());
        for (int i = 0; i < 3; i++)
        {
            double scale = Fl / (m[i,0] + m[i,1] + m[i,2]);
            for (int j = 0; j < 3; j++) m[i,j] *= scale;
        }
        return m;
    }

    private static double Cone(double x)
    {
        double a = Pow(Abs(x), .42);
        return CopySign(a / (27.13 + a), x);
    }

    private static double Uncone(double x)
    {
        double a = Min(.99, Abs(x));
        return CopySign(Pow(27.13 * a / (1 - a), 1 / .42), x);
    }

    private static double Lightness(double y) => 100 * Pow(Cone(y * Fl) / Aw, Gamma);
    private static double Lerp(double a, double b, double t) => a + t * (b - a);

    private static (double J, double M, double H) ToJMh(in Matrix matrix, Triple rgb)
    {
        var (r,g,b) = matrix.Apply(rgb);
        var (a,x,y) = Opponent.Apply((Cone(r), Cone(g), Cone(b)));
        if (a <= 0) return default;
        double h = Atan2(y,x) * (180 / PI);
        return (100 * Pow(a, Gamma), Sqrt(x*x + y*y), h < 0 ? (h + 360) % 360 : h);
    }

    private static Triple ToRgb(in Matrix matrix, double j, double m, (double Sin, double Cos) hue)
    {
        var (r,g,b) = InverseOpponent.Apply((Pow(j / 100, 1 / Gamma), m*hue.Cos, m*hue.Sin));
        return matrix.Apply((Uncone(r), Uncone(g), Uncone(b)));
    }

    private static double Toe(double x, double limit, double k1, double k2)
    {
        if (x > limit) return x;
        k2 = Max(k2, .001);
        k1 = Sqrt(k1*k1 + k2*k2);
        double kx = x * (limit + k1) / (limit + k2), b = kx - k1;
        return .5 * (b + Sqrt(b*b + 4*k2*kx));
    }

    private double Chroma(double j, double m, (double Sin, double Cos) hue, double mapped, double reach)
    {
        var (b,a) = hue;
        double norm = _scale * (11.34072*a + 16.46899*(a*a-b*b) + 7.8838*(4*a*a*a-3*a)
            + 14.66441*b - 6.37224*2*a*b + 9.19364*(3*b-4*b*b*b) + 77.12896);
        double n = mapped / _maxJ, s = Max(0, 1-n), limit = Pow(n, 1/Gamma) * reach / norm;
        double v = m * Pow(mapped / j, 1/Gamma) / norm;
        v = limit - Toe(limit - v, limit - .001, s * _sat, Sqrt(n*n + _threshold));
        return norm * Toe(v, limit, n * _compression, s);
    }

    private Line CompressionLine(double j, double m, Cusp cusp)
    {
        double focus = Lerp(cusp.J, _midJ, Min(1, 1.3 - cusp.J / _maxJ));
        double threshold = Lerp(cusp.J, _maxJ, .3), gain = _maxJ * _distance;
        if (j > threshold) gain *= 1 + Pow(Log10((_maxJ - threshold) / Max(.0001, _maxJ - j)), 2);
        double Intersect(double lightness, double chroma)
        {
            double scaled = chroma / gain, a = scaled / focus;
            bool lower = lightness < focus;
            double b = lower ? 1 - scaled : -(1 + scaled + _maxJ * a);
            double c = lower ? -lightness : _maxJ * scaled + lightness;
            double root = Sqrt(Max(0, b*b - 4*a*c));
            return -2*c / (lower ? b + root : b - root);
        }
        double x = Intersect(j, m);
        double slope = (x < focus ? x : _maxJ - x) * (x - focus) / (focus * gain);
        return new(x, slope, Intersect(cusp.J, cusp.M));
    }

    private static double Intersection(double x, double slope, double gamma, double j, double m, double reference) =>
        reference * Pow(x / reference, gamma) * m / (j - slope*m);

    private double Boundary(Cusp cusp, Line line, double upper)
    {
        var (x,slope,c) = line;
        double a = Intersection(x, slope, _lower, cusp.J, cusp.M, c);
        double b = Intersection(_maxJ - x, -slope, upper, _maxJ - cusp.J, cusp.M, _maxJ - c);
        double width = .12 * cusp.M, h = Max(0, 1 - Abs(a-b) / width);
        return Min(a,b) - h*h*h * width / 6;
    }

    private Cusp Compress(double j, double m, double h, double reach)
    {
        if (m <= 0 || j >= _maxJ) return new(j, 0);
        // Knots are near integer degrees but displaced to hit gamut corners.
        // Exact ties use the preceding segment for CTL's upper-gamma offset.
        int i = (int)h;
        while (i > 0 && h <= _hues[i]) i--;
        while (h > _hues[i+1]) i++;
        double offset = h - _hues[i], t = offset / (_hues[i+1] - _hues[i]);
        var lo = _cusps[i];
        var hi = _cusps[i+1];
        Cusp cusp = new(Lerp(lo.J, hi.J, t), Lerp(lo.M, hi.M, t));
        var line = CompressionLine(j, m, cusp);
        // CTL interpolation_weight uses the hue difference directly for upper gamma.
        double bound = Boundary(cusp, line, Lerp(_upper[i], _upper[i+1], offset));
        if (bound <= 0) return new(j, 0);
        double outer = Intersection(line.Intercept, line.Slope, 1/Gamma, _maxJ, reach, _maxJ);
        double proportion = Max(.75, bound / outer), start = proportion * bound;
        if (m <= start || proportion >= 1) return new(j,m);
        double scale = (outer - start) / ((outer - start) / (bound - start) - 1);
        double d = (m - start) / scale;
        m = start + scale * d / (1 + d);
        return new(line.Intercept + line.Slope * m, m);
    }

    private static double Search(Func<double,bool> outside, double step, double max, double tolerance)
    {
        double low = 0, high = step;
        while (high < max && !outside(high)) { low = high; high += step; }
        while (high - low > tolerance)
        {
            double mid = (low + high) / 2;
            if (outside(mid)) high = mid;
            else low = mid;
        }
        return high;
    }

    private double FitUpper(Cusp cusp, double h)
    {
        var hue = SinCos(h * PI / 180);
        var lines = new[] { .01, .1, .5, .8, .99 }.Select(t =>
            CompressionLine(Lerp(cusp.J, _maxJ, t), cusp.M, cusp)).ToArray();
        return 1 / Search(gamma =>
        {
            foreach (var line in lines)
            {
                double m = Boundary(cusp, line, 1/gamma);
                var (r,g,b) = ToRgb(_inverse, line.Intercept + line.Slope*m, m, hue);
                if (Max(r,Max(g,b)) <= _peak) return false;
            }
            return true;
        }, .4, 5, 1e-5);
    }

    private void BuildTables()
    {
        Triple[] cube = [(1,0,0),(1,1,0),(0,1,0),(0,1,1),(0,0,1),(1,0,1)];
        static Triple Scale(Triple v, double k) => (v.X*k, v.Y*k, v.Z*k);
        var corners = cube.Select(v => Scale(v, _peak)).OrderBy(v => ToJMh(_limit,v).H).ToArray();
        var angles = corners.Select(v => ToJMh(_limit,v).H).ToArray();
        var knots = angles.Concat(cube.Select(v =>
        {
            double k = Search(x => ToJMh(Reach, Scale(v,x)).J >= _maxJ, _forwardLimit, _forwardLimit, .001);
            return ToJMh(Reach, Scale(v,k)).H;
        })).Distinct().Order().ToArray();

        // Make both sets of primary and secondary corners exact table samples.
        var indices = new int[knots.Length];
        for (int i = 0; i < knots.Length; i++)
        {
            int index = Clamp((int)Round(knots[i]), i == 0 ? 1 : indices[i-1], 359);
            if (i > 0 && indices[i-1] == index)
            {
                if (i > 1 && indices[i-2] != index - 1) indices[i-1]--;
                else index++;
            }
            indices[i] = Min(index, 359);
        }
        int first = 0;
        double start = 0;
        for (int i = 0; i <= knots.Length; i++)
        {
            int end = i == knots.Length ? 360 : indices[i];
            double stop = i == knots.Length ? 360 : knots[i];
            for (int n = first; n < end; n++) _hues[n] = Lerp(start, stop, (n-first)/(double)(end-first));
            first = end;
            start = stop;
        }
        for (int i = 0; i < 360; i++)
        {
            var direction = SinCos(i * PI / 180);
            _reach[i] = Search(m =>
            {
                var (r,g,b) = ToRgb(ReachInverse, _maxJ, m, direction);
                return Min(r, Min(g,b)) < 0;
            }, 50, 1300, .01);
            double h = _hues[i];
            int next = angles.Count(a => a <= h);
            var a = corners[(next+5)%6];
            var b = corners[next%6];
            var lower = next == 0 ? angles[5]-360 : angles[next-1];
            var upper = next == 6 ? angles[0]+360 : angles[next];
            (double J, double M, double H) Sample(double t) => ToJMh(_limit,
                (Lerp(a.X,b.X,t), Lerp(a.Y,b.Y,t), Lerp(a.Z,b.Z,t)));
            double l = 0, u = 1;
            while (u-l > 1e-7)
            {
                double mid = (l+u)/2, hue = Sample(mid).H;
                if (hue < lower || (hue < upper && hue > h)) u = mid;
                else l = mid;
            }
            var point = Sample(h == lower ? 0 : (l+u)/2);
            _cusps[i] = new(point.J, point.M * (1 + .27 * .12));
            _upper[i] = FitUpper(_cusps[i], h);
        }
        _reach[360] = _reach[0];
        _hues[360] = 360;
        _cusps[360] = _cusps[0];
        _upper[360] = _upper[0];
    }

    /// <summary>ACES2065-1 to limiting RGB in 100-nit units, before the display transfer.</summary>
    public Triple Transform(Triple ap0)
    {
        var (r,g,b) = Ap1FromAp0.Apply(ap0);
        var clamped = Ap0FromAp1.Apply((Clamp(r,0,_forwardLimit), Clamp(g,0,_forwardLimit), Clamp(b,0,_forwardLimit)));
        var (j,m,h) = ToJMh(Input, clamped);
        if (!(j > 0)) return default;
        double y = Uncone(Aw * Pow(j/100, 1/Gamma)) / Fl;
        double f = _m * Pow(y / (y + _s), 1.15);
        double mapped = Lightness(f*f / (f + .04));
        int i = (int)h;
        double reach = Lerp(_reach[i], _reach[i+1], h-i);
        var hue = SinCos(h * PI / 180);
        var result = Compress(mapped, Chroma(j,m,hue,mapped,reach), h, reach);
        (r,g,b) = ToRgb(_inverse, result.J, result.M, hue);
        return (Clamp(r,0,_peak), Clamp(g,0,_peak), Clamp(b,0,_peak));
    }

    public static readonly double ModernDisplaySceneGain = SolveModernDisplaySceneGain();

    private static double SolveModernDisplaySceneGain()
    {
        var odt = For(100, ColorSpaces.Rec709);
        double low = 1, high = 4;
        for (int i = 0; i < 64; i++)
        {
            double gain = (low + high) / 2;
            double grey = .18 * gain;
            if (odt.Transform((grey, grey, grey)).X < .183) low = gain;
            else high = gain;
        }
        return (low + high) / 2;
    }

    public static double RelativeHdrPeakNits(OutputTarget target) =>
        Clamp(100d * target.HighlightHeadroom, 100d, 10000d);

    internal static void Render(float[] codes, OutputTarget target,
        Aces2ReferenceMode referenceMode = Aces2ReferenceMode.ModernDisplay)
    {
        bool hdr = target.IsExtended;
        bool cinema = referenceMode == Aces2ReferenceMode.CinemaReference;
        double peak = !hdr ? 100d : cinema ? target.PeakNits : RelativeHdrPeakNits(target);
        var odt = For(peak, hdr ? ColorSpaces.Rec2020 : target.Space);
        RenderLinear(codes, odt, hdr, cinema ? 1d : ModernDisplaySceneGain, hdr && cinema ? 100d / OutputTarget.ReferenceWhiteNits : 1d);
        if (!hdr) OutputRender.Encode(codes, target.Space);
    }

    // Keep the limiting primaries and the ACES 100-nit linear scale until PQ encoding.
    internal static void RenderRec2020Linear(float[] codes, double peakNits, double sceneScale = 1d) =>
        RenderLinear(codes, For(peakNits, ColorSpaces.Rec2020), false, sceneScale, 1d);

    private static void RenderLinear(float[] codes, Aces2Output odt, bool toCarrier, double sceneScale, double carrierScale)
    {
        ParallelSweep.OverPixels(codes.Length/3, (from,to) =>
        {
            for (int p = from; p < to; p += 3)
            {
                var scene = FromCineon(1023d*codes[p],1023d*codes[p+1],1023d*codes[p+2]);
                if (sceneScale != 1d)
                    scene = (scene.R * sceneScale, scene.G * sceneScale, scene.B * sceneScale);
                var linear = odt.Transform(scene);
                if (toCarrier) linear = Carrier.Apply((linear.X * carrierScale, linear.Y * carrierScale, linear.Z * carrierScale));
                codes[p] = (float)linear.X;
                codes[p+1] = (float)linear.Y;
                codes[p+2] = (float)linear.Z;
            }
        });
    }
}
