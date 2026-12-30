using System.Text.Json.Serialization;

namespace OpenRevelare.Core;

public static class RenderWorkflowModes
{
    public static bool TryParseProject(string? text, out RenderWorkflowMode mode)
    {
        mode = text switch
        {
            "modern" or "native" or "standard" => RenderWorkflowMode.Modern,
            "cinema_di" => RenderWorkflowMode.CinemaDi,
            "darkroom" => RenderWorkflowMode.Darkroom,
            _ => (RenderWorkflowMode)(-1),
        };
        return Enum.IsDefined(mode);
    }

    public static string ToProjectString(RenderWorkflowMode mode) => mode switch
    {
        RenderWorkflowMode.Modern => "modern",
        RenderWorkflowMode.CinemaDi => "cinema_di",
        RenderWorkflowMode.Darkroom => "darkroom",
        _ => throw new InvalidDataException("Invalid render_workflow."),
    };

    public static bool TryParseCli(string? text, out RenderWorkflowMode mode)
    {
        string? key = text?.ToLowerInvariant();
        return TryParseProject(key is "di" or "cinema-di" or "cinemadi" ? "cinema_di" : key, out mode);
    }
}

internal static class WorkflowValidation
{
    internal static void Scalar(double value, string name, double min = double.MinValue, double max = double.MaxValue)
    {
        if (!double.IsFinite(value)) throw new ArgumentException("Expected a finite value.", name);
        if (value < min || value > max) throw new ArgumentOutOfRangeException(name);
    }

    internal static void Triple(double[] values, string name)
    {
        if (values is not { Length: 3 } || !values.All(double.IsFinite))
            throw new ArgumentException("Expected three finite values.", name);
    }
}

public sealed class FinishAdjustments
{
    public double BlackPoint { get; set; }
    public double WhitePoint { get; set; } = 1;
    public double Highlights { get; set; }
    public double Shadows { get; set; }
    public double Saturation { get; set; }
    // Per-zone [warmth, tint], normalized to [-1, 1].
    public double[] ColorBalanceShadows { get; set; } = [0, 0];
    public double[] ColorBalanceMidtones { get; set; } = [0, 0];
    public double[] ColorBalanceHighlights { get; set; } = [0, 0];
    public List<(double X, double Y)> CurvePointsM { get; set; } = [];
    public List<(double X, double Y)> CurvePointsR { get; set; } = [];
    public List<(double X, double Y)> CurvePointsG { get; set; } = [];
    public List<(double X, double Y)> CurvePointsB { get; set; } = [];
    public bool CurvePreserveHue { get; set; } = true;
    public bool CurveHasEndpoints { get; set; }

    [JsonIgnore]
    public bool HasColorBalance => ModernModeSettings.HasShift(ColorBalanceShadows) ||
        ModernModeSettings.HasShift(ColorBalanceMidtones) || ModernModeSettings.HasShift(ColorBalanceHighlights);

    [JsonIgnore]
    public bool IsNeutral => BlackPoint == 0 && WhitePoint == 1 && Highlights == 0 && Shadows == 0 &&
        Saturation == 0 && !HasColorBalance && CurvePointsM.Count + CurvePointsR.Count + CurvePointsG.Count + CurvePointsB.Count == 0;

    public FinishAdjustments Clone() => new()
    {
        BlackPoint = BlackPoint, WhitePoint = WhitePoint, Highlights = Highlights, Shadows = Shadows,
        Saturation = Saturation, CurvePreserveHue = CurvePreserveHue, CurveHasEndpoints = CurveHasEndpoints,
        ColorBalanceShadows = [.. ColorBalanceShadows], ColorBalanceMidtones = [.. ColorBalanceMidtones],
        ColorBalanceHighlights = [.. ColorBalanceHighlights],
        CurvePointsM = [.. CurvePointsM], CurvePointsR = [.. CurvePointsR],
        CurvePointsG = [.. CurvePointsG], CurvePointsB = [.. CurvePointsB],
    };

    internal void ClearChannelCurves()
    {
        CurvePointsR.Clear();
        CurvePointsG.Clear();
        CurvePointsB.Clear();
    }

