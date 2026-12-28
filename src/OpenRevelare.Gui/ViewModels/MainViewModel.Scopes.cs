using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Gui.Services;
using static OpenRevelare.Gui.Services.ScopeAnalysisCoordinator;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private readonly ScopeAnalysisCoordinator _scopes;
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

    internal Task AnalysisScopesTask => _scopes.CurrentTask;

    private void UpdateAnalysisScopes(PresentationScene? scene, PreparedScopes? prepared = null)
    {
        _scopes.Cancel();
        if (prepared?.Plot != AnalysisPlotIndex) prepared = null;
        Waveform = prepared?.Waveform;
        Vectorscope = prepared?.Vectorscope;
        NotifyLogSignal();
        if (prepared is null) _scopes.Analyze(_previewRenderedFrame, scene, _previewLogRaw, AnalysisPlotIndex);
    }

    private void PublishScopes(PreparedScopes result) => UpdatePresentation(() =>
    {
        Waveform = result.Waveform;
        Vectorscope = result.Vectorscope;
        InvalidatePresentation();
    });
}
