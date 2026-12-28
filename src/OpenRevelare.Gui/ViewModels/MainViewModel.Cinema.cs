using System.ComponentModel;
using Avalonia.Media.Imaging;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private sealed record GalleryKey(WorkingFrame Source, RollFrame? Frame, RenderCacheKey Grade, string Paths);
    private GalleryKey? _galleryKey;
    private CancellationTokenSource? _galleryRender;
    private Task _galleryTask = Task.CompletedTask;
    internal Bitmap?[] CinemaLutPreviews { get; private set; } = [];

    private void ReplaceGallery(Bitmap?[] images)
    {
        var previous = CinemaLutPreviews;
        CinemaLutPreviews = images;
        try { OnPropertyChanged(nameof(CinemaLutPreviews)); }
        finally { foreach (var image in previous) image?.Dispose(); }
    }

    internal bool IsCinemaStockGalleryVisible { get; private set; } = true;

    internal void SetCinemaStockGalleryVisible(bool visible)
    {
        if (IsCinemaStockGalleryVisible == visible) return;
        IsCinemaStockGalleryVisible = visible;
        if (visible) ScheduleGallery();
        else PauseGallery();
    }

    private void PauseGallery()
    {
        if (_galleryRender is null) return;
        _galleryRender.Cancel();
        _galleryRender = null;
        _galleryKey = null; // the cancelled key never reached the screen
    }

    private void ClearGallery()
    {
        PauseGallery();
        _galleryKey = null;
        if (CinemaLutPreviews.Length != 0) ReplaceGallery([]);
    }

    internal async Task EnsureCinemaLutPreviewsForTestAsync()
    {
        ScheduleGallery();
        Task pending;
        do
        {
            pending = _galleryTask;
            await pending;
        } while (pending != _galleryTask);
    }

    private void ScheduleGallery()
    {
        if (_disposed || !IsCinemaDiWorkflow || !IsDevelopOpen || !HasImage ||
            _previewWorking is not { } source || _printLutPaths.Count < 2)
        {
            ClearGallery();
            return;
        }

        if (!IsCinemaStockGalleryVisible || _interacting || _suppressRender) return;

        // Keep the light grade, but compare stocks before any output trim or monitoring taps.
        var p = new CinemaDiBypassState(PreviewBypass.Lights, true, true).ApplyPreviewBypass(ForPreview(BuildParams()));
        p.PrintLutOutput = string.Empty;
        int custom = _printLutOutput != DefaultOutputForState() && CanEditPrintLutContract ? PrintLutIndex : -1;
        if (custom >= 0)
        {
            p.PrintLut = _printLutPaths[custom];
            p.PrintLutOutput = PrintLutOutputName;
        }
        var version = _colorPipelineVersion;
        var key = new GalleryKey(source, CurrentFrame, PreviewParametersKey.Render(p, version), string.Join(char.MinValue, _printLutPaths));
        if (_galleryKey == key) return;
        if (_galleryKey?.Source != source || _galleryKey.Paths != key.Paths) ClearGallery();
        _galleryRender?.Cancel();
        _galleryKey = key;
        _galleryRender = new CancellationTokenSource();
        _galleryTask = RenderGalleryAsync(source, p, version, _printLutPaths.Take(_printLutPaths.Count - 1).ToArray(), custom, _galleryRender);
    }

    private async Task RenderGalleryAsync(WorkingFrame source, FrameParams p, ColorPipelineVersion version,
        string[] paths, int custom, CancellationTokenSource generation)
    {
        var token = generation.Token;
        Bitmap?[] images = [];
        try
        {
            await Task.Delay(70, token);
            images = new Bitmap?[paths.Length];
            await Task.Run(() =>
            {
                var tile = source.WithPixels(Resample.ToLongEdge(source.Pixels, 160, allowUpscale: false));
                var grade = EffectiveFrameParameters.Resolve(
                    ThumbnailRenderer.ForSize(p, tile.Pixels.Width, tile.Pixels.Height), version);
                token.ThrowIfCancellationRequested();
                var film = Pipeline.PrepareFilm(tile, grade, version);
                string declared = p.PrintLutOutput;
                for (int i = 0; i < paths.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        grade.PrintLut = paths[i];
                        if (i != 0 && PrintLuts.Resolve(paths[i]) is null) continue;
                        grade.PrintLutOutput = i == 0 ? string.Empty : i == custom ? declared : PrefillOutput(paths[i], null).ToString();
                        images[i] = BuildFallbackBitmap(RenderStock(film, grade, version, ColorManagement));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                    {
                        System.Diagnostics.Debug.WriteLine($"LUT preview unavailable for {paths[i]}: {ex}");
                    }
                }
            }, token);
            if (_galleryRender != generation || token.IsCancellationRequested ||
                !IsCinemaStockGalleryVisible || _interacting || !ReferenceEquals(source, _previewWorking)) return;
            var completed = images;
            images = [];
            ReplaceGallery(completed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_galleryRender == generation)
            {
                _galleryKey = null;
                System.Diagnostics.Debug.WriteLine($"Stock gallery unavailable: {ex}");
            }
        }
        finally
        {
            foreach (var image in images) image?.Dispose();
            if (_galleryRender == generation) _galleryRender = null;
            generation.Dispose();
        }
    }

    // Same master/template contract as Pipeline.RenderSdrRendition. Both finishes
    // must leave the shared preparation intact for the next stock.
    internal static RenderedFrame RenderStock(PreparedFilmFrame film, FrameParams grade,
        ColorPipelineVersion version, IColorManagementEngine cmm)
    {
        var master = Pipeline.RenderPreparedFilm(film, grade, version, cmm);
        if (master.Encoding.Range != NumericRange.Extended ||
            (version == ColorPipelineVersion.DiV3 && grade.OutputIntent == OutputIntent.None)) return master;
        var template = Pipeline.RenderPreparedFilm(film, grade.SdrRendition(ColorSpaces.Srgb, version), version, cmm);
        return HdrGainMap.ColourMatchedSdrBase(template, master, ColorSpaces.Srgb);
    }

    private int _selectedDiNode = 1;
    private bool _skipLights, _skipFilm, _skipTrim, _skipAll;
    public int SelectedDiNode { get => _selectedDiNode; set => SetProperty(ref _selectedDiNode, Math.Clamp(value, 0, 3)); }
    internal CinemaDiBypassState DiStages => new(
        PrintExposureEv != 0 || PrintContrast != 0 || PrinterLightR != 0 || PrinterLightG != 0 || PrinterLightB != 0,
        HasPrintLut, Black != 0 || Shadows != 0 || Highlights != 0 || White != 0 || Saturation != 0 || HasDiCurveEdits);
    public bool CanBypassDiNode(DiNodeId node) => IsCinemaDiWorkflow && !IsFilmCalibrationOpen &&
        DiStages.IsStageBypassEligible(node, ObservationMode);
    public bool CanBypassAll => IsCinemaDiWorkflow && !IsFilmCalibrationOpen && DiStages.IsAnyBypassEligible(ObservationMode);
    public bool DiBypassNode01 { get => _skipLights; set => SetBypass(ref _skipLights, value && CanBypassDiNode(DiNodeId.PrinterLights)); }
    public bool DiBypassNode02 { get => _skipFilm; set => SetBypass(ref _skipFilm, value && CanBypassDiNode(DiNodeId.PrintFilm)); }
    public bool DiBypassNode03 { get => _skipTrim; set => SetBypass(ref _skipTrim, value && CanBypassDiNode(DiNodeId.OutputTrim)); }
    public bool DiBypassAll { get => _skipAll; set => SetBypass(ref _skipAll, value && CanBypassAll); }

    internal CinemaDiBypassState PreviewBypass => new(
        (_skipAll || _skipLights) && CanBypassDiNode(DiNodeId.PrinterLights),
        (_skipAll || _skipFilm) && CanBypassDiNode(DiNodeId.PrintFilm),
        (_skipAll || _skipTrim) && CanBypassDiNode(DiNodeId.OutputTrim));

    public string DiSignalStatusText => ObservationMode switch
    {
        PreviewObservationMode.Negative => Loc.T("负片监看未经过"),
        PreviewObservationMode.BeforeEdits => Loc.T("调整前"),
        PreviewObservationMode.CineonLog => DiStages.Lights && !PreviewBypass.Lights
            ? Loc.T("配光后 Cineon 灰片") : Loc.T("原始 Cineon 灰片"),
        _ when DiBypassAll => Loc.T("纯中性 · 已跳过全部处理"),
        _ => (HasPrintLut && !PreviewBypass.Film ? PrintLutNames[PrintLutIndex] : Loc.T("中性解析正像"))
            + (DiStages.Lights && !PreviewBypass.Lights ? " · " + Loc.T("配光") : "")
            + (DiStages.Trim && !PreviewBypass.Trim ? " · " + Loc.T("输出微调") : "")
            + (PreviewBypass != default ? " · " + Loc.T("已旁路") : "")
    };

    public void ToggleDiBypass(int node)
    {
        if (_skipAll || !CanBypassDiNode((DiNodeId)node)) return;
        switch (node)
        {
            case 1: DiBypassNode01 = !_skipLights; break;
            case 2: DiBypassNode02 = !_skipFilm; break;
            case 3: DiBypassNode03 = !_skipTrim; break;
        }
    }

    private void SetBypass(ref bool field, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value, name)) return;
        OnPropertyChanged(nameof(DiSignalStatusText));
        ScheduleRender(markEdit: false);
    }

    private void TrackDiSignal(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsCinemaDiWorkflow) or nameof(IsDevelopOpen) or nameof(HasImage)
            or nameof(PreviewImage) or nameof(PrintLutIndex) or nameof(PrintLutOutputIndex)) ScheduleGallery();
        if (e.PropertyName == nameof(CurrentFrame)) ClearGallery();
        bool reset = e.PropertyName is nameof(CurrentFrame) or nameof(RenderWorkflow) or nameof(ActiveWorkbenchView);
        if (!reset && e.PropertyName is not (nameof(ObservationMode) or nameof(HasNonNeutralDiPrintGrade)
            or nameof(HasPrintLut) or nameof(PrintLutIndex) or nameof(Black) or nameof(Shadows)
            or nameof(Highlights) or nameof(White) or nameof(Saturation) or nameof(HasDiCurveEdits))) return;
        // These changes already request a render. Never schedule another from a partial frame load.
        if (reset || !CanBypassDiNode(DiNodeId.PrinterLights)) SetProperty(ref _skipLights, false, nameof(DiBypassNode01));
        if (reset || !CanBypassDiNode(DiNodeId.PrintFilm)) SetProperty(ref _skipFilm, false, nameof(DiBypassNode02));
        if (reset || !CanBypassDiNode(DiNodeId.OutputTrim)) SetProperty(ref _skipTrim, false, nameof(DiBypassNode03));
        if (reset || !CanBypassAll) SetProperty(ref _skipAll, false, nameof(DiBypassAll));
        OnPropertyChanged(nameof(CanBypassAll));
        OnPropertyChanged(nameof(DiSignalStatusText));
    }
}
