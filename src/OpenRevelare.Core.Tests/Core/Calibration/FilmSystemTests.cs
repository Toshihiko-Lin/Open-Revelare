using System.Diagnostics;
using System.Text.Json;
using OpenRevelare.Core;
using Xunit;
using Xunit.Abstractions;

namespace OpenRevelare.Tests;

public sealed class ColorChecker24Tests
{
    // Sharma, Wu & Dalal (2005), supplementary test data, including the hue discontinuity.
    [Theory]
    [InlineData(50, 2.6772, -79.7751, 50, 0, -82.7485, 2.0425)]
    [InlineData(50, 0, 0, 50, -1, 2, 2.3669)]
    [InlineData(50, 2.49, -.001, 50, -2.49, .001, 7.1792)]
    [InlineData(50, 2.49, -.001, 50, -2.49, .0011, 7.2195)]
    [InlineData(50, -.001, 2.49, 50, .0009, -2.49, 4.8045)]
    [InlineData(60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644)]
    [InlineData(2.0776, .0795, -1.135, .9033, -.0636, -.5514, .9082)]
    public void Sharma(double l, double a, double b, double l2, double a2, double b2, double expected)
    {
        Assert.InRange(Math.Abs(ColorChecker24.DeltaE00((l, a, b), (l2, a2, b2)) - expected), 0, .000099);
        Assert.InRange(Math.Abs(ColorChecker24.DeltaE00((l2, a2, b2), (l, a, b)) - expected), 0, .000099);
    }

    [Fact]
    public void Tilted_chart_recovers_patch_colors_despite_dust()
    {
        double[,] h = { { .14, .01, .06 }, { .01, .21, .06 }, { .035, -.015, 1 } };
        var inv = ColorSpaces.Invert3(h);
        (double, double) Project(double x, double y)
        {
            var p = ColorSpaces.Apply(h, [x, y, 1]);
            return (p[0] / p[2], p[1] / p[2]);
        }
        var img = new ImageBuffer(601, 401);
        var colors = ColorChecker24.Patches.Select(p => p.AcesCg).ToArray();
        for (int y = 0; y < 401; y++)
            for (int x = 0; x < 601; x++)
            {
                var uv = ColorSpaces.Apply(inv, [x / 600.0, y / 400.0, 1]);
                double u = uv[0] / uv[2], v = uv[1] / uv[2];
                if (u is < 0 or >= 6 || v is < 0 or >= 4) continue;
                for (int k = 0; k < 3; k++)
                    img.Data[(y * 601 + x) * 3 + k] = Math.Abs(u % 1 - .5) < .025 && Math.Abs(v % 1 - .5) < .025
                        ? 100 : (float)colors[(int)v * 6 + (int)u][k];
            }
        var patches = ColorChecker24.ExtractPatches(img, [Project(0, 0), Project(6, 0), Project(6, 4), Project(0, 4)]);
        for (int i = 0; i < 24; i++)
            for (int j = 0; j < 3; j++) Assert.Equal(colors[i][j], patches[i][j], 6);
        Assert.Throws<ArgumentException>(() => ColorChecker24.ExtractPatches(img, [(0, 0), (1, 1), (1, 0), (0, 1)]));
        Assert.Throws<InvalidOperationException>(() => ColorChecker24.ExtractPatches(new ImageBuffer(5, 5),
            [(0, 0), (1, 0), (1, 1), (0, 1)]));
    }
}

