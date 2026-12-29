using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Controls;

internal static class DarkroomCarrierStackMath
{
    private static readonly SplineEasing Curve = new(.22, 1, .36, 1);

    internal static double Interpolate(double from, double to, double elapsed, double duration) =>
        elapsed >= duration ? to : from + (to - from) * Curve.Ease(Math.Max(0, elapsed / duration));

    internal static (double X, double Y, double Scale, double Angle) Pose(int delta, double fan, double pitch)
    {
        int depth = Math.Abs(delta);
        double rest = 1 - fan;
        double offset = Math.Sign(delta) * (depth == 2 ? 18 : 10);
        return (rest * offset + fan * delta * pitch, rest * 2 * depth,
            1 - rest * .05 * depth, rest * 2.2 * delta);
    }

    internal static int? Index(int current, int count, int delta) =>
        current >= 0 && Math.Abs(delta) <= 2 && (uint)(current + delta) < count ? current + delta : null;
}

public sealed class DarkroomCarrierStack : Panel
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _fanStart, _from, _target, _swapStart, _slideFrom, _slide;
    private int _current = -1;
    internal bool Animating => _timer.IsEnabled;
    internal double FanProgress { get; private set; }
    public IDataTemplate? CardTemplate { get; set; }

    public DarkroomCarrierStack()
    {
        Background = Brushes.Transparent;
        ClipToBounds = Focusable = true;
        _timer.Tick += (_, _) => Tick();
        PointerEntered += (_, _) => Fan(true);
        PointerExited += (_, _) => Fan(IsKeyboardFocusWithin);
        GotFocus += (_, _) => Fan(true);
        LostFocus += (_, _) => Fan(IsPointerOver);
        DetachedFromVisualTree += (_, _) => SetFanPreview(false);
        DataContextChanged += (_, _) => Refresh();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !IsVisible) SetFanPreview(false);
        };
    }

    internal void Refresh(bool advance = false)
    {
        if (DataContext is not MainViewModel vm)
        {
            SetFanPreview(false);
            Children.Clear();
            _current = -1;
            return;
        }
        int index = vm.CurrentFrame is { } frame ? vm.Frames.IndexOf(frame) : -1;
        if (advance && _current >= 0 && index >= 0 && index != _current && IsEffectivelyVisible && !MotionPreferences.IsReducedMotionEnabled())
        {
            _slideFrom = _slide = Math.Sign(index - _current) * 26;
            _swapStart = _clock.Elapsed.TotalMilliseconds;
            _timer.Start();
        }
        _current = index;
        for (int delta = -2; delta <= 2; delta++)
        {
            if (Children.Count <= delta + 2)
            {
                var card = new ContentControl
                {
                    ContentTemplate = CardTemplate, ZIndex = 2 - Math.Abs(delta),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch
                };
                card.Classes.Set("frontCard", delta == 0);
                card.PointerPressed += (_, e) =>
                {
                    if (card.Content is not RollFrame item || !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed ||
                        e.Source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<CheckBox>().Any()) return;
                    Select(item, e.KeyModifiers);
                    e.Handled = true;
                };
                Children.Add(card);
            }
            var slot = (ContentControl)Children[delta + 2];
            slot.Content = DarkroomCarrierStackMath.Index(index, vm.Frames.Count, delta) is int i ? vm.Frames[i] : null;
            slot.IsVisible = slot.Content != null;
        }
        InvalidateMeasure();
    }

    private void Select(RollFrame item, KeyModifiers modifiers)
    {
        if (DataContext is not MainViewModel vm) return;
        if (modifiers.HasFlag(KeyModifiers.Shift)) vm.FilmstripSelection.SelectRangeTo(item);
        else if ((modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) vm.FilmstripSelection.ToggleCheck(item);
        else vm.FilmstripSelection.SelectSingle(item);
    }

    private void Step(int delta, KeyModifiers modifiers)
    {
        if (DataContext is MainViewModel vm && DarkroomCarrierStackMath.Index(_current, vm.Frames.Count, delta) is int i)
            Select(vm.Frames[i], modifiers);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0) return;
        Step(-Math.Sign(e.Delta.Y), e.KeyModifiers);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) Step(e.Key == Key.Left ? -1 : 1, e.KeyModifiers);
        else if (e.Key == Key.Space) Step(0, KeyModifiers.Control);
        else return;
        e.Handled = true;
    }

    public void SetFanPreview(bool fanned)
    {
        _timer.Stop();
        _slide = 0;
        _from = _target = FanProgress = fanned ? 1 : 0;
        InvalidateMeasure();
    }

    internal void Fan(bool fanned)
    {
        if (DataContext == null || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()) return;
        if (MotionPreferences.IsReducedMotionEnabled()) { SetFanPreview(fanned); return; }
        if (_target == (fanned ? 1 : 0)) return;
        _from = FanProgress;
        _target = fanned ? 1 : 0;
        _fanStart = _clock.Elapsed.TotalMilliseconds;
        _timer.Start();
    }

    private void Tick()
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        FanProgress = DarkroomCarrierStackMath.Interpolate(_from, _target, now - _fanStart, 210);
        if (Math.Abs(FanProgress - _target) < 1e-4) FanProgress = _target;
        if (_slide != 0)
        {
            _slide = DarkroomCarrierStackMath.Interpolate(_slideFrom, 0, now - _swapStart, 160);
            if (Math.Abs(_slide) < 0.05) _slide = 0;
        }
        if (FanProgress == _target && _slide == 0) _timer.Stop();
        InvalidateMeasure();
    }

    private Size CardSize(Size size)
    {
        // Leave room for the rotated rear holders and their shadows.
        double maxWidth = 156 + Math.Max(0, size.Height - 132) * 1.5;
        double restWidth = Math.Clamp(Math.Min(size.Width - 52, (size.Height - 12) * 1.5), 1, maxWidth);
        double fanWidth = Math.Max(1, size.Width / 5 - 4);
        double width = restWidth + (fanWidth - restWidth) * FanProgress;
        // Keep space for the label and sprockets as the five cards spread out.
        double fanHeight = Math.Min(restWidth / 1.5, fanWidth / 1.5 + 22);
        return new Size(width, restWidth / 1.5 + (fanHeight - restWidth / 1.5) * FanProgress);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var cardSize = CardSize(availableSize);
        foreach (var card in Children) card.Measure(cardSize);
        return default;
    }

    protected override Size ArrangeOverride(Size size)
    {
        double pitch = size.Width / 5;
        var (width, height) = CardSize(size);
        double slide = _slide;
        for (int i = 0; i < Children.Count; i++)
        {
            var card = Children[i];
            if (!card.IsVisible) continue;
            var pose = DarkroomCarrierStackMath.Pose(i - 2, FanProgress, pitch);
            double x = (size.Width - width) / 2 + pose.X + (i == 2 ? slide * (1 - FanProgress) : 0);
            card.Arrange(new Rect(x, (size.Height - height) / 2 + pose.Y, width, height));
            card.RenderTransform = new MatrixTransform(Matrix.CreateScale(pose.Scale, pose.Scale) *
                Matrix.CreateRotation(pose.Angle * Math.PI / 180));
        }
        return size;
    }
}
