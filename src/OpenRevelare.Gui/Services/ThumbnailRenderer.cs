using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

internal static class ThumbnailRenderer
{
    internal const int MaxEdge = 256;

    internal static RenderedFrame Render(WorkingFrame preview, FrameParams parameters,
        ColorPipelineVersion version, IColorManagementEngine colorManagement)
    {
        var pixels = preview.Pixels;
        int w = pixels.Width, h = pixels.Height, edge = Math.Max(w, h);
        int target = MaxEdge;
        if (edge > MaxEdge && parameters.CropRect is { } crop && CropRebase.TryNormalizeUnit(crop, out var c, minExtent: 0))
        {
            if ((parameters.QuarterTurns & 1) != 0) (w, h) = (h, w);
            double longest = Math.Max(w * c.W, h * c.H);
            if (longest > 0 && longest < edge)
                target = (int)Math.Min(edge, Math.Ceiling(edge * (MaxEdge / longest)));
        }

        // Box rounds its reduction factor up. For a crop that could halve the requested
        // resolution, so use the fractional area filter when the integer box would undershoot.
        var sized = target >= edge ? preview : preview.WithPixels(target == MaxEdge
            ? Resample.Box(pixels, MaxEdge) : Resample.ToLongEdge(pixels, target, allowUpscale: false));
        var p = ForSize(parameters, sized.Pixels.Width, sized.Pixels.Height);
        var rendered = Pipeline.RenderSdrRendition(sized, p, version, colorManagement);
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
