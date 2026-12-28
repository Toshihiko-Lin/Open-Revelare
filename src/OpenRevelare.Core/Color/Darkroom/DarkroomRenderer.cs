using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>Immutable response at a selected grade. The input is -log10(v) + u, before calibration.</summary>
internal readonly struct PaperResponse
{
    private readonly DarkroomPaperCurve _low, _high;
    private readonly double _mix, _flash, _matteLift;
    public double White { get; }
    public double Black { get; }
    public double MatteBlack => Black + _matteLift;

    public PaperResponse(DarkroomPaperStock stock, DarkroomModeSettings settings, int channel)
    {
        double grade = stock.IsMonochrome ? Math.Clamp(settings.PaperGrade, -1, 5) : 2;
        int low = (int)Math.Floor(grade);
        _mix = grade - low;
        _low = stock.Channel(channel, low);
        _high = stock.Channel(channel, (int)Math.Ceiling(grade));
        _flash = Math.Clamp(settings.PaperPreflash, 0, .1);
        White = _low.White + _mix * (_high.White - _low.White);
        Black = _low.Black + _mix * (_high.Black - _low.Black);
        _matteLift = Math.Clamp(settings.PaperSurfaceMatte, 0, 1) * Math.Max(0, .032 - Black);
    }

    internal ReflectanceTable BuildTable()
    {
        if (_mix == 0 && _flash == 0 && _matteLift == 0) return _low.Reflectance;

        // Each grade has its own zero point. Flash can move the white plateau
        // below both of them, or leave only an asymptote at -infinity. Trim
        // the tails by reflectance, so a long flat toe cannot dilute resolution.
        double min = -Math.Max(_low.ZeroPoint, _high.ZeroPoint);
        double max = DarkroomPaperCurve.L - Math.Min(_low.ZeroPoint, _high.ZeroPoint);
        if (_flash > 0) min -= 10;
        var response = this;
        double Edge(double value)
        {
            double left = min, right = max;
            for (int i = 0; i < 32; i++)
            {
                double mid = (left + right) * .5;
                if (response.Reflectance(mid) > value) left = mid;
                else right = mid;
            }
            return (left + right) * .5;
        }
        double white = Reflectance(double.NegativeInfinity);
        double black = Reflectance(double.PositiveInfinity);
        return new(Edge(white - 1e-8), Edge(black + 1e-8), h => response.Reflectance(h), refine: true);
    }

    public double Density(double h, bool exact = false, bool flash = true)
    {
        double alpha = flash ? _flash : 0;
        double d = _low.Density(h, alpha, exact);
        return _mix == 0 ? d : d + _mix * (_high.Density(h, alpha, exact) - d);
    }

    public double Reflectance(double h, bool exact = false)
    {
        double r = Math.Pow(10, -Density(h, exact));
        return _matteLift == 0 ? r : r + _matteLift * (White - r) / (White - Black);
    }
}

internal readonly struct ReflectanceTable
{
    private readonly float[] _samples;
    private readonly double _min, _scale;
    private readonly float[]?[]? _refinements;

    internal ReflectanceTable(double min, double max, Func<double, double> sample, bool refine = false)
    {
        _samples = new float[DarkroomPaperCurve.TableSize];
        _min = min;
        _scale = (_samples.Length - 1) / (max - min);
        for (int i = 0; i < _samples.Length; i++) _samples[i] = (float)sample(min + i / _scale);

        if (!refine) return; // Cached curves already align with every density knot.

        // Fractional grades and flash shift sharp density knots off the uniform
        // grid. Subdivide only intervals touching a large change in slope.
        for (int i = 1; i < _samples.Length - 1; i++)
        {
            float bend = _samples[i - 1] - 2 * _samples[i] + _samples[i + 1];
            if (MathF.Abs(bend) < 1.2e-5f) continue;
            for (int j = i - 1; j <= i; j++)
            {
                if (_refinements?[j] is not null) continue;
                double mid = sample(min + (j + .5) / _scale);
                if (Math.Abs(mid - .5 * (_samples[j] + _samples[j + 1])) < 3e-6) continue;
                _refinements ??= new float[_samples.Length - 1][];
                var fine = new float[33];
                for (int k = 0; k < fine.Length; k++) fine[k] = (float)sample(min + (j + k / 32d) / _scale);
                _refinements[j] = fine;
            }
        }
    }

    internal float[] Samples => _samples;
    internal double Min => _min;
    internal double Scale => _scale;
    internal bool IsUniform => _refinements is null;

    internal float At(double h)
    {
        double index = (h - _min) * _scale;
        if (index <= 0) return _samples[0];
        if (index >= _samples.Length - 1) return _samples[^1];
        int i = (int)index;
        if (_refinements?[i] is { } fine)
        {
            double position = (index - i) * 32;
            int j = (int)position;
            return fine[j] + (float)(position - j) * (fine[j + 1] - fine[j]);
        }
        return _samples[i] + (float)(index - i) * (_samples[i + 1] - _samples[i]);
    }
}

