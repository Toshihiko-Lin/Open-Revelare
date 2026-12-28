using System.Runtime.CompilerServices;
using System.Text;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

internal readonly record struct FilmCacheKey(ColorPipelineVersion Version, string Physical);
internal readonly record struct RenderCacheKey(FilmCacheKey Film, string Controls)
{
    public static implicit operator RenderCacheKey(string key) => new(default, key);
}
internal readonly record struct PresentationCacheKey(RenderCacheKey Render, bool ShowClipping,
    double ClipShadowThreshold, double ClipHighlightThreshold, bool ShowSprocketMask, string DisplayMode = "");

internal static class PreviewParametersKey
{
    private sealed record Identity(long Value);
    private static long _nextIdentity;
    private static readonly ConditionalWeakTable<ImageBuffer, Identity> Fields = new();

    // Freeze arrays and matrices by value. Length prefixes disambiguate variable-sized fields.
    private sealed class Key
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

    internal static (string Positive, string Negative) Thumbnails(SourceStamp stamp,
        (double X, double Y, double W, double H)? margin, TiffInputAssumption input,
        FrameParams p, ColorPipelineVersion version, string outputSpace, bool characterizeRaw)
    {
        var source = new Key();
        source.Add(stamp.Key);
        source.Rect(margin);
        if (stamp.IsTiff) source.Bits((int)input);
        var positive = new Key();
        positive.Add(source.ToString());
        positive.Bits(ThumbnailRenderer.MaxEdge);
        if (version == ColorPipelineVersion.DiV3 && !p.IsPositiveFilm
            && p.RenderWorkflow == RenderWorkflowMode.Darkroom && p.HdrPeakNits != 0)
        {
            p = p.Clone();
            p.HdrPeakNits = 0; // The paper preview suppresses the roll's stored HDR peak.
        }
        positive.Add(Create(p, version));

        // NegativeWb and NegativeTransform are cached by stamp.Key. The only other
        // RAW transform input is the viewing preference. Never open RAW metadata
        // just to check a key on the UI thread. Slides use their own matrix instead.
        var negative = source;
        negative.Bits(ThumbnailRenderer.NegativeEdge);
        negative.Add(outputSpace);
        negative.Add(p.IsPositiveFilm);
        negative.Bits(p.QuarterTurns & 3);
        negative.Add(p.FlipH);
        negative.Add(p.FlipV);
        negative.Add(p.Rotation);
        if (p.IsPositiveFilm) negative.Matrix(p.PositiveCameraToWorking);
        else negative.Add(characterizeRaw && stamp.IsRaw);
        return (positive.ToString(), negative.ToString());
    }

    internal static FilmCacheKey Film(FrameParams p, ColorPipelineVersion version)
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
        k.Matrix(p.InputPrimaries); k.Array(p.InputWhitePoint);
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
        return new(version, k.ToString());
    }

    internal static RenderCacheKey Render(FrameParams p, ColorPipelineVersion version)
    {
        var k = new Key();
        k.Bits((int)p.OutputIntent); k.Add(p.OutputSpace); k.Add(p.HdrPeakNits);
        k.Bits((int)p.RenderWorkflow); k.Add(p.DisplayReferredStage2);
        bool isolated = version == ColorPipelineVersion.DiV3 && !p.IsPositiveFilm;
        if (isolated && p.RenderWorkflow == RenderWorkflowMode.CinemaDi)
        {
            k.Add(p.PrintExposureEv); k.Array(p.PrinterLights); k.Add(p.PrintContrast);
            k.Add(p.PrintLut); k.Add(p.PrintLutOutput);
        }
        else if (isolated && p.RenderWorkflow == RenderWorkflowMode.Darkroom)
        {
            var d = p.DarkroomSettings;
            k.Add(d.PaperStock); k.Add(d.PaperSurfaceMatte); k.Add(d.PaperGrade); k.Add(d.PaperPreflash);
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
        k.Add(f.BlackPoint); k.Add(f.WhitePoint); k.Add(f.Highlights); k.Add(f.Shadows); k.Add(f.Saturation);
        k.Points(f.CurvePointsM); k.Points(f.CurvePointsR); k.Points(f.CurvePointsG); k.Points(f.CurvePointsB);
        k.Add(f.CurveHasEndpoints); k.Add(f.CurvePreserveHue);
        return new(Film(p, version), k.ToString());
    }

    internal static string CreateFilm(FrameParams p, ColorPipelineVersion version = ColorPipelineVersion.DiV3)
        => (char)version + Film(p, version).Physical;
    internal static string Create(FrameParams p, ColorPipelineVersion version = ColorPipelineVersion.DiV3)
    {
        var key = Render(p, version);
        return $"{(int)version}/{key.Film.Physical.Length}/{key.Film.Physical}{key.Controls}";
    }
}
