using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Controls;

/// <summary>
/// Interactive tone-curve canvas for ONE channel — port of Python
/// <c>gui/curve_widget.py::_CurveCanvas</c>. Left-click empty space adds a point,
/// left-drag moves it, right-click deletes it. Points are (x,y) in [0,1] with y up.
/// The preview curve uses the same monotone PCHIP the pipeline's ApplyCurves uses,
/// so what you draw is what renders.
/// </summary>
public sealed class CurveCanvas : Control
{
    private const double Pad = 14, HitRadius = 9, CurveSamples = 256;

    // Built once and shared. Only reassigned when the hovered point actually changes, so this
    // was never the per-event leak the crop overlay had — but a Cursor still wraps a platform
    // resource freed only by its finalizer, and there is no reason to make new ones.
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);

    private static readonly IBrush COuter = new SolidColorBrush(Color.FromRgb(21, 23, 26));
    private static readonly IBrush CPlot = new SolidColorBrush(Color.FromRgb(35, 38, 42));
    private static readonly IPen PBorder = new Pen(new SolidColorBrush(Color.FromRgb(52, 55, 60)), 1);
    private static readonly IPen PGrid = new Pen(new SolidColorBrush(Color.FromRgb(46, 49, 54)), 1);
    private static readonly IPen PGridMid = new Pen(new SolidColorBrush(Color.FromRgb(58, 62, 68)), 1);

    private const double MinGap = 1e-3;
    private static readonly Pen HoverCue = new(new SolidColorBrush(Color.FromArgb(155, 225, 225, 225)), 1, DashStyle.Dash);
    private static readonly Pen SelectionRing = new(Brushes.Gold, 1.5);

    private List<Point> _points = new();
    private List<Point> _channel = new();
    private int? _dragIdx, _hoverIdx, _selectedIdx;
    private double? _hoverX;
    private float[]? _hist;
    private bool _hasEndpoints;

    public Color CurveColor { get; set; } = Colors.White;
    public Point? SelectedPoint => _selectedIdx is int index ? _points[index] : null;
    public bool SelectedPointIsEndpoint => _selectedIdx is int index && IsEndpoint(index);

    public void SetHistogram(float[]? hist) { _hist = hist; InvalidateVisual(); }

    public event EventHandler? PointsChanged;
    public event EventHandler? SelectionChanged;
    public event EventHandler? EditBegan;
    public event EventHandler? EditEnded;

    public CurveCanvas()
    {
        MinHeight = 200;
        Focusable = true;
    }

    public void SetPoints(List<Point> points, bool hasEndpoints = false)
    {
        FinishDrag();
        _channel = points;
        _points = new List<Point>(points);
        _hasEndpoints = hasEndpoints && _points.Count >= 2;
        _hoverIdx = null;
        _hoverX = null;
        Select(null);
    }

    // Materialize the editor's handles without changing the channel until an edit commits.
    private void EnsureEndpoints()
    {
        if (_hasEndpoints) return;
        AddImplicitEndpoints(_points);
        _hasEndpoints = true;
    }

    internal static void AddImplicitEndpoints(List<Point> points)
    {
        if (points.Count == 0 || points[0].X > 0) points.Insert(0, new Point(0, 0));
        if (points[^1].X < 1) points.Add(new Point(1, 1));
    }

    private bool IsEndpoint(int index) => _hasEndpoints && (index == 0 || index == _points.Count - 1);

    private void Select(int? index)
    {
        _selectedIdx = index;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    private void Changed()
    {
        _channel.Clear();
        _channel.AddRange(_points);
        PointsChanged?.Invoke(this, EventArgs.Empty);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void Reset()
    {
        bool edited = _channel.Count > 0;
        if (edited) EditBegan?.Invoke(this, EventArgs.Empty);
        _points.Clear();
        _hasEndpoints = false;
        _hoverIdx = null;
        _hoverX = null;
        Select(null);
        if (!edited) return;
        Changed();
        EditEnded?.Invoke(this, EventArgs.Empty);
    }

    // ── coordinate helpers ─────────────────────────────────────────────────────
    private Rect Plot()
    {
        double m = Pad;
        return new Rect(m, m, Math.Max(1, Bounds.Width - 2 * m), Math.Max(1, Bounds.Height - 2 * m));
    }

    private Point ToWidget(double ux, double uy)
    {
        Rect r = Plot();
        return new Point(r.Left + ux * r.Width, r.Bottom - uy * r.Height);
    }

    private Point ToUnit(Point p)
    {
        Rect r = Plot();
        double x = Math.Clamp((p.X - r.Left) / r.Width, 0.0, 1.0);
        double y = Math.Clamp((r.Bottom - p.Y) / r.Height, 0.0, 1.0);
        return new Point(x, y);
    }

    private int? Hit(Point pos)
    {
        for (int i = 0; i < _points.Count; i++)
        {
            Point wp = ToWidget(_points[i].X, _points[i].Y);
            double dx = pos.X - wp.X, dy = pos.Y - wp.Y;
            if (dx * dx + dy * dy <= HitRadius * HitRadius) return i;
        }
        return null;
    }

    // ── interaction ────────────────────────────────────────────────────────────
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (_dragIdx is not null || !properties.IsLeftButtonPressed && !properties.IsRightButtonPressed) return;

        Point position = e.GetPosition(this);
        EnsureEndpoints();
        int? hit = Hit(position);
        if (properties.IsRightButtonPressed)
        {
            if (hit is int index)
            {
                Select(index);
                RemoveSelectedPoint();
            }
            e.Handled = true;
            return;
        }

        if (!Plot().Contains(position) && hit is null) return;
        Focus();
        if (hit is int existing)
        {
            _dragIdx = existing;
            Select(existing);
            EditBegan?.Invoke(this, EventArgs.Empty);
        }
        else if (TryInsertionIndex(ToUnit(position).X, out int index))
        {
            EditBegan?.Invoke(this, EventArgs.Empty);
            _points.Insert(index, ToUnit(position));
            _dragIdx = _selectedIdx = index;
            Changed();
        }
        if (_dragIdx is not null) e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        Point position = e.GetPosition(this);
        if (_dragIdx is int index)
        {
            Point point = ClampPoint(index, ToUnit(position));
            if (point == _points[index]) return;
            _points[index] = point;
            Changed();
            return;
        }

        int? hit = Hit(position);
        double x = ToUnit(position).X;
        _hoverIdx = hit;
        _hoverX = hit is null && Plot().Contains(position) &&
                  x > (_hasEndpoints ? _points[0].X : 0) && x < (_hasEndpoints ? _points[^1].X : 1)
            ? x : null;
        Cursor = hit is not null ? HandCursor : ArrowCursor;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverIdx = null;
        _hoverX = null;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        FinishDrag();
        if (e.Pointer.Captured == this) e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        FinishDrag();
    }

    private void FinishDrag()
    {
        if (_dragIdx is null) return;
        _dragIdx = null;
        EditEnded?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _dragIdx is not null || (e.KeyModifiers & ~KeyModifiers.Shift) != 0) return;
        switch (e.Key)
        {
            case Key.OemOpenBrackets:
            case Key.OemCloseBrackets:
                EnsureEndpoints();
                int direction = e.Key == Key.OemOpenBrackets ? -1 : 1;
                int previous = _selectedIdx ?? (direction > 0 ? -1 : 0);
                Select((previous + direction + _points.Count) % _points.Count);
                break;
            case Key.Left:
            case Key.Right:
            case Key.Up:
            case Key.Down:
                Nudge(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .005 : .02);
                break;
            case Key.Delete:
            case Key.Back:
                RemoveSelectedPoint();
                break;
            case Key.Insert:
            case Key.Enter:
                AddMidpoint();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private Point ClampPoint(int index, Point point)
    {
        double min = index == 0 ? 0 : _points[index - 1].X + MinGap;
        double max = index == _points.Count - 1 ? 1 : _points[index + 1].X - MinGap;
        double x = min <= max ? Math.Clamp(point.X, min, max) : _points[index].X;
        return new Point(x, Math.Clamp(point.Y, 0, 1));
    }

    private void Nudge(Key key, double step)
    {
        EnsureEndpoints();
        int index = _selectedIdx ?? 0;
        if (_selectedIdx is null) Select(index);
        Point point = _points[index];
        var offset = key switch
        {
            Key.Left => new Vector(-step, 0),
            Key.Right => new Vector(step, 0),
            Key.Up => new Vector(0, step),
            _ => new Vector(0, -step),
        };
        Point next = ClampPoint(index, point + offset);
        if (next == point) return;
        EditBegan?.Invoke(this, EventArgs.Empty);
        _points[index] = next;
        Changed();
        EditEnded?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveSelectedPoint()
    {
        if (_dragIdx is not null || _selectedIdx is not int index) return;
        bool endpoint = IsEndpoint(index);
        Point neutral = index == 0 ? new Point(0, 0) : new Point(1, 1);
        if (endpoint && _points[index] == neutral) return;
        EditBegan?.Invoke(this, EventArgs.Empty);
        if (endpoint) _points[index] = neutral;
        else
        {
            _points.RemoveAt(index);
            _selectedIdx = Math.Min(index, _points.Count - 1);
        }
        _hoverIdx = null;
        Changed();
        EditEnded?.Invoke(this, EventArgs.Empty);
    }

    private bool TryInsertionIndex(double x, out int index)
    {
        index = _points.FindIndex(point => point.X > x);
        return index > 0 && x - _points[index - 1].X >= MinGap && _points[index].X - x >= MinGap;
    }

    private void AddMidpoint()
    {
        if (_selectedIdx is int selected && !IsEndpoint(selected)) return;
        EnsureEndpoints();
        int widestLeft = 0;
        for (int i = 1; i < _points.Count - 1; i++)
            if (_points[i + 1].X - _points[i].X > _points[widestLeft + 1].X - _points[widestLeft].X)
                widestLeft = i;
        int index = widestLeft + 1;
        double x = (_points[widestLeft].X + _points[index].X) / 2;
        if (x - _points[widestLeft].X < MinGap) return;
        var evaluate = CurveEvaluator();
        EditBegan?.Invoke(this, EventArgs.Empty);
        _points.Insert(index, new Point(x, evaluate(x)));
        _selectedIdx = index;
        Changed();
        EditEnded?.Invoke(this, EventArgs.Empty);
    }

    // ── rendering ──────────────────────────────────────────────────────────────
    public override void Render(DrawingContext ctx)
    {
        Rect r = Plot();
        ctx.FillRectangle(COuter, new Rect(0, 0, Bounds.Width, Bounds.Height));
        ctx.DrawRectangle(CPlot, null, r, 4, 4);

        // Histogram backdrop (behind grid), filled silhouette.
        if (_hist is { Length: > 1 } h)
        {
            var histGeo = new StreamGeometry();
            using (var gc = histGeo.Open())
            {
                gc.BeginFigure(new Point(r.Left, r.Bottom), true);
                for (int i = 0; i < h.Length; i++)
                {
                    double x = r.Left + (double)i / (h.Length - 1) * r.Width;
                    double y = r.Bottom - Math.Clamp(h[i], 0.0, 1.0) * r.Height * 0.92;
                    gc.LineTo(new Point(x, y));
                }
                gc.LineTo(new Point(r.Right, r.Bottom));
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(new SolidColorBrush(Color.FromRgb(140, 146, 152), 0.22), null, histGeo);
        }

        // Grid (quarter divisions, brighter centre cross).
        for (int i = 1; i < 4; i++)
        {
            double frac = i / 4.0;
            IPen pen = i == 2 ? PGridMid : PGrid;
            double x = r.Left + frac * r.Width, y = r.Top + frac * r.Height;
            ctx.DrawLine(pen, new Point(x, r.Top), new Point(x, r.Bottom));
            ctx.DrawLine(pen, new Point(r.Left, y), new Point(r.Right, y));
        }

        // Identity diagonal (dashed).
        var diagPen = new Pen(new SolidColorBrush(Color.FromRgb(90, 95, 102)), 1)
        { DashStyle = new DashStyle(new double[] { 4, 4 }, 0) };
        ctx.DrawLine(diagPen, ToWidget(0, 0), ToWidget(1, 1));

        // Curve (glow underlay + crisp stroke).
        var evaluate = CurveEvaluator();
        var geo = BuildCurveGeometry(evaluate);
        var glow = new Pen(new SolidColorBrush(CurveColor, 0.18), 5);
        var stroke = new Pen(new SolidColorBrush(CurveColor), 1.8);
        ctx.DrawGeometry(null, glow, geo);
        ctx.DrawGeometry(null, stroke, geo);

        if (_dragIdx is null && _hoverX is double hoverX)
            ctx.DrawEllipse(null, HoverCue, ToWidget(hoverX, evaluate(hoverX)), 5, 5);

        // Control points (ring; hover/drag emphasis).
        var ringFill = CPlot;
        var chanBrush = new SolidColorBrush(CurveColor);
        var innerPen = new Pen(new SolidColorBrush(Color.FromRgb(20, 22, 24)), 1.5);
        // The two ends are drawn as squares so they read as what they are — the black and white
        // points, which behave differently from the round interior points (they are pinned to
        // their edge and cannot be deleted).
        for (int i = 0; i < _points.Count; i++)
        {
            Point wp = ToWidget(_points[i].X, _points[i].Y);
            bool active = i == _dragIdx || i == _hoverIdx;
            bool end = IsEndpoint(i);
            if (i == _selectedIdx) ctx.DrawEllipse(null, SelectionRing, wp, 9, 9);

            if (end)
            {
                double s = active ? 5.5 : 4.5;
                var box = new Rect(wp.X - s, wp.Y - s, s * 2, s * 2);
                if (active)
                {
                    ctx.DrawEllipse(new SolidColorBrush(CurveColor, 0.24), null, wp, 9, 9);
                    ctx.DrawRectangle(chanBrush, innerPen, box, 1.5, 1.5);
                }
                else ctx.DrawRectangle(ringFill, new Pen(chanBrush, 2), box, 1.5, 1.5);
                continue;
            }

            if (active)
            {
                ctx.DrawEllipse(new SolidColorBrush(CurveColor, 0.24), null, wp, 9, 9);
                ctx.DrawEllipse(chanBrush, innerPen, wp, 5.5, 5.5);
            }
            else
            {
                ctx.DrawEllipse(ringFill, new Pen(chanBrush, 2), wp, 4.5, 4.5);
            }
        }

        ctx.DrawRectangle(null, PBorder, r, 4, 4);
    }

    private Func<double, double> CurveEvaluator()
    {
        var knots = _points.OrderBy(point => point.X).ToList();
        if (!_hasEndpoints) AddImplicitEndpoints(knots);
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var point in knots)
        {
            if (xs.Count > 0 && point.X <= xs[^1] + 1e-6) continue;
            xs.Add(point.X);
            ys.Add(point.Y);
        }
        if (xs.Count < 2) return x => x;
        var pchip = new Pchip(xs.ToArray(), ys.ToArray());
        return x => Math.Clamp(x <= xs[0] ? ys[0] : x >= xs[^1] ? ys[^1] : pchip.Eval(x), 0, 1);
    }

    private StreamGeometry BuildCurveGeometry(Func<double, double> evaluate)
    {
        var geometry = new StreamGeometry();
        using var figure = geometry.Open();
        figure.BeginFigure(ToWidget(0, evaluate(0)), false);
        for (int i = 1; i < CurveSamples; i++)
        {
            double x = (double)i / (CurveSamples - 1);
            figure.LineTo(ToWidget(x, evaluate(x)));
        }
        figure.EndFigure(false);
        return geometry;
    }
}
