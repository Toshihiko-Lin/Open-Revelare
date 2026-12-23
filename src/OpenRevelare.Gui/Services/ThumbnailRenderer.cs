using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

internal static class ThumbnailRenderer
{
    internal const int MaxEdge = 256;

    internal static RenderedFrame Render(WorkingFrame preview, FrameParams parameters,
        ColorPipelineVersion version, IColorManagementEngine colorManagement)
    {
        var small = preview.WithPixels(Resample.Box(preview.Pixels, MaxEdge));
        var p = ForSize(parameters, small.Pixels.Width, small.Pixels.Height);
        return Pipeline.RenderSdrRendition(small, p, version, colorManagement);
    }

    // The pipeline crops after orientation and straighten. Only expand an axis whose two
    // edges round to the same pixel on this tile. Never change the preview or stored params.
    internal static FrameParams ForSize(FrameParams p, int width, int height)
    {
        if (p.CropRect is not { } crop || !CropRebase.TryNormalizeUnit(crop, out var c)) return p;
        if ((p.QuarterTurns & 1) != 0) (width, height) = (height, width);
        static (double Start, double Size) Realize(double start, double size, int pixels)
        {
            if (Math.Round(start * pixels) != Math.Round((start + size) * pixels)) return (start, size);
            double extent = Math.Min(1, 1.01 / pixels);
            return (Math.Clamp(start + (size - extent) / 2, 0, 1 - extent), extent);
        }

        var (x, w) = Realize(c.X, c.W, width);
        var (y, h) = Realize(c.Y, c.H, height);
        if ((x, y, w, h) == c) return p;
        var tile = p.Clone();
        tile.CropRect = (x, y, w, h);
        return tile;
    }
}