public static class DarkroomRenderer
{
    // Exposure solving uses the original double-precision calibration.
    internal static double NegativeExposure(double v) => -Math.Log10(v > 1e-4 ? v : 1e-4);

    private static float NegativeExposure(float v) => v > 1e-4f ? -FastColorMath.FastLog10(v) : 4f;

    internal static void Encode(float[] data, ColorSpaceDef space)
    {
        if (space != ColorSpaces.Srgb) OutputRender.Convert(data, ColorSpaces.Srgb, space, GamutMapping.Desaturate);
        OutputRender.Encode(data, space);
    }

    internal static (ReflectanceTable Red, ReflectanceTable Green, ReflectanceTable Blue) ColorTables(
        DarkroomPaperStock paper, DarkroomModeSettings settings) =>
        (new PaperResponse(paper, settings, 0).BuildTable(),
         new PaperResponse(paper, settings, 1).BuildTable(),
         new PaperResponse(paper, settings, 2).BuildTable());

    public static void RenderToOutput(float[] data, FrameParams cal, OutputTarget target,
        IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (target.IsExtended) throw new ArgumentException("Paper requires an SDR output.", nameof(target));
        var settings = cal.DarkroomSettings;
        var paper = DarkroomPaperCatalog.Resolve(settings.PaperStock, cal.Monochrome);
        var appearance = PaperAppearance.Create(paper, settings);
        double k = settings.PrePaperContrast;
        const double grey = DarkroomPaperCurve.Grey;
        double Expose(double h, double offset) => (k == 1 ? h : grey + k * (h - grey)) + offset;
        var u = settings.EnlargerLogExposure;
        var output = new OutputRender.PixelOutput(ColorSpaces.Srgb, target);
        if (paper.IsMonochrome)
        {
            var response = new PaperResponse(paper, settings, 1);
            var table = response.BuildTable();
            bool monochrome = cal.Monochrome;
            double exposure = DarkroomEnlargerMath.Mean(u);
            // Fractional grades mix densities. Their lightest print can be slightly
            // darker than the linearly interpolated base used for the matte mapping.
            double printWhite = response.Reflectance(double.NegativeInfinity);
            var offsets = PaperAppearance.Toning(settings.BwToning);
            ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
            {
                for (int p = from; p < to; p += 3)
                {
                    double h = NegativeExposure(data[p + 1]);
                    if (!monochrome) h = .2126 * NegativeExposure(data[p]) + .7152 * h
                        + .0722 * NegativeExposure(data[p + 2]);
                    var (r, g, b) = PaperAppearance.Tone(table.At(Expose(h, exposure)), printWhite, offsets);
                    var rgb = appearance.Apply(r, g, b);
                    output.Write(data, p, (float)rgb.R, (float)rgb.G, (float)rgb.B);
                }
            });
        }
        else
        {
            var (red, green, blue) = ColorTables(paper, settings);
            double ur = u[0], ug = u[1], ub = u[2];
            ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
            {
                for (int p = from; p < to; p += 3)
                {
                    var rgb = appearance.Apply(red.At(Expose(NegativeExposure(data[p]), ur)),
                        green.At(Expose(NegativeExposure(data[p + 1]), ug)),
                        blue.At(Expose(NegativeExposure(data[p + 2]), ub)));
                    output.Write(data, p, (float)rgb.R, (float)rgb.G, (float)rgb.B);
                }
            });
        }
    }
}
