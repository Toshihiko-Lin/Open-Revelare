using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Text;

namespace OpenRevelare.Core;

/// <summary>Process-local identity shared by the preview cache and full-resolution export.
/// The physical stage excludes print placement, stock, target and display finish.</summary>
public static class RenderParametersKey
{
    private sealed record Identity(long Value);
    private static long _nextIdentity;
    private static readonly ConditionalWeakTable<ImageBuffer, Identity> Fields = new();

    // Freeze arrays and matrices by value. Length prefixes disambiguate variable-sized fields.
    public sealed class Key
    {
        private readonly StringBuilder _data = new(192);
        public void Bits(long value)
        {
            for (int i = 0; i < 64; i += 16) _data.Append(unchecked((char)(value >> i)));
        }
        public void Add(double v) => Bits(BitConverter.DoubleToInt64Bits(v == 0 ? 0 : double.IsNaN(v) ? double.NaN : v));
        public void Add(bool v) => _data.Append(v ? '1' : '0');
        public void Add(string? s) { Bits(s?.Length ?? -1); _data.Append(s); }
        public void Optional(double? v) { Add(v.HasValue); if (v.HasValue) Add(v.Value); }
        public void Array(double[]? values)
        {
            Bits(values?.Length ?? -1);
            if (values != null) foreach (double value in values) Add(value);
        }
        public void Matrix(double[,]? values)
        {
            Bits(values?.GetLength(0) ?? -1);
            if (values == null) return;
            Bits(values.GetLength(1));
            foreach (double value in values) Add(value);
        }
        public void Points(IReadOnlyList<(double X, double Y)>? points)
        {
            Bits(points?.Count ?? -1);
            if (points != null) foreach (var (x, y) in points) { Add(x); Add(y); }
        }
        public void Rect((double X, double Y, double W, double H)? rect)
        {
            Add(rect.HasValue);
            if (rect is { } r) { Add(r.X); Add(r.Y); Add(r.W); Add(r.H); }
        }
        public override string ToString() => _data.ToString();
    }

