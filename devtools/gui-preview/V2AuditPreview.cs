using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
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
using SkiaSharp;

internal static class V2AuditPreview
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(string output)
    {
        Environment.SetEnvironmentVariable("OPENREVELARE_REDUCED_MOTION", "1");
        var path = Path.GetFullPath("devtools/stageshow/src/frame.jpg");
        using var source = SKBitmap.Decode(path);
        var buffer = new ImageBuffer(source.Width, source.Height);
        var pixels = source.Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            buffer.Data[i * 3] = pixels[i].Red / 255f;
            buffer.Data[i * 3 + 1] = pixels[i].Green / 255f;
            buffer.Data[i * 3 + 2] = pixels[i].Blue / 255f;
        }
        var histogram = HistogramData.FromBuffer(buffer.Data);
        var waveform = WaveformData.FromBuffer(buffer);
        // Program isolates the catalog in a fresh temporary data directory.
        string[] titles = ["Point Reyes", "Pacific Coast", "Mission Street", "Sierra Nevada"];
        string[] stocks = ["KODAK Portra 400", "VISION3 250D", "ILFORD HP5 Plus", "FUJICOLOR 100"];
        string?[] workflows = ["Modern", "CinemaDi", "Darkroom", null];
        for (int i = 0; i < 4; i++)
            Catalog.Upsert(new Catalog.Roll
            {
                Title = titles[i], FilmStock = stocks[i], FrameCount = i == 1 ? 24 : 36,
                ProjectPath = i == 3 ? "missing.ncproj" : path, CameraBody = i < 2 ? "Nikon F3" : "Leica M6",
                RenderWorkflow = workflows[i], HasCalibration = i < 3, CalibrationLocked = i == 1,
                OverriddenFrameCount = i == 1 ? 2 : 0, ImportedAt = new DateTime(2026, 9, 20).AddDays(-i)
            });

        var cinemaCaptured = new HashSet<(string, string)>();
        foreach (var (language, theme, width, height) in new[]
                 { ("zh", "dark", 1440, 900), ("zh", "light", 1440, 900), ("zh", "dark", 1280, 800), ("en", "dark", 1280, 800), ("en", "light", 1280, 800) })
        {
            Loc.Apply(language);
            App.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            App.ApplyViewerBackground("auto");
            using var sample = new Bitmap(path);
            using var vm = new MainViewModel();
            // No persisted cover files in the isolated catalog. Assign sample covers below.
            vm.Library.RefreshAsync().GetAwaiter().GetResult();
            if (vm.Library.Rolls.Count != 4) throw new Exception("Expected four indexed rolls");
            var sheetOptions = new SheetComposer.Options();
            using var cover = SheetComposer.Compose(SheetComposer.BuildGrid(Enumerable.Repeat(buffer, 24).ToArray(), 640, sheetOptions),
                new RollNotes { CameraBody = "Nikon F3" }, sheetOptions);
            foreach (var card in vm.Library.Rolls.Where(c => !c.Missing)) card.Cover = cover;
            for (int i = 0; i < 24; i++) vm.Frames.Add(new RollFrame(path) { Thumbnail = i == 0 ? new Bitmap(path) : sample });
            void Seed(string field, object value) => typeof(MainViewModel).GetField(field, Instance)!.SetValue(vm, value);
            Seed("_currentFrame", vm.Frames[0]);
            Seed("_paramsLoaded", true);
            // Seed the workbench without starting roll-wide thumbnail decoding on each switch.
            void Workflow(RenderWorkflowMode mode)
            {
                Seed("_renderWorkflow", mode);
                foreach (var frame in vm.Frames) frame.Params.RenderWorkflow = mode;
                typeof(MainViewModel).GetMethod("NotifyDiControls", Instance)!.Invoke(vm, null);
            }
            vm.SaveState = ProjectSaveState.Saved;
            vm.HasImage = true;
            vm.ShowLibrary = true;
            var window = new MainWindow { DataContext = vm, Width = width, Height = height };
            T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var host = Get<EmbeddedOverlayHost>("RollProgressHost");
            // Render the actual card in the managed tree on the headless platform (no child HWND).
            host.Child = host.Content;
            window.Show();
            void Capture(string name, params string[] controls)
            {
                vm.PreviewImage ??= new Bitmap(path);
                vm.Histogram = histogram;
                vm.Waveform = waveform;
                Save(window, output, $"{name}-{language}-{theme}-{(int)window.Width}x{(int)window.Height}", controls);
            }
            Capture("library", "Library");
            var cards = window.GetVisualDescendants().OfType<Border>().Where(card => card.Name == "Card").ToArray();
            if (cards.Length != 4) throw new Exception("Roll wall did not realize four cards");
            foreach (var card in cards) Inside(card, window);
            var more = cards[1].GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("cardMore"));
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            if (cards[1].ContextMenu is not { IsOpen: true } menu || menu.Items[0] is not MenuItem openItem ||
                openItem.DataContext != vm.Library.Selected)
                throw new Exception("Card menu lost its roll");
            menu.Close();
            vm.Library.ListView = true;
            Capture("library-list", "Library");
            cards = window.GetVisualDescendants().OfType<Border>().Where(card => card.Name == "Card").ToArray();
            if (cards.Length != 4 || cards.Any(card => card.Bounds.Height > 65 || card.Bounds.Width < 600))
                throw new Exception($"Archive row size: {cards[0].Bounds}");
            vm.Library.ListView = false;
            vm.Library.Facets.First().Options.First().IsChecked = true;
            Capture("library-filtered", "Library");
            vm.Library.ClearFilters();
            vm.EnterDevelop();
            vm.EnterFilmCalibration();
            Capture("calibration", "ScopeBezel", "FilmCalibrationPanel", "ScopeSignalStageBadge", "Densitometer");
            if (Get<Expander>("CapturePrep").IsExpanded || Get<TextBlock>("DMinLevelReadout").Text != vm.DMinLevel.ToString("F3") ||
                Get<TextBlock>("DMaxLevelReadout").Text != vm.DMaxLevel.ToString("F3"))
                throw new Exception("Unexpected calibration drawer or endpoint precision");
            if (width == 1280)
            {
                window.Width = 1000;
                window.Height = 700;
                Capture("calibration", "CalibrationProvenanceBar", "DustToolBtn", "CalibrationFooter");
                window.Width = width;
                window.Height = height;
                Settle(window);
            }
            CaptureTool("crop-calibration", window.FilmCalibrationPanel, false);
            CaptureTool("dust-calibration", window.FilmCalibrationPanel, true);
            vm.EnterDevelop();
            Workflow(RenderWorkflowMode.Modern);
            Capture("standard", "PreviewViewport", "FilmRail", "InspectorWorkspace");
            WorkspacePreview.VerifyScopeHeader(window);
            // Standard expands Colour (Vibrance and Saturation) on taller workspaces.
            WorkspacePreview.VerifyReadouts(window, "DevelopInspector", height >= 760 ? 10 : 8);
            var tabs = Get<TabControl>("PanelTabs");
            tabs.SelectedItem = Get<TabItem>("InfoPage");
            Capture("info", "RollSummary", "EditRollNotes");
            if (Get<Border>("ScopeBezel").IsVisible || Get<StackPanel>("RollNotesForm").IsVisible)
                throw new Exception("Info must start folded in summary mode");
            var edit = Get<Avalonia.Controls.Primitives.ToggleButton>("EditRollNotes");
            edit.IsChecked = true;
            Capture("info-edit", "RollNotesForm");
            edit.IsChecked = false;
            tabs.SelectedItem = Get<TabItem>("WorkbenchPage");
            if (Get<Button>("ExportButton").Classes.Contains("primary") || !Get<Button>("SyncControllerButton").IsEffectivelyVisible ||
                Get<Border>("FilmSelectionBar").IsVisible != vm.HasFrameSelection)
                throw new Exception("Invalid develop actions or selection footer");
            void CaptureTool(string name, Control workflow, bool dust)
            {
                Settle(window);
                Rect CanvasBounds() => new(window.ViewPort.TranslatePoint(default, window)!.Value, window.ViewPort.Bounds.Size);
                var before = CanvasBounds();
                bool cinema = workflow == window.GradingConsole;
                bool lean = !dust && workflow == window.DarkroomBench;
                var toggle = dust ? window.DustToolBtn : vm.IsFilmCalibrationOpen ? window.CalibrationCropBtn : window.QuickCropBtn;
                var content = dust ? window.DustPaletteContent : window.CropPaletteContent;
                var floating = dust ? window.DustFloatingPalette : window.CropFloatingPalette;
                var footer = dust ? window.DustPaletteFooter : window.CropPaletteFooter;
                toggle.IsChecked = true;
                Click(toggle.Name!);
                Capture(name, cinema ? "CinemaToolPane" : floating.Name!, content.Name!, footer.Name!, "PreviewViewport");
                WorkspacePreview.VerifyTool(window, dust, cinema, lean);
                if (!workflow.IsEffectivelyVisible || !workflow.IsEffectivelyEnabled ||
                    window.DevelopExportGroup.IsEnabled || (!cinema && CanvasBounds() != before))
                    throw new Exception($"{name} changed the preview, workflow or export safety state");
                if (cinema)
                {
                    Inside(window.CinemaToolPane, window.CinemaWorkspace);
                    Inside(window.CinemaToolSplitter, window.CinemaWorkspace);
                    Inside(window.ScopePlotHost, window.GradingConsole);
                }
                else Inside(floating, window.WorkspaceGrid);
                Console.WriteLine($"{name} {window.Width}x{window.Height} viewer={CanvasBounds()} tool={(cinema ? window.CinemaToolPane.Bounds : floating.Bounds)} graph={window.SerialGraph.Bounds}");
                if (workflow == window.WorkflowInspectorBody)
                {
                    Click(dust ? "DetachDustBtn" : "DetachCropBtn");
                    var detached = window.OwnedWindows.Single(w => w.Content == content);
                    Settle(detached);
                    Inside(dust ? window.DockDustBtn : window.DockCropBtn, detached);
                    Inside(footer, detached);
                    Inside(dust ? window.DustToolbar : window.CropOrientationTools, detached);
                    Save(detached, output, $"{name}-detached-{language}-{theme}-{width}x{height}", []);
                    Click(dust ? "DockDustBtn" : "DockCropBtn");
                    Settle(window);
                    Inside(floating, window.WorkspaceGrid);
                }
                Click(cinema ? "CinemaToolCloseBtn" : dust ? "DustApplyBtn" : "CropPaletteCloseBtn");
                Settle(window);
                if (CanvasBounds() != before) throw new Exception($"{name} exit changed the preview bounds");
            }
            CaptureTool("crop", window.WorkflowInspectorBody, false);
            CaptureTool("dust", window.WorkflowInspectorBody, true);
            var status = Get<Border>("StatusBar");
            var diagnostic = Get<Border>("ColorDiagnosticStatus");
            diagnostic.IsVisible = true;
            Get<TextBlock>("ColorDiagnosticText").Text = "ACEScg / SDR / sRGB";
            var task = Get<Button>("TaskCenterButton");
            var save = Get<Button>("SaveStatus");
            Settle(window);
            var render = Get<Button>("RenderSummaryButton");
            Control[] slots = [save, render, diagnostic, task];
            Rect Slot(Control item) => new(item.TranslatePoint(default, status)!.Value, item.Bounds.Size);
            var before = slots.Select(Slot).ToArray();
            string original = vm.StatusText;
            vm.StatusText = new string('W', 1024);
            Settle(window);
            foreach (var item in slots) Inside(item, status);
            var after = slots.Select(Slot).ToArray();
            if (status.Bounds.Height != 28 || !before.SequenceEqual(after) ||
                after.Zip(after.Skip(1)).Any(pair => pair.First.Right > pair.Second.Left) ||
                Slot(Get<TextBlock>("ContextStatus")).Right > Slot(render).Left)
                throw new Exception("Status slots moved or overlapped");
            Console.WriteLine("Status slots stable with a 1024-character message");
            vm.StatusText = original;
            diagnostic.IsVisible = false;
            var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "Proofs",
                CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
            // The reference JPEG is a positive. Supply a synthetic linear negative to the carrier and proofs.
            var negative = new ImageBuffer(buffer.Width, buffer.Height);
            for (int i = 0; i < negative.Data.Length; i++)
                negative.Data[i] = MathF.Pow(10, -1.6f * buffer.Data[i]) * (i % 3 == 0 ? .9f : i % 3 == 1 ? .55f : .35f);
            var scan = new WorkingFrame(negative, WorkingSpaceId.LinearAcesCgV1,
                WorkingAdmission.LegacyUncharacterizedPassthrough, new SourceDescriptor("preview", "preview", encoding, "preview"));
            Seed("_tBaseR", .9);
            Seed("_tBaseG", .55);
            Seed("_tBaseB", .35);
            void RenderPrint()
            {
                var p = vm.RenderParamsForTest();
                var print = Pipeline.Render(scan, p, ColorPipelineVersion.DiV3, vm.PresentationColorManagement);
                vm.PreviewImage = OpenRevelare.Gui.Interop.BitmapConvert.ToBitmap(print.Pixels, p.ResolvedOutputSpace);
            }
            Workflow(RenderWorkflowMode.CinemaDi);
            if (cinemaCaptured.Add((language, theme)))
            {
                static void WaitForPreviews(Task previews)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (!previews.IsCompleted)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        Dispatcher.UIThread.RunJobs();
                        Thread.Sleep(5);
                    }
                    previews.GetAwaiter().GetResult();
                }

                foreach (var branch in new[] { CinemaDiRenderBranch.DigitalCinema, CinemaDiRenderBranch.FilmPrint })
                {
                    vm.CinemaBranch = branch;
                    vm.RefreshPrintLuts();
                    Seed("_previewWorking", scan);
                    WaitForPreviews(vm.EnsureCinemaLutPreviewsForTestAsync());
                    var galleryStocks = vm.CinemaStocks;
                    if (vm.CinemaLutPreviews.Length != galleryStocks.Length || galleryStocks.Where((stock, index) =>
                        stock.Path.Length > 0 && stock.Availability.IsAvailable && !stock.Availability.NeedsConfirmation
                        && vm.CinemaLutPreviews[index] is null).Any())
                        throw new Exception($"Missing Cinema DI samples for {language} {theme} ({branch})");
                }
                foreach (var (w, h) in new[] { (1000, 700), (1280, 800), (1440, 900), (1920, 1080) })
                {
                    window.Width = w;
                    window.Height = h;
                    vm.SelectedDiNode = 2;
                    RenderPrint();
                    Settle(window);
                    WaitForPreviews(vm.EnsureCinemaNodePreviewsForTestAsync());
                    if (!window.GraphWires.Ribbon && vm.CinemaNodePreviews.Any(image => image is null))
                        throw new Exception($"Missing Cinema DI node previews for {language} {theme} at {w}x{h}");
                    Capture("cinema-di", "DiTimelineContainer", "PreviewViewport", "SerialGraph", "LightWheel", "StockDeck", "ScopePlotHost");
                    if (window.InspectorWorkspace.IsEffectivelyVisible) throw new Exception("DI inspector leaked");
                    Inside(window.LightWheel, window.GradingConsole);
                    Inside(window.ScopePlotHost, window.GradingConsole);
                    CaptureTool("dust-cinema-di", window.GradingConsole, true);
                    CaptureTool("crop-cinema-di", window.GradingConsole, false);
                    vm.SelectedDiNode = 3;
                    vm.ShowCineonLogView();
                    WaitForPreviews(vm.EnsureCinemaNodePreviewsForTestAsync());
                    Save(window, output, $"cinema-di-log-{language}-{theme}-{w}x{h}", ["LogProbe", "TrimDeck", "Curves"]);
                    Inside(window.Curves, window.GradingConsole);
                    Inside(window.Curves.FindControl<CurveCanvas>("Canvas")!, window.DiCurvesHost);
                    // Leave Log without scheduling a competing viewport render for the synthetic scan.
                    typeof(MainViewModel).GetField("_previewWorking", Instance)!.SetValue(vm, null);
                    vm.HideCineonLogView();
                    Seed("_previewWorking", scan);
                    vm.SelectedDiNode = 2;
                    window.CinemaFocusViewerBtn.IsChecked = true;
                    Click("CinemaFocusViewerBtn");
                    Capture("cinema-di-focus", "PreviewViewport", "FocusLutBar", "DiLightR", "DiLightG", "DiLightB", "ScopePlotHost");
                    double share = window.PreviewViewport.Bounds.Width * window.PreviewViewport.Bounds.Height / (w * (double)h);
                    double minimum = w == 1000 ? .58 : w == 1280 ? .63 : w == 1440 ? .67 : .72;
                    if (window.ConsoleScale.LayoutTransform != null || window.TrimScale.LayoutTransform != null || share < minimum)
                        throw new Exception($"Cinema Focus proportions or native scaling failed at {w}x{h}: {share:P2}");
                    foreach (var control in new Control[] { window.DiLightR, window.DiLightG, window.DiLightB, window.ScopePlotHost })
                        Inside(control, window.GradingConsole);
                    window.CinemaFocusViewerBtn.IsChecked = false;
                    Click("CinemaFocusViewerBtn");
                    vm.PreviewImage = null;
                }
                typeof(MainViewModel).GetField("_previewWorking", Instance)!.SetValue(vm, null);
                window.Width = width;
                window.Height = height;
                Settle(window);
            }
            Seed("_currentFrame", vm.Frames[4]);
            Seed("_previewWorking", scan);
            foreach (var frame in vm.Frames)
                frame.NegativeThumbnail = vm.CreateNegativeThumbnail(negative, frame.Params, frame.Path);
            var paper = (DarkroomModeSettings)typeof(MainViewModel).GetField("_darkroomSettings", Instance)!.GetValue(vm)!;
            paper.PaperBorderPercent = 6;
            Workflow(RenderWorkflowMode.Darkroom);
            RenderPrint();
            Capture("darkroom", "ProofingDock", "PreviewToolbar", "PreviewViewport", "TimerWellBorder", "CarrierStack");
            Inside(window.CarrierStack, window.DarkroomBench);
            CaptureTool("dust-darkroom", window.DarkroomBench, true);
            CaptureTool("crop-darkroom", window.DarkroomBench, false);
            window.CarrierStack.SetFanPreview(true);
            Capture("darkroom-carrier-fanned", "CarrierStack");
            window.CarrierStack.SetFanPreview(false);
            if (width == 1280)
            {
                window.Width = 1000; window.Height = 700;
                Capture("darkroom", "CarrierStack", "BenchScroll");
                Inside(window.CarrierStack, window.DarkroomBench);
                double rig = window.DarkroomEnlargerRig.Height;
                vm.StartMeter();
                Capture("darkroom-meter-grey", "MeterStepBar", "MeterConclusionText", "MeterFooterBar", "MeterCancelBtn");
                vm.SampleMeter((.16, .1, .15, .2), false);
                vm.SampleMeter((.16, .1, .15, .2), true);
                Capture("darkroom-meter-invalid", "MeterConclusionText", "MeterFooterBar", "MeterReselectShadowBtn", "MeterCancelBtn");
                if (window.DarkroomEnlargerRig.Height != 110 || window.MeterComparisonBox.IsVisible ||
                    window.MeterComparisonBox.DesiredSize.Height != 0)
                    throw new Exception("Darkroom Meter rig or empty comparison occupied space");
                foreach (var control in new Control[] { window.MeterConclusionText, window.MeterReselectShadowBtn, window.MeterCancelBtn })
                    Inside(control, window.DarkroomBench);
                vm.CancelMeter();
                Settle(window);
                if (window.DarkroomEnlargerRig.Height != rig) throw new Exception("Darkroom Meter did not restore the rig");
                Click("DarkroomCarrierButton");
                Capture("darkroom-lightbox-negative", "ContactSheetLayer");
                Click("ReturnToPrint");
                window.Width = width; window.Height = height;
                Settle(window);
            }
            if (window.WorkspaceGrid.ColumnDefinitions[0].ActualWidth != 0 || window.ProofingDock.Bounds.Height != 30)
                throw new Exception("Unexpected darkroom rail or proofing bar size");
            if (window.InspectorWorkspace.IsEffectivelyVisible || window.PreviewViewport.Parent != window.DarkroomStageHost)
                throw new Exception("Darkroom must own the print stage");
            vm.EnlargerHeadMode = DarkroomHeadMode.AdditiveRgb;
            Capture("darkroom-rgb", "AdditiveTimer", "DarkroomEnlargerRig");
            vm.EnlargerHeadMode = DarkroomHeadMode.SubtractiveYmc;
            Seed("_cropRect", DarkroomOpticalCropMath.ToCropRect(1, 0, 0, vm.OrientedFrameAspect, DarkroomPaperAspect.Ratio5x4)!.Value);
            Seed("_rotation", 2.5);
            RenderPrint();
            typeof(MainViewModel).GetMethod("NotifyOpticalCrop", Instance)!.Invoke(vm, null);
            Capture("darkroom-aspect-rotation", "DarkroomPaperEaselBtn", "ResetOpticalCrop");
            Inside(window.ResetOpticalCrop, window.ResetOpticalCrop.GetVisualAncestors().OfType<ScrollViewer>().First());
            Seed("_rotation", 0d);
            var crop = DarkroomOpticalCropMath.ToCropRect(2.25, .15, -.2)!.Value;
            Seed("_cropRect", crop);
            RenderPrint();
            typeof(MainViewModel).GetMethod("NotifyOpticalCrop", Instance)!.Invoke(vm, null);
            Capture("darkroom-crop", "ResetOpticalCrop", "CarrierFilm", "DarkroomEnlargerRig");
            vm.ShowNegativeView();
            Capture("darkroom-negative", "PrintComposition");
            // Render the fixture synchronously so a delayed positive cannot replace the next paper sample.
            Seed("_suppressRender", true);
            try { vm.ShowPositiveView(); }
            finally { Seed("_suppressRender", false); }
            RenderPrint();
            Settle(window);
            double full = window.PreviewViewport.Bounds.Height;
            vm.IsTestStripOpen = true;
            Capture("darkroom-strip", "ProofingDock", "TestStripView");
            if (window.PreviewViewport.Bounds.Height >= full || window.PreviewViewport.Bounds.Bottom > window.ProofingDock.Bounds.Top)
                throw new Exception("Dock did not yield space");
            vm.BeginRingAroundSession();
            Capture("darkroom-ring", "RingAroundView");
            // Seed the synthetic paper without scheduling an edit against a non-project frame.
            paper.PaperSurfaceMatte = .35;
            paper.PaperPreflash = .03;
            void NotifyPaper() => typeof(MainViewModel).GetMethod("NotifyPaper", Instance)!.Invoke(vm, null);
            NotifyPaper();
            RenderPrint();
            vm.IsHdCurveOpen = true;
            Capture("darkroom-hd", "HdCurvePlot");
            string stock = vm.DarkroomPaperStock;
            paper.PaperSurfaceMatte = paper.PaperPreflash = 0;
            paper.PaperStock = "ilford-mgfb";
            paper.PaperGrade = 2.5;
            NotifyPaper();
            RenderPrint();
            vm.IsGradeStripOpen = true;
            Capture("darkroom-grade", "GradeStripView", "MultigradeScale");
            vm.CloseAllDarkroomFloatingWindows();
            paper.PaperStock = stock;
            paper.PaperGrade = 2;
            typeof(MainViewModel).GetField("_cropRect", Instance)!.SetValue(vm, null);
            typeof(MainViewModel).GetMethod("NotifyOpticalCrop", Instance)!.Invoke(vm, null);
            NotifyPaper();
            typeof(MainViewModel).GetField("_previewWorking", Instance)!.SetValue(vm, null);
            Settle(window);
            if (window.PreviewViewport.Bounds.Height != full) throw new Exception("Dock did not collapse");
            void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("DarkroomCarrierButton");
            Capture("darkroom-contact", "ContactSheetLayer", "ContactLightTable");
            Capture("darkroom-lightbox-negative", "ContactLightTable");
            Click("ContactSheetPositiveModeBtn");
            Capture("darkroom-lightbox-positive", "ContactLightTable");
            Click("ContactSheetNegativeModeBtn");
            var grid = Get<ItemsControl>("ContactSheetGrid");
            var tableBounds = window.ContactLightTable.Bounds;
            var workspace = window.WorkspaceGrid.Bounds;
            var layout = ContactSheetLayout.Compute(tableBounds.Width, tableBounds.Height, 24);
            int seen = 0;
            for (int page = 0; page < layout.PageCount; page++)
            {
                if (page > 0)
                {
                    Click("ContactNextPage");
                    Settle(window);
                }
                CheckTiles();
                seen += grid.ItemCount;
            }
            if (seen != 24)
                throw new Exception($"Contact pagination: {seen} across {layout.PageCount} page(s)");
            Console.WriteLine($"Contact tiles inside sheet: {seen} across {layout.PageCount} page(s)");
            void CheckTiles()
            {
                var tiles = grid.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("contactTile")).ToArray();
                if (tiles.Length != grid.ItemCount) throw new Exception("Missing contact tiles");
                foreach (var tile in tiles) Inside(tile, Get<Border>("ContactLightTable"));
            }
            if (!window.DarkroomCarrierBar.IsVisible || !window.PreviewToolbar.IsVisible || window.ProofingDock.IsVisible ||
                window.ContactSheetBackdrop.Bounds.Size != workspace.Size || tableBounds.Width >= workspace.Width || tableBounds.Height >= workspace.Height ||
                Math.Abs(tableBounds.Center.X - workspace.Width / 2) > 1 || Math.Abs(tableBounds.Center.Y - workspace.Height / 2) > 1)
                throw new Exception("Contact table is not floating over the workbench");
            Click("ReturnToPrint");
            if (width == 1280 || theme == "light")
            {
                window.Width = 1280; window.Height = 800;
                Workflow(RenderWorkflowMode.Modern);
                vm.Frames[^1].NegativeThumbnail?.Dispose();
                vm.Frames[^1] = new RollFrame("missing.tif");
                Seed("_tiffInputAssumption", TiffInputAssumption.Unspecified);
                Seed("_tiffInputDetection", new TiffInputDetection(TiffInputAssumption.Srgb, null, TiffInputEvidence.ConventionalDefault, "TIFF"));
                typeof(MainViewModel).GetMethod("SetColorPipelineVersion", Instance)!.Invoke(vm, [ColorPipelineVersion.ManagedV2]);
                typeof(MainViewModel).GetMethod("NotifyProjectDependencies", Instance)!.Invoke(vm, null);
                vm.RollAnalysisProgress = "16 / 24";
                Capture("notices", "NoticeStrip", "MoreNoticesButton", "RollProgressHost");
                var strip = Get<Grid>("NoticeStrip");
                var pane = Get<Border>("PreviewViewport");
                var point = host.TranslatePoint(default, pane)!.Value;
                if (strip.Bounds.Height > 46 || Get<Panel>("NoticeSlot").Children.Count(c => c.IsVisible) != 1
                    || Get<TextBlock>("MoreNoticesText").Text != Loc.F($"另有 {2} 条提示") || host.Bounds.Width > 360
                    || Math.Abs(pane.Bounds.Width - point.X - host.Bounds.Width - 16) > 1
                    || Math.Abs(pane.Bounds.Height - point.Y - host.Bounds.Height - 16) > 1)
                    throw new Exception($"Notice geometry (TIFF {vm.ShowTiffInputNotice}, legacy {vm.ShowLegacyColorPipelineNotice}, dependency {vm.HasProjectDependencyWarning}): {strip.Bounds}, {host.Bounds}, {point}, {pane.Bounds}");
                Console.WriteLine($"L3: 1 + 2, {strip.Bounds.Height} DIP. L4: bottom right, 16 DIP inset");
                Dialogs(output, buffer, sample, language == "en" ? "en-narrow-" + theme : theme, language == "en");
            }

            window.DataContext = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Dialogs(string output, ImageBuffer buffer, Bitmap sample, string suffix, bool narrow)
    {
        void Render(string name, Window dialog, params string[] controls)
        {
            if (narrow) dialog.Width = Math.Max(dialog.MinWidth, Math.Min(dialog.Width, 540));
            if (narrow && dialog is DeviceCalibrationDialog) dialog.Height = dialog.MinHeight;
            dialog.Show();
            Save(dialog, output, name + "-" + suffix, controls);
            if (dialog is ContactSheetDialog sheet)
            {
                sheet.ArchiveTab.IsChecked = true;
                Save(sheet, output, "archive-" + suffix, ["ArchiveTab", "InfoLbl"]);
                var proof = sheet.Disp.Source;
                sheet.DetailView.IsChecked = true;
                Save(sheet, output, "detail-" + suffix, ["DetailView"]);
                if (sheet.Disp.Source != proof) throw new Exception("Zoom recomposed the sheet");
            }
            if (dialog is DeviceCalibrationDialog calibration)
            {
                void Click(string id) => calibration.GetVisualDescendants().OfType<Button>().Single(b => b.Name == id)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click("GoalFilmSystemColorChecker");
                Save(calibration, output, "colorchecker-" + suffix, []);
                Click("NewProfileButton");
                Click("GoalScannerIcc");
                Save(calibration, output, "scanner-" + suffix, []);
            }
            if (dialog is ImportDialog import)
            {
                if (import.FileList.Bounds.Height is < 64 or > 90)
                    throw new Exception($"Unexpected tray height {import.FileList.Bounds}");
                if (import.RgbCalibrationPanel.IsVisible) throw new Exception("RGB calibration panel should start hidden");
                import.RgbLightChoice.IsChecked = true;
                Settle(import);
                if (!import.RgbCalibrationPanel.IsVisible || import.OkBtn.IsEnabled || !import.ReadyHint.IsEffectivelyVisible)
                    throw new Exception("Hidden RGB optics validation");
                import.WhiteLightChoice.IsChecked = true;
                Settle(import);
                if (import.RgbCalibrationPanel.IsVisible || !import.OkBtn.IsEnabled) throw new Exception("White light import remained blocked");
            }
            if (dialog is ExportDialog export)
            {
                bool linear = name == "export-linear";
                if (export.LegacyIntent.IsVisible != linear || export.SceneIntent.IsVisible == linear || export.CineonIntent.IsVisible == linear)
                    throw new Exception($"Unsupported handoff visible in {name}");
            }
            dialog.Close();
        }
        var notes = new RollNotes { CameraBody = "Nikon F3", FilmStock = "Portra 400", FilmIso = "400", DevProcess = "C-41" };
        Render("sheet", new ContactSheetDialog(Enumerable.Repeat(buffer, 12).ToArray(), notes, true), "LayoutTab", "InfoLbl");
        Render("sync", new SyncDialog(new SyncOptions(), true), "WorkflowName");
        Render("roll", new RollInfoDialog("Portra 400", notes));
        Render("calibration", new DeviceCalibrationDialog());
        Render("save-failure", new SaveFailureDialog("Access denied (project.ncproj)"));
        Render("dust-training", Program.TrainingPreview(sample));
        Render("welcome", new Welcome20Dialog(), "Remember");
        Render("import", new ImportDialog(["Scans/Portra_01.tif", "Scans/Portra_02.tif"], true), "DropZone", "OkBtn");
        var plans = new[] { "Portra_01.tif", "Portra_02.tif" }.Select(file => StripPlan.Detect(file, buffer).First()).ToArray();
        foreach (var plan in plans) plan.Preview = sample;
        Render("split", new SplitDialog(plans), "Queue", "Stage", "AcceptBtn");
        foreach (var (name, index) in new[] { ("finished", 0), ("extdng", 1), ("scenedng", 2), ("cineon", 3), ("linear", 4) })
        {
            var dialog = new ExportDialog(false, ColorPipeline.DefaultOutput, 0, pipelineVersion: ColorPipelineVersion.DiV3,
                isPositiveFilm: index == 4, renderWorkflow: RenderWorkflowMode.CinemaDi);
            dialog.FindControl<ListBox>("DeliveryIntents")!.SelectedIndex = index;
            Render("export-" + name, dialog, "DeliveryHandoffCard", "OkBtn", "SummaryLbl");
        }

        var theme = App.Current!.RequestedThemeVariant;
        for (int category = 0; category <= PreferencesDialog.StorageCategory; category++)
        {
            Render($"preferences-{category}", new PreferencesDialog(initialCategory: category));
            App.Current.RequestedThemeVariant = theme;
            Loc.Apply(narrow ? "en" : "zh");
        }
    }

    internal static void Settle(Window window)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    internal static void Inside(Control control, Control parent)
    {
        var point = control.TranslatePoint(default, parent) ?? throw new Exception($"Detached {control.Name}");
        var end = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), parent)
            ?? throw new Exception($"Detached {control.Name}");
        if (!control.IsEffectivelyVisible || point.X < -1 || point.Y < -1 || control.Bounds.Width < 1 || control.Bounds.Height < 1
            || end.X > parent.Bounds.Width + 1 || end.Y > parent.Bounds.Height + 1)
            throw new Exception($"{control.Name} clipped in {parent.Name}: {point}, {control.Bounds} / {parent.Bounds}");
    }

    private static void Save(Window window, string output, string name, string[] controls)
    {
        Settle(window);
        foreach (var id in controls) Inside(window.FindControl<Control>(id)!, window);
        using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(output, $"v2-{name}.png"));
        Console.WriteLine($"{name}: {bitmap.PixelSize}, bounds passed");
    }
}
