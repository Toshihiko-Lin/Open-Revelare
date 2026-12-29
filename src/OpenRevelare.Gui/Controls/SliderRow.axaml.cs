using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace OpenRevelare.Gui.Controls;

/// <summary>
/// One parameter row: a fixed-width label, a slider, and a numeric spin box that
/// stay in sync — the Avalonia analogue of Python's <c>_make_row(label, slider,
/// spinbox)</c>. Double-clicking the label resets the value to
/// <see cref="DefaultValue"/> (Python's clickable-label reset).
///
/// <see cref="Value"/> is the single source of truth (TwoWay by default). The
/// spin box is bridged through <see cref="SpinValue"/> because
/// <see cref="NumericUpDown"/> works in <c>decimal?</c>.
/// </summary>
public partial class SliderRow : UserControl
{
    public static readonly StyledProperty<Control?> LabelToolProperty =
        AvaloniaProperty.Register<SliderRow, Control?>(nameof(LabelTool));
    public Control? LabelTool { get => GetValue(LabelToolProperty); set => SetValue(LabelToolProperty, value); }

    public static readonly StyledProperty<Control?> TrackToolProperty =
        AvaloniaProperty.Register<SliderRow, Control?>(nameof(TrackTool));
    public Control? TrackTool { get => GetValue(TrackToolProperty); set => SetValue(TrackToolProperty, value); }

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<SliderRow, string>(nameof(Label), "");

    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<SliderRow, double>(nameof(Minimum), 0.0);

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<SliderRow, double>(nameof(Maximum), 1.0);

    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<SliderRow, double>(
            nameof(Value), 0.0, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> DefaultValueProperty =
        AvaloniaProperty.Register<SliderRow, double>(nameof(DefaultValue), 0.0);

    public static readonly StyledProperty<double> IncrementProperty =
        AvaloniaProperty.Register<SliderRow, double>(nameof(Increment), 0.01);

    public static readonly StyledProperty<double> HoverKeyStepProperty =
        AvaloniaProperty.Register<SliderRow, double>(nameof(HoverKeyStep));

    public static readonly StyledProperty<int> DecimalsProperty =
        AvaloniaProperty.Register<SliderRow, int>(nameof(Decimals), 2);

    public static readonly StyledProperty<string> FormatStringProperty =
        AvaloniaProperty.Register<SliderRow, string>(nameof(FormatString), "0.00");

    public static readonly StyledProperty<decimal?> SpinValueProperty =
        AvaloniaProperty.Register<SliderRow, decimal?>(
            nameof(SpinValue), 0m, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>
    /// A brush painted along the whole track — blue→yellow under 色温, dark→light under 曝光 —
    /// so the slider says which way is which without a label. When set, the ordinary
    /// left-to-right fill is dropped (it would hide the gradient) and the track thickens so
    /// the colours can be read; the thumb alone marks the value.
    /// </summary>
    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<SliderRow, IBrush?>(nameof(TrackBrush));

    /// <summary>
    /// The value's neutral point is <see cref="DefaultValue"/> rather than the left end. The
    /// fill then grows from that point in either direction, and a tick marks it, so a row at
    /// rest reads as "untouched" instead of "half full".
    /// </summary>
    public static readonly StyledProperty<bool> BipolarProperty =
        AvaloniaProperty.Register<SliderRow, bool>(nameof(Bipolar));

    /// <summary>
    /// Raised when the user grabs a slider thumb, and again when they let go.
    ///
    /// The host uses this to switch the preview into a low-latency drag mode: without it a drag is
    /// just a stream of value changes, and a debounce-and-render design shows NOTHING until the
    /// user stops moving. Bubbling, so a window subscribes once and covers every row it contains.
    /// </summary>
    public static readonly RoutedEvent<RoutedEventArgs> InteractionStartedEvent =
        RoutedEvent.Register<SliderRow, RoutedEventArgs>(
            nameof(InteractionStarted), RoutingStrategies.Bubble);

    /// <inheritdoc cref="InteractionStartedEvent"/>
    public static readonly RoutedEvent<RoutedEventArgs> InteractionEndedEvent =
        RoutedEvent.Register<SliderRow, RoutedEventArgs>(
            nameof(InteractionEnded), RoutingStrategies.Bubble);

    public event EventHandler<RoutedEventArgs> InteractionStarted
    {
        add => AddHandler(InteractionStartedEvent, value);
        remove => RemoveHandler(InteractionStartedEvent, value);
    }

    public event EventHandler<RoutedEventArgs> InteractionEnded
    {
        add => AddHandler(InteractionEndedEvent, value);
        remove => RemoveHandler(InteractionEndedEvent, value);
    }

    public static readonly StyledProperty<bool> ShowTickBandProperty =
        AvaloniaProperty.Register<SliderRow, bool>(nameof(ShowTickBand));
    public bool ShowTickBand { get => GetValue(ShowTickBandProperty); set => SetValue(ShowTickBandProperty, value); }

    public static readonly StyledProperty<int> TickCountProperty =
        AvaloniaProperty.Register<SliderRow, int>(nameof(TickCount), coerce: (_, count) => Math.Clamp(count, 0, 25));
    public int TickCount { get => GetValue(TickCountProperty); set => SetValue(TickCountProperty, value); }

    public static readonly StyledProperty<int> MajorTickIntervalProperty =
        AvaloniaProperty.Register<SliderRow, int>(nameof(MajorTickInterval), 4, coerce: (_, interval) => Math.Max(1, interval));
    public int MajorTickInterval { get => GetValue(MajorTickIntervalProperty); set => SetValue(MajorTickIntervalProperty, value); }

    public static readonly StyledProperty<IReadOnlyList<double>?> TickPositionsProperty =
        AvaloniaProperty.Register<SliderRow, IReadOnlyList<double>?>(nameof(TickPositions));
    public IReadOnlyList<double>? TickPositions { get => GetValue(TickPositionsProperty); set => SetValue(TickPositionsProperty, value); }

    private IDisposable? _resetPulse;
    private Canvas? _tickBand;
    private bool _syncing;
    private bool _grabbed;
    private Slider? _sld;
    private Border? _centerFill;
    private Border? _zeroTick;

    public SliderRow()
    {
        InitializeComponent();
        this.FindControl<Button>("ResetDotBtn")!.Click += (_, _) => ResetToDefault();
        // Resolved by name, not through the generated field: this control loads its XAML with a
        // hand-written InitializeComponent, which bypasses the generated name assignments — the
        // field compiles but is still null here.
        if (this.FindControl<Slider>("Sld") is not { } sld) return;
        _sld = sld;
        sld.TemplateApplied += (_, e) =>
        {
            _centerFill = e.NameScope.Find<Border>("CenterFill");
            _zeroTick = e.NameScope.Find<Border>("ZeroTick");
            UpdateMarks(refreshTicks: true);
        };
        AttachReadout(this.FindControl<NumericUpDown>("Spin")!);
        _tickBand = this.FindControl<Canvas>("TickBand");
        sld.SizeChanged += (_, _) => UpdateMarks(refreshTicks: true);
        // TUNNEL, and handled events too: Avalonia's Slider hands the drag to a Thumb which
        // captures the pointer and marks the events handled, so a plain bubbling subscription on
        // this row would see neither the grab nor the release.
        sld.AddHandler(PointerPressedEvent, (_, _) => Grab(),
                       RoutingStrategies.Tunnel, handledEventsToo: true);
        sld.AddHandler(PointerReleasedEvent, (_, _) => Release(),
                       RoutingStrategies.Tunnel, handledEventsToo: true);
        // Backstop: releasing outside the window, or anything else that steals capture, would
        // otherwise strand the preview in drag mode at half resolution.
        sld.PointerCaptureLost += (_, _) => Release();
    }

    private void AttachReadout(NumericUpDown spin)
    {
        IPointer? pointer = null;
        double lastX = 0, steps = 0, start = 0, beforeEdit = 0;
        bool scrubbing = false;
        spin.GotFocus += (_, _) => beforeEdit = Value;
        spin.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !spin.IsKeyboardFocusWithin) return;
            e.Handled = true;
            TopLevel.GetTopLevel(spin)?.FocusManager?.ClearFocus();
            SetCurrentValue(ValueProperty, beforeEdit);
            spin.SetCurrentValue(NumericUpDown.ValueProperty, (decimal)beforeEdit);
        }, RoutingStrategies.Tunnel);