    public static string Physical(FrameParams p, ColorPipelineVersion version)
    {
        var k = new Key();
        k.Add(p.IsPositiveFilm); k.Add(p.Monochrome);
        k.Array(p.TBase); k.Array(p.DMinPerChannel); k.Array(p.DMaxPerChannel); k.Array(p.ChromaChannelScale);
        k.Add(p.UseC41Crosstalk); k.Add(p.SprocketEnabled); k.Optional(p.SprocketThreshold);
        var rescue = version == ColorPipelineVersion.DiV3 && !p.IsPositiveFilm ? p.CalibrationOverride?.Calibration : null;
        k.Add(rescue != null);
        if (rescue is { } o)
        {
            k.Array(o.TBase); k.Array(o.DMinPerChannel); k.Array(o.DMaxPerChannel); k.Array(o.ChromaChannelScale);
            k.Add(o.UseC41Crosstalk); k.Add(o.SprocketEnabled); k.Optional(o.SprocketThreshold);
        }
        k.Add(p.DistortionK1); k.Add(p.VignetteAmount); k.Add(p.VignetteFalloff);
        k.Add(p.EmbeddedLens != null);
        if (p.EmbeddedLens is { } e)
        {
            k.Add(e.Source); k.Bits(e.Warp?.Length ?? -1);
            if (e.Warp != null) foreach (var row in e.Warp) k.Array(row);
            k.Array(e.DistortionKnots); k.Array(e.VignetteKnots); k.Array(e.VignettePolynomial);
            k.Add(e.CenterX); k.Add(e.CenterY); k.Add(e.VignetteCenterX); k.Add(e.VignetteCenterY);
        }
        k.Add(p.LensfunEnabled); k.Add(p.Lensfun != null);
        if (p.Lensfun is { } l)
        {
            k.Add(l.Profile); k.Add(l.Camera); k.Add(l.FocalLength); k.Optional(l.Aperture);
            k.Add(l.CameraCropFactor); k.Add(l.FocusDistance); k.Add(l.CenterX); k.Add(l.CenterY);
            k.Add(l.Distortion != null); k.Add(l.Vignetting != null);
            if (l.Distortion is { } d)
            { k.Add(d.Model); k.Add(d.A); k.Add(d.B); k.Add(d.C); k.Add(d.CropFactor); k.Add(d.AspectRatio); }
            if (l.Vignetting is { } v) { k.Add(v.K1); k.Add(v.K2); k.Add(v.K3); k.Add(v.CropFactor); }
        }
        k.Bits(p.LccFlatField is { } field ? Fields.GetValue(field, static _ => new(Interlocked.Increment(ref _nextIdentity))).Value : 0);
        k.Matrix(p.DecoupleMatrix); k.Bits((int)p.DecoupleMode); k.Matrix(p.DecoupleChromaMatrix); k.Array(p.DecoupleChromaAmp);
        k.Matrix(p.SystemDensityMatrix); k.Matrix(p.InputPrimaries); k.Array(p.InputWhitePoint);
        k.Add(p.DustEnabled);
        if (p.DustEnabled)
        {
            k.Bits(p.DustSpots.Count);
            foreach (var s in p.DustSpots)
            {
                k.Add(s.X); k.Add(s.Y); k.Add(s.Radius); k.Add(s.Automatic); k.Add(s.Confidence); k.Bits((int)s.Mode);
                k.Optional(s.SourceX); k.Optional(s.SourceY); k.Add(s.Feather); k.Add(s.Opacity); k.Points(s.Path);
            }
            k.Add(p.AutomaticDustMask?.ContentHash);
            if (p.AutomaticDustMask is { } mask) { k.Bits(mask.Width); k.Bits(mask.Height); k.Rect(mask.Bounds); }
        }
        k.Add(p.Rotation); k.Bits(p.QuarterTurns); k.Add(p.FlipH); k.Add(p.FlipV); k.Rect(p.CropRect);
        k.Add(p.PositiveCalibrated); k.Add(p.PositiveWhiteReferenceSet); k.Add(p.PositiveBlackReferenceSet);
        k.Matrix(p.PositiveCameraToWorking); k.Array(p.PositiveCameraWhiteBalance); k.Matrix(p.NegativeCameraToWorking);
        return k.ToString();
    }

