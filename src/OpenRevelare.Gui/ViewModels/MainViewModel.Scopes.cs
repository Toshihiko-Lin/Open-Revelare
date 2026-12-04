using CommunityToolkit.Mvvm.ComponentModel;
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
                if (ShowHistogram && _previewRenderedFrame is { } frame)
                    Histogram = HistogramData.FromFrame(frame, CurrentTargetHeadroom);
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

    private void UpdateAnalysisScopes(PresentationScene? scene)
    {
        Waveform = (ShowWaveform || ShowScope) && _previewRenderedFrame is { } frame
            ? WaveformData.FromBuffer(frame.Pixels, includeLuma: ShowScope)
            : null;
        Vectorscope = ShowVectorscope && scene is not null ? VectorscopeData.FromScene(scene) : null;
    }
}
