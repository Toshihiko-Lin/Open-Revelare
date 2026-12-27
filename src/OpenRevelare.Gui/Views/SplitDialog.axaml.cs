using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

/// <summary>
/// Confirm how each scanned strip is cut into frames, before the roll reaches the main window.
///
/// The import runs this to completion first and hands the main window a finished frame list, so
/// there is never a half-split roll to reason about downstream.
///
/// Editing is done on DIVIDERS, not on four-cornered boxes, because that matches both the film
/// and the failure mode. Frames on a strip share their edges and are evenly pitched, so one
/// number per boundary describes the whole strip and makes overlaps and gaps unrepresentable.
/// And detection, when it is wrong, is wrong by a divider — it reports one frame as two when a
/// blown highlight inside the picture reads like bare film base. That costs one double-click
/// here; the same fix on independent boxes would mean editing two of them in agreement.
/// </summary>
public partial class SplitDialog : Window
{
    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor SizeNsCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor SizeWeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    public ObservableCollection<StripPlan> Plans { get; } = new();

    /// <summary>Confirmed plans; null while the dialog is open or if it was cancelled.</summary>
    public IReadOnlyList<StripPlan>? Result { get; private set; }

    /// <summary>
    /// Slack the region decode keeps around each frame, as a fraction of the frame's own size on
    /// every side. Read by the caller after the dialog closes.
    ///
    /// It belongs to this dialog because it belongs to the SPLIT: it is the answer to "how sure am
    /// I about these dividers", which is exactly the question the user is answering on this screen
    /// and nowhere else. Decided here, it is also decided BEFORE the decode that consumes it, so
    /// no frame is ever decoded against a margin the user has already changed their mind about.
    ///
    /// One value for the whole import rather than per strip: the dividers a user distrusts are the
    /// ones the detector guessed on, and that is a property of the batch (a low-contrast roll, a
    /// scanner that leaves bright bands) far more often than of one strip among them.
    /// </summary>
    /// <remarks>Deliberately NOT called Margin: <see cref="Layoutable.Margin"/> already means the
    /// control's own layout inset, and shadowing it would be resolvable from XAML.</remarks>
    public double SplitMargin => MarginSlider.Value;

    private StripPlan? _current;
    private readonly StripSource? _source;
    private int _selected;
    private bool _busy, _syncing;
    private Rect _imageRect;    // where the preview is drawn inside the stage

    // ── view state ────────────────────────────────────────────────────────────────
    //
    // The view turn and zoom are independent of per-frame output orientation. Dividers
    // live on the straightened grid, with all pointer input mapped back through FromStage.

    /// <summary>Quarter-turns applied to the PREVIEW for viewing, 0–3 clockwise.</summary>
    private int _quarterTurns;

    /// <summary>Zoom factor on top of the fit-to-stage scale. 1 = fit.</summary>
    private double _zoom = 1.0;

    /// <summary>Pan offset in stage pixels, applied after zoom.</summary>
    private Point _pan;

    private enum Gesture { Idle, Pressed, Dragging, Panning }
    private Gesture _gesture;
    private IPointer? _pointer;
    private Point _press, _panStart;
    private GeometrySnapshot? _beforeDrag;
    private readonly SplitDialogOverlay _overlay = new() { IsHitTestVisible = false, UseLayoutRounding = false };
    private readonly SplitLoupe _loupe = new();
    private readonly RotateTransform _rotation = new(), _tilt = new();
    private readonly TranslateTransform _translation = new();
    private readonly ScaleTransform _scale = new();

    private const double MinZoom = 1.0, MaxZoom = 8.0;

    /// <summary>True when the preview is shown turned a quarter or three-quarters, so the stage's
    /// width corresponds to the image's height.</summary>
    private bool Swapped => (_quarterTurns & 1) != 0;

    /// <summary>
    /// What a drag is moving. The strip's four outer edges are grabbable as well as the interior
    /// dividers — they are ordinary measurements that detection can get wrong, and until they were
    /// draggable a box clipping the photograph was simply unfixable here.
    /// </summary>
    private enum Grab
    {
        None,
        Divider,    // interior boundary, _dragIndex says which
        FirstEnd,   // the strip's start along its length
        LastEnd,    // the strip's end along its length
        SideLo,     // the frames' shared low side edge, across the strip
        SideHi,     // ... and the high one
    }

    private Grab _grab = Grab.None;
    private int _dragIndex = -1;