    public static string Controls(FrameParams p, ColorPipelineVersion version)
    {
        var k = new Key();
        k.Bits((int)p.OutputIntent); k.Add(p.OutputSpace); k.Add(p.HdrPeakNits);
        k.Bits((int)p.RenderWorkflow); k.Add(p.DisplayReferredStage2);
        bool isolated = version == ColorPipelineVersion.DiV3 && !p.IsPositiveFilm;
        if (isolated && p.RenderWorkflow == RenderWorkflowMode.CinemaDi)
        {
            k.Add(p.PrintExposureEv); k.Array(p.PrinterLights); k.Add(p.PrintContrast);
            var cinema = p.CinemaDiSettings;
            k.Bits((int)cinema.RenderBranch);
            if (cinema.RenderBranch == CinemaDiRenderBranch.FilmPrint)
            {
                k.Add(p.PrintLut); k.Add(p.PrintLutOutput); k.Add(cinema.ExternalContract?.FileSha256);
                k.Bits(cinema.ExternalContract?.DeriveSdr == true ? 1 : 0);
                k.Add(cinema.ExternalContract?.MasterPeakNits ?? 0);
                k.Optional(p.DerivedFromPeakNits);
                if (PrintStockCatalog.Find(p.PrintLut) is { } stock)
                {
                    k.Add(stock.Sdr.Sha256);
                    k.Add(stock.Hdr.Sha256);
                }
            }
            else
            {
                k.Bits((int)cinema.DigitalDrt);
                k.Bits((int)cinema.Aces2Reference);
                if (p.OutputIntent != OutputIntent.None && p.UsesCreativeLut(version))
                {
                    var look = cinema.DigitalCreativeContract!;
                    k.Add(cinema.DigitalCreativeLut); k.Add(look.FileSha256); k.Add(look.LatticeSha256);
                    k.Add(look.Input); k.Add(look.Output); k.Add(look.MasterPeakNits);
                    k.Add(cinema.DigitalCreativeLutStrength); k.Optional(p.DerivedFromPeakNits);
                }
            }
        }
        else if (isolated && p.RenderWorkflow == RenderWorkflowMode.Darkroom)
        {
            var d = p.DarkroomSettings;
            k.Add(d.PaperStock); k.Add(d.PaperSurfaceMatte); k.Add(d.PaperGrade); k.Add(d.PaperPreflash);
            k.Bits((int)d.BlackPointMode); k.Add(d.PrePaperContrast);
            k.Array(d.EnlargerLogExposure); k.Add(d.BwToning);
        }
        else
        {
            k.Array(p.WbGains); k.Add(p.ExposureEv); k.Add(p.Contrast);
            if (!p.Monochrome && p.HasColorBalance)
            {
                k.Array(p.ColorBalanceShadows); k.Array(p.ColorBalanceMidtones); k.Array(p.ColorBalanceHighlights);
            }
            if (isolated) k.Add(p.Vibrance);
            else { k.Add(p.PrintLut); k.Add(p.PrintLutOutput); }
        }
        var f = isolated ? p.ActiveFinish : p.ModernSettings.Finish;
        if (isolated && p.RenderWorkflow == RenderWorkflowMode.CinemaDi && !p.Monochrome && f.HasColorBalance)
        {
            k.Array(f.ColorBalanceShadows);
            k.Array(f.ColorBalanceMidtones);
            k.Array(f.ColorBalanceHighlights);
        }
        k.Add(f.BlackPoint); k.Add(f.WhitePoint); k.Add(f.Highlights); k.Add(f.Shadows); k.Add(f.Saturation);
        k.Points(f.CurvePointsM); k.Points(f.CurvePointsR); k.Points(f.CurvePointsG); k.Points(f.CurvePointsB);
        k.Add(f.CurveHasEndpoints); k.Add(f.CurvePreserveHue);
        return k.ToString();
    }
}

/// <summary>Only full-resolution native Cinema renders may skip a subsequent master pass.
/// Prepared previews and resized or externally constructed frames have no such provenance.</summary>
internal sealed record CinemaMasterStamp(SourceDescriptor Source, WorkingSpaceId Space, WorkingAdmission Admission,
    int Width, int Height, string Physical, string Controls, byte[] InputHash, byte[] OutputHash)
{
    private static byte[] Digest(ImageBuffer b) => SHA256.HashData(MemoryMarshal.AsBytes(b.Data.AsSpan()));

    internal static CinemaMasterStamp Capture(WorkingFrame source, ResolvedRenderPlan plan, ImageBuffer master) =>
        new(source.Source, source.Space, source.Admission, source.Pixels.Width, source.Pixels.Height,
            RenderParametersKey.Physical(plan.Parameters,plan.Version),
            RenderParametersKey.Controls(plan.Parameters,plan.Version), Digest(source.Pixels), Digest(master));

    internal bool Matches(WorkingFrame source, ResolvedRenderPlan plan, RenderedFrame master)
    {
        if (plan.Version != ColorPipelineVersion.DiV3 || !PrintStockCatalog.UsesWideBound(plan.Parameters) ||
            Source != source.Source || Space != source.Space || Admission != source.Admission ||
            Width != source.Pixels.Width || Height != source.Pixels.Height ||
            Physical != RenderParametersKey.Physical(plan.Parameters,plan.Version) ||
            Controls != RenderParametersKey.Controls(plan.Parameters,plan.Version)) return false;
        var expected = Pipeline.DescribeRenderedPixels(master.Pixels,plan);
        return master.Recipe == expected.Recipe && master.Encoding == expected.Encoding &&
            InputHash.AsSpan().SequenceEqual(Digest(source.Pixels)) &&
            OutputHash.AsSpan().SequenceEqual(Digest(master.Pixels));
    }
}