public sealed class FilmSystemSolverTests(ITestOutputHelper output)
{
    internal static double[][] Negative(bool chroma, double noise = 0)
    {
        double[,] p = { { .90, .14 }, { .03, .94 }, { .035, .013 } };
        var inverse = ColorSpaces.Invert3(InputTransform.ToWorking(p, null)!);
        double[] yb = [1 / Math.Sqrt(6), 1 / Math.Sqrt(6), -2 / Math.Sqrt(6)];
        double[] rg = [1 / Math.Sqrt(2), -1 / Math.Sqrt(2), 0];
        var matrix = new double[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                matrix[i, j] = 1.0 / 3 + yb[i] * (1.18 * yb[j] - .16 * rg[j]) + rg[i] * (.12 * yb[j] + 1.22 * rg[j]);
        var inverseDensity = ColorSpaces.Invert3(matrix);
        var random = new Random(37);
        return ColorChecker24.Patches.Select(patch =>
        {
            var a = patch.AcesCg.Select(Math.Log10).ToArray();
            if (chroma) a = ColorSpaces.Apply(inverseDensity, a);
            double[] negative = [.09 * Math.Pow(10, -a[0] / 1.65), .07 * Math.Pow(10, -a[1] / 1.54),
                .05 * Math.Pow(10, -a[2] / 1.45)];
            return ColorSpaces.Apply(inverse, negative).Select(v => v * (1 + noise * (random.NextDouble() - .5))).ToArray();
        }).ToArray();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Recovers_skew_and_preserves_neutrals(bool chroma, bool independent)
    {
        var train = Negative(chroma);
        var test = independent ? Negative(chroma, .001) : null;
        var watch = Stopwatch.StartNew();
        var profile = FilmSystemSolver.Solve(train, chroma ? SystemCalibrationDegree.PrimariesAndDensityChroma
            : SystemCalibrationDegree.PrimariesOnly, test);
        var v = profile.Validation;
        output.WriteLine($"{watch.Elapsed.TotalMilliseconds:F1} ms, baseline {v.BaselineMeanDeltaE00:F3}, train {v.TrainMeanDeltaE00:F3}, validation {v.ValidationMeanDeltaE00:F3}, max {v.ValidationMaxDeltaE00:F3}, gray {v.NeutralRampMeanDeltaE00:F3}, condition {v.MatrixConditionNumber:F2}");
        Assert.Equal(independent ? SystemValidationMode.IndependentSecondChart : SystemValidationMode.InternalStratifiedHoldout, v.Mode);
        Assert.True(v.BaselineMeanDeltaE00 > 6);
        Assert.True(v.ValidationMeanDeltaE00 < 1.5);
        Assert.InRange(v.MatrixConditionNumber, 1, 15);
        Assert.Equal(chroma, profile.DensityChromaMatrix != null);
        if (profile.DensityChromaMatrix is { } m)
        {
            Assert.All(ColorSpaces.Apply(m, [1, 1, 1]), value => Assert.Equal(0, value, 10));
            Assert.Equal(0, ColorSpaces.Apply(m, [1, -3, 2]).Sum(), 10);
        }
        foreach (int i in ColorChecker24.NeutralIndices)
        {
            double gray = ColorChecker24.Patches[i].G;
            var lab = ColorChecker24.AcesCgToLab(gray, gray, gray);
            Assert.Equal(0, lab.A); Assert.Equal(0, lab.B);
            Assert.InRange(v.PatchDeltaE00[i], 0, 3);
        }
    }

    [Fact]
    public void Positive_film_ignores_density_and_negative_gray_ramp_remains_neutral()
    {
        var profile = FilmSystemSolver.Solve(Negative(true), SystemCalibrationDegree.PrimariesAndDensityChroma);
        var p = new FrameParams { SystemDensityMatrix = profile.DensityChromaMatrix,
            InputPrimaries = profile.InputPrimaries, InputWhitePoint = profile.InputWhitePoint, OutputIntent = OutputIntent.None };
        var gray = new ImageBuffer(6, 1, ColorChecker24.Patches.Skip(18)
            .SelectMany(x => Enumerable.Repeat((float)x.G, 3)).ToArray());
        var negative = Pipeline.ProcessFrame(gray, p);
        for (int i = 0; i < 18; i += 3)
        {
            var lab = ColorChecker24.AcesCgToLab(negative.Data[i], negative.Data[i + 1], negative.Data[i + 2]);
            Assert.Equal(0, lab.A, 8);
            Assert.Equal(0, lab.B, 8);
        }
        var colors = new ImageBuffer(24, 1, Negative(true).SelectMany(x => x.Select(v => (float)v)).ToArray());
        p.IsPositiveFilm = true;
        var withMatrix = Pipeline.ProcessFrame(colors, p);
        p.SystemDensityMatrix = null;
        Assert.Equal(withMatrix.Data, Pipeline.ProcessFrame(colors, p).Data);
    }

    [Fact]
    public void Held_out_gray_does_not_train_anchors_or_exposure()
    {
        var input = Negative(false);
        var a = FilmSystemSolver.Solve(input, SystemCalibrationDegree.PrimariesOnly);
        input[20][0] *= 1.2;
        var b = FilmSystemSolver.Solve(input, SystemCalibrationDegree.PrimariesOnly);
        Assert.Equal(a.Validation.TrainMeanDeltaE00, b.Validation.TrainMeanDeltaE00);
        Assert.Equal(a.Validation.PredictedAcesCg[1], b.Validation.PredictedAcesCg[1]);
        Assert.True(b.Validation.ValidationMeanDeltaE00 > a.Validation.ValidationMeanDeltaE00);
        Assert.NotEqual(a.InputPrimaries[0, 0], b.InputPrimaries[0, 0]);
    }
}

public sealed class FilmSystemProfileTests
{
    [Fact]
    public void Profile_store_and_project_round_trip_with_corrupt_manifest_isolation()
    {
        string dir = Directory.CreateDirectory(Path.Combine(TestDataIsolation.Root, Guid.NewGuid().ToString("N"))).FullName;
        var store = new FilmSystemProfileStore(dir);
        var p = FilmSystemSolver.Solve(FilmSystemSolverTests.Negative(true), SystemCalibrationDegree.PrimariesAndDensityChroma);
        store.Save(p);
        File.WriteAllText(Path.Combine(dir, "bad.json"), JsonSerializer.Serialize(p with { SchemaVersion = 99 }));
        var copy = Assert.Single(store.LoadAll());
        Assert.Single(store.LoadErrors);
        Assert.Equal(JsonSerializer.Serialize(p), JsonSerializer.Serialize(copy));
        Assert.Throws<InvalidDataException>(() => (p with { InputPrimaries = new double[3, 2] }).Validate());
        Assert.Throws<InvalidDataException>(() => (p with { DensityChromaMatrix = new double[3, 3] }).Validate());
        Assert.Throws<InvalidDataException>(() => (p with { InputWhitePoint = [double.NaN, .3] }).Validate());
        Assert.Throws<InvalidDataException>(() => (p with { Validation = p.Validation with { PatchDeltaE00 = [] } }).Validate());
        var data = new Project.Data { Meta = new() { FilmSystemProfile = p } };
        var fp = new FrameParams { InputPrimaries = p.InputPrimaries, InputWhitePoint = p.InputWhitePoint,
            SystemDensityMatrix = p.DensityChromaMatrix, DecoupleChromaMatrix = new double[3, 3] };
        Assert.Same(fp.SystemDensityMatrix, Pipeline.ResolveChromaMatrix(fp));
        Assert.NotSame(fp.SystemDensityMatrix, fp.Clone().SystemDensityMatrix);
        data.Frames.Add(new() { Params = fp, SourcePath = Path.Combine(dir, "scan.tif") });
        string file = Path.Combine(dir, "test.ncproj");
        Project.Save(file, data);
        var loaded = Project.Load(file);
        Assert.Equal(JsonSerializer.Serialize(p), JsonSerializer.Serialize(loaded.Meta.FilmSystemProfile));
        Assert.Equal(p.DensityChromaMatrix!.Cast<double>(), loaded.Frames[0].Params.SystemDensityMatrix!.Cast<double>());
        fp.SystemDensityMatrix = null;
        Assert.Same(fp.DecoupleChromaMatrix, Pipeline.ResolveChromaMatrix(fp));
        Assert.True(store.Delete(p.Id));
        Assert.Empty(store.LoadAll());
    }
}
