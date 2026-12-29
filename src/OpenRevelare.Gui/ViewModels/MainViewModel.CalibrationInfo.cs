using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public sealed partial class MainViewModel
{
    private FilmSystemProfile? _filmSystemProfile;
    public FilmSystemProfile? ActiveFilmSystemProfile => _filmSystemProfile;
    private CaptureWorkflowRun? _captureWorkflow;
    internal CaptureWorkflowRun? ActiveCaptureWorkflow => _captureWorkflow;
    // Only publish decoder provenance for the frame that supplied the preview.
    private string? _calibrationInfoFramePath;

    public bool HasAnalyzedCalibration => CalibrationRevision > 0 || CurrentFrame?.HasCalibration == true;
    public string CalibrationProgress => _frameAutoBatch is not null ? LongTaskStatus : RollAnalysisProgress;
    public bool IsCalibrationReady => HasAnalyzedCalibration && !NeedsRecalibration && CalibrationProgress.Length == 0;

    public string SmartSlopeLabel => IsDeepWbInstalled ? Loc.T("智能整卷斜率") : Loc.T("下载智能斜率组件");
    partial void OnIsDeepWbInstalledChanged(bool value) => OnPropertyChanged(nameof(SmartSlopeLabel));

    public string DMinEndpointCaption => IsPositiveFilm ? Loc.T("白端") : Loc.T("片基");
    public string DMaxEndpointCaption => IsPositiveFilm ? Loc.T("黑端") : Loc.T("高光");
    public string CalibrationFooterStatusText => NeedsRecalibration ? Loc.T("待重新校准")
        : CalibrationLocked ? Loc.T("已锁定 · 只读")
        : CalibrationProgress.Length > 0 ? CalibrationProgress
        : !HasAnalyzedCalibration ? Loc.T("未分析 · 默认端点")
        : IsCurrentFrameCalibrationOverridden ? Loc.T("已就绪 · 本帧独立") : Loc.T("已就绪 · 整卷基准");

    public bool CalibrationChartMismatch => _filmSystemProfile is { } profile
        && !profile.Matches(_captureWorkflow?.Profile, _captureWorkflow?.Mode);

    public string CalibrationProvenanceSummary
    {
        get
        {
            string capture = _captureWorkflow?.Mode switch
            {
                CaptureWorkflowMode.CameraTransmission => Loc.T("相对透射率"),
                CaptureWorkflowMode.ScannerInputIcc => "ICC",
                _ when !IsPositiveFilm && _decoupleMatrix != null => "RGB",
                CaptureWorkflowMode.RecordUpstream => Loc.T("上游记录"),
                _ when CurrentFrame is { } frame && RawDecode.IsRawExtension(frame.Path) => "RAW",
                _ => Loc.T("默认"),
            };
            if (LccEnabled && LccAvailable && _lccFlatField != null) capture += "+LCC";
            string chart = _filmSystemProfile?.Name ?? Loc.T("默认");
            return Loc.F($"采集 · {capture} │ 色卡 · {chart}");
        }
    }

    public string CalibrationBaseSummary
    {
        get
        {
            var t = TBaseFromDensity(DMinPerChannel);
            string confidence = _rollBaseCalibration is { } estimate ? $" · {estimate.Confidence:P0}" : "";
            return $"T_base  R {t[0]:F2} · G {t[1]:F2} · B {t[2]:F2}{confidence}";
        }
    }

    private void NotifyBaseSummary()
    {
        OnPropertyChanged(nameof(CalibrationBaseSummary));
        OnPropertyChanged(nameof(RollLayerStatusText));
    }

    partial void OnFilmBaseTextChanged(string value) => NotifyBaseSummary();
    partial void OnDMinRChanged(double value) => NotifyBaseSummary();
    partial void OnDMinGChanged(double value) => NotifyBaseSummary();
    partial void OnDMinBChanged(double value) => NotifyBaseSummary();
    partial void OnDMinLevelChanged(double value) => OnPropertyChanged(nameof(RollLayerStatusText));
    partial void OnDMaxLevelChanged(double value) => OnPropertyChanged(nameof(RollLayerStatusText));

    public string DeviceCaptureStatus => CaptureLayerStatusText;
    public string CaptureLayerStatusText
    {
        get
        {
            bool lcc = LccEnabled && LccAvailable && _lccFlatField is not null;
            bool rgb = !IsPositiveFilm && _decoupleMatrix is not null;
            string status = _captureWorkflow?.Mode switch
            {
                CaptureWorkflowMode.CameraTransmission => Loc.T("采集层：相机暗场·无片场透射校正"),
                CaptureWorkflowMode.ScannerInputIcc => Loc.T("采集层：扫描仪输入 ICC"),
                _ when rgb => Loc.T("采集层：RGB 分光灯板解耦"),
                _ when lcc => Loc.T("采集层：LCC 平场校正"),
                CaptureWorkflowMode.RecordUpstream => Loc.T("采集层：已记录上游流程"),
                _ => Loc.T("采集层：未启用"),
            };
            if (rgb && lcc) status += Loc.T("（+ LCC 平场）");
            if (!IsPositiveFilm && !rgb && HasCaptureCorrectionReferences) status += Loc.T(" · RGB 参考未载入");
            if (LccEnabled && !lcc) status += Loc.T(" · LCC 参考未载入");
            return status;
        }
    }

    public string ColorLayerStatusText => _filmSystemProfile is not { } p
        ? Loc.T("色彩层：默认（未做系统色卡标定）")
        : Loc.F($"色彩层：{p.Name}（验证 ΔE₀₀ {p.Validation.ValidationMeanDeltaE00:F2}）")
          + (p.Matches(_captureWorkflow?.Profile, _captureWorkflow?.Mode) ? "" : Loc.T(" · 与当前采集设备配置不匹配"));
    public string RollLayerStatusText => Loc.F($"胶卷层：{CalibrationBaseSummary} · D_min {DMinLevel:F3} / D_max {DMaxLevel:F3}");

    public string InputCharacterizationText
    {
        get
        {
            if (CurrentFrame is not { } frame) return Loc.T("输入：未载入");
            if (_captureWorkflow?.Mode == CaptureWorkflowMode.CameraTransmission)
                return Loc.T("输入：相机相对透射率 · CFA 校正后双线性插值 · 未做颜色表征");
            if (_captureWorkflow?.Mode == CaptureWorkflowMode.ScannerInputIcc)
                return Loc.T("输入：扫描仪 ICC 已转换为线性 ACEScg · 不代表物理密度已标定");
            if (RawDecode.IsRawExtension(frame.Path))
                return Loc.T("输入：相机原生 RAW · 未做设备颜色表征");
            if (_calibrationInfoFramePath != frame.Path || _previewWorking is null)
                return Loc.T("输入：正在读取色彩来源…");
            if (_previewWorking.Admission == WorkingAdmission.LegacyPartialIccTransform)
                return Loc.T("输入：旧版部分色彩转换 · 可在技术报告中查看");
            return _previewWorking.Source.OriginalEncoding is CharacterizedPixelEncoding
                ? Loc.T("输入：按配置文件解释 · 不代表密度已标定")
                : Loc.T("输入：未表征 · 按已记录的输入约定处理");
        }
    }

    public string DensityCorrectionText => Monochrome
        ? Loc.T("密度：黑白共用端点 · 不应用彩色色度补偿")
        : IsPositiveFilm
            ? Loc.T("密度：正片（反转片）端点校准 · D_min 为白端，D_max 为黑端")
            : _filmSystemProfile?.DensityChromaMatrix is not null
                ? Loc.T("密度：端点校准 + 系统色卡色度补偿")
            : _decoupleChromaMatrix is not null
                ? Loc.T("密度：端点校准 + 本卷分光色度补偿")
                : Loc.T("密度：端点校准 · 未应用分光色度补偿");

    public string CaptureCorrectionText => IsPositiveFilm && !LccEnabled && _captureWorkflow is null
        ? Loc.T("采集校正：正片跳过 RGB 分光解耦") : CaptureLayerStatusText;

    private bool HasCaptureCorrectionReferences =>
        !string.IsNullOrWhiteSpace(_calSourceDir)
        || _calRgbPaths?.Any(p => !string.IsNullOrWhiteSpace(p)) == true;

    public string CaptureCorrectionSourceText => _captureWorkflow is { } capture
        ? capture.Profile.Name + " · " + capture.Profile.DeviceModel + "\n" + capture.Recipe
        : _calRgbPaths is { Length: 3 } rgb
        ? string.Join(Environment.NewLine,
            Loc.F($"R 参考：{rgb[0]}"), Loc.F($"G 参考：{rgb[1]}"), Loc.F($"B 参考：{rgb[2]}"))
        : !string.IsNullOrWhiteSpace(_calSourceDir)
            ? Loc.F($"校正参考目录：{_calSourceDir}")
            : Loc.T("校正来源：未提供 RGB 分光参考图");

    public string DensityCorrectionSourceText => Monochrome
        ? Loc.T("黑白模式共用一组密度端点；已保存的彩色色度补偿不参与当前反相。")
        : IsPositiveFilm
            ? Loc.T("正片模式两端反向映射（D_min → 码值 1032，D_max → 码值 95）；不应用负片染料色度补偿。")
            : _filmSystemProfile?.DensityChromaMatrix is not null
                ? ColorLayerStatusText
            : _decoupleChromaMatrix is not null
                ? Loc.T("色度补偿来源：本卷内容帧解耦前后的色度统计；不是独立标准密度拟合。")
                : Loc.T("密度来源：当前片基与亮端参数；采样或自动分析记录见下方各项。未建立标准密度映射。");

    public string CaptureCorrectionScopeText => _captureWorkflow?.Mode is CaptureWorkflowMode.CameraRgbLight or CaptureWorkflowMode.CameraFlatField
        ? Loc.T("工程保存原片和参考路径及摘要。重开时从外部参考重建校正，请保留原始文件。")
        : _captureWorkflow?.Mode == CaptureWorkflowMode.RecordUpstream
        ? Loc.T("随工程保存配置和原始文件摘要，沿用当前输入；本软件不重复应用上游校准。")
        : _captureWorkflow is not null
        ? Loc.T("已随工程保存配置快照、原始与工作文件摘要。重开工程直接使用工作副本，不再次应用校准。相机相对透射率与扫描 ICC 色度表征的含义不同；实体设置、材料适用性和绝对误差仍需独立验证。")
        : Loc.T(
        "RGB 分光参考须与本卷使用相同设备、光源和采集设置。当前未自动核验硬件或参考内容指纹；更换条件后需重新导入校正参考并校准。LUT 只决定外观，不参与设备标定。");

    private void NotifyCalibrationInfo()
    {
        OnPropertyChanged(nameof(DMinEndpointCaption));
        OnPropertyChanged(nameof(DMaxEndpointCaption));
        OnPropertyChanged(nameof(CalibrationProvenanceSummary));
        OnPropertyChanged(nameof(CalibrationChartMismatch));
        OnPropertyChanged(nameof(CalibrationFooterStatusText));
        OnPropertyChanged(nameof(SmartSlopeLabel));
        OnPropertyChanged(nameof(CalibrationBaseSummary));
        OnPropertyChanged(nameof(InputCharacterizationText));
        OnPropertyChanged(nameof(DensityCorrectionText));
        OnPropertyChanged(nameof(CaptureCorrectionText));
        OnPropertyChanged(nameof(DeviceCaptureStatus));
        OnPropertyChanged(nameof(CaptureLayerStatusText));
        OnPropertyChanged(nameof(ActiveFilmSystemProfile));
        OnPropertyChanged(nameof(ColorLayerStatusText));
        OnPropertyChanged(nameof(RollLayerStatusText));
        OnPropertyChanged(nameof(CaptureCorrectionSourceText));
        OnPropertyChanged(nameof(DensityCorrectionSourceText));
        OnPropertyChanged(nameof(CaptureCorrectionScopeText));
    }
}
