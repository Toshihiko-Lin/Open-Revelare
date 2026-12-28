using Key = OpenRevelare.Core.RenderParametersKey.Key;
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

    internal static FilmCacheKey Film(FrameParams p, ColorPipelineVersion version) =>
        new(version, RenderParametersKey.Physical(p, version));

    internal static RenderCacheKey Render(FrameParams p, ColorPipelineVersion version) =>
        new(Film(p, version), RenderParametersKey.Controls(p, version));

    internal static string CreateFilm(FrameParams p, ColorPipelineVersion version = ColorPipelineVersion.DiV3)
        => (char)version + Film(p, version).Physical;
    internal static string Create(FrameParams p, ColorPipelineVersion version = ColorPipelineVersion.DiV3)
    {
        var key = Render(p, version);
        return $"{(int)version}/{key.Film.Physical.Length}/{key.Film.Physical}{key.Controls}";
    }
}
