using System.ComponentModel;
using Avalonia.Media.Imaging;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    public bool IsFilmPrint => IsCinemaDiWorkflow && _cinemaDiSettings.RenderBranch == CinemaDiRenderBranch.FilmPrint;
    public bool ShowLegacyDigitalNotice => IsCinemaDiWorkflow && !IsFilmPrint && _cinemaDiSettings.LegacyDigital;
    public void UpgradeLegacyDigitalToAces2()
    {
        if (!ShowLegacyDigitalNotice || CurrentFrame is not { } frame) return;
        CommitLiveParams(frame);
        CommitUndo();
        frame.Params.CinemaDiSettings.DigitalDrt = DigitalCinemaDrt.Aces2V1;
        frame.Params.CinemaDiSettings.LegacyDigital = false;
        LoadParams(frame.Params);
        InvalidatePositiveThumbnail(frame);
        MarkEdit();
        CommitUndo();
    }

    public CodeHistogram? PlacementBefore { get; private set; }
    public CodeHistogram? PlacementAfter { get; private set; }
    public string PlacementSummary { get; private set; } = "";

    public void RefreshPlacement()
    {
        if (!IsCinemaDiWorkflow || !_paramsLoaded) return;
        var p = ForPreview(BuildParams());
        if (CurrentFilm(p) is not { } film) return;
        var samples = CineonPlacement.Samples(film);
        PlacementBefore = CineonPlacement.Histogram(samples);
        PlacementAfter = CineonPlacement.Histogram(samples,p);
        static string Percentiles(CodeHistogram h) => string.Join(" / ",h.Percentiles.Select(v => $"{v:F1}"));
        PlacementSummary = $"P0.1 / 1 / 50 / 99 / 99.9\n{Percentiles(PlacementBefore)} →\n{Percentiles(PlacementAfter)}" +
            $"\n{Loc.T("超出范围")} {PlacementAfter.OutsideFraction:P2} · Δ1023 {1023-PlacementAfter.Percentiles[4]:F1}";
        OnPropertyChanged(nameof(PlacementBefore));
        OnPropertyChanged(nameof(PlacementAfter));
        OnPropertyChanged(nameof(PlacementSummary));
    }

    public void PlaceCinemaPatch((double X,double Y,double W,double H) rect, int aim)
    {
        if (!IsCinemaDiWorkflow || !_paramsLoaded) return;
        var p = ForPreview(BuildParams());
        if (CurrentFilm(p) is not { } film) return;
        var patch = CineonPlacement.Samples(film,rect);
        if (patch.Length == 0) { StatusText = Loc.T("有效像素不足，请选择更大的中性区域。"); return; }
        double ev;
        string diagnostics = "";
        if (aim == 0)
        {
            var match = CineonPlacement.AutoMatchMidGreyToPrint(p,patch,ColorManagement,frame:CineonPlacement.Samples(film));
            ev = match.Exposure;
            diagnostics = $" · ΔY {match.Residual:F5} · Δxy {match.ChromaticityShift:F5}";
            if (!match.CanApply)
            {
                StatusText = $"{Loc.T("请手动确认曝光")} {ev:+0.000;-0.000;0} EV{diagnostics}";
                return;
            }
        }
        else ev = CineonPlacement.PlacePatchAtCode(p,CineonPlacement.Histogram(patch,p).Percentiles[2],aim);
        if (ev is < -3 or > 3) { StatusText = Loc.T("超出范围") + $" {ev:F3} EV"; return; }
        CommitUndo();
        PrintExposureEv = ev;
        CommitUndo();
        RefreshPlacement();
        StatusText = $"ΔEV {ev-p.PrintExposureEv:+0.000;-0.000;0} · {Loc.T("超出范围")} {PlacementAfter?.Outside}{diagnostics}";
    }

    public CinemaDiRenderBranch CinemaBranch
    {
        get => _cinemaDiSettings.RenderBranch;
        set
        {
            if (!IsCinemaDiWorkflow || value == CinemaBranch || !Enum.IsDefined(value)) return;
            ChangeCinemaBranch(value);
        }
    }

    private CinemaDiModeSettings LiveCinemaSettings()
    {
        var copy = _cinemaDiSettings.Clone();
        if (IsModernWorkflow || IsDarkroomWorkflow) return copy;
        copy.PrintLut = _storedPrintLut;
        copy.PrintLutOutput = _storedPrintLutOutput;
        copy.PrintExposureEv = _printExposureEv;
        copy.PrinterLights = [.. _printerLights];
        copy.PrintContrast = _printContrast;
        if (IsFilmPrint) copy.PrintFinish = LiveFinish();
        else if (IsCinemaDiWorkflow) copy.Finish = LiveFinish();
        return copy;
    }

    private void ChangeCinemaBranch(CinemaDiRenderBranch branch, string? path = null,
        string? output = null, ExternalPrintContract? contract = null, ExternalCreativeLutContract? creative = null)
    {
        using var batch = BeginUiBatch();
        CancelLutImport();
        CommitLiveParams(CurrentFrame);
        CommitUndo();
        var settings = LiveCinemaSettings();
        settings.SwitchBranch(branch);
        if (branch == CinemaDiRenderBranch.FilmPrint && path == null && PrintLuts.Resolve(settings.PrintLut) == null)
        {
            StatusText = Loc.T("拷贝片不可用，请重新链接。");
            OnPropertyChanged(nameof(IsFilmPrint));
            return;
        }
        if (path != null && branch == CinemaDiRenderBranch.DigitalCinema)
        {
            settings.DigitalCreativeLut = path;
            settings.DigitalCreativeContract = creative;
            settings.DigitalCreativeLutStrength = 1;
        }
        else if (path != null)
        {
            settings.PrintLut = path;
            settings.PrintLutOutput = output ?? "";
            settings.ExternalContract = contract;
        }
        if (CurrentFrame is { } frame && _paramsLoaded)
        {
            frame.Params.CinemaDiSettings = settings;
            LoadParams(frame.Params);
            frame.RefreshText();
            InvalidatePositiveThumbnail(frame);
            MarkEdit();
            CommitUndo();
        }
        else
        {
            _cinemaDiSettings = settings;
            _storedPrintLut = settings.PrintLut;
            _storedPrintLutOutput = settings.PrintLutOutput;
            SyncPrintLut();
            NotifyDiControls();
        }
        NotifyProjectDependencies();
    }

    private static void CopyBranch(CinemaDiModeSettings source, CinemaDiModeSettings target)
    {
        target.SwitchBranch(source.RenderBranch);
        if (source.RenderBranch == CinemaDiRenderBranch.DigitalCinema)
        {
            target.DigitalDrt = source.DigitalDrt;
            target.LegacyDigital = source.LegacyDigital;
            target.DigitalCreativeLut = source.DigitalCreativeLut;
            target.DigitalCreativeLutStrength = source.DigitalCreativeLutStrength;
            target.DigitalCreativeContract = source.DigitalCreativeContract;
            return;
        }
        target.PrintLut = source.PrintLut;
        target.PrintLutOutput = source.PrintLutOutput;
        target.ExternalContract = source.ExternalContract;
    }

    private readonly CinemaGalleryCoordinator _cinemaGallery;
    // The last scheduled task remains observable by the gallery lifecycle tests.
    private Task _galleryTask = Task.CompletedTask;
    internal CinemaStock[] CinemaStocks
    {
        get
        {
            var cards = new List<CinemaStock>();
            if (IsFilmPrint)
            {
                for (int i = 1; i < _printLutPaths.Count - 1; i++)
                    cards.Add(Card(_printLutPaths[i], i, PrintLutNames[i]));
            }
            else
            {
                cards.Add(new("", 0, ShowLegacyDigitalNotice ? Loc.T("无（纯 Classic）") : Loc.T("无（纯 ACES 2）"), LutAvailability.Ready));
                foreach (string path in _dropIns.Append(_cinemaDiSettings.DigitalCreativeLut)
                    .Where(p => p.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase))
                    cards.Add(Card(path, cards.Count, PrintLutMetadata.Read(path).Title));
            }
            return cards.ToArray();
        }
    }

    private CinemaStock Card(string path, int index, string name)
    {
        if (PrintLuts.IsBuiltin(path)) return new(path, index, name, LutAvailability.Ready);
        var probe = PrintLutMetadata.Read(path);
        var state = PrintLutMetadata.EvaluateLutAvailability(probe, RenderWorkflowMode.CinemaDi, CinemaBranch, HdrEnabled);
        if (state.IsAvailable && path == ActiveCinemaLut)
        {
            if (!IsFilmPrint && _cinemaDiSettings.DigitalCreativeContract is { } look)
                state = CreativeBypassed ? PrintLutMetadata.EvaluateLutAvailability(
                    probe with { InputEncoding = Enum.Parse<LutInputEncoding>(look.Input) },
                    RenderWorkflowMode.CinemaDi, CinemaBranch, HdrEnabled) : LutAvailability.Ready;
            if (IsFilmPrint && _cinemaDiSettings.ExternalContract is { } print &&
                (HdrEnabled || print.Output != "Rec2020Pq" || print.DeriveSdr)) state = LutAvailability.Ready;
        }
        return new(path, index, name, state);
    }

    internal string ActiveCinemaLut => IsFilmPrint ? _storedPrintLut : _cinemaDiSettings.DigitalCreativeLut;

    internal void SelectCinemaCard(CinemaStock stock)
    {
        if (!stock.Availability.IsAvailable || !IsCinemaDiWorkflow) return;
        if (IsFilmPrint) PrintLutIndex = stock.PickerIndex;
        else if (stock.Path.Length != 0) SelectStock(stock.Path, CurrentFrame?.FrameId, creative: true);
        else if (HasCreativeLook) ChangeCinemaBranch(CinemaDiRenderBranch.DigitalCinema, "");
    }

    public bool HasCreativeLook => IsCinemaDiWorkflow && !IsFilmPrint && _cinemaDiSettings.DigitalCreativeContract != null;
    public bool CreativeBypassed => _cinemaDiSettings.DigitalCreativeContract?.AppliesTo(HdrEnabled) == false;
    public bool ShowCreativeStrength => HasCreativeLook && !CreativeBypassed && !HasLutImport;
    public double DigitalCreativeLutStrength
    {
        get => _cinemaDiSettings.DigitalCreativeLutStrength;
        set
        {
            if (!HasCreativeLook || !double.IsFinite(value) || DigitalCreativeLutStrength == value) return;
            _cinemaDiSettings.DigitalCreativeLutStrength = Math.Clamp(value, 0, 1);
            OnPropertyChanged();
            OnPropertyChanged(nameof(DiSignalStatusText));
            ScheduleRender(singleFrameEdit: true);
        }
    }

    private void NotifyCreativeLook()
    {
        OnPropertyChanged(nameof(ShowCreativeStrength));
        OnPropertyChanged(nameof(DigitalCreativeLutStrength));
        OnPropertyChanged(nameof(DiSignalStatusText));
        OnPropertyChanged(nameof(CinemaStocks));
    }

    internal string ImagingStatus
    {
        get
        {
            string engine = _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1 ? "ACES 2" : Loc.T("Classic（旧版）");
            if (!IsFilmPrint && !HasCreativeLook) return engine;
            if (!IsFilmPrint && CreativeBypassed) return engine + " · " + Loc.T("LUT 不适用于当前模式");
            if (ActiveCinemaLut.Length == 0) return Loc.T("拷贝片不可用，请重新链接。");
            var probe = PrintLutMetadata.Read(ActiveCinemaLut);
            bool current = IsFilmPrint
                ? PrintLuts.IsCurrent(ActiveCinemaLut) && PrintLuts.Resolve(ActiveCinemaLut) is { } stock
                    && (_cinemaDiSettings.ExternalContract is not { } print || stock.FileSha256 == print.FileSha256)
                : PrintLuts.IsCreativeCurrent(ActiveCinemaLut, _cinemaDiSettings.DigitalCreativeContract);
            if (probe.Status != LutProbeStatus.Valid || !current)
                return Loc.T("LUT 不可用，请重新链接。");
            if (!IsFilmPrint) return engine + " · " + (DigitalCreativeLutStrength == 0 ? Loc.T("已旁路") : probe.Title);
            string name = HasPrintLut ? PrintLutNames[PrintLutIndex] : probe.Title;
            return name.StartsWith("Rec709 ", StringComparison.Ordinal) ? name[7..] : name;
        }
    }

    internal Bitmap?[] CinemaLutPreviews => _cinemaGallery.Previews;
    internal bool IsCinemaStockGalleryVisible => _cinemaGallery.IsVisible;

    internal void SetCinemaStockGalleryVisible(bool visible)
    {
        if (IsCinemaStockGalleryVisible == visible) return;
        _cinemaGallery.SetVisible(visible);
        if (visible) ScheduleGallery();
    }

    private void PauseGallery() => _cinemaGallery.Pause();
    private void ClearGallery() => _cinemaGallery.Clear();

    internal Task EnsureCinemaLutPreviewsForTestAsync()
    {
        ScheduleGallery();
        return _cinemaGallery.EnsureForTestAsync();
    }

    private void ScheduleGallery()
    {
        if (_disposed || !IsCinemaDiWorkflow || HasLutImport || !IsDevelopOpen || !HasImage ||
            _previewWorking is not { } source || _printLutPaths.Count < 2)
        {
            ClearGallery();
            return;
        }

        if (!IsCinemaStockGalleryVisible || _interacting || _suppressRender) return;

        // Keep the light grade, but compare stocks before any output trim or monitoring taps.
        var p = new CinemaDiBypassState(PreviewBypass.Lights, true).ApplyPreviewBypass(ForPreview(BuildParams()));
        _cinemaGallery.Schedule(source, CurrentFrame, p, _colorPipelineVersion, CinemaStocks);
        _galleryTask = _cinemaGallery.CurrentTask;
    }

    internal static RenderedFrame RenderStock(PreparedFilmFrame film, FrameParams grade,
        ColorPipelineVersion version, IColorManagementEngine cmm) =>
        CinemaGalleryCoordinator.RenderStock(film, grade, version, cmm);

    private int _selectedDiNode = 1;
    private bool _skipLights, _skipTrim, _skipAll;
    public int SelectedDiNode { get => _selectedDiNode; set => SetProperty(ref _selectedDiNode, Math.Clamp(value, 0, 3)); }
    internal CinemaDiBypassState DiStages => new(
        PrintExposureEv != 0 || PrintContrast != 0 || PrinterLightR != 0 || PrinterLightG != 0 || PrinterLightB != 0,
        Black != 0 || Shadows != 0 || Highlights != 0 || White != 0 || Saturation != 0 || HasDiCurveEdits);
    public bool CanBypassDiNode(DiNodeId node) => IsCinemaDiWorkflow && !IsFilmCalibrationOpen &&
        DiStages.IsStageBypassEligible(node, ObservationMode);
    public bool CanBypassAll => IsCinemaDiWorkflow && !IsFilmCalibrationOpen && DiStages.IsAnyBypassEligible(ObservationMode);
    public bool DiBypassNode01 { get => _skipLights; set => SetBypass(ref _skipLights, value && CanBypassDiNode(DiNodeId.PrinterLights)); }
    public bool DiBypassNode03 { get => _skipTrim; set => SetBypass(ref _skipTrim, value && CanBypassDiNode(DiNodeId.OutputTrim)); }
    public bool DiBypassAll { get => _skipAll; set => SetBypass(ref _skipAll, value && CanBypassAll); }

    internal CinemaDiBypassState PreviewBypass => new(
        (_skipAll || _skipLights) && CanBypassDiNode(DiNodeId.PrinterLights),
        (_skipAll || _skipTrim) && CanBypassDiNode(DiNodeId.OutputTrim));

    public string DiSignalStatusText => ObservationMode switch
    {
        PreviewObservationMode.Negative => Loc.T("负片监看未经过"),
        PreviewObservationMode.BeforeEdits => Loc.T("调整前"),
        PreviewObservationMode.CineonLog => DiStages.Lights && !PreviewBypass.Lights
            ? Loc.T("配光后 Cineon 灰片") : Loc.T("原始 Cineon 灰片"),
        _ => (IsFilmPrint && HasPrintLut ? PrintLutNames[PrintLutIndex] : Loc.T("现代数字电影"))
            + (IsFilmPrint ? " · " + (PrintStockCatalog.Find(_storedPrintLut) != null ? Loc.T("配对 HDR")
                : _printLutOutput == LutOutputEncoding.Rec2020Pq ? (HdrEnabled ? Loc.T("原生 HDR")
                    : _cinemaDiSettings.ExternalContract?.DeriveSdr == true ? Loc.T("派生 SDR") : Loc.T("旧版 SDR 替代"))
                : HdrEnabled ? Loc.T("SDR 印片 + HDR 肩部") : "SDR")
                : _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1 ? " · ACES 2" : "")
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
            or nameof(PreviewImage) or nameof(PrintLutIndex) or nameof(PrintLutOutputIndex) or nameof(CinemaStocks)) ScheduleGallery();
        if (e.PropertyName == nameof(CurrentFrame)) ClearGallery();
        bool reset = e.PropertyName is nameof(CurrentFrame) or nameof(RenderWorkflow) or nameof(ActiveWorkbenchView);
        if (!reset && e.PropertyName is not (nameof(ObservationMode) or nameof(HasNonNeutralDiPrintGrade)
            or nameof(HasPrintLut) or nameof(PrintLutIndex) or nameof(Black) or nameof(Shadows)
            or nameof(Highlights) or nameof(White) or nameof(Saturation) or nameof(HasDiCurveEdits))) return;
        // These changes already request a render. Never schedule another from a partial frame load.
        if (reset || !CanBypassDiNode(DiNodeId.PrinterLights)) SetProperty(ref _skipLights, false, nameof(DiBypassNode01));
        if (reset || !CanBypassDiNode(DiNodeId.OutputTrim)) SetProperty(ref _skipTrim, false, nameof(DiBypassNode03));
        if (reset || !CanBypassAll) SetProperty(ref _skipAll, false, nameof(DiBypassAll));
        OnPropertyChanged(nameof(CanBypassAll));
        OnPropertyChanged(nameof(DiSignalStatusText));
    }
}
