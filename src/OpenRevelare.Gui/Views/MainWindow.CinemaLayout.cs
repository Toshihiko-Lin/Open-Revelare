using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private double _cinemaNoticeHeight;

    private void OnCinemaViewportResized(object? sender, SizeChangedEventArgs e)
    {
        // Native presenters dock notices above the viewer. Floating notices use no row height.
        if (PreviewWorkspace.RowDefinitions[1].ActualHeight != _cinemaNoticeHeight) UpdateWorkspaceLayout();
    }

    private void UpdateFocusLutBar()
    {
        bool compact = CinemaFocusViewerBtn.IsChecked == true && Vm is { IsCinemaDiWorkflow: true, HasLutImport: false };
        FocusLutBar.IsVisible = compact;
        FullLutDeck.IsVisible = !compact;
        StockCards.IsVisible = LutCategoryBar.IsVisible = !compact;
        Vm?.SetCinemaStockGalleryVisible(StockDeck.IsVisible && !compact);
    }

    private void OnExpandFocusLut(object? sender, RoutedEventArgs e)
    {
        CinemaFocusViewerBtn.IsChecked = false;
        UpdateWorkspaceLayout();
    }

    private void OnCinemaFocusChanged(object? sender, RoutedEventArgs e) => UpdateWorkspaceLayout();

    private void ConfigureCinema(bool active, double width, double height)
    {
        bool switching = GradingConsole.IsVisible != active;
        GradingConsole.IsVisible = SerialGraph.IsVisible = DiTimelineContainer.IsVisible = active;
        InspectorWorkspace.IsVisible = !active && Vm?.IsLibraryMode != true;
        InspectorSplitter.IsVisible = !active;
        ConsoleScale.IsVisible = active;
        Grid.SetColumn(CinemaWorkspace, active ? 0 : 2);
        Grid.SetColumnSpan(CinemaWorkspace, active ? 5 : 1);
        if (switching)
        {
            if (active) PreviewViewport.SizeChanged += OnCinemaViewportResized;
            else PreviewViewport.SizeChanged -= OnCinemaViewportResized;
            ApplyScopeHeight();
        }

        var settings = Settings.Current;
        bool focus = active && CinemaFocusViewerBtn.IsChecked == true && Vm?.HasLutImport != true;
        bool hasCinemaTool = active && ((DustToolbar.IsVisible && _dustWindow == null) ||
                                        (IsCropPanelOpen && _cropWindow == null));
        double toolWidth = Math.Min(settings.CinemaToolWidth ?? 312, Math.Max(260, width - 420 - 6));
        // Prefer the full viewer at laptop widths. Wider desks still need a 420 DIP floor
        // when the user has enlarged either side pane.
        bool autoRibbonForTool = hasCinemaTool && (width <= 1440 || width - toolWidth - 6 - settings.DiGraphWidth - 6 < 420);
        bool ribbon = width < 1040 || settings.DiGraphCollapsed || focus || autoRibbonForTool;
        bool two = width < 960;
        double ribbonHeight = active && ribbon ? 46 : 0;
        double consoleGrip = active && !focus ? 6 : 0;
        double workspaceHeight = height - ((Border)NavigationBar.Parent!).Height - StatusBar.Height;
        _cinemaNoticeHeight = PreviewWorkspace.RowDefinitions[1].ActualHeight;
        double budget = workspaceHeight - PreviewToolbar.Height - ribbonHeight - consoleGrip - _cinemaNoticeHeight;
        const double collapsedTimeline = 28;
        double preferredHeight = focus ? (height <= 740 ? 116 : 120) :
            settings.DiConsoleHeight != 256 ? settings.DiConsoleHeight :
            width < 1120 ? 220 : width < 1360 ? 232 : width < 1680 ? 240 : 256;
        const double timelineGrip = 6;
        double expanded = TimelineHeight(width, settings);
        double remaining = budget - preferredHeight - timelineGrip;
        bool fits = remaining - expanded >= 256;
        bool? manualExpanded = settings.DiTimelineManualExpanded
            ?? (settings.DiTimelineCollapsed ? false : settings.DiTimelineResized ? true : (bool?)null);
        bool canExpand = !focus && budget - timelineGrip >= 240 + 180 + 68;
        _timelineCollapsed = !canExpand || !(manualExpanded ?? (width > 1360 && height > 820 && fits));
        DiGraphSplitter.IsVisible = active && !ribbon;
        DiTimelineSplitter.IsVisible = DiTimelineList.IsVisible = active && !_timelineCollapsed;
        DiConsoleSplitter.IsVisible = active && !focus;
        DiLeftSplitter.IsVisible = active;
        DiRightSplitter.IsVisible = active && !two;
        if (!DiTimelineList.IsVisible) _lastTimelineFrame = null;
        var rows = CinemaWorkspace.RowDefinitions;
        var cols = CinemaWorkspace.ColumnDefinitions;
        cols[1].Width = new(DiGraphSplitter.IsVisible ? 6 : 0);
        // Keep at least 560 DIP for the preview without overwriting the preferred panel width.
        double graphWidth = Math.Min(settings.DiGraphWidth, Math.Max(190, width - 560 - 6));
        cols[2].Width = new(DiGraphSplitter.IsVisible ? graphWidth : 0);
        CinemaToolSplitter.IsVisible = CinemaToolPane.IsVisible = hasCinemaTool;
        cols[3].Width = new(hasCinemaTool ? 6 : 0);
        cols[4].Width = new(hasCinemaTool ? toolWidth : 0);
        rows[0].Height = new(ribbonHeight);
        Grid.SetRow(GraphTitle, ribbon ? 1 : 0);
        Grid.SetColumn(GraphHeader, ribbon ? 2 : 1);
        Grid.SetRow(GraphHeader, ribbon ? 1 : 0);
        Grid.SetColumnSpan(GraphHeader, ribbon ? 1 : 2);
        Grid.SetColumn(GraphSlot, ribbon ? 1 : 0);
        Grid.SetColumnSpan(GraphSlot, ribbon ? 1 : 3);
        Vm?.SetCinemaNodePreviewsVisible(active && !ribbon);
        rows[2].Height = new(DiTimelineSplitter.IsVisible ? timelineGrip : 0);
        rows[4].Height = new(consoleGrip);
        if (!active)
        {
            ScopeHeader.Classes.Set("compactScope", false);
            rows[3].Height = rows[5].Height = new(0);
            return;
        }

        // A manual expansion can borrow space from the console, down to its normal minimum.
        budget -= rows[2].Height.Value;
        double timeline = _timelineCollapsed ? collapsedTimeline : ClampTimelineDragHeight(expanded, budget - 180);
        rows[3].Height = new(timeline);
        double room = Math.Max(1, budget - timeline - 240);
        double consoleHeight = Math.Min(preferredHeight, room);
        GradingConsole.Width = width;
        GradingConsole.Height = consoleHeight;
        GradingConsole.Classes.Set("focusConsole", focus);
        GradingConsole.Classes.Set("compactConsole", focus || consoleHeight < 192);
        ConsoleScale.LayoutTransform = null;
        TrimScale.LayoutTransform = null;
        rows[5].Height = new(consoleHeight);
        TimelineToggle.IsEnabled = canExpand;
        RefreshTimeline();
        SetGraphLayout(ribbon);
        FoldGraph.IsVisible = !focus && !autoRibbonForTool && width >= 1040;
        GraphTitle.IsVisible = ribbon ? width >= 960 : graphWidth >= 310;

        Grid.SetColumn(CinemaScopes, two ? 2 : 4);
        CinemaScopes.Margin = new Thickness(0, two ? 28 : 0, 0, 0);
        ScopesTab.IsVisible = two;
        if (!two && ScopesTab.IsChecked == true) StockTab.IsChecked = true;
        UpdateDeckVisibility();
    }

    private void LayoutTrimDeck(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        double height = size.Height;
        TrimCurvesScroll.MaxHeight = TrimSlidersScroll.MaxHeight = height;
        bool compact = GradingConsole.Classes.Contains("focusConsole") || height < 192;
        bool colour = Vm?.IsColourRoll == true;
        bool wide = size.Width >= 620 && !compact && colour;
        double deckWidth = Math.Min(size.Width, wide
            ? Math.Clamp(height * 4.4, 720, 1080)
            : Math.Clamp(height * 3.1, 620, 820));
        double curveWidth = Math.Clamp(Math.Min(height - 10, deckWidth * (wide ? .33 : .44)), 146, 280);
        double gap = wide ? 14 : deckWidth < 460 ? 10 : deckWidth >= 660 ? 20 : 16;
        // Leave 168 DIP for the sliders plus the scrollbar when both share the narrow pane.
        if (colour && !wide) curveWidth = Math.Min(curveWidth, Math.Max(146, deckWidth - gap - 184));
        double wheelsWidth = wide ? deckWidth - curveWidth - 2 * gap - Math.Clamp(deckWidth * .29, 176, 275) : 0;
        TrimDeck.Width = wide ? deckWidth : Math.Min(deckWidth, curveWidth + gap + 460);
        TrimDeck.ColumnDefinitions[1].Width = new(gap);
        TrimDeck.ColumnDefinitions[2].Width = new(wheelsWidth);
        TrimDeck.ColumnDefinitions[3].Width = new(wide ? gap : 0);
        DiCurvesHost.Width = curveWidth;
        DiCurvesHost.Height = Math.Clamp(height - 4, compact ? 100 : 168, Math.Min(260, curveWidth + 44));

        if (wide) WorkspaceControlHost.Transfer(TrimWheelsHost, TrimWheelsSlot);
        else WorkspaceControlHost.Transfer(TrimWheelsHost, TrimRightStack, 0);
        double rightWidth = TrimDeck.Width - curveWidth - gap;
        double diameter = wide
            ? Math.Clamp(Math.Min(height - 54, wheelsWidth / 3 - 8), 64, 118)
            : Math.Clamp(Math.Min(height - 50, (rightWidth - 20) / 3), 44, 88);
        DiWheelShadows.Width = DiWheelMidtones.Width = DiWheelHighlights.Width = diameter;
        DiWheelShadows.Height = DiWheelMidtones.Height = DiWheelHighlights.Height = diameter;
    }

    private void LayoutCinemaDeck(double width, bool two)
    {
        var settings = Settings.Current;
        const double minLeft = 300, minRight = 200;
        // Keep 340 DIP for the trim controls inside the center column's 6 DIP side margins.
        double minCenter = TrimDeck.IsVisible ? 352 : 240;
        double preferredLeft = !two && width < 1040 && settings.DiConsoleLeftWidth == 380 ? 314 : settings.DiConsoleLeftWidth;
        double preferredRight = width < 1040 && settings.DiConsoleRightWidth == 368 ? 260 : settings.DiConsoleRightWidth;
        double available = two ? Math.Max(minLeft, width - 6 - 340) : Math.Max(minLeft + minRight, width - 12 - minCenter);
        double right = two ? 0 : Math.Clamp(preferredRight, minRight, available - minLeft);
        double left = Math.Clamp(preferredLeft, minLeft, available - right);
        var deck = GradingConsole.ColumnDefinitions;
        deck[0].Width = new(left);
        deck[1].Width = new(6);
        deck[3].Width = new(two ? 0 : 6);
        deck[4].Width = new(right);
        ScopeHeader.Classes.Set("compactScope", !two && right < 250);
    }

    private void OnGraphFold(object? sender, RoutedEventArgs e)
    {
        Settings.Current.DiGraphCollapsed = !Settings.Current.DiGraphCollapsed;
        Settings.Save();
        UpdateWorkspaceLayout();
    }

    private void SetupCinemaGrips()
    {
        var settings = Settings.Current;
        void Attach(Border grip, Dock pane, Func<double> size, Action<double?> set) =>
            PaneGrip.Attach(grip, pane, size, value =>
            {
                set(value);
                UpdateWorkspaceLayout();
            });

        Attach(CinemaToolSplitter, Dock.Right, () => CinemaToolPane.Bounds.Width, v => settings.CinemaToolWidth = v ?? 312);
        Attach(DiGraphSplitter, Dock.Right, () => SerialGraph.Bounds.Width, v => settings.DiGraphWidth = v ?? Settings.DefaultDiGraphWidth);
        Attach(DiConsoleSplitter, Dock.Bottom, () => CinemaWorkspace.RowDefinitions[5].ActualHeight,
            v => settings.DiConsoleHeight = v ?? 256);
        Attach(DiTimelineSplitter, Dock.Bottom, () => DiTimelineContainer.Bounds.Height, v =>
        {
            settings.DiTimelineResized = v.HasValue;
            settings.DiTimelineHeight = v ?? 108;
        });
        Attach(DiLeftSplitter, Dock.Left, () => GradingConsole.ColumnDefinitions[0].ActualWidth, v => settings.DiConsoleLeftWidth = v ?? 380);
        Attach(DiRightSplitter, Dock.Right, () => GradingConsole.ColumnDefinitions[4].ActualWidth, v => settings.DiConsoleRightWidth = v ?? 368);
    }
}
