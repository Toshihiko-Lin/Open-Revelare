using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private readonly ToolPalette _dustPalette, _cropPalette;
    private Window? _dustWindow, _cropWindow;
    private bool IsDarkroomCropLayout => Vm?.IsDarkroomWorkflow == true && DarkroomWorkspace.IsVisible;
    private string CropTitle => Loc.T(IsDarkroomCropLayout ? "暗房裁切辅助" : "裁切与构图");

    // The placement belongs to the floating shell, independent of where its content lives.
    private sealed class ToolPalette
    {
        private readonly MainWindow _owner;
        private readonly Border _shell, _header, _body, _dockHeader;
        private readonly Button _collapse;
        private Point? _position;
        private Point _offset;
        private IPointer? _pointer;
        private bool _collapsed;

        public ToolPalette(MainWindow owner, Border shell, Border header, Border body, Border dockHeader, Button collapse)
        {
            (_owner, _shell, _header, _body, _dockHeader, _collapse) = (owner, shell, header, body, dockHeader, collapse);
            owner.DustFloatingHost.SizeChanged += (_, _) => Layout();
            owner.PreviewViewport.SizeChanged += (_, _) => Layout();
            shell.SizeChanged += (_, _) => Layout();
            header.PointerPressed += (_, e) =>
            {
                if (_pointer != null || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed ||
                    (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null) return;
                _offset = e.GetPosition(shell);
                _pointer = e.Pointer;
                e.Pointer.Capture(header);
                e.Handled = true;
            };
            header.PointerMoved += (_, e) =>
            {
                if (e.Pointer != _pointer) return;
                _position = e.GetPosition(owner.DustFloatingHost) - _offset;
                Layout();
                e.Handled = true;
            };
            header.PointerReleased += (_, e) =>
            {
                if (e.Pointer != _pointer) return;
                e.Pointer.Capture(null);
                e.Handled = true;
            };
            header.PointerCaptureLost += (_, _) => _pointer = null;
            collapse.Click += (_, _) =>
            {
                _collapsed = !_collapsed;
                body.IsVisible = !_collapsed;
                RefreshLabel();
            };
        }

        public void RefreshLabel()
        {
            string label = Loc.T(_collapsed ? "展开面板" : "收起面板");
            ToolTip.SetTip(_collapse, label);
            AutomationProperties.SetName(_collapse, label);
        }

        public void Show(bool active, bool cinema, bool detached)
        {
            bool floating = active && !cinema && !detached;
            if (!floating) _pointer?.Capture(null);
            _shell.IsVisible = _header.IsVisible = floating;
            _dockHeader.IsVisible = detached;
            _body.IsVisible = !floating || !_collapsed;
            if (!floating) _body.MaxHeight = double.PositiveInfinity;
            Layout();
        }

        private void Layout()
        {
            var host = _owner.DustFloatingHost;
            var area = host.Bounds.Size;
            if (!_shell.IsVisible || area.Width <= 0 || area.Height <= 0) return;
            _body.MaxHeight = Math.Clamp(area.Height - 140, 0, 560);
            if (_position is not { } position)
            {
                var viewport = _owner.PreviewViewport;
                if (viewport.Bounds.Width <= 0 ||
                    viewport.TranslatePoint(new Point(viewport.Bounds.Width, 0), host) is not { } edge) return;
                position = new Point(edge.X - _shell.Width - 14, edge.Y + 14);
            }
            double x = Math.Clamp(position.X, 8, Math.Max(8, area.Width - _shell.Width - 8));
            double y = Math.Clamp(position.Y, 8, Math.Max(8, area.Height - _shell.Bounds.Height - 8));
            if (_position.HasValue) _position = new Point(x, y);
            Canvas.SetLeft(_shell, x);
            Canvas.SetTop(_shell, y);
        }
    }

    private void InitializeToolPalettes()
    {
        DustToolbar.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            SyncLoupe();
            UpdateWorkspaceLayout();
        };
        Loc.Changed += UpdateToolLabels;
        Closed += (_, _) =>
        {
            Loc.Changed -= UpdateToolLabels;
            if (IsCropPanelOpen) ExitMode();
        };
        UpdateToolLabels();
    }

    private void UpdateToolLabels()
    {
        _dustPalette.RefreshLabel();
        _cropPalette.RefreshLabel();
        UpdateToolTitles();
    }

    private void UpdateToolTitles()
    {
        CropPaletteTitle.Text = CropTitle;
        CinemaToolTitle.Text = DustToolbar.IsVisible ? Loc.T("除尘修复") : CropTitle;
        if (_dustWindow != null) _dustWindow.Title = Loc.T("除尘修复");
        if (_cropWindow != null) _cropWindow.Title = CropTitle;
    }

    private void UpdateToolHosts(bool cinema)
    {
        bool dust = DustToolbar.IsVisible;
        bool crop = IsCropPanelOpen;
        // Return the old occupant before assigning the shared tile to the next tool.
        if (_dustWindow == null && !(cinema && dust)) WorkspaceControlHost.Transfer(DustPaletteContent, DustFloatingPalette);
        if (_cropWindow == null && !(cinema && crop)) WorkspaceControlHost.Transfer(CropPaletteContent, CropFloatingPalette);
        if (CinemaToolPane.IsVisible)
            WorkspaceControlHost.Transfer(dust ? DustPaletteContent : CropPaletteContent, CinemaToolHost);

        _dustPalette.Show(dust, cinema, _dustWindow != null);
        _cropPalette.Show(crop, cinema, _cropWindow != null);
        bool lean = IsDarkroomCropLayout;
        CropAspectPresetSection.IsVisible = CropRotationSliderSection.IsVisible = !lean;
        DarkroomCropInteractiveHint.IsVisible = lean;
        if (dust || crop) UpdateToolTitles();
        UpdateManagedOverlay();
    }

    private void OnCloseDustPalette(object? sender, RoutedEventArgs e) => CloseDustToolbar();
    private void OnCloseCropPalette(object? sender, RoutedEventArgs e) => CancelCropDraft();
    private void OnDockDust(object? sender, RoutedEventArgs e) => _dustWindow?.Close();
    private void OnDockCrop(object? sender, RoutedEventArgs e) => _cropWindow?.Close();

    private void OnDetachCinemaTool(object? sender, RoutedEventArgs e)
    {
        if (DustToolbar.IsVisible) OnDetachDust(sender, e);
        else OnDetachCrop(sender, e);
    }

    private void OnCloseCinemaTool(object? sender, RoutedEventArgs e)
    {
        if (DustToolbar.IsVisible) CloseDustToolbar();
        else CancelCropDraft();
    }

    private void OnDetachDust(object? sender, RoutedEventArgs e)
    {
        if (_dustWindow != null || !DustToolbar.IsVisible || Vm == null) return;
        _dustWindow = new Window { Title = Loc.T("除尘修复"), Width = 324, Height = 560, MinWidth = 280, MinHeight = 360 };
        _dustWindow.AddHandler(KeyDownEvent, OnDetachedDustKeyDown, RoutingStrategies.Tunnel);
        _dustWindow.AddHandler(KeyUpEvent, OnDustKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        _dustWindow.Deactivated += (_, _) => EndDustComparison();
        ShowToolWindow(_dustWindow, DustPaletteContent, () => _dustWindow = null);
    }

    private void OnDetachCrop(object? sender, RoutedEventArgs e)
    {
        if (_cropWindow != null || !IsCropPanelOpen || Vm == null) return;
        _cropWindow = new Window
        {
            Title = CropTitle, Width = 316, Height = IsDarkroomCropLayout ? 400 : 520, MinWidth = 276, MinHeight = 320
        };
        _cropWindow.AddHandler(KeyDownEvent, OnDetachedCropKeyDown, RoutingStrategies.Tunnel);
        ShowToolWindow(_cropWindow, CropPaletteContent, () => _cropWindow = null);
    }

    private void ShowToolWindow(Window window, Control content, Action clearWindow)
    {
        window.DataContext = Vm;
        window.RequestedThemeVariant = ActualThemeVariant;
        WorkspaceControlHost.Detach(content);
        window.Content = content;
        window.Closed += (_, _) =>
        {
            window.Content = null;
            clearWindow();
            UpdateWorkspaceLayout();
        };
        UpdateWorkspaceLayout();
        window.Show(this);
    }

    private void OnDetachedCropKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !IsCropPanelOpen || IsTextEditing(e.Source as IInputElement) ||
            IsTextEditing(_cropWindow?.FocusManager?.GetFocusedElement())) return;
        if (e.Key == Key.Escape || (e.Key is Key.Z or Key.Y && e.KeyModifiers.HasFlag(Accel)))
            OnKeyDown(e);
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
