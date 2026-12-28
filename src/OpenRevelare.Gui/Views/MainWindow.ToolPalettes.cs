using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private readonly ToolPalette _dustPalette, _cropPalette;
    private Window? _dustWindow, _cropWindow;
    private bool IsDarkroomCropLayout => Vm?.IsDarkroomWorkflow == true && DarkroomWorkspace.IsVisible;
    private string CropTitle => Loc.T(IsDarkroomCropLayout ? "暗房裁切辅助" : "裁切与构图");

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