    public SplitDialog()
    {
        InitializeComponent();
        Scene.Children.Add(_overlay);
        Stage.Children.Add(_loupe);
        Scene.RenderTransformOrigin = RelativePoint.Center;
        Scene.RenderTransform = new TransformGroup { Children = { _scale, _rotation, _translation } };
        StripImage.RenderTransformOrigin = RelativePoint.Center;
        StripImage.RenderTransform = _tilt;
        AddHandler(KeyDownEvent, OnWorkbenchKey, RoutingStrategies.Tunnel);
        PaneGrip.Attach(SplitQueueSplitter, Dock.Left, () => Queue.Width, value =>
        {
            Settings.Current.SplitQueueWidth = value;
            UpdateWorkspace();
        });
        PaneGrip.Attach(SplitInspectorSplitter, Dock.Right, () => Workspace.ColumnDefinitions[4].ActualWidth, value =>
        {
            Settings.Current.SplitInspectorWidth = value;
            UpdateWorkspace();
        });
        SizeChanged += (_, _) => UpdateWorkspace();
        UpdateWorkspace();
        FileList.ItemsSource = Plans;
        FormatBox.ItemsSource = new[] { Loc.T("自动"), "135 (3:2)", Loc.T("135 半格"),
            "120 (645)", "120 (6×6)", "120 (6×7)", "120 (6×9)", "120 (6×12)", "120 (6×17)" };
        TiltSlider.PropertyChanged += (_, e) =>
        {
            if (!_syncing && e.Property == RangeBase.ValueProperty && _current is { } plan)
            {
                plan.TiltAngle = Math.Round(TiltSlider.Value, 1);
                Redraw();
            }
        };
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        UpdateMarginLabel();
        // The preview is letterboxed into the stage, so the layout has to be redone whenever
        // the stage resizes — including the first time it is measured, which happens after
        // the constructor and would otherwise leave the canvas empty until the first click.
        Stage.PropertyChanged += (_, ev) =>
        {
            if (ev.Property == BoundsProperty) Redraw();
        };
    }

    public SplitDialog(IEnumerable<StripPlan> plans) : this()
    {
        Populate(plans);
        var engine = new OpenRevelare.ColorManagement.LittleCmsEngine();
        _source = new StripSource(ColorPipelineVersion.ManagedV2, engine, TiffInputAssumption.Unspecified);
        Closed += (_, _) => engine.Dispose();
    }

    private void Populate(IEnumerable<StripPlan> plans)
    {
        foreach (StripPlan p in plans) Plans.Add(p);
        if (Plans.Count > 0) FileList.SelectedIndex = 0;
        UpdateTotal();
    }

    internal SplitDialog(IEnumerable<StripPlan> plans, StripSource source, bool isReSplit, double margin = .15)
        : this()
    {
        _source = source;
        Populate(plans);
        MarginSlider.Value = margin;
        if (!isReSplit) return;
        AcceptBtn.Content = Loc.T("应用分割");
        CancelBtn.Content = Loc.T("取消");
    }

    private void OnFileSelected(object? sender, SelectionChangedEventArgs e)
    {
        EndGesture(cancel: true);
        _current = FileList.SelectedItem as StripPlan;
        _selected = 0;
        _syncing = true;
        (_current?.Skipped == true ? SkipChk : CutChoice).IsChecked = true;
        TiltSlider.Value = _current?.TiltAngle ?? 0;
        AutoTilt.IsChecked = _current?.EstimateTilt ?? false;
        FormatBox.SelectedIndex = (int)(_current?.Format ?? StripFormatPreset.Auto);
        _syncing = false;
        AfterEdit();
    }

    // ── editing ───────────────────────────────────────────────────────────────────

    private void OnFewerClick(object? sender, RoutedEventArgs e) => Step(-1);
    private void OnMoreClick(object? sender, RoutedEventArgs e) => Step(+1);

    private void Step(int delta)
    {
        if (_current is null || _current.Skipped) return;
        Remember(new GeometrySnapshot(_current).Restore);
        _current.SetFrameCount(_current.FrameCount + delta);
        AfterEdit();
    }

    private void OnSkipToggled(object? sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var plan = _current;
        bool old = plan.Skipped;
        if (old == (SkipChk.IsChecked == true)) return;
        Remember(() => plan.Skipped = old);
        plan.Skipped = !old;
        AfterEdit();
    }

    private void OnSkipAllClick(object? sender, RoutedEventArgs e)
    {
        var affected = Plans.Where(p => !p.Skipped).ToArray();
        if (affected.Length == 0) return;
        Remember(() => { foreach (var p in affected) p.Skipped = false; });
        foreach (var p in affected) p.Skipped = true;
        SkipChk.IsChecked = true;
        AfterEdit();
    }

