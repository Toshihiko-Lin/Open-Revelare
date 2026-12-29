namespace OpenRevelare.Core;

/// <summary>Fits effective input primaries. Chart endpoint affines exist only during fitting.</summary>
public static class FilmSystemSolver
{
    private static readonly double[] Ap1 = [.713, .293, .165, .830, .128, .044];
    private static readonly double[] Srgb = [.64, .33, .30, .60, .15, .06];
    private static readonly double[] D60 = [.32168, .33767];
    private static readonly double[] Min = [.40, .10, .01, .35, .01, .001, .5, -.5, -.5, .5];
    private static readonly double[] Max = [.95, .55, .50, .99, .35, .30, 1.8, .5, .5, 1.8];
    private static readonly int[] All = Enumerable.Range(0, 24).ToArray();
    public static ReadOnlySpan<int> HoldoutIndices => [1, 5, 7, 10, 14, 20];
    private static readonly int[] Training = All.Except(HoldoutIndices.ToArray()).ToArray();
    private static readonly double[][] Target = ColorChecker24.Patches.Select(p => p.AcesCg).ToArray();
    private static readonly double[][] LogTarget = Target.Select(rgb => rgb.Select(Math.Log10).ToArray()).ToArray();
    private static readonly (double L, double A, double B)[] Lab = Target.Select(rgb =>
        ColorChecker24.AcesCgToLab(rgb[0], rgb[1], rgb[2])).ToArray();
    private const double Invalid = 1e20;

    private static double[,] Primaries(double[] x) => new double[,] { { x[0], x[1] }, { x[2], x[3] }, { x[4], x[5] } };

    internal static bool TryTransform(double[,] p, out double[,]? m, out double condition)
    {
        m = InputTransform.ToWorking(p, D60);
        condition = 1;
        if (m is null)
        {
            // ToWorking uses null for both a no-op and a singular declaration.
            for (int i = 0; i < 6; i++)
                if (!(Math.Abs(p[i / 2, i % 2] - Ap1[i]) < 1e-9)) return false;
            return true;
        }
        static double Norm(double[,] matrix)
        {
            double norm = 0;
            for (int j = 0; j < 3; j++)
                norm = Math.Max(norm, Math.Abs(matrix[0, j]) + Math.Abs(matrix[1, j]) + Math.Abs(matrix[2, j]));
            return norm;
        }
        if (!(Math.Abs(ColorSpaceDef.Det3(m)) >= 1e-12)) return false;
        condition = Norm(m) * Norm(ColorSpaces.Invert3(m));
        return condition <= 15;
    }

