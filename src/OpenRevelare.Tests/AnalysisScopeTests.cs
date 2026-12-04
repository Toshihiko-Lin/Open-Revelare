using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class AnalysisScopeTests
{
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
