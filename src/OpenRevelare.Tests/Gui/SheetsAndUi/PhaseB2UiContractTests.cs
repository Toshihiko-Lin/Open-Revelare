using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(OpenRevelare.Tests.WorkbenchTestApp))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OpenRevelare.Tests;

public static class WorkbenchTestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

[CollectionDefinition("Workbench controls", DisableParallelization = true)]
public sealed class WorkbenchControlCollection { }

[Collection("Workbench controls")]
public sealed class PhaseB2UiContractTests
{
    [AvaloniaFact]
    public void Import_tray_validates_mixed_sources_and_tracks_film_and_destination()
    {
        var dialog = new ImportDialog(["one.tif", "two.tif"], true);
        dialog.Show();
        try
        {
            Assert.InRange(dialog.FileList.Bounds.Height, 64, 90);
            Assert.True(dialog.DestinationRow.IsEffectivelyVisible);
            foreach (int index in new[] { 1, 2, 3, 0 })
            {
                dialog.FindControl<RadioButton>($"Film{index}")!.IsChecked = true;
                Assert.Equal(index, dialog.FilmTypeChoice);
                Assert.Equal(index is 1 or 3, dialog.PositiveImportHint.IsVisible);
            }
            dialog.Files.Add("camera.CR3");
            Assert.False(dialog.OkBtn.IsEnabled);
            Assert.True(dialog.ReadyHint.IsVisible);
            dialog.Files.RemoveAt(2);
            Assert.True(dialog.OkBtn.IsEnabled);
            dialog.SplitChk.IsChecked = true;
            Assert.Equal(Loc.T("分割…"), dialog.OkBtn.Content);
            dialog.RgbLightChoice.IsChecked = true;
            Assert.True(dialog.RgbCalibrationPanel.IsVisible);
            Assert.True(dialog.CalRow.IsVisible);
            Assert.False(dialog.OkBtn.IsEnabled);
            dialog.CurrentRollChoice.IsChecked = true;
            Assert.False(dialog.ImportProcessingOptions.IsVisible);
            Assert.False(dialog.LightSourceSection.IsVisible);
            Assert.True(dialog.OkBtn.IsEnabled);
            dialog.Files.Clear();
            Assert.True(dialog.EmptyDropHint.IsVisible);
            Assert.False(dialog.OkBtn.IsEnabled);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Split_single_strip_fits_and_keeps_preview_rotation_separate_from_output()
    {
        var plan = StripPlan.FromRects("one.tif", false, [new(0, 0, 1, 1)], 0, 1);
        var dialog = new SplitDialog([plan]);
        dialog.Show();
        try
        {
            Assert.False(dialog.Queue.IsVisible);
            Assert.Equal(Loc.T("适应窗口"), dialog.ZoomLbl.Text);
            dialog.PreviewLeft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, plan.FrameQuarterTurns[0]);
            dialog.SkipChk.IsChecked = true;
            dialog.SkipChk.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(plan.Skipped);
            Assert.False(dialog.OrientationRow.IsVisible);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Archive_facet_toggles_by_space_and_can_be_removed_independently()
    {
        var vm = new LibraryViewModel { IsEmpty = false };
        var facet = new FilterFacet("胶卷", roll => roll.FilmStock);
        var option = new FilterOption("Portra", 2, () => { });
        facet.Options.Add(option);
        vm.Facets.Add(facet);
        var window = new Window { Content = new LibraryView { DataContext = vm }, Width = 900, Height = 500 };
        window.Show();
        try
        {
            var row = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Classes.Contains("facetRow"));
            Assert.True(row.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.Same(option, Assert.Single(vm.ActiveFilters));
            vm.SearchText = "test";
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext == option && b is not CheckBox)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(option.IsChecked);
            Assert.Equal("test", vm.SearchText);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Loaded_image_suppresses_only_the_empty_roll_prompt()
    {
        using var vm = new MainViewModel();
        Assert.False(string.IsNullOrWhiteSpace(vm.DisplayStatus));
        vm.HasImage = true;
        Assert.Empty(vm.DisplayStatus);
        vm.StatusText = "Frame 2";
        Assert.Equal(vm.StatusText, vm.DisplayStatus);
    }

    private static void AssertSpine(MainWindow window, SliderRow[] rows)
    {
        double[] Edges(SliderRow row)
        {
            var slider = row.FindControl<Slider>("Sld")!;
            var spin = row.FindControl<NumericUpDown>("Spin")!;
            Assert.True(slider.Bounds.Width > 0);
            double X(Control control, double fraction) =>
                control.TranslatePoint(new Point(control.Bounds.Width * fraction, 0), window)!.Value.X;
            return [X(slider, 0), X(slider, .5), X(slider, 1), X(spin, 1)];
        }
        var reference = Edges(rows[0]);
        foreach (var row in rows.Skip(1))
            foreach (var (expected, actual) in reference.Zip(Edges(row)))
                Assert.InRange(Math.Abs(expected - actual), 0, 1);
    }

    [AvaloniaFact]
    public void Develop_spine_scope_defaults_and_roll_summary_follow_the_active_workbench()
    {
        using var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        var settings = Settings.Current;
        var saved = (settings.ScopeResized, settings.ScopeHeight);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 840 };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        try
        {
            (settings.ScopeResized, settings.ScopeHeight) = (false, ScopeSizing.DefaultHeight);
            window.Show();
            window.UpdateLayout();
            var plot = Get<Grid>("ScopePlotHost");
            Assert.Equal(112, plot.Height);
            Assert.Equal(4, Get<TabStrip>("ScopeSwitcher").Items.Count);
            Assert.NotNull(Get<ToggleButton>("ClippingBtn").ContextFlyout);
            string[] keys = ["ExposureEv", "Contrast", "Highlights", "Shadows", "White", "Black", "Temp", "Tint"];
            AssertSpine(window, keys.Select(key => Get<SliderRow>("Develop" + key)).ToArray());
            var tabs = Get<TabControl>("PanelTabs");
            tabs.SelectedItem = Get<TabItem>("InfoPage");
            window.UpdateLayout();
            Assert.False(Get<Border>("ScopeBezel").IsVisible);
            var summary = Get<TextBlock>("RollSummary");
            var form = Get<StackPanel>("RollNotesForm");
            Assert.Equal(Loc.T("未填写卷信息"), summary.Text);
            Assert.False(form.IsVisible);
            var edit = Get<ToggleButton>("EditRollNotes");
            edit.IsChecked = true;
            Assert.True(form.IsVisible);
            Assert.False(summary.IsVisible);
            vm.Notes.FilmStock = "Portra";
            vm.Notes.FilmIso = "400";
            vm.Notes.Location = "Paris";
            edit.IsChecked = false;
            Assert.Equal("Portra · ISO 400" + Environment.NewLine + "Paris", summary.Text);
            Assert.True(summary.IsVisible);
            tabs.SelectedItem = Get<TabItem>("WorkbenchPage");
            Assert.True(Get<Border>("ScopeBezel").IsVisible);
            vm.EnterFilmCalibration();
            Assert.Equal(128, plot.Height);
            var capturePrep = Get<Expander>("CapturePrep");
            Assert.True(capturePrep.IsExpanded);
            var lens = Get<Expander>("LensCorrectionExpander");
            Assert.Same(lens, Get<Border>("FilmCalibrationLensHost").Child);
            Assert.False(lens.IsExpanded);
            Assert.DoesNotContain(Get<TabItem>("WorkbenchPage"), lens.GetVisualAncestors());
            vm.FilmTypeIndex = 1;
            window.UpdateLayout();
            Assert.Same(lens, Get<Border>("LegacyCalibrationLensHost").Child);
            vm.FilmTypeIndex = 0;
            window.UpdateLayout();
            Assert.Same(lens, Get<Border>("FilmCalibrationLensHost").Child);
            Assert.Equal(vm.DMinLevel.ToString("F3"), Get<TextBlock>("DMinLevelReadout").Text);
            Assert.Equal(vm.DMaxLevel.ToString("F3"), Get<TextBlock>("DMaxLevelReadout").Text);
            vm.EnterDevelop();
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            window.UpdateLayout();
            Assert.Same(Get<StackPanel>("CinemaScopes"), Get<Border>("ScopeBezel").Parent);
            Assert.Equal(Get<StackPanel>("CinemaScopes").Bounds.Height - 84, plot.Height);
            vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
            Assert.Equal(96, plot.Height);
            settings.ScopeResized = true;
            vm.RenderWorkflow = RenderWorkflowMode.Modern;
            Assert.Equal(156, plot.Height);
            Get<ToggleButton>("ScopeCollapseBtn").IsChecked = false;
            tabs.SelectedItem = Get<TabItem>("InfoPage");
            tabs.SelectedItem = Get<TabItem>("WorkbenchPage");
            Assert.False(Get<Border>("ScopeBezel").IsVisible);
        }
        finally
        {
            (settings.ScopeResized, settings.ScopeHeight) = saved;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Automatic_mat_tracks_theme_and_fixed_viewing_conditions_survive_switches()
    {
        var app = Avalonia.Application.Current!;
        var theme = app.RequestedThemeVariant;
        string saved = Settings.Current.ViewerBackground;
        Color Mat() => Assert.IsAssignableFrom<ISolidColorBrush>(app.Resources["ViewerBrush"]).Color;
        try
        {
            Settings.Current.ViewerBackground = new Settings.Model().ViewerBackground;
            App.ApplyTheme("light");
            Assert.Equal(Color.Parse("#D8D8D8"), Mat());
            App.ApplyTheme("dark");
            Assert.Equal(Color.Parse("#262626"), Mat());
            Settings.Current.ViewerBackground = "#5E5E5E";
            App.ApplyTheme("light");
            Assert.Equal(Color.Parse("#5E5E5E"), Mat());
            App.ApplyViewerBackground("#0E0F11");
            Assert.Equal(Color.Parse("#101010"), Mat());
        }
        finally
        {
            Settings.Current.ViewerBackground = saved;
            app.RequestedThemeVariant = theme;
            App.ApplyViewerBackground();
        }
    }

    [AvaloniaFact]
    public void Cinema_curve_editor_keeps_undo_after_workflow_switches()
    {
        using var vm = new MainViewModel();
        // Seed a loaded frame without starting a decoder in the headless dispatcher.
        var frame = new RollFrame(PhaseBRoll.Source());
        var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "test",
            CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
        var source = new WorkingFrame(new ImageBuffer(32, 24), WorkingSpaceId.LinearAcesCgV1,
            WorkingAdmission.LegacyUncharacterizedPassthrough, new SourceDescriptor("test", "test", encoding, "test"));
        vm.Frames.Add(frame);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(MainViewModel).GetField("_currentFrame", flags)!.SetValue(vm, frame);
        typeof(MainViewModel).GetField("_previewWorking", flags)!.SetValue(vm, source);
        typeof(MainViewModel).GetField("_paramsLoaded", flags)!.SetValue(vm, true);
        vm.HasImage = true;
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        try
        {
            var editor = window.FindControl<CurveEditor>("Curves")!;
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            var preserve = editor.FindControl<CheckBox>("PreserveChk")!;
            preserve.IsChecked = false;
            Assert.False(vm.RenderParamsForTest().CurvePreserveHue);
            Assert.True(window.FindControl<Control>("DiModified03")!.IsVisible);
            vm.RenderWorkflow = RenderWorkflowMode.Modern;
            vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            Assert.False(preserve.IsChecked);
            preserve.IsChecked = true;
            vm.Undo();
            Assert.False(preserve.IsChecked);
            vm.Redo();
            Assert.True(preserve.IsChecked);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Cinema_nodes_share_tracks_and_keep_one_editor_and_monitor()
    {
        using var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 840 };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        var curves = Get<Expander>("WorkflowCurves");
        var editor = Get<CurveEditor>("Curves");
        var standard = Get<Border>("StandardCurvesHost");
        Assert.Same(curves, standard.Child);
        try
        {
            window.Show();
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            window.UpdateLayout();
            var delivery = Get<Grid>("TrimDeck");
            Assert.False(delivery.IsVisible);
            Assert.False(Get<Grid>("InspectorWorkspace").IsVisible);
            Assert.Null(standard.Child);
            Assert.Same(curves, Get<Border>("DiCurvesHost").Child);
            Get<Button>("DiStage03").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(delivery.IsVisible);
            window.UpdateLayout();
            Assert.Contains(delivery, editor.GetVisualAncestors());
            Assert.Same(vm, editor.DataContext);
            var log = Get<ToggleButton>("ViewLogBtn");
            Assert.Same(log, Assert.Single(window.GetVisualDescendants().OfType<ToggleButton>(),
                button => Equals(button.Content, log.Content)));
            Assert.DoesNotContain(Get<Grid>("StockDeck"), log.GetVisualAncestors());
            var navigator = Get<Grid>("SerialGraph");
            Assert.True(navigator.IsEffectivelyVisible);
            Assert.DoesNotContain(Get<ScrollViewer>("PanelScroll"), navigator.GetVisualAncestors());
            var deck = Get<Grid>("PrinterLightDeck");
            var rows = deck.GetVisualDescendants().OfType<SliderRow>().ToArray();
            Assert.Equal(2, rows.Length);
            foreach (var row in rows)
            {
                var spin = row.FindControl<NumericUpDown>("Spin")!;
                Assert.Equal(60, spin.Bounds.Width);
                Assert.InRange(Math.Abs(spin.TranslatePoint(new Point(spin.Bounds.Width, 0), deck)!.Value.X - deck.Bounds.Width), 0, 1);
            }
            AssertSpine(window, rows[..2]);
            Assert.Equal(3, deck.GetVisualDescendants().OfType<PrinterLightFader>().Count());
            Assert.Single(deck.GetVisualDescendants().OfType<PrinterLightWheel>());
            foreach (var mode in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.CinemaDi, RenderWorkflowMode.Darkroom })
            {
                vm.RenderWorkflow = mode;
                window.UpdateLayout();
                Assert.Same(curves, (vm.IsCinemaDiWorkflow ? Get<Border>("DiCurvesHost") : standard).Child);
                Assert.Same(editor, curves.Content);
                Assert.Same(vm, editor.DataContext);
                Assert.Equal(vm.IsCinemaDiWorkflow, curves.IsExpanded);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Printer_steps_invert_with_shift_and_timeline_navigation_survives_collapse()
    {
        using var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 840 };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var saved = (Settings.Current.DiTimelineCollapsed, Settings.Current.DiTimelineManualExpanded);
        try
        {
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            Assert.True(Get<RadioButton>("DiStepHalf").IsChecked);
            Click("DiRPlus");
            Assert.Equal(.5, vm.PrinterLightR);
            Get<RadioButton>("DiStepFull").IsChecked = true;
            Click("DiStepFull");
            Assert.Equal(1d, Get<PrinterLightFader>("DiLightR").HoverKeyStep);
            Assert.Contains("ghost", Get<Button>("DiRPlus").Classes);
            Click("DiRPlus");
            Assert.Equal(1.5, vm.PrinterLightR);
            Get<Button>("DiRPlus").RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.LeftShift, KeyModifiers = KeyModifiers.Shift });
            Click("DiRPlus");
            Assert.Equal(2, vm.PrinterLightR);
            Click("DiRPlus");
            Assert.Equal(3, vm.PrinterLightR);
            vm.PrinterLightR = 24;
            Assert.False(Get<Button>("DiRPlus").IsEnabled);
            vm.PrinterLightR = -24;
            Assert.True(Get<Button>("DiRPlus").IsEnabled);
            Assert.False(Get<Button>("DiRMinus").IsEnabled);
            for (int i = 0; i < 2; i++)
            {
                Assert.True(Get<Button>("TimelinePrevious").IsVisible);
                Assert.True(Get<Button>("TimelineNext").IsVisible);
                bool expanded = Get<ListBox>("DiTimelineList").IsVisible;
                Click("TimelineToggle");
                Assert.Equal(!expanded, Get<ListBox>("DiTimelineList").IsVisible);
                Assert.Equal(!expanded, Settings.Current.DiTimelineManualExpanded);
                Assert.True(Get<Button>("TimelinePrevious").IsVisible);
                Assert.True(Get<Button>("TimelineNext").IsVisible);
            }
        }
        finally
        {
            (Settings.Current.DiTimelineCollapsed, Settings.Current.DiTimelineManualExpanded) = saved;
            Settings.Save();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Cinema_timeline_drag_and_reset_keep_the_preview_flexible_and_footers_aligned()
    {
        var settings = Settings.Current;
        var saved = (settings.DiTimelineCollapsed, settings.DiTimelineResized, settings.DiTimelineHeight,
            settings.DiTimelineManualExpanded);
        using var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        try
        {
            settings.DiTimelineCollapsed = settings.DiTimelineResized = false;
            settings.DiTimelineHeight = 108;
            settings.DiTimelineManualExpanded = true;
            var window = new MainWindow { DataContext = vm };
            Border Get(string name) => window.FindControl<Border>(name)!;
            var workspace = window.FindControl<Grid>("CinemaWorkspace")!;
            var grip = Get("DiTimelineSplitter");
            var timeline = Get("DiTimelineContainer");
            var output = Get("StatusBar");
            Point Center() => grip.TranslatePoint(new Point(grip.Bounds.Width / 2, 3), window)!.Value;
            void CheckLayout(double height)
            {
                window.UpdateLayout();
                Assert.True(workspace.RowDefinitions[1].Height.IsStar);
                Assert.Equal(6, workspace.RowDefinitions.Count);
                Assert.Equal(2, Grid.GetRow(grip));
                Assert.Equal(height > 0 ? 3 : 4, Grid.GetRow(timeline));
                Assert.Equal(28, output.Bounds.Height);
                var toolbar = Get("PreviewToolbar");
                Assert.Equal(32, toolbar.Bounds.Height);
                if (height == 0) Assert.Equal(toolbar.TranslatePoint(default, window)!.Value.Y,
                    Get("InspectorHeader").TranslatePoint(default, window)!.Value.Y);
                Assert.Equal(42, window.FindControl<Grid>("NavigationBar")!.GetVisualParent()!.Bounds.Height);
                Assert.Equal(workspace.TranslatePoint(new Point(0, workspace.Bounds.Height), window)!.Value.Y,
                    output.TranslatePoint(default, window)!.Value.Y);
                var menuButton = window.FindControl<Button>("AppMenuButton")!;
                if (!OperatingSystem.IsMacOS()) Assert.Equal(new Size(30, 30), menuButton.Bounds.Size);
                var menu = Assert.IsType<MenuFlyout>(menuButton.Flyout);
                Assert.Equal(5, menu.Items.Count);
                void CheckFooter(Border footer)
                {
                    Assert.Equal(32, footer.Bounds.Height);
                    Assert.Equal(output.TranslatePoint(default, window)!.Value.Y, footer.TranslatePoint(new Point(0, footer.Bounds.Height), window)!.Value.Y);
                }
                if (height == 0) CheckFooter(Get("InspectorSyncFooter"));
                Assert.Equal(vm.HasFrameSelection, Get("FilmSelectionBar").IsVisible);
                if (height == 0 && vm.HasFrameSelection) CheckFooter(Get("FilmSelectionBar"));
                Assert.Equal(height, workspace.RowDefinitions[3].ActualHeight);
                Assert.Equal(height > 0, timeline.IsVisible);
                Assert.Equal(height > 0, grip.IsVisible);
                Assert.Equal(Get("PreviewViewport").Bounds.Bottom, window.FindControl<Grid>("PreviewWorkspace")!.Bounds.Height);
                if (height > 0)
                {
                    Assert.Equal(height, timeline.Bounds.Height);
                    Assert.Equal(workspace.Bounds.Width, timeline.Bounds.Width);
                    Assert.Equal(timeline.Bounds.Bottom + 6, window.FindControl<Control>("ConsoleScale")!.Bounds.Top);
                    Assert.Equal(height - 52, vm.TimelineStageSize);
                }
            }
            void Drag(double dy, double expected)
            {
                var start = Center();
                var end = new Point(start.X, start.Y + dy);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end);
                CheckLayout(expected);
                window.MouseUp(end, MouseButton.Left);
                Assert.True(settings.DiTimelineResized);
                Assert.Equal(expected, settings.DiTimelineHeight);
            }
            try
            {
                window.Show();
                window.Width = 1280;
                window.Height = 840;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(1280, window.Bounds.Width);
                vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
                CheckLayout(96);
                Drag(-140, 220);
                Drag(160, 68);
                var point = Center();
                window.MouseMove(point);
                for (int i = 0; i < 2; i++)
                {
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }
                Assert.False(settings.DiTimelineResized);
                Assert.Equal(108, settings.DiTimelineHeight);
                CheckLayout(96);
                vm.RenderWorkflow = RenderWorkflowMode.Modern;
                CheckLayout(0);
            }
            finally { window.Close(); }
        }
        finally
        {
            (settings.DiTimelineCollapsed, settings.DiTimelineResized, settings.DiTimelineHeight,
                settings.DiTimelineManualExpanded) = saved;
            Settings.Save();
        }
    }

    [Fact]
    public void Timeline_defaults_follow_width_until_manually_resized()
    {
        Assert.Equal(68, MainWindow.ClampTimelineDragHeight(160, 300));
        Assert.Equal(110, MainWindow.ClampTimelineDragHeight(160, 350));
        var settings = new Settings.Model();
        Assert.Equal(88, MainWindow.TimelineHeight(1199, settings));
        Assert.Equal(96, MainWindow.TimelineHeight(1200, settings));
        Assert.Equal(96, MainWindow.TimelineHeight(1399, settings));
        Assert.Equal(96, MainWindow.TimelineHeight(1679, settings));
        Assert.Equal(112, MainWindow.TimelineHeight(1680, settings));
        settings.DiTimelineHeight = 131;
        Assert.Equal(131, MainWindow.TimelineHeight(1100, settings));
        settings.DiTimelineResized = true;
        settings.DiTimelineHeight = 108;
        Assert.Equal(108, MainWindow.TimelineHeight(1450, settings));
    }

    [AvaloniaFact]
    public void Both_themes_resolve_solid_primary_and_status_brushes()
    {
        var app = Avalonia.Application.Current!;
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        foreach (string key in new[] { "PrimaryBgBrush", "PrimaryHoverBgBrush", "PrimaryPressedBgBrush",
                                       "PrimaryInkBrush", "TrackBaseBrush", "TimerInkBrush", "ControlOutlineBrush", "TimerWellBrush", "CalReadyBrush", "CalRescueBrush" })
        {
            Assert.True(app.TryGetResource(key, theme, out object? value));
            var brush = Assert.IsAssignableFrom<ISolidColorBrush>(value);
            var colors = key switch
            {
                "PrimaryBgBrush" => ("#EAEAEA", "#202020"),
                "PrimaryHoverBgBrush" => ("#FFFFFF", "#121212"),
                "PrimaryPressedBgBrush" => ("#D6D6D6", "#303030"),
                "PrimaryInkBrush" => ("#191919", "#F5F5F5"),
                "TrackBaseBrush" => ("#707070", "#7A7A7A"),
                "TimerInkBrush" => ("#E7B477", "#F2C58E"),
                "ControlOutlineBrush" => ("#454545", "#C5C5C5"),
                "TimerWellBrush" => ("#111111", "#222222"),
                "CalReadyBrush" => ("#8BCCAA", "#216C43"),
                _ => ("#E7B477", "#7A4419"),
            };
            Assert.Equal(Color.Parse(theme == ThemeVariant.Dark ? colors.Item1 : colors.Item2), brush.Color);
        }
    }

    [AvaloniaFact]
    public void Dark_neutral_surfaces_and_text_are_achromatic()
    {
        string[] keys = ["BgBrush", "AppBackgroundBrush", "ChromeBrush", "PanelBrush", "DarkroomPanelBrush",
            "Panel2Brush", "GroupHeadBgBrush", "ElevatedBrush", "ControlBgBrush", "ControlHoverBrush",
            "ControlPressedBrush", "PaneDividerBrush", "BorderSoftBrush", "SurfaceBorderBrush", "BorderBrush2",
            "ControlOutlineBrush", "GrooveBrush", "ScopeBgBrush", "TrackFillBrush", "TextBrush", "TextDimBrush",
            "TextMuteBrush", "TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush", "PreviewMatBrush",
            "HdGridBrush", "HdAxisBrush", "HdCurveLumaBrush", "NodeBadgeBgBrush", "NodeConnectorBrush"];
        foreach (string key in keys)
        {
            Assert.True(Avalonia.Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value), key);
            var color = Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
            Assert.True(color.R == color.G && color.G == color.B, $"{key} is {color}");
        }
    }

    [AvaloniaFact]
    public void Hd_curve_tracks_theme_changes_in_an_open_window()
    {
        var app = Avalonia.Application.Current!;
        var original = app.RequestedThemeVariant;
        var plot = new DarkroomHdCurveView();
        var window = new Window { Content = plot };
        try
        {
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light, ThemeVariant.Dark })
            {
                app.RequestedThemeVariant = theme;
                void Check(string key, IBrush? actual)
                {
                    Assert.True(app.TryGetResource(key, theme, out var expected));
                    Assert.Same(expected, actual);
                }
                Check("HdAxisBrush", plot.AxisBrush);
                Check("HdGridBrush", plot.GridBrush);
                Check("TextDimBrush", plot.TextBrush);
                Check("HdCurveLumaBrush", plot.CurveLumaBrush);
                Check("CurveRBrush", plot.CurveRBrush);
                Check("CurveGBrush", plot.CurveGBrush);
                Check("CurveBBrush", plot.CurveBBrush);
            }
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = original;
        }
    }

    [AvaloniaFact]
    public void Reduced_motion_keeps_slider_marks_aligned_without_transitions()
    {
        const string setting = "OPENREVELARE_REDUCED_MOTION";
        var previous = Environment.GetEnvironmentVariable(setting);
        var row = new SliderRow { ShowTickBand = true, TickCount = 5, Value = .5 };
        var window = new Window { Width = 400, Height = 100, Content = row };
        try
        {
            Environment.SetEnvironmentVariable(setting, "1");
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Contains("reducedMotion", window.Classes);
            var band = row.FindControl<Canvas>("TickBand")!;
            Assert.Equal(new double[] { 6, 2, 4, 2, 6 }, band.Children.Select(tick => tick.Height));
            Assert.Equal(7.5, Canvas.GetLeft(band.Children[0]));
            Assert.Equal(band.Bounds.Width - 8.5, Canvas.GetLeft(band.Children[^1]));
            var marks = band.Children.ToArray();
            row.TickPositions = [0, .1, .3, .7, 1];
            Assert.Equal(marks, band.Children.ToArray());
            row.TickPositions = [0, .1, 1];
            Assert.Equal(7.5 + .1 * (band.Bounds.Width - 16), Canvas.GetLeft(band.Children[1]), 6);
            var thumb = row.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "ThumbVisual");
            Assert.Null(thumb.Transitions);
            Assert.Null(row.FindControl<NumericUpDown>("Spin")!.Transitions);
            Assert.Null(row.FindControl<Control>("ModifiedDot")!.Transitions);
            row.ResetToDefault();
            Assert.DoesNotContain(":resetPulse", row.Classes);
        }
        finally
        {
            Environment.SetEnvironmentVariable(setting, previous);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Proof_view_and_archive_switches_reuse_the_rendered_sheet()
    {
        var sheet = new ContactSheetDialog([new ImageBuffer(48, 32)], new RollNotes(), hdrAvailable: true);
        try
        {
            sheet.Show();
            var proof = sheet.FindControl<Image>("Disp")!;
            var original = proof.Source;
            Assert.NotNull(original);
            var spec = sheet.FindControl<TextBlock>("InfoLbl")!.Text;
            sheet.FindControl<RadioButton>("ArchiveTab")!.IsChecked = true;
            sheet.FindControl<RadioButton>("DetailView")!.IsChecked = true;
            Assert.Equal(Stretch.None, proof.Stretch);
            Assert.Same(original, proof.Source);
            Assert.Equal(spec, sheet.FindControl<TextBlock>("InfoLbl")!.Text);
            Assert.True(sheet.WriteHdr);
            Assert.False(sheet.FindControl<RadioButton>("LayoutTab")!.IsChecked);
        }
        finally { sheet.Close(); }
    }

    [AvaloniaFact]
    public void Save_failure_keeps_discard_separate_from_default_and_cancel_actions()
    {
        foreach (bool allow in new[] { true, false })
        {
            var dialog = new SaveFailureDialog("error", allow) { Width = 380 };
            try
            {
                dialog.Show();
                var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
                var retry = Assert.Single(buttons, b => b.IsDefault);
                Assert.Contains("primary", retry.Classes);
                Assert.Same(retry.Parent, Assert.Single(buttons, b => b.IsCancel).Parent);
                var discard = buttons.SingleOrDefault(b => b.Classes.Contains("destructive"));
                Assert.Equal(allow, discard != null);
                if (discard != null)
                {
                    Assert.NotSame(retry.Parent, discard.Parent);
                    Assert.True(discard.TranslatePoint(default, dialog)!.Value.Y >=
                        retry.TranslatePoint(default, dialog)!.Value.Y + retry.Bounds.Height);
                }
            }
            finally { dialog.Close(); }
        }
    }

    [AvaloniaFact]
    public void Sync_heading_matches_the_visible_workflow()
    {
        foreach (var (di, paper, title) in new[] { (false, false, Loc.T("标准")), (true, false, Loc.T("电影 DI")), (false, true, Loc.T("相纸放印")) })
        {
            var dialog = new SyncDialog(new SyncOptions(), di, paper);
            Assert.Equal(title, dialog.FindControl<TextBlock>("WorkflowName")!.Text);
            Assert.Equal(di, dialog.FindControl<StackPanel>("DiOptions")!.IsVisible);
            Assert.Equal(paper, dialog.FindControl<StackPanel>("DarkroomOptions")!.IsVisible);
            Assert.Equal(!di && !paper, dialog.FindControl<StackPanel>("ModernOptions")!.IsVisible);
        }
    }

    [AvaloniaFact]
    public void Intent_controls_select_the_handoff_container_and_grade_without_leaking_finished_options()
    {
        foreach (bool cinema in new[] { true, false })
        {
            var dialog = new ExportDialog(false, ColorPipeline.DefaultOutput, 0,
                pipelineVersion: ColorPipelineVersion.DiV3,
                renderWorkflow: cinema ? RenderWorkflowMode.CinemaDi : RenderWorkflowMode.Modern);
            var nav = dialog.FindControl<ListBox>("DeliveryIntents")!;
            var grade = dialog.FindControl<CheckBox>("IncludeDiPrintGradeInHandoff")!;
            Assert.Equal(ExportDeliveryIntent.Finished, dialog.Collect().DeliveryIntent);
            nav.SelectedItem = dialog.FindControl<ListBoxItem>("SceneIntent");
            var scene = dialog.Collect();
            Assert.Equal(ExportDeliveryIntent.SceneLinearDng, scene.DeliveryIntent);
            Assert.Equal(ExportFormat.Dng, scene.Format);
            Assert.False(scene.SharpenApplies || grade.IsVisible);
            nav.SelectedItem = dialog.FindControl<ListBoxItem>("CineonIntent");
            Assert.Equal(cinema, grade.IsEnabled);
            grade.IsChecked = true;
            var log = dialog.Collect();
            Assert.Equal(cinema ? ExportDeliveryIntent.CineonGraded : ExportDeliveryIntent.CineonBase, log.DeliveryIntent);
            Assert.Equal(ExportFormat.Tiff16, log.Format);
            Assert.False(log.EmbedIcc || log.SharpenApplies);
            grade.IsChecked = false;
            Assert.Equal(ExportDeliveryIntent.CineonBase, dialog.Collect().DeliveryIntent);
            nav.SelectedItem = dialog.FindControl<ListBoxItem>("FinishedIntent");
            Assert.Equal(ExportDeliveryIntent.Finished, dialog.Collect().DeliveryIntent);
        }
    }

    [AvaloniaFact]
    public void Legacy_and_positive_export_keep_the_linear_TIFF_option()
    {
        foreach (var version in new[] { ColorPipelineVersion.LegacyV1, ColorPipelineVersion.ManagedV2, ColorPipelineVersion.DiV3 })
        {
            var dialog = new ExportDialog(false, ColorPipeline.DefaultOutput, 0, pipelineVersion: version,
                isPositiveFilm: version == ColorPipelineVersion.DiV3);
            Assert.False(dialog.FindControl<ListBoxItem>("CineonIntent")!.IsVisible);
            Assert.False(dialog.FindControl<ListBoxItem>("SceneIntent")!.IsVisible);
            dialog.FindControl<ListBox>("DeliveryIntents")!.SelectedItem = dialog.FindControl<ListBoxItem>("LegacyIntent");
            Assert.True(dialog.Collect().ExportLinear);
            Assert.Equal(ExportFormat.Tiff16, dialog.Collect().Format);
        }
    }
    [AvaloniaFact]
    public async Task Smart_actions_request_consent_and_sync_tracks_the_active_inspector()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        window.Show();
        try
        {
            int prompts = 0;
            vm.ConfirmDeepWbDownload = () => { prompts++; return Task.FromResult(false); };
            var smart = new[] { "SmartBalanceButton", "SmartLightsButton", "SmartFilterButton", "SmartSlopeButton" }
                .Select(Get<Button>).ToArray();
            Assert.True(vm.TryBeginLongTask("test", out var owner));
            try { Assert.All(smart, button => Assert.False(button.IsEnabled)); }
            finally { vm.EndLongTask(owner); }
            Assert.All(smart, button => Assert.True(button.IsEnabled));
            if (!vm.IsDeepWbInstalled)
            {
                foreach (var button in smart) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(smart.Length, prompts);
                Assert.False(vm.HasLongTask);
            }

            var controller = Get<Button>("SyncControllerButton");
            var flyout = Assert.IsType<Flyout>(controller.Flyout);
            flyout.ShowAt(controller);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(Get<StackPanel>("SceneSyncOptions").IsEffectivelyVisible);
            Assert.False(Get<StackPanel>("CalibrationSyncOptions").IsVisible);
            Get<Button>("ApplySyncButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(flyout.IsOpen);
            Get<TabControl>("PanelTabs").SelectedItem = Get<TabItem>("InfoPage");
            Assert.False(Get<Border>("InspectorSyncFooter").IsVisible);
        }
        finally { window.Close(); }
    }


    [AvaloniaFact]
    public async Task Scope_and_navigation_track_the_observed_signal_across_calibration()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void AssertActive(string expected)
        {
            window.UpdateLayout();
            string[] nodes = ["LibraryNavButton", "FilmCalibrationEntryButton", "RollPipelineButton"];
            Assert.Equal(expected, Assert.Single(nodes, name => Get<Button>(name).Classes.Contains("active")));
            var primary = window.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("primary"));
            if (vm.IsDevelopOpen) Assert.Empty(primary);
            else Assert.Equal(vm.IsLibraryMode ? (vm.Library.IsEmpty ? "ImportFirstRollButton" : "NewRollButton")
                : vm.IsCalibrationReady ? "CalibrationDoneButton" : "CalibrationAutoButton",
                Assert.Single(primary).Name);
        }
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        vm.ShowLibrary = true;
        AssertActive("LibraryNavButton");
        vm.EnterDevelop();
        AssertActive("RollPipelineButton");
        var badge = Get<TextBlock>("ScopeSignalStageBadge");
        var plot = Get<Grid>("ScopePlotHost");
        vm.AnalysisPlotIndex = 2;
        double height = plot.Height;
        Assert.Equal(Loc.T("成片正像"), badge.Text);
        vm.EnterFilmCalibration();
        AssertActive("FilmCalibrationEntryButton");
        Assert.True(Get<Border>("ScopeBezel").IsEffectivelyVisible);
        Assert.True(plot.IsEffectivelyVisible);
        Assert.Equal(Loc.T("中性正像"), badge.Text);
        vm.ShowCineonLogView();
        Assert.Equal(Loc.T("Cineon Log"), badge.Text);
        vm.ShowNegativeView();
        Assert.Equal(Loc.T("负片"), badge.Text);
        Get<Button>("StandardWorkflowOption").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(vm.IsDevelopOpen);
        Assert.True(vm.IsModernWorkflow);
        AssertActive("RollPipelineButton");
        Assert.Same(plot, Get<Grid>("ScopePlotHost"));
        Assert.Equal(height, plot.Height);
        Assert.Equal(2, vm.AnalysisPlotIndex);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.Equal(Loc.T("DI 成片"), badge.Text);
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        Assert.Equal(Loc.T("反射 SDR"), badge.Text);
        AssertActive("RollPipelineButton");
        window.DataContext = null;
        window.Close();
    }

    [AvaloniaFact]
    public void Real_workbench_switches_rail_inspector_and_timeline_and_keeps_batch_selection()
    {
        using var vm = new MainViewModel { HasImage = true };
        var checkedFrame = new RollFrame("scan.tif") { IsSelected = true };
        vm.Frames.Add(checkedFrame);
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(Get<Control>("LegacyTab").IsVisible);
        Assert.Equal(2, Get<TabStrip>("InspectorTabs").Items.OfType<TabStripItem>().Count(tab => tab.IsVisible));
        Assert.Equal(Loc.T("调整"), vm.FinishingTabTitle);
        foreach (var removed in new[] { "HistoryOverflowButton", "PreviewOrientationTools", "GeometryPage", "CropBtn", "DeepWbDownloadButton" })
            Assert.Null(window.FindControl<Control>(removed));
        Assert.IsType<Flyout>(Get<Button>("SyncControllerButton").Flyout);
        Assert.Contains("surfaceAction", Get<Button>("ExportButton").Classes);
        Assert.True(Get<Border>("FilmSelectionBar").IsVisible);
        foreach (var name in new[] { "SmartSlopeButton", "SmartLightsButton", "SmartBalanceButton", "SmartFilterButton" })
            Assert.Contains("smartAction", Get<Button>(name).Classes);
        Assert.Same(Get<TabItem>("WorkbenchPage"), Get<TabControl>("PanelTabs").SelectedItem);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.True(Get<Border>("DiTimelineContainer").IsVisible);
        Assert.False(Get<Border>("FilmRail").IsVisible);
        Assert.Same(vm.Frames, Get<ListBox>("DiTimelineList").ItemsSource);
        Click("FilmCalibrationEntryButton");
        Assert.True(Get<Border>("FilmCalibrationPanel").IsVisible);
        Assert.True(Get<Border>("FilmRail").IsVisible);
        Assert.False(Get<Border>("DiTimelineContainer").IsVisible);
        Get<ToggleButton>("CalibrationCropBtn").IsChecked = true;
        Click("CalibrationCropBtn");
        Assert.True(Get<ScrollViewer>("CropInspectorPanel").IsVisible);
        Assert.True(Get<Border>("FilmCalibrationPanel").IsVisible);
        Assert.True(Get<Border>("CalibrationFooter").IsVisible);
        Assert.True(window.CropFloatingPalette.IsVisible);
        Assert.False(Get<Border>("InspectorSyncFooter").IsVisible);
        var footer = Get<Border>("CropPaletteFooter");
        foreach (string action in new[] { "CropCancelBtn", "CropDoneBtn" })
            Assert.Same(footer, Get<Button>(action).FindAncestorOfType<Border>());
        Assert.Same(Get<Button>("CropDoneBtn"), Assert.Single(footer.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && button.Classes.Contains("primary")));
        Assert.DoesNotContain(Get<Border>("StatusBar").GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && button.Classes.Contains("primary"));
        foreach (string action in new[] { "DustCancelBtn", "DustApplyBtn" })
            Assert.Same(window.DustPaletteFooter, Get<Button>(action).FindAncestorOfType<Border>());
        Assert.Equal(Loc.T("取消检测"), MainWindow.DustCancelLabel(MainWindow.DustOperation.DetectInfrared));
        Assert.Equal(Loc.T("取消下载"), MainWindow.DustCancelLabel(MainWindow.DustOperation.InstallPureNeg));
        Click("CropCancelBtn");
        Assert.True(Get<Border>("CalibrationFooter").IsVisible);
        Click("CalibrationLock");
        Assert.True(vm.CalibrationLocked);
        Click("FilmCalibrationEntryButton");
        Assert.True(vm.IsDevelopOpen);
        Assert.Same(checkedFrame, Assert.Single(vm.FilmstripSelection.CheckedFrames));
        Assert.Equal(RenderWorkflowMode.CinemaDi, vm.RenderWorkflow);
        Assert.Null(window.FindControl<Button>("OnboardingTourButton"));
        Assert.NotNull(Get<MenuItem>("Welcome20MenuItem"));
        Assert.NotNull(Get<MenuItem>("OnboardingTourMenuItem"));
        vm.StartOnboardingTour(remember: false);
        Assert.True(Get<Grid>("OnboardingOverlay").IsVisible);
        Click("TourNext");
        Assert.Equal(2, vm.OnboardingStep);
        var overlay = Get<Grid>("OnboardingOverlay");
        overlay.Measure(new Size(800, 520));
        overlay.Arrange(new Rect(0, 0, 800, 520));
        Assert.NotNull(Get<Avalonia.Controls.Shapes.Path>("TourScrim").Data);
        Assert.InRange(Canvas.GetLeft(Get<Border>("TourPopover")), 10, 490);
        window.Close();
    }

    [AvaloniaFact]
    public void Startup_onboarding_tour_opens_real_develop_workbench_and_restores_library_when_empty()
    {
        int old = Settings.Current.OnboardingVersion;
        try
        {
            using var vm = new MainViewModel();
            Assert.True(vm.ShowLibrary);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 840 };
            window.Show();
            vm.StartOnboardingTour(remember: false);
            Assert.True(vm.IsDevelopOpen);
            Assert.False(vm.ShowLibrary);
            window.UpdateLayout();
            for (int step = 1; step <= 5; step++)
            {
                Assert.Equal(step, vm.OnboardingStep);
                window.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.True(window.FindControl<Border>("TourRing")!.IsVisible, $"Step {step} spotlight ring should target a visible Develop control");
                vm.NextOnboardingStep();
            }
            Assert.False(vm.IsOnboardingActive);
            Assert.True(vm.ShowLibrary);
            window.Close();
        }
        finally { Settings.Current.OnboardingVersion = old; Settings.Save(); }
    }

    [AvaloniaFact]
    public void Welcome_defaults_to_once_and_the_five_steps_can_go_back_and_finish()
    {
        int old = Settings.Current.OnboardingVersion;
        try
        {
            var welcome = new Welcome20Dialog();
            Assert.True(welcome.RememberChoice);
            using var vm = new MainViewModel();
            Settings.Current.OnboardingVersion = 0;
            vm.DismissWelcome20(false);
            vm.CheckOnboardingOnStartup();
            Assert.True(vm.ShowWelcome20);
            vm.StartOnboardingTour();
            vm.NextOnboardingStep();
            vm.PreviousOnboardingStep();
            for (int step = 1; step <= 5; step++)
            {
                Assert.Equal(step, vm.OnboardingStep);
                vm.NextOnboardingStep();
            }
            Assert.False(vm.IsOnboardingActive);
            Assert.Equal(2, Settings.Current.OnboardingVersion);
            vm.CheckOnboardingOnStartup();
            Assert.False(vm.ShowWelcome20);
        }
        finally { Settings.Current.OnboardingVersion = old; Settings.Save(); }
    }

    [Fact]
    public async Task Neutral_preview_drops_both_grades_and_leaves_stored_params_and_thumbnail_untouched()
    {
        using var vm = await PhaseBRoll.Open();
        vm.ExposureEv = 1.2;
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintLutIndex = 1;
        vm.PrintExposureEv = .75;
        vm.Saturation = .3;
        await PhaseBRoll.Settle(vm);
        var frame = vm.CurrentFrame!;
        var thumb = frame.Thumbnail;
        var saved = vm.RenderParamsForTest();
        Assert.NotEmpty(saved.PrintLut);
        vm.EnterFilmCalibration();
        await PhaseBRoll.Settle(vm);
        var preview = vm.DiagnosticPreviewParams(saved);
        Assert.True(vm.IsCalibrationDiagnosticNeutralPreview);
        Assert.Empty(preview.PrintLut);
        Assert.Equal(0, preview.ExposureEv);
        Assert.Equal(0, preview.PrintExposureEv);
        Assert.Equal(0, preview.Saturation);
        Assert.Same(thumb, frame.Thumbnail);
        Assert.Equal(saved.PrintLut, frame.Params.PrintLut);
        vm.ExitFilmCalibration();
        Assert.Same(saved, vm.DiagnosticPreviewParams(saved));
        Assert.Equal(.75, vm.PrintExposureEv);
        Assert.Equal(.3, vm.Saturation);
        Assert.Equal(1.2, saved.ModernSettings.ExposureEv);
    }

    [Fact]
    public async Task Calibration_orientation_is_one_undoable_roll_action_or_a_single_rescue()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterFilmCalibration();
        vm.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Horizontal);
        Assert.All(vm.Frames, f => Assert.True(f.Params.FlipH));
        vm.Undo();
        Assert.All(vm.Frames, f => Assert.False(f.Params.FlipH));
        vm.EnableFrameCalibrationOverride();
        vm.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Right);
        Assert.All(vm.Frames, f => Assert.Equal(f == vm.CurrentFrame ? 1 : 0, f.Params.QuarterTurns));
        vm.LockCalibration();
        vm.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Vertical);
        Assert.All(vm.Frames, f => Assert.False(f.Params.FlipV));
    }

    [Fact]
    public void Pointer_owner_and_gap_follow_the_surface_axis()
    {
        Assert.Equal(MainWindow.WheelTarget.Preview, MainWindow.WheelOwner(["Overlay", "PreviewViewport"]));
        Assert.Equal(MainWindow.WheelTarget.Rail, MainWindow.WheelOwner(["FilmStrip", "FilmRail"]));
        Assert.Equal(MainWindow.WheelTarget.Timeline, MainWindow.WheelOwner(["DiTimelineList", "PreviewWorkspace"]));
        Assert.Equal(MainWindow.WheelTarget.Inspector, MainWindow.WheelOwner(["FilmCalibrationPanel"]));
        Assert.Equal(MainWindow.WheelTarget.Inspector, MainWindow.WheelOwner(["InspectorWorkspace"]));
        var selection = new FilmstripSelectionModel([new RollFrame("a"), new RollFrame("b")]);
        var point = new Point(70, 10);
        var slot = new Rect(0, 0, 80, 80);
        Assert.Equal(2, selection.ComputeInsertionGap(1, MainWindow.InsertAfter(point, slot, true)));
        Assert.Equal(1, selection.ComputeInsertionGap(1, MainWindow.InsertAfter(point, slot, false)));
    }

    [Fact]
    public void Escape_dismisses_one_layer_at_a_time()
    {
        Assert.Equal(MainWindow.EscapeAction.Tour, MainWindow.ResolveEscape(true, true, true, true, true));
        Assert.Equal(MainWindow.EscapeAction.Flyout, MainWindow.ResolveEscape(false, true, true, true, true));
        Assert.Equal(MainWindow.EscapeAction.Sample, MainWindow.ResolveEscape(false, false, true, true, true));
        Assert.Equal(MainWindow.EscapeAction.Edit, MainWindow.ResolveEscape(false, false, false, true, true));
        Assert.Equal(MainWindow.EscapeAction.Calibration, MainWindow.ResolveEscape(false, false, false, false, true));
    }

    [AvaloniaFact]
    public void External_dng_preset_round_trips_without_leaking_PhotoLab_into_scene_or_finished_images()
    {
        var previous = Settings.Current.Export;
        try
        {
            Settings.Current.Export = new ExportOptions { Format = ExportFormat.Dng, PhotoLabCompatibleDng = true };
            var dialog = new ExportDialog(false, ColorPipeline.DefaultOutput, 0, pipelineVersion: ColorPipelineVersion.DiV3);
            var nav = dialog.FindControl<ListBox>("DeliveryIntents")!;
            Assert.Equal(new[] { "FinishedIntent", "ExternalDngIntent", "SceneIntent", "CineonIntent", "LegacyIntent" },
                nav.Items.Cast<ListBoxItem>().Select(item => item.Name));
            Assert.False(dialog.FindControl<ListBoxItem>("LegacyIntent")!.IsVisible);
            Assert.Same(dialog.FindControl<ListBoxItem>("ExternalDngIntent"), nav.SelectedItem);
            var external = dialog.Collect();
            Assert.Equal(ExportDeliveryIntent.Finished, external.DeliveryIntent);
            Assert.Equal(ExportFormat.Dng, external.Format);
            Assert.True(external.PhotoLabCompatibleDng);
            Assert.False(external.ExportLinear);
            nav.SelectedIndex = 2;
            Assert.False(dialog.Collect().PhotoLabCompatibleDng);
            nav.SelectedIndex = 0;
            Assert.Equal(ExportFormat.Jpeg, dialog.Collect().Format);
            nav.SelectedIndex = 1;
            Assert.True(dialog.Collect().PhotoLabCompatibleDng);
            dialog.Close();
        }
        finally { Settings.Current.Export = previous; }
    }

    [AvaloniaFact]
    public void Dependency_precedes_crop_and_lower_notices_retain_their_actions()
    {
        using var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("missing.tif"));
        vm.EnterDevelop();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(MainViewModel).GetField("_colorPipelineVersion", flags)!.SetValue(vm, ColorPipelineVersion.ManagedV2);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            window.Show();
            window.QuickCropBtn.IsChecked = true;
            window.QuickCropBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            typeof(MainWindow).GetField("_bannerHintDismissed", flags)!.SetValue(window, false);
            typeof(MainWindow).GetMethod("ApplyBannerVisibility", flags)!.Invoke(window, [true]);
            window.UpdateLayout();
            var slot = window.FindControl<Panel>("NoticeSlot")!;
            var more = window.FindControl<Button>("MoreNoticesButton")!;
            Assert.Equal("DependencyNotice", Assert.Single(slot.Children, c => c.IsVisible).Name);
            Assert.True(more.IsVisible);
            Assert.InRange(window.FindControl<Grid>("NoticeStrip")!.Bounds.Height, 1, 40);
            var overflow = Assert.IsType<StackPanel>(Assert.IsType<Flyout>(more.Flyout).Content);
            Assert.Equal(new[] { "CropNotice", "LegacyNotice" }, overflow.Children.Select(c => c.Name));
            more.Flyout!.ShowAt(more);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(window.FindControl<Button>("CropDoneBtn")!.IsEffectivelyVisible);
            Assert.True(window.FindControl<Button>("CropCancelBtn")!.IsEffectivelyVisible);
            more.Flyout.Hide();
            vm.DismissLegacyColorPipelineNotice();
            Assert.Single(overflow.Children);
            typeof(MainWindow).GetMethod("ExitMode", flags)!.Invoke(window, null);
            Assert.False(more.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Progress_fits_the_bottom_right_of_the_active_pane()
    {
        using var vm = new MainViewModel { ImportStageCount = 1 };
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            var host = window.FindControl<EmbeddedOverlayHost>("RollProgressHost")!;
            // Headless windows have no HWND to host the embedded content.
            host.Child = host.Content;
            window.Show();
            foreach (bool library in new[] { true, false })
            {
                vm.ShowLibrary = library;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var pane = window.FindControl<Control>(library ? "Library" : "PreviewViewport")!;
                var point = host.TranslatePoint(default, pane)!.Value;
                Assert.True(host.IsVisible);
                Assert.Equal(360, host.Bounds.Width);
                Assert.InRange(pane.Bounds.Width - point.X - host.Bounds.Width, 15, 17);
                Assert.InRange(pane.Bounds.Height - point.Y - host.Bounds.Height, 15, 17);
            }
        }
        finally { window.Close(); }
    }
}
