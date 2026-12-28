using Avalonia.Threading;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.Services;

internal sealed record PreparedScopes(int Plot, WaveformData? Waveform, VectorscopeData? Vectorscope);

/// <summary>Compute only the selected scope and discard results from previous tabs or scenes.</summary>
internal sealed class ScopeAnalysisCoordinator(Func<bool> showingLog, Action<PreparedScopes> publish,
    Action<Exception> reportFailure) : IDisposable
{
    internal const int HistogramPlot = 0;
    internal const int WaveformPlot = 1;
    internal const int ScopePlot = 2;
    internal const int VectorscopePlot = 3;

    private int _generation;
    private bool _disposed;
    internal Task CurrentTask { get; private set; } = Task.CompletedTask;

    internal static PreparedScopes Prepare(RenderedFrame frame, PresentationScene scene, ImageBuffer? raw, int plot)
    {
        WaveformData? waveform = null;
        if (plot is WaveformPlot or ScopePlot)
            waveform = raw is null
                ? WaveformData.FromBuffer(frame.Pixels, includeLuma: plot == ScopePlot)
                : WaveformData.FromCineonLog(raw, includeLuma: plot == ScopePlot);
        return new(plot, waveform, plot == VectorscopePlot ? VectorscopeData.FromScene(scene) : null);
    }

    internal void Cancel()
    {
        ++_generation;
        CurrentTask = Task.CompletedTask;
    }

    internal void Analyze(RenderedFrame? frame, PresentationScene? scene, ImageBuffer? raw, int plot)
    {
        if (_disposed || plot == HistogramPlot || scene is null || frame is null || (showingLog() && raw is null))
            return;
        CurrentTask = AnalyzeAsync(frame, scene, raw, plot, _generation);
    }

    private async Task AnalyzeAsync(RenderedFrame frame, PresentationScene scene, ImageBuffer? raw,
        int plot, int generation)
    {
        try
        {
            var result = await Task.Run(() => Prepare(frame, scene, raw, plot));
            void Publish()
            {
                if (!_disposed && generation == _generation && showingLog() == (raw is not null))
                    publish(result);
            }
            if (Avalonia.Application.Current is null || Dispatcher.UIThread.CheckAccess()) Publish();
            else await Dispatcher.UIThread.InvokeAsync(Publish);
        }
        catch (Exception ex) { if (!_disposed && generation == _generation) reportFailure(ex); }
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }
}
