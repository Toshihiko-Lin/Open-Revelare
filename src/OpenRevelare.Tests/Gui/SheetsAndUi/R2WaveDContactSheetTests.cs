using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R2WaveDContactSheetTests
{
    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Inside(Control control, Window window)
    {
        Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0);
        var origin = control.TranslatePoint(default, window)!.Value;
        Assert.InRange(origin.X, 0, window.Bounds.Width - control.Bounds.Width);
        Assert.InRange(origin.Y, 0, window.Bounds.Height - control.Bounds.Height);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Narrow_drawer_and_paper_controls_keep_the_proof_accessible(bool light)
    {
        var original = Settings.Current.SheetStyle;
        var sheet = new ContactSheetDialog([new ImageBuffer(60, 40)], new RollNotes(), true)
        {
            Width = 680, Height = 540, RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark,
        };
        try
        {
            sheet.Show();
            Layout(sheet);
            Assert.True(sheet.Mat.Bounds.Width >= 600);
            Assert.False(sheet.SettingsPanel.IsVisible);
            Inside(sheet.DrawerToggle, sheet);
            Inside(sheet.LayoutTab, sheet);
            Inside(sheet.InfoLbl, sheet);
            sheet.DrawerToggle.IsChecked = true;
            Layout(sheet);
            Inside(sheet.SettingsPanel, sheet);
            void CheckBrush(string key, IBrush? actual)
            {
                Assert.True(Avalonia.Application.Current!.TryGetResource(key, sheet.ActualThemeVariant, out var expected));
                Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(expected).Color,
                             Assert.IsAssignableFrom<ISolidColorBrush>(actual).Color);
            }
            sheet.StyleLight.IsChecked = true;
            CheckBrush("ProofSheetMatLightPaperBrush", sheet.Mat.Background);
            sheet.StyleDark.IsChecked = true;
            Assert.Equal(SheetStyle.Dark, sheet.Style);
            CheckBrush("ProofSheetMatDarkPaperBrush", sheet.Mat.Background);
            CheckBrush("ProofSheetPaperEdgeBrush", sheet.PaperEdge.BorderBrush);
            Assert.Equal(new Thickness(1), sheet.PaperEdge.BorderThickness);
            sheet.DrawerToggle.IsChecked = false;
            sheet.ArchiveTab.IsChecked = true;
            Layout(sheet);
            Inside(sheet.SettingsPanel, sheet);
            Inside(sheet.ArchiveTab, sheet);
            var inputs = sheet.SettingsPanel.GetVisualDescendants().OfType<TextBox>().ToArray();
            Assert.Equal(9, inputs.Length);
            Assert.All(inputs, box => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(box))));
            Assert.Equal(96, Assert.Single(inputs, box => box.AcceptsReturn).Height);
            sheet.DrawerToggle.IsChecked = false;
            var source = sheet.Disp.Source;
            sheet.DetailView.IsChecked = true;
            Layout(sheet);
            Inside(sheet.DetailView, sheet);
            Assert.Equal(Stretch.None, sheet.Disp.Stretch);
            var center = sheet.Mat.TranslatePoint(new Point(290, 180), sheet)!.Value;
            var before = sheet.TranslatePoint(center, sheet.Disp)!.Value;
            sheet.MouseWheel(center, new Vector(0, 1));
            Layout(sheet);
            Assert.True(sheet.DoubleView.IsChecked);
            var after = sheet.TranslatePoint(center, sheet.Disp)!.Value;
            Assert.InRange(Math.Abs(2 * before.X - after.X), 0, 2);
            Assert.InRange(Math.Abs(2 * before.Y - after.Y), 0, 2);
            var offset = sheet.Mat.Offset;
            sheet.MouseDown(center, MouseButton.Left);
            sheet.MouseMove(center - new Point(30, 20), RawInputModifiers.LeftMouseButton);
            sheet.MouseUp(center - new Point(30, 20), MouseButton.Left);
            Assert.Equal(offset + new Vector(30, 20), sheet.Mat.Offset);
            sheet.FitView.IsChecked = true;
            Assert.Same(source, sheet.Disp.Source);
            sheet.Width = 900;
            Layout(sheet);
            Assert.False(sheet.DrawerToggle.IsVisible);
            Inside(sheet.SettingsPanel, sheet);
            Assert.Equal(308, sheet.SettingsPanel.Bounds.Width);
        }
        finally
        {
            sheet.Close();
            Settings.Current.SheetStyle = original;
            Settings.Save();
        }
    }

    [AvaloniaFact]
    public async Task Typing_redraws_only_the_footer_on_the_same_page()
    {
        var notes = new RollNotes { FilmStock = "Gold", CameraBody = "FM" };
        var sheet = new ContactSheetDialog([new ImageBuffer(60, 40)], notes);
        try
        {
            sheet.Show();
            var page = Assert.IsType<RenderTargetBitmap>(sheet.Disp.Source);
            var before = SheetComposer.ToBuffer(page);
            notes.FilmIso = "200";
            notes.RollNote = "Evening";
            await Task.Delay(150);
            Assert.Same(page, sheet.Disp.Source);
            var after = SheetComposer.ToBuffer(page);
            int footer = 3 * before.Width * (before.Height - SheetInfoBar.HeightFor(before.Width));
            Assert.True(before.Data.AsSpan(0, footer).SequenceEqual(after.Data.AsSpan(0, footer)));
            Assert.False(before.Data.AsSpan(footer).SequenceEqual(after.Data.AsSpan(footer)));
        }
        finally { sheet.Close(); }
    }

    [Fact]
    public void Auto_fills_twelve_exposures_and_caps_extreme_print_gaps()
    {
        var frames = Enumerable.Repeat(new ImageBuffer(60, 40), 12).ToArray();
        var layout = SheetComposer.Plan(frames, 2048, new());
        Assert.Equal((4, 3), (layout.Cols, layout.Rows));
        Array.Fill(frames, new ImageBuffer(10, 120), 0, 4);
        layout = SheetComposer.Plan(frames, 2048, new());
        Assert.True(layout.Cols > 1);
        for (int i = 1; i < frames.Length; i++)
        {
            if (i % layout.Cols == 0) continue;
            var prev = layout.Frame(i - 1);
            Assert.InRange(layout.Frame(i).X - prev.X - prev.Width, layout.GapX, layout.GapX * 4);
        }
    }

    [Theory]
    [InlineData(780, 479, 24, 15, 2)]
    [InlineData(998, 555, 24, 18, 2)]
    [InlineData(998, 555, 36, 18, 2)]
    [InlineData(1040, 631, 24, 28, 1)]
    [InlineData(1040, 631, 36, 28, 2)]
    public void Lightbox_fills_the_floating_card(int width, int height, int count, int capacity, int pages)
    {
        var grid = ContactSheetLayout.Compute(width, height, count);
        Assert.Equal((capacity, pages), (grid.PageSize, grid.PageCount));
        Assert.True(grid.Columns * (grid.CellWidth + ContactSheetLayout.CellGap) >= grid.SheetWidth * .92);
    }

    private static void AssertContour(Window window, Border frame, Color expected)
    {
        using var shot = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1));
        shot.Render(window);
        var pixels = SheetComposer.ToBuffer(shot);
        var origin = frame.TranslatePoint(default, window)!.Value;
        int x = (int)origin.X, y = (int)origin.Y;
        int w = (int)frame.Bounds.Width, h = (int)frame.Bounds.Height;
        foreach (var (px, py) in new[] { (x - 1, y + h / 2), (x + w, y + h / 2),
                                         (x + w / 2, y - 1), (x + w / 2, y + h) })
        {
            int offset = (py * pixels.Width + px) * 3;
            byte Channel(int i) => (byte)Math.Round(pixels.Data[offset + i] * 255);
            Assert.Equal(expected, Color.FromRgb(Channel(0), Channel(1), Channel(2)));
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(72)]
    public async Task Lightbox_tracks_focus_hover_selection_and_wheel_pages(int count)
    {
        const string motion = "OPENREVELARE_REDUCED_MOTION";
        string? previous = Environment.GetEnvironmentVariable(motion);
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        await PhaseBRoll.Settle(vm);
        if (count == 1) vm.Frames.RemoveAt(1);
        while (vm.Frames.Count < count) vm.Frames.Add(new RollFrame(vm.Frames[0].Path));
        var window = new MainWindow { Width = 1000, Height = 700, DataContext = vm };
        Button[] Tiles() => window.ContactSheetGrid.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("contactTile")).ToArray();
        try
        {
            Environment.SetEnvironmentVariable(motion, "1");
            window.Show();
            Layout(window);
            window.DarkroomCarrierButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(window);
            var tiles = Tiles();
            Assert.Equal(Math.Min(15, count), tiles.Length);
            Assert.All(tiles, tile => Assert.Empty(tile.GetVisualDescendants().OfType<TextBlock>()));
            Assert.Equal(count > 15, window.ContactPrevPage.IsVisible);
            Assert.Equal(count > 15, window.ContactNextPage.IsVisible);
            var loaded = tiles[0].GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("contactContour"));
            Assert.Equal(new Thickness(2), loaded.BorderThickness);
            Assert.Equal(Color.Parse("#754300"), Assert.IsAssignableFrom<ISolidColorBrush>(loaded.BorderBrush).Color);
            var frame = Assert.IsType<Border>(tiles[0].Content);
            AssertContour(window, frame, Color.Parse("#754300"));
            Assert.Contains(Loc.T("已装片"), window.ContactFrameStatus.Text);
            if (count == 1)
            {
                var image = tiles[0].GetVisualDescendants().OfType<Image>().Single(i => i.IsEffectivelyVisible);
                var center = image.TranslatePoint(new Point(image.Bounds.Width / 2, image.Bounds.Height / 2), window.ContactLightSurface)!.Value;
                Assert.InRange(Math.Abs(center.X - window.ContactLightSurface.Bounds.Width / 2), 0, 1);
                Assert.InRange(Math.Abs(center.Y - window.ContactLightSurface.Bounds.Height / 2), 0, 1);
                Assert.True(image.Bounds.Width > 400);
                foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                {
                    window.RequestedThemeVariant = theme;
                    foreach (var mode in new[] { window.ContactSheetNegativeModeBtn, window.ContactSheetPositiveModeBtn })
                    {
                        mode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Layout(window);
                        var scrim = Assert.IsAssignableFrom<ISolidColorBrush>(window.ContactSheetBackdrop.Background);
                        Assert.Equal(Color.Parse(theme == ThemeVariant.Dark ? "#94000000" : "#66000000"), scrim.Color);
                        bool darkProof = theme == ThemeVariant.Dark && mode == window.ContactSheetPositiveModeBtn;
                        AssertContour(window, frame, Color.Parse(darkProof ? "#FFF0D4" : "#754300"));
                    }
                }
                return;
            }

            window.MouseMove(new Point(1, 1));
            var check = tiles[4].GetVisualDescendants().OfType<CheckBox>().Single();
            Assert.True(check.Bounds.Width >= 28 && check.Bounds.Height >= 28);
            Assert.Equal(0, check.Opacity);
            tiles[4].Focus(NavigationMethod.Tab);
            Assert.Equal(1, check.Opacity);
            Assert.StartsWith("#05 / 72", window.ContactFrameStatus.Text);
            vm.FilmstripSelection.ToggleCheck(vm.Frames[4]);
            Assert.Contains(Loc.T("已选"), window.ContactFrameStatus.Text);
            var point = tiles[11].TranslatePoint(new Point(50, 40), window)!.Value;
            window.MouseMove(point);
            Assert.StartsWith("#12 / 72", window.ContactFrameStatus.Text);
            window.MouseMove(new Point(1, 1));
            Assert.StartsWith("#05 / 72", window.ContactFrameStatus.Text);
            window.ContactSheetNegativeModeBtn.Focus(NavigationMethod.Tab);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Assert.False(window.ContactSheetGrid.IsKeyboardFocusWithin);
            Assert.StartsWith("#05 / 72", window.ContactFrameStatus.Text);
            using var pointer = new Pointer(0, PointerType.Mouse, true);
            void Wheel(ulong timestamp, double delta) => window.ContactLightSurface.RaiseEvent(
                new PointerWheelEventArgs(window.ContactLightSurface, pointer, window, point, timestamp,
                    new PointerPointProperties(), KeyModifiers.None, new Vector(0, delta)));
            Wheel(1000, -.5);
            Assert.Equal("1 / 5", window.ContactSheetPageText.Text);
            Wheel(1010, -.5);
            Assert.Equal("2 / 5", window.ContactSheetPageText.Text);
            Wheel(1129, -1);
            Layout(window);
            Assert.Equal("2 / 5", window.ContactSheetPageText.Text);
            Assert.Equal("· #16–#30", window.ContactSheetRange.Text);
            Assert.Same(vm.Frames[19], Assert.Single(Tiles(), tile => tile.IsFocused).DataContext);
            Wheel(1130, -1);
            Assert.Equal("3 / 5", window.ContactSheetPageText.Text);
            Wheel(1250, 1);
            Layout(window);
            window.Width = 1440;
            window.Height = 900;
            Layout(window);
            Assert.Equal("1 / 3", window.ContactSheetPageText.Text);
            Assert.Same(vm.Frames[19], Assert.Single(Tiles(), tile => tile.IsFocused).DataContext);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            Environment.SetEnvironmentVariable(motion, previous);
        }
    }
}
