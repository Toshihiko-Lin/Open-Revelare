using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;

internal static class WorkspacePreview
{
    internal static void Run(string output)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        foreach (string language in new[] { "zh", "en" })
        foreach (bool dark in new[] { false, true })
        {
            Loc.Apply(language);
            App.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            App.ApplyViewerBackground("auto");
            using var vm = new MainViewModel();
            var frame = new RollFrame(Path.GetFullPath("devtools/stageshow/src/frame.jpg")) { Params = new FrameParams { ExposureEv = 0.3, CropRect = (0.1, 0.1, 0.8, 0.8), SplitCell = (0, 0, 0.5, 1) } };
            vm.Frames.Add(frame);
            vm.GetType().GetField("_currentFrame", flags)!.SetValue(vm, frame);
            vm.GetType().GetField("_paramsLoaded", flags)!.SetValue(vm, true);
            vm.GetType().GetMethod("LoadParams", flags)!.Invoke(vm, [frame.Params]);
            vm.HasImage = true; vm.EnterDevelop();
            using var sample = new Bitmap(Path.GetFullPath("devtools/stageshow/src/frame.jpg"));
            vm.PreviewImage = sample;
            var window = new MainWindow { DataContext = vm };
            window.Show();
            foreach (var (width, height) in new[] { (800, 520), (1000, 700), (1280, 800), (1440, 900), (800, 700) })
            {
                window.Width = width; window.Height = height;
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                var preview = window.FindControl<Border>("PreviewViewport")!;
                var inspector = window.FindControl<Grid>("InspectorWorkspace")!;
                var rail = window.FindControl<Border>("FilmRail")!;
                var toggle = window.FindControl<ToggleButton>("CompactFilmRailButton")!;
                var pages = window.FindControl<TabControl>("PanelTabs")!;
                void Inside(Control control)
                {
                    var pos = control.TranslatePoint(default, window)!.Value;
                    if (pos.X < -1 || pos.Y < -1 || pos.X + control.Bounds.Width > window.ClientSize.Width + 1
                        || pos.Y + control.Bounds.Height > window.ClientSize.Height + 1 || control.Bounds.Height < 1)
                        throw new Exception($"{control.Name} outside workspace {width}x{height}: {pos}, {control.Bounds}, client={window.ClientSize}");
                }
                Inside(preview); Inside(inspector);
                void VerifyViewerTools()
                {
                    var toolbar = window.FindControl<Border>("PreviewToolbar")!;
                    double previousRight = 0;
                    foreach (string name in new[] { "ZoomFitBtn", "Zoom100Btn", "Zoom200Btn", "LoupeToggleBtn" })
                    {
                        var button = window.FindControl<ToggleButton>(name)!;
                        var at = button.TranslatePoint(default, toolbar)!.Value;
                        if (!button.IsEffectivelyVisible || button.Bounds.Width <= 0 || at.X < previousRight || at.Y < 0 ||
                            at.X + button.Bounds.Width > toolbar.Bounds.Width || at.Y + button.Bounds.Height > toolbar.Bounds.Height)
                            throw new Exception($"{name} clipped or overlapping at {width}x{height}: {at}, {button.Bounds}");
                        previousRight = at.X + button.Bounds.Width;
                    }
                }
                VerifyViewerTools();
                bool scopesExpanded = window.FindControl<ToggleButton>("ScopeCollapseBtn")!.IsChecked == true;
                if (height < 650 && scopesExpanded)
                    throw new Exception("Short workspace did not collapse auxiliary analysis");
                var bezel = window.FindControl<Border>("ScopeBezel")!;
                double scopeHeight = ScopeSizing.Clamp(Settings.Current.ScopeResized || Settings.Current.ScopeHeight != ScopeSizing.DefaultHeight ? Settings.Current.ScopeHeight : 112, inspector.Bounds.Height);
                if (bezel.IsVisible != scopesExpanded || (scopesExpanded && window.FindControl<Grid>("ScopePlotHost")!.Bounds.Height != scopeHeight))
                    throw new Exception($"Scope bezel did not preserve the {scopeHeight}px viewport or follow the collapse toggle");
                if (window.FindControl<ScrollViewer>("PanelScroll")!.Bounds.Height < 90)
                    throw new Exception("Parameter scroll area is too small");
                Inside(window.FindControl<Grid>("NavigationActions")!);
                if (preview.Bounds.Width < 240 || preview.Bounds.Height < 140) throw new Exception("Preview became unusably small");
                if (Grid.GetRow(inspector) != 0) throw new Exception("Inspector moved below image");
                pages.SelectedIndex = 1; Dispatcher.UIThread.RunJobs();
                Inside(window.FindControl<Button>("SyncControllerButton")!);
                VerifyPaneRails(window, rail.IsVisible);
                if (width < 1040)
                {
                    if (rail.IsVisible || !toggle.IsVisible) throw new Exception($"Narrow workspace did not collapse film rail: window={window.Bounds}, rail={rail.IsVisible}, toggle={toggle.IsVisible}");
                    Click(toggle); Dispatcher.UIThread.RunJobs();
                    if (!rail.IsVisible) throw new Exception("Film rail cannot be opened");
                    Inside(rail); Inside(preview); Inside(inspector);
                    VerifyViewerTools();
                    VerifyPaneRails(window, filmRailVisible: true);
                    Click(toggle); Dispatcher.UIThread.RunJobs();
                    if (rail.IsVisible) throw new Exception("Film rail cannot be closed");
                }
                else if (!rail.IsVisible) throw new Exception("Wide workspace lost film rail");
                if (!ReferenceEquals(vm.CurrentFrame, frame) || vm.ExposureEv != 0.3 || frame.Params.SplitCell != (0, 0, 0.5, 1))
                    throw new Exception("Layout changed frame or editing data");
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, height));
                bitmap.Render(window);
                string name = $"workspace-{language}-{(dark ? "dark" : "light")}-{width}x{height}";
                bitmap.Save(Path.Combine(output, name + ".png"));
                var viewport = window.FindControl<Grid>("ViewPort")!;
                Rect CanvasBounds() => new(viewport.TranslatePoint(default, window)!.Value, viewport.Bounds.Size);
                var canvas = CanvasBounds();
                var summary = window.FindControl<Button>("RenderSummaryButton")!;
                VerifyScopeHeader(window);
                var navigation = window.FindControl<Grid>("NavigationBar")!;
                if (navigation.GetVisualParent()!.Bounds.Height != 42 || navigation.Bounds.Height != 41 ||
                    window.FindControl<Border>("StatusBar")!.Bounds.Height != 28)
                    throw new Exception("Unexpected workspace chrome height");
                Click(window.FindControl<ToggleButton>("DustToolBtn")!);
                if (!window.FindControl<StackPanel>("DustToolbar")!.IsEffectivelyVisible ||
                    !inspector.IsEnabled || inspector.Opacity != 1 || summary.IsEffectivelyVisible ||
                    !window.DustInspectorPanel.IsEffectivelyVisible ||
                    window.FindControl<Button>("InfraredDustButton")!.IsEnabled || CanvasBounds() != canvas)
                    throw new Exception("Entering dust mode changed canvas bounds or showed incorrect controls");
                VerifyTool(window, dust: true, cinema: false, lean: false);
                if (!window.DustFloatingPalette.IsEffectivelyVisible || !window.WorkflowInspectorBody.IsEffectivelyVisible ||
                    !window.DustPaletteFooter.IsVisualAncestorOf(window.DustApplyBtn))
                    throw new Exception("Dust must float over the workspace with its own action footer");
                if (width == 1280)
                {
                    bitmap.Render(window);
                    bitmap.Save(Path.Combine(output, name + "-dust.png"));
                }
                Click(window.FindControl<Button>("DustApplyBtn")!);
                if (!inspector.IsEnabled || inspector.Opacity != 1 || !summary.IsEffectivelyVisible || CanvasBounds() != canvas)
                    throw new Exception("Leaving dust mode did not restore the workspace");
                var quickCrop = window.FindControl<ToggleButton>("QuickCropBtn")!;
                var crop = window.FindControl<ScrollViewer>("CropInspectorPanel")!;
                Click(quickCrop);
                VerifyTool(window, dust: false, cinema: false, lean: false);
                if (canvas != CanvasBounds() || !window.WorkflowInspectorBody.IsEffectivelyVisible)
                    throw new Exception("Crop moved the viewer or replaced the inspector");
                if (width == 1280)
                {
                    bitmap.Render(window);
                    bitmap.Save(Path.Combine(output, name + "-crop.png"));
                }
                if (!crop.IsEffectivelyVisible || quickCrop.IsChecked != true)
                    throw new Exception("Crop inspector missing");
                var cancel = window.FindControl<Button>("CropCancelBtn")!;
                if (!cancel.IsEffectivelyVisible) throw new Exception("Crop transaction actions missing");
                Inside(cancel); Inside(window.FindControl<Button>("CropApplyBtn")!); Inside(preview);
                Click(cancel);
                if (vm.CropEditing || crop.IsVisible || quickCrop.IsChecked == true)
                    throw new Exception("Crop cancellation did not restore editing state");
                Console.WriteLine(name + ": pane alignment, orientation, scopes, rail toggle and resize preservation passed");
            }

            window.Width = 1280;
            window.Height = 900;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            VerifyInspectorSpine(window, output, language, dark);
            VerifySliderReadout(window);
            foreach (var mode in new[] { RenderWorkflowMode.CinemaDi, RenderWorkflowMode.Darkroom })
            {
                vm.RenderWorkflow = mode;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                bool cinema = mode == RenderWorkflowMode.CinemaDi;
                foreach (bool dust in new[] { true, false })
                {
                    Click(dust ? window.DustToolBtn : window.QuickCropBtn);
                    VerifyTool(window, dust, cinema, lean: !cinema && !dust);
                    Click(cinema ? window.CinemaToolDetachBtn : dust ? window.DetachDustBtn : window.DetachCropBtn);
                    var content = dust ? window.DustPaletteContent : window.CropPaletteContent;
                    var detached = window.OwnedWindows.Single(w => w.Content == content);
                    detached.UpdateLayout();
                    if (window.CinemaToolPane.IsVisible || window.DustFloatingPalette.IsVisible || window.CropFloatingPalette.IsVisible)
                        throw new Exception("Tool still hosted in the workspace after detach");
                    Click(dust ? window.DockDustBtn : window.DockCropBtn);
                    VerifyTool(window, dust, cinema, lean: !cinema && !dust);
                    Click(cinema ? window.CinemaToolCloseBtn : dust ? window.DustPaletteCloseBtn : window.CropPaletteCloseBtn);
                }
            }
            vm.RenderWorkflow = RenderWorkflowMode.Modern;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            // The split auto-calibration control only exists on the legacy tab.
            vm.GetType().GetMethod("SetColorPipelineVersion", flags)!.Invoke(vm, [ColorPipelineVersion.ManagedV2]);
            VerifyAutoCalibration(window, vm, language, Click);
            VerifyPureNegBranding(window, Click);
            VerifySyncLabels(window, vm);
            window.DataContext = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
            void Click(Control control)
            {
                var root = TopLevel.GetTopLevel(control)!;
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
                root.MouseDown(point, MouseButton.Left); root.MouseUp(point, MouseButton.Left);
                window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
        }
    }

    private static void VerifyPaneRails(MainWindow window, bool filmRailVisible)
    {
        CheckRail("PreviewToolbar", "InspectorHeader", "FilmRailHeader");
        double bottom = window.FindControl<Border>("StatusBar")!.TranslatePoint(default, window)!.Value.Y;
        if (window.FindControl<Border>("FilmSelectionBar")!.IsVisible)
            throw new Exception("Empty selection bar is visible");
        foreach (string name in new[] { "InspectorSyncFooter" })
        {
            var footer = window.FindControl<Border>(name)!;
            if (footer.Bounds.Height != 32 || footer.TranslatePoint(new Point(0, 32), window)!.Value.Y != bottom)
                throw new Exception($"{name} did not meet the status rail");
        }

        void CheckRail(string previewName, string inspectorName, string filmName)
        {
            var previewBar = window.FindControl<Border>(previewName)!;
            double top = previewBar.TranslatePoint(default, window)!.Value.Y;
            foreach (var name in filmRailVisible ? new[] { previewName, inspectorName, filmName } : [previewName, inspectorName])
            {
                var bar = window.FindControl<Border>(name)!;
                if (bar.Bounds.Height != 32 || bar.TranslatePoint(default, window)!.Value.Y != top)
                    throw new Exception($"{name} did not align with the {previewName} rail");
            }
        }
    }

    internal static void VerifyTool(MainWindow window, bool dust, bool cinema, bool lean)
    {
        var content = dust ? window.DustPaletteContent : window.CropPaletteContent;
        var floating = dust ? window.DustFloatingPalette : window.CropFloatingPalette;
        if (content.Parent != (cinema ? window.CinemaToolHost : floating) ||
            window.CinemaToolPane.IsEffectivelyVisible != cinema || floating.IsVisible == cinema ||
            !window.PreviewNormalTools.IsEffectivelyVisible || !content.IsEffectivelyVisible)
            throw new Exception("Unexpected studio tool host");
        if (cinema && (window.PreviewWorkspace.Bounds.Width < 420 ||
            window.PreviewWorkspace.Bounds.Right > window.CinemaToolPane.Bounds.Left ||
            window.DustFloatingPalette.IsVisible || window.CropFloatingPalette.IsVisible ||
            (Grid.GetRow(window.SerialGraph) == 0) != (window.Width <= 1280)))
            throw new Exception("Cinema tool covered the viewer or failed to fold the graph");
        if (dust)
        {
            foreach (var button in new Button[] { window.DustAddBtn, window.DustEraseBtn, window.DustMaskViewBtn, window.DustCompareBtn })
            {
                var origin = button.TranslatePoint(default, content);
                if (!button.IsEffectivelyVisible || origin == null ||
                    !new Rect(content.Bounds.Size).Contains(new Rect(origin.Value, button.Bounds.Size)))
                    throw new Exception($"Dust action clipped: {button.Name}");
            }
        }
        else
        {
            VerifyOrientationTools(window);
            if (!window.CropDoneBtn.IsEffectivelyVisible || window.CropAspectPresetSection.IsVisible == lean ||
                window.CropRotationSliderSection.IsVisible == lean || window.DarkroomCropInteractiveHint.IsVisible != lean)
                throw new Exception("Unexpected crop controls");
        }
    }

    private static void VerifyOrientationTools(MainWindow window)
    {
        var orientation = window.FindControl<StackPanel>("CropOrientationTools")!;
        string[] labels = ["逆时针 90°", "顺时针 90°", "水平翻转", "竖直翻转"];
        var buttons = orientation.Children.OfType<Button>().ToArray();
        if (!buttons.Select(AutomationProperties.GetName).SequenceEqual(labels.Select(Loc.T)) ||
            buttons.Any(button => !button.IsEffectivelyVisible || !button.IsEnabled ||
                                  !Equals(ToolTip.GetTip(button), AutomationProperties.GetName(button))))
            throw new Exception("Preview orientation group is missing an accessible rotation or flip action");
    }

    internal static void VerifyScopeHeader(MainWindow window)
    {
        var switcher = window.FindControl<TabStrip>("ScopeSwitcher")!;
        var clipping = window.FindControl<ToggleButton>("ClippingBtn")!;
        double gap = clipping.TranslatePoint(default, window)!.Value.X -
            switcher.TranslatePoint(new Point(switcher.Bounds.Width, 0), window)!.Value.X;
        if (gap < 8)
            throw new Exception($"Scope segments crowd the clipping tools ({gap}px gap)");
    }

    internal static void VerifyReadouts(MainWindow window, string panelName, int count)
    {
        var panel = window.FindControl<StackPanel>(panelName)!;
        var rows = panel.GetVisualDescendants().OfType<SliderRow>().Where(r => r.IsEffectivelyVisible).ToArray();
        if (rows.Length != count) throw new Exception($"{panelName} showed {rows.Length} rows, expected {count}");
        double X(Control control, double fraction) =>
            control.TranslatePoint(new Point(control.Bounds.Width * fraction, 0), window)!.Value.X;
        var first = rows[0].FindControl<Slider>("Sld")!;
        foreach (var row in rows)
        {
            var slider = row.FindControl<Slider>("Sld")!;
            var spin = row.FindControl<NumericUpDown>("Spin")!;
            double right = panelName == "PrinterLightDeck" ? X(panel, 1) : X(rows[0], 1);
            if (slider.Bounds.Width <= 0 || Math.Abs(X(spin, 1) - right) > 1 ||
                (panelName == "DevelopInspector" && new[] { 0d, .5, 1 }.Any(f => Math.Abs(X(slider, f) - X(first, f)) > 1)))
                throw new Exception($"Misaligned {panelName} row {row.Label}");
        }
    }

    private static void VerifyInspectorSpine(MainWindow window, string output, string language, bool dark)
    {
        var tone = window.FindControl<Expander>("FinishingToneSection")!;
        tone.IsExpanded = true;
        var colour = window.FindControl<Expander>("FinishingColourSection")!;
        colour.IsExpanded = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        string[] labels = ["曝光", "反差", "饱和度", "色温", "色调", "黑场", "阴影", "高光", "白场"];
        var scroll = window.FindControl<ScrollViewer>("PanelScroll")!;
        var rows = scroll.GetVisualDescendants().OfType<SliderRow>().Where(row => row.IsEffectivelyVisible).ToArray();
        var aligned = labels.Select(label => rows.Single(row => row.Label == Loc.T(label))).ToArray();
        var exposure = aligned[0];
        foreach (var row in aligned)
        {
            if (row.Bounds.Width != exposure.Bounds.Width || TrackLeft(row) != TrackLeft(exposure) ||
                ReadoutRight(row) != ReadoutRight(exposure))
                throw new Exception($"{row.Label} does not align with the exposure slider and numeric readout");
        }

        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(output, $"workspace-{language}-{(dark ? "dark" : "light")}-inspector.png"));
        colour.IsExpanded = false;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        double TrackLeft(SliderRow row) => row.FindControl<Slider>("Sld")!.TranslatePoint(default, window)!.Value.X;
        double ReadoutRight(SliderRow row)
        {
            var spin = row.FindControl<NumericUpDown>("Spin")!;
            return spin.TranslatePoint(new Point(spin.Bounds.Width, 0), window)!.Value.X;
        }
    }

    private static void VerifySyncLabels(MainWindow window, MainViewModel vm)
    {
        Check("SyncControllerButton", Loc.T("同步…"));

        var other = new RollFrame("other.tif");
        vm.Frames.Add(other);
        if (vm.ContextTargetCount != 1 || vm.SyncControllerLabel != Loc.F($"同步到{Loc.F($"其余 {1} 帧")}") ||
            window.FindControl<TextBlock>("SyncLabel")!.Text != vm.SyncControllerLabel)
            throw new Exception("Available sync actions lost their target counts");
        vm.Frames.Remove(other);

        void Check(string name, string label)
        {
            var button = window.FindControl<Button>(name)!;
            if (window.FindControl<TextBlock>("SyncLabel")!.Text != label || button.IsEnabled || !ToolTip.GetShowOnDisabled(button) ||
                !Equals(ToolTip.GetTip(button), Loc.T("卷中至少需要两帧才能同步。")))
                throw new Exception($"{name} did not explain its disabled state");
        }
    }

    private static void VerifySliderReadout(MainWindow window)
    {
        var row = window.FindControl<ScrollViewer>("PanelScroll")!.GetVisualDescendants()
            .OfType<SliderRow>().First(control => control.IsEffectivelyVisible);
        var spin = row.FindControl<NumericUpDown>("Spin")!;
        var thumb = row.GetVisualDescendants().OfType<Thumb>().Single();
        var face = spin.GetVisualDescendants().OfType<Border>().Single(border => border.TemplatedParent is ButtonSpinner);
        // Compare the final state independently of the headless animation clock.
        spin.Transitions = null;
        var editorFace = spin.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_BorderElement");
        if (thumb.Bounds.Size != new Size(16, 24) || spin.Bounds.Size != new Size(56, 22))
            throw new Exception($"Unexpected precision slider or readout dimensions: thumb={thumb.Bounds.Size}, readout={spin.Bounds.Size}");

        window.MouseMove(new Point(1, 1));
        CheckReadout(Colors.Transparent, Colors.Transparent);
        var point = spin.TranslatePoint(new Point(28, 11), window)!.Value;
        window.MouseMove(point);
        CheckReadout(BrushColor("GrooveBrush"), BrushColor("BorderBrush2"));
        spin.GetVisualDescendants().OfType<TextBox>().Single().Focus(NavigationMethod.Tab);
        window.MouseMove(new Point(1, 1));
        CheckReadout(BrushColor("GrooveBrush"), BrushColor("AccentBrush"));
        spin.IsEnabled = false;
        CheckReadout(Colors.Transparent, Colors.Transparent);
        spin.ClearValue(InputElement.IsEnabledProperty);

        void CheckReadout(Color background, Color border)
        {
            if ((face.Background as ISolidColorBrush)?.Color != background ||
                (face.BorderBrush as ISolidColorBrush)?.Color != border ||
                (editorFace.Background as ISolidColorBrush)?.Color.A != 0 ||
                (editorFace.BorderBrush as ISolidColorBrush)?.Color.A != 0)
                throw new Exception($"Numeric readout expected {background}/{border}, got {face.Background}/{face.BorderBrush} " +
                    $"with editor {editorFace.Background}/{editorFace.BorderBrush}");
        }

        Color BrushColor(string key)
        {
            window.TryFindResource(key, window.ActualThemeVariant, out var brush);
            return ((ISolidColorBrush)brush!).Color;
        }
    }

    private static void VerifyAutoCalibration(MainWindow window, MainViewModel vm, string language, Action<Control> click)
    {
        window.FindControl<TabControl>("PanelTabs")!.SelectedIndex = 0;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var primary = window.FindControl<Button>("AutoCalPrimaryBtn")!;
        var label = window.FindControl<TextBlock>("AutoCalPrimaryLabel")!;
        var more = window.FindControl<Button>("AutoCalMoreBtn")!;
        more.BringIntoView();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var menu = (MenuFlyout)more.Flyout!;
        var modes = menu.Items.OfType<MenuItem>().ToArray();
        string[] labels = language == "zh"
            ? ["自动校准 · 整卷", "自动校准 · 单张", "自动校准 · 逐帧"]
            : ["Auto · Roll", "Auto · Frame", "Auto · Per-Frame"];

        void Check(int active, string expectedLabel)
        {
            var (runTip, switchTip) = Loc.Current == "zh"
                ? ($"点击运行「{expectedLabel}」。", "切换自动校准模式")
                : ($"Click to run “{expectedLabel}”.", "Switch auto-calibration mode");
            if (label.Text != expectedLabel || !Equals(ToolTip.GetTip(primary), runTip) ||
                !Equals(ToolTip.GetTip(more), switchTip) ||
                !modes.Select(item => item.IsChecked).SequenceEqual(modes.Select((_, index) => index == active)))
                throw new Exception($"Auto-calibration did not retain {expectedLabel}");
        }

        // Roll and per-frame calibration both signal an attempt through progress or status.
        // The progress guard lets us exercise the primary dispatch without decoding files.
        const string progress = "Workspace preview";
        vm.RollAnalysisProgress = progress;
        vm.StatusText = "";
        void SelectMode(int active)
        {
            click(more);
            click(modes[active]);
            Check(active, labels[active]);
            if (vm.RollAnalysisProgress != progress || vm.StatusText.Length != 0 || vm.HasLongTask)
                throw new Exception($"Selecting {labels[active]} started calibration");
        }

        Check(0, labels[0]);
        SelectMode(1);
        Loc.Apply(language == "zh" ? "en" : "zh");
        Check(1, language == "zh" ? "Auto · Frame" : "自动校准 · 单张");
        Loc.Apply(language);

        SelectMode(2);
        string blocked = Loc.T("请等整卷分析完成后再运行逐张校准。");
        click(primary);
        if (vm.StatusText != blocked)
            throw new Exception("Primary calibration button did not execute its remembered mode");

        Check(2, labels[2]);
        vm.StatusText = "";
        SelectMode(0);
        click(primary);
        // The real fixture can finish decoding asynchronously after the click returns.
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (vm.RollAnalysisProgress.Length != 0 && deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        if (vm.RollAnalysisProgress.Length != 0)
            throw new Exception("Primary calibration button did not execute the selected shared-roll mode");

        // Single-frame calibration needs a linear preview to get as far as reporting status.
        var negative = new ImageBuffer(120, 80);
        for (int y = 0; y < negative.Height; y++)
        for (int x = 0; x < negative.Width; x++)
        {
            float transmission = x < 4 || x >= negative.Width - 4 ? 1f : 0.12f + 0.58f * x / negative.Width;
            int offset = 3 * (y * negative.Width + x);
            negative.Data[offset] = 0.74f * transmission;
            negative.Data[offset + 1] = 0.53f * transmission;
            negative.Data[offset + 2] = 0.33f * transmission;
        }

        var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "Workspace preview",
            CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
        var working = new WorkingFrame(negative, WorkingSpaceId.LinearAcesCgV1,
            WorkingAdmission.LegacyUncharacterizedPassthrough, new SourceDescriptor("preview", "preview", encoding, "preview"));
        var previewWorking = typeof(MainViewModel).GetField("_previewWorking", BindingFlags.NonPublic | BindingFlags.Instance)!;
        previewWorking.SetValue(vm, working);
        vm.StatusText = "";
        vm.RollAnalysisProgress = progress;
        try
        {
            SelectMode(1);
            click(primary);
            if (vm.StatusText.Length == 0 || vm.RollAnalysisProgress != progress)
                throw new Exception("Primary calibration button did not execute the selected single-frame mode");
        }
        finally
        {
            previewWorking.SetValue(vm, null);
            vm.RollAnalysisProgress = "";
        }
    }

    private static void VerifyPureNegBranding(MainWindow window, Action<Control> click)
    {
        click(window.FindControl<ToggleButton>("DustToolBtn")!);
        VerifyDustReadouts(window);
        var logo = window.FindControl<Viewbox>("PureNegButtonLogo")!;
        if (logo is not { Bounds.Width: 17, Bounds.Height: 17, Child: Grid clip } ||
            clip.Children.Single() is not Image { Source: Bitmap })
            throw new Exception("PURENeg toolbar icon is missing");

        var options = window.FindControl<Button>("DustOptionsBtn")!;
        click(options);
        var settings = window.FindControl<StackPanel>("DustSettingsPanel")!;
        CheckPlate(settings.GetVisualDescendants().OfType<Image>().Single());
        options.Flyout!.Hide();

        var dialog = new PureNegInfoDialog();
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        CheckPlate(dialog.GetVisualDescendants().OfType<Image>().Single());
        dialog.Close();
        click(window.FindControl<Button>("DustApplyBtn")!);

        static void CheckPlate(Image logo)
        {
            if (logo is not { Source: Bitmap, Parent: Border { Background: ISolidColorBrush plate } } ||
                plate.Color != Color.Parse("#1B1D20"))
                throw new Exception("PURENeg lockup is missing its dark plate");
        }
    }

    private static void VerifyDustReadouts(MainWindow window)
    {
        if (window.DustFeather.FindControl<NumericUpDown>("Spin")!.Text != "22%" || window.DustOpacity.FindControl<NumericUpDown>("Spin")!.Text != "100%" ||
            window.DustThreshold.IsVisible)
            throw new Exception("Unexpected initial manual brush or spot inspection readout");
        window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, null);
        window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, null);
        if (!window.DustThreshold.IsVisible || window.DustThreshold.FindControl<NumericUpDown>("Spin")!.Text != "50%")
            throw new Exception("Spot inspection shortcut did not reveal the threshold and percentage");
        window.DustFeather.Value = .35;
        window.DustOpacity.Value = .8;
        window.DustThreshold.Value = .6;
        if (window.DustFeather.FindControl<NumericUpDown>("Spin")!.Text != "35%" || window.DustOpacity.FindControl<NumericUpDown>("Spin")!.Text != "80%" ||
            window.DustThreshold.FindControl<NumericUpDown>("Spin")!.Text != "60%")
            throw new Exception("Dust readouts did not follow their sliders");
        window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, null);
        window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, null);
        if (window.DustThreshold.IsVisible)
            throw new Exception("Leaving spot inspection left its threshold visible");
    }
}
