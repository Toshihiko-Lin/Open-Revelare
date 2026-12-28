using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private const int HistogramPlot = 0;
    private const int WaveformPlot = 1;
    private const int ScopePlot = 2;
    private const int VectorscopePlot = 3;
    private int _analysisPlotIndex;

    [ObservableProperty] private WaveformData? _waveform;
    [ObservableProperty] private VectorscopeData? _vectorscope;
    [ObservableProperty] private bool _vectorscopeZoomed;

    public int AnalysisPlotIndex
    {
        get => _analysisPlotIndex;
        set
        {
            if (value is < HistogramPlot or > VectorscopePlot || !SetProperty(ref _analysisPlotIndex, value)) return;
            UpdatePresentation(() =>
            {
                UpdateAnalysisScopes(PreviewScene);
                OnPropertyChanged(nameof(ShowHistogram));
                OnPropertyChanged(nameof(ShowWaveform));
                OnPropertyChanged(nameof(ShowScope));
                OnPropertyChanged(nameof(ShowVectorscope));
                InvalidatePresentation();
            });
        }
    }

    public bool ShowHistogram => AnalysisPlotIndex == HistogramPlot;
    public bool ShowWaveform => AnalysisPlotIndex == WaveformPlot;
    public bool ShowScope => AnalysisPlotIndex == ScopePlot;
    public bool ShowVectorscope => AnalysisPlotIndex == VectorscopePlot;

    private float _logUnderflow, _logOverflow;
    public float LogUnderflowPercent => ShowLogView ? _logUnderflow : 0;
    public float LogOverflowPercent => ShowLogView ? _logOverflow : 0;
    public string LogSignalSummaryText => ShowLogView
        ? Loc.F($"Cineon · <0 {LogUnderflowPercent:F2}% · >1023 {LogOverflowPercent:F2}%") : "";
    private void NotifyLogSignal()
    {
        OnPropertyChanged(nameof(LogUnderflowPercent));
        OnPropertyChanged(nameof(LogOverflowPercent));
        OnPropertyChanged(nameof(LogSignalSummaryText));
    }

    private sealed record PreparedScopes(int Plot, WaveformData? Waveform, VectorscopeData? Vectorscope);

    private static PreparedScopes PrepareScopes(RenderedFrame frame, PresentationScene scene, ImageBuffer? raw, int plot)
    {
        WaveformData? waveform = null;
        if (plot is WaveformPlot or ScopePlot)
            waveform = raw is null
                ? WaveformData.FromBuffer(frame.Pixels, includeLuma: plot == ScopePlot)
                : WaveformData.FromCineonLog(raw, includeLuma: plot == ScopePlot);
        return new(plot, waveform, plot == VectorscopePlot ? VectorscopeData.FromScene(scene) : null);
    }

    internal Task AnalysisScopesTask { get; private set; } = Task.CompletedTask;
    private int _scopeGeneration;

    private void UpdateAnalysisScopes(PresentationScene? scene, PreparedScopes? prepared = null)
    {
        int generation = ++_scopeGeneration;
        if (prepared?.Plot != AnalysisPlotIndex) prepared = null;
        Waveform = prepared?.Waveform;
        Vectorscope = prepared?.Vectorscope;
        NotifyLogSignal();
        // A tab switch can race publication. Reuse the exact published pixels, never
        // re-encode the negative or let an old tab overwrite a newer result.
        AnalysisScopesTask = prepared is null && !ShowHistogram && scene is not null &&
            _previewRenderedFrame is { } frame && (!ShowLogView || _previewLogRaw is not null)
            ? AnalyzeAsync(frame, scene, _previewLogRaw, AnalysisPlotIndex, generation)
            : Task.CompletedTask;
    }

    private async Task AnalyzeAsync(RenderedFrame frame, PresentationScene scene, ImageBuffer? raw, int plot, int generation)
    {
        try
        {
            var result = await Task.Run(() => PrepareScopes(frame, scene, raw, plot));
            void Publish()
            {
                if (_disposed || generation != _scopeGeneration || ShowLogView != (raw is not null)) return;
                UpdatePresentation(() =>
                {
                    Waveform = result.Waveform;
                    Vectorscope = result.Vectorscope;
                    InvalidatePresentation();
                });
            }
            if (Avalonia.Application.Current is null || Dispatcher.UIThread.CheckAccess()) Publish();
            else await Dispatcher.UIThread.InvokeAsync(Publish);
        }
        catch (Exception ex) { if (!_disposed && generation == _scopeGeneration) ReportRenderFailure(ex); }
    }
}
