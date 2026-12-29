using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Threading;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

/// <summary>Measure movement in window coordinates, even while the grip itself moves.</summary>
internal static class PaneGrip
{
    public static void Attach(Border grip, Dock pane, Func<double> current, Action<double?> resize)
    {
        bool horizontal = pane is Dock.Top or Dock.Bottom;
        var pill = new Border
        {
            Classes = { "gripPill" }, IsHitTestVisible = false, CornerRadius = new CornerRadius(1),
            Width = horizontal ? 24 : 2, Height = horizontal ? 2 : 24,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var line = grip.Child;
        grip.Child = null;
        var handle = new Grid { IsHitTestVisible = false };
        if (line != null) handle.Children.Add(line);
        handle.Children.Add(pill);
        grip.Child = handle;
        if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(grip)))
            AutomationProperties.SetName(grip, Loc.T("调整面板尺寸"));
        var reset = new MenuItem { Header = Loc.T("重置面板尺寸") };
        reset.Click += (_, _) => { resize(null); Settings.Save(); };
        grip.ContextMenu = new ContextMenu { ItemsSource = new[] { reset } };
        int sign = pane is Dock.Top or Dock.Left ? 1 : -1;
        (IPointer Pointer, double Origin, double Size)? drag = null;
        bool changed = false, posted = false;
        double? pending = null;

        void Flush()
        {
            if (pending is not { } size) return;
            pending = null;
            resize(size);
        }

        double Position(PointerEventArgs e)
        {
            var point = e.GetPosition(TopLevel.GetTopLevel(grip));
            return horizontal ? point.Y : point.X;
        }

        void OnDiGripPressed(object? sender, PointerPressedEventArgs e)
        {
            if (drag != null || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            grip.Focus();
            if (e.ClickCount >= 2)
            {
                resize(null);
                Settings.Save();
            }
            else
            {
                drag = (e.Pointer, Position(e), current());
                grip.Classes.Add("dragging");
                e.Pointer.Capture(grip);
            }
            e.Handled = true;
        }

        void OnDiGripMoved(object? sender, PointerEventArgs e)
        {
            if (drag is not { } start || start.Pointer != e.Pointer) return;
            double delta = Position(e) - start.Origin;
            if (!changed && delta == 0) return;
            changed = true;
            pending = start.Size + sign * delta;
            if (!posted)
            {
                posted = true;
                Dispatcher.UIThread.Post(() =>
                {
                    posted = false;
                    Flush();
                }, DispatcherPriority.Render);
            }
            e.Handled = true;
        }

        void OnDiGripReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (drag?.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            Flush();
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        void OnDiGripLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (drag?.Pointer != e.Pointer) return;
            drag = null;
            Flush();
            grip.Classes.Remove("dragging");
            if (changed) Settings.Save();
            changed = false;
        }

        void OnDiGripKey(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) resize(null);
            else
            {
                if (horizontal ? e.Key is not (Key.Up or Key.Down) : e.Key is not (Key.Left or Key.Right)) return;
                resize(current() + sign * (e.Key is Key.Up or Key.Left ? -8 : 8));
            }
            Settings.Save();
            e.Handled = true;
        }

        grip.PointerPressed += OnDiGripPressed;
        grip.PointerMoved += OnDiGripMoved;
        grip.PointerReleased += OnDiGripReleased;
        grip.PointerCaptureLost += OnDiGripLost;
        grip.KeyDown += OnDiGripKey;
        grip.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && !grip.IsVisible) drag?.Pointer.Capture(null);
        };
    }
}