    // Keep bitmap references on their original plans. A drag only needs the affected coordinates.
    private sealed class GeometrySnapshot(StripPlan plan)
    {
        private readonly double[] _edges = plan.Edges.ToArray();
        private readonly int[] _turns = plan.FrameQuarterTurns.ToArray();
        private readonly double _low = plan.CrossLo, _high = plan.CrossHi;

        public void Restore()
        {
            plan.CrossLo = _low;
            plan.CrossHi = _high;
            plan.Edges.Clear();
            plan.Edges.AddRange(_edges);
            plan.FrameQuarterTurns.Clear();
            plan.FrameQuarterTurns.AddRange(_turns);
        }
    }

    private readonly List<(Action Restore, StripPlan? Current, int Frame)> _history = new();

    private void Remember(Action restore)
    {
        if (_history.Count == 50) _history.RemoveAt(0);
        _history.Add((restore, _current, _selected));
        UndoBtn.IsEnabled = true;
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e) => Undo();

    private void Undo()
    {
        if (_history.Count == 0 || _busy) return;
        var step = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        UndoBtn.IsEnabled = _history.Count > 0;
        // Rebind once after restoration, including the queue's computed frame counts.
        FileList.ItemsSource = null;
        step.Restore();
        FileList.ItemsSource = Plans;
        FileList.SelectedItem = step.Current;
        _selected = step.Frame;
        AfterEdit();
    }

    private void RememberQueue()
    {
        var previous = Plans.ToArray();
        Remember(() =>
        {
            Plans.Clear();
            foreach (var plan in previous) Plans.Add(plan);
        });
    }

    private void OnQueueToggle(object? sender, RoutedEventArgs e)
    {
        _compact = !_compact;
        UpdateWorkspace();
    }

    private bool _compact, _narrow;
    private void UpdateWorkspace()
    {
        double width = Bounds.Width > 0 ? Bounds.Width : Width;
        bool narrow = width < 1040;
        if (_narrow != narrow) _compact = _narrow = narrow;
        Queue.Classes.Set("compact", _compact);
        SplitQueueSplitter.IsVisible = Queue.IsVisible && !_compact;
        double inset = narrow ? 8 : 18;
        double gap = narrow ? 6 : 12;
        Workbench.Margin = new Thickness(inset, 18);
        PreviewPane.Margin = new Thickness(gap, 0);
        double available = width - 2 * (inset + gap) - 360 - SplitInspectorSplitter.Width
            - (SplitQueueSplitter.IsVisible ? SplitQueueSplitter.Width : 0);
        Queue.Width = _compact ? 48 : Math.Min(Settings.Current.SplitQueueWidth ?? 164, available - 220);
        double inspector = Math.Min(Settings.Current.SplitInspectorWidth ?? 256, available - (Queue.IsVisible ? Queue.Width : 0));
        Workspace.ColumnDefinitions[4].Width = new GridLength(inspector);
    }

    private void UpdatePan()
    {
        _translation.X = _pan.X;
        _translation.Y = _pan.Y;
    }

    internal static double HitTolerance(double zoom, double adjacentWidth, bool delete = false) =>
        Math.Min((delete ? 13 : 11) / zoom, adjacentWidth * .45);

    private (Grab What, int Index) HitTest(Point pt, bool delete = false)
    {
        if (_current is not { Skipped: false } plan || _imageRect.Width <= 0) return (Grab.None, -1);
        double along = plan.Vertical ? pt.Y - _imageRect.Y : pt.X - _imageRect.X;
        double cross = plan.Vertical ? pt.X - _imageRect.X : pt.Y - _imageRect.Y;
        double length = plan.Vertical ? _imageRect.Height : _imageRect.Width;
        double width = plan.Vertical ? _imageRect.Width : _imageRect.Height;
        var edges = plan.Edges;
        if (cross >= plan.CrossLo * width && cross <= plan.CrossHi * width)
        {
            for (int i = 0; i < edges.Count; i++)
            {
                double left = i > 0 ? edges[i] - edges[i - 1] : 1;
                double right = i + 1 < edges.Count ? edges[i + 1] - edges[i] : 1;
                if (Math.Abs(along - edges[i] * length) > HitTolerance(_zoom, length * Math.Min(left, right), delete))
                    continue;
                if (i == 0) return (Grab.FirstEnd, i);
                if (i == edges.Count - 1) return (Grab.LastEnd, i);
                return (Grab.Divider, i);
            }
        }
        if (along >= edges[0] * length && along <= edges[^1] * length)
        {
            double tolerance = HitTolerance(_zoom, (plan.CrossHi - plan.CrossLo) * width);
            if (Math.Abs(cross - plan.CrossLo * width) <= tolerance) return (Grab.SideLo, -1);
            if (Math.Abs(cross - plan.CrossHi * width) <= tolerance) return (Grab.SideHi, -1);
        }
        return (Grab.None, -1);
    }

