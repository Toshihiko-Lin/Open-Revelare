using Avalonia;
using OpenRevelare.Core;
using UV = (double X, double Y);

namespace OpenRevelare.Gui.Services;

/// <summary>Manual repairs live after lens correction and before orientation, rotation and crop.</summary>
internal sealed class DustOverlayGeometry
{
    private readonly (double X, double Y, double W, double H) _margin, _crop;
    private readonly int _turns, _width, _height;
    private readonly bool _flipH, _flipV;
    private readonly double _sin, _cos;

    public DustOverlayGeometry(DustReviewProjection.GeometryKey key)
    {
        _margin = key.Margin ?? (0, 0, 1, 1);
        _turns = (key.Turns % 4 + 4) % 4;
        (_width, _height) = _turns % 2 == 0 ? (key.Width, key.Height) : (key.Height, key.Width);
        (_flipH, _flipV) = (key.FlipH, key.FlipV);
        (_sin, _cos) = Math.SinCos(key.Rotation * Math.PI / 180);
        _crop = key.Crop ?? (0, 0, 1, 1);
    }

    private UV Rotate(double u, double v, double sin)
    {
        double x = (u - .5) * _width, y = (v - .5) * _height;
        return (.5 + (x * _cos - y * sin) / _width, .5 + (x * sin + y * _cos) / _height);
    }

    public UV Source(double u, double v)
    {
        var (x, y) = Rotate(_crop.X + u * _crop.W, _crop.Y + v * _crop.H, -_sin);
        if (_flipV) y = 1 - y;
        if (_flipH) x = 1 - x;
        for (int i = 0; i < _turns; i++) (x, y) = (y, 1 - x);
        return (Math.Clamp(_margin.X + x * _margin.W, 0, 1), Math.Clamp(_margin.Y + y * _margin.H, 0, 1));
    }

    public Point Display(UV p, Rect box)
    {
        double x = (p.X - _margin.X) / _margin.W, y = (p.Y - _margin.Y) / _margin.H;
        for (int i = 0; i < _turns; i++) (x, y) = (1 - y, x);
        if (_flipH) x = 1 - x;
        if (_flipV) y = 1 - y;
        (x, y) = Rotate(x, y, _sin);
        return new(box.X + box.Width * (x - _crop.X) / _crop.W, box.Y + box.Height * (y - _crop.Y) / _crop.H);
    }

    internal static List<DustSpot> RelativeTo(
        IReadOnlyList<DustSpot> spots, (double X, double Y, double W, double H) box,
        (double W, double H) fullSize)
    {
        double width = box.W * fullSize.W, height = box.H * fullSize.H;
        if (spots.Count == 0 || width <= 0 || height <= 0) return [];
        double fullMin = Math.Min(fullSize.W, fullSize.H);
        double boxMin = Math.Min(width, height);
        var local = new List<DustSpot>(spots.Count);
        foreach (DustSpot s in spots)
        {
            double x = (s.X - box.X) / box.W, y = (s.Y - box.Y) / box.H;
            // Test the distance to the nearest point in the box in source pixels.
            // Retain the sampling halo, but never move the actual repair centre.
            double dx = (x - Math.Clamp(x, 0, 1)) * width;
            double dy = (y - Math.Clamp(y, 0, 1)) * height;
            double radius = s.Radius * fullMin;
            double halo = 2.5 * Math.Max(1.25, radius);
            if (s.Path is { Count: >= 2 } || dx * dx + dy * dy <= halo * halo)
                local.Add(s with
                {
                    X = x, Y = y, Radius = radius / boxMin,
                    SourceX = (s.SourceX - box.X) / box.W, SourceY = (s.SourceY - box.Y) / box.H,
                    Path = s.Path?.Select(p => ((p.X - box.X) / box.W, (p.Y - box.Y) / box.H)).ToArray(),
                });
        }
        return local;
    }
}
