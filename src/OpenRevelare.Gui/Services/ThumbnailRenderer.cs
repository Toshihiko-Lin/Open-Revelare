using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

internal static class ThumbnailRenderer
{
    internal const int MaxEdge = 256;
    internal const int NegativeEdge = 224;

    internal static RenderedFrame Render(WorkingFrame preview, FrameParams parameters,
        ColorPipelineVersion version, IColorManagementEngine colorManagement)
    {
        var pixels = preview.Pixels;
        int w = pixels.Width, h = pixels.Height, edge = Math.Max(w, h);
        int target = MaxEdge;
        if (parameters.CropRect is { } crop && CropRebase.TryNormalizeUnit(crop, out var c, minExtent: 0))
        {
            if ((parameters.QuarterTurns & 1) != 0) (w, h) = (h, w);
            double longest = Math.Max(w * c.W, h * c.H);
            if (edge > MaxEdge && longest > 0 && longest < edge)
                target = (int)Math.Min(edge, Math.Ceiling(edge * (MaxEdge / longest)));

            if ((c.W < 1 || c.H < 1) && CanCropFirst(parameters))
            {
                // Keep the original sampling grid, including Box's integer factor when
                // a crop retains the entire long axis. Only filter the requested window.
                if (target == MaxEdge && edge > target)
                {
                    pixels = Resample.Box(pixels, target);
                    // Box can decline to shrink a one-pixel axis. In that case the
                    // original path limits the finished rendition, after inversion.
                    target = Math.Max(pixels.Width, pixels.Height);
                }
                var (width, height) = Resample.LongEdgeSize(pixels.Width, pixels.Height, target, false);
                var tile = ForSize(parameters, width, height).Clone();
                var (x, y, sw, sh) = SourceRect(tile, width, height);
                var roi = Resample.ToLongEdgeRegion(pixels, target, x, y, sw, sh);
                tile.CropRect = null;
                return Limit(Pipeline.RenderSdrRendition(preview.WithPixels(roi), tile, version, colorManagement));
            }
        }

        // Box rounds its reduction factor up. For a crop that could halve the requested
        // resolution, so use the fractional area filter when the integer box would undershoot.
        var sized = target >= edge ? preview : preview.WithPixels(target == MaxEdge
            ? Resample.Box(pixels, MaxEdge) : Resample.ToLongEdge(pixels, target, allowUpscale: false));
        var p = ForSize(parameters, sized.Pixels.Width, sized.Pixels.Height);
        return Limit(Pipeline.RenderSdrRendition(sized, p, version, colorManagement));
    }

    // Sprocket detection is a fixed per-pixel threshold. Inversion, slide calibration
    // and decoupling also use only the current RGB triplet and the supplied calibration.
    private static bool CanCropFirst(FrameParams p) =>
        p.Rotation == 0 && p.LccFlatField is null && p.VignetteAmount == 0 && p.DistortionK1 == 0
        && p.EmbeddedLens is not { IsUsable: true } && !LensfunCorrections.IsActive(p)
        && !(p.DustEnabled && (p.AutomaticDustMask is not null || p.DustSpots.Count > 0));

    private static (int X, int Y, int W, int H) SourceRect(FrameParams p, int width, int height)
    {
        int turns = p.QuarterTurns & 3;
        if ((turns & 1) != 0) (width, height) = (height, width);
        var c = p.CropRect!.Value;
        // Round the half-open edges just as Geometry.ApplyCrop does, BEFORE undoing
        // flips and turns. Rounding after reflection differs at half-pixel ties.
        int x = Math.Max(0, (int)Math.Round(c.X * width));
        int y = Math.Max(0, (int)Math.Round(c.Y * height));
        int w = Math.Min(width, (int)Math.Round((c.X + c.W) * width)) - x;
        int h = Math.Min(height, (int)Math.Round((c.Y + c.H) * height)) - y;
        if (p.FlipH) x = width - x - w;
        if (p.FlipV) y = height - y - h;
        for (int i = 0; i < turns; i++)
        {
            (x, y, w, h) = (y, width - x - w, h, w);
            (width, height) = (height, width);
        }
        return (x, y, w, h);
    }

    private static RenderedFrame Limit(RenderedFrame rendered)
    {
        var result = rendered.Pixels;
        return Math.Max(result.Width, result.Height) <= MaxEdge ? rendered
            : rendered.WithPixels(Resample.ToLongEdge(result, MaxEdge, allowUpscale: false));
    }

    // The pipeline crops after orientation and straighten. Only expand an axis whose two
    // edges round to the same pixel on this tile. Never change the preview or stored params.
    internal static FrameParams ForSize(FrameParams p, int width, int height)
    {
        // Preserve the existing error path for invalid crops so the filmstrip retains
        // its last good thumbnail. A tiny but positive crop still gets a pixel.
        if (p.CropRect is not { } crop || !CropRebase.TryNormalizeUnit(crop, out var c, minExtent: 0)) return p;
        if ((p.QuarterTurns & 1) != 0) (width, height) = (height, width);
        static (double Start, double Size) Realize(double start, double size, int pixels)
        {
            if (Math.Round(start * pixels) != Math.Round((start + size) * pixels)) return (start, size);
            int pixel = Math.Clamp((int)Math.Floor((start + size / 2) * pixels), 0, pixels - 1);
            return ((double)pixel / pixels, 1d / pixels);
        }

        var (x, w) = Realize(c.X, c.W, width);
        var (y, h) = Realize(c.Y, c.H, height);
        if ((x, y, w, h) == crop) return p;
        var tile = p.Clone();
        tile.CropRect = (x, y, w, h);
        return tile;
    }
}
