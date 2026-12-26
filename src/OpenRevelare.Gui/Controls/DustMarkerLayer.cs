using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using UV = (double X, double Y);

namespace OpenRevelare.Gui.Controls;

/// <summary>Shared line geometry for the native compositor and Avalonia.</summary>
public sealed class DustMarkerLayer : Control
{
    internal readonly record struct Segment(Point A, Point B, Color Color);
    private readonly List<Segment> _markers = [], _connector = [];
    private double _zoom = 1;
    internal IEnumerable<Segment> Lines => _markers.Concat(_connector);
    private static readonly Color Selected = Color.Parse("#FFFFB449");
    private static readonly Color Normal = Color.Parse("#BBFFFFFF");
    private static readonly Color Donor = Color.Parse("#EE56E2FF");

    internal void Rebuild(IReadOnlyList<DustSpot> spots, int? selected, DustOverlayGeometry? geometry,
        Rect box, double zoom, (double W, double H) size)
    {
        _zoom = zoom;
        _markers.Clear();
        _connector.Clear();
        InvalidateVisual();
        if (geometry is null || size.W <= 0) return;
        Point Display(UV p) => geometry.Display(p, box);
        for (int i = 0; i < spots.Count; i++)
        {
            var s = spots[i];
            Color color = selected == i ? Selected : Normal;
            if (s.Path is { Count: >= 2 } path)
            {
                for (int j = 1; j < path.Count; j++)
                    _markers.Add(new(Display(path[j - 1]), Display(path[j]), color));
            }
            else
            {
                Point center = Display((s.X, s.Y));
                double r = Point.Distance(center, Display((s.X + s.Radius * Math.Min(size.W, size.H) / size.W, s.Y)));
                if (!box.Inflate(r).Contains(center)) continue;
                Point At(int k) => center + new Point(r * Math.Cos(k * Math.PI / 12), r * Math.Sin(k * Math.PI / 12));
                for (int j = 0; j < 24; j++) _markers.Add(new(At(j), At(j + 1), color));
            }
            if (selected == i && s.SourceX is double sx && s.SourceY is double sy)
                Connect(_markers, Display((sx, sy)), Display(s.Path is { Count: > 0 } line ? line[0] : (s.X, s.Y)));
        }
    }

    internal void UpdateSource(Point? source, Point? target)
    {
        if (source is null && _connector.Count == 0) return;
        _connector.Clear();
        if (source is { } p) Connect(_connector, p, target);
        InvalidateVisual();
    }

    private void Connect(List<Segment> list, Point source, Point? target)
    {
        double arm = 7 / _zoom;
        list.Add(new(source - new Point(arm, 0), source + new Point(arm, 0), Donor));
        list.Add(new(source - new Point(0, arm), source + new Point(0, arm), Donor));
        if (target is not { } end) return;
        double length = Point.Distance(source, end);
        double step = Math.Max(arm, length / 1024);
        for (double d = arm; d < length; d += step)
            list.Add(new(source + (end - source) * (d / length),
                source + (end - source) * Math.Min(1, (d + step * .55) / length), Donor));
    }

    public override void Render(DrawingContext context)
    {
        var normal = new Pen(new SolidColorBrush(Normal), 1.4 / _zoom);
        var selected = new Pen(new SolidColorBrush(Selected), 1.4 / _zoom);
        var donor = new Pen(new SolidColorBrush(Donor), 1.4 / _zoom);
        foreach (var line in Lines)
            context.DrawLine(line.Color == Normal ? normal : line.Color == Selected ? selected : donor, line.A, line.B);
    }
}