    public void ResetColorBalance()
    {
        ColorBalanceShadows = [0, 0];
        ColorBalanceMidtones = [0, 0];
        ColorBalanceHighlights = [0, 0];
    }

    public void Reset()
    {
        BlackPoint = Highlights = Shadows = Saturation = 0;
        WhitePoint = 1;
        ResetColorBalance();
        CurvePointsM.Clear();
        ClearChannelCurves();
        CurvePreserveHue = true;
        CurveHasEndpoints = false;
    }

    public void Validate()
    {
        WorkflowValidation.Scalar(BlackPoint, nameof(BlackPoint));
        WorkflowValidation.Scalar(WhitePoint, nameof(WhitePoint));
        WorkflowValidation.Scalar(Highlights, nameof(Highlights));
        WorkflowValidation.Scalar(Shadows, nameof(Shadows));
        WorkflowValidation.Scalar(Saturation, nameof(Saturation));
        CheckBalance(ColorBalanceShadows, nameof(ColorBalanceShadows));
        CheckBalance(ColorBalanceMidtones, nameof(ColorBalanceMidtones));
        CheckBalance(ColorBalanceHighlights, nameof(ColorBalanceHighlights));
        foreach (var curve in new[] { CurvePointsM, CurvePointsR, CurvePointsG, CurvePointsB })
            if (curve is null || curve.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                throw new ArgumentException("Expected finite curve coordinates.");

        static void CheckBalance(double[] pair, string name)
        {
            if (pair is not { Length: 2 }) throw new ArgumentException("Expected warmth and tint.", name);
            WorkflowValidation.Scalar(pair[0], name, -1, 1);
            WorkflowValidation.Scalar(pair[1], name, -1, 1);
        }
    }
}

public sealed class ModernModeSettings
{
    public double[] WbGains { get; set; } = [1, 1, 1];
    public double ExposureEv { get; set; }
    public double Contrast { get; set; }
    public double Vibrance { get; set; }
    // Per-zone [warmth, tint], normalized to [-1, 1].
    public double[] ColorBalanceShadows { get; set; } = [0, 0];
    public double[] ColorBalanceMidtones { get; set; } = [0, 0];
    public double[] ColorBalanceHighlights { get; set; } = [0, 0];

    [JsonIgnore]
    public bool HasColorBalance => HasShift(ColorBalanceShadows) || HasShift(ColorBalanceMidtones) || HasShift(ColorBalanceHighlights);

    public static bool HasShift(double[] pair) => pair is [var warmth, var tint] &&
        ((double.IsFinite(warmth) && warmth != 0) || (double.IsFinite(tint) && tint != 0));

    public void ResetColorBalance()
    {
        ColorBalanceShadows = [0, 0];
        ColorBalanceMidtones = [0, 0];
        ColorBalanceHighlights = [0, 0];
    }

    public FinishAdjustments Finish { get; set; } = new();

    public ModernModeSettings Clone() => new()
    {
        WbGains = [.. WbGains], ExposureEv = ExposureEv, Contrast = Contrast,
        Vibrance = Vibrance, Finish = Finish.Clone(),
        ColorBalanceShadows = [.. ColorBalanceShadows],
        ColorBalanceMidtones = [.. ColorBalanceMidtones],
        ColorBalanceHighlights = [.. ColorBalanceHighlights],
    };

    public void Validate()
    {
        WorkflowValidation.Triple(WbGains, nameof(WbGains));
        WorkflowValidation.Scalar(ExposureEv, nameof(ExposureEv));
        WorkflowValidation.Scalar(Contrast, nameof(Contrast));
        WorkflowValidation.Scalar(Vibrance, nameof(Vibrance), -1, 1);
        ValidateColorBalance();
        ArgumentNullException.ThrowIfNull(Finish);
        Finish.Validate();
    }

