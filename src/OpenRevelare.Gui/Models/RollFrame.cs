using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Models;

/// <summary>
/// One frame of a roll: its source file, its full per-frame <see cref="FrameParams"/>
/// snapshot (calibration + adjustments + geometry + curves), and a small processed
/// thumbnail for the film strip. Decoded image buffers are NOT held here — only the
/// current frame keeps full/preview buffers in memory (see MainViewModel), so a long
/// roll of 64 MP scans does not exhaust RAM.
///
/// A <see cref="IsVirtual"/> frame shares another frame's source <see cref="Path"/>
/// but carries its own params — an alternate look on the same scan (port of Python's
/// FrameEntry virtual copies).
/// </summary>
public sealed partial class RollFrame : ObservableObject
{
    public Guid FrameId { get; } = Guid.NewGuid();
    public string PhysicalFrameId { get; set; }
    public bool HasFrameOverride => Params.CalibrationOverride is not null;
    public void NotifyCalibrationStateChanged()
    {
        OnPropertyChanged(nameof(HasFrameOverride));
        OnPropertyChanged(nameof(HasCalibration));
        OnPropertyChanged(nameof(IsUntouched));
        OnPropertyChanged(nameof(IsCalibrationOnly));
    }
    public string Path { get; }
    public string? SourceFingerprint { get; set; }
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>True when this entry is a virtual copy (shares another frame's source file).</summary>
    public bool IsVirtual { get; }

    /// <summary>Film-strip caption: the file name, marked when this is a virtual copy.</summary>
    [ObservableProperty] private string _timelineNumber = "";
    public string StockBadge
    {
        get
        {
            if (Params.RenderWorkflow == RenderWorkflowMode.CinemaDi &&
                Params.CinemaDiSettings.RenderBranch == CinemaDiRenderBranch.DigitalCinema) return Loc.T("现代数字电影");
            string stock = System.IO.Path.GetFileNameWithoutExtension(Params.PrintLut) ?? "";
            var number = System.Text.RegularExpressions.Regex.Match(stock, "[0-9]{4}");
            return number.Success ? number.Value : stock.Length == 0 ? Loc.T("中性") : stock;
        }
    }

    public string Label => IsVirtual ? FileName + Loc.T(" · 副本") : FileName;

    /// <summary>Re-resolve <see cref="Label"/> after a language switch — the 副本 marker is the
    /// only translated part of it, and it sits in the film strip for as long as the roll is open.
    /// Driven from MainViewModel, which is what owns the frames.</summary>
    public void RefreshText()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(StockBadge));
    }

    /// <summary>Per-frame parameters — the single source of truth for this frame's edit.</summary>
    private FrameParams _params = new();
    public FrameParams Params
    {
        get => _params;
        set
        {
            if (ReferenceEquals(_params, value)) return;
            _params = value;
            OnPropertyChanged(nameof(StockBadge));
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFrameOverride));
            OnPropertyChanged(nameof(HasCalibration));
            OnPropertyChanged(nameof(HasSceneEdits));
            OnPropertyChanged(nameof(HasEdits));
            OnPropertyChanged(nameof(IsUntouched));
            OnPropertyChanged(nameof(IsCalibrationOnly));
            OnPropertyChanged(nameof(IsFinished));
        }
    }

    /// <summary>Compact film-strip state derived from the stored edit snapshot.</summary>
    public bool HasCalibration =>
        Params.DMinPerChannel.Any(v => Math.Abs(v) > 1e-6)
        || Params.DMaxPerChannel.Any(v => Math.Abs(v - 2.0) > 1e-6);

    public bool HasSceneEdits =>
        Params.WbGains.Any(v => Math.Abs(v - 1.0) > 1e-6)
        || Math.Abs(Params.PrintContrast) > 1e-6 || Math.Abs(Params.Vibrance) > 1e-6 || Params.HasColorBalance
        || Math.Abs(Params.PrintExposureEv) > 1e-6
        || Params.PrinterLights.Any(v => Math.Abs(v) > 1e-6)
        || Math.Abs(Params.ExposureEv) > 1e-6
        || Math.Abs(Params.Contrast) > 1e-6
        || HasFinish(Params.ModernSettings.Finish) || HasFinish(Params.CinemaDiSettings.Finish)
        || Params.CinemaDiSettings.PrintFinish is { } trim && HasFinish(trim)
        || (Params.RenderWorkflow == RenderWorkflowMode.Darkroom && HasDarkroomEdits(Params.DarkroomSettings));

    public bool HasEdits => Params.RenderWorkflow == RenderWorkflowMode.Darkroom && !Params.IsPositiveFilm
        ? HasDarkroomEdits(Params.DarkroomSettings) : HasSceneEdits;

    private bool HasDarkroomEdits(DarkroomModeSettings paper) =>
        DarkroomPaperCatalog.ResolvePaperId(paper.PaperStock, Params.Monochrome) != DarkroomPaperCatalog.ResolvePaperId(null, Params.Monochrome)
        || paper.EnlargerLogExposure.Any(v => v != 0) || paper.PaperBorderPercent != DarkroomModeSettings.DefaultPaperBorderPercent
        || paper.PaperPreflash > 0 || paper.PaperSurfaceMatte > 0
        || paper.PaperGrade != 2 || !string.IsNullOrEmpty(paper.BwToning) || HasFinish(paper.Finish);

    private static bool HasFinish(FinishAdjustments finish) =>
        Math.Abs(finish.BlackPoint) > 1e-6 || Math.Abs(finish.WhitePoint - 1) > 1e-6
        || Math.Abs(finish.Highlights) > 1e-6 || Math.Abs(finish.Shadows) > 1e-6
        || Math.Abs(finish.Saturation) > 1e-6
        || finish.CurvePointsM.Count + finish.CurvePointsR.Count + finish.CurvePointsG.Count + finish.CurvePointsB.Count > 0;

    public bool IsSourceMissing => !File.Exists(Path);
    public bool IsUntouched => !IsSourceMissing && !HasCalibration && !HasSceneEdits;
    public bool IsCalibrationOnly => !IsSourceMissing && HasCalibration && !HasSceneEdits;
    public bool IsFinished => !IsSourceMissing && HasSceneEdits;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    private Bitmap? _thumbnail;

    [ObservableProperty] private Bitmap? _negativeThumbnail;

    // Runtime identities of the two independently replaceable film-strip bitmaps.
    internal string? PositiveThumbnailKey { get; set; }
    internal string? NegativeThumbnailKey { get; set; }

    /// <summary>
    /// No thumbnail yet — this frame is in the roll but has not been decoded.
    ///
    /// The film strip binds a placeholder to this. Every frame of an import is listed the moment
    /// the roll is opened (so a frame can be selected, and roll-wide operations reach all of them,
    /// before the decode queue gets to it), and without a visible pending state that reads as
    /// "everything imported" while the strip sits empty.
    /// </summary>
    public bool IsPending => Thumbnail is null;

    [ObservableProperty] private bool _isInCarrier;
    [ObservableProperty] private bool _isSelected;   // ticked in the film strip → paste target

    public RollFrame(string path, bool isVirtual = false, string? physicalFrameId = null)
    {
        PhysicalFrameId = physicalFrameId ?? Guid.NewGuid().ToString("N");
        Path = path;
        IsVirtual = isVirtual;
    }

    /// <summary>
    /// Make a virtual copy of <paramref name="parent"/>: every parameter of both stages, the
    /// geometry and the crop included.
    ///
    /// The Stage-2 scene used to be reset on the copy (the Python build's FilmBase-inherited /
    /// SceneBase-reset split). In practice a copy is made to VARY a finished frame — the other
    /// half of a half-frame scan, an alternative crop, a second grade — and starting it from a
    /// flat scene meant re-doing the whole Display stage first.
    /// </summary>
    public static RollFrame MakeVirtualCopy(RollFrame parent)
        // Thumbnail left null so the strip renders it from this copy's own params.
        => new(parent.Path, isVirtual: true, physicalFrameId: parent.PhysicalFrameId)
        { Params = parent.Params.Clone(), SourceFingerprint = parent.SourceFingerprint };

    /// <summary>Reset every Stage-2 (SceneBase) field of <paramref name="p"/> to its neutral default.</summary>
    public static void ResetScene(FrameParams p) => OpenRevelare.Application.StripReconciler.ResetScene(p);
}
