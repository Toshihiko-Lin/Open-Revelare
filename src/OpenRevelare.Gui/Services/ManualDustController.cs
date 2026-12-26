using OpenRevelare.Core;
using UV = (double X, double Y);

namespace OpenRevelare.Gui.Services;

/// <summary>Session settings and gestures in whole-source UV. Distances use the short side.</summary>
internal sealed class ManualDustController
{
    private readonly List<UV> _points = [];
    private UV? _offset;
    private UV _scale = (1, 1);
    private double _radius, _length;
    private double _feather = .22, _opacity = 1, _threshold = .5;
    private bool _sticky = true;
    private DustSpotMode _mode;
    public DustSpotMode Mode
    {
        get => _mode;
        set { if (_mode != value) ClearSource(); _mode = value; }
    }
    public bool StickyCloneSource
    {
        get => _sticky;
        set { if (!value && _offset.HasValue) ClearSource(); _sticky = value; }
    }
    public double Feather { get => _feather; set => _feather = Clamp(value, .22); }
    public double Opacity { get => _opacity; set => _opacity = Clamp(value, 1); }
    public double VisualizeThreshold { get => _threshold; set => _threshold = Clamp(value, .5, 0); }
    public bool VisualizeSpots { get; set; }
    public bool HideSpotMarkers { get; set; } = true;
    public UV? ManualSource { get; private set; }
    public int? SelectedSpotIndex { get; private set; }
    public UV? Anchor => _points.Count == 0 ? null : _points[0];

    private static double Clamp(double n, double fallback, double min = .05) =>
        double.IsFinite(n) ? Math.Clamp(n, min, 1) : fallback;
    private static UV Unit(UV p) => (Clamp(p.X, 0, 0), Clamp(p.Y, 0, 0));
    public void SetSize((double W, double H) size)
    {
        double min = Math.Min(size.W, size.H);
        _scale = min > 0 ? (size.W / min, size.H / min) : (1, 1);
    }
    public void Reset()
    {
        _points.Clear();
        ClearSource();
        SelectedSpotIndex = null;
        VisualizeSpots = false;
        HideSpotMarkers = true;
    }
    public void PickSource(UV point)
    {
        SelectedSpotIndex = null;
        ManualSource = Unit(point);
        _offset = null;
    }
    private void ClearSource() => ManualSource = _offset = null;
    public UV? SourceAt(UV target) => _offset is { } d ? Unit((target.X + d.X, target.Y + d.Y)) : ManualSource;

    public void BeginStroke(UV start, double radius)
    {
        _points.Clear();
        _points.Add(Unit(start));
        _length = 0;
        _radius = radius;
        SelectedSpotIndex = null;
    }
    public void AppendStrokePoint(UV point)
    {
        point = Unit(point);
        if (_points.Count == 0 || point == _points[^1]) return;
        _length += Distance(point, _points[^1], _points[^1]);
        // Drop redundant samples on a straight run, preserving corners and reversals.
        if (_points.Count >= 2 && Distance(_points[^1], _points[^2], point) <= _radius * .025)
            _points[^1] = point;
        else _points.Add(point);
    }
    public DustSpot CompleteStroke()
    {
        var start = _points[0];
        var source = SourceAt(start);
        if (Mode == DustSpotMode.Clone && StickyCloneSource && source is { } donor)
            _offset ??= (donor.X - start.X, donor.Y - start.Y);
        else ClearSource();
        var result = new DustSpot(start.X, start.Y, _radius, Mode: Mode, SourceX: source?.X,
            SourceY: source?.Y, Feather: Feather, Opacity: Opacity, Path: _length >= _radius * .6 ? _points : null).Clamped();
        _points.Clear();
        return result;
    }

    public int? HitTestSpot(IReadOnlyList<DustSpot> spots, UV point)
    {
        for (int i = spots.Count - 1; i >= 0; i--)
            if (DistanceToSpot(spots[i], point) <= spots[i].Radius) return i;
        return null;
    }
    public void Select(int? index) => SelectedSpotIndex = index;
    public bool DeleteSelected(List<DustSpot> spots)
    {
        if (SelectedSpotIndex is not int i || (uint)i >= spots.Count) return false;
        spots.RemoveAt(i);
        SelectedSpotIndex = null;
        return true;
    }
    public double DistanceToSpot(DustSpot spot, UV point)
    {
        if (spot.Path is not { Count: >= 2 } path) return Distance(point, (spot.X, spot.Y), (spot.X, spot.Y));
        double best = double.MaxValue;
        for (int i = 1; i < path.Count; i++) best = Math.Min(best, Distance(point, path[i - 1], path[i]));
        return best;
    }
    private double Distance(UV p, UV a, UV b)
    {
        double dx = (b.X - a.X) * _scale.X, dy = (b.Y - a.Y) * _scale.Y;
        double x = (p.X - a.X) * _scale.X, y = (p.Y - a.Y) * _scale.Y;
        double length2 = dx * dx + dy * dy;
        double t = length2 == 0 ? 0 : Math.Clamp((x * dx + y * dy) / length2, 0, 1);
        x -= t * dx; y -= t * dy;
        return Math.Sqrt(x * x + y * y);
    }
}