    internal void ValidateColorBalance()
    {
        static void Check(double[] pair, string name)
        {
            if (pair is not { Length: 2 }) throw new ArgumentException("Expected warmth and tint.", name);
            WorkflowValidation.Scalar(pair[0], name, -1, 1);
            WorkflowValidation.Scalar(pair[1], name, -1, 1);
        }
        Check(ColorBalanceShadows, nameof(ColorBalanceShadows));
        Check(ColorBalanceMidtones, nameof(ColorBalanceMidtones));
        Check(ColorBalanceHighlights, nameof(ColorBalanceHighlights));
    }
}

public enum CinemaDiRenderBranch { DigitalCinema, FilmPrint }
public enum DigitalCinemaDrt { ClassicV1, Aces2V1 }
public enum Aces2ReferenceMode { ModernDisplay, CinemaReference }
public enum DarkroomBlackPointMode { PaperProof, DisplayBalanced }

public sealed class CinemaDiModeSettings
{
    public const string DefaultStock = "or.vision2383.d65";
    private CinemaDiRenderBranch _branch;
    private bool _explicitBranch;
    public CinemaDiRenderBranch RenderBranch
    {
        get => _branch;
        set { _branch = value; _explicitBranch = true; }
    }

    // Only callers of the pre-v7 flat API select a stock by assigning a path.
    // An explicit branch always wins, even if the path is assigned afterwards.
    internal void SetLegacyPath(string path)
    {
        PrintLut = path;
        if (!_explicitBranch)
            _branch = string.IsNullOrWhiteSpace(path) ? CinemaDiRenderBranch.DigitalCinema : CinemaDiRenderBranch.FilmPrint;
    }

    public DigitalCinemaDrt DigitalDrt { get; set; } = DigitalCinemaDrt.Aces2V1;
    public Aces2ReferenceMode Aces2Reference { get; set; } = Aces2ReferenceMode.ModernDisplay;
    public string SceneAdapter => NegativeSceneAdapter.Id;
    public FinishAdjustments? PrintFinish { get; set; }
    public bool DigitalInitialized { get; set; } = true;
    public bool LegacyDigital { get; set; }
    public ExternalPrintContract? ExternalContract { get; set; }
    public string DigitalCreativeLut { get; set; } = "";
    public double DigitalCreativeLutStrength { get; set; } = 1;
    public ExternalCreativeLutContract? DigitalCreativeContract { get; set; }

    [JsonIgnore]
    public FinishAdjustments ActiveFinish => RenderBranch == CinemaDiRenderBranch.FilmPrint
        ? PrintFinish ?? Finish : Finish;

    public void SwitchBranch(CinemaDiRenderBranch branch)
    {
        if (!Enum.IsDefined(branch)) throw new ArgumentOutOfRangeException(nameof(branch));
        if (branch == CinemaDiRenderBranch.FilmPrint)
        {
            PrintFinish ??= Finish.Clone();
            if (string.IsNullOrWhiteSpace(PrintLut))
            {
                PrintLut = DefaultStock;
                PrintLutOutput = "";
                ExternalContract = null;
            }
        }
        else if (!DigitalInitialized)
        {
            Finish = ActiveFinish.Clone();
            DigitalDrt = DigitalCinemaDrt.Aces2V1;
            DigitalInitialized = true;
        }
        RenderBranch = branch;
    }

    internal void MigrateLegacy(bool preserveLegacyDigital = true)
    {
        bool print = !string.IsNullOrWhiteSpace(PrintLut);
        RenderBranch = print ? CinemaDiRenderBranch.FilmPrint : CinemaDiRenderBranch.DigitalCinema;
        DigitalDrt = preserveLegacyDigital ? DigitalCinemaDrt.ClassicV1 : DigitalCinemaDrt.Aces2V1;
        DigitalInitialized = !print;
        LegacyDigital = preserveLegacyDigital && !print;
        DigitalCreativeLut = "";
        DigitalCreativeLutStrength = 1;
        DigitalCreativeContract = null;
        PrintFinish = print ? Finish.Clone() : null;
        ExternalContract = null;
    }

    public double PrintExposureEv { get; set; }
    public double[] PrinterLights { get; set; } = [0, 0, 0];
    public double PrintContrast { get; set; }
    public string PrintLut { get; set; } = "";
    public string PrintLutOutput { get; set; } = "";
    public FinishAdjustments Finish { get; set; } = new();

