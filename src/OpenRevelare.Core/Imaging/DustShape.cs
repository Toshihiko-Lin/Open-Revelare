namespace OpenRevelare.Core;

/// <summary>Geometry in full source pixels. Sparse stroke keys are local to the decoded slice.</summary>
internal sealed class DustShape
{
    private readonly (double X, double Y)[] _points;
    private readonly double _left, _right, _top, _bottom;
    private int _stride, _ox, _oy, _height;
    public DustSpot Spot { get; }
    public double Radius { get; }
    public double X => _points[0].X;
    public double Y => _points[0].Y;
    public bool IsStroke => _points.Length > 1;
    public double Span => Math.Max(_right - _left, _bottom - _top);
    public (int X, int Y)? Offset { get; }
    public Dictionary<int, double> StrokePixels { get; } = [];

    public DustShape(DustSpot spot, int width, int height, double radius)
    {
        Spot = spot with { Feather = DustSpot.ValidStrength(spot.Feather, .22),
            Opacity = DustSpot.ValidStrength(spot.Opacity, 1) };
        Radius = radius;
        var path = spot.Path?.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).ToArray();
        if (path is not { Length: >= 2 }) path = [(spot.X, spot.Y)];
        _points = path.Select(p => (p.X * width - .5, p.Y * height - .5)).ToArray();
        _left = _points.Min(p => p.X); _right = _points.Max(p => p.X);
        _top = _points.Min(p => p.Y); _bottom = _points.Max(p => p.Y);
        if (spot.SourceX is double sx && spot.SourceY is double sy && double.IsFinite(sx) && double.IsFinite(sy))
            Offset = ((int)Math.Round((sx - path[0].X) * width), (int)Math.Round((sy - path[0].Y) * height));
    }

    public bool Intersects(int x, int y, int width, int height) =>
        _right + Radius >= x && _bottom + Radius >= y && _left - Radius < x + width && _top - Radius < y + height;

    // A distant source only affects regions that touch this repair. Include the whole
    // boundary for a shared fit, but expand towards a manual donor on its side only.
    public (double Left, double Top, double Right, double Bottom) ContextBounds()
    {
        double reach = Offset.HasValue ? 1.5 * Radius + 4 : (IsStroke ? 6 : 5) * Radius + 8;
        var (dx, dy) = Offset ?? (0, 0);
        return (_left - reach + Math.Min(0, dx), _top - reach + Math.Min(0, dy),
            _right + reach + Math.Max(0, dx), _bottom + reach + Math.Max(0, dy));
    }

    public bool Contains(int x, int y)
    {
        if (!IsStroke) return (x - X) * (x - X) + (y - Y) * (y - Y) < Radius * Radius;
        return (uint)(x - _ox) < _stride && (uint)(y - _oy) < _height &&
            StrokePixels.TryGetValue((y - _oy) * _stride + x - _ox, out double d) && d < Radius;
    }

    public void RasterizeStroke(int width, int height, int ox, int oy)
    {
        if (!IsStroke) return;
        (_stride, _height, _ox, _oy) = (width, height, ox, oy);
        double reach = 1.5 * Radius + .5;
        for (int i = 1; i < _points.Length; i++)
        {
            var a = _points[i - 1]; var b = _points[i];
            double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
            int top = Math.Max(oy, (int)Math.Floor(Math.Min(a.Y, b.Y) - reach));
            int bottom = Math.Min(oy + height - 1, (int)Math.Ceiling(Math.Max(a.Y, b.Y) + reach));
            for (int y = top; y <= bottom; y++)
            {
                // Limit each scanline to the part of the segment within reach of this row.
                double x0 = dy == 0 ? a.X : a.X + dx * Math.Clamp((y - reach - a.Y) / dy, 0, 1);
                double x1 = dy == 0 ? b.X : a.X + dx * Math.Clamp((y + reach - a.Y) / dy, 0, 1);
                int left = Math.Max(ox, (int)Math.Floor(Math.Min(x0, x1) - reach));
                int right = Math.Min(ox + width - 1, (int)Math.Ceiling(Math.Max(x0, x1) + reach));
                for (int x = left; x <= right; x++)
                {
                    double d = SegmentDistance(x - a.X, y - a.Y, dx, dy, length2);
                    int pixel = (y - oy) * width + x - ox;
                    if (d <= reach && (!StrokePixels.TryGetValue(pixel, out double old) || d < old))
                        StrokePixels[pixel] = d;
                }
            }
        }
    }

    private static double SegmentDistance(double x, double y, double dx, double dy, double length2)
    {
        double t = length2 == 0 ? 0 : Math.Clamp((x * dx + y * dy) / length2, 0, 1);
        x -= t * dx; y -= t * dy;
        return Math.Sqrt(x * x + y * y);
    }

    public IEnumerable<(int Pixel, double Distance)> Footprint(int width, int height, int ox, int oy)
    {
        if (IsStroke)
        {
            foreach (var (pixel, d) in StrokePixels)
                if (d < Radius) yield return (pixel, d);
            yield break;
        }
        int left = Math.Max(ox, (int)Math.Floor(X - Radius)), right = Math.Min(ox + width - 1, (int)Math.Ceiling(X + Radius));
        int top = Math.Max(oy, (int)Math.Floor(Y - Radius)), bottom = Math.Min(oy + height - 1, (int)Math.Ceiling(Y + Radius));
        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
        {
            double d = Math.Sqrt((x - X) * (x - X) + (y - Y) * (y - Y));
            if (d < Radius) yield return ((y - oy) * width + x - ox, d);
        }
    }

    public IEnumerable<(int X, int Y)> Candidates()
    {
        if (Offset is { } offset) { yield return offset; yield break; }
        if (IsStroke)
        {
            // Sum unoriented segment directions so retracing a scratch cannot cancel its axis.
            double u = 0, v = 0;
            for (int i = 1; i < _points.Length; i++)
            {
                double dx = _points[i].X - _points[i - 1].X, dy = _points[i].Y - _points[i - 1].Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length == 0) continue;
                u += (dx * dx - dy * dy) / length; v += 2 * dx * dy / length;
            }
            double angle = Math.Atan2(v, u) / 2;
            foreach (double d in new[] { 2.2, -2.2, 3.2, -3.2, 4.5, -4.5 })
                yield return ((int)Math.Round(-Math.Sin(angle) * Radius * d), (int)Math.Round(Math.Cos(angle) * Radius * d));
            yield break;
        }
        foreach (double distance in new[] { 2.5, 3.5 })
        for (int direction = 0; direction < 16; direction++)
        {
            double angle = direction * Math.PI / 8;
            yield return ((int)Math.Round(Math.Cos(angle) * Radius * distance),
                (int)Math.Round(Math.Sin(angle) * Radius * distance));
        }
    }

    public bool CleanDonor(int dx, int dy, IReadOnlyList<DustShape> shapes, int width, int height, int ox, int oy)
    {
        if (IsStroke)
        {
            foreach (var (pixel, _) in Footprint(width, height, ox, oy))
            {
                int x = pixel % width + dx, y = pixel / width + dy;
                if ((uint)x >= width || (uint)y >= height) return false;
                foreach (var shape in shapes) if (shape.Contains(x + ox, y + oy)) return false;
            }
            return true;
        }
        double cx = X + dx, cy = Y + dy, context = Radius * 1.35 + 1;
        if (cx - context < ox || cy - context < oy || cx + context >= ox + width || cy + context >= oy + height)
            return false;
        foreach (var shape in shapes)
        {
            double min = Radius * 1.35 + shape.Radius + 1;
            if (!shape.IsStroke)
            {
                if ((cx - shape.X) * (cx - shape.X) + (cy - shape.Y) * (cy - shape.Y) < min * min) return false;
                continue;
            }
            for (int i = 1; i < shape._points.Length; i++)
            {
                var a = shape._points[i - 1]; var b = shape._points[i];
                double vx = b.X - a.X, vy = b.Y - a.Y;
                if (SegmentDistance(cx - a.X, cy - a.Y, vx, vy, vx * vx + vy * vy) < min) return false;
            }
        }
        return true;
    }
}
