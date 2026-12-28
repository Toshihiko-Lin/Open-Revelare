using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Gui;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R2WaveBLibraryImportSplitTests
{
    private static void KeyStroke(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        window.UpdateLayout();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PopulateWall(LibraryViewModel vm)
    {
        for (int i = 0; i < 100; i++)
            vm.Rolls.Add(new RollCard(new Catalog.Roll { Title = i.ToString(), ProjectPath = typeof(RollCard).Assembly.Location }));
        vm.IsEmpty = false;
    }

    private static void LayoutWall(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static (Border Card, Point Point) CardAtViewportCenter(Window window, LibraryView view, bool scrolled)
    {
        var scroll = view.RollWallScroll;
        LayoutWall(window);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        scroll.Offset = new Vector(0, scrolled ? 900 : 0);
        LayoutWall(window);
        Assert.Equal(scrolled ? 900 : 0, scroll.Offset.Y);

        var origin = scroll.TranslatePoint(default, window)!.Value;
        var viewport = new Rect(origin, scroll.Viewport);
        return view.Wall.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Name == "Card")
            .Select(b => (Card: b, Point: b.TranslatePoint(new Rect(b.Bounds.Size).Center, window)!.Value))
            .Where(target => viewport.Contains(target.Point))
            .OrderBy(target => Math.Abs(target.Point.Y - viewport.Center.Y))
            .First();
    }

    private static Border? HitCard(Window window, Point point) => (window.InputHitTest(point) as Visual)?
        .GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Name == "Card");

    private static (Vector Offset, Point? Position, Size Viewport, double Width, int Columns) WallGeometry(
        Window window, LibraryView view, LibraryViewModel vm, Border card) =>
        (view.RollWallScroll.Offset, card.TranslatePoint(default, window), view.RollWallScroll.Viewport, view.RollCardWidth, vm.Columns);

    private static void ClickCard(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        LayoutWall(window);
    }

    [AvaloniaTheory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void Wall_click_keeps_the_roll_in_place_and_focuses_it(bool list, bool scrolled, bool fromSearch)
    {
        using var main = new MainViewModel { IsLibraryMode = true };
        var vm = main.Library;
        vm.ListView = list;
        PopulateWall(vm);
        var window = new MainWindow { DataContext = main, Width = 1440, Height = 800 };
        var view = window.Library;
        int onboarding = Settings.Current.OnboardingVersion;
        try
        {
            Settings.Current.OnboardingVersion = MainViewModel.CurrentOnboardingVersion;
            window.Show();
            LayoutWall(window);
            Assert.True(view.IsEffectivelyVisible);
            if (fromSearch)
            {
                Assert.True(view.Wall.Focus());
                var search = view.GetVisualDescendants().OfType<TextBox>().Single();
                Assert.True(search.Focus());
                Assert.True(search.IsFocused);
            }
            Assert.False(view.Wall.IsFocused);

            var (card, point) = CardAtViewportCenter(window, view, scrolled);
            var roll = Assert.IsType<RollCard>(card.DataContext);
            var before = WallGeometry(window, view, vm, card);
            Assert.Same(card, HitCard(window, point));
            window.MouseMove(point);
            ClickCard(window, point);

            Assert.Multiple(
                () => Assert.Equal(before, WallGeometry(window, view, vm, card)),
                () => Assert.Same(card, HitCard(window, point)),
                () => Assert.Same(roll, vm.Selected),
                () => Assert.True(view.Wall.IsFocused));
            var selection = card.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("selection"));
            Assert.Same(card.FindResource(card.ActualThemeVariant, "FocusRingBrush"),
                selection.GetBaseValue(Border.BorderBrushProperty).Value);
            KeyStroke(window, Key.Down);
            Assert.Same(vm.Rolls[vm.Rolls.IndexOf(roll) + vm.Columns], vm.Selected);
        }
        finally
        {
            window.Close();
            Settings.Current.OnboardingVersion = onboarding;
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Wall_double_click_opens_the_roll_at_the_pointer(bool list, bool scrolled)
    {
        var vm = new LibraryViewModel { ListView = list };
        PopulateWall(vm);
        var view = new LibraryView { DataContext = vm };
        var opened = new List<RollCard>();
        view.OpenRequested += card => { opened.Add(card); return Task.CompletedTask; };
        var window = new Window { Content = view, Width = 1440, Height = 800 };
        window.Show();
        try
        {
            var (card, point) = CardAtViewportCenter(window, view, scrolled);
            var roll = Assert.IsType<RollCard>(card.DataContext);
            Assert.False(view.Wall.IsFocused);
            Assert.Same(card, HitCard(window, point));
            var before = WallGeometry(window, view, vm, card);
            window.MouseMove(point);
            ClickCard(window, point);
            var afterFirstClick = WallGeometry(window, view, vm, card);
            var firstHit = HitCard(window, point);
            ClickCard(window, point);

            Assert.Multiple(
                () => Assert.Equal(before, afterFirstClick),
                () => Assert.Same(card, firstHit),
                () => Assert.Equal(before, WallGeometry(window, view, vm, card)),
                () => Assert.Same(card, HitCard(window, point)),
                () => Assert.Same(roll, Assert.Single(opened)));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Wall_keeps_keyboard_actions_and_reveals_offscreen_selections()
    {
        var vm = new LibraryViewModel();
        PopulateWall(vm);
        var view = new LibraryView { DataContext = vm };
        RollCard? opened = null;
        view.OpenRequested += card => { opened = card; return Task.CompletedTask; };
        var window = new Window { Content = view, Width = 1440, Height = 520 };
        window.Show();
        try
        {
            var (card, point) = CardAtViewportCenter(window, view, scrolled: false);
            var scroll = view.RollWallScroll;
            var search = view.GetVisualDescendants().OfType<TextBox>().Single();
            window.MouseMove(point);
            ClickCard(window, point);
            KeyStroke(window, Key.Enter);
            Assert.Same(card.DataContext, opened);
            KeyStroke(window, Key.F10, RawInputModifiers.Shift);
            Assert.True(card.ContextMenu!.IsOpen);
            card.ContextMenu.Close();

            KeyStroke(window, Key.Home);
            Assert.Same(vm.Rolls[0], vm.Selected);
            Assert.Equal(0, scroll.Offset.Y);
            KeyStroke(window, Key.Down);
            Assert.Same(vm.Rolls[vm.Columns], vm.Selected);
            Assert.True(scroll.Offset.Y > 0);
            KeyStroke(window, Key.End);
            Assert.Same(vm.Rolls[^1], vm.Selected);
            double endOffset = scroll.Offset.Y;
            Assert.True(endOffset > scroll.Viewport.Height);

            Assert.True(search.Focus());
            scroll.Offset = default;
            LayoutWall(window);
            Assert.True(view.Wall.Focus(NavigationMethod.Unspecified));
            LayoutWall(window);
            Assert.Equal(0, scroll.Offset.Y);
            foreach (var method in new[] { NavigationMethod.Tab, NavigationMethod.Directional })
            {
                Assert.True(search.Focus());
                scroll.Offset = default;
                LayoutWall(window);
                Assert.True(view.Wall.Focus(method));
                LayoutWall(window);
                Assert.Same(vm.Rolls[^1], vm.Selected);
                Assert.Equal(endOffset, scroll.Offset.Y);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Wall_virtualizes_rows_and_opens_the_keyboard_selection()
    {
        var vm = new LibraryViewModel();
        PopulateWall(vm);
        var view = new LibraryView { DataContext = vm };
        RollCard? opened = null;
        view.OpenRequested += card => { opened = card; return Task.CompletedTask; };
        var window = new Window { Content = view, Width = 1440, Height = 800 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(5, vm.Columns);
            Assert.InRange(view.GetVisualDescendants().OfType<Border>().Count(b => b.Name == "Card"), 5, 50);
            Assert.True(view.Wall.Focus(NavigationMethod.Tab));
            KeyStroke(window, Key.Right);
            KeyStroke(window, Key.Down);
            Assert.Same(vm.Rolls[6], vm.Selected);
            KeyStroke(window, Key.Enter);
            Assert.Same(vm.Selected, opened);
            KeyStroke(window, Key.End);
            Assert.Same(vm.Rolls[^1], vm.Selected);
            KeyStroke(window, Key.F10, RawInputModifiers.Shift);
            var last = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Card" && b.DataContext == vm.Selected);
            Assert.True(last.ContextMenu!.IsOpen);
            Assert.Same(vm.Selected, Assert.IsType<MenuItem>(last.ContextMenu.Items[0]).DataContext);
            last.ContextMenu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Missing_card_and_archive_row_have_themed_wells_and_recovery_targets()
    {
        var vm = new LibraryViewModel { IsEmpty = false };
        vm.Rolls.Add(new RollCard(new Catalog.Roll { Title = "Missing" }));
        var window = new Window { Content = new LibraryView { DataContext = vm }, Width = 1100, Height = 600 };
        window.Show();
        try
        {
            foreach (bool list in new[] { false, true })
            {
                vm.ListView = list;
                window.RequestedThemeVariant = list ? ThemeVariant.Dark : ThemeVariant.Light;
                window.UpdateLayout();
                var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Card");
                var buttons = card.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
                var more = buttons.Single(b => b.Classes.Contains("cardMore"));
                Assert.Equal(new Size(30, 30), more.Bounds.Size);
                Assert.Equal(30, buttons.Single(b => b.Classes.Contains("recovery")).Bounds.Height);
                if (list) Assert.InRange(card.Bounds.Height, 54, 65);
                var mat = card.FindResource(card.ActualThemeVariant, "ContactMatBrush");
                Assert.NotNull(mat);
                Assert.Contains(card.GetVisualDescendants().OfType<Border>(), b => b.IsEffectivelyVisible && b.Background == mat);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Failed_project_delete_keeps_the_catalog_and_cover()
    {
        string project = Path.GetTempFileName();
        var roll = new Catalog.Roll { Title = "Locked", ProjectPath = OperatingSystem.IsWindows() ? project : TestDataIsolation.Root };
        string previous = Settings.Current.SheetCacheDirectory;
        Settings.Current.SheetCacheDirectory = TestDataIsolation.Root;
        Catalog.Upsert(roll);
        try
        {
            var vm = new LibraryViewModel();
            await vm.RefreshAsync();
            var card = vm.Rolls.Single(c => c.Roll.Id == roll.Id);
            Directory.CreateDirectory(SheetStore.Dir);
            File.WriteAllBytes(SheetStore.PathFor(roll.Id), [1, 2, 3]);
            using var locked = File.Open(project, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            // Unix allows unlinking open files. Deleting a directory as a file fails on both platforms.
            Assert.NotNull(vm.Remove(card, deleteProject: true));
            Assert.Contains(card, vm.Rolls);
            Assert.Contains(roll, Catalog.Rolls);
            Assert.True(SheetStore.Exists(roll.Id));
        }
        finally
        {
            Catalog.Remove(roll.Id);
            SheetStore.Delete(roll.Id);
            Settings.Current.SheetCacheDirectory = previous;
            File.Delete(project);
        }
    }

    [AvaloniaFact]
    public void Roll_info_updates_the_strip_and_labels_all_editors()
    {
        var dialog = new RollInfoDialog(new string('x', 200), new RollNotes { CameraBody = "F3", FilmStock = "HP5" });
        dialog.Show();
        try
        {
            var fields = dialog.GetVisualDescendants().OfType<Control>().Where(c => c is TextBox or AutoCompleteBox)
                .Where(c => AutomationProperties.GetLabeledBy(c) is not null).ToArray();
            Assert.Equal(8, fields.Length);
            Assert.All(fields, field => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(field))));
            fields.OfType<TextBox>().Single(b => b.Text == "F3").Text = "F4";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == "— · HP5 · — · F4");
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Stale_rgb_success_cannot_validate_a_failed_folder_or_leak_into_append()
    {
        var first = new TaskCompletionSource<(string, string, string)>();
        var second = new TaskCompletionSource<(string, string, string)>();
        var dialog = new ImportDialog(["one.tif", "two.tif"], true)
        {
            IdentifyRgbAsync = path => path == "A" ? first.Task : second.Task,
            Width = 540,
        };
        dialog.Show();
        try
        {
            Assert.InRange(dialog.FileList.Bounds.Height, 64, 90);
            Assert.Equal(36, dialog.OkBtn.Bounds.Height);
            dialog.LightSourceChoice.SelectedIndex = 1;
            dialog.CalEdit.Text = "A";
            dialog.CalEdit.Text = "B";
            Assert.False(dialog.OkBtn.IsEnabled);
            second.SetException(new IOException("missing B"));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Contains("missing B", dialog.CalDetect.Text);
            first.SetResult(("r", "g", "b"));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Contains("missing B", dialog.CalDetect.Text);
            Assert.False(dialog.OkBtn.IsEnabled);
            Assert.True(dialog.ReadyHint.IsVisible);
            dialog.Film3.IsChecked = true;
            dialog.CurrentRollChoice.IsChecked = true;
            Assert.True(dialog.OkBtn.IsEnabled);
            Click(dialog.OkBtn);
            var cfg = Assert.IsType<ImportConfig>(dialog.Result);
            Assert.True(dialog.AddToCurrent);
            Assert.Null(cfg.CalDir);
            Assert.False(cfg.PathA || cfg.IsPositiveFilm || cfg.Monochrome || cfg.AutoInvert || cfg.LensfunEnabled);
            Assert.Null(cfg.Lensfun);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Lens_wait_uses_the_original_destination_files_and_pipeline()
    {
        var read = new TaskCompletionSource<ImportLensPreviewResult?>();
        var dialog = new ImportDialog(["one.CR3", "two.CR3"], true, new ImportLensPreview(_ => read.Task));
        dialog.Show();
        try
        {
            dialog.Film3.IsChecked = true;
            dialog.SplitChk.IsChecked = true;
            Click(dialog.OkBtn);
            Assert.Null(dialog.Result);
            dialog.Files.RemoveAt(1);
            dialog.Film0.IsChecked = true;
            dialog.KeepWhole.IsChecked = true;
            dialog.LightSourceChoice.SelectedIndex = 1;
            dialog.CurrentRollChoice.IsChecked = true;
            read.SetResult(null);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var cfg = Assert.IsType<ImportConfig>(dialog.Result);
            Assert.False(dialog.AddToCurrent);
            Assert.Equal(new[] { "one.CR3", "two.CR3" }, cfg.Paths);
            Assert.True(cfg.IsPositiveFilm && cfg.Monochrome && cfg.SplitStrips);
            Assert.False(cfg.PathA || cfg.AutoInvert);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void Grab_and_delete_have_constant_screen_width_and_respect_neighbors(double zoom)
    {
        Assert.Equal(11, SplitDialog.HitTolerance(zoom, 100) * zoom);
        Assert.Equal(13, SplitDialog.HitTolerance(zoom, 100, delete: true) * zoom);
        Assert.True(SplitDialog.HitTolerance(zoom, 2, delete: true) < 1);
    }

    private static StripPlan Plan(Bitmap preview, string name = "one.tif")
    {
        var plan = StripPlan.FromRects(name, false, [new(.1, .2, .4, .6), new(.5, .2, .4, .6)], 0, 1);
        plan.Preview = preview;
        return plan;
    }

    private static Point At(SplitDialog dialog, double x, double y) => dialog.ImageClip.TranslatePoint(
        new Point(dialog.ImageClip.Bounds.Width * x, dialog.ImageClip.Bounds.Height * y), dialog)!.Value;

    [AvaloniaFact]
    public void Double_click_is_bounded_to_the_active_strip_and_accepts_only_primary_input()
    {
        using var image = new RenderTargetBitmap(new PixelSize(800, 400));
        var plan = Plan(image);
        var dialog = new SplitDialog([plan]);
        dialog.Show();
        try
        {
            void Twice(Point pt, MouseButton button = MouseButton.Left)
            {
                dialog.MouseMove(pt);
                for (int i = 0; i < 2; i++)
                {
                    dialog.MouseDown(pt, button);
                    dialog.MouseUp(pt, button);
                }
            }
            Twice(At(dialog, .3, .05));
            Twice(At(dialog, .65, .5), MouseButton.Right);
            Assert.Equal(2, plan.FrameCount);
            Twice(At(dialog, .3, .5));
            Assert.Equal(3, plan.FrameCount);
            KeyStroke(dialog, Key.Z, RawInputModifiers.Control);
            Assert.Equal(2, plan.FrameCount);
            Twice(At(dialog, .5, .5));
            Assert.Equal(1, plan.FrameCount);
            Click(dialog.UndoBtn);
            Assert.Equal(2, plan.FrameCount);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Drag_loupe_and_escape_restore_geometry_and_skip_allows_pan()
    {
        using var image = new RenderTargetBitmap(new PixelSize(800, 400));
        var plan = Plan(image);
        var dialog = new SplitDialog([plan]);
        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            var loupe = dialog.Stage.Children.OfType<SplitLoupe>().Single();
            Point start = At(dialog, .5, .5), end = At(dialog, .6, .5);
            dialog.MouseMove(start);
            dialog.MouseDown(start, MouseButton.Left);
            dialog.MouseMove(start + new Vector(2, 0), RawInputModifiers.LeftMouseButton);
            Assert.False(loupe.IsVisible);
            dialog.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            Assert.True(loupe.IsVisible, $"loupe hidden, {start} -> {end} edges {plan.Edges[1]}, focus {dialog.Stage.IsFocused}");
            Assert.False(loupe.IsHitTestVisible);
            Assert.InRange(plan.Edges[1], .59, .61);
            KeyStroke(dialog, Key.Escape);
            dialog.MouseUp(end, MouseButton.Left);
            Assert.True(dialog.IsVisible, "Escape closed the dialog");
            Assert.False(loupe.IsVisible);
            Assert.Equal(.5, plan.Edges[1]);
            KeyStroke(dialog, Key.Right, RawInputModifiers.Alt);
            Assert.True(plan.Edges[1] > .5, $"Nudge failed, focus {dialog.Stage.IsFocused}");
            KeyStroke(dialog, Key.Delete);
            Assert.Equal(1, plan.FrameCount);
            KeyStroke(dialog, Key.Z, RawInputModifiers.Control);
            Assert.Equal(2, plan.FrameCount);
            dialog.SkipChk.IsChecked = true;
            Click(dialog.SkipChk);
            dialog.Stage.Focus();
            KeyStroke(dialog, Key.Add);
            var before = At(dialog, .5, .5);
            var after = before + new Vector(45, 0);
            dialog.MouseMove(before);
            dialog.MouseDown(before, MouseButton.Left);
            dialog.MouseMove(after, RawInputModifiers.LeftMouseButton);
            dialog.MouseUp(after, MouseButton.Left);
            Assert.InRange(At(dialog, .5, .5).X - before.X, 44, 46);
            Assert.True(plan.Skipped, "Skip lost");
            Assert.False(loupe.IsVisible);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Narrow_queue_expands_and_ctrl_z_restores_skip_all_then_layout()
    {
        using var image = new RenderTargetBitmap(new PixelSize(800, 400));
        var first = Plan(image);
        var second = Plan(image, "two.tif");
        second.SetFrameCount(3);
        second.RotateFrameQuarterTurns(2, 1);
        var dialog = new SplitDialog([first, second]) { Width = 920 };
        dialog.Show();
        try
        {
            Assert.True(dialog.Queue.IsVisible);
            Assert.Equal(48, dialog.Queue.Bounds.Width);
            Assert.True(dialog.Stage.Bounds.Width >= 580);
            Click(dialog.QueueToggle);
            dialog.UpdateLayout();
            Assert.Equal(164, dialog.Queue.Bounds.Width);
            Click(dialog.ApplyBtn);
            Assert.Equal(2, dialog.Plans[1].FrameCount);
            dialog.SkipAllItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.All(dialog.Plans, p => Assert.True(p.Skipped));
            dialog.Stage.Focus();
            KeyStroke(dialog, Key.Z, RawInputModifiers.Control);
            Assert.All(dialog.Plans, p => Assert.False(p.Skipped));
            Assert.Equal(2, dialog.Plans[1].FrameCount);
            KeyStroke(dialog, Key.Z, RawInputModifiers.Control);
            Assert.Same(second, dialog.Plans[1]);
            Assert.Equal(3, second.FrameCount);
            Assert.Equal(1, second.FrameQuarterTurns[2]);
            Assert.False(dialog.UndoBtn.IsEnabled);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Filters_publish_one_reset_and_keep_one_clear_action_on_no_results()
    {
        var roll = new Catalog.Roll { FilmStock = "HP5", Format = "135", CameraBody = "F3", DevLab = "Test lab" };
        Catalog.Upsert(roll);
        var vm = new LibraryViewModel();
        var window = new Window { Content = new LibraryView { DataContext = vm }, Width = 1100, Height = 600 };
        try
        {
            int changes = 0;
            vm.Rolls.CollectionChanged += (_, _) => changes++;
            await vm.RefreshAsync();
            Assert.Equal(1, changes);
            window.Show();
            foreach (var facet in vm.Facets.Take(4)) facet.Options[0].IsChecked = true;
            vm.SearchText = Guid.NewGuid().ToString();
            window.UpdateLayout();
            Assert.True(vm.NoMatches);
            Assert.Equal(3, vm.VisibleFilters.Count());
            Assert.Equal("+1", vm.FilterOverflow);
            var clear = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                (Equals(b.Content, Loc.T("清除")) || Equals(b.Content, Loc.T("清除筛选"))));
            changes = 0;
            Click(Assert.Single(clear));
            Assert.Equal(1, changes);
            Assert.False(vm.HasActiveFilter);
        }
        finally
        {
            window.Close();
            Catalog.Remove(roll.Id);
        }
    }

    [AvaloniaFact]
    public void Rotated_divider_capture_loss_rolls_back_and_pan_keeps_frame_selection()
    {
        using var image = new RenderTargetBitmap(new PixelSize(800, 400));
        var plan = Plan(image);
        var dialog = new SplitDialog([plan]);
        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            IPointer? pointer = null;
            dialog.Stage.AddHandler(InputElement.PointerPressedEvent, (_, args) => pointer = args.Pointer,
                RoutingStrategies.Tunnel, handledEventsToo: true);
            dialog.Stage.Focus();
            KeyStroke(dialog, Key.Right);
            string? selected = dialog.SelectionLbl.Text;
            for (int turn = 0; turn < 4; turn++)
            {
                if (turn != 0) Click(dialog.PreviewLeft);
                dialog.UpdateLayout();
                Point center = At(dialog, .5, .5);
                Vector axis = At(dialog, .6, .5) - center;
                axis /= axis.Length;
                var start = center + axis * 9;
                var end = center + axis * 28;
                dialog.MouseMove(start);
                dialog.MouseDown(start, MouseButton.Left);
                Assert.Same(dialog.Stage, pointer!.Captured);
                dialog.MouseMove(end, RawInputModifiers.LeftMouseButton);
                Dispatcher.UIThread.RunJobs();
                Assert.True(plan.Edges[1] > .5);
                pointer.Capture(null);
                dialog.MouseUp(end, MouseButton.Left);
                Assert.Equal(.5, plan.Edges[1]);
            }
            KeyStroke(dialog, Key.D0);
            KeyStroke(dialog, Key.Add);
            Point from = At(dialog, .3, .5);
            Point to = from + new Vector(30, 0);
            dialog.MouseMove(from);
            dialog.MouseDown(from, MouseButton.Left);
            dialog.MouseMove(to, RawInputModifiers.LeftMouseButton);
            dialog.MouseUp(to, MouseButton.Left);
            Assert.Equal(selected, dialog.SelectionLbl.Text);
            Assert.InRange(At(dialog, .3, .5).X - from.X, 29, 31);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Empty_detection_keeps_edits_and_successful_detection_can_be_undone()
    {
        using var image = new RenderTargetBitmap(new PixelSize(800, 400));
        var original = Plan(image);
        original.MoveDivider(1, .37);
        var dialog = new SplitDialog([original]);
        dialog.Show();
        try
        {
            dialog.ApplyDetection(original, []);
            Assert.Same(original, Assert.Single(dialog.Plans));
            Assert.False(dialog.UndoBtn.IsEnabled);
            var detected = Plan(image);
            dialog.ApplyDetection(original, [detected]);
            Assert.Same(detected, Assert.Single(dialog.Plans));
            Click(dialog.UndoBtn);
            Assert.Same(original, Assert.Single(dialog.Plans));
            Assert.Equal(.37, original.Edges[1]);
            Assert.Same(original, dialog.FileList.SelectedItem);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void File_batch_publishes_once_and_keeps_the_tray_and_remove_buttons_stable()
    {
        var dialog = new ImportDialog();
        dialog.Show();
        try
        {
            double height = dialog.DropZone.Bounds.Height;
            int changes = 0;
            dialog.Files.CollectionChanged += (_, _) => changes++;
            dialog.Files.AddRange(Enumerable.Range(1, 100).Select(i => $"scan-{i}.tif").ToArray());
            dialog.UpdateLayout();
            Assert.Equal(1, changes);
            Assert.Equal(height, dialog.DropZone.Bounds.Height);
            Assert.InRange(height, 136, 144);
            var remove = dialog.FileList.GetVisualDescendants().OfType<Button>()
                .First(b => b.Classes.Contains("iconCompact"));
            Assert.Equal(new Size(30, 30), remove.Bounds.Size);
            Assert.Contains("scan-1.tif", AutomationProperties.GetName(remove));
            Click(remove);
            Assert.Equal(99, dialog.Files.Count);
        }
        finally { dialog.Close(); }
    }
}
