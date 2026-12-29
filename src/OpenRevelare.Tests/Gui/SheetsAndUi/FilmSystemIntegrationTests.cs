using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class FilmSystemIntegrationTests
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}")).FullName;
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static double[][] Chart()
    {
        var inverse = ColorSpaces.Invert3(InputTransform.ToWorking(new double[,] { { .8, .25 }, { .12, .88 }, { .09, .025 } }, null)!);
        return ColorChecker24.Patches.Select(p => ColorSpaces.Apply(inverse,
            p.AcesCg.Select(c => .07 * Math.Pow(c, -.62)).ToArray())).ToArray();
    }

    private string WriteChart(string name, float exposure = 1)
    {
        string path = Path.Combine(_folder, name + ".tif");
        var pixels = new ImageBuffer(240, 160);
        var patches = Chart();
        for (int y = 0; y < pixels.Height; y++)
            for (int x = 0; x < pixels.Width; x++)
                for (int c = 0; c < 3; c++)
                    pixels.Data[(y * pixels.Width + x) * 3 + c] = exposure * (float)patches[y / 40 * 6 + x / 40][c];
        TiffIO.ExportCaptureIntermediate(pixels, path, true, "synthetic negative");
        return path;
    }

    [AvaloniaFact]
    public async Task Wizard_solves_saves_and_reloads_the_independent_report()
    {
        var dialog = new DeviceCalibrationDialog();
        T Control<T>(string name) where T : Avalonia.Controls.Control =>
            dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        dialog.Show();
        try
        {
            Click(Control<Button>("GoalFilmSystemColorChecker"));
            Assert.True(Control<StackPanel>("ColorCheckerEditor").IsVisible);
            string path = WriteChart("training");
            await dialog.LoadChartImage(path, false);
            Assert.True(Control<ColorCheckerCornerCanvas>("TrainingCorners").IsEffectivelyVisible);
            await Assert.ThrowsAsync<InvalidOperationException>(() => dialog.LoadChartImage(path, true));
            await dialog.LoadChartImage(WriteChart("validation", 1.001f), true);
            Assert.True(Control<ColorCheckerCornerCanvas>("ValidationCorners").IsEffectivelyVisible);
            var canvas = Control<ColorCheckerCornerCanvas>("TrainingCorners");
            Assert.False(canvas.IsEffectivelyVisible);
            var corners = canvas.Corners;
            canvas.Rotate();
            Assert.Equal(corners[3], canvas.Corners[0]);
            canvas.ResetCorners();
            Control<TextBox>("FilmStock").Text = Path.GetFileName(_folder);
            var run = Control<Button>("SolveColorCheckerButton");
            Click(run);
            for (int i = 0; i < 500 && !run.IsEnabled; i++) await Task.Delay(10);
            Assert.True(Control<UniformGrid>("ColorCheckerSwatches").Children.Count == 24,
                Control<TextBlock>("OperationStatus").Text);
            Assert.True(Control<UniformGrid>("ColorCheckerSwatches").IsEffectivelyVisible);
            Click(Control<Button>("ColorCheckerStep3Btn"));
            Assert.True(Control<Button>("SaveFilmSystemProfileButton").IsEffectivelyVisible);
            Click(Control<Button>("SaveFilmSystemProfileButton"));
            var library = Control<ListBox>("SystemProfileListBox");
            var p = Assert.IsType<FilmSystemProfile>(library.SelectedItem);
            Assert.Equal(SystemValidationMode.IndependentSecondChart, p.Validation.Mode);
            Assert.True(p.Validation.ValidationMeanDeltaE00 < 1.5);
            Assert.Equal(2, p.Sources.Length);
            Assert.False(dialog.IsDirty);
            Click(Control<Button>("NewProfileButton"));
            library.SelectedItem = p;
            Dispatcher.UIThread.RunJobs();
            Assert.True(Control<UniformGrid>("ColorCheckerSwatches").IsEffectivelyVisible);
            Assert.Equal(p.Name, Control<TextBox>("SystemProfileName").Text);
            Assert.Equal(24, Control<UniformGrid>("ColorCheckerSwatches").Children.Count);
            Assert.True(DeviceCalibrationDialog.SystemStore().Delete(p.Id));
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Import_live_switch_sampling_region_export_and_project_use_same_layer()
    {
        var profile = FilmSystemSolver.Solve(Chart(), SystemCalibrationDegree.PrimariesAndDensityChroma) with
        {
            Name = Path.GetFileName(_folder), BaseDeviceProfileId = Guid.NewGuid().ToString("N"),
        };
        var store = DeviceCalibrationDialog.SystemStore();
        store.Save(profile);
        string source = WriteChart("input");
        var dialog = new ImportDialog([source, WriteChart("other")], false,
            new ImportLensPreview(_ => Task.FromResult<ImportLensPreviewResult?>(null)));
        dialog.Show();
        using var vm = new MainViewModel();
        try
        {
            dialog.CaptureProfileChoice.SelectedIndex = 0;
            dialog.FilmSystemProfileChoice.SelectedItem = profile.Name;
            Assert.True(dialog.FilmSystemProfileWarning.IsVisible);
            Click(dialog.OkBtn);
            var config = Assert.IsType<ImportConfig>(dialog.Result);
            Assert.Equal(profile.Id, config.FilmSystemProfile?.Id);
            config.AutoInvert = false;
            await vm.LoadRollWithConfigAsync(config);
            await PhaseBRoll.Settle(vm);
            Assert.Contains(profile.Name, vm.ColorLayerStatusText);
            Assert.Contains(profile.Name, vm.CalibrationProvenanceSummary);
            Assert.True(vm.CalibrationChartMismatch);
            Assert.Contains(Loc.T(" · 与当前采集设备配置不匹配"), vm.ColorLayerStatusText);
            var expected = await CheckRendering(vm, "import");
            vm.ApplyFilmSystemProfile(null);
            await PhaseBRoll.Settle(vm);
            Assert.Null(vm.RenderParamsForTest().InputPrimaries);
            Assert.False(vm.CalibrationChartMismatch);
            Assert.All(vm.Frames, f => Assert.Null(f.Params.SystemDensityMatrix));
            Assert.True(vm.NeedsRecalibration);
            vm.Undo();
            Assert.Equal(profile.Id, vm.ActiveFilmSystemProfile?.Id);
            vm.Redo();
            Assert.Null(vm.ActiveFilmSystemProfile);
            vm.ApplyFilmSystemProfile(profile);
            await PhaseBRoll.Settle(vm);
            Assert.Equal(expected, await CheckRendering(vm, "live"));
            string path = Path.Combine(_folder, "roll.ncproj");
            Assert.True(await vm.SaveProjectAsync(path), vm.StatusText);
            store.Delete(profile.Id);
            using var reopened = new MainViewModel();
            await reopened.OpenProjectAsync(path);
            await PhaseBRoll.Settle(reopened);
            Assert.Equal(profile.Id, reopened.ActiveFilmSystemProfile?.Id);
            Assert.True(reopened.NeedsRecalibration);
            Assert.Equal(expected, await CheckRendering(reopened, "reopened"));
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            store.Delete(profile.Id);
        }

        async Task<float[]> CheckRendering(MainViewModel viewModel, string name)
        {
            var p = viewModel.RenderParamsForTest();
            void Check(FrameParams frame)
            {
                Assert.Equal(profile.InputPrimaries.Cast<double>(), frame.InputPrimaries!.Cast<double>());
                Assert.Equal(profile.InputWhitePoint, frame.InputWhitePoint);
                Assert.Equal(profile.DensityChromaMatrix!.Cast<double>(), frame.SystemDensityMatrix!.Cast<double>());
            }
            Check(p);
            Assert.All(viewModel.Frames, f => Check(f.Params));
            var sourceFrame = Assert.IsType<WorkingFrame>(typeof(MainViewModel)
                .GetField("_previewWorking", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewModel));
            var raw = sourceFrame.Pixels;
            var sample = MainViewModel.Stage1Source(raw, p);
            var transformed = (float[])raw.Data.Clone();
            InputTransform.Apply(transformed, InputTransform.ToWorking(profile.InputPrimaries, profile.InputWhitePoint)!);
            Assert.Equal(transformed, sample.Data);
            var engine = viewModel.PresentationColorManagement;
            const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
            var rendered = Pipeline.Render(sourceFrame, p, version, engine).Pixels;
            var preview = Assert.IsType<RenderedFrame>(typeof(MainViewModel)
                .GetField("_previewRenderedFrame", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewModel));
            Assert.Equal(rendered.Data, preview.Pixels.Data);
            var patch = RegionRender.Render(sourceFrame, p, new(0, 0, 1, 1), version, engine);
            Assert.Equal(rendered.Data, patch.Image.Data);
            var without = p.Clone();
            without.SystemDensityMatrix = null;
            Assert.NotEqual(RenderParametersKey.Physical(p, version), RenderParametersKey.Physical(without, version));
            Assert.False(rendered.Data.SequenceEqual(Pipeline.Render(sourceFrame, without, version, engine).Pixels.Data));
            string output = Path.Combine(_folder, name + ".tif");
            await viewModel.ExportAsync(output, new ExportOptions { ExportLinear = true, KeepSourceExif = false });
            Assert.True(File.Exists(output), viewModel.StatusText);
            p.OutputIntent = OutputIntent.None;
            // The ICC preview uses the existing fast 16-bit CMM. Export uses the exact float CMM.
            var full = ImageIo.LoadWorking(viewModel.CurrentFrame!.Path, version, engine, TiffInputAssumption.Unspecified);
            var linear = Pipeline.Render(full, p, version, engine).Pixels;
            var previewLinear = Pipeline.Render(sourceFrame, p, version, engine).Pixels;
            Assert.InRange(linear.Data.Zip(previewLinear.Data, (a, b) => Math.Abs(a - b)).Max(), 0, .0001f);
            using var tif = Tiff.Open(output, "r")!;
            var row = new byte[tif.ScanlineSize()];
            for (int y = 0; y < linear.Height; y++)
            {
                Assert.True(tif.ReadScanline(row, y));
                Assert.Equal(linear.Data.AsSpan(y * linear.Width * 3, linear.Width * 3).ToArray(),
                    MemoryMarshal.Cast<byte, float>(row).ToArray());
            }
            return rendered.Data;
        }
    }
}