    private bool InsideStrip(Point pt) => _current is { Skipped: false } p && _imageRect.Contains(pt)
        && ToCross(pt) >= p.CrossLo && ToCross(pt) <= p.CrossHi
        && ToNormalised(pt) >= p.Edges[0] && ToNormalised(pt) <= p.Edges[^1];

    private void OnStagePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_current is null || _imageRect.Width <= 0 || _gesture != Gesture.Idle ||
            e.GetCurrentPoint(Stage).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        e.Handled = true;
        Stage.Focus();
        _press = e.GetPosition(Stage);
        Point pt = FromStage(_press);
        if (e.ClickCount == 2 && !_current.Skipped)
        {
            if (!InsideStrip(pt)) return;
            var (hit, index) = HitTest(pt, delete: true);
            if (hit == Grab.Divider) DeleteDivider(index);
            else if (hit == Grab.None)
            {
                var before = new GeometrySnapshot(_current);
                int count = _current.FrameCount;
                _current.AddDivider(ToNormalised(pt));
                if (_current.FrameCount == count) return;
                Remember(before.Restore);
                _selected = _current.Edges.IndexOf(ToNormalised(pt)) - 1;
                AfterEdit();
            }
            return;
        }
        (_grab, _dragIndex) = HitTest(pt);
        _gesture = Gesture.Pressed;
        _panStart = _pan;
        _pointer = e.Pointer;
        e.Pointer.Capture(Stage);
    }

    private void OnStageMoved(object? sender, PointerEventArgs e)
    {
        if (_current is null || (_pointer is not null && e.Pointer != _pointer)) return;
        Point raw = e.GetPosition(Stage);
        Point pt = FromStage(raw);
        if (_gesture == Gesture.Idle)
        {
            bool alongY = _current.Vertical ^ Swapped;
            Stage.Cursor = HitTest(pt).What switch
            {
                Grab.None => _zoom > MinZoom ? HandCursor : ArrowCursor,
                Grab.SideLo or Grab.SideHi => alongY ? SizeWeCursor : SizeNsCursor,
                _ => alongY ? SizeNsCursor : SizeWeCursor,
            };
            return;
        }
        Vector delta = raw - _press;
        if (_gesture == Gesture.Pressed)
        {
            if (delta.Length < 4) return;
            _gesture = _grab == Grab.None ? Gesture.Panning : Gesture.Dragging;
            if (_gesture == Gesture.Dragging) _beforeDrag = new GeometrySnapshot(_current);
        }
        if (_gesture == Gesture.Panning)
        {
            _pan = _panStart + delta;
            ClampPan();
            UpdatePan();
            return;
        }

        double position;
        switch (_grab)
        {
            case Grab.Divider:
                _current.MoveDivider(_dragIndex, ToNormalised(pt));
                position = _current.Edges[_dragIndex];
                break;
            case Grab.FirstEnd or Grab.LastEnd:
                _current.MoveEnd(_grab == Grab.LastEnd, ToNormalised(pt));
                position = _current.Edges[_dragIndex];
                break;
            default:
                _current.MoveSide(_grab == Grab.SideHi, ToCross(pt));
                position = _grab == Grab.SideHi ? _current.CrossHi : _current.CrossLo;
                break;
        }
        _overlay.InvalidateVisual();
        if (_current.Preview is { } image)
        {
            bool alongX = _current.Vertical == (_grab is Grab.SideLo or Grab.SideHi);
            Point sample = alongX ? new(_imageRect.X + position * _imageRect.Width, pt.Y)
                : new(pt.X, _imageRect.Y + position * _imageRect.Height);
            _loupe.ShowAt(raw, Stage.Bounds.Size, image, _imageRect, sample, _zoom, _quarterTurns, _current.TiltAngle, position);
        }
    }

    private void OnStageReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        e.Handled = true;
        EndGesture(cancel: false);
    }

    private void OnStageCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _pointer) EndGesture(cancel: true);
    }

    private void EndGesture(bool cancel)
    {
        if (_gesture == Gesture.Idle) return;
        if (cancel)
        {
            _beforeDrag?.Restore();
            _pan = _panStart;
        }
        else if (_beforeDrag is { } before)
        {
            Remember(before.Restore);
            if (_grab == Grab.Divider) _selected = _dragIndex - 1;
        }
        else if (_gesture == Gesture.Pressed && _current is { } p && InsideStrip(FromStage(_press)))
        {
            double pos = ToNormalised(FromStage(_press));
            _selected = _grab switch
            {
                Grab.Divider => _dragIndex - 1,
                Grab.LastEnd => p.FrameCount - 1,
                _ => p.Edges.FindIndex(x => x > pos) - 1,
            };
        }
        _gesture = Gesture.Idle;
        _beforeDrag = null;
        _grab = Grab.None;
        _loupe.IsVisible = false;
        var pointer = _pointer;
        _pointer = null;
        if (pointer?.Captured == Stage) pointer.Capture(null);
        Stage.Cursor = ArrowCursor;
        AfterEdit();
    }

    private void DeleteDivider(int index)
    {
        if (_current is not { Skipped: false } p || index <= 0 || index >= p.FrameCount) return;
        Remember(new GeometrySnapshot(p).Restore);
        p.RemoveDividerNear(p.Edges[index]);
        _selected = index - 1;
        AfterEdit();
    }

    private void OnWorkbenchKey(object? sender, KeyEventArgs e)
    {
        if (_busy || _current is not { } p) return;
        if (e.Key == Key.Escape && _gesture != Gesture.Idle)
        {
            e.Handled = true;
            EndGesture(cancel: true);
            return;
        }
        if (e.Key == Key.Z && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            if (_gesture != Gesture.Idle) EndGesture(cancel: true);
            else Undo();
            return;
        }
        if (!Stage.IsFocused || _gesture != Gesture.Idle) return;
        int divider = Math.Min(_selected + 1, p.FrameCount - 1);
        switch (e.Key)
        {
            case Key.Add or Key.OemPlus: SetZoom(_zoom * 1.25, null); break;
            case Key.Subtract or Key.OemMinus: SetZoom(_zoom / 1.25, null); break;
            case Key.D0 or Key.NumPad0: OnZoomResetClick(sender, e); break;
            case Key.Delete when !p.Skipped: DeleteDivider(divider); break;
            case Key.Left or Key.Right when !p.Skipped:
                int step = e.Key == Key.Left ? -1 : 1;
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                    _selected = Math.Clamp(_selected + step, 0, p.FrameCount - 1);
                else if (divider > 0 && _imageRect.Width > 0)
                {
                    Remember(new GeometrySnapshot(p).Restore);
                    double length = p.Vertical ? _imageRect.Height : _imageRect.Width;
                    p.MoveDivider(divider, p.Edges[divider] + step / (_zoom * length));
                }
                Redraw();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private double ToCross(Point pt)
    {
        if (_current is null || _imageRect.Width <= 0) return 0;
        return _current.Vertical
            ? Math.Clamp((pt.X - _imageRect.X) / _imageRect.Width, 0, 1)
            : Math.Clamp((pt.Y - _imageRect.Y) / _imageRect.Height, 0, 1);
    }

    private void AfterEdit()
    {
        Redraw();
        UpdateTotal();
    }

    // ── geometry ──────────────────────────────────────────────────────────────────

    /// <summary>Pointer position → position along the strip, in [0,1] of the source image.</summary>
    private double ToNormalised(Point pt)
    {
        if (_current is null || _imageRect.Width <= 0) return 0;
        return _current.Vertical
            ? Math.Clamp((pt.Y - _imageRect.Y) / _imageRect.Height, 0, 1)
            : Math.Clamp((pt.X - _imageRect.X) / _imageRect.Width, 0, 1);
    }

    // ── view transform ────────────────────────────────────────────────────────────

    /// <summary>
    /// Centre of the drawn picture on the stage. Rotation turns about this point, so a quarter
    /// turn keeps whatever the user was looking at in the middle instead of swinging it off the
    /// canvas.
    /// </summary>
    private Point StageCentre => new(Stage.Bounds.Width / 2 + _pan.X, Stage.Bounds.Height / 2 + _pan.Y);

    /// <summary>
    /// Map a point from unrotated image-layout space (the space <see cref="_imageRect"/> and every
    /// overlay is computed in) to where it actually lands on the stage.
    /// </summary>
    private Point ToStage(Point p)
    {
        // Offset from the unrotated layout's centre, scaled, turned, then re-centred.
        double cx = Stage.Bounds.Width / 2, cy = Stage.Bounds.Height / 2;
        double dx = (p.X - cx) * _zoom, dy = (p.Y - cy) * _zoom;
        var (rx, ry) = Turn(dx, dy, _quarterTurns);
        return new Point(StageCentre.X + rx, StageCentre.Y + ry);
    }

    /// <summary>Inverse of <see cref="ToStage"/>: stage pixels back to layout space, which is what
    /// all the hit-testing and the normalised conversions expect.</summary>
    private Point FromStage(Point p)
    {
        double dx = p.X - StageCentre.X, dy = p.Y - StageCentre.Y;
        // Undo the turn by turning the rest of the way round.
        var (rx, ry) = Turn(dx, dy, (4 - (_quarterTurns & 3)) & 3);
        double cx = Stage.Bounds.Width / 2, cy = Stage.Bounds.Height / 2;
        return new Point(cx + rx / _zoom, cy + ry / _zoom);
    }

    /// <summary>Rotate an offset by <paramref name="turns"/> quarter-turns clockwise.</summary>
    private static (double X, double Y) Turn(double x, double y, int turns) => (turns & 3) switch
    {
        1 => (-y, x),
        2 => (-x, -y),
        3 => (y, -x),
        _ => (x, y),
    };

    // ── view controls ─────────────────────────────────────────────────────────────

    private void OnRotateLeftClick(object? sender, RoutedEventArgs e) => Rotate(-1);
    private void OnRotateRightClick(object? sender, RoutedEventArgs e) => Rotate(+1);

    private void Rotate(int delta)
    {
        _quarterTurns = (_quarterTurns + delta + 4) & 3;
        // Pan is in stage pixels and means nothing once the picture turns under it; recentring is
        // both simpler to reason about and what the user expects from a rotate button.
        _pan = default;
        Redraw();
    }

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25, null);
    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25, null);

    /// <summary>Back to fit-and-unrotated — the state the dialog opens in.</summary>
    private void OnZoomResetClick(object? sender, RoutedEventArgs e)
    {
        _zoom = 1.0;
        _pan = default;
        _quarterTurns = 0;
        UpdateZoomLabel();
        Redraw();
    }

    /// <summary>
    /// Change zoom, optionally keeping <paramref name="anchor"/> (a stage point) over the same
    /// part of the picture — what makes wheel-zoom feel like it is zooming where you point rather
    /// than always at the middle.
    /// </summary>
    private void SetZoom(double target, Point? anchor)
    {
        double next = Math.Clamp(target, MinZoom, MaxZoom);
        if (Math.Abs(next - _zoom) < 1e-9) return;

        if (anchor is { } a)
        {
            // Keep the layout point under the anchor fixed: solve for the pan that maps it back
            // to the same stage position at the new zoom.
            Point before = FromStage(a);
            _zoom = next;
            Point after = ToStage(before);
            _pan = new Point(_pan.X + (a.X - after.X), _pan.Y + (a.Y - after.Y));
        }
        else _zoom = next;

        if (_zoom <= MinZoom + 1e-9) _pan = default;   // fit again: nothing to pan to
        else ClampPan();
        Redraw();
        UpdateZoomLabel();
    }

    /// <summary>
    /// Keep the picture over the viewer.
    ///
    /// Pan is otherwise unbounded, so the strip can be dragged clean off the grey area and left
    /// as an empty canvas with no way back except 复位. The picture is allowed to move only as
    /// far as its own overhang — the part currently outside the stage — so at fit it cannot move
    /// at all and at 8× it can reach every corner, but never past them.
    /// </summary>
    private void ClampPan()
    {
        if (_imageRect.Width <= 0) return;

        // The drawn picture's half-size on each stage axis, after zoom and any quarter turn.
        double halfW = _imageRect.Width * _zoom / 2, halfH = _imageRect.Height * _zoom / 2;
        if (Swapped) (halfW, halfH) = (halfH, halfW);

        // Slack = how far the picture sticks out past the stage on each side. Negative (picture
        // smaller than the stage) means it should stay centred.
        double slackX = Math.Max(0, halfW - Stage.Bounds.Width / 2);
        double slackY = Math.Max(0, halfH - Stage.Bounds.Height / 2);
        _pan = new Point(Math.Clamp(_pan.X, -slackX, slackX), Math.Clamp(_pan.Y, -slackY, slackY));
    }

    private void OnStageWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_current is null || _gesture != Gesture.Idle) return;
        SetZoom(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), e.GetPosition(Stage));
        e.Handled = true;
    }

    private void UpdateZoomLabel() => ZoomLbl.Text = _zoom == MinZoom ? Loc.T("适应窗口") : $"{_zoom:F2}×";

    // ── drawing ───────────────────────────────────────────────────────────────────

    private void Redraw()
    {
        if (Scene is null) return;
        Scene.IsVisible = _current?.Preview is not null;
        _imageRect = default;
        if (_current is null) { UpdateCountLabel(); return; }

        _selected = Math.Clamp(_selected, 0, _current.FrameCount - 1);
        SelectionLbl.Text = Loc.F($"当前画格 #{_selected + 1}");
        Angle.Text = _current.Skipped ? "—" : $"{_current.FrameQuarterTurns[_selected] * 90}°";
        OrientationRow.IsVisible = !_current.Skipped;
        TiltLbl.Text = $"{_current.TiltAngle:F1}°";
        Bitmap? bmp = _current.Preview;
        double stageW = Stage.Bounds.Width, stageH = Stage.Bounds.Height;
        if (bmp is null || stageW <= 1 || stageH <= 1) { UpdateCountLabel(); return; }

        // Letterbox the preview into the stage, preserving aspect.
        //
        // Fitted against the stage's axes as the ROTATED picture will use them: a quarter turn
        // swaps which stage dimension bounds which image dimension, and fitting against the
        // unswapped pair would size a turned strip to the wrong axis and let it run off the
        // canvas. Everything after this stays in unrotated layout space — the turn itself is a
        // RenderTransform applied below, so no overlay has to know about it.
        double fitW = Swapped ? stageH : stageW, fitH = Swapped ? stageW : stageH;
        double scale = Math.Min(fitW / bmp.PixelSize.Width, fitH / bmp.PixelSize.Height);
        double w = bmp.PixelSize.Width * scale, h = bmp.PixelSize.Height * scale;
        _imageRect = new Rect((stageW - w) / 2, (stageH - h) / 2, w, h);

        Scene.Width = _overlay.Width = stageW;
        Scene.Height = _overlay.Height = stageH;
        _scale.ScaleX = _scale.ScaleY = _zoom;
        _rotation.Angle = _quarterTurns * 90;
        ClampPan();
        UpdatePan();
        ImageClip.Width = w;
        ImageClip.Height = h;
        Canvas.SetLeft(ImageClip, _imageRect.X);
        Canvas.SetTop(ImageClip, _imageRect.Y);
        StripImage.Source = bmp;
        _tilt.Angle = _current.Skipped ? 0 : _current.TiltAngle;
        _overlay.IsVisible = !_current.Skipped;
        if (_current.Skipped)
        {
            HintLbl.Text = Loc.T("这条整张导入，不分割。");
            UpdateCountLabel();
            return;
        }

        _overlay.Update(_current, _imageRect, SplitMargin, _selected, _quarterTurns, _zoom);

        HintLbl.Text = _current.IsFallback
            ? Loc.T("未识别到画格边界，已等分。请手动调整分隔线。")
            : Loc.F($"识别到 {_current.FrameCount} 格。");
        UpdateCountLabel();
    }

    private void OnMarginChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // Slider raises PropertyChanged for everything it owns; only Value matters here.
        if (e.Property != RangeBase.ValueProperty) return;
        UpdateMarginLabel();
        Redraw();     // the dashed band follows the number
    }

    /// <summary>
    /// State the cost, not just the setting.
    ///
    /// The margin is a trade — every extra bit of room to drag into is preview resolution the frame
    /// does not get, at exactly 1/(1+2m) of an exact cut. A bare "0.15" hides that; the percentage
    /// is what lets someone choose, and it is why 0 reads as a complete answer rather than as off.
    /// </summary>
    private void UpdateMarginLabel()
    {
        double m = MarginSlider.Value;
        MarginLbl.Text = $"{m * 100:F0}%";
        MarginHintLbl.Text = m <= 0.0005
            ? Loc.T("精确切：预览最清晰，但裁切时无法把边往外拉")
            : Loc.F($"裁切时每边可外扩 {m * 100:F0}%，预览分辨率为精确切的 {100.0 / (1 + 2 * m):F0}%");
    }

    private void UpdateCountLabel() => CountLbl.Text = _current is null ? "—" : _current.FrameCount.ToString();

    private void UpdateTotal()
    {
        Queue.IsVisible = Plans.Count > 1;
        UpdateWorkspace();
        int targets = _current is null ? 0 : StripWorkbenchActions.LayoutTargets(_current, Plans).Count();
        ApplyBtn.IsVisible = Queue.IsVisible && _current is { Skipped: false };
        ApplyBtn.IsEnabled = targets > 0;
        ApplyLabel.Text = targets == 1 ? Loc.T("应用布局到其余 1 条同向长条") : Loc.F($"应用布局到其余 {targets} 条同向长条");
        ExportBtn.IsEnabled = Plans.Any(p => !p.Skipped);
        int frames = Plans.Sum(p => p.FrameCount);
        TotalLbl.Text = Loc.F($"共 {Plans.Count} 条 → {frames} 帧");
        // The list shows each plan's count, and those change as the user edits.
        FileList.InvalidateVisual();
    }

    private void OnPriorChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && _current is { } plan && FormatBox.SelectedIndex >= 0)
            plan.Format = (StripFormatPreset)FormatBox.SelectedIndex;
    }

    private void OnAutoTiltClick(object? sender, RoutedEventArgs e)
    {
        if (_current is { } plan) plan.EstimateTilt = AutoTilt.IsChecked == true;
    }

    private void OnResetTiltClick(object? sender, RoutedEventArgs e)
    {
        TiltSlider.Value = 0;
        if (_current is { } plan) plan.TiltAngle = 0;
        Redraw();
    }

    private void OnFrameLeftClick(object? sender, RoutedEventArgs e) => RotateFrame(-1);
    private void OnFrameRightClick(object? sender, RoutedEventArgs e) => RotateFrame(1);
    private void RotateFrame(int delta)
    {
        _current?.RotateFrameQuarterTurns(_selected, delta);
        Redraw();
    }

    private void OnOrientStripClick(object? sender, RoutedEventArgs e)
    {
        if (_current is not { Skipped: false } plan) return;
        plan.ApplyOrientationToAllFrames(plan.FrameQuarterTurns[_selected]);
        Redraw();
    }

    private void OnApplyLayoutClick(object? sender, RoutedEventArgs e)
    {
        if (_current is not { Skipped: false } plan) return;
        var targets = StripWorkbenchActions.LayoutTargets(plan, Plans).ToHashSet();
        int count = targets.Count;
        if (count == 0) return;
        // Applying a layout discards original per-frame crops. Keep those plans intact for undo.
        RememberQueue();
        for (int i = 0; i < Plans.Count; i++)
        {
            var target = Plans[i];
            if (!targets.Contains(target)) continue;
            var copy = StripPlan.FromRects(target.Path, target.Vertical, [], target.Index, target.StripCount);
            copy.Preview = target.Preview;
            copy.ApplyLayoutFrom(plan);
            Plans[i] = copy;
        }
        AfterEdit();
        HintLbl.Text = Loc.F($"已应用到其余 {count} 条同向长条");
    }

    private async void OnDetectClick(object? sender, RoutedEventArgs e)
    {
        if (_current is not { } plan || _source is null || _busy) return;
        SetBusy(true);
        try
        {
            TotalLbl.Text = Loc.T("正在识别底片分割 …");
            var options = new StripSplitOptions(plan.Format, EstimateTilt: plan.EstimateTilt);
            var found = await Task.Run(() => plan.ReDetect(_source.Preview(plan.Path).Preview.Pixels, options));
            ApplyDetection(plan, found);
        }
        catch (Exception ex) { await new InfoDialog(Loc.T("分割识别失败"), ex.Message).ShowDialog(this); }
        finally { SetBusy(false); UpdateTotal(); }
    }

    internal void ApplyDetection(StripPlan plan, IReadOnlyList<StripPlan> found)
    {
        if (found.Count == 0 || found.Any(item => item.IsFallback))
        {
            HintLbl.Text = Loc.T("未识别到画格边界，已保留原布局。");
            return;
        }
        RememberQueue();
        int start = Plans.IndexOf(Plans.First(p => p.Path == plan.Path));
        foreach (var previous in Plans.Where(p => p.Path == plan.Path).ToArray()) Plans.Remove(previous);
        foreach (var item in found)
        {
            item.Preview = plan.Preview;
            Plans.Insert(start + item.Index, item);
        }
        FileList.SelectedIndex = start + Math.Min(plan.Index, found.Count - 1);
        AfterEdit();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Workbench.IsEnabled = !busy;
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _source is null) return;
        SetBusy(true);
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = Loc.T("导出无损 16-bit TIFF…"), AllowMultiple = false });
            if (folders.Count == 0) return;
            string directory = folders[0].TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件夹。"));
            var jobs = StripSubframeExporter.Jobs(Plans);
            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                TotalLbl.Text = Loc.F($"正在导出子帧 {i + 1}/{jobs.Count} …");
                await Task.Run(() => StripSubframeExporter.Write(_source, directory, job));
            }
            HintLbl.Text = Loc.F($"已导出 {jobs.Count} 个子帧");
        }
        catch (Exception ex) { await new InfoDialog(Loc.T("子帧导出失败"), ex.Message).ShowDialog(this); }
        finally { SetBusy(false); UpdateTotal(); }
    }

    // ── result ────────────────────────────────────────────────────────────────────

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnAcceptClick(object? sender, RoutedEventArgs e)
    {
        Result = Plans.ToList();
        Close(true);
    }
}
