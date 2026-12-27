using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Services;
using static OpenRevelare.Gui.Controls.DarkroomEnlargerRigMath;
using static OpenRevelare.Gui.Controls.DarkroomEnlargerRigRenderer;

namespace OpenRevelare.Gui.Controls;
public sealed class MagnificationEventArgs(double magnification) : EventArgs
{
    public double Magnification { get; } = magnification;
}

public sealed class ExposureStepEventArgs(double deltaStops) : EventArgs
{
    public double DeltaStops { get; } = deltaStops;
}

public sealed class GradeStepEventArgs(int delta) : EventArgs
{
    public int Delta { get; } = delta;
}

public sealed class CarrierAdvanceEventArgs(int delta, bool openLightbox) : EventArgs
{
    public int Delta { get; } = delta;
    public bool OpenLightbox { get; } = openLightbox;
}

public sealed class DarkroomEnlargerRigView : Control
{
    public static readonly StyledProperty<EnlargerHeadMode> HeadModeProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, EnlargerHeadMode>(nameof(HeadMode));
    public EnlargerHeadMode HeadMode { get => GetValue(HeadModeProperty); set => SetValue(HeadModeProperty, value); }

    public static readonly StyledProperty<double> ExposureStopsProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(ExposureStops), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -4, 4));
    public double ExposureStops { get => GetValue(ExposureStopsProperty); set => SetValue(ExposureStopsProperty, value); }

    public static readonly StyledProperty<double> YellowCcProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(YellowCc), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -100, 100));
    public double YellowCc { get => GetValue(YellowCcProperty); set => SetValue(YellowCcProperty, value); }

    public static readonly StyledProperty<double> MagentaCcProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(MagentaCc), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -100, 100));
    public double MagentaCc { get => GetValue(MagentaCcProperty); set => SetValue(MagentaCcProperty, value); }

    public static readonly StyledProperty<double> CyanCcProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(CyanCc), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -100, 100));
    public double CyanCc { get => GetValue(CyanCcProperty); set => SetValue(CyanCcProperty, value); }

    public static readonly StyledProperty<double> RedStopsProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(RedStops), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -3, 3));
    public double RedStops { get => GetValue(RedStopsProperty); set => SetValue(RedStopsProperty, value); }

    public static readonly StyledProperty<double> GreenStopsProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(GreenStops), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -3, 3));
    public double GreenStops { get => GetValue(GreenStopsProperty); set => SetValue(GreenStopsProperty, value); }

    public static readonly StyledProperty<double> BlueStopsProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(BlueStops), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -3, 3));
    public double BlueStops { get => GetValue(BlueStopsProperty); set => SetValue(BlueStopsProperty, value); }

    public static readonly StyledProperty<double> PaperGradeProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(PaperGrade), 3, coerce: (_, v) => double.IsNaN(v) ? 3 : Math.Clamp(v, 0, 6));
    public double PaperGrade { get => GetValue(PaperGradeProperty); set => SetValue(PaperGradeProperty, value); }

    public static readonly StyledProperty<double> PreflashPercentProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(PreflashPercent), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 10));
    public double PreflashPercent { get => GetValue(PreflashPercentProperty); set => SetValue(PreflashPercentProperty, value); }

    public static readonly StyledProperty<double> CropMagnificationProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(CropMagnification), 1, coerce: (_, v) => double.IsNaN(v) ? 1 : Math.Clamp(v, 1, 3));
    public double CropMagnification { get => GetValue(CropMagnificationProperty); set => SetValue(CropMagnificationProperty, value); }

    public static readonly StyledProperty<double> CropOffsetXProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(CropOffsetX), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -1, 1));
    public double CropOffsetX { get => GetValue(CropOffsetXProperty); set => SetValue(CropOffsetXProperty, value); }

    public static readonly StyledProperty<double> CropOffsetYProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, double>(nameof(CropOffsetY), 0, coerce: (_, v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -1, 1));
    public double CropOffsetY { get => GetValue(CropOffsetYProperty); set => SetValue(CropOffsetYProperty, value); }

    public static readonly StyledProperty<bool> IsNegativeViewProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, bool>(nameof(IsNegativeView));
    public bool IsNegativeView { get => GetValue(IsNegativeViewProperty); set => SetValue(IsNegativeViewProperty, value); }

    public static readonly StyledProperty<bool> ShowEaselBladesProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, bool>(nameof(ShowEaselBlades), true);
    public bool ShowEaselBlades { get => GetValue(ShowEaselBladesProperty); set => SetValue(ShowEaselBladesProperty, value); }

    public static readonly StyledProperty<bool> IsLoupePickedProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, bool>(nameof(IsLoupePicked));
    public bool IsLoupePicked { get => GetValue(IsLoupePickedProperty); set => SetValue(IsLoupePickedProperty, value); }

    public static readonly StyledProperty<Bitmap?> NegativePreviewProperty = AvaloniaProperty.Register<DarkroomEnlargerRigView, Bitmap?>(nameof(NegativePreview));
    public Bitmap? NegativePreview { get => GetValue(NegativePreviewProperty); set => SetValue(NegativePreviewProperty, value); }

    static DarkroomEnlargerRigView() => AffectsRender<DarkroomEnlargerRigView>(HeadModeProperty, ExposureStopsProperty, YellowCcProperty, MagentaCcProperty, CyanCcProperty, RedStopsProperty, GreenStopsProperty, BlueStopsProperty, PaperGradeProperty, PreflashPercentProperty, CropMagnificationProperty, CropOffsetXProperty, CropOffsetYProperty, IsNegativeViewProperty, ShowEaselBladesProperty, IsLoupePickedProperty, NegativePreviewProperty);
    public event EventHandler? HeadModeToggleRequested, MagnificationResetRequested, NegativeViewToggleRequested, EaselBladesToggleRequested, LoupeToggleRequested;
    public event EventHandler<GradeStepEventArgs>? MultigradeStepRequested;
    public event EventHandler<MagnificationEventArgs>? MagnificationChanging, MagnificationCommitted;
    public event EventHandler<ExposureStepEventArgs>? ExposureStopStepRequested;
    public event EventHandler<CarrierAdvanceEventArgs>? CarrierAdvanceRequested;
    readonly DispatcherTimer timer = new()
    {
        Interval = TimeSpan.FromMilliseconds(16)
    };
    DarkroomEnlargerRigRenderer? renderer;
    double safe, flash, slide, dip = 1, safeFrom, flashFrom;
    long swing = -1000, shutter = -1000, pull = -1000, frost = -1000;
    EnlargerHotZone hover, pressed;
    IPointer? pointer;
    Point start;
    double original;
    bool moved;
    internal bool Animating => timer.IsEnabled;

    public DarkroomEnlargerRigView()
    {
        Focusable = true;
        ClipToBounds = true;
        timer.Tick += (_, _) => Tick();
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        Language();
    }

    void Language()
    {
        AutomationProperties.SetName(this, Tr("暗房放大机光学台", "Darkroom optical enlarger"));
        Hover(hover, true);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Loc.Changed += Language;
        Language();
        Settle();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Loc.Changed -= Language;
        Settle();
        renderer?.Dispose();
        renderer = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsNegativeViewProperty)
        {
            safeFrom = safe;
            swing = Environment.TickCount64;
            TriggerShutterDip();
        }

        if (change.Property == PreflashPercentProperty)
        {
            flashFrom = flash;
            frost = Environment.TickCount64;
            Animate();
        }
    }

    public void TriggerCarrierSlide()
    {
        pull = Environment.TickCount64;
        Animate();
    }

    public void TriggerShutterDip()
    {
        shutter = Environment.TickCount64;
        Animate();
    }

    void Animate()
    {
        if (!this.IsAttachedToVisualTree() || MotionPreferences.IsReducedMotionEnabled())
        {
            Settle();
            InvalidateVisual();
            return;
        }

        timer.Start();
        Tick();
    }

    void Settle()
    {
        timer.Stop();
        swing = shutter = pull = frost = -1000;
        safe = IsNegativeView ? 1 : 0;
        slide = 0;
        dip = 1;
        flash = PreflashPercent;
    }

    void Tick()
    {
        long now = Environment.TickCount64;
        safe = safeFrom + ((IsNegativeView ? 1 : 0) - safeFrom) * Ease(now - swing, 180);
        flash = flashFrom + (PreflashPercent - flashFrom) * Ease(now - frost, 150);
        slide = CarrierSlide(now - pull);
        dip = ShutterDip(now - shutter);
        if (now - swing >= 180 && now - frost >= 150 && now - pull >= 220 && now - shutter >= 195)
            Settle();
        InvalidateVisual();
    }

    internal RigFrame Frame => new(HeadMode, ExposureStops, YellowCc, MagentaCc, CyanCc, RedStops, GreenStops, BlueStops, PaperGrade, flash, CropMagnification, CropOffsetX, CropOffsetY, ShowEaselBlades, IsLoupePicked, safe, slide, dip, hover);

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        context.Custom(new Operation(new Rect(Bounds.Size), renderer ??= new(), Frame, NegativePreview, ActualThemeVariant == ThemeVariant.Light, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
    }

    sealed class Operation(Rect bounds, DarkroomEnlargerRigRenderer rig, RigFrame frame, Bitmap? bitmap, bool day, double scale) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => bounds.Contains(p);
        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature == null)
                return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            using var restore = new SkiaSharp.SKAutoCanvasRestore(canvas);
            canvas.Scale((float)(1 / scale));
            rig.Draw(canvas, (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale), day, frame, bitmap);
        }
    }

    EnlargerHotZone Zone(Point p)
    {
        var(x, y) = Fit(Bounds.Width, Bounds.Height).Local(p.X, p.Y);
        return Hit(x, y, Frame);
    }

    readonly Cursor hand = new(StandardCursorType.Hand), lift = new(StandardCursorType.SizeNorthSouth);
    void Hover(EnlargerHotZone z, bool force = false)
    {
        if (hover == z && !force)
            return;
        hover = z;
        Cursor = z == EnlargerHotZone.None ? Cursor.Default : z == EnlargerHotZone.LiftCarriage ? lift : hand;
        ToolTip.SetTip(this, z switch
        {
            EnlargerHotZone.HeadMode => Tr("切换 YMC / RGB 光源", "Switch YMC / RGB"),
            EnlargerHotZone.MultigradeFilter => Tr("点击或滚轮切换号数", "Click or scroll to change grade"),
            EnlargerHotZone.LiftCarriage => Tr("拖动放大裁切 · Shift 微调 · 双击复位", "Drag to crop · Shift for fine control · Double-click to reset"),
            EnlargerHotZone.NegativeCarrier => Tr("下一帧 · Shift 点击打开灯箱", "Next frame · Shift-click for lightbox"),
            EnlargerHotZone.LensAperture => Tr("曝光 +1 f · Shift 点击 −1 f", "Exposure +1 f · Shift-click −1 f"),
            EnlargerHotZone.RubySafeFilter => Tr("负片检视 (N)", "Inspect negative (N)"),
            EnlargerHotZone.MiniEasel => Tr("开关四叶尺框", "Toggle easel blades"),
            EnlargerHotZone.FocusingLoupe => Tr("拿起或放下对焦镜", "Pick up or put down loupe"),
            _ => null
        });
        InvalidateVisual();
    }

    void Zoom(double value, bool commit)
    {
        value = Math.Clamp(value, 1, 3);
        if (value != CropMagnification)
        {
            SetCurrentValue(CropMagnificationProperty, value);
            MagnificationChanging?.Invoke(this, new(value));
        }

        if (commit)
            MagnificationCommitted?.Invoke(this, new(value));
    }

    void Activate(EnlargerHotZone z, int step, bool shift = false)
    {
        switch (z)
        {
            case EnlargerHotZone.HeadMode:
                HeadModeToggleRequested?.Invoke(this, EventArgs.Empty);
                break;
            case EnlargerHotZone.MultigradeFilter:
                MultigradeStepRequested?.Invoke(this, new(step));
                break;
            case EnlargerHotZone.NegativeCarrier:
                CarrierAdvanceRequested?.Invoke(this, new(shift ? 0 : step, shift));
                break;
            case EnlargerHotZone.LensAperture:
                ExposureStopStepRequested?.Invoke(this, new(shift ? -1 : step));
                break;
            case EnlargerHotZone.MiniEasel:
                EaselBladesToggleRequested?.Invoke(this, EventArgs.Empty);
                break;
            case EnlargerHotZone.RubySafeFilter:
                NegativeViewToggleRequested?.Invoke(this, EventArgs.Empty);
                break;
            case EnlargerHotZone.FocusingLoupe:
                LoupeToggleRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        start = e.GetPosition(this);
        pressed = Zone(start);
        if (pressed == EnlargerHotZone.None)
            return;
        Focus();
        Hover(pressed);
        e.Handled = true;
        if (pressed == EnlargerHotZone.LiftCarriage && e.ClickCount == 2)
        {
            SetCurrentValue(CropMagnificationProperty, 1d);
            MagnificationResetRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        original = CropMagnification;
        moved = false;
        pointer = e.Pointer;
        pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (pointer == null)
        {
            Hover(Zone(pos));
            return;
        }

        if (e.Pointer != pointer)
            return;
        var delta = start - pos;
        moved |= delta.X * delta.X + delta.Y * delta.Y >= 9;
        if (moved && pressed == EnlargerHotZone.LiftCarriage)
            Zoom(original + delta.Y / (32 * Fit(Bounds.Width, Bounds.Height).Scale) * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .15 : 1), false);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != pointer || e.InitialPressMouseButton != MouseButton.Left)
            return;
        pointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        var z = Zone(e.GetPosition(this));
        Hover(z);
        if (moved && pressed == EnlargerHotZone.LiftCarriage)
            MagnificationCommitted?.Invoke(this, new(CropMagnification));
        else if (!moved && z == pressed)
            Activate(z, 1, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == pointer)
        {
            pointer = null;
            if (moved && pressed == EnlargerHotZone.LiftCarriage)
                Zoom(original, false);
            Hover(EnlargerHotZone.None);
        }

        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (pointer == null)
            Hover(EnlargerHotZone.None);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        int step = Math.Sign(e.Delta.Y);
        if (step == 0 || pointer != null)
            return;
        var z = Zone(e.GetPosition(this));
        if (z == EnlargerHotZone.LiftCarriage)
            Zoom(CropMagnification * Math.Exp(.15 * e.Delta.Y), true);
        else if (z is EnlargerHotZone.LensAperture or EnlargerHotZone.NegativeCarrier or EnlargerHotZone.MultigradeFilter)
            Activate(z, z == EnlargerHotZone.NegativeCarrier ? -step : step);
        else
            return;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.N)
            Activate(EnlargerHotZone.RubySafeFilter, 1);
        else if (e.Key is Key.Up or Key.Down)
            Zoom(CropMagnification + (e.Key == Key.Up ? .1 : -.1), true);
        else if (e.Key is Key.Enter or Key.Space)
            Activate(hover == EnlargerHotZone.None ? HeadMode == EnlargerHeadMode.CondenserMultigrade ? EnlargerHotZone.MultigradeFilter : EnlargerHotZone.HeadMode : hover, 1, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else if (e.Key == Key.Escape && pointer != null)
            pointer.Capture(null);
        else
            return;
        e.Handled = true;
    }
}