    public CinemaDiModeSettings Clone() => new()
    {
        DigitalCreativeLut = DigitalCreativeLut, DigitalCreativeLutStrength = DigitalCreativeLutStrength,
        DigitalCreativeContract = DigitalCreativeContract,
        _branch = _branch, _explicitBranch = _explicitBranch,
        DigitalDrt = DigitalDrt, Aces2Reference = Aces2Reference, PrintFinish = PrintFinish?.Clone(),
        DigitalInitialized = DigitalInitialized, LegacyDigital = LegacyDigital, ExternalContract = ExternalContract,
        PrintExposureEv = PrintExposureEv, PrinterLights = [.. PrinterLights], PrintContrast = PrintContrast,
        PrintLut = PrintLut, PrintLutOutput = PrintLutOutput, Finish = Finish.Clone(),
    };

    public void Validate()
    {
        if (!Enum.IsDefined(RenderBranch) || !Enum.IsDefined(DigitalDrt) || !Enum.IsDefined(Aces2Reference))
            throw new ArgumentException("Invalid Cinema DI branch or DRT.");
        PrintFinish?.Validate();
        ExternalContract?.Validate(PrintLut, PrintLutOutput);
        WorkflowValidation.Scalar(DigitalCreativeLutStrength, nameof(DigitalCreativeLutStrength), 0, 1);
        if (DigitalCreativeLut == null || DigitalCreativeLut.Length > 0 && DigitalCreativeContract == null)
            throw new InvalidDataException("Missing creative LUT path or contract.");
        DigitalCreativeContract?.Validate(DigitalCreativeLut);
        WorkflowValidation.Triple(PrinterLights, nameof(PrinterLights));
        WorkflowValidation.Scalar(PrintExposureEv, nameof(PrintExposureEv));
        WorkflowValidation.Scalar(PrintContrast, nameof(PrintContrast), -1, 1);
        ArgumentNullException.ThrowIfNull(Finish);
        Finish.Validate();
    }
}

public sealed class DarkroomModeSettings
{
    public static DarkroomModeSettings ForNewRoll() => new() { BlackPointMode = DarkroomBlackPointMode.DisplayBalanced };

    public DarkroomBlackPointMode BlackPointMode { get; set; }
    public double PrePaperContrast { get; set; } = 1;

    public string PaperStock { get; set; } = "";
    public const int DefaultPaperBorderPercent = 3;
    public int PaperBorderPercent { get; set; } = DefaultPaperBorderPercent;
    public double PaperSurfaceMatte { get; set; }
    public double PaperGrade { get; set; } = 2;
    public double PaperPreflash { get; set; }
    public double[] EnlargerLogExposure { get; set; } = [0, 0, 0];
    public string BwToning { get; set; } = "";
    public FinishAdjustments Finish { get; set; } = new();

    public DarkroomModeSettings Clone() => new()
    {
        BlackPointMode = BlackPointMode, PrePaperContrast = PrePaperContrast,
        PaperBorderPercent = PaperBorderPercent, PaperStock = PaperStock, PaperSurfaceMatte = PaperSurfaceMatte, PaperGrade = PaperGrade,
        PaperPreflash = PaperPreflash, EnlargerLogExposure = [.. EnlargerLogExposure],
        BwToning = BwToning, Finish = Finish.Clone(),
    };

