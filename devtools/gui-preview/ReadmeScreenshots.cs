using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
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
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using static V2AuditPreview;

internal static class ReadmeScreenshots
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly RollNotes CoastalNotes = new()
    {
        FilmStock = "KODAK Portra 400", FilmIso = "400", DevProcess = "C-41", CameraBody = "Nikon F3"
    };

    internal static void Run(string output)
    {
        string sampleDir = Directory.CreateDirectory(Path.Combine(Settings.DataDir, "readme-samples")).FullName;
        var rolls = SeedCatalog(sampleDir);
        var daylight = VirtualSampleGenerator.CreateRollSeries();
        var cinema = VirtualSampleGenerator.CreateCinemaRollSeries();
        var monochrome = VirtualSampleGenerator.CreateMonochromeRollSeries();
        var heroScan = VirtualSampleGenerator.ToSyntheticNegative(VirtualSampleGenerator.CreateHeroPlate());
        var negatives = daylight.Select(VirtualSampleGenerator.ToSyntheticNegative).ToArray();
        var framePaths = new string[daylight.Length];
        for (int i = 0; i < framePaths.Length; i++)
        {
            framePaths[i] = Path.Combine(sampleDir, $"Roll01_{i + 1:000}.dng");
            LinearDng.Write(negatives[i].Pixels, ColorSpaces.AcesCg, framePaths[i], "OpenRevelare Virtual Plate", markOutputReferred: false);
        }
        string luts = CreateLuts(sampleDir);
        var strip = VirtualSampleGenerator.CreateStripPlate();
        var secondStrip = VirtualSampleGenerator.CreateStripPlate(1500, 420, [2, 6, 3]);

        Settings.Current.Theme = "dark";
        Settings.Current.DiConsoleHeight = 347;
        Settings.Current.DiConsoleLeftWidth = 311;
        Settings.Current.DiConsoleRightWidth = 269;
        Settings.Current.DiTimelineManualExpanded = true;
        foreach (string language in new[] { "en", "zh" })
        {
            Settings.Current.Language = language;
            Loc.Apply(language);
            App.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            App.ApplyViewerBackground("auto");

            var lightSheet = new SheetComposer.Options();
            var darkSheet = new SheetComposer.Options { Style = SheetStyle.Dark };
            using var coastalCover = Cover(daylight, rolls[0], lightSheet);
            using var cinemaCover = Cover(cinema, rolls[1], darkSheet);
            using var monochromeCover = Cover(monochrome, rolls[2], lightSheet);
            CaptureWorkspace(output, language, daylight, framePaths, negatives, heroScan, [coastalCover, cinemaCover, monochromeCover]);
            // These dialogs display their input paths verbatim. Use relative paths inside the
            // fixture directory so the screenshots have stable labels on every machine.
            string previousDirectory = Directory.GetCurrentDirectory();
            try
            {
                Directory.SetCurrentDirectory(sampleDir);
                CaptureDialogs(output, language, daylight, framePaths.Take(2).Select(path => Path.GetRelativePath(sampleDir, path)),
                    strip, secondStrip, Path.GetRelativePath(sampleDir, luts));
            }
            finally { Directory.SetCurrentDirectory(previousDirectory); }
        }
    }

    private static Catalog.Roll[] SeedCatalog(string sampleDir)
    {
        var entries = new (string Title, string Stock, string Iso, string Process, int Frames, string Camera, string? Workflow)[]
        {
            ("Coastal Light · Roll 01", CoastalNotes.FilmStock, "400", "C-41", 36, "Nikon F3", "Modern"),
            ("Twilight Study · Roll 02", "KODAK VISION3 250D", "250", "ECN-2", 24, "Nikon F3", "CinemaDi"),
            ("Monochrome · Roll 03", "ILFORD HP5 Plus", "400", "B&W", 36, "Leica M6", "Darkroom"),
            ("Archive · Roll 04", "KODAK Ektar 100", "100", "C-41", 36, "Leica M6", null)
        };
        var rolls = new Catalog.Roll[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            string number = $"{i + 1:00}";
            string path = Path.Combine(sampleDir, i == 3 ? "missing.ncproj" : $"Roll{number}.ncproj");
            if (i < 3) File.WriteAllText(path, "{}");
            var date = new DateTime(2026, 9, 20).AddDays(-i);
            var roll = new Catalog.Roll
            {
                Id = "virtual-roll-" + number, Title = entry.Title, ProjectPath = path, RollNumber = number,
                FilmStock = entry.Stock, FilmIso = entry.Iso, DevProcess = entry.Process, Format = "135",
                FrameCount = entry.Frames, CameraBody = entry.Camera, RenderWorkflow = entry.Workflow,
                HasCalibration = i < 3, CalibrationLocked = i < 2, OverriddenFrameCount = i == 1 ? 2 : 0,
                ImportedAt = date, ModifiedAt = date, LastOpenedAt = date
            };
            Catalog.Upsert(roll);
            rolls[i] = roll;
        }
        return rolls;
    }

    private static RenderTargetBitmap Cover(ImageBuffer[] plates, Catalog.Roll roll, SheetComposer.Options options) =>
        SheetComposer.Compose(SheetComposer.BuildGrid(plates, 640, options), new RollNotes
        {
            FilmStock = roll.FilmStock, FilmIso = roll.FilmIso, DevProcess = roll.DevProcess,
            CameraBody = roll.CameraBody, RollNumber = roll.RollNumber
        }, options);

    private static void CaptureWorkspace(string output, string language, ImageBuffer[] plates, string[] framePaths,
        WorkingFrame[] negatives, WorkingFrame scan, Bitmap[] covers)
    {
        using var vm = new MainViewModel();
        WaitForUi(vm.Library.RefreshAsync());
        var cards = vm.Library.Rolls;
        if (cards.Count != 4 || cards.Count(card => card.Missing) != 1 || !cards.Single(card => card.Missing).Title.StartsWith("Archive"))
            throw new InvalidOperationException("Expected three available virtual projects and one missing archive project.");
        foreach (var card in cards.Where(card => !card.Missing))
            card.Cover = covers[int.Parse(card.Roll.RollNumber) - 1];

        for (int i = 0; i < plates.Length; i++)
        {
            var frame = new RollFrame(framePaths[i]);
            vm.Frames.Add(frame);
            frame.Thumbnail = BitmapConvert.ToBitmap(plates[i]);
            frame.NegativeThumbnail = vm.CreateNegativeThumbnail(negatives[i].Pixels, frame.Params, frame.Path);
        }
        Seed("_currentFrame", vm.Frames[0]);
        Seed("_paramsLoaded", true);
        Seed("_tBaseR", .9);
        Seed("_tBaseG", .55);
        Seed("_tBaseB", .35);
        Seed("_previewWorking", scan);
        vm.SaveState = ProjectSaveState.Saved;
        vm.HasImage = true;

        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        try
        {
            window.Show();
            Settle(window);
            var libraryCards = window.Library.GetVisualDescendants().OfType<Border>().Where(card => card.Name == "Card").ToArray();
            if (libraryCards.Length != 4) throw new InvalidOperationException("The Library did not realize four roll cards.");
            foreach (var card in libraryCards) Inside(card, window.Library);
            Inside(window.Library.FindControl<Border>("FilterSidebar")!, window.Library);
            Capture("library", "Library");

            vm.EnterDevelop();
            vm.EnterFilmCalibration();
            RenderHero();
            Capture("calibration", "ScopeBezel", "FilmCalibrationPanel", "ScopeSignalStageBadge", "Densitometer", "FilmRail");

            vm.EnterDevelop();
            SetWorkflow(RenderWorkflowMode.Modern);
            RenderHero();
            Capture("mode-standard", "PreviewViewport", "ScopeBezel", "FilmRail", "InspectorWorkspace", "DevelopInspector");

            window.DustToolBtn.IsChecked = true;
            Click(window.DustToolBtn);
            Capture("tool-dust-crop", "DustFloatingPalette", "DustPaletteContent", "DustPaletteFooter", "PreviewViewport");
            Inside(window.DustFloatingPalette, window.WorkspaceGrid);
            WorkspacePreview.VerifyTool(window, dust: true, cinema: false, lean: false);
            Click(window.DustApplyBtn);

            SetWorkflow(RenderWorkflowMode.CinemaDi);
            vm.CinemaBranch = CinemaDiRenderBranch.FilmPrint;
            vm.RefreshPrintLuts();
            vm.Frames[0].Thumbnail ??= BitmapConvert.ToBitmap(plates[0]);
            vm.SelectedDiNode = 2;
            vm.AnalysisPlotIndex = ScopeAnalysisCoordinator.ScopePlot;
            RenderHero();
            Settle(window);
            WaitForUi(vm.EnsureCinemaLutPreviewsForTestAsync());
            WaitForUi(vm.EnsureCinemaNodePreviewsForTestAsync());
            int nodeCount = vm.CinemaNodePreviews.Count(image => image is not null);
            int stockCount = vm.CinemaStocks.Where((stock, index) => PrintStockCatalog.Find(stock.Path) is not null &&
                vm.CinemaLutPreviews.ElementAtOrDefault(index) is not null).Count();
            if (nodeCount != 4 || stockCount != 8)
                throw new InvalidOperationException($"Expected four serial node previews and eight print stock previews, got {nodeCount} and {stockCount} " +
                    $"({vm.CinemaBranch}, {vm.CinemaStocks.Length} entries, gallery visible: {vm.IsCinemaStockGalleryVisible}).");
            Settle(window);
            var gallery = window.StockCards.GetVisualAncestors().OfType<ScrollViewer>().First();
            var pairedCards = window.StockCards.Children.OfType<Button>().Where(c =>
                c.Tag is CinemaStock stock && PrintStockCatalog.Find(stock.Path) is not null).ToArray();
            gallery.Offset = new Vector(0, pairedCards[0].TranslatePoint(default, window.StockCards)!.Value.Y - pairedCards[0].Margin.Top);
            Settle(window);
            foreach (var card in pairedCards)
            {
                Inside(card, gallery);
                Inside(card.GetVisualDescendants().OfType<Image>().Single(image => image.Source is not null), gallery);
            }
            Capture("mode-cinema-di", "DiTimelineContainer", "PreviewViewport", "SerialGraph", "LightWheel", "StockDeck", "ScopePlotHost");
            Inside(window.LightWheel, window.GradingConsole);

            SetWorkflow(RenderWorkflowMode.Darkroom);
            vm.EnlargerHeadMode = DarkroomHeadMode.SubtractiveYmc;
            vm.DarkroomPaperStock = "kodak-endura-premier";
            vm.DarkroomBorderPercent = 6;
            RenderHero();
            window.CarrierStack.SetFanPreview(true);
            Capture("mode-darkroom", "PreviewViewport", "DarkroomEnlargerRig", "TimerWellBorder", "CarrierStack", "ProofingDock");
            Inside(window.CarrierStack, window.DarkroomBench);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
            vm.PreviewImage = null;
            foreach (var card in cards) card.Cover = null;
        }

        void Seed(string field, object value) => typeof(MainViewModel).GetField(field, PrivateInstance)!.SetValue(vm, value);

        // The fixture already owns its decoded scan and thumbnails. A normal workflow switch
        // would enqueue source-file decoding, which requires a real imported roll.
        void SetWorkflow(RenderWorkflowMode mode)
        {
            Seed("_renderWorkflow", mode);
            foreach (var frame in vm.Frames) frame.Params.RenderWorkflow = mode;
            typeof(MainViewModel).GetMethod("NotifyDiControls", PrivateInstance)!.Invoke(vm, null);
        }

        void RenderHero()
        {
            var parameters = vm.DiagnosticPreviewParams(vm.RenderParamsForTest());
            var rendered = Pipeline.Render(scan, parameters, ColorPipelineVersion.DiV3, vm.PresentationColorManagement);
            vm.PreviewImage = BitmapConvert.ToBitmap(rendered.Pixels, parameters.ResolvedOutputSpace);
            vm.Histogram = HistogramData.FromBuffer(rendered.Pixels.Data);
            vm.Waveform = WaveformData.FromBuffer(rendered.Pixels, includeLuma: vm.ShowScope);
        }

        void Capture(string name, params string[] controls)
        {
            Settle(window);
            if (window.ClientSize != new Size(1440, 900) || window.RollProgressHost.IsEffectivelyVisible || window.NoticeStrip.IsEffectivelyVisible)
                throw new InvalidOperationException($"Unexpected workspace size or visible notices in {name} ({language}).");
            Save(window, output, name, language, controls);
        }
    }

    private static void CaptureDialogs(string output, string language, ImageBuffer[] plates, IEnumerable<string> importPaths,
        ImageBuffer strip, ImageBuffer secondStrip, string luts)
    {
        Render("dialog-device-calibration", new DeviceCalibrationDialog());
        Render("dialog-export", new ExportDialog(false, ColorPipeline.DefaultOutput, 0, pipelineVersion: ColorPipelineVersion.DiV3,
            isPositiveFilm: false, renderWorkflow: RenderWorkflowMode.CinemaDi), "DeliveryHandoffCard", "OkBtn");
        Render("dialog-import", new ImportDialog(importPaths, canAddToCurrent: true), "DropZone", "OkBtn");

        using var stripBitmap = BitmapConvert.ToBitmap(strip);
        using var secondStripBitmap = BitmapConvert.ToBitmap(secondStrip);
        var firstPlan = DetectStrip("Roll01_strip.tif", VirtualSampleGenerator.CreateStripScan(strip), stripBitmap);
        var secondPlan = DetectStrip("Roll02_strip.tif", VirtualSampleGenerator.CreateStripScan(secondStrip), secondStripBitmap);
        Render("dialog-split", new SplitDialog([firstPlan, secondPlan]), "Queue", "Stage", "AcceptBtn");

        Render("dialog-contact-sheet", new ContactSheetDialog(plates, CoastalNotes, hdrAvailable: true), "Disp", "LayoutTab", "InfoLbl");
        Render("dialog-lut-library", new LutLibraryDialog(luts, hdrEnabled: false, canSwitchToCinemaDi: true));
        Render("dialog-sync", new SyncDialog(new SyncOptions(), hasDiPreLutControls: true), "WorkflowName");
        Render("dialog-preferences", new PreferencesDialog(initialCategory: 0));

        void Render(string name, Window dialog, params string[] controls)
        {
            try
            {
                dialog.Show();
                Settle(dialog);
                Save(dialog, output, name, language, controls);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
    }

    private static StripPlan DetectStrip(string filename, ImageBuffer strip, Bitmap preview)
    {
        var plans = StripPlan.Detect(filename, strip);
        double[] expected = [.013, .338, .662, .987];
        if (plans.Count != 1 || plans[0].IsFallback || plans[0].Edges.Count != expected.Length ||
            plans[0].Edges.Zip(expected).Any(pair => Math.Abs(pair.First - pair.Second) > .025))
        {
            var edges = plans.Select(plan => string.Join(", ", plan.Edges.Select(edge => edge.ToString("F3"))));
            throw new InvalidOperationException($"Detection did not align with the three virtual frames in {filename}. Edges: " +
                string.Join(" | ", edges));
        }
        plans[0].Preview = preview;
        Console.WriteLine($"{filename}: three frames, edges {string.Join(", ", plans[0].Edges.Select(edge => edge.ToString("F3")))}");
        return plans[0];
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void WaitForUi(Task task)
    {
        var deadline = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("The preview did not settle within 30 seconds.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
    }

    private static void Save(Window window, string output, string name, string language, string[] controls)
    {
        foreach (string id in controls) Inside(window.FindControl<Control>(id)!, window);
        using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1));
        bitmap.Render(window);
        string png = Path.Combine(output, $"{name}-{language}.png");
        bitmap.Save(png);
        Console.WriteLine($"{Path.GetFileName(png)}  {bitmap.PixelSize}  {new FileInfo(png).Length:N0} bytes");
    }

    private static string CreateLuts(string sampleDir)
    {
        string directory = Directory.CreateDirectory(Path.Combine(sampleDir, "luts")).FullName;
        File.WriteAllLines(Path.Combine(directory, "Amber.cube"),
            ["TITLE \"Amber\"", "LUT_3D_SIZE 2", "0 0 0", "1 0 0", "0 0.94 0", "1 0.94 0", "0 0 0.84", "1 0 0.84", "0 0.94 0.84", "1 0.94 0.84"]);
        File.WriteAllLines(Path.Combine(directory, "Slate.cube"),
            ["TITLE \"Slate\"", "LUT_3D_SIZE 2", "0 0 0", "0.89 0 0", "0 0.96 0", "0.89 0.96 0", "0 0 1", "0.89 0 1", "0 0.96 1", "0.89 0.96 1"]);
        return directory;
    }
}
