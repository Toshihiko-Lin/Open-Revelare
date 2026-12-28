using System.Reflection;
using Avalonia.Headless.XUnit;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class AnalysisScopeTests
{
    private static T Field<T>(MainViewModel vm, string name) => (T)typeof(MainViewModel)
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;

    [AvaloniaFact]
    public async Task Log_waits_for_preview_lane_keeps_signed_stats_and_bins_only_the_selected_scope()
    {
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintContrast = 1;
        await vm.ScheduledRenderTask;
        var lane = Field<SemaphoreSlim>(vm, "_previewRenderLane");
        var previous = vm.PreviewScene;
        await lane.WaitAsync();
        try
        {
            vm.ShowCineonLogView();
            Assert.False(vm.ScheduledRenderTask.IsCompleted);
            Assert.Same(previous, vm.PreviewScene);
        }
        finally { lane.Release(); }
        await vm.ScheduledRenderTask;
        Assert.True(vm.ShowHistogram);
        Assert.NotNull(vm.PreviewScene);
        Assert.NotSame(previous, vm.PreviewScene);
        Assert.Null(vm.Waveform);
        var raw = Field<ImageBuffer>(vm, "_previewLogRaw");
        var reference = WaveformData.FromCineonLog(raw);
        Assert.True(reference.UnderflowCount + reference.OverflowCount > 0);
        Assert.Equal(reference.UnderflowPercent, vm.LogUnderflowPercent);
        Assert.Equal(reference.OverflowPercent, vm.LogOverflowPercent);
        var summary = vm.LogSignalSummaryText;
        vm.AnalysisPlotIndex = 3;
        await vm.AnalysisScopesTask;
        Assert.NotNull(vm.Vectorscope);
        Assert.Null(vm.Waveform);
        Assert.Equal(summary, vm.LogSignalSummaryText);
        vm.AnalysisPlotIndex = 1;
        await vm.AnalysisScopesTask;
        Assert.True(vm.Waveform?.IsCineonLog);
        Assert.Equal(reference.R, vm.Waveform!.R);
        Assert.Null(vm.Waveform.L);
        vm.AnalysisPlotIndex = 2;
        await vm.AnalysisScopesTask;
        Assert.NotNull(vm.Waveform!.L);
        Assert.Same(raw, Field<ImageBuffer>(vm, "_previewLogRaw"));
        vm.BeginInteractive();
        vm.PrintExposureEv = .5;
        await vm.InteractiveRenderTask;
        Assert.NotSame(raw, Field<ImageBuffer>(vm, "_previewLogRaw"));
        vm.EndInteractive();
        await vm.ScheduledRenderTask;
        Assert.Equal(vm.Waveform!.OverflowPercent, vm.LogOverflowPercent);
    }

    [Fact]
    public void Analysis_tabs_select_one_plot_at_a_time()
    {
        using var vm = new MainViewModel();
        Assert.True(vm.ShowHistogram);

        vm.AnalysisPlotIndex = 2;
        Assert.False(vm.ShowHistogram);
        Assert.False(vm.ShowWaveform);
        Assert.True(vm.ShowScope);
        Assert.False(vm.ShowVectorscope);

        vm.AnalysisPlotIndex = 3;
        Assert.False(vm.ShowHistogram);
        Assert.False(vm.ShowWaveform);
        Assert.False(vm.ShowScope);
        Assert.True(vm.ShowVectorscope);

        vm.AnalysisPlotIndex = 1;
        Assert.False(vm.ShowHistogram);
        Assert.True(vm.ShowWaveform);
        Assert.False(vm.ShowScope);
        Assert.False(vm.ShowVectorscope);
    }
}
