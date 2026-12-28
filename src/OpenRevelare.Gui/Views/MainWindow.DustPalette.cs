using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private Window? _dustWindow;
    private Point? _dustPalettePosition;
    private Point _dustDragOffset;
    private IPointer? _dustDragPointer;
    private bool _dustCollapsed;

    private void InitializeDustPalette()
    {
        DustToolbar.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            SyncLoupe();
            UpdateDustPalette();
        };
        DustFloatingHost.SizeChanged += (_, _) => LayoutDustPalette();
        DustFloatingPalette.SizeChanged += (_, _) => LayoutDustPalette();
        DustPaletteHeader.PointerPressed += (_, e) =>
        {
            if (_dustDragPointer != null || !e.GetCurrentPoint(DustPaletteHeader).Properties.IsLeftButtonPressed ||
                (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null) return;
            _dustDragOffset = e.GetPosition(DustFloatingPalette);
            _dustDragPointer = e.Pointer;
            e.Pointer.Capture(DustPaletteHeader);
            e.Handled = true;
        };
        DustPaletteHeader.PointerMoved += (_, e) =>
        {
            if (e.Pointer != _dustDragPointer) return;
            _dustPalettePosition = e.GetPosition(DustFloatingHost) - _dustDragOffset;
            LayoutDustPalette();
            e.Handled = true;
        };
        DustPaletteHeader.PointerReleased += (_, e) =>
        {
            if (e.Pointer != _dustDragPointer) return;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        DustPaletteHeader.PointerCaptureLost += (_, _) => _dustDragPointer = null;
        Loc.Changed += UpdateDustPaletteLabels;
        Closed += (_, _) => Loc.Changed -= UpdateDustPaletteLabels;
        UpdateDustPaletteLabels();
    }

    private void UpdateDustPaletteLabels()
    {
        string label = Loc.T(_dustCollapsed ? "展开面板" : "收起面板");
        ToolTip.SetTip(DustPaletteCollapseBtn, label);
        AutomationProperties.SetName(DustPaletteCollapseBtn, label);
        if (_dustWindow != null) _dustWindow.Title = Loc.T("除尘修复");
    }

    private void UpdateDustPalette()
    {
        bool floating = DustToolbar.IsVisible && _dustWindow == null;
        if (!floating) _dustDragPointer?.Capture(null);
        DustFloatingPalette.IsVisible = floating;
        DustPaletteHeader.IsVisible = _dustWindow == null;
        DustDockHeader.IsVisible = _dustWindow != null;
        DustPaletteBody.IsVisible = !_dustCollapsed || _dustWindow != null;
        if (_dustWindow != null) DustPaletteBody.MaxHeight = double.PositiveInfinity;
        LayoutDustPalette();
        UpdateManagedOverlay();
    }

    private void LayoutDustPalette()
    {
        var area = DustFloatingHost.Bounds.Size;
        if (!DustFloatingPalette.IsVisible || area.Width <= 0 || area.Height <= 0) return;
        DustPaletteBody.MaxHeight = Math.Clamp(area.Height - 140, 240, 560);
        // Follow the current workflow's viewport until the user places the palette.
        if (_dustPalettePosition is not { } position)
        {
            if (PreviewViewport.Bounds.Width <= 0 ||
                PreviewViewport.TranslatePoint(new Point(PreviewViewport.Bounds.Width, 0), DustFloatingHost) is not { } edge) return;
            position = new Point(edge.X - DustFloatingPalette.Width - 14, edge.Y + 14);
        }
        double x = Math.Clamp(position.X, 8, Math.Max(8, area.Width - DustFloatingPalette.Width - 8));
        double y = Math.Clamp(position.Y, 8, Math.Max(8, area.Height - DustFloatingPalette.Bounds.Height - 8));
        if (_dustPalettePosition.HasValue) _dustPalettePosition = new Point(x, y);
        Canvas.SetLeft(DustFloatingPalette, x);
        Canvas.SetTop(DustFloatingPalette, y);
    }

    private void OnToggleDustPalette(object? sender, RoutedEventArgs e)
    {
        _dustCollapsed = !_dustCollapsed;
        DustPaletteBody.IsVisible = !_dustCollapsed;
        UpdateDustPaletteLabels();
    }

    private void OnCloseDustPalette(object? sender, RoutedEventArgs e) => CloseDustToolbar();

    private void OnDockDust(object? sender, RoutedEventArgs e) => _dustWindow?.Close();

    private void OnDetachDust(object? sender, RoutedEventArgs e)
    {
        if (_dustWindow != null || !DustToolbar.IsVisible || Vm is not { } vm) return;
        var window = new Window
        {
            Title = Loc.T("除尘修复"), Width = 324, Height = 560, MinWidth = 280, MinHeight = 360,
            DataContext = vm, RequestedThemeVariant = ActualThemeVariant
        };
        _dustWindow = window;
        DustFloatingPalette.Child = null;
        window.Content = DustPaletteContent;
        UpdateDustPalette();
        window.AddHandler(KeyDownEvent, OnDetachedDustKeyDown, RoutingStrategies.Tunnel);
        window.AddHandler(KeyUpEvent, OnDustKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Deactivated += (_, _) => EndDustComparison();
        window.Closed += (_, _) =>
        {
            window.Content = null;
            _dustWindow = null;
            DustFloatingPalette.Child = DustPaletteContent;
            UpdateDustPalette();
        };
        window.Show(this);
    }

    private void OnDetachedDustKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !DustToolbar.IsVisible || IsTextEditing(e.Source as IInputElement) ||
            IsTextEditing(_dustWindow?.FocusManager?.GetFocusedElement())) return;
        if (e.Key is Key.A or Key.K or Key.H or Key.OemOpenBrackets or Key.OemCloseBrackets or Key.Delete or Key.Escape ||
            (e.Key is Key.Z or Key.Y && e.KeyModifiers.HasFlag(Accel)))
            OnKeyDown(e);
    }
}
