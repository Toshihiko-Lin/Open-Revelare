using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R3Wave4DialogsTests
{
    [AvaloniaFact]
    public void Welcome_has_one_primary_default_and_a_wordmark_in_both_themes()
    {
        var dialog = new Welcome20Dialog { Width = 540, Height = 430, SizeToContent = SizeToContent.Manual };
        dialog.Show();
        try
        {
            Assert.DoesNotContain(dialog.GetLogicalDescendants().OfType<TextBlock>(),
                block => block.Text == "OPENREVELARE   /   2.0");
            var buttons = dialog.GetLogicalDescendants().OfType<Button>().ToArray();
            var next = Assert.Single(buttons, button => button.IsDefault);
            Assert.Contains("primary", next.Classes);
            Assert.True(next.IsVisible);
            dialog.GoToPage(3);
            var start = Assert.Single(buttons, button => button.IsVisible && button.Classes.Contains("primary"));
            Assert.Equal(Loc.T("开始使用"), start.Content);
            Assert.Same(start, Assert.Single(buttons, button => button.IsDefault));
            Assert.True(dialog.RememberChoice);

            var wordmark = Assert.Single(dialog.GetLogicalDescendants().OfType<Image>());
            dialog.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            var light = Assert.IsAssignableFrom<IImage>(wordmark.Source);
            dialog.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            var dark = Assert.IsAssignableFrom<IImage>(wordmark.Source);
            Assert.NotSame(light, dark);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Roll_info_omits_empty_values_and_keeps_all_eight_editor_labels()
    {
        var dialog = new RollInfoDialog("Roll 1", new RollNotes());
        dialog.Show();
        try
        {
            var preview = Assert.Single(dialog.GetLogicalDescendants().OfType<TextBlock>(),
                block => block.Classes.Contains("outputSpecBar"));
            Assert.Equal(Loc.T("未填写卷信息"), preview.Text);
            var editors = dialog.GetLogicalDescendants().OfType<Control>()
                .Where(control => AutomationProperties.GetLabeledBy(control) is not null).ToArray();
            Assert.Equal(8, editors.Length);
            Assert.All(editors, editor => Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(editor))));
            foreach (var (key, value) in new[] { ("胶卷", " HP5 "), ("相机", " F4 ") })
                Assert.Single(editors.OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == Loc.T(key)).Text = value;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("HP5 · F4", preview.Text);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Sync_has_no_cross_panel_instructions_and_shows_only_its_workflow_options()
    {
        foreach (var (di, darkroom, panel) in new[]
        {
            (false, false, "ModernOptions"), (true, false, "DiOptions"), (false, true, "DarkroomOptions"),
        })
        {
            var dialog = new SyncDialog(new SyncOptions(), di, darkroom);
            var labels = dialog.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text);
            Assert.DoesNotContain(Loc.T("勾选自动生效"), labels);
            Assert.DoesNotContain(Loc.T("在调整面板底部的同步菜单中同步方向、裁切和齿孔遮罩。"), labels);
            Assert.Equal(panel, Assert.Single(new[] { "ModernOptions", "DiOptions", "DarkroomOptions" },
                name => dialog.FindControl<StackPanel>(name)!.IsVisible));
        }
    }

    [AvaloniaFact]
    public void Batch_report_starts_with_failures_and_collapses_details_when_deselected()
    {
        var completed = new BatchExportItem("complete.raw", "complete.tif", _ => Task.FromResult(""))
            { State = BatchExportState.Completed };
        var pending = new BatchExportItem("pending.raw", "pending.tif", _ => Task.FromResult(""));
        var failed = new BatchExportItem("failed.raw", "failed.tif", _ => Task.FromResult(""))
            { State = BatchExportState.Failed, Error = "Decoding failed" };
        var dialog = new BatchExportReportDialog(new BatchExportJob("output", [completed, pending, failed]), _ => true)
            { Width = 480, Height = 520 };
        dialog.Show();
        try
        {
            var rows = Named<ListBox>(dialog, "ResultRows");
            var details = Named<TextBox>(dialog, "ResultDetails");
            Assert.Equal(new[] { failed, pending, completed }, rows.Items.Cast<BatchExportReport.Row>().Select(row => row.Item));
            Assert.True(details.IsVisible);
            Assert.Contains(failed.Error, details.Text);
            Assert.True(Named<Button>(dialog, "CopyFailures").IsVisible);
            Assert.Single(dialog.GetLogicalDescendants().OfType<TextBox>(), box => box.IsVisible);

            rows.SelectedIndex = -1;
            Assert.False(details.IsVisible);
            rows.SelectedIndex = 2;
            Assert.True(details.IsVisible);
            Assert.Contains(completed.SourcePath, details.Text);

            var filter = Named<ComboBox>(dialog, "ResultFilter");
            filter.SelectedIndex = (int)BatchResultFilter.NeedsAttention;
            Assert.Equal(new[] { failed, pending }, rows.Items.Cast<BatchExportReport.Row>().Select(row => row.Item));
            filter.SelectedIndex = (int)BatchResultFilter.Completed;
            Assert.Null(rows.SelectedItem);
            Assert.False(details.IsVisible);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Frame_report_toggles_wrapping_without_changing_the_report()
    {
        const string report = "\nFrame 001\nD_min: 0.198";
        var dialog = new FrameReportDialog(report);
        var text = Named<TextBox>(dialog, "ReportText");
        var wrap = Named<ToggleButton>(dialog, "WordWrapToggle");
        Assert.Contains(dialog.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Frame 001");
        Assert.Equal(TextWrapping.NoWrap, text.TextWrapping);
        wrap.IsChecked = true;
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        wrap.IsChecked = false;
        Assert.Equal(TextWrapping.NoWrap, text.TextWrapping);
        Assert.Equal(report, text.Text);
    }

    [AvaloniaFact]
    public void Choosing_a_mismatched_system_profile_reveals_capture_settings()
    {
        var inverse = ColorSpaces.Invert3(InputTransform.ToWorking(
            new double[,] { { .8, .25 }, { .12, .88 }, { .09, .025 } }, null)!);
        var patches = ColorChecker24.Patches.Select(p => ColorSpaces.Apply(inverse,
            p.AcesCg.Select(c => .07 * Math.Pow(c, -.62)).ToArray())).ToArray();
        var profile = FilmSystemSolver.Solve(patches, SystemCalibrationDegree.PrimariesAndDensityChroma) with
        {
            Name = "Capture mismatch test",
            BaseDeviceProfileId = Guid.NewGuid().ToString("N"),
        };
        var store = DeviceCalibrationDialog.SystemStore();
        store.Save(profile);
        try
        {
            var dialog = new ImportDialog(["scan.tif"], false);
            dialog.Show();
            try
            {
                dialog.CaptureExpander.IsExpanded = false;
                dialog.FilmSystemProfileChoice.SelectedItem = profile.Name;
                Assert.True(dialog.CaptureExpander.IsExpanded);
                Assert.True(dialog.FilmSystemProfileWarning.IsVisible);
                Assert.Equal(profile.Name, dialog.FindControl<TextBlock>("CaptureProfileSummary")!.Text);
            }
            finally { dialog.Close(); }
        }
        finally { store.Delete(profile.Id); }
    }

    [AvaloniaFact]
    public async Task Collapsed_library_filters_show_the_active_count_and_clear_action()
    {
        var roll = new Catalog.Roll { Title = "Wave 4 roll", FilmStock = "HP5" };
        Catalog.Upsert(roll);
        var library = new LibraryView();
        var vm = new LibraryViewModel();
        var window = new Window { Content = library, Width = 1000, Height = 550 };
        try
        {
            await vm.RefreshAsync();
            library.DataContext = vm;
            window.Show();
            library.FindControl<Button>("FilterSidebarCollapseBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            vm.SearchText = "Wave 4";
            vm.Facets.SelectMany(facet => facet.Options).First(option => option.Value == "HP5").IsChecked = true;
            window.UpdateLayout();

            var badge = library.FindControl<Border>("ActiveFilterBadge")!;
            Assert.True(badge.IsEffectivelyVisible);
            Assert.Equal("2", library.FindControl<TextBlock>("ActiveFilterCount")!.Text);
            var clear = Assert.Single(library.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, Loc.T("清除")));
            Assert.True(clear.IsEffectivelyVisible);
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(badge.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            Catalog.Remove(roll.Id);
        }
    }

    [AvaloniaFact]
    public void Contact_sheet_labels_the_detail_view_and_omits_the_close_note()
    {
        var dialog = new ContactSheetDialog();
        Assert.Equal(Loc.T("100% 细节"), dialog.FindControl<RadioButton>("DetailView")!.Content);
        Assert.DoesNotContain(dialog.GetLogicalDescendants().OfType<TextBlock>(),
            block => block.Text == Loc.T("版式与卷信息更改将保留；关闭不会导出文件。"));
    }

    [AvaloniaFact]
    public void Naming_pills_insert_at_the_caret_and_update_the_real_filename_preview()
    {
        var fields = new ExportNaming.Fields("Roll", "42", "F4", "HP5", "2026", "scan", 7);
        var dialog = new ExportDialog(true, ColorPipeline.DefaultOutput, 0, namePreview: t => ExportNaming.Expand(t, fields));
        dialog.Show();
        try
        {
            var presets = dialog.FindControl<ComboBox>("NamePresetBox")!;
            presets.SelectedIndex = presets.Items.Count - 1;
            var template = dialog.FindControl<TextBox>("NameTemplateBox")!;
            var preview = dialog.FindControl<TextBlock>("NamePreviewLbl")!;
            var pills = dialog.FindControl<WrapPanel>("NameTokenPills")!;
            template.Text = "{roll}_";
            template.CaretIndex = template.Text.Length;
            ClickToken("{index}");
            Assert.Equal("{roll}_{index}", template.Text);
            Assert.StartsWith("Roll_007.", preview.Text);

            template.CaretIndex = 0;
            ClickToken("{frame}");
            Assert.Equal("{frame}{roll}_{index}", template.Text);
            Assert.StartsWith("scanRoll_007.", preview.Text);

            void ClickToken(string token)
            {
                var button = Assert.Single(pills.Children.OfType<Button>(), button => Equals(token, button.Content));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Preferences_switches_navigation_at_narrow_width_and_preserves_selection()
    {
        var dialog = new PreferencesDialog(initialCategory: 1) { Width = 560 };
        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            var picker = Named<ComboBox>(dialog, "CompactCategoryPicker");
            var sidebar = Named<ListBox>(dialog, "CategorySidebar");
            Assert.True(picker.IsVisible, $"Expected compact navigation at {dialog.Bounds.Width} DIP (Width={dialog.Width}).");
            Assert.False(sidebar.IsVisible);
            Assert.Equal(1, picker.SelectedIndex);
            picker.SelectedIndex = 2;
            Assert.Equal(2, sidebar.SelectedIndex);

            dialog.Width = 720;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.True(sidebar.IsVisible, $"Expected sidebar at {dialog.Bounds.Width} DIP (Width={dialog.Width}).");
            Assert.False(picker.IsVisible);
            Assert.Equal(2, sidebar.SelectedIndex);
            sidebar.SelectedIndex = 0;
            Assert.Equal(0, picker.SelectedIndex);
        }
        finally { dialog.Close(); }
    }

    private static T Named<T>(Window dialog, string name) where T : Control =>
        Assert.Single(dialog.GetLogicalDescendants().OfType<T>(), control => control.Name == name);
}
