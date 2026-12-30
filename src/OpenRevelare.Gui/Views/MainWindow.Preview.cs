using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private bool _loupePinned, _loupeAltHeld, _spaceHeld;
    private Point? _viewerPointer;
    private Point ViewerCenter => new Rect(ViewPort.Bounds.Size).Center;
    private Point ViewerAnchor => _viewerPointer is { } point && new Rect(ViewPort.Bounds.Size).Contains(point)
        ? point : ViewerCenter;
    private bool CanInspect => Vm is { HasImage: true, IsLibraryMode: false } &&
        _mode == SampleMode.None && !DustToolbar.IsVisible && !_contactsOpen;

    public event EventHandler? LoupeStateChanged;
    public bool IsLoupeActive
    {
        get => PreviewLoupe.IsVisible;
        set
        {
            _loupePinned = value && CanInspect;
            if (!value) _loupeAltHeld = false;
            SyncLoupe();
        }
    }

    private void InitializeViewer()
    {
        ViewPort.AddHandler(PointerMovedEvent, (_, e) => TrackPointer(e.GetPosition(ViewPort)), RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Space) _spaceHeld = false;
            if (e.Key is Key.LeftAlt or Key.RightAlt) ReleaseAltLoupe();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ActualThemeVariantChanged += (_, _) => RefreshLoupe();
        PreviewToolbar.SizeChanged += (_, _) =>
        {
            double width = PreviewToolbar.Bounds.Width;
            PreviewAccuracyLabel.MaxWidth = width < 720 ? 0 : 140;
            PreviewAccuracyLabel.Margin = width < 720 ? default : new Thickness(0, 0, 6, 0);
            ZoomDetailLabel.MaxWidth = width < 600 ? 0 : 130;
            ZoomDetailLabel.Margin = width < 600 ? default : new Thickness(0, 0, 6, 0);
            ZoomLabel.IsVisible = width >= 380;
        };
        SyncLoupe();
    }

    private void TrackPointer(Point point)
    {
        _viewerPointer = point;
        if (!IsLoupeActive) return;
        PreviewLoupe.PointerPosition = ViewerAnchor;
        PreviewLoupe.InvalidateVisual();
    }

    private void OnLoupeClick(object? sender, RoutedEventArgs e) => IsLoupeActive = !_loupePinned;

    private void ReleaseAltLoupe()
    {
        if (!_loupeAltHeld) return;
        _loupeAltHeld = false;
        SyncLoupe();
    }

    private void SyncLoupe()
    {
        LoupeToggleBtn.IsEnabled = CanInspect;
        if (!CanInspect) _loupePinned = _loupeAltHeld = false;
        bool active = _loupePinned || _loupeAltHeld;
        bool changed = IsLoupeActive != active;
        DarkroomEnlargerRig.IsLoupePicked = active;
        LoupeToggleBtn.IsChecked = PreviewLoupe.IsVisible = active;
        if (changed) UpdateManagedOverlay();
        RefreshLoupe();
        UpdateLoupeHint();
        if (changed) LoupeStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateLoupeHint()
    {
        string title = Loc.T(Vm?.IsDarkroomWorkflow == true ? "对焦镜" : "局部放大镜");
        ToolTip.SetTip(LoupeToggleBtn, $"{title} {PreviewLoupe.Magnification:F1}× · {PreviewLoupe.ApertureSize:F0} DIP · " +
            Loc.T("按住 Alt 临时检视 · 滚轮调大小 · Shift+滚轮调倍率 · Esc 退出"));
    }

    private void RefreshLoupe()
    {
        PreviewLoupe.Source = IsLoupeActive ? PreviewBitmap : null;
        PreviewLoupe.Patch = IsLoupeActive && PatchImg.IsVisible ? PatchImg.Source as Bitmap : null;
        if (!IsLoupeActive) return;
        PreviewLoupe.IsDarkroomMode = Vm?.IsDarkroomWorkflow == true;
        PreviewLoupe.IsLightTheme = ActualThemeVariant == ThemeVariant.Light;
        PreviewLoupe.PointerPosition = ViewerAnchor;
        PreviewLoupe.ImageBoundsInViewport = TransformBox(LetterboxRect() ?? default);
        if (PreviewLoupe.Patch != null)
            PreviewLoupe.PatchBoundsInViewport = TransformBox(new Rect(Canvas.GetLeft(PatchImg), Canvas.GetTop(PatchImg),
                PatchImg.Width, PatchImg.Height));
        PreviewLoupe.InvalidateVisual();

        Rect TransformBox(Rect box) => new(box.X * _zoom + _pan.X, box.Y * _zoom + _pan.Y,
            box.Width * _zoom, box.Height * _zoom);
    }

    private void OnFitClick(object? sender, RoutedEventArgs e) => ResetZoom();
    private void OnActualSizeClick(object? sender, RoutedEventArgs e) => InspectAt(ViewerCenter, 1);
    private void OnDoubleSizeClick(object? sender, RoutedEventArgs e) => InspectAt(ViewerCenter, 2);

    private double InspectionScale()
    {
        // SourcePixelRatio includes the crop and the display device scale.
        double actual = _zoom / SourcePixelRatio();
        return actual <= 1.01 ? Math.Max(MinZoom(), 2) : actual;
    }

    private void InspectAt(Point point, int multiple)
    {
        if (PreviewBitmap != null) ZoomAt(point, InspectionScale() * multiple);
        UpdateZoomReadout();
    }

    private void ToggleInspection(Point point)
    {
        if (Math.Abs(_zoom - 1) < .0001) InspectAt(point, 1);
        else ResetZoom();
    }

    private void UpdateZoomReadout()
    {
        double actual = InspectionScale();
        bool fit = Math.Abs(_zoom - 1) < .0001;
        bool one = !fit && Math.Abs(_zoom - actual) < .0001;
        bool two = !fit && Math.Abs(_zoom - 2 * actual) < .0001;
        ZoomFitBtn.IsChecked = fit;
        Zoom100Btn.IsChecked = one;
        Zoom200Btn.IsChecked = two;
        ZoomLabel.Text = fit || one || two ? $"{SourcePixelRatio() * 100:F0}%" : $"{_zoom * 100:F0}% {Loc.T("适合")}";
    }

    private void OnViewportWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Vm?.HasImage != true) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        double delta = shift && e.Delta.Y == 0 ? e.Delta.X : e.Delta.Y;
        if (!double.IsFinite(delta) || delta == 0) return;
        var point = e.GetPosition(ViewPort);
        TrackPointer(point);
        if (IsLoupeActive && !ctrl)
        {
            if (shift) PreviewLoupe.Magnification = Math.Round(PreviewLoupe.Magnification + Math.Sign(delta) * .4, 1);
            else PreviewLoupe.ApertureSize += Math.Sign(delta) * 18;
            UpdateLoupeHint();
        }
        else ZoomAt(point, _zoom * WheelZoomFactor(delta, ctrl || OperatingSystem.IsMacOS()));
        e.Handled = true;
    }

    internal static double WheelZoomFactor(double delta, bool proportional)
    {
        if (!double.IsFinite(delta)) return 1;
        // macOS sends fractional deltas even for the small residual motion at the end of a scroll.
        return Math.Pow(1.15, proportional ? delta : Math.Sign(delta));
    }

    private void OnViewportMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (Vm?.HasImage != true) return;
        // Avalonia forwards NSEvent.magnification as the relative change since the last event.
        ZoomAt(e.GetPosition(ViewPort), _zoom * MagnifyZoomFactor(e.Delta.Y));
        e.Handled = true;
    }

    internal static double MagnifyZoomFactor(double delta)
        => double.IsFinite(delta) ? Math.Exp(Math.Clamp(delta, -2.0, 2.0)) : 1;

    private void ZoomAt(Point anchor, double requestedZoom)
    {
        if (!double.IsFinite(requestedZoom) || requestedZoom <= 0) return;
        double target = Math.Clamp(requestedZoom, MinZoom(), MaxZoom);
        if (target == _zoom) return;

        // Use viewport coordinates, outside the transformed grid, so the anchor doesn't move
        // when the transform changes. ClampPan still keeps the image within its visible edges.
        double factor = target / _zoom;
        _pan = new Point(anchor.X - (anchor.X - _pan.X) * factor,
                         anchor.Y - (anchor.Y - _pan.Y) * factor);
        bool zoomingOut = target < _zoom;
        _zoom = target;
        // A zoom-out exposes pixels beyond the old patch. Clear it and cancel any in-flight
        // render before presenting the wider view, including above the sharp-patch threshold.
        if (zoomingOut) Vm?.ClearSharpPatch();
        ApplyTransform();
        SyncSharpPatch();
    }
}