    public void Validate()
    {
        if (!Enum.IsDefined(BlackPointMode)) throw new ArgumentOutOfRangeException(nameof(BlackPointMode));
        WorkflowValidation.Scalar(PrePaperContrast, nameof(PrePaperContrast), .5, 3);
        WorkflowValidation.Triple(EnlargerLogExposure, nameof(EnlargerLogExposure));
        if (PaperBorderPercent is not (0 or 3 or 6 or 10))
            throw new ArgumentOutOfRangeException(nameof(PaperBorderPercent));
        WorkflowValidation.Scalar(PaperSurfaceMatte, nameof(PaperSurfaceMatte), 0, 1);
        WorkflowValidation.Scalar(PaperGrade, nameof(PaperGrade), -1, 5);
        WorkflowValidation.Scalar(PaperPreflash, nameof(PaperPreflash), 0, .1);
        ArgumentNullException.ThrowIfNull(Finish);
        Finish.Validate();
    }
}

public sealed class FilmCalibrationSnapshot
{
    public double[] TBase { get; set; } = [1, 1, 1];
    public double[] DMinPerChannel { get; set; } = [0, 0, 0];
    public double[] DMaxPerChannel { get; set; } = [2, 2, 2];
    public double[] ChromaChannelScale { get; set; } = [1, 1, 1];
    public bool UseC41Crosstalk { get; set; }
    public bool SprocketEnabled { get; set; }
    public double? SprocketThreshold { get; set; } = .9;
    public string Source { get; set; } = "default";

    public FilmCalibrationSnapshot Clone() => new()
    {
        TBase = [.. TBase], DMinPerChannel = [.. DMinPerChannel], DMaxPerChannel = [.. DMaxPerChannel],
        ChromaChannelScale = [.. ChromaChannelScale], UseC41Crosstalk = UseC41Crosstalk,
        SprocketEnabled = SprocketEnabled, SprocketThreshold = SprocketThreshold, Source = Source,
    };

    public static FilmCalibrationSnapshot From(FrameParams cal) => new()
    {
        TBase = [.. cal.TBase], DMinPerChannel = [.. cal.DMinPerChannel], DMaxPerChannel = [.. cal.DMaxPerChannel],
        ChromaChannelScale = [.. cal.ChromaChannelScale], UseC41Crosstalk = cal.UseC41Crosstalk,
        SprocketEnabled = cal.SprocketEnabled, SprocketThreshold = cal.SprocketThreshold,
    };

    public void ApplyTo(FrameParams cal)
    {
        cal.TBase = [.. TBase];
        cal.DMinPerChannel = [.. DMinPerChannel];
        cal.DMaxPerChannel = [.. DMaxPerChannel];
        cal.ChromaChannelScale = [.. ChromaChannelScale];
        cal.UseC41Crosstalk = UseC41Crosstalk;
        cal.SprocketEnabled = SprocketEnabled;
        cal.SprocketThreshold = SprocketThreshold;
    }

    public void Validate()
    {
        WorkflowValidation.Triple(TBase, nameof(TBase));
        WorkflowValidation.Triple(DMinPerChannel, nameof(DMinPerChannel));
        WorkflowValidation.Triple(DMaxPerChannel, nameof(DMaxPerChannel));
        WorkflowValidation.Triple(ChromaChannelScale, nameof(ChromaChannelScale));
        if (SprocketThreshold is double value) WorkflowValidation.Scalar(value, nameof(SprocketThreshold));
        for (int c = 0; c < 3; c++)
            if (TBase[c] <= 0 || DMaxPerChannel[c] <= DMinPerChannel[c])
                throw new ArgumentException("Expected positive TBase and increasing density endpoints.");
    }
}

public sealed class RollCalibration
{
    public FilmCalibrationSnapshot Baseline { get; set; } = new();
    public int Revision { get; set; }
    public bool CalibrationLocked { get; set; }
    public string HealthSummary { get; set; } = "";

    public RollCalibration Clone() => new()
    {
        Baseline = Baseline.Clone(), Revision = Revision, CalibrationLocked = CalibrationLocked, HealthSummary = HealthSummary,
    };

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Revision);
        ArgumentNullException.ThrowIfNull(Baseline);
        Baseline.Validate();
    }
}

public sealed class FrameCalibrationOverride
{
    public FilmCalibrationSnapshot Calibration { get; set; } = new();
    public int BaseRevision { get; set; }
    public string Reason { get; set; } = "frame_rescue";

    public FrameCalibrationOverride Clone() => new()
    {
        Calibration = Calibration.Clone(), BaseRevision = BaseRevision, Reason = Reason,
    };

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(BaseRevision);
        ArgumentNullException.ThrowIfNull(Calibration);
        Calibration.Validate();
    }
}