    private static double[,]? Density(double[] x)
    {
        if (x.Length == 6) return null;
        var yb = DecoupleCalibration.ChromaYb;
        var rg = DecoupleCalibration.ChromaRg;
        var m = new double[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                m[i, j] = yb[i] * (x[6] * yb[j] + x[7] * rg[j]) + rg[i] * (x[8] * yb[j] + x[9] * rg[j]);
        return m;
    }

    public static FilmSystemProfile Solve(double[][] trainPatches, SystemCalibrationDegree degree,
        double[][]? independentValidationPatches = null) => Solve(trainPatches, degree, independentValidationPatches, null, null);

    // Path A is fixed throughout the search. Its compensation remains the fallback when Layer 2 has no matrix.
    public static FilmSystemProfile Solve(double[][] trainPatches, SystemCalibrationDegree degree,
        double[][]? independentValidationPatches, double[,]? decouple, double[,]? compensation)
    {
        static void Check(double[][] data)
        {
            if (data is not { Length: 24 } || data.Any(row => row is not { Length: 3 } ||
                row.Any(v => v <= 0 || !float.IsFinite((float)v))))
                throw new ArgumentException(CoreText.T("需要 24 个有限且为正的线性 RGB 色块。"));
        }
        Check(trainPatches);
        if (!Enum.IsDefined(degree)) throw new ArgumentOutOfRangeException(nameof(degree));
        if (independentValidationPatches != null) Check(independentValidationPatches);
        bool independent = independentValidationPatches != null;
        int[] train = independent ? All : Training;
        int[] validation = independent ? All : HoldoutIndices.ToArray();
        var fit = new Fit(trainPatches, train, decouple, compensation);
        var test = independentValidationPatches ?? trainPatches;
        fit.Predict(Ap1, test);
        double baseline = validation.Average(i => fit.Errors[i]);
        var solution = fit.Optimize(degree);
        fit.Predict(solution, trainPatches);
        double trainingError = train.Average(i => fit.Errors[i]);
        fit.Predict(solution, test);
        var report = new SystemCalibrationValidation(
            independent ? SystemValidationMode.IndependentSecondChart : SystemValidationMode.InternalStratifiedHoldout,
            baseline, trainingError, validation.Average(i => fit.Errors[i]), validation.Max(i => fit.Errors[i]),
            fit.Errors[ColorChecker24.NeutralStart..].Average(), fit.Condition, fit.Blends / 24.0,
            fit.Errors, All.Select(i => fit.Pixels[(3 * i)..(3 * i + 3)]).ToArray());
        // Do not replace the held-out predictions or validation metrics with the deployment fit.
        if (!independent)
        {
            var deployment = new Fit(trainPatches, All, decouple, compensation);
            solution = deployment.Optimize(degree);
            deployment.Predict(solution, trainPatches);
        }
        var profile = new FilmSystemProfile
        {
            Name = "ColorChecker 24", Degree = degree, InputPrimaries = Primaries(solution),
            DensityChromaMatrix = Density(solution), Validation = report,
        };
        profile.Validate();
        return profile;
    }

    private sealed class Fit(double[][] input, int[] train, double[,]? decouple, double[,]? compensation)
    {
        private readonly int[] _neutrals = train.Where(i => i >= ColorChecker24.NeutralStart).ToArray();
        private readonly double[] _scale = new double[3], _offset = new double[3];
        public readonly double[] Pixels = new double[72], Errors = new double[24];
        public int Blends;
        public double Condition;

        private static bool Transform(double[,] m, ref double r, ref double g, ref double b)
        {
            double x = m[0, 0] * r + m[0, 1] * g + m[0, 2] * b;
            double y = m[1, 0] * r + m[1, 1] * g + m[1, 2] * b;
            double z = m[2, 0] * r + m[2, 1] * g + m[2, 2] * b;
            bool blend = Decouple.BlendLinear(r, g, b, ref x, ref y, ref z);
            r = (float)x; g = (float)y; b = (float)z;
            return blend;
        }

        private void Densities(double[][] source, int[] indices, double[,]? transform)
        {
            Blends = 0;
            foreach (int i in indices)
            {
                double r = (float)source[i][0], g = (float)source[i][1], b = (float)source[i][2];
                if (transform != null && Transform(transform, ref r, ref g, ref b)) Blends++;
                if (decouple != null) Transform(decouple, ref r, ref g, ref b);
                _strip.Data[3 * i] = (float)r;
                _strip.Data[3 * i + 1] = (float)g;
                _strip.Data[3 * i + 2] = (float)b;
                Pixels[3 * i] = -Math.Log10(Math.Max(r, 1e-6));
                Pixels[3 * i + 1] = -Math.Log10(Math.Max(g, 1e-6));
                Pixels[3 * i + 2] = -Math.Log10(Math.Max(b, 1e-6));
            }
        }

        private bool Anchor()
        {
            for (int c = 0; c < 3; c++)
            {
                double sx = 0, sy = 0, xx = 0, xy = 0;
                foreach (int i in _neutrals)
                {
                    double x = Pixels[i * 3 + c], y = LogTarget[i][c];
                    sx += x; sy += y; xx += x * x; xy += x * y;
                }
                int n = _neutrals.Length;
                double variance = n * xx - sx * sx;
                if (variance <= 1e-12 || n * xy <= sx * sy) return false;
                _scale[c] = Math.Clamp((n * xy - sx * sy) / variance, .1, 10);
                _offset[c] = (sy - _scale[c] * sx) / n;
            }
            return true;
        }

        // The affine absorbs the arbitrary chart base. Choosing .01 puts the production
        // four-density-unit ceiling at 1e-6 absolute transmission, exactly the OLS floor.
        private readonly FrameParams _chart = new() { TBase = [.01, .01, .01] };
        private readonly ImageBuffer _strip = new(24, 1);

        private void Invert(int[] indices, double[,]? m)
        {
            const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
            for (int c = 0; c < 3; c++)
            {
                double white = -_offset[c] / _scale[c] + Math.Log10(_chart.TBase[c]);
                _chart.DMaxPerChannel[c] = white;
                _chart.DMinPerChannel[c] = white - FrameParams.OutputRangeFor(version) / _scale[c];
            }
            _chart.SystemDensityMatrix = m;
            Inversion.InvertInPlace(_strip, _chart, null, Pipeline.ResolveChromaMatrix(_chart), version);
            foreach (int i in indices)
                for (int c = 0; c < 3; c++) Pixels[3 * i + c] = _strip.Data[3 * i + c];
        }

        // Reporting freezes even the neutral affine and scalar exposure on the training chart.
        private double Evaluate(double[] x, double[][]? report = null)
        {
            double ap = 0, sr = 0, reg = 0;
            for (int j = 0; j < x.Length; j++)
            {
                if (x[j] < Min[j] || x[j] > Max[j]) return Invalid;
                if (j < 6)
                {
                    ap += (x[j] - Ap1[j]) * (x[j] - Ap1[j]);
                    sr += (x[j] - Srgb[j]) * (x[j] - Srgb[j]);
                }
                else
                {
                    double d = x[j] - (j is 6 or 9 ? 1 : 0);
                    reg += d * d;
                }
            }
            if (x.Length == 10)
            {
                double norm = Math.Max(x[6] + Math.Abs(x[8]), x[9] + Math.Abs(x[7]));
                double inverse = Math.Max(x[9] + Math.Abs(x[8]), x[6] + Math.Abs(x[7]));
                double det = x[6] * x[9] - x[7] * x[8];
                if (det <= 0 || norm * inverse > 6 * det) return Invalid;
            }
            if (!TryTransform(Primaries(x), out var m, out Condition)) return Invalid;
            Densities(input, train, m);
            if (!Anchor()) return Invalid;
            var chroma = Density(x) ?? compensation;
            Invert(train, chroma);
            double targetY = 0, predictedY = 0;
            foreach (int i in _neutrals)
            {
                var t = Target[i];
                targetY += ColorChecker24.Luminance(t[0], t[1], t[2]);
                predictedY += ColorChecker24.Luminance(Pixels[3 * i], Pixels[3 * i + 1], Pixels[3 * i + 2]);
            }
            double exposure = targetY / predictedY;
            if (report != null)
            {
                Densities(report, All, m);
                Invert(All, chroma);
            }
            double loss = 0, weights = 0;
            foreach (int i in report == null ? train : All)
            {
                int k = 3 * i;
                var lab = ColorChecker24.AcesCgToLab(Pixels[k] *= exposure, Pixels[k + 1] *= exposure, Pixels[k + 2] *= exposure);
                double e = Errors[i] = ColorChecker24.DeltaE00(lab, Lab[i]);
                double w = i >= ColorChecker24.NeutralStart ? 1.5 : 1;
                loss += w * e * e;
                weights += w;
            }
            return double.IsFinite(loss) ? loss / weights + .05 * (Math.Min(ap, sr) + reg)
                + 4.0 * Blends / train.Length + .1 * Math.Pow(Math.Max(0, Condition - 10), 2) : Invalid;
        }

        public void Predict(double[] solution, double[][] chart)
        {
            if (Evaluate(solution, chart) >= Invalid)
                throw new InvalidOperationException(CoreText.T("负片灰阶无效。请检查色卡方向、曝光截断和 D1–D6 定位。"));
        }

        public double[] Optimize(SystemCalibrationDegree degree)
        {
            var first = Simplex(Ap1, 225);
            var second = Simplex(Srgb, 225);
            var best = Evaluate(first) <= Evaluate(second) ? first : second;
            if (degree == SystemCalibrationDegree.PrimariesAndDensityChroma)
                best = Simplex([.. best, 1, 0, 0, 1], 550);
            double score = Evaluate(best);
            for (double step = .002; step >= .000015; step *= .5)
                for (int j = 0; j < best.Length; j++)
                {
                    double original = best[j], delta = j < 6 ? step : step * 4;
                    best[j] = original + delta;
                    double plus = Evaluate(best);
                    best[j] = original - delta;
                    double minus = Evaluate(best);
                    best[j] = Math.Min(plus, minus) >= score ? original : original + (plus < minus ? delta : -delta);
                    score = Math.Min(score, Math.Min(plus, minus));
                }
            return best;
        }

        private double[] Simplex(double[] start, int iterations)
        {
            int n = start.Length;
            var points = new double[n + 1][];
            var scores = new double[n + 1];
            for (int i = 0; i <= n; i++)
            {
                points[i] = (double[])start.Clone();
                if (i < n) points[i][i] += i < 6 ? .025 : .09;
                scores[i] = Evaluate(points[i]);
            }
            var center = new double[n];
            double[] Trial(double factor)
            {
                var trial = new double[n];
                for (int j = 0; j < n; j++) trial[j] = center[j] + factor * (center[j] - points[n][j]);
                return trial;
            }
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                Array.Sort(scores, points);
                if (scores[n] - scores[0] < 1e-8) break;
                Array.Clear(center);
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++) center[j] += points[i][j] / n;
                var reflected = Trial(1);
                double r = Evaluate(reflected);
                if (r < scores[0])
                {
                    var expanded = Trial(2);
                    double e = Evaluate(expanded);
                    if (e < r) { reflected = expanded; r = e; }
                }
                else if (r >= scores[n - 1])
                {
                    var contracted = Trial(r < scores[n] ? .5 : -.5);
                    double c = Evaluate(contracted);
                    if (c >= Math.Min(r, scores[n]))
                    {
                        for (int i = 1; i <= n; i++)
                        {
                            for (int j = 0; j < n; j++) points[i][j] = (points[i][j] + points[0][j]) / 2;
                            scores[i] = Evaluate(points[i]);
                        }
                        continue;
                    }
                    reflected = contracted; r = c;
                }
                points[n] = reflected; scores[n] = r;
            }
            return points[Array.IndexOf(scores, scores.Min())];
        }
    }
}
