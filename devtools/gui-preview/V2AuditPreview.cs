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

        foreach (var (language, theme, width, height) in new[]
                 { ("zh", "dark", 1440, 900), ("zh", "light", 1440, 900), ("zh", "dark", 1280, 800), ("en", "dark", 1280, 800) })
        {
            Loc.Apply(language);
            App.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            using var sample = new Bitmap(path);
            using var vm = new MainViewModel();
            // No persisted cover files in the isolated catalog. Assign sample covers below.
            vm.Library.RefreshAsync().GetAwaiter().GetResult();
            if (vm.Library.Rolls.Count != 4) throw new Exception("Expected four indexed rolls");
            foreach (var card in vm.Library.Rolls) card.Cover = sample;
            for (int i = 0; i < 24; i++) vm.Frames.Add(new RollFrame(path) { Thumbnail = sample });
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
                vm.PreviewImage = sample;
                vm.Histogram = histogram;
                vm.Waveform = waveform;
                Save(window, output, $"{name}-{language}-{theme}-{(int)window.Width}x{(int)window.Height}", controls);
            }
            Capture("library", "Library");
            var cards = window.GetVisualDescendants().OfType<Border>().Where(card => card.Name == "Card").ToArray();
            if (cards.Length != 4) throw new Exception("Roll wall did not realize four cards");
            foreach (var card in cards) Inside(card, window);
            vm.EnterDevelop();
            vm.EnterFilmCalibration();
            Capture("calibration", "ScopeBezel", "FilmCalibrationPanel", "ScopeSignalStageBadge");
            vm.EnterDevelop();
            Workflow(RenderWorkflowMode.Modern);
            Capture("standard", "PreviewViewport", "FilmRail", "InspectorWorkspace");
            var status = Get<Border>("StatusBar");
            var diagnostic = Get<Border>("ColorDiagnosticStatus");
            diagnostic.IsVisible = true;
            Get<TextBlock>("ColorDiagnosticText").Text = "ACEScg / SDR / sRGB";
            var task = Get<Button>("TaskCenterButton");
            var save = Get<Button>("SaveStatus");
            Settle(window);
            var before = (task.Bounds, diagnostic.Bounds, save.Bounds);
            string original = vm.StatusText;
            vm.StatusText = new string('W', 1024);
            Settle(window);
            foreach (var item in new Control[] { task, diagnostic, save }) Inside(item, status);
            if (before != (task.Bounds, diagnostic.Bounds, save.Bounds) || task.Bounds.Right > diagnostic.Bounds.Left
                || diagnostic.Bounds.Right > save.Bounds.Left) throw new Exception("Status slots moved or overlapped");
            Console.WriteLine("Status slots stable with a 1024-character message");
            vm.StatusText = original;
            diagnostic.IsVisible = false;
            Workflow(RenderWorkflowMode.CinemaDi);
            Capture("cinema-di", "DiTimelineContainer", "PreviewViewport");
            Workflow(RenderWorkflowMode.Darkroom);
            Capture("darkroom", "DarkroomToolRail", "PreviewToolbar", "PreviewViewport", "TimerWellBorder");
            if (Get<Border>("DarkroomToolRail").Bounds.Width != 58 || Get<Border>("PreviewToolbar").Bounds.Height != 36)
                throw new Exception("Unexpected darkroom rail or toolbar size");
            void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("DarkroomCarrierButton");
            Capture("darkroom-contact", "ContactSheetLayer", "ContactSheetCard");
            var grid = Get<ItemsControl>("ContactSheetGrid");
            int first = grid.ItemCount;
            CheckTiles();
            Click("ContactNextPage");
            Settle(window);
            CheckTiles();
            if (first != (width == 1280 ? 15 : 20) || first + grid.ItemCount != 24)
                throw new Exception($"Contact pagination: {first} + {grid.ItemCount}");
            Console.WriteLine($"Contact tiles inside sheet: {first} + {grid.ItemCount}");
            void CheckTiles()
            {
                var tiles = grid.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("contactTile")).ToArray();
                if (tiles.Length != grid.ItemCount) throw new Exception("Missing contact tiles");
                foreach (var tile in tiles) Inside(tile, Get<Border>("ContactSheetCard"));
            }
            Click("DarkroomCarrierButton");
            if (width == 1280 || theme == "light")
            {
                window.Width = 1280; window.Height = 800;
                Workflow(RenderWorkflowMode.Modern);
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
                Dialogs(output, language == "en" ? "en-narrow-" + theme : theme, language == "en");
            }

            window.DataContext = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Dialogs(string output, string suffix, bool narrow)
    {
        void Render(string name, Window dialog, params string[] controls)
        {
            if (narrow) dialog.Width = dialog is ExportDialog ? 660 : Math.Max(dialog.MinWidth, 540);
            dialog.Show();
            Save(dialog, output, name + "-" + suffix, controls);
            if (dialog is ImportDialog import)
            {
                if (import.AdvancedOpticsExpander.IsExpanded) throw new Exception("Optics should start collapsed");
                import.LightSourceChoice.SelectedIndex = 1;
                Settle(import);
                if (!import.AdvancedOpticsExpander.IsExpanded || import.OkBtn.IsEnabled || !import.ReadyHint.IsEffectivelyVisible)
                    throw new Exception("Hidden RGB optics validation");
                import.LightSourceChoice.SelectedIndex = 0;
                if (!import.OkBtn.IsEnabled) throw new Exception("White light import remained blocked");
            }
            if (dialog is ExportDialog export)
            {
                bool linear = name == "export-linear";
                if (export.LegacyIntent.IsVisible != linear || export.SceneIntent.IsVisible == linear || export.CineonIntent.IsVisible == linear)
                    throw new Exception($"Unsupported handoff visible in {name}");
            }
            dialog.Close();
        }
        Render("welcome", new Welcome20Dialog(), "Remember");
        Render("import", new ImportDialog(["Portra_01.tif", "Portra_02.tif"], false), "DropZone", "OkBtn");
        foreach (var (name, index) in new[] { ("finished", 0), ("extdng", 1), ("scenedng", 2), ("cineon", 3), ("linear", 4) })
        {
            var dialog = new ExportDialog(false, ColorPipeline.DefaultOutput, 0, pipelineVersion: ColorPipelineVersion.DiV3,
                isPositiveFilm: index == 4, renderWorkflow: RenderWorkflowMode.CinemaDi);
            dialog.FindControl<ListBox>("DeliveryIntents")!.SelectedIndex = index;
            Render("export-" + name, dialog, "DeliveryHandoffCard", "OkBtn", "SummaryLbl");
        }
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Inside(Control control, Control parent)
    {
        var point = control.TranslatePoint(default, parent) ?? throw new Exception($"Detached {control.Name}");
        if (!control.IsEffectivelyVisible || point.X < -1 || point.Y < -1 || control.Bounds.Width < 1 || control.Bounds.Height < 1
            || point.X + control.Bounds.Width > parent.Bounds.Width + 1 || point.Y + control.Bounds.Height > parent.Bounds.Height + 1)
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