        spin.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (pointer != null || spin.IsKeyboardFocusWithin || !e.GetCurrentPoint(spin).Properties.IsLeftButtonPressed) return;
            pointer = e.Pointer;
            lastX = e.GetPosition(this).X;
            start = Value;
            steps = 0;
            pointer.Capture(spin);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        spin.PointerMoved += (_, e) =>
        {
            if (e.Pointer != pointer) return;
            double x = e.GetPosition(this).X;
            if (!scrubbing)
            {
                if (Math.Abs(x - lastX) <= 3) return;
                scrubbing = true;
                Grab();
            }
            // Accumulate fractional steps so changing Shift mid-drag never jumps.
            steps += (x - lastX) * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .25 : 1);
            lastX = x;
            SetCurrentValue(ValueProperty, Math.Clamp(start + Math.Round(steps) * Increment, Minimum, Maximum));
            e.Handled = true;
        };
        spin.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer != pointer) return;
            bool click = !scrubbing;
            e.Pointer.Capture(null);
            if (click && spin.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } editor)
            {
                editor.Focus();
                editor.SelectAll();
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        spin.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer != pointer) return;
            pointer = null;
            if (scrubbing) Release();
            scrubbing = false;
        };
    }

    private void Grab()
    {
        if (_grabbed) return;
        _grabbed = true;
        RaiseEvent(new RoutedEventArgs(InteractionStartedEvent));
    }

    private void Release()
    {
        if (!_grabbed) return;
        _grabbed = false;
        RaiseEvent(new RoutedEventArgs(InteractionEndedEvent));
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double DefaultValue { get => GetValue(DefaultValueProperty); set => SetValue(DefaultValueProperty, value); }
    public double Increment { get => GetValue(IncrementProperty); set => SetValue(IncrementProperty, value); }
    public double HoverKeyStep { get => GetValue(HoverKeyStepProperty); set => SetValue(HoverKeyStepProperty, value); }
    public int Decimals { get => GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
    public string FormatString { get => GetValue(FormatStringProperty); set => SetValue(FormatStringProperty, value); }
    public decimal? SpinValue { get => GetValue(SpinValueProperty); set => SetValue(SpinValueProperty, value); }
    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public bool Bipolar { get => GetValue(BipolarProperty); set => SetValue(BipolarProperty, value); }

    internal bool IsSliderPointerOver => _sld is { IsPointerOver: true, IsEffectivelyEnabled: true };

    internal bool TryNudgeWithArrow(Key key)
    {
        if (HoverKeyStep <= 0 || key is not (Key.Left or Key.Right)) return false;
        decimal delta = (decimal)HoverKeyStep * (key == Key.Left ? -1 : 1);
        double next = Math.Clamp((double)((decimal)Value + delta), Minimum, Maximum);
        if (next != Value) SetCurrentValue(ValueProperty, next);
        return true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DecimalsProperty)
        {
            int d = Decimals;
            FormatString = d <= 0 ? "0" : "0." + new string('0', d);
        }
        else if (change.Property == ValueProperty && !_syncing)
        {
            _syncing = true;
            SpinValue = (decimal)Value;
            _syncing = false;
        }
        else if (change.Property == SpinValueProperty && !_syncing)
        {
            _syncing = true;
            // An EMPTY NumericUpDown writes null. Not an unparseable one — "abc" and "   " both
            // leave the old number alone — but an empty string does, and so does a null one, which
            // is the state the box passes through every time the user selects the digits and
            // deletes them on the way to typing a different value.
            //
            // Refusing the null protects Value, but that alone leaves the two halves of the bridge
            // disagreeing: the spin box is bound to null and renders empty while Value still holds
            // the real number, and nothing re-syncs them, because the only thing that pushes
            // Value → SpinValue is a CHANGE to Value — which never came. The row then reads as
            // cleared, and the next edit commits from an empty baseline. Push the authoritative
            // Value back out instead, so a null round-trips to where it started.
            if (SpinValue is { } v) Value = (double)v;
            else SpinValue = (decimal)Value;
            _syncing = false;
        }

        if (change.Property == ShowTickBandProperty || change.Property == TickCountProperty ||
            change.Property == MajorTickIntervalProperty || change.Property == TickPositionsProperty)
            UpdateMarks(refreshTicks: true);
        else if (change.Property == ValueProperty || change.Property == DefaultValueProperty)
        {
            PseudoClasses.Set(":modified", Math.Abs(Value - DefaultValue) > 1e-9);
            UpdateMarks();
        }
        else if (change.Property == MinimumProperty || change.Property == MaximumProperty
                 || change.Property == BipolarProperty)
        {
            UpdateMarks();
        }
        else if (change.Property == TrackBrushProperty)
        {
            if (_sld is { } sld)
            {
                // Null falls back to the theme's base track via the slider's own style, so a row
                // that loses its brush does not keep a stale one.
                if (TrackBrush is { } b) sld.Background = b;
                else sld.ClearValue(BackgroundProperty);
                sld.Classes.Set("gradient", TrackBrush is not null);
            }
            UpdateMarks();
        }
    }

    /// <summary>
    /// Places the zero tick and the centre-growing fill above the base track and below the thumb. Track geometry
    /// mirrors the Slider template: the thumb is <c>ThumbSize</c> wide and the value spans the
    /// track minus the thumb, so the position of value <c>v</c> is the thumb's centre at <c>v</c>.
    /// </summary>
    private void UpdateMarks(bool refreshTicks = false)
    {
        if (_sld is not { } sld) return;
        if (refreshTicks && _tickBand is { } band) UpdateTicks(band, sld.Bounds.Width);
        if (_centerFill is not { } fill || _zeroTick is not { } tick) return;
        bool bipolar = Bipolar;
        bool gradient = TrackBrush is not null;
        sld.Classes.Set("bipolar", bipolar);
        // The gradient already says which side is which; a fill on top of it would only hide
        // the colours. The tick still marks the neutral point.
        fill.IsVisible = bipolar && !gradient;
        tick.IsVisible = bipolar;
        if (!bipolar) return;

        double w = sld.Bounds.Width;
        double range = Maximum - Minimum;
        if (w <= ThumbSize || range <= 0) { fill.IsVisible = false; tick.IsVisible = false; return; }
        double usable = w - ThumbSize;
        double X(double v) => ThumbSize / 2 + Math.Clamp((v - Minimum) / range, 0, 1) * usable;
        double x0 = X(DefaultValue), x1 = X(Value);
        tick.Margin = new Thickness(x0 - 0.5, 0, 0, 0);
        fill.Margin = new Thickness(Math.Min(x0, x1), 0, 0, 0);
        fill.Width = Math.Abs(x1 - x0);
    }

    /// <summary>Thumb width in the app's Slider theme (App.axaml); the marks assume it.</summary>
    private const double ThumbSize = 16;

    private void UpdateTicks(Canvas band, double width)
    {
        int count = TickPositions?.Count ?? TickCount;
        band.IsVisible = ShowTickBand && count > 0;
        if (!band.IsVisible || width <= ThumbSize)
        {
            band.Children.Clear();
            return;
        }

        int used = 0;

        for (int i = 0; i < count; i++)
        {
            double position = TickPositions?[i] ?? (double)i / Math.Max(1, count - 1);
            if (!double.IsFinite(position)) continue;
            int offset = i % MajorTickInterval;
            double height = offset == 0 ? 6 : offset * 2 == MajorTickInterval ? 4 : 2;
            if (used == band.Children.Count) band.Children.Add(new Border { Width = 1 });
            var mark = (Border)band.Children[used++];
            mark.Height = height;
            Canvas.SetLeft(mark, ThumbSize / 2 + Math.Clamp(position, 0, 1) * (width - ThumbSize) - .5);
        }
        while (band.Children.Count > used) band.Children.RemoveAt(band.Children.Count - 1);
    }

    private void OnLabelDoubleTapped(object? sender, TappedEventArgs e) => ResetToDefault();

    internal void ResetToDefault()
    {
        SetCurrentValue(ValueProperty, DefaultValue);
        _resetPulse?.Dispose();
        _resetPulse = null;
        bool animate = Avalonia.Application.Current is not null && !MotionPreferences.IsReducedMotionEnabled();
        PseudoClasses.Set(":resetPulse", animate);
        if (!animate) return;
        _resetPulse = Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            PseudoClasses.Set(":resetPulse", false);
            _resetPulse = null;
        }, TimeSpan.FromMilliseconds(170));
    }
}
