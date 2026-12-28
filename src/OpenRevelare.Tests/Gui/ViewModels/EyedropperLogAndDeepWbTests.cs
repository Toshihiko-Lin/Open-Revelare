using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class EyedropperLogAndDeepWbTests
{
    private static T Field<T>(MainViewModel vm, string name) => (T)typeof(MainViewModel)
        .GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(vm)!;

    [Fact]
    public void Log_bins_keep_signed_excursions_and_ignore_nonfinite_samples()
    {
        var pixels = new ImageBuffer(2, 1, [-.1f, 1.1f, .4f, 0f, 1f, float.NaN]);
        var wave = WaveformData.FromCineonLog(pixels, 1, 8, true);
        Assert.True(wave.IsCineonLog);
        Assert.Equal((1, 1, 5), (wave.UnderflowCount, wave.OverflowCount, wave.TotalSamples));
        Assert.Equal((20f, 20f), (wave.UnderflowPercent, wave.OverflowPercent));
        Assert.Equal(2, wave.R[0]);
        Assert.Equal(2, wave.G[^1]);
        Assert.False(WaveformData.FromBuffer(pixels).IsCineonLog);
    }

    [Fact]
    public async Task Observation_switches_do_not_commit_or_cache_the_diagnostic()
    {
        using var vm = await PhaseBRoll.Open();
        var previews = Field<PreparedPreviewCache>(vm, "_preparedPreviews");
        long size = previews.ResidentBytes;
        int edits = Field<int>(vm, "_editVersion");
        vm.AnalysisPlotIndex = 1;
        vm.ShowCineonLogView();
        await vm.ScheduledRenderTask;
        Assert.True(vm.ShowLogView, vm.StatusText);
        Assert.True(vm.Waveform?.IsCineonLog, vm.StatusText);
        Assert.Equal(size, previews.ResidentBytes);
        vm.ShowNegativeView();
        Assert.Equal(PreviewObservationMode.Negative, vm.ObservationMode);
        vm.ShowCineonLogView();
        vm.ShowBeforeEdits();
        Assert.Equal(PreviewObservationMode.BeforeEdits, vm.ObservationMode);
        vm.ToggleLogView();
        vm.ToggleLogView();
        Assert.Equal(PreviewObservationMode.Normal, vm.ObservationMode);
        Assert.Equal(edits, Field<int>(vm, "_editVersion"));
    }

    [Fact]
    public async Task Eyedroppers_use_the_same_density_even_for_superwhite_pixels()
    {
        using var vm = await PhaseBRoll.Open();
        vm.DMaxPerChannel = [.8, .9, 1];
        await PhaseBRoll.Settle(vm);
        var cache = Field<FilmPreviewCache>(vm, "_filmPreviews");
        var film = cache.GetOrPrepareFilm(Field<WorkingFrame>(vm, "_previewWorking"), vm.RenderParamsForTest(),
            ColorPipelineVersion.DiV3, default)!;
        long preparations = cache.Preparations;
        var d = film.Density.ToArray();
        var sum = new double[3];
        int count = 0;
        for (int i = 0; i < d.Length; i += 3)
        {
            var linear = d[i..(i + 3)].Select(ColorPipeline.DecodeSceneLinearFromDensity).ToArray();
            if (linear.Min() <= 0) continue;
            count++;
            for (int c = 0; c < 3; ++c) sum[c] += linear[c];
        }
        Assert.True(sum.Max() > count);
        var (temp, tint, _) = WbMath.GainsToTempTint(sum.Select(x => count / x).ToArray());
        vm.SampleDisplayNeutral((0, 0, 1, 1));
        Assert.Equal(Math.Clamp(temp, -250, 250), vm.Temp, 5);
        Assert.Equal(Math.Clamp(tint, -250, 250), vm.Tint, 5);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintExposureEv = .7; vm.PrintContrast = .5;
        vm.SampleDiNeutral((0, 0, 1, 1));
        var lights = vm.RenderParamsForTest().PrinterLights;
        Assert.True(Math.Abs(lights.Sum()) < 1e-6);
        Assert.InRange(lights.Max(x => Math.Abs(x)), .01, 24);
        Assert.Equal((.7, .5), (vm.PrintExposureEv, vm.PrintContrast));
        Assert.Equal(preparations, cache.Preparations);
        vm.DMaxR = .25;
        vm.SampleDisplayNeutral((0, 0, 1, 1));
        Assert.Equal(24, vm.RenderParamsForTest().PrinterLights.Max(x => Math.Abs(x)), 6);
        Assert.Equal(0, vm.RenderParamsForTest().PrinterLights.Sum(), 6);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        vm.SampleDisplayNeutral((0, 0, 1, 1));
        Assert.Contains("250", vm.StatusText);
    }

    private static (ImageBuffer Input, ImageBuffer Output) Correction(float red)
    {
        var input = new ImageBuffer(10, 10, Enumerable.Repeat(.4f, 300).ToArray());
        var output = new ImageBuffer(10, 10, input.Data.ToArray());
        for (int i = 0; i < 300; i += 3) output.Data[i] = red;
        return (input, output);
    }

    [Theory]
    [InlineData(false, 0d, .95f)]
    [InlineData(true, .5, .46f)]
    [InlineData(true, -.5, .95f)]
    public async Task Single_frame_solvers_use_one_film_and_preserve_endpoints(bool di, double contrast, float red)
    {
        using var vm = await PhaseBRoll.Open();
        if (di)
        {
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            vm.PrintContrast = contrast;
            vm.PrintLutIndex = 1;
        }
        await PhaseBRoll.Settle(vm);
        var cache = Field<FilmPreviewCache>(vm, "_filmPreviews");
        long preparations = cache.Preparations;
        var before = vm.RenderParamsForTest();
        int calls = 0;
        vm.DeepWbRunnerOverride = image => ++calls == 1 ? Correction(red) : (image, image);
        await vm.AutoWbAiAsync();
        Assert.Equal(2, calls);
        Assert.Equal(preparations, cache.Preparations);
        Assert.Equal(before.DMaxPerChannel, vm.DMaxPerChannel);
        Assert.Equal(before.PrintLut, vm.RenderParamsForTest().PrintLut);
        if (di)
        {
            double log = 2.4 * Math.Log10((red + .055) / (.4f + .055));
            double expected = 2 * log / 3 * ColorPipeline.ResponseGamma / (Math.Pow(2, contrast) *
                FrameParams.CineonCodesPerPrinterPoint * FrameParams.CineonDensityPerCode);
            Assert.Equal(Math.Min(24, expected), vm.PrinterLightR, 6);
            Assert.Equal(0, vm.RenderParamsForTest().PrinterLights.Sum(), 6);
            Assert.Equal(before.WbGains, vm.RenderParamsForTest().WbGains);
        }
        else Assert.Equal(250, vm.Temp);
        vm.Undo();
        Assert.Equal(before.PrinterLights, vm.RenderParamsForTest().PrinterLights);
        Assert.Equal(before.WbGains, vm.RenderParamsForTest().WbGains);
    }

    [Fact]
    public async Task Roll_slope_rejects_outliers_and_stale_edits_and_undo_restores_the_baseline()
    {
        var (delta, count, confidence) = MainViewModel.AggregateSlopes(
            [[.01, 0, -.01], [.01, 0, -.01], [.011, 0, -.011], [.4, 0, -.4]], 4);
        Assert.Equal(3, count);
        Assert.InRange(confidence, .4, 1);
        Assert.Equal(.01, delta[0], 6);
        using var vm = await PhaseBRoll.Open();
        vm.EnterFilmCalibration();
        vm.GreyCardText = "prior";
        vm.Frames.Add(RollFrame.MakeVirtualCopy(vm.Frames[0]));
        int calls = 0;
        vm.DeepWbRunnerOverride = _ => { calls++; return Correction(.46f); };
        int revision = vm.CalibrationRevision;
        var before = vm.DMaxPerChannel;
        await vm.AutoWbAiAsync();
        Assert.True(calls == 2, vm.StatusText);
        Assert.Equal(revision + 1, vm.CalibrationRevision);
        Assert.Equal("prior", vm.GreyCardText);
        Assert.Equal("deep_wb_roll_slope", Field<RollCalibration>(vm, "_rollCalibration").Baseline.Source);
        Assert.NotEqual(before, vm.DMaxPerChannel);
        Assert.Equal(before.Sum(v => 1 / v), vm.DMaxPerChannel.Sum(v => 1 / v), 8);
        vm.Undo();
        Assert.Equal(revision, vm.CalibrationRevision);
        Assert.Equal(before, vm.DMaxPerChannel);
        vm.DeepWbRunnerOverride = _ => { vm.ExposureEv += .1; return Correction(.5f); };
        await vm.AutoRollSlopeAiAsync();
        Assert.Equal(revision, vm.CalibrationRevision);
    }

    [Fact]
    public void Tour_and_selection_keep_their_independent_state()
    {
        using var vm = new MainViewModel();
        int previous = Settings.Current.OnboardingVersion;
        try
        {
            Settings.Current.OnboardingVersion = 0;
            Assert.False(vm.ShowWelcome20);
            vm.CheckOnboardingOnStartup();
            Assert.True(vm.ShowWelcome20);
            vm.StartOnboardingTour();
            vm.PreviousOnboardingStep();
            for (int step = 1; step <= 5; step++)
            {
                Assert.Equal(step, vm.OnboardingStep);
                Assert.Equal(step > 1, vm.CanGoBackOnboarding);
                Assert.Equal(step == 5, vm.IsLastOnboardingStep);
                vm.NextOnboardingStep();
            }
            Assert.False(vm.IsOnboardingActive);
            Assert.Equal(2, Settings.Current.OnboardingVersion);
            Assert.Equal(220, new Settings.Model { DiTimelineHeight = 240 }.DiTimelineHeight);
        }
        finally { Settings.Current.OnboardingVersion = previous; Settings.Save(); }
        var frames = new System.Collections.ObjectModel.ObservableCollection<RollFrame>(
            Enumerable.Range(0, 5).Select(i => new RollFrame(i.ToString())));
        var selection = new FilmstripSelectionModel(frames);
        selection.ToggleCheck(frames[4]);
        selection.SelectSingle(frames[1]);
        selection.SelectRangeTo(frames[3]);
        Assert.Equal(4, selection.CheckedCount);
        Assert.Equal(1, selection.AnchorIndex);
        selection.SelectRangeTo(frames[0], clearOthers: true);
        Assert.Equal(2, selection.CheckedCount);
        Assert.Equal(4, selection.ComputeInsertionGap(3, true));
        selection.ClearChecks();
        Assert.False(selection.HasChecks);
    }

    [Fact]
    public async Task Active_log_updates_signed_scopes_without_using_the_stock_or_finish()
    {
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.AnalysisPlotIndex = 1;
        vm.ShowCineonLogView();
        await vm.ScheduledRenderTask;
        var before = Field<ImageBuffer>(vm, "_previewLogRaw").Data;
        vm.PrintLutIndex = 1; vm.Black = .4;
        await vm.ScheduledRenderTask;
        Assert.Equal(before, Field<ImageBuffer>(vm, "_previewLogRaw").Data);
        vm.PrintExposureEv = 1;
        await vm.ScheduledRenderTask;
        var after = Field<ImageBuffer>(vm, "_previewLogRaw").Data;
        Assert.Equal(FrameParams.CineonCodesPerStop / 1023, after[33] - before[33], 5);
        vm.PrintContrast = 1;
        await vm.ScheduledRenderTask;
        Assert.True(vm.Waveform!.IsCineonLog);
        Assert.True(vm.Waveform.OverflowCount + vm.Waveform.UnderflowCount > 0);
        Assert.All(Field<RenderedFrame>(vm, "_previewRenderedFrame").Pixels.Data, v => Assert.InRange(v, 0f, 1f));
    }

    [Fact]
    public async Task Smart_balance_drops_a_stale_frame_result()
    {
        using var vm = await PhaseBRoll.Open();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        vm.DeepWbRunnerOverride = _ =>
        {
            started.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            return Correction(.6f);
        };
        var task = vm.AutoModernWbAiAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        vm.ExposureEv = .75;
        release.Set();
        await task;
        Assert.Equal(0, vm.Temp);
        Assert.Equal(.75, vm.ExposureEv);
    }

    [Fact]
    public void Stratification_reaches_both_ends_and_rejects_insufficient_support()
    {
        var frames = Enumerable.Range(0, 22).Select(i => new RollFrame("strip", i != 0)).ToArray();
        var samples = MainViewModel.SlopeSamples(frames.SelectMany(f => new[] { f, RollFrame.MakeVirtualCopy(f) }));
        Assert.Equal(8, samples.Length);
        Assert.Same(frames[0], samples[0]);
        Assert.Same(frames[^1], samples[^1]);
        Assert.Equal(8, samples.DistinctBy(f => f.PhysicalFrameId).Count());
        Assert.True(MainViewModel.AggregateSlopes([[.1, -.1, 0]], 8).Confidence < .4);
    }
}
