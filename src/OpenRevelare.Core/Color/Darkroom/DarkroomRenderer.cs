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

public static class DarkroomRenderer
{
    internal static double NegativeExposure(double v) => -Math.Log10(v > 1e-4 ? v : 1e-4);

    internal static void Encode(float[] data, ColorSpaceDef space)
    {
        if (space != ColorSpaces.Srgb) OutputRender.Convert(data, ColorSpaces.Srgb, space, GamutMapping.Desaturate);
        OutputRender.Encode(data, space);
    }

    public static void RenderToOutput(float[] data, FrameParams cal, OutputTarget target,
        IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (target.IsExtended) throw new ArgumentException("Paper requires an SDR output.", nameof(target));
        var settings = cal.DarkroomSettings;
        var paper = DarkroomPaperCatalog.Resolve(settings.PaperStock, cal.Monochrome);
        var u = settings.EnlargerLogExposure;
        if (paper.IsMonochrome)
        {
            var response = new PaperResponse(paper, settings, 1);
            double exposure = DarkroomEnlargerMath.Mean(u);
            // Fractional grades mix densities. Their lightest print can be slightly
            // darker than the linearly interpolated base used for the matte mapping.
            double printWhite = response.Reflectance(double.NegativeInfinity);
            // Zero-luminance offsets in linear Rec.709, faded to zero at paper white.
            (double red, double blue) = settings.BwToning switch
            {
                "warm" => (.08, -.12),
                "selenium" => (.035, .075),
                _ => (0d, 0d)
            };
            double green = -(.2126 * red + .0722 * blue) / .7152;
            ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
            {
                for (int p = from; p < to; p += 3)
                {
                    double h = NegativeExposure(data[p + 1]);
                    if (!cal.Monochrome) h = .2126 * NegativeExposure(data[p]) + .7152 * h
                        + .0722 * NegativeExposure(data[p + 2]);
                    double r = response.Reflectance(h + exposure);
                    double tint = r * (1 - r / printWhite);
                    data[p] = (float)(r + tint * red);
                    data[p + 1] = (float)(r + tint * green);
                    data[p + 2] = (float)(r + tint * blue);
                }
            });
        }
        else
        {
            PaperResponse[] channels = [new(paper, settings, 0), new(paper, settings, 1), new(paper, settings, 2)];
            ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
            {
                for (int p = from; p < to; p += 3)
                    for (int c = 0; c < 3; c++)
                        data[p + c] = (float)channels[c].Reflectance(NegativeExposure(data[p + c]) + u[c]);
            });
        }
        Encode(data, target.Space);
    }
}
