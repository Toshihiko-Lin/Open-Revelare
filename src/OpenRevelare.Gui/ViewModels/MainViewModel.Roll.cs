using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

/// <summary>
/// <see cref="MainViewModel"/> —— 卷的结构：增删帧、虚拟副本。
/// </summary>
public partial class MainViewModel
{
    // ── Roll structure: add images / virtual copies / remove frame ──────────────
    private void BeginStructuralEdit() => _history.BeginStructuralEdit();
    private void ResetUndoAfterStructural() => _history.ResetUndoAfterStructural();

    /// <summary>True when the roll's source files are RAW (else TIFF) — decided by the first frame.</summary>
    private bool RollIsRaw => Frames.Count > 0 && RawDecode.IsRawExtension(Frames[0].Path);

    /// <summary>
    /// Step-4 targets, in the order the picker lists them.
    ///
    /// Every one is display-referred; ACEScg is absent on purpose — it is the WORKING space, and
    /// Stage 2's operations have no meaning in a scene-linear unbounded space. All of these are
    /// now genuinely different renders rather than simulations, including the two wider-than-sRGB
    /// ones: the working space is ACEScg, so there is real saturation for Adobe RGB and P3 to
    /// hold that sRGB cannot.
    /// </summary>
    /// Three spaces are registered in <see cref="ColorSpaces"/> but deliberately NOT offered here.
    ///
    /// Rec709 shares sRGB's primaries exactly and differs only in transfer function, so listing
    /// both would be two entries with the same gamut and a shadow-only difference between them —
    /// a choice without a decision behind it.
    ///
    /// The two Kodak spaces (Endura Premier paper, 2383 print film) are out because what they
    /// deliver does not match what their names promise. Their primaries measure 127% and 141% of
    /// sRGB's area — WIDER than Adobe RGB — whereas real photographic paper reproduces a gamut
    /// NARROWER than sRGB. They describe the dye set's encoding primaries, not the medium's
    /// reproducible gamut, so selecting them performs a gamut expansion plus a D65→D60 white
    /// shift rather than reproducing a darkroom print or a projection print. That look lives in
    /// density curves and a 3D LUT; three chromaticity coordinates cannot carry it.
    private static readonly ColorSpaceDef[] OutputSpaces =
    {
        ColorSpaces.Srgb,
        ColorSpaces.DisplayP3,
        ColorSpaces.AdobeRgb,
    };
    // The display-space picker is gone: the preview is always handed to the compositor unmanaged,
    // which is what the app did before any of this and what it does again.
    //
    // The honest reason is that the app cannot do the job properly. Doing it the way Photoshop and
    // Lightroom do means the OS's registered display profile — a calibrator's measurement, with
    // per-channel TRC curves and the panel's real primaries. A three-entry dropdown of standard
    // spaces is not that; it is a guess, and a wrong guess actively misleads, because the user
    // then grades against colours the panel is not showing. EDID cannot fill the gap either: it is
    // factory boilerplate, and this very laptop reports a panel covering 63.5% of sRGB, which
    // would desaturate everything if applied.
    //
    // Unmanaged is at least a KNOWN state: the numbers reach the panel untouched, and anyone who
    // needs accuracy calibrates their display and trusts the OS to do the conversion.

    private int _outputSpaceIndex;

    /// <summary>
    /// The roll's step-4 target: what the positive is converted into, what Stage 2 adjusts in, and
    /// what the exported file is written in. One control for all three, which is what makes the
    /// preview WYSIWYG.
    ///
    /// This is NOT a view setting. It changes the rendered
    /// pixels, so it is saved with the roll and marks the project dirty. Changing it keeps the
    /// Stage-2 slider VALUES and lets the picture move — those numbers mean "this much adjustment
    /// in the current output space", so re-interpreting them in a new space is the honest
    /// behaviour and the reason grading for 2383 works at all.
    /// </summary>
    public int OutputSpaceIndex
    {
        get => _outputSpaceIndex;
        set
        {
            int v = Math.Clamp(value, 0, OutputSpaces.Length - 1);
            if (_outputSpaceIndex == v) return;
            if (Frames.Count > 0) BeginStructuralEdit();
            _outputSpaceIndex = v;
            OnPropertyChanged(nameof(OutputSpaceIndex));
            OnPropertyChanged(nameof(OutputSpaceHint));
            OnPropertyChanged(nameof(CurrentOutputSpace));
            OnPropertyChanged(nameof(RenderSettingsSummary));
            OnPropertyChanged(nameof(OutputTargetSummary));

            // Roll-uniform: a strip whose frames sat in different output spaces would be a contact
            // sheet of incomparable renders.
            foreach (RollFrame f in Frames) f.Params.OutputSpace = OutputSpaces[v].Name;
            if (Frames.Count > 0) MarkRollDirty();

            // Thumbnails are rebuilt too: unlike the old soft proof, this changes what each frame
            // IS, so a strip still showing the previous space would be showing the wrong picture.
            RebuildThumbnails(clearNegative: true);
            ScheduleRender();
            if (Frames.Count > 0)
            {
                ResetUndoAfterStructural();
                StatusText = Loc.T("已更改整卷渲染空间；画面与导出均受影响，可撤销比较。");
            }
        }
    }

    /// <summary>The roll's output space — what an export will be written in.</summary>
    public ColorSpaceDef CurrentOutputSpace => OutputSpaces[_outputSpaceIndex];

    // ══ 底片类型（负片 / 正片 · 彩色 / 黑白） ═══════════════════════════════════
    //
    // 卷级判断：
    //   0: 彩色负片
    //   1: 彩色正片（反转片）
    //   2: 黑白负片
    //   3: 黑白正片
    //
    // 打开后，黑白片三通道在进密度域前折成一路亮度信号，反相只用一对端点；
    // 正片反向映射端点（D_min 为白端高光，D_max 为黑端暗部）。
    private bool _monochrome;
    private bool _isPositiveFilm;

    /// <summary>This roll is positive (slide / reversal) film.</summary>
    public bool IsPositiveFilm
    {
        get => _isPositiveFilm;
        set => SetFilmType(value, _monochrome);
    }

    public bool IsNegativeFilm => !_isPositiveFilm;

    /// <summary>This roll is black-and-white film.</summary>
    public bool Monochrome
    {
        get => _monochrome;
        set => SetFilmType(_isPositiveFilm, value);
    }

    /// <summary>Film type index for ComboBox: 0=Color Neg, 1=Color Slide, 2=B&W Neg, 3=B&W Slide.</summary>
    public int FilmTypeIndex
    {
        get
        {
            if (!_isPositiveFilm && !_monochrome) return 0;
            if (_isPositiveFilm && !_monochrome) return 1;
            if (!_isPositiveFilm && _monochrome) return 2;
            return 3;
        }
        set
        {
            if (value < 0 || value > 3) return;
            bool newPositive = value is 1 or 3;
            bool newMono = value is 2 or 3;
            SetFilmType(newPositive, newMono);
        }
    }

    private void SetFilmType(bool isPositive, bool monochrome)
    {
        if (_isPositiveFilm == isPositive && _monochrome == monochrome) return;
        CancelRollAnalysis();
        if (IsDarkroomWorkflow) CloseAllDarkroomFloatingWindows();
        if (isPositive && (ShowLogView || IsDiNodeTapActive)) Observe(PreviewObservationMode.Normal);
        bool polarityChanged = _isPositiveFilm != isPositive;
        _isPositiveFilm = isPositive;
        _monochrome = monochrome;
        if (ShowPrintLutPicker) SyncPrintLut();
        NotifyFilmTypeProperties();

        foreach (RollFrame f in Frames)
        {
            f.Params.IsPositiveFilm = isPositive;
            f.Params.Monochrome = monochrome;
        }

        if (Frames.Count > 0)
        {
            MarkRollDirty();
            _calibrationDiagnosticsRollWide = false;
            _rollBaseCalibration = null;
            _rollHighlightCalibration = null;
            _rollUsedFallbackHighlight = false;
            FilmBaseText = isPositive ? Loc.T("片型已更改 · 可重新采样光源")
                : Loc.T("端点：整卷类型已更改 · 原自动置信度已失效，请重新运行自动标定");
            HighlightConfidenceText = Loc.T("端点：整卷类型已更改 · 原端点诊断已失效");
            NeedsRecalibration = true;
        }

        RebuildThumbnails(clearNegative: polarityChanged);
        ScheduleRender();
    }

    /// <summary>Adopt a loaded roll's film type without treating it as a user edit.</summary>
    private void SyncFilmType(bool isPositive, bool monochrome)
    {
        if (_isPositiveFilm == isPositive && _monochrome == monochrome) return;
        _isPositiveFilm = isPositive;
        _monochrome = monochrome;
        NotifyFilmTypeProperties();
    }

    private void SyncMonochrome(bool value) => SyncFilmType(_isPositiveFilm, value);

    private void NotifyFilmTypeProperties()
    {
        if (_isPositiveFilm) ShowSprocketMask = false;
        UpdateSprocketOverlay();
        OnPropertyChanged(nameof(IsPositiveFilm));
        OnPropertyChanged(nameof(RecalibrationNoticeText));
        OnPropertyChanged(nameof(IsNegativeFilm));
        OnPropertyChanged(nameof(Monochrome));
        OnPropertyChanged(nameof(IsColourRoll));
        NotifyDiControls();
        OnPropertyChanged(nameof(CanUseDeepWb));
        OnPropertyChanged(nameof(FilmTypeIndex));
        OnPropertyChanged(nameof(MonochromeHint));
        OnPropertyChanged(nameof(FilmTypeHint));
        OnPropertyChanged(nameof(CalibrationTabTitle));
        OnPropertyChanged(nameof(FinishingTabTitle));
        OnPropertyChanged(nameof(CanEditNegativeChannels));
        OnPropertyChanged(nameof(ColourAdjustmentHint));
        OnPropertyChanged(nameof(NeutralSampleHint));
        OnPropertyChanged(nameof(HdrLimitHint));
        OnPropertyChanged(nameof(OriginalViewLabel));
        OnPropertyChanged(nameof(OriginalViewHint));
        OnPropertyChanged(nameof(CalibrationApplyLabel));
        OnPropertyChanged(nameof(FilmBaseHeader));
        OnPropertyChanged(nameof(FilmBaseToolTip));
        OnPropertyChanged(nameof(FilmBaseBtnText));
        OnPropertyChanged(nameof(AutoFilmBaseBtnText));
        OnPropertyChanged(nameof(AutoFilmBaseToolTip));
        OnPropertyChanged(nameof(DMaxHeader));
        OnPropertyChanged(nameof(SlideFilmBaseStatus));
        OnPropertyChanged(nameof(DMaxToolTip));
        OnPropertyChanged(nameof(DMaxBtnText));
        OnPropertyChanged(nameof(AutoDMaxBtnText));
        OnPropertyChanged(nameof(AutoDMaxToolTip));
        OnPropertyChanged(nameof(AutoRollBtnText));
        OnPropertyChanged(nameof(CastCardHeader));
        OnPropertyChanged(nameof(CastCardHint));
        OnPropertyChanged(nameof(GreyCardSpan));
        NotifyCalibrationInfo();
    }

    /// <summary>The inverse, for binding visibility of the colour-only controls.</summary>
    public bool IsColourRoll => !_monochrome;

    /// <summary>Deep-WB is only valid for C-41 color negatives.</summary>
    public bool CanUseDeepWb => !_monochrome && !_isPositiveFilm;

    public bool CanEditNegativeChannels => IsNegativeFilm && IsColourRoll;
    public string CalibrationTabTitle => IsPositiveFilm ? Loc.T("翻拍校准（标签）") : Loc.T("底片校准（标签）");
    public string FinishingTabTitle => CanChooseRenderWorkflow ? Loc.T("调整") : IsPositiveFilm ? Loc.T("调色") : Loc.T("成片调整");
    public string OriginalViewLabel => IsPositiveFilm ? Loc.T("原图") : Loc.T("负片");
    public string OriginalViewHint => IsPositiveFilm
        ? Loc.T("查看校准与调色前的翻拍原图（N）。")
        : Loc.T("切到负片视图，用于对准片基与齿孔（N）");
    public string ColourAdjustmentHint => IsPositiveFilm
        ? Loc.T("可选调色；翻拍光源请在翻拍校准中采样。")
        : Loc.T("场景白平衡，正片域的线性增益，只管光源的冷暖。片子本身的色偏在 Cineon 标签中标定。");
    public string NeutralSampleHint => IsPositiveFilm
        ? Loc.T("采样中性色调整色温与色调，不改变光源校准。")
        : Loc.T("框选一块本应中性的地方（灰墙、白纸、路面），解出色温 / 色调。只动这两条滑条，不碰 Cineon 两端。");

    public string FilmTypeHint => FilmTypeIndex switch
    {
        0 => Loc.T("彩色负片：橙色片基为黑端，画面高光为白端；三层染料各自独立，两端各三个密度共六个自由度。带片边或多画格的扫描件，先裁切/拆分再自动校准更准。"),
        1 => Loc.T("可分别采样光源与片基，调整观片亮度。"),
        2 => Loc.T("黑白负片：三通道折成一路亮度，反相只用一对端点。"),
        _ => Loc.T("可分别采样光源与片基，调整观片亮度。"),
    };

    /// <summary>Which end D_min IS, which is the film type's whole point: on a negative the film
    /// base reads as black, on a positive it reads as white. The header names the end rather than
    /// the field, matching the 黑端/白端 wording the rest of the panel already uses.</summary>
    public string FilmBaseHeader => _isPositiveFilm ? Loc.T("光源校准") : Loc.T("黑端");

    /// <summary>The other end. D_max is the highlight on a negative and the shadow on a positive.</summary>
    public string DMaxHeader => _isPositiveFilm ? Loc.T("观片映射") : Loc.T("白端");

    public string FilmBaseToolTip => _isPositiveFilm
        ? Loc.T("采均匀光源透光区或齿孔内部。")
        : Loc.T("每个通道读作黑的密度（相对完全透光 T=1）。负片的橙色片基必然 R<G<B，典型 0.09 / 0.29 / 0.54。展开三个分量可调暗部色偏。");

    public string FilmBaseBtnText => _isPositiveFilm ? Loc.T("光源采样") : Loc.T("片基采样");

    public string AutoFilmBaseBtnText => _isPositiveFilm ? Loc.T("自动白点") : Loc.T("自动黑点");

    public string AutoFilmBaseToolTip => _isPositiveFilm
        ? Loc.T("优先测量齿孔透光校正采集光源；无齿孔时仅用共用白位调整明暗，不把画面高光校成中性。请检查或手动采样。")
        : Loc.T("自动找出画面中裸露的片基并写入黑端。依次尝试：灯板下的片基峰、边缘裸片基窄带、亮端分位。");

    public string DMaxToolTip => _isPositiveFilm
        ? Loc.T("框选未曝光片边或画格间隙，为观片映射提供黑位参考，保留片基偏色。")
        : Loc.T("每个通道读作白的密度，典型 1.8–2.4。与 D_min 的距离即反差，三通道之差即高光色偏。");

    public string DMaxBtnText => _isPositiveFilm ? Loc.T("片基采样") : Loc.T("高光采样");

    public string AutoDMaxBtnText => _isPositiveFilm ? Loc.T("自动黑点") : Loc.T("自动白点");

    public string AutoDMaxToolTip => _isPositiveFilm
        ? Loc.T("优先测量齿孔之间的未曝光片桥作为黑端；无可信片边时按画面暗部估计，请检查或手动采样。")
        : Loc.T("自动找到画面最亮点，把它当作纯白来解出亮端三个密度");

    public string AutoRollBtnText => _isPositiveFilm ? Loc.T("自动整卷（正片）") : Loc.T("自动（整卷）");

    /// <summary>What the card is FOR, which is not the same thing on the different kinds of film.</summary>
    public string CastCardHeader => _monochrome ? Loc.T("灰卡锚点") : Loc.T("色偏修正");

    public string CastCardHint => _monochrome
        ? Loc.T("把画面里拍到的灰卡定为 Cineon 标准灰（码值 470），也就是确定这一卷的曝光位置。黑白片没有色偏可解，但灰卡仍然是唯一客观的曝光参照。")
        : _isPositiveFilm
            ? Loc.T("把画面里拍到的灰卡定为 Cineon 标准灰（码值 470），同时定下黑端位置与高光/暗部色偏。与黑端采样互为替代，后执行者生效。")
            : Loc.T("解这一卷的色偏——胶片、扫描与片基留在两端上的偏差。灰卡是测量，智能色偏修正是推测。结果写入白端（D_max）的三个密度，与高光采样互为替代，后执行者生效。");

    /// <summary>The grey-card button takes the whole row once Deep-WB is gone from beside it.</summary>
    public int GreyCardSpan => (_monochrome || _isPositiveFilm) ? 2 : 1;

    public string MonochromeHint => _monochrome
        ? Loc.T("三通道折成一路亮度后反相，只用一对端点；白平衡与逐通道端点对银影没有意义，已收起。印片风格仍会叠加它自己的色偏。")
        : Loc.T("彩色负片：橙色片基与三层染料，六个自由度各自独立。");

    // ══ HDR ═══════════════════════════════════════════════════════════════════
    //
    // 与【输出空间】并列而不并入其中，因为它们回答的是不同的问题：输出空间决定画面装进哪个
    // 容器，HDR 决定 diffuse white 之上还留不留东西。关 = SDR，也就是既有的印相渲染。
    //
    // 两个控件，两层意思（D-028 的分界）：底栏一个开关，直方图下一个上限滑块。
    // 上限的单位是 SDR 白之上的**档数**，与 Lightroom 的 HDR Limit 同义、同刻度（0.5 … +4）；
    // 存进工程时换算成 nits（peak = 203 × 2^stops），HdrPeakNits 的持久化形式不变。它是母版
    // 参数——导出文件里高光保留到哪——**不是**预览：预览在本机余量内自动软校样（D-028）。
    // 以前是四个 nits 预设（400/600/1000/4000，供参考：+1.0/+1.6/+2.3/+4.3 档），照片交付没有
    // 母版监视器那几台设备可挂靠，连续值才是同行（LR、gain map、ACES 2.0）的做法。

    /// <summary>The slider's range in stops above SDR white; +4 is Lightroom's ceiling and the histogram's axis.</summary>
    public const double HdrLimitMinStops = 0.5;
    public const double HdrLimitMaxStops = 4.0;
    private const double HdrLimitStep = 0.1;

    private bool _hdrEnabled;
    private double _hdrLimitStops = 2.3;   // 1000 nits: the streaming-delivery mastering peak, when nothing better is known

    /// <summary>
    /// The peak this roll's extended render aims at, from the slider; zero while HDR is off.
    /// This is what <see cref="FrameParams.HdrPeakNits"/> stores.
    /// </summary>
    public double HdrPeakNits => _hdrEnabled ? NitsForStops(_hdrLimitStops) : 0d;

    private static double NitsForStops(double stops) => OutputTarget.ReferenceWhiteNits * Math.Pow(2d, stops);
    private static double StopsForNits(double nits) => Math.Log2(nits / OutputTarget.ReferenceWhiteNits);

    /// <summary>The selected target's headroom above diffuse white (1 for SDR); see <see cref="OutputTarget.HighlightHeadroom"/>.</summary>
    private float CurrentTargetHeadroom
        => new FrameParams { HdrPeakNits = IsEffectiveHdrEnabled ? HdrPeakNits : 0 }.ResolvedOutputTarget.HighlightHeadroom;

    /// <summary>
    /// Whether this roll renders above diffuse white (D-021). Off, the rendering is bit-identical
    /// to what it was before HDR existed.
    ///
    /// Roll-level, like the output space: a roll whose frames disagree on dynamic range has no
    /// comparable contact sheet. Changing it rebuilds the thumbnails, because it changes what
    /// each frame IS, not how it is viewed.
    /// </summary>
    public bool HdrEnabled
    {
        get => _hdrEnabled;
        set
        {
            // A LegacyV1 roll renders through the frozen v1 path, which never reaches the
            // parameterized terminal (D-013): a peak stored on it would be a lie the file tells.
            if (IsDarkroomWorkflow) return;
            if (UsesLegacyColorPipeline) value = false;
            if (_hdrEnabled == value) return;
            if (IsCreativeDraft) CancelLutImport();
            _hdrEnabled = value;
            if (HasLutImport) OnPropertyChanged(nameof(RequiresDerivedSdr));
            OnPropertyChanged(nameof(HdrEnabled));
            OnPropertyChanged(nameof(IsEffectiveHdrEnabled));
            OnPropertyChanged(nameof(CanChooseOutputSpace));
            OnPropertyChanged(nameof(PrintLutTargetNote));
            OnPropertyChanged(nameof(RenderSettingsSummary));
            OnPropertyChanged(nameof(OutputTargetSummary));
            // Said at the moment it starts mattering, not left for the greyed controls to imply:
            // the extended render keeps neither the roll's output space (D-024) nor an SDR print
            // stock (D-021), so a roll that had either set changes more than its highlights. A
            // LUT declared as HDR output is the opposite case and is said so too (D-033).
            if (value && (_outputSpaceIndex != 0 || (ShowPrintLutPicker && HasPrintLut)))
            {
                StatusText = ActivePrintLutContract() switch
                {
                    { IsExtendedOutput: true } => Loc.T("HDR 开启：本卷的 LUT 渲染到 Rec2020 PQ，扩展渲染走它（肩部由 LUT 决定）；输出空间不参与（载体恒为线性扩展 sRGB）。"),
                    { } => Loc.T("HDR 开启：印片的颜色保留，影调由解析肩部铺到所设上限（拐点以下与印片逐位相同）；输出空间不参与（载体恒为线性扩展 sRGB）。"),
                    _ => Loc.T("HDR 开启：输出空间不参与扩展渲染（载体恒为线性扩展 sRGB）；关闭 HDR 即恢复。"),
                };
            }
            else if (!value && ActivePrintLutContract() is { IsExtendedOutput: true })
                StatusText = Loc.T("HDR 关闭：本卷的 LUT 渲染到 HDR，SDR 渲染下让位给标准显示渲染；开启 HDR 即恢复。");
            // The picker's rows depend on the state (SDR stocks vs HDR LUTs), so rebuild them
            // around whatever the roll currently names.
            if (ShowPrintLutPicker) RebuildPrintLutList(IsCinemaDiWorkflow && !IsFilmPrint ? "" : _storedPrintLut);
            NotifyPrintLutContract();
            NotifyCreativeLook();
            ApplyHdrToRoll(rebuildThumbnails: true);
        }
    }

    /// <summary>
    /// How far above SDR white the render may reach, in stops — Lightroom's HDR Limit. Snapped to
    /// a tenth of a stop from the slider; a value loaded from a roll keeps its exact figure.
    /// </summary>
    public double HdrLimitStops
    {
        get => _hdrLimitStops;
        set
        {
            if (IsDarkroomWorkflow) return;
            double v = Math.Clamp(Math.Round(value / HdrLimitStep) * HdrLimitStep, HdrLimitMinStops, HdrLimitMaxStops);
            if (Math.Abs(_hdrLimitStops - v) < 1e-9) return;
            _hdrLimitStops = v;
            OnPropertyChanged(nameof(HdrLimitStops));
            OnPropertyChanged(nameof(RenderSettingsSummary));
            OnPropertyChanged(nameof(OutputTargetSummary));
            if (_hdrEnabled) ApplyHdrToRoll(rebuildThumbnails: false);
            else NotifyHdrText();
        }
    }

    /// <summary>
    /// What the export dialog carries: the limit in stops while HDR is on, zero otherwise — the
    /// same distinction <see cref="FrameParams.HdrPeakNits"/> makes with zero.
    /// </summary>
    public double ExportHdrLimitStops => IsEffectiveHdrEnabled ? _hdrLimitStops : 0d;

    /// <summary>
    /// Writes the roll's peak onto every frame and re-renders. The thumbnails are rebuilt only
    /// when the SWITCH moved: the strip shows the SDR rendition (D-031), which the limit does not
    /// enter — a drag of the slider used to restart the roll's thumbnail pass for a strip that
    /// came back pixel for pixel the same. The switch does change it, because with HDR on the
    /// rendition drops the roll's output space and print stock (D-021/D-024).
    /// </summary>
    private void ApplyHdrToRoll(bool rebuildThumbnails)
    {
        double nits = HdrPeakNits;
        foreach (RollFrame f in Frames) f.Params.HdrPeakNits = nits;
        if (Frames.Count > 0) MarkRollDirty();
        NotifyHdrText();
        ScheduleRender();
        if (rebuildThumbnails) RebuildThumbnails();
    }

    private void ClearThumbnails()
    {
        foreach (RollFrame frame in Frames) ClearThumbnail(frame);
    }

    private void RebuildThumbnails(bool clearNegative = false)
    {
        if (clearNegative) ClearThumbnails();
        else foreach (RollFrame frame in Frames) InvalidatePositiveThumbnail(frame);
        RestartThumbnails();
    }

    private void NotifyHdrText()
    {
        OnPropertyChanged(nameof(HdrQuickToggleLabel));
        OnPropertyChanged(nameof(HdrStatusSummary));
        OnPropertyChanged(nameof(RenderSettingsSummary));
        OnPropertyChanged(nameof(OutputTargetSummary));
        OnPropertyChanged(nameof(HdrLimitText));
        OnPropertyChanged(nameof(HdrLimitHint));
        OnPropertyChanged(nameof(HdrToggleTooltip));
        OnPropertyChanged(nameof(HistogramTooltip));
    }

    /// <summary>
    /// What the display under the window can physically show above SDR white, as the composition
    /// root last reported it. INFORMATIONAL ONLY: invariant I5 forbids the display from changing
    /// the render, and nothing here feeds a render — it feeds the hint under the slider and the
    /// default for a NEW roll (D-027), so the user learns where the panel stops.
    /// </summary>
    private DisplayHdrCapability? _displayCapability;

    /// <summary>Called by the composition root whenever the display contract changes.</summary>
    public void SetDisplayHdrCapability(DisplayHdrCapability? capability)
    {
        if (Equals(_displayCapability, capability)) return;
        _displayCapability = capability;
        OnPropertyChanged(nameof(DisplayHdrHeadroom));
        OnPropertyChanged(nameof(DisplayHdrStops));
        OnPropertyChanged(nameof(HasDisplayHdrStops));
        NotifyHdrText();
    }

    /// <summary>For the histogram's "the panel stops here" marker; one when unknown or SDR.</summary>
    public double DisplayHdrHeadroom => IsDarkroomWorkflow ? 1d : _displayCapability?.Headroom ?? 1d;

    // Windows gives nits and a ratio, macOS only the ratio (see DescribeDisplayFit); a failure to
    // read the panel leaves the hint without a verdict rather than guessing.
    private bool DisplayHeadroomIsKnown =>
        _displayCapability is { FailureReason: null } d && d.Headroom > 1f && float.IsFinite(d.Headroom);

    /// <summary>Stops above SDR white this display shows in full; NaN when unknown or not HDR.</summary>
    public double DisplayHdrStops => DisplayHeadroomIsKnown ? Math.Log2(_displayCapability!.Headroom) : double.NaN;

    public bool HasDisplayHdrStops => DisplayHeadroomIsKnown;

    /// <summary>
    /// What a NEW roll starts at (D-027): HDR on, with the limit at what the display under the
    /// window shows in full (to the tenth below, inside the slider's range); off when there is no
    /// such display. Read once, at import. From then on the value is the roll's own, saved in
    /// its file, and no display change touches it — a roll that rendered differently on another
    /// machine is the whole of I5's concern, and the reason this stops at the default instead of
    /// following the display.
    /// </summary>
    private double DefaultHdrPeakNitsForNewRoll()
    {
        if (!DisplayHeadroomIsKnown) return 0d;
        double stops = Math.Floor(DisplayHdrStops / HdrLimitStep) * HdrLimitStep;
        if (stops < HdrLimitMinStops) return 0d;
        return NitsForStops(Math.Min(stops, HdrLimitMaxStops));
    }

    /// <summary>
    /// What the histogram's zones and lines mean for the frame on screen. An extended render's
    /// histogram has two different axes side by side — encoded value on the left, stops on the
    /// right — and a line whose position depends on the monitor; none of that is guessable from
    /// the picture alone.
    /// </summary>
    public string HistogramTooltip
    {
        get
        {
            if (Histogram is not { IsExtended: true })
                return Loc.T("已渲染正片的 RGB 直方图，横轴为输出空间的编码值 0–1；刻度在图下的直尺上。");

            string zones = Loc.T("左侧 3/4：SDR 区，按 sRGB 编码值 0–1，与 SDR 渲染的直方图同形；直尺上的「1」即 SDR 白（diffuse white）。")
                + "\n" + Loc.F($"右侧 1/4：白点以上 +{Histogram.ExtendedStops:0} 档（对数刻度，与 Lightroom 同为固定 4 档），直尺每格 1 档。");
            double headroom = DisplayHdrHeadroom;
            string clip = headroom > 1d && double.IsFinite(headroom)
                ? "\n" + Loc.F($"红色虚线与直尺红刻度：这块屏能显示到 +{Math.Log2(headroom):0.0} 档（余量 {headroom:0.0}×）；其右的红区在预览里被压进红线以内（高光软校样），导出保留原值。")
                : "\n" + Loc.T("当前显示器不在 HDR 模式，或读不到面板峰值：直尺上没有红色刻度。");
            return zones + clip;
        }
    }

    /// <summary>
    /// False while HDR is on. The extended render's carrier is fixed to linear extended sRGB
    /// (D-024), so the output-space picker would change nothing. It is HIDDEN and replaced by a
    /// line saying what applies instead — not greyed: a greyed "sRGB" reads as "HDR is clipped
    /// to sRGB", and the truth is the opposite (the carrier clips no gamut at all). The reason is
    /// also in the toggle's tooltip, the hint under the slider and the status bar at the moment
    /// of switching.
    ///
    /// The film-style picker used to hide with it. It no longer does (D-033): a LUT declared as
    /// HDR output IS the extended rendering, so the picker stays, and
    /// <see cref="PrintLutTargetNote"/> says when the chosen cube stands aside instead.
    /// </summary>
    public bool CanChooseOutputSpace => !IsEffectiveHdrEnabled;
    public bool CanEditHdr => CanChooseHdrPeak;
    public bool CanToggleHdr => CanEditHdr && !IsDarkroomWorkflow;
    public bool CanToggleHdrInWorkspace => HasImage && !IsLibraryMode && CanToggleHdr;
    public bool IsEffectiveHdrEnabled
    {
        get => HdrEnabled && !IsDarkroomWorkflow;
        set { if (CanToggleHdr) HdrEnabled = value; }
    }
    public string HdrQuickToggleLabel => IsEffectiveHdrEnabled ? Loc.F($"HDR +{HdrLimitStops:0.0}") : "HDR";
    public string HdrStatusSummary => IsEffectiveHdrEnabled ? HdrQuickToggleLabel : "SDR";

    /// <summary>The toggle's hover text: what the control is, then where the roll stands on this display.</summary>
    public string HdrToggleTooltip => !CanToggleHdr ? HdrLimitHint :
        Loc.T("HDR 保留参考白以上的高光。上限决定导出峰值，预览会适配当前显示器。")
        + "\n" + HdrLimitHint;

    /// <summary>
    /// False for a LegacyV1 roll. Its rendering is frozen by D-013 and never reaches the
    /// parameterized terminal, so offering the toggle would let the user choose something that
    /// does nothing — which is exactly what happened before this existed.
    /// </summary>
    public bool CanChooseHdrPeak => !UsesLegacyColorPipeline;

    /// <summary>The slider's readout: stops, and the mastering peak they mean in nits (diffuse white 203, BT.2408).</summary>
    public string HdrLimitText => Loc.F($"+{_hdrLimitStops:0.0} 档 · {NitsForStops(_hdrLimitStops):0} nits");

    /// <summary>
    /// What the limit means on this display right now, under the slider.
    ///
    /// <para>
    /// The D-032 / D-036 consequence is stated here for the same reason D-023's restriction used
    /// to be: the control that sets the range is the right place to say what the range does.
    /// Under HDR the span-defined tone controls (highlights/shadows, curves) reach the limit — a
    /// curve's right end is the peak — so moving this slider re-grades them, which is not what it
    /// does in SDR; contrast, levels and saturation are anchored to SDR white and do not move.
    /// </para>
    /// </summary>
    public string HdrLimitHint
    {
        get
        {
            if (IsDarkroomWorkflow)
                return Loc.T("反射相纸为 SDR 动态范围，切回标准或电影 DI 后自动恢复原 HDR 设置。");

            if (UsesLegacyColorPipeline)
                return Loc.T("此卷使用 v1 管线，迁移到 DI v3 后可启用 HDR。");

            if (IsPositiveFilm)
                return Loc.T("HDR 上限限制输出峰值，不自动提亮光源。画面亮度由观片亮度控制。");

            if (!_hdrEnabled)
                return Loc.T("HDR 关闭：印相渲染，高光收进纸白。");

            string graded = CurrentFrame is { } frame &&
                            Stage2.HasDisplayReferredAdjustments(frame.Params)
                ? Loc.T("HDR 上限也是曲线右端。调整上限会改变高光、阴影和曲线的影调。")
                : string.Empty;

            string ignored = !CanChooseRenderWorkflow && (_outputSpaceIndex != 0 || _printLutIndex != 0)
                ? Loc.T("HDR 渲染使用扩展色域，整卷输出空间选择暂不生效。")
                : string.Empty;

            return DescribeDisplayFit(_hdrLimitStops)
                + (ignored.Length == 0 ? string.Empty : "\n" + ignored)
                + (graded.Length == 0 ? string.Empty : "\n" + graded);
        }
    }

    /// <summary>
    /// Where THIS display stops showing what the limit puts above SDR white.
    ///
    /// <para>
    /// The target's shoulder aims at <c>2^limit</c> times diffuse white; the panel shows up to
    /// <c>panelPeak / sdrWhite</c> times it (D-020, with the headroom from
    /// <c>IDXGIOutput6::GetDesc1</c>). Everything between those two numbers is soft-proofed into
    /// the panel's range (D-028) — the reason the user needs to see both numbers is that the
    /// export keeps the first.
    /// </para>
    /// </summary>
    private string DescribeDisplayFit(double targetStops)
    {
        if (_displayCapability is not { } display)
            return Loc.T("当前显示器不在 HDR 模式：这里的选择只影响导出，以及在 HDR 屏上的显示。");
        double displayStops = Math.Log2(display.Headroom);
        string fit = targetStops <= displayStops
            ? Loc.F($"上限 +{targetStops:0.0} 档可完整显示。")
            : displayStops > 0d
                ? Loc.F($"上限 +{targetStops:0.0} 档超出 {targetStops - displayStops:0.0} 档：预览把超出部分压进 +{displayStops:0.0} 档以内（高光软校样），导出不受影响；把 SDR 内容亮度调低可换到更多余量。")
                : Loc.F($"上限 +{targetStops:0.0} 档，此屏没有纸白之上的余量：预览裁切在纸白，导出不受影响。");
        if (display.PanelPeakNits is not { } panelPeak)
        {
            // macOS reports headroom as a ratio and never as nits: the EDR carrier is defined
            // relative to SDR white, so a ratio is the whole truth there, not a missing number.
            if (display.FailureReason is null && display.Headroom > 1f)
                return Loc.F($"此屏当前 EDR 余量 +{displayStops:0.0} 档（{display.Headroom:0.0}×，随亮度设置变化）。") + fit;
            return Loc.F($"显示器在 HDR 模式，但读不到面板峰值亮度（{display.FailureReason}），无法判断会不会裁。");
        }

        string tier = panelPeak >= 1000f ? "DisplayHDR 1000"
            : panelPeak >= 600f ? "DisplayHDR 600"
            : panelPeak >= 400f ? "DisplayHDR 400"
            : Loc.T("低于 DisplayHDR 400");
        string screen = Loc.F(
            $"此屏 ≈ {tier} 级（峰值 {panelPeak:0} nits），SDR 白 {display.SdrWhiteNits:0} nits → 余量 +{displayStops:0.0} 档（{display.Headroom:0.0}×）。");
        return screen + fit;
    }

    /// <summary>
    /// Adopts a roll's stored peak into the toggle and slider. Nothing is written back — loading
    /// is not an edit — but the next save will record the truth.
    /// </summary>
    private void SyncHdrPeak(double nits)
    {
        // What a v1 roll RENDERS is SDR whatever its file says, so that is what the controls show.
        if (UsesLegacyColorPipeline) nits = 0d;

        bool enabled = double.IsFinite(nits) && nits > OutputTarget.ReferenceWhiteNits;
        if (enabled)
        {
            // A peak outside the slider's range is pulled to its nearest end rather than refusing
            // to open the roll. Announced, because the picture will differ from the one that was
            // saved — and written through, so the file stops disagreeing with the controls.
            double stops = StopsForNits(nits);
            double clamped = Math.Clamp(stops, HdrLimitMinStops, HdrLimitMaxStops);
            if (Math.Abs(clamped - stops) > 1e-9)
            {
                foreach (RollFrame f in Frames) f.Params.HdrPeakNits = NitsForStops(clamped);
                if (Frames.Count > 0)
                {
                    MarkRollDirty();
                    StatusText = Loc.F($"HDR 上限 +{stops:0.0} 档（{nits:0} nits）超出本版本范围，本卷改按 +{clamped:0.0} 档——高光会与上次打开时不同。");
                }
            }
            _hdrLimitStops = clamped;
        }
        _hdrEnabled = enabled;
        OnPropertyChanged(nameof(HdrEnabled));
        OnPropertyChanged(nameof(IsEffectiveHdrEnabled));
        OnPropertyChanged(nameof(CanChooseOutputSpace));
        NotifyPrintLutContract();
        OnPropertyChanged(nameof(HdrLimitStops));
        NotifyHdrText();
    }

    // ══ 胶片风格（印片 LUT） ═══════════════════════════════════════════════════
    //
    // 与【输出空间】并列而不是并入其中，因为两者正交：LUT 决定画面被渲染成什么样，输出空间
    // 决定它被装进哪个容器。曾经把 "Kodak2383" 当成一个 ColorSpaceDef 塞进输出空间下拉——
    // 那是类型错误，三个色度坐标表达不了一张印片的响应，后来删掉了。
    //
    // 随程序发行的 LUT 文件夹（程序旁的 luts/，见 PrintLuts.BundledDir）排在最前面：Resolve 的
    // 六张 Rec709 Film Looks 加两张烘出来的标准 HDR 渲染。工程存的是 :luts/<文件名> 这样的
    // 记号而不是本机路径，所以换机器打开照样渲染。用户自己的 cube 放 per-user 的 LUT 文件夹
    // 按路径存，下拉里的名字取自各自文件的 TITLE。D-033 之前的 :kodak-2383 记号仍能解析。

    /// <summary>Cubes the picker offers, in order:
    /// 标准渲染 → 随程序发行的 → LUT 文件夹里的 → 选择文件…</summary>
    public ObservableCollection<string> PrintLutNames { get; } = new();
    public IReadOnlyList<PrintLutPickerItem> PrintLutItems { get; private set; } = [];
    private string? _lutFolder;
    private string[] _dropIns = [];
    private string[] _dropInFolders = [];
    internal string LutFolderPath => _lutFolder ?? Settings.LutDir;
    private Dictionary<string, string> _dropInCategories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The picker's shape: row 0 is the standard display rendering, then the built-in print
    /// stocks, then the drop-in folder, then whatever cubes the user picked before, then the
    /// "choose a file" verb.
    /// Only row 0 and the trailing verb are not paths, which is why the lookups below scan
    /// <c>1 .. Count-2</c>.
    ///
    /// A pure CST (Cineon log decoded, no rendering) briefly sat at row 1. It is gone from the
    /// pipeline too, not merely hidden here — an unrendered log plate is a step in someone else's
    /// grading pipeline rather than a look a roll picks, and it had no users. A roll naming the
    /// old <c>:cineon-log</c> sentinel now falls through to the standard rendering, which is what
    /// <see cref="ColorPipeline.ToOutputSpaceFor"/> does with any value that is not a resolvable
    /// cube.</summary>
    /// <summary>Full paths parallel to <see cref="PrintLutNames"/>; "" for 无.</summary>
    private readonly List<string> _printLutPaths = new();

    // Preserve the original declaration even while the picker is hidden and its cube is offline.
    private string _storedPrintLut = "";
    private string _storedPrintLutOutput = "";
    private int _printLutIndex;

    /// <summary>
    /// The roll's print-film emulation, as an index into <see cref="PrintLutNames"/>. The last
    /// entry is the "choose a file" action rather than a stock, so selecting it opens a dialog and
    /// the index lands wherever that ends up.
    ///
    /// Roll-uniform for the same reason the output space is: a strip whose frames used different
    /// stocks would be a contact sheet of incomparable renders.
    /// </summary>
    public int PrintLutIndex
    {
        get => _printLutIndex;
        set
        {
            if (!ShowPrintLutPicker || value < 0 || value >= PrintLutNames.Count) return;

            // The trailing "选择 .cube 文件…" row is a verb, not a choice.
            if (value == PrintLutNames.Count - 1)
            {
                OnPropertyChanged(nameof(PrintLutIndex));   // snap the box back
                _ = PickPrintLutAsync();
                return;
            }

            if (IsCinemaDiWorkflow)
            {
                if (value == 0) CinemaBranch = CinemaDiRenderBranch.DigitalCinema;
                else if (!IsFilmPrint || value != _printLutIndex) SelectStock(_printLutPaths[value], CurrentFrame?.FrameId);
                return;
            }
            if (_printLutIndex == value) return;
            if (value >= PrintLutItems.Count || !PrintLutItems[value].IsAvailable)
            {
                OnPropertyChanged(nameof(PrintLutIndex));
                return;
            }
            _printLutIndex = value;
            ApplyPrintLut(_printLutPaths[value]);
        }
    }

    private RenderWorkflowMode _renderWorkflow = RenderWorkflowMode.Native;
    public bool CanChooseRenderWorkflow => _colorPipelineVersion == ColorPipelineVersion.DiV3 && IsNegativeFilm;
    public bool IsModernWorkflow => CanChooseRenderWorkflow && _renderWorkflow == RenderWorkflowMode.Modern;
    public bool IsCinemaDiWorkflow => CanChooseRenderWorkflow && _renderWorkflow == RenderWorkflowMode.CinemaDi;
    public bool IsDarkroomWorkflow => CanChooseRenderWorkflow && _renderWorkflow == RenderWorkflowMode.Darkroom;
    public bool IsDarkroomMonochromePaper => IsDarkroomWorkflow && ActivePaper.IsMonochrome;
    public bool IsDarkroomColorPaper => IsDarkroomWorkflow && !IsDarkroomMonochromePaper;
    public bool ShowStandardFinish => !IsCinemaDiWorkflow && !IsDarkroomWorkflow;
    public bool ShowPrintLutPicker => IsNegativeFilm && (_colorPipelineVersion != ColorPipelineVersion.DiV3 || IsCinemaDiWorkflow);

    public RenderWorkflowMode RenderWorkflow
    {
        get => _renderWorkflow;
        set
        {
            if (!CanChooseRenderWorkflow || !Enum.IsDefined(value) || _renderWorkflow == value) return;
            using var batch = BeginUiBatch();
            CancelDarkroomRotationEdit();
            CancelDarkroomOpticalCropEdit();
            CloseAllDarkroomFloatingWindows();
            CommitLiveParams(CurrentFrame);
            if (Frames.Count > 0) BeginStructuralEdit();
            if (IsDiNodeTapActive || ShowLogView) Observe(PreviewObservationMode.Normal);
            _renderWorkflow = value;
            foreach (RollFrame frame in Frames)
            {
                frame.Params.RenderWorkflow = value;
                InvalidatePositiveThumbnail(frame);
            }
            if (_paramsLoaded && CurrentFrame is { } current) LoadParams(current.Params);
            else if (ShowPrintLutPicker) SyncPrintLut();
            NotifyDiControls();
            NotifyProjectDependencies();
            RestartThumbnails();
            _history.AdvanceVersion();
            if (Frames.Count > 0) ResetUndoAfterStructural();
        }
    }

    public int RenderWorkflowIndex
    {
        get => (int)RenderWorkflow;
        set => RenderWorkflow = (RenderWorkflowMode)value;
    }

    public string OutputTargetSummary => CanChooseRenderWorkflow
        ? IsEffectiveHdrEnabled ? Loc.F($"HDR +{HdrLimitStops:0.0}") : CurrentOutputSpace.Name + " · SDR"
        : RenderSettingsSummary;

    public string RenderSettingsSummary
    {
        get
        {
            if (IsDarkroomWorkflow) return Loc.F($"相纸放印 · {ActiveDarkroomPaperName} · {CurrentOutputSpace.Name}");
            string space = HdrEnabled ? Loc.T("不裁色域") : CurrentOutputSpace.Name;
            string range = HdrEnabled ? Loc.F($"HDR +{HdrLimitStops:0.0}") : "SDR";
            if (CanChooseRenderWorkflow)
            {
                string target = HdrEnabled ? range : space;
                if (!IsCinemaDiWorkflow) return Loc.F($"标准 · {target}");
                string stock = HasPrintLut ? PrintLutNames[PrintLutIndex] : Loc.T("现代数字电影");
                return Loc.F($"电影 DI · {stock} · {target}");
            }
            string look = IsPositiveFilm ? Loc.T("中性正片")
                : PrintLutNames.Count > 0 && PrintLutIndex >= 0 && PrintLutIndex < PrintLutNames.Count
                ? PrintLutNames[PrintLutIndex]
                : Loc.T("标准显示渲染");
            return Loc.F($"整卷渲染：{space} · {range} · {look}");
        }
    }

    /// <summary>What the selected entry is, shown under the picker.</summary>
    ///
    /// Entry 0 is NOT "no transform" — it is a display RENDERING, doing analytically the job a
    /// cube does (see ColorPipeline.CineonToDisplay). It used to be labelled 无（直通）, which read
    /// as "nothing happens here", and then 标准（Cineon → 输出空间）, which claimed to be a plain
    /// standard conversion. Neither was true: it folds in a response gamma and normalises the film
    /// base to black, which is a look, not a container change.
    ///
    /// It does not name Rec709, because the conversion lands in whatever the OUTPUT SPACE picker
    /// says — naming a fixed space here would contradict the control beside it.
    ///
    /// Row 1 was the pure CST and is now the first cube; the switch below therefore has no
    /// special case left between the standard rendering and the stocks.
    public string PrintLutHint => IsPositiveFilm
        ? Loc.T("中性 RAW：恢复白平衡，不叠加风格曲线。")
        : (ShowPrintLutPicker ? _printLutIndex : 0) switch
    {
        0 => Loc.T("标准显示渲染：解 Cineon 编码并套用显示渲染（响应 gamma 0.6，片基归零）。想直接看片子就用它。"),
        _ => Loc.F($"印片模拟：{PrintLutNames[_printLutIndex]}。反差与色彩由该胶片决定，帧编辑在它之后。"),
    };

    // ══ LUT 合同（D-033） ══════════════════════════════════════════════════════
    //
    // .cube 文件不携带色彩空间。输入这一端没有选择：本程序的图像处理基于 Cineon，喂给 cube 的
    // 永远是 Cineon（LutInputEncoding 只有这一个成员）。要声明的只有输出——LUT 出来的是什么
    // 编码：Rec.709 2.4 / DCI-P3 2.6 / sRGB（SDR 印片，两种状态下都能用：SDR 下就是渲染本身，
    // HDR 下取它的颜色、影调由解析肩部打开，D-034）或 Rec.2100 PQ（HDR LUT，只在 HDR 下能用）。
    //
    private static readonly LutOutputEncoding[] LutOutputs =
    {
        LutOutputEncoding.Rec709,
        LutOutputEncoding.DciP3,
        LutOutputEncoding.Srgb,
        LutOutputEncoding.Rec2020Pq,   // the dropdown shows this row only while HDR is on
    };

    private static string ShortName(LutOutputEncoding e) => e switch
    {
        LutOutputEncoding.Rec709 => "Rec.709 2.4",
        LutOutputEncoding.DciP3 => "DCI-P3 2.6",
        LutOutputEncoding.Srgb => "sRGB",
        LutOutputEncoding.Rec2020Pq => "Rec.2100 PQ",
        _ => Loc.T("请选择输出编码"),
    };

    private LutOutputEncoding _printLutOutput = LutOutputEncoding.Unknown;

    /// <summary>Whether a cube (not the standard rendering, not the "choose a file" verb) is selected.</summary>
    public bool HasPrintLut => (!IsCinemaDiWorkflow || IsFilmPrint) && _printLutIndex > 0 && _printLutIndex < PrintLutNames.Count - 1;

    /// <summary>
    /// Whether the output declaration is offered at all. Only for a cube whose header declares
    /// NOTHING — a LUT generated from a Resolve grade. A cube whose header names its output
    /// (Resolve's film looks: "Display: ITU-Rec.709, Gamma 2.4") has stated a fact about
    /// itself, and offering to override it only invites reading gamma-2.4 code values as
    /// absolute PQ luminance, which is what the user saw when they tried. Also never on a
    /// legacy roll: the frozen v1 exit only ever knew Rec709 out (D-013).
    /// </summary>
    public bool CanEditPrintLutContract =>
        HasLutImport ? _lutDraft!.Lut.OutputEncoding == LutOutputEncoding.Unknown :
        ShowPrintLutPicker && HasPrintLut && !UsesLegacyColorPipeline
        && HeaderOutput(_printLutPaths[_printLutIndex]) == LutOutputEncoding.Unknown;

    /// <summary>The declared output as the name <see cref="FrameParams.PrintLutOutput"/> stores.</summary>
    private string PrintLutOutputName => _printLutOutput.ToString();

    /// <summary>The declared output, as an index into the flyout's rows.</summary>
    public int PrintLutOutputIndex
    {
        get => Array.IndexOf(LutOutputs, _lutDraft?.Output ?? _printLutOutput);
        set
        {
            // The selector can report -1 while its selection is being reset.
            if (!ShowPrintLutPicker || value < 0 || value >= LutOutputs.Length) return;
            var output = LutOutputs[value];
            if (_lutDraft != null)
            {
                if (_lutDraft.Lut.OutputEncoding != LutOutputEncoding.Unknown) return;
                _lutDraft = _lutDraft with { Output = output };
                OnPropertyChanged(nameof(IsPqDraft));
                OnPropertyChanged(nameof(RequiresDerivedSdr));
                OnPropertyChanged(nameof(LutImportTitle));
                OnPropertyChanged(nameof(PrintLutOutputIndex));
                return;
            }
            if (output == _printLutOutput) return;
            _printLutOutput = output;
            WritePrintLutContract();
        }
    }

    /// <summary>The declaration in one line, for the button that opens the dropdown.</summary>
    public string PrintLutContractText => Loc.F($"输出 {ShortName(_printLutOutput)}");

    /// <summary>
    /// Says when the chosen cube is NOT being applied — an HDR LUT on a roll with HDR off
    /// (D-033) — and, while HDR is on with a print stock, that the render is the print's colour
    /// with the HDR tone (D-034). Empty otherwise. Shown beside the picker so the user is never
    /// looking at a selected stock and a picture that does not carry it.
    /// </summary>
    public string PrintLutTargetNote
    {
        get
        {
            if (IsFilmPrint && !HasPrintLut && !HasLutImport) return Loc.T("拷贝片不可用，请重新链接。");
            if (HasLutImport) return Loc.T("请确认输入和输出编码，应用前保留当前成像。");
            if (HasCreativeLook && CreativeBypassed) return Loc.T("LUT 不适用于当前模式");
            if (!ShowPrintLutPicker || !HasPrintLut) return "";
            bool hdrLut = _printLutOutput == LutOutputEncoding.Rec2020Pq;
            CubeLut? lut = PrintLuts.Resolve(_printLutPaths[_printLutIndex]);
            var notes = new List<string>();
            if (IsFilmPrint && PrintStockCatalog.Find(_storedPrintLut) != null)
                return Loc.T("配对 HDR") + " · Rec.709 / BT.2020 PQ 1000";
            if (IsFilmPrint && hdrLut && _cinemaDiSettings.ExternalContract is { } pq)
                return _hdrEnabled ? Loc.T("原生 HDR") : pq.DeriveSdr ? Loc.T("派生 SDR") : Loc.T("需要派生 SDR");
            if (!_hdrEnabled && hdrLut) notes.Add(Loc.T("让位：HDR LUT 不参与 SDR 渲染"));
            else if (_hdrEnabled && !hdrLut)
                notes.Add(_colorPipelineVersion == ColorPipelineVersion.DiV3
                    ? Loc.T("印片色 · 单调 HDR 影调") : Loc.T("印片色 · HDR 影调"));
            if (IsFilmPrint && !PrintLuts.IsBuiltin(_storedPrintLut) && _cinemaDiSettings.ExternalContract == null &&
                !string.IsNullOrEmpty(_storedPrintLutOutput)) notes.Add(Loc.T("旧版输出声明，请核对"));
            if (lut is { HasDeclaredInput: false } && _cinemaDiSettings.ExternalContract == null)
                notes.Add(Loc.T("未声明输入编码（按 Cineon 印片密度处理）"));
            return string.Join(" · ", notes);
        }
    }

    /// <summary>The contract the render is using for the roll's cube, or null when there is none.</summary>
    private LutContract? ActivePrintLutContract() =>
        ShowPrintLutPicker && HasPrintLut ? new LutContract(LutInputEncoding.Cineon, _printLutOutput, _colorPipelineVersion) : null;

    // Never infer a transfer function from the display target or the previous stock.
    private LutOutputEncoding PrefillOutput(string path, FrameParams? roll)
    {
        CubeLut? lut = PrintLuts.Resolve(path);
        LutOutputEncoding o = lut is null
            ? LutOutputEncoding.Unknown
            : roll?.LutContractFor(lut).Output ?? lut.OutputEncoding;
        return o;
    }

    /// <summary>What the cube's own header says, or Unknown — used to decide which state's list it belongs in.</summary>
    private static LutOutputEncoding HeaderOutput(string path) =>
        PrintLuts.Resolve(path)?.OutputEncoding ?? LutOutputEncoding.Unknown;

    /// <summary>
    /// Whether a cube with this header belongs in the picker under the roll's current state:
    /// everything under HDR (a print stock is its colour, D-034; a PQ LUT is the rendering,
    /// D-033); everything but a PQ LUT under SDR, where it would only stand aside.
    /// </summary>
    private bool OfferedInCurrentState(LutOutputEncoding header) =>
        header != LutOutputEncoding.Rec2020Pq || _hdrEnabled;

    private void SetContractOutput(LutOutputEncoding o)
    {
        _printLutOutput = o;
        NotifyPrintLutContract();
    }

    private void NotifyPrintLutContract()
    {
        OnPropertyChanged(nameof(PrintLutOutputIndex));
        OnPropertyChanged(nameof(PrintLutContractText));
        OnPropertyChanged(nameof(PrintLutTargetNote));
        OnPropertyChanged(nameof(HasPrintLut));
        OnPropertyChanged(nameof(CanEditPrintLutContract));
        OnPropertyChanged(nameof(ShowLutOutput));
    }

    /// <summary>
    /// Writes the picker's output declaration to every frame and re-renders. Roll-uniform like
    /// the cube itself. Stage 2 is NOT reset here, unlike <see cref="ApplyPrintLut"/>: trying
    /// the three outputs to see which one the file was made for is the normal use, and losing
    /// the grade on each try would make that unusable.
    /// </summary>
    private void WritePrintLutContract()
    {
        if (IsCinemaDiWorkflow)
        {
            CommitUndo();
            if (_cinemaDiSettings.ExternalContract is { } contract)
                _cinemaDiSettings.ExternalContract = contract with { Output = PrintLutOutputName };
            _storedPrintLutOutput = PrintLutOutputName;
            StoreCurrentLut();
            NotifyPrintLutContract();
            return;
        }
        _storedPrintLutOutput = PrintLutOutputName;
        foreach (RollFrame f in Frames) f.Params.PrintLutOutput = _storedPrintLutOutput;
        if (Frames.Count > 0) MarkRollDirty();
        NotifyPrintLutContract();
        RebuildThumbnails();
        ScheduleRender();
    }

    /// <summary>
    /// Writes the chosen cube to every frame and re-renders the roll. Stage 2 is CARRIED OVER.
    ///
    /// It used to be reset on every switch, on the argument that Stage 2 runs after the display
    /// rendering and its numbers are relative to that render's zero, so a grade fitted to one
    /// look is a different correction on another. True — and the user asked for the opposite
    /// anyway (2026-09-13): comparing stocks on a frame you have already graded is the normal
    /// use, and losing the grade on each switch made that unusable. The numbers are re-read
    /// against the new render, which is exactly what "在当前输出空间里调这么多" already means for
    /// a change of output space; a stock is a bigger change of the same kind, not a different
    /// kind. The calibration is untouched throughout: it describes the NEGATIVE.
    ///
    /// NO PATH GETS AUTO-LEVELS either: every rendering places its own ends (a print's ends are
    /// its own and deliberately not 0 and 1 — on Kodak 2383 code 685 renders at 0.880 and code
    /// 95 at 0.037; that toe and shoulder ARE the look), so measuring the result and stretching
    /// it back to 0..1 would override the very thing the user just chose.
    ///
    /// Undo still covers the switch: the roll's params are snapshotted before it.
    /// </summary>
    private void ApplyPrintLut(string path)
    {
        CommitLiveParams(CurrentFrame);   // fold the live sliders in so they travel with the switch
        CommitUndo();

        // The declaration travels with the cube: a new file gets its own header's prefill (or
        // the convention for the roll's state), never the previous cube's declaration.
        LutOutputEncoding output = PrefillOutput(path, roll: null);
        _storedPrintLut = path;
        _storedPrintLutOutput = string.IsNullOrEmpty(path) ? "" : output.ToString();
        if (IsCinemaDiWorkflow) StoreCurrentLut();
        else
        {
            foreach (RollFrame f in Frames)
            {
                f.Params.PrintLut = path;
                f.Params.PrintLutOutput = _storedPrintLutOutput;
            }
            if (Frames.Count > 0) MarkRollDirty();
        }
        SetContractOutput(output);
        NotifyProjectDependencies();

        OnPropertyChanged(nameof(PrintLutIndex));
        OnPropertyChanged(nameof(PrintLutHint));
        OnPropertyChanged(nameof(RenderSettingsSummary));
        OnPropertyChanged(nameof(OutputTargetSummary));
        NotifyPrintLutContract();

        // Thumbnails change too — this alters what each frame IS, not how it is shown.
        if (IsCinemaDiWorkflow) return;
        RebuildThumbnails();
        ScheduleRender();
    }

    private void StoreCurrentLut()
    {
        _cinemaDiSettings.PrintLut = _storedPrintLut;
        _cinemaDiSettings.PrintLutOutput = _storedPrintLutOutput;
        if (CurrentFrame is not { } frame) return;
        frame.Params.CinemaDiSettings.ExternalContract = _cinemaDiSettings.ExternalContract;
        frame.Params.CinemaDiSettings.PrintLut = _storedPrintLut;
        frame.Params.PrintLutOutput = _storedPrintLutOutput;
        frame.RefreshText();
        InvalidatePositiveThumbnail(frame);
        MarkEdit();
        CommitUndo();
        NotifyProjectDependencies();
        ScheduleRender(markEdit: false);
    }

    public void ApplyPrintLutToRoll() => CopyPrintLut(false);
    public void ApplyPrintLutToTargets() => CopyPrintLut(HasFrameSelection);
    private RollFrame[] CinemaSyncTargets(bool selected) =>
        !IsCinemaDiWorkflow || CurrentFrame is null ? [] : FrameScope.OtherFrames(Frames, CurrentFrame, selected)
            .Where(f => f.Params.CinemaDiSettings.RenderBranch != CinemaBranch ||
                (IsFilmPrint ? f.Params.PrintLut != _storedPrintLut || f.Params.PrintLutOutput != _storedPrintLutOutput
                    || f.Params.CinemaDiSettings.ExternalContract != _cinemaDiSettings.ExternalContract
                    : f.Params.CinemaDiSettings.DigitalDrt != _cinemaDiSettings.DigitalDrt
                    || f.Params.CinemaDiSettings.Aces2Reference != _cinemaDiSettings.Aces2Reference
                    || f.Params.CinemaDiSettings.DigitalCreativeContract != _cinemaDiSettings.DigitalCreativeContract
                    || f.Params.CinemaDiSettings.DigitalCreativeLut != _cinemaDiSettings.DigitalCreativeLut
                    || f.Params.CinemaDiSettings.DigitalCreativeLutStrength != DigitalCreativeLutStrength)).ToArray();

    public bool HasCinemaRollSyncTargets => CinemaSyncTargets(false).Length > 0;
    public string CinemaRollSyncSummary => CinemaSyncTargets(false).Length switch
    {
        0 => Loc.T("所有帧已是最新状态"),
        int count when IsFilmPrint => Loc.F($"将更新其他 {count} 帧：分支、拷贝片、输出声明。"),
        int count => Loc.F($"将更新其他 {count} 帧：分支、数字渲染引擎/基准、创意 LUT 与强度。")
    };

    internal void NotifyCinemaRollSync()
    {
        OnPropertyChanged(nameof(CinemaRollSyncSummary));
        OnPropertyChanged(nameof(HasCinemaRollSyncTargets));
    }

    private void CopyPrintLut(bool selected)
    {
        if (!IsCinemaDiWorkflow || CurrentFrame is null) return;
        var targets = CinemaSyncTargets(selected);
        if (targets.Length == 0) { StatusText = Loc.T("没有需要更新的 LUT。"); return; }
        if (!TryApplyBatch(targets, p =>
        {
            CopyBranch(_cinemaDiSettings, p.CinemaDiSettings);
        }, CurrentFrame)) return;
        RestartThumbnails();
        NotifyCinemaRollSync();
        StatusText = Loc.F($"已同步 LUT 到 {targets.Length} 帧。");
    }

    private bool _printLutListDirty;
    private IReadOnlyList<LutFileEntry> _userLutEntries = [];
    public int UserLutCount => _dropIns.Length;
    public int UserLutFolderCount => _dropInFolders.Length;

    internal IReadOnlyList<LutFileEntry> ScanUserLutEntries(string? folder = null)
    {
        RefreshPrintLuts(folder ?? LutFolderPath);
        return _userLutEntries;
    }

    private bool ScanLutLibrary(string folder)
    {
        _lutFolder = folder;
        var folders = PrintLuts.ScanUserFolders(_lutFolder).ToArray();
        bool foldersChanged = !_dropInFolders.SequenceEqual(folders, StringComparer.Ordinal);
        _dropInFolders = folders;
        var scanned = PrintLuts.ScanUserFolder(_lutFolder);
        _dropIns = scanned.Select(e => e.FullPath).ToArray();
        _dropInCategories = scanned.ToDictionary(e => e.FullPath, e => e.Category, StringComparer.OrdinalIgnoreCase);
        _userLutEntries = scanned;
        OnPropertyChanged(nameof(UserLutCount));
        OnPropertyChanged(nameof(UserLutFolderCount));
        return foldersChanged;
    }

    /// <summary>The SDR/HDR state the picker's rows were last filtered for; null = never built.</summary>
    private bool? _printLutListForHdr;
    private bool _printLutListForCinemaDi;

    private void RebuildPrintLutList(string active, bool refresh = false, string? folder = null)
    {
        // Selecting an EXISTING entry must not touch the collection. Clearing an ObservableCollection
        // that a ComboBox is bound to drives its SelectedIndex to -1, and -1 renders as an empty
        // box — so rebuilding on every frame load blanked the picker even though the roll's LUT
        // was unchanged and still rendering. Frame switches are the common case and they never
        // change the list, only which row is current.
        // Row 0 is the standard display rendering, which "" already selects above, so a path
        // lookup starts at 1 — that includes the BUNDLED rows, whose sentinels are perfectly
        // findable paths. The trailing "choose a file" verb is excluded as before.
        //
        bool rebuild = _printLutListDirty || refresh || _printLutPaths.Count == 0 || _printLutListForHdr != _hdrEnabled
            || _printLutListForCinemaDi != IsCinemaDiWorkflow;
        int existing = rebuild ? -1
            : string.IsNullOrWhiteSpace(active) ? 0
            : _printLutPaths.FindIndex(1, Math.Max(_printLutPaths.Count - 2, 0),
                                       p => p.Equals(active, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            if (_printLutIndex != existing)
            {
                _printLutIndex = existing;
                OnPropertyChanged(nameof(PrintLutIndex));
                OnPropertyChanged(nameof(PrintLutHint));
            }
            return;
        }

        _printLutListForHdr = _hdrEnabled;
        _printLutListForCinemaDi = IsCinemaDiWorkflow;
        var names = new List<string>();
        var ids = new List<string>();

        names.Add(IsCinemaDiWorkflow ? Loc.T("现代数字电影") : Loc.T("标准显示渲染（CST + 显示渲染）"));
        ids.Add("");

        // The shipped folder first — Resolve's film looks. Stored as :luts/ sentinels, so they
        // are as portable as the old embedded pair was.
        foreach ((string id, string name) in PrintLuts.Bundled())
        {
            names.Add(name);
            // The legacy sentinel and its bundled filename denote the same embedded stock.
            ids.Add(PrintLuts.Builtins.FirstOrDefault(b => b.Id == active && b.Name == name).Id ?? id);
        }

        if (IsCinemaDiWorkflow)
            foreach (var stock in PrintStockCatalog.Stocks)
            {
                names.Add(stock.Name);
                ids.Add(stock.Id);
            }

        bool foldersChanged = ScanLutLibrary(folder ?? LutFolderPath);
        _printLutListDirty = false;
        var paths = _dropIns.ToList();
        if (!string.IsNullOrWhiteSpace(active)
            && !ids.Contains(active, StringComparer.OrdinalIgnoreCase)
            && !paths.Contains(active, StringComparer.OrdinalIgnoreCase))
            paths.Insert(0, active);

        foreach (string p in paths)
        {
            string title = PrintLutMetadata.Read(p).Title;
            names.Add(_dropInCategories.TryGetValue(p, out var folderName) && folderName.Length > 0
                ? $"{folderName} / {title}" : title);
            ids.Add(p);
        }

        names.Add(Loc.T("选择 .cube 文件…"));
        ids.Add("");

        var items = ids.Select((path, index) =>
        {
            var state = path.Length == 0 || IsCinemaDiWorkflow ? LutAvailability.Ready :
                PrintLutMetadata.EvaluateLutAvailability(PrintLutMetadata.Read(path), RenderWorkflowMode.Modern,
                    CinemaDiRenderBranch.FilmPrint, HdrEnabled);
            return new PrintLutPickerItem(names[index] + (state.IsAvailable ? "" : " · " + state.ShortBadge),
                state.IsAvailable, state.DetailReason);
        }).ToArray();
        bool itemsChanged = !items.SequenceEqual(PrintLutItems);
        int i = ids.FindIndex(1, ids.Count - 2, p => p.Equals(active, StringComparison.OrdinalIgnoreCase));
        int index = string.IsNullOrWhiteSpace(active) ? 0 : (i < 0 ? 0 : i);

        // Only touch the bound collection when the rows actually changed. Clearing it drives
        // the ComboBox's SelectedIndex to -1 and the box goes blank until the posted
        // notification below lands; the HDR toggle rebuilds on every flip and, with no HDR LUT
        // installed, produces the very same rows — so it must not clear anything.
        if (!itemsChanged && ids.SequenceEqual(_printLutPaths, StringComparer.OrdinalIgnoreCase)
            && names.SequenceEqual(PrintLutNames, StringComparer.Ordinal))
        {
            if (_printLutIndex != index)
            {
                _printLutIndex = index;
                OnPropertyChanged(nameof(PrintLutIndex));
                OnPropertyChanged(nameof(PrintLutHint));
            }
            if (refresh || foldersChanged) NotifyLutCategories();
            return;
        }

        PrintLutNames.Clear();
        _printLutPaths.Clear();
        foreach (string n in names) PrintLutNames.Add(n);
        _printLutPaths.AddRange(ids);
        _printLutIndex = index;
        PrintLutItems = items;
        NotifyLutCategories();
        OnPropertyChanged(nameof(PrintLutItems));

        // Posted rather than raised inline. The collection change above reaches the ComboBox
        // first and resets its selection to -1; a notification raised in the same turn is
        // overwritten by that reset and the box is left blank. Queuing it puts the selection
        // back after the items have settled.
        OnPropertyChanged(nameof(PrintLutIndex));
        OnPropertyChanged(nameof(PrintLutHint));
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(PrintLutIndex));
            OnPropertyChanged(nameof(PrintLutHint));
        }, DispatcherPriority.Loaded);
    }

    // Merely loading a frame never changes its declaration.
    private void SyncPrintLut(FrameParams? parameters = null)
    {
        string path = IsCinemaDiWorkflow && !IsFilmPrint ? "" : _storedPrintLut;
        RebuildPrintLutList(path);
        if (string.IsNullOrWhiteSpace(path))
        {
            SetContractOutput(LutOutputEncoding.Unknown);
            return;
        }

        var p = parameters ?? CurrentFrame?.Params ?? new FrameParams { PrintLutOutput = _storedPrintLutOutput };
        LutOutputEncoding o = PrefillOutput(path, p);
        SetContractOutput(o);
    }

    /// <summary>
    /// Asks for a .cube and adopts it. Validation happens here, where there is a user to tell:
    /// the render path silently degrades to pass-through, which is right for rendering and wrong
    /// for the moment someone hands us a file.
    /// </summary>
    public Task PickPrintLutAsync() => PickLutAsync(creative: false);
    public Task PickCinemaLutAsync() => PickLutAsync(creative: !IsFilmPrint);

    private async Task PickLutAsync(bool creative)
    {
        if (!ShowPrintLutPicker || (PickLutFileAsync is null && PickFileAsync is null)) return;
        var targetFrameId = CurrentFrame?.FrameId;
        var branchBefore = CinemaBranch;
        var rollBefore = _roll;
        var workflowBefore = _renderWorkflow;
        var pipelineBefore = _colorPipelineVersion;
        string? path = PickLutFileAsync != null ? await PickLutFileAsync(creative) : await PickFileAsync!();
        if (_disposed || !ReferenceEquals(_roll, rollBefore) || _renderWorkflow != workflowBefore || _colorPipelineVersion != pipelineBefore)
        {
            StatusText = Loc.T("胶卷或流程已更改，未应用 LUT。");
            return;
        }
        if (!ShowPrintLutPicker || string.IsNullOrWhiteSpace(path)) return;

        if (IsCinemaDiWorkflow)
        {
            if (CurrentFrame?.FrameId == targetFrameId && CinemaBranch != branchBefore) return;
            SelectStock(path, targetFrameId, creative);
            return;
        }
        try
        {
            var lut = PrintLuts.Validate(path);
            if (!OfferedInCurrentState(lut.OutputEncoding)) throw new InvalidDataException("HDR LUT requires HDR.");
            RebuildPrintLutList(path);
            ApplyPrintLut(path);
        }
        catch (Exception ex) { StatusText = Loc.F($"无法载入 LUT：{ex.Message}"); }
    }

    private sealed record LutDraft(string Path, CubeLut Lut, Guid? FrameId, LutOutputEncoding Output,
        bool Creative, LutInputEncoding? Input);
    private LutDraft? _lutDraft;
    public bool CopyImportedLutToLibrary { get; set; }
    public bool CanCopyImportedLutToLibrary => _lutDraft is { } d && !IsPathUnderLutFolder(d.Path);
    public string CopyImportedLutLabel => SelectedLutCategoryKey.StartsWith("folder:", StringComparison.Ordinal)
        ? Loc.F($"复制到「{SelectedLutCategoryKey[7..]}」文件夹") : Loc.T("复制到用户 LUT 文件夹");
    public bool HasLutImport => _lutDraft != null;
    public bool ShowDigitalInfo => !IsFilmPrint && !HasLutImport;
    public bool ShowStockCards => IsCinemaDiWorkflow;
    public string LutDraftTargetLabel => _lutDraft is { } draft && Frames.FirstOrDefault(f => f.FrameId == draft.FrameId) is { } frame
        ? $"#{Frames.IndexOf(frame) + 1}" : "";
    public string LutDraftFile => _lutDraft is { } d ? $"{Path.GetFileName(d.Path)} · {d.Lut.Size}³" : "";
    public string LutDraftTitle => _lutDraft is { } d ? $"{d.Lut.Title} · {d.Lut.Size}³" : "";
    public bool LutInputLocked => _lutDraft?.Lut.HasDeclaredInput == true;
    public bool LutOutputLocked => _lutDraft is { Lut.OutputEncoding: not LutOutputEncoding.Unknown };
    public string LutDraftInput => _lutDraft?.Lut.DeclaredInputText ?? Loc.T("输入未声明");
    public string LutDraftOutput => LutOutputLocked ? ShortName(_lutDraft!.Lut.OutputEncoding) : Loc.T("输出未声明");
    public bool IsCreativeDraft => _lutDraft is { Creative: true };
    public bool ShowLutOutput => HasLutImport || CanEditPrintLutContract;
    public bool NeedsCreativeInput => _lutDraft is { Creative: true, Lut.HasDeclaredInput: false };
    public bool NeedsCineonConfirmation => _lutDraft is { Creative: false, Lut.HasDeclaredInput: false };
    public int CreativeInputIndex
    {
        get => _lutDraft?.Input is { } input ? (int)input - 1 : -1;
        set
        {
            if (!NeedsCreativeInput || value is < 0 or > 2 || (value == 2) != HdrEnabled) return;
            _lutDraft = _lutDraft! with { Input = (LutInputEncoding)(value + 1) };
            OnPropertyChanged();
        }
    }
    public bool ConfirmCineonInput { get; set; }
    public bool RequiresDerivedSdr => IsPqDraft && !IsCreativeDraft && !HdrEnabled;
    public bool IsPqDraft => _lutDraft?.Output == LutOutputEncoding.Rec2020Pq;
    public bool ConfirmDerivedSdr { get; set; }
    public double LutMasterPeak { get; set; } = 1000;
    public string LutImportTitle => _lutDraft is { } draft
        ? $"{draft.Lut.Title} · {draft.Lut.Size}³ · {ShortName(draft.Output)}" : "";

    private void NotifyLutDraft()
    {
        OnPropertyChanged(nameof(HasLutImport));
        OnPropertyChanged(nameof(LutDraftTargetLabel));
        OnPropertyChanged(nameof(LutDraftFile));
        OnPropertyChanged(nameof(LutDraftTitle));
        OnPropertyChanged(nameof(LutInputLocked));
        OnPropertyChanged(nameof(LutOutputLocked));
        OnPropertyChanged(nameof(LutDraftInput));
        OnPropertyChanged(nameof(LutDraftOutput));
        OnPropertyChanged(nameof(CopyImportedLutToLibrary));
        OnPropertyChanged(nameof(CanCopyImportedLutToLibrary));
        OnPropertyChanged(nameof(CopyImportedLutLabel));
        OnPropertyChanged(nameof(ShowLutCategories));
        OnPropertyChanged(nameof(IsCreativeDraft));
        OnPropertyChanged(nameof(NeedsCreativeInput));
        OnPropertyChanged(nameof(CreativeInputIndex));
        OnPropertyChanged(nameof(ShowCreativeStrength));
        OnPropertyChanged(nameof(ShowDigitalInfo));
        OnPropertyChanged(nameof(ShowAces2Controls));
        OnPropertyChanged(nameof(ShowStockCards));
        OnPropertyChanged(nameof(NeedsCineonConfirmation));
        OnPropertyChanged(nameof(ConfirmCineonInput));
        OnPropertyChanged(nameof(IsPqDraft));
        OnPropertyChanged(nameof(RequiresDerivedSdr));
        OnPropertyChanged(nameof(ConfirmDerivedSdr));
        OnPropertyChanged(nameof(LutMasterPeak));
        OnPropertyChanged(nameof(LutImportTitle));
        NotifyPrintLutContract();
    }

    public void CancelLutImport()
    {
        CopyImportedLutToLibrary = false;
        if (_lutDraft == null) return;
        _lutDraft = null;
        ConfirmCineonInput = ConfirmDerivedSdr = false;
        LutMasterPeak = 1000;
        NotifyLutDraft();
    }

    private void SelectStock(string path, Guid? frameId, bool creative = false)
    {
        try
        {
            CancelLutImport();
            if (PrintLuts.IsBuiltin(path))
            {
                if (creative) throw new InvalidDataException(Loc.T("Cineon 拷贝片 LUT，请切至「模拟拷贝片」分支使用"));
                var stock = PrintLuts.Resolve(path) ?? throw new InvalidDataException("Stock unavailable.");
                ChangeCinemaBranch(CinemaDiRenderBranch.FilmPrint, path, stock.OutputEncoding.ToString());
                return;
            }
            var availability = PrintLutMetadata.EvaluateLutAvailability(PrintLutMetadata.Read(path),
                RenderWorkflowMode.CinemaDi, creative ? CinemaDiRenderBranch.DigitalCinema : CinemaDiRenderBranch.FilmPrint,
                HdrEnabled);
            if (!availability.IsAvailable) throw new InvalidDataException(availability.DetailReason);
            var lut = PrintLuts.ReadDetached(path);
            if (lut.ImportError is { } error) throw new InvalidDataException(error);
            _lutDraft = new(path, lut, frameId, lut.OutputEncoding, creative,
                creative && lut.HasDeclaredInput ? lut.InputEncoding : null);
            ConfirmCineonInput = lut.HasDeclaredInput;
            bool peakExceedsDefault = !creative && lut.OutputEncoding == LutOutputEncoding.Rec2020Pq
                && (lut.MinimumCode < 0 || lut.MaximumCode > Pq.FromNits((float)LutMasterPeak) + 1e-5f);
            if (peakExceedsDefault)
                StatusText = Loc.T("PQ LUT 码值高于 1000 nit，请确认母版峰值亮度后应用。");
            else if (!availability.NeedsConfirmation)
                ConfirmLutImport();
            if (HasLutImport) NotifyLutDraft();
        }
        catch (Exception ex) { StatusText = Loc.F($"无法载入 LUT：{ex.Message}"); }
    }

    public void ConfirmLutImport()
    {
        if (_lutDraft is not { } draft || !IsCinemaDiWorkflow) return;
        try
        {
            ExternalCreativeLutContract? look = null;
            ExternalPrintContract? contract = null;
            if (draft.Creative)
            {
                if (draft.Input is not { } input || (input == LutInputEncoding.Rec2020Pq) != HdrEnabled)
                    throw new InvalidDataException(Loc.T("请选择与当前输出模式匹配的输入编码。"));
                look = PrintLuts.ConfirmCreativeImport(draft.Lut, input, draft.Output, LutMasterPeak);
            }
            else contract = PrintLuts.ConfirmImport(draft.Lut, ConfirmCineonInput, draft.Output);
            if (IsPqDraft && contract != null)
            {
                if (RequiresDerivedSdr && !ConfirmDerivedSdr) throw new InvalidDataException(Loc.T("需要派生 SDR"));
                if (LutMasterPeak is not (> 203 and <= 10000)) throw new InvalidDataException("203 < PQ ≤ 10000 nits");
                contract = contract with { DeriveSdr = ConfirmDerivedSdr, MasterPeakNits = LutMasterPeak };
            }
            contract?.Verify(draft.Lut, draft.Path, contract.Output);
            look?.Verify(draft.Lut, draft.Path);
            var target = Frames.FirstOrDefault(f => f.FrameId == draft.FrameId);
            if (draft.FrameId != null && target == null) { CancelLutImport(); StatusText = Loc.T("目标帧已移除，未应用 LUT。"); return; }
            if (CopyImportedLutToLibrary && CanCopyImportedLutToLibrary)
            {
                string category = SelectedLutCategoryKey.StartsWith("folder:", StringComparison.Ordinal)
                    ? SelectedLutCategoryKey[7..] : "";
                string copied = PrintLuts.PlaceLutInCategory(LutFolderPath, draft.Path, category, copy: true);
                var lut = PrintLuts.ReadDetached(copied);
                contract?.Verify(lut, copied, contract.Output);
                look?.Verify(lut, copied);
                draft = draft with { Path = copied, Lut = lut };
            }
            PrintLuts.PublishImport(draft.Path, draft.Lut);
            RefreshPrintLuts(LutFolderPath);
            CancelLutImport();
            var branch = draft.Creative ? CinemaDiRenderBranch.DigitalCinema : CinemaDiRenderBranch.FilmPrint;
            if (target == CurrentFrame)
                ChangeCinemaBranch(branch, draft.Path, contract?.Output, contract, look);
            else if (target != null)
            {
                CommitUndo();
                var cinema = target.Params.CinemaDiSettings;
                cinema.SwitchBranch(branch);
                if (look != null)
                {
                    cinema.DigitalCreativeLut = draft.Path;
                    cinema.DigitalCreativeContract = look;
                    cinema.DigitalCreativeLutStrength = 1;
                }
                else
                {
                    cinema.PrintLut = draft.Path;
                    cinema.PrintLutOutput = contract!.Output;
                    cinema.ExternalContract = contract;
                }
                InvalidatePositiveThumbnail(target);
                MarkEdit();
                CommitUndo();
                NotifyProjectDependencies();
                RestartThumbnails();
            }
            RevealPickedLutCategory(draft.Path);
        }
        catch (Exception ex) { StatusText = Loc.F($"无法载入 LUT：{ex.Message}"); }
    }

    /// <summary>Supplied by the view: shows a .cube open dialog, null if cancelled.</summary>
    public Func<bool, Task<string?>>? PickLutFileAsync { get; set; }
    public Func<Task<string?>>? PickFileAsync { get; set; }

    /// <summary>What the selected output space is for, shown under the picker.</summary>
    public string OutputSpaceHint => OutputSpaces[_outputSpaceIndex].Name switch
    {
        "sRGB" => Loc.T("网页与大多数屏幕的通用选择。不确定就选它。"),
        // The wide-gamut hints say what the PREVIEW can and cannot show. Avalonia renders into an
        // sRGB surface and offers no way to change that (AvaloniaUI/Avalonia#8450), so colour
        // outside sRGB is compressed on the way to the screen no matter how good the panel is.
        // The exported file is unaffected — it carries the real profile — and saying so is the
        // difference between a known limit and the user mistrusting their own monitor.
        "DisplayP3" => Loc.T("新款屏幕（Apple 设备、多数新款显示器）的宽色域，编码曲线与 sRGB 相同。预览窗口受限于 sRGB，超出 sRGB 的颜色看不到，但导出文件是完整的。"),
        "AdobeRGB" => Loc.T("色域比 sRGB 宽，青绿方向尤其明显，适合送印刷或继续修图。预览窗口受限于 sRGB，超出 sRGB 的颜色看不到，但导出文件是完整的；在不做色彩管理的软件里打开会偏淡。"),
        // Spaces still resolvable from older projects, so they need a label even though the picker
        // no longer offers them.
        "Rec709" => Loc.T("标准 Cineon 流程的第 4 步目标，Gamma 2.4。色域与 sRGB 相同，反差略高。"),
        _ => "",
    };

    /// <summary>
    /// Adopt a saved output space into the picker. Called when a frame or roll is loaded — this is
    /// loading, not choosing, so it does not mark the roll dirty on its own.
    ///
    /// A roll naming a space the picker no longer offers (Rec709, or the two Kodak dye-set spaces
    /// that older versions registered) is MIGRATED to sRGB and the frames are rewritten to say so. Leaving the name in place while
    /// the picker showed index 0 would be the worst outcome: the label would read sRGB while the
    /// render still used the old space, and the next edit would silently rewrite it anyway. The
    /// migration is stated in the status bar rather than done behind the user's back.
    /// </summary>
    private void SyncOutputSpace(string name)
    {
        int i = Array.FindIndex(OutputSpaces,
                                s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0)
        {
            string target = OutputSpaces[0].Name;
            foreach (RollFrame f in Frames) f.Params.OutputSpace = target;
            if (Frames.Count > 0)
            {
                MarkRollDirty();
                StatusText = Loc.F($"输出空间 {name} 已不再提供，本卷改用 {target}——画面会与上次打开时不同。");
            }
        }
        _outputSpaceIndex = i < 0 ? 0 : i;
        OnPropertyChanged(nameof(OutputSpaceIndex));
        OnPropertyChanged(nameof(OutputSpaceHint));
        OnPropertyChanged(nameof(CurrentOutputSpace));
    }

    /// <summary>Append more scans to the current roll (must match the roll's RAW/TIFF type);
    /// new frames inherit the current frame's Stage-1 calibration + roll-level ops, scene reset.</summary>
    public async Task AddImagesAsync(IReadOnlyList<string> paths, double? splitMargin = null)
    {
        if (Frames.Count == 0 || paths.Count == 0) return;
        if (_captureWorkflow is not null)
        {
            StatusText = Loc.T("此卷已绑定采集校准流程。请通过相同配置另建一卷，以免加入未经校准的输入。");
            return;
        }

        // Type consistency: can't mix RAW and TIFF in one roll (they calibrate differently).
        bool rollRaw = RollIsRaw;
        foreach (string p in paths)
            if (RawDecode.IsRawExtension(p) != rollRaw)
            {
                StatusText = Loc.F($"类型不匹配：当前卷是 {(rollRaw ? "RAW" : "TIFF")}，无法混入 {Path.GetFileName(p)}");
                return;
            }

        // Dedup against existing real (non-virtual) source files.
        var existing = new HashSet<string>(
            Frames.Where(f => !f.IsVirtual).Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        var toAdd = paths.Where(p => existing.Add(p)).ToList();
        if (toAdd.Count == 0) { StatusText = Loc.T("所选文件已在当前卷中"); return; }

        // Fold the current frame's live edits in, then use its calibration as the template.
        CommitLiveParams(CurrentFrame);
        FrameParams template = (CurrentFrame?.Params ?? new FrameParams()).Clone();
        RollFrame.ResetScene(template);
        if (CanChooseRenderWorkflow)
        {
            template.CalibrationOverride = null;
            _rollCalibration.Baseline.ApplyTo(template);
            template.RenderWorkflow = _renderWorkflow;
            template.ModernSettings = new();
            template.CinemaDiSettings = new();
            template.DarkroomSettings = new();
        }
        // The new source owns its own geometry and dust edits.
        template.CropRect = template.SplitCell = null; template.Rotation = template.QuarterTurns = 0;
        template.FlipH = template.FlipV = false;
        template.DustSpots.Clear(); template.AutomaticDustMask = null;

        // Resolve each new source independently; never inherit the previous frame's lens profile.
        var rollBefore = _roll;
        var appendVersion = _editVersion;
        var framesBefore = Frames.ToArray();
        var added = new List<RollFrame>();
        foreach (string path in SortedByName(toAdd))
        {
            var embedded = await _readLensCorrectionAsync(path);
            var calibration = AutoLensCorrection.IsUsable(embedded) ? null : await _matchLensfunAsync(path);
            var next = template.Clone();
            AutoLensCorrection.Select(embedded, calibration).Apply(next, LccEnabled && LccAvailable);
            added.AddRange(FramesForPath(path, next));
        }
        if (!ReferenceEquals(rollBefore, _roll) || appendVersion != _editVersion || !framesBefore.SequenceEqual(Frames)) return;
        BeginStructuralEdit();
        foreach (var frame in added) Frames.Add(frame);
        if (splitMargin.HasValue) SplitMargin = splitMargin.Value;

        ResetUndoAfterStructural();
        StatusText = Loc.F($"已添加 {added.Count} 帧（共 {Frames.Count} 帧）");
        RestartThumbnails();
        await Task.CompletedTask;
    }

    /// <summary>
    /// The frames a strip command acts on: the ticked ones when any are ticked, else the
    /// current frame. Ticking is how the strip says "these, not this one" — the copy/paste
    /// commands already read it, so the structural ones follow the same rule instead of
    /// making the user repeat a right-click per frame.
    /// </summary>
    private List<RollFrame> StripTargets()
    {
        var ticked = Frames.Where(f => f.IsSelected).ToList();
        if (ticked.Count > 0) return ticked;
        return CurrentFrame is { } cur ? new List<RollFrame> { cur } : new List<RollFrame>();
    }

    /// <summary>Finish a one-shot batch selection after its command has run.</summary>
    private void ClearStripSelection()
    {
        FilmstripSelection.ClearChecks();
    }

    /// <summary>Select every frame as a batch target for the next strip operation.</summary>
    public void SelectAllFrames()
    {
        if (Frames.Count == 0) return;
        FilmstripSelection.SelectAll();
        StatusText = Loc.F($"已选择全部 {Frames.Count} 帧");
    }

    /// <summary>Clear the batch-target ticks without changing the current frame.</summary>
    public void ClearFrameSelection()
    {
        bool hadSelection = Frames.Any(frame => frame.IsSelected);
        ClearStripSelection();
        if (hadSelection) StatusText = Loc.T("已清除帧选择");
    }

    /// <summary>
    /// A virtual copy of each target frame (the ticked frames, else the current one), inserted
    /// right after its original. A single copy is selected so it can be adjusted at once; a batch
    /// leaves the selection where it was — jumping to the last of N copies would be arbitrary.
    ///
    /// A copy of a copy is allowed: it shares the same source file, sits in the same run, and is
    /// exactly what a third half-frame crop or a third grade is.
    /// </summary>
    public void CreateVirtualCopies()
    {
        List<RollFrame> parents = StripTargets();
        if (parents.Count == 0) return;
        bool usedSelection = parents.Any(f => f.IsSelected);

        BeginStructuralEdit();
        CommitLiveParams(CurrentFrame);   // capture live edits before anything is cloned
        RollFrame? last = null;
        // Walk the strip bottom-up so an insertion never shifts an index still to be visited.
        for (int i = Frames.Count - 1; i >= 0; i--)
        {
            RollFrame parent = Frames[i];
            if (!parents.Contains(parent)) continue;
            RollFrame copy = RollFrame.MakeVirtualCopy(parent);
            Frames.Insert(i + 1, copy);
            last ??= copy;
        }
        ResetUndoAfterStructural();
        if (parents.Count == 1) CurrentFrame = last;   // switch to the copy so it can be adjusted immediately
        StatusText = parents.Count == 1
            ? Loc.T("已创建虚拟副本（参数已复制）")
            : Loc.F($"已为 {parents.Count} 个勾选帧各创建虚拟副本");
        if (usedSelection) ClearStripSelection();
        RestartThumbnails();
    }

    /// <summary>
    /// Drag-reorder: move the frame at <paramref name="from"/> into the gap
    /// <paramref name="insertAt"/>.
    ///
    /// <paramref name="insertAt"/> is an INSERTION POINT, not an item index: it counts the gaps
    /// between frames, so 0 is above the first frame and <c>Frames.Count</c> is below the last.
    /// Taking an item index instead is what makes a drag ambiguous — index 2 cannot say whether
    /// the frame belongs above or below the frame already sitting there, and resolving it by
    /// direction puts every forward drag one slot too far.
    ///
    /// A real frame travels with its virtual copies. They are alternate looks at ONE negative, so
    /// splitting them across the roll would put the same photograph in two places — and on a split
    /// scan the copies are separate negatives that only share a file, which makes the group the
    /// physical strip. Dragging a copy therefore moves its whole group too, from wherever the
    /// group starts, rather than tearing it out on its own.
    ///
    /// Reordering participates in the same identity-preserving undo history as parameter edits.
    /// </summary>
    public void MoveFrame(int from, int insertAt)
    {
        if (from < 0 || from >= Frames.Count) return;
        (int start, int count) = GroupAt(from);
        int gap = Math.Clamp(insertAt, 0, Frames.Count);
        // Snap the gap to a group boundary: dropping between a frame and its own virtual copy
        // would otherwise split the group the move is trying to keep together.
        if (gap > 0 && gap < Frames.Count)
        {
            (int gStart, int gCount) = GroupAt(gap);
            if (gap > gStart) gap = gStart + gCount;   // inside a group → past its end
        }
        // A drop anywhere inside the moving group's own span leaves the roll as it is.
        if (gap >= start && gap <= start + count) return;
        // Re-express the gap for the list WITHOUT the moving group, which is what the insert below
        // runs against: everything after the group shifts down by its length once it is lifted out.
        int target = gap > start ? gap - count : gap;

        var moving = new List<RollFrame>(count);
        for (int i = 0; i < count; i++) moving.Add(Frames[start + i]);
        Reorder(() =>
        {
            for (int i = count - 1; i >= 0; i--) Frames.RemoveAt(start + i);
            int at = Math.Clamp(target, 0, Frames.Count);
            for (int i = 0; i < count; i++) Frames.Insert(at + i, moving[i]);
        });

        MarkRollDirty();   // frame order is saved with the project
        StatusText = Loc.T("已调整帧顺序");
    }

    /// <summary>
    /// Rearrange <see cref="Frames"/> without disturbing the current frame.
    ///
    /// The film strip binds SelectedItem to CurrentFrame, so taking the selected frame out of the
    /// collection makes the ListBox push null back through the binding — and re-inserting it pushes
    /// it in again as a "new" selection. That round-trip runs the whole frame-switch path: the
    /// outgoing frame's live edits get folded in against a null _prevFrame, and the frame is
    /// re-decoded to arrive at the state it was already in. Reordering changes no pixels, so the
    /// selection is restored by hand afterwards and the switch is suppressed while it happens.
    /// </summary>
    private void Reorder(Action shuffle)
    {
        BeginStructuralEdit();
        RollFrame? keep = CurrentFrame;
        _reordering = true;
        try
        {
            shuffle();
            CurrentFrame = keep;   // the binding may have nulled it while the frame was out
        }
        finally { _reordering = false; }
        _prevFrame = CurrentFrame;   // the outgoing-frame link the next real switch relies on
        ResetUndoAfterStructural();
    }

    /// <summary>Put the whole roll back into file-name order, groups intact.</summary>
    public void SortFramesByName()
    {
        if (Frames.Count < 2) return;
        var groups = new List<List<RollFrame>>();
        for (int i = 0; i < Frames.Count;)
        {
            (int start, int count) = GroupAt(i);
            var g = new List<RollFrame>(count);
            for (int k = 0; k < count; k++) g.Add(Frames[start + k]);
            groups.Add(g);
            i = start + count;
        }
        List<RollFrame> sorted = groups
            .OrderBy(g => g[0].Path, NaturalOrder.Instance)
            .SelectMany(g => g)
            .ToList();
        // Already in order: say so rather than dirtying the roll and rewriting the project file
        // for a no-op — the sheet cover would be regenerated too.
        if (sorted.SequenceEqual(Frames)) { StatusText = Loc.T("已经是文件名顺序"); return; }

        Reorder(() =>
        {
            Frames.Clear();
            foreach (RollFrame f in sorted) Frames.Add(f);
        });

        MarkRollDirty();
        StatusText = Loc.T("已按文件名排序");
    }

    /// <summary>
    /// The contiguous run of frames sharing the source file of <paramref name="index"/> — a real
    /// frame plus the virtual copies that follow it. Returns just that one frame when the run is
    /// broken, which is what an older project reordered by hand can look like.
    /// </summary>
    private (int Start, int Count) GroupAt(int index)
    {
        string path = Frames[index].Path;
        int start = index;
        while (start > 0 &&
               Frames[start].IsVirtual &&
               string.Equals(Frames[start - 1].Path, path, StringComparison.OrdinalIgnoreCase))
            start--;
        int end = start;
        while (end + 1 < Frames.Count &&
               Frames[end + 1].IsVirtual &&
               string.Equals(Frames[end + 1].Path, path, StringComparison.OrdinalIgnoreCase))
            end++;
        return (start, end - start + 1);
    }

    /// <summary>Remove the target frames (the ticked ones, else the current one). Removing a real
    /// frame also drops every virtual copy of it.</summary>
    public void RemoveFrames()
    {
        List<RollFrame> targets = StripTargets();
        if (targets.Count == 0) return;

        // Collect victims: the targets, plus (for a real frame) all its virtual copies.
        var victims = new HashSet<RollFrame>(targets);
        foreach (RollFrame target in targets)
            if (!target.IsVirtual)
                foreach (RollFrame f in Frames)
                    if (f.IsVirtual && string.Equals(f.Path, target.Path, StringComparison.OrdinalIgnoreCase))
                        victims.Add(f);
        if (victims.Count >= Frames.Count) { StatusText = Loc.T("至少保留一帧，无法移除"); return; }

        BeginStructuralEdit();
        _thumbnails.CancelPasses(); CancelRollAnalysis();

        int anchor = CurrentFrame is { } cur ? Frames.IndexOf(cur) : 0;
        bool currentGoes = CurrentFrame is { } c && victims.Contains(c);
        if (currentGoes) _prevFrame = null;   // don't persist the frame we're deleting on the coming switch
        for (int i = Frames.Count - 1; i >= 0; i--)
            if (victims.Contains(Frames[i])) { ClearThumbnail(Frames[i]); Frames.RemoveAt(i); }

        ResetUndoAfterStructural();
        if (currentGoes) CurrentFrame = Frames[Math.Clamp(anchor, 0, Frames.Count - 1)];
        int copies = victims.Count - targets.Count;
        StatusText = targets.Count > 1
            ? (copies > 0 ? Loc.F($"已移除 {targets.Count} 帧及其 {copies} 个副本") : Loc.F($"已移除 {targets.Count} 帧"))
            : (copies > 0 ? Loc.F($"已移除该帧及其 {copies} 个副本") : Loc.T("已从卷中移除该帧"));
        ClearStripSelection();
        RestartThumbnails();
    }

    /// <summary>
    /// Request the intermediate only for this file. DiV3 negatives deliver graded Cineon log,
    /// while other rolls deliver scene-linear ACEScg. The working preview keeps its display intent.
    /// </summary>
    private static FrameParams ForExport(FrameParams p, ExportOptions opt)
    {
        if (!opt.ExportLinear) return p;
        FrameParams q = p.Clone();
        q.OutputIntent = OutputIntent.None;
        return q;
    }

    /// <summary>
    /// The pixels an export renders from, and the params rewritten to match them.
    ///
    /// Straightening rotates around the decoded buffer's centre. Both RAW and raster splits
    /// must start on the preview's margin grid, with file-space edits relative to its pixels.
    /// </summary>
    private (WorkingFrame Working, FrameParams Params) LoadForExport(
        string sourcePath,
        (double X, double Y, double W, double H)? box,
        FrameParams ep,
        ColorPipelineVersion pipelineVersion,
        TiffInputAssumption tiffInputAssumption)
    {
        SetSlideCameraWhiteBalance(ep, sourcePath);
        using var decodeTrace = RenderTrace.Scope("export.decode");
        SourceStamp stamp = SourceStamp.Capture(sourcePath);
        if (box is { } bx)
        {
            var (window, width, height, bounds) = ImageIo.LoadWorkingRegionFull(
                sourcePath, bx, pipelineVersion, ColorManagement, tiffInputAssumption);
            stamp.RequireCurrent();
            return (DecodedSources.Track(window, stamp), ForBox(ep, bounds, (width, height)));
        }

        WorkingFrame full = ImageIo.LoadWorking(sourcePath, pipelineVersion, ColorManagement, tiffInputAssumption);
        stamp.RequireCurrent();
        return (DecodedSources.Track(full, stamp), ep);
    }

    private JpegIO.JpegFit? ExportPhoto(string sourcePath,
        (double X, double Y, double W, double H)? box, FrameParams ep, string path, ExportOptions opt,
        ColorPipelineVersion version, TiffInputAssumption assumption, CancellationToken ct,
        SourceStamp? expectedSource = null, SourceStamp? lutSource = null)
    {
        try
        {
            return ImageIo.RunPhotoExport(ct, () =>
            {
                SourceStamp source = expectedSource ?? SourceStamp.Capture(sourcePath);
                source.RequireCurrent();
                if (lutSource is { IsCurrent: false })
                    throw new IOException(Loc.T("任务的 LUT 参考已更改，请重新创建批量导出任务。"));
                bool raw = RawDecode.IsRawExtension(sourcePath);
                long decodePixels;
                if (raw)
                {
                    decodePixels = RawDecode.EstimateDecodePixels(sourcePath);
                }
                else
                {
                    var (width, height) = RasterInput.ReadSize(sourcePath);
                    // Include rounding at both edges of a TIFF window.
                    decodePixels = !RasterInput.IsPhoto(sourcePath) && box is { } region
                        ? (long)Math.Min(width, Math.Ceiling(width * region.W) + 1)
                            * (long)Math.Min(height, Math.Ceiling(height * region.H) + 1)
                        : (long)width * height;
                }
                source.RequireCurrent();
                RequireExportMemory(decodePixels * (raw ? 40 : 24), ct);
                bool sequential = Settings.Current.SequentialPhotoExport;
                bool bounded = sequential || Memory.Limits.PreferBoundedExport || PreferLowMemoryExport(decodePixels, _previewAvailableBytes());
                T Execute<T>(Func<T> action) => sequential ? ExportExecution.RunSequential(action)
                    : bounded ? ExportExecution.RunLowMemory(action) : action();
                var (working, boxed) = Execute(() => LoadForExport(sourcePath, box, ep, version, assumption));
                source.RequireCurrent();
                ct.ThrowIfCancellationRequested();
                bounded |= PreferLowMemoryExport(working.Pixels.PixelCount, _previewAvailableBytes());
                long workspace = EstimateExportWorkspace(working.Pixels.Width, working.Pixels.Height,
                    boxed, opt, version, bounded);
                RequireExportMemory(workspace, ct);
                return Execute(() => RenderAndWriteExport(working, boxed, sourcePath, path, opt, version, ct));
            });
        }
        catch (Exception ex) when (ex is OutOfMemoryException and not InsufficientMemoryException
            || ex is AggregateException errors && errors.Flatten().InnerExceptions.Any(e => e is OutOfMemoryException))
        {
            throw new InsufficientMemoryException(ExportMemoryMessage(), ex);
        }
    }

    // Large GPU dispatches may have several concurrent image-sized buffers, especially
    // while calibrating a workload. Switch sooner than the minimum for the CPU path.
    private static bool PreferLowMemoryExport(long pixels, long? availableBytes) =>
        pixels >= 16_000_000 && availableBytes is long free && free < pixels * 96 + (512L << 20);

    private static long EstimateExportWorkspace(int width, int height, FrameParams p, ExportOptions opt,
        ColorPipelineVersion version, bool bounded)
    {
        long sourcePixels = (long)width * height;
        bool dual = version is ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3 && p.OutputIntent != OutputIntent.None
            && p.ResolvedOutputTarget.IsExtended && (opt.Format is ExportFormat.Dng or ExportFormat.Jpeg
                || opt.Format == ExportFormat.Heic && opt.HeicAdaptiveHdr);
        long renderBytes = sourcePixels * (dual ? 48 : 36);
        if (p.QuarterTurns % 2 != 0) (width, height) = (height, width);
        if (p.CropRect is { } crop)
        {
            width = (int)Math.Clamp(Math.Ceiling(width * crop.W) + 1, 1, width);
            height = (int)Math.Clamp(Math.Ceiling(height * crop.H) + 1, 1, height);
        }
        long renderedPixels = (long)width * height;
        long outputPixels = renderedPixels;
        if (opt.Downsample && opt.MaxLongEdge > 0)
        {
            var (w, h) = Resample.LongEdgeSize(width, height, opt.MaxLongEdge, opt.AllowUpscale);
            outputPixels = (long)w * h;
        }
        // Budget beyond the decoded source already in memory. Count the live rendition(s)
        // and give the encoder headroom for resize, quantization and native codec workspace.
        int encodeBytesPerPixel = opt.Format switch
        {
            ExportFormat.Heic => dual ? 88 : 64,
            ExportFormat.Jpeg => dual ? 42 : 20,
            ExportFormat.Dng => 12,
            _ => 12,
        };
        if (!bounded && opt.SharpenApplies && opt.Sharpen != OutputSharpen.Level.None)
            encodeBytesPerPixel += 24;
        return Math.Max(renderBytes, renderedPixels * (dual ? 24 : 12) + outputPixels * encodeBytesPerPixel);
    }

    private void RequireExportMemory(long bytes, CancellationToken ct) =>
        _cachePressure.EnsureExportMemory(bytes, ExportMemoryMessage(), ct);

    private static string ExportMemoryMessage() =>
        Loc.T("可用内存不足，无法导出这张照片。请释放内存后重试。");

    /// <summary>
    /// <see cref="ForRegion"/> for params that already carry the frame's LIVE crop and orientation
    /// (<see cref="BuildParams"/>, or a stored frame's own params): the crop, stored against the
    /// whole file, re-expressed against <paramref name="box"/>, the file-space rect that was
    /// decoded. Down to file space, in against the box, back out to oriented space.
    /// </summary>
    private static FrameParams ForBox(FrameParams p, (double X, double Y, double W, double H) box,
                                      (double W, double H) fullSize)
    {
        if (p.CropRect is null && p.AutomaticDustMask is null && p.DustSpots.Count == 0) return p;
        p = p.Clone();
        p.DustSpots = DustSpotsRelativeTo(p.DustSpots, box, fullSize);
        p.AutomaticDustMask = p.AutomaticDustMask?.RelativeTo(box);
        if (p.CropRect is { } rect)
            p.CropRect = OrientRect(Relative(UnorientRect(rect, p)!.Value, box), p);
        return p;
    }

    private static string? DeliveryLut(FrameParams p, ColorPipelineVersion version, ExportDeliveryIntent intent) =>
        intent == ExportDeliveryIntent.Finished && p.UsesCreativeLut(version) ? p.CinemaDiSettings.DigitalCreativeLut :
        ExportDependencyCheck.RequiresPrintLut(p, version, intent) ? p.PrintLut : null;

    private JpegIO.JpegFit? RenderAndWriteExport(
        WorkingFrame working,
        FrameParams ep,
        string sourcePath,
        string path,
        ExportOptions opt,
        ColorPipelineVersion pipelineVersion,
        CancellationToken ct = default)
    {
        using var exportTrace = RenderTrace.Scope("export.render-and-write");
        ct.ThrowIfCancellationRequested();
        SourceStamp sourceStamp = DecodedSources.For(working) ?? SourceStamp.Capture(sourcePath);
        sourceStamp.RequireCurrent();
        CalibrationSources.RequireCurrent(ep);
        var intent = opt.ResolveIntent(pipelineVersion, ep);
        PrintLuts.RequireCurrent(DeliveryLut(ep, pipelineVersion, intent));
        SourceExif? inputExif = opt.KeepSourceExif ? SourceExif.Read(sourcePath) : null;
        SourceExif? sourceExif = SourceExif.ForExport(inputExif, opt.KeepSourceExif, opt.FilmCapture);
        string? cameraModel = opt.PhotoLabCompatibleDng ? inputExif?.CameraModel?.Trim() : null;
        var request = new PhotoExportRequest
        {
            Working = working,
            Parameters = ep,
            OutputPath = path,
            DeliveryIntent = opt.ExportLinear && intent == ExportDeliveryIntent.Finished ? null : intent,
            IncludeDarkroomPaperBorder = opt.IncludeDarkroomPaperBorder,
            IncludeDiPrintGradeInHandoff = opt.IncludeDiPrintGradeInHandoff,
            Container = intent == ExportDeliveryIntent.SceneLinearDng ? PhotoExportContainer.Dng
                : intent is ExportDeliveryIntent.CineonBase or ExportDeliveryIntent.CineonGraded ? PhotoExportContainer.Tiff
                : opt.Format switch
            {
                ExportFormat.Jpeg => PhotoExportContainer.Jpeg,
                ExportFormat.Dng => PhotoExportContainer.Dng,
                ExportFormat.Heic => PhotoExportContainer.Heic,
                _ => PhotoExportContainer.Tiff,
            },
            PipelineVersion = pipelineVersion,
            TiffCompression = opt.TiffCompression,
            JpegQuality = opt.JpegQuality,
            HeicQuality = opt.HeicQuality,
            HeicAdaptiveHdr = opt.HeicAdaptiveHdr,
            PhotoLabCompatibleDng = opt.PhotoLabCompatibleDng,
            DngColorSpace = opt.ResolvedColorSpace,
            GainMapBaseSpace = opt.ResolvedHdrBaseSpace,
            ExportLinear = opt.ExportLinear,
            ProfilePolicy = ProfilePolicyFor(opt),
            Downsample = opt.Downsample,
            MaxLongEdge = opt.MaxLongEdge,
            AllowUpscale = opt.AllowUpscale,
            Sharpen = opt.Sharpen,
            ApplySharpen = opt.SharpenApplies,
            MaxFileBytes = opt.MaxFileBytes,
            SourceExif = sourceExif,
            DngCameraModel = string.IsNullOrEmpty(cameraModel) ? null : cameraModel,
            VerifySourcesCurrent = sourceStamp.RequireCurrent,
        };
        return PhotoExportService.Export(request, ColorManagement, ct).Fit;
    }

    /// <summary>
    /// EmbedExact delegates to the recipe for intermediate TIFFs. The DI log recipe omits
    /// ICC entirely. Linear ACEScg and HDR masters always receive their exact profile.
    /// </summary>
    private static ExportProfilePolicy ProfilePolicyFor(ExportOptions opt) =>
        opt.ExportLinear || opt.EmbedIcc || (opt.IsHdr && opt.Format != ExportFormat.Jpeg)
            ? ExportProfilePolicy.EmbedExact
            : ExportProfilePolicy.OmitExactSrgb;

    /// <summary>
    /// What the size limit did to one file, for the status bar: nothing to say when the file fit
    /// as asked, otherwise the quality and — when the picture had to shrink — the long edge it
    /// settled on, and the size it landed at.
    /// </summary>
    internal static string DescribeFit(JpegIO.JpegFit? fit)
    {
        if (fit is null || (!fit.QualityReduced && !fit.Shrunk)) return "";
        string mb = $"{fit.Bytes / (1024d * 1024d):0.#} MB";
        return fit.Shrunk
            ? " · " + Loc.F($"实际 {mb}（品质 {fit.Quality}，长边 {fit.LongEdge}px）")
            : " · " + Loc.F($"实际 {mb}（品质 {fit.Quality}）");
    }

    /// <summary>
    /// What a filename template may spend on one frame: the roll's own fields as they stand right
    /// now (<see cref="Notes"/>, not the last saved project — the person may have just typed the
    /// film stock), plus the two things that vary per frame.
    /// </summary>
    /// <param name="sequence">1-based position in the roll, as the film strip shows it.</param>
    public ExportNaming.Fields ExportNameFields(RollFrame frame, int sequence) => new(
        Roll: _roll?.Title ?? "",
        RollNumber: Notes.RollNumber,
        Camera: Notes.CameraBody,
        Film: Notes.FilmStock,
        Date: Notes.DevDate,
        Original: Path.GetFileNameWithoutExtension(frame.Path),
        Sequence: sequence);

    /// <summary>
    /// The name a SINGLE-frame export should be offered in its save dialog. The template is a roll
    /// export's rule, but suggesting the same name here is what makes one frame exported by hand sit
    /// next to the batch instead of standing out — and the dialog still lets it be changed.
    /// </summary>
    public string SuggestedExportName(ExportOptions opt) => ExportNamePreview(opt.NameTemplate);

    /// <summary>
    /// A template expanded against a real frame — the current one, or the roll's first when nothing
    /// is open. This is what the export dialog's live preview shows: a template is only checkable
    /// against its own output.
    /// </summary>
    public string ExportNamePreview(string template)
    {
        RollFrame? frame = CurrentFrame ?? Frames.FirstOrDefault();
        if (frame is null)
            return ExportNaming.Expand(template, new ExportNaming.Fields(
                Roll: "", RollNumber: "", Camera: "", Film: "", Date: "",
                Original: "positive", Sequence: 1));
        return ExportNaming.Expand(template, ExportNameFields(frame, Math.Max(1, Frames.IndexOf(frame) + 1)));
    }

    private BatchExportJob? _lastBatchExportJob;
    public BatchExportJob? LastBatchExportJob
    {
        get => _lastBatchExportJob;
        private set
        {
            _lastBatchExportJob = value;
            OnPropertyChanged(nameof(CanShowBatchExportReport));
            OnPropertyChanged(nameof(HasTaskCenterContent));
            OnPropertyChanged(nameof(TaskCenterResultText));
            OnPropertyChanged(nameof(TaskCenterSummary));
        }
    }
    public bool CanShowBatchExportReport => LastBatchExportJob is not null && !HasLongTask;

    /// <summary>Reserve the whole job once; retries keep these exact paths and render inputs.</summary>
    public async Task ExportRollAsync(string folder, ExportOptions opt)
    {
        if (Frames.Count == 0 || !CanExportProject(Frames, opt)) return;
        if (_roll is not null && !await FlushRollAsync()) return;
        if (!TryBeginLongTask(Loc.T("正在导出 …"), out var owner)) return;
        LastBatchExportJob = null;
        try
        {
            opt = opt.Clone();
            opt.IsDiNegativeHandoff = CanChooseRenderWorkflow;
            opt.RenderWorkflow = RenderWorkflow;
            var frames = Frames.Select((f, i) => (
                f.Path, Params: f.Params.Clone(), Box: SplitCropOf(f), Index: i,
                Name: ExportNaming.Expand(opt.NameTemplate, ExportNameFields(f, i + 1)))).ToList();
            ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
            TiffInputAssumption tiffInputAssumption = _tiffInputAssumption;
            string rollTitle = _roll?.Title ?? "";
            string? projectPath = _roll?.ProjectPath;
            var snapshot = projectPath is not null ? BuildProjectData() : null;
            var items = await Task.Run(() =>
            {
                ExportFile.CleanupStale(folder);
                var usedNames = ExportFile.NewReservations();
                var reserved = ExportFile.NewReservations();
                var planned = new List<BatchExportItem>(frames.Count);
                foreach (var frame in frames)
                {
                    owner.Token.ThrowIfCancellationRequested();
                    string name = frame.Name;
                    for (int dup = 2; !usedNames.Add(name); dup++) name = Loc.F($"{frame.Name}_副本{dup - 1}");
                    string? output = ExportFile.Reserve(folder, name, opt.Extension.TrimStart('.'), opt.Conflict, reserved);
                    var frameOptions = opt.ForFrame(frame.Index);
                    FrameParams ep = ForExport(frame.Params, frameOptions);
                    string? lutPath = DeliveryLut(ep, pipelineVersion, frameOptions.ResolveIntent(pipelineVersion, ep));
                    SourceStamp? lutSource = PrintLuts.IsBuiltin(lutPath) || string.IsNullOrEmpty(lutPath)
                        ? null : SourceStamp.TryCapture(lutPath);
                    planned.Add(CreateBatchItem(frame.Path, output, frame.Box, ep, frameOptions,
                        pipelineVersion, tiffInputAssumption, lutSource));
                }
                return planned;
            }, owner.Token);
            var job = new BatchExportJob(folder, items, rollTitle, opt.Summary());
            LastBatchExportJob = job;
            if (projectPath is not null && snapshot is not null)
            {
                var boxes = frames.Select(f => f.Box is { } b
                    ? new[] { b.X, b.Y, b.W, b.H } : null).ToArray();
                var saved = await Task.Run(() => BatchExportStore.Create(projectPath, snapshot, opt,
                    job, boxes, pipelineVersion, tiffInputAssumption), owner.Token);
                job.StateChangedAsync = () => Task.Run(() => BatchExportStore.Save(saved, job));
                job.ValidateRecovery = () => BatchExportStore.Validate(saved, snapshot);
            }
            await RunBatchExportAsync(job, owner.Token);
        }
        catch (OperationCanceledException) { StatusText = Loc.T("导出已取消"); }
        catch (Exception ex) { StatusText = Loc.T("整卷导出失败：") + ex.Message; }
        finally { EndPhotoExport(owner); }
    }

    private BatchExportItem CreateBatchItem(string sourcePath, string? output,
        (double X, double Y, double W, double H)? box, FrameParams ep, ExportOptions opt,
        ColorPipelineVersion pipelineVersion, TiffInputAssumption tiffInputAssumption,
        SourceStamp? lutSource) => new(sourcePath, output, ct => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        // Failed originals may be repaired between attempts; the other render inputs stay frozen.
        var source = SourceStamp.Capture(sourcePath);
        if (output is not null && File.Exists(output) && opt.Conflict != ExportFile.ConflictPolicy.Overwrite)
            throw new IOException(Loc.T("目标文件已被其他操作创建，请移走文件后重试：") + output);
        JpegIO.JpegFit? fit = ExportPhoto(sourcePath, box, ep, output!, opt,
            pipelineVersion, tiffInputAssumption, ct, source, lutSource);
        return DescribeFit(fit);
    }, ct));

    private bool RestoreBatchJob(string projectPath)
    {
        var found = BatchExportStore.Load(projectPath);
        LastBatchExportJob = null;
        if (found is null) return false;
        var (saved, snapshot, blocked) = found.Value;
        var opt = saved.Options;
        opt.DeliveryIntent = saved.DeliveryIntent;
        opt.IncludeDarkroomPaperBorder = saved.IncludeDarkroomPaperBorder;
        opt.IncludeDiPrintGradeInHandoff = saved.IncludeDiPrintGradeInHandoff;
        opt.FrameFilmCaptures = saved.FrameFilmCaptures;
        opt.FilmCapture = saved.FilmCapture; opt.ExportLinear = saved.ExportLinear;
        opt.ColorSpace = saved.ColorSpace; opt.HdrLimitStops = saved.HdrLimitStops;
        var items = new List<BatchExportItem>();
        for (int i = 0; i < saved.Items.Length; i++)
        {
            var source = saved.Items[i];
            var fp = snapshot.Frames[i].Params;
            fp.DecoupleMatrix = _decoupleMatrix;
            fp.DecoupleChromaMatrix = _decoupleChromaMatrix;
            fp.DecoupleMode = DecoupleMode.Linear;
            fp.LccFlatField = (snapshot.Meta.LccEnabled ?? snapshot.Frames[i].LccEnabled ?? false)
                ? _lccFlatField : null;
            var box = source.Box is { Length: 4 } b ? (b[0], b[1], b[2], b[3])
                : ((double, double, double, double)?)null;
            var frameOptions = opt.ForFrame(i);
            var ep = ForExport(fp, frameOptions);
            string? lutPath = DeliveryLut(ep, saved.PipelineVersion, frameOptions.ResolveIntent(saved.PipelineVersion, ep));
            SourceStamp? lutSource = PrintLuts.IsBuiltin(lutPath) || string.IsNullOrEmpty(lutPath)
                ? null : SourceStamp.TryCapture(lutPath);
            var item = CreateBatchItem(source.SourcePath, source.OutputPath, box, ep, frameOptions,
                saved.PipelineVersion, saved.TiffAssumption, lutSource);
            item.State = source.State; item.Error = source.Error; item.Detail = source.Detail;
            items.Add(item);
        }
        var job = new BatchExportJob(saved.Folder, items, saved.RollTitle, saved.OptionsSummary, saved.StartedAt)
        {
            RecoveryBlockedReason = blocked ?? "",
        };
        job.StateChangedAsync = () => Task.Run(() => BatchExportStore.Save(saved, job));
        job.ValidateRecovery = () => BatchExportStore.Validate(saved, snapshot);
        LastBatchExportJob = job;
        return true;
    }

    public async Task RetryBatchExportAsync()
    {
        if (LastBatchExportJob is not { CanRetry: true } job) return;
        if (job.ValidateRecovery?.Invoke() is { } blocked)
        {
            job.RecoveryBlockedReason = blocked;
            StatusText = blocked;
            return;
        }
        if (!TryBeginLongTask(Loc.T("重试未完成的导出 …"), out var owner)) return;
        try { await RunBatchExportAsync(job, owner.Token); }
        catch (Exception ex) { StatusText = Loc.T("整卷导出失败：") + ex.Message; }
        finally { EndPhotoExport(owner); }
    }

    private async Task RunBatchExportAsync(BatchExportJob job, CancellationToken ct)
    {
        await PreparePhotoExportAsync();
        await job.RunAsync(ct, (i, item) => ReportLongTask(
            Loc.F($"导出 {i + 1}/{job.Items.Count}：{Path.GetFileName(item.SourcePath)} …")));
        int completed = job.Items.Count(i => i.State == BatchExportState.Completed);
        int failed = job.Items.Count(i => i.State == BatchExportState.Failed);
        int pending = job.Items.Count(i => i.State == BatchExportState.Pending);
        int skipped = job.Items.Count(i => i.State == BatchExportState.Skipped);
        StatusText = Loc.F($"批量导出：完成 {completed}，失败 {failed}，未执行 {pending}，跳过 {skipped} → {job.Folder}");
    }

    /// <summary>
    /// The thumbnails a contact sheet is laid out from. <see cref="Sdr"/> is what every sheet is
    /// composed and previewed from — the roll's SDR rendition (D-031). <see cref="Extended"/> is
    /// the same frames rendered to the roll's HDR target, in the linear extended carrier, and is
    /// null on an SDR roll; it exists so the export can write the sheet as a gain-map JPEG or a
    /// float32 TIFF whose frames keep the highlights the preview shows. <see cref="Target"/> is
    /// the HDR target they were rendered for.
    /// </summary>
    public sealed record ContactThumbs(
        IReadOnlyList<ImageBuffer> Sdr,
        IReadOnlyList<ImageBuffer>? Extended,
        OutputTarget Target)
    {
        /// <summary>Whether an HDR sheet can be written from these.</summary>
        public bool HasExtended => Extended is not null;
    }

    /// <summary>
    /// Process every frame down to a contact-sheet thumbnail. Returns null if there is nothing to
    /// build. Deliberately stops at the thumbnails rather than the finished sheet: this is the
    /// expensive half (a pass over the whole roll), while laying them out and printing the
    /// surround is cheap — so restyling the sheet in the dialog must not come back through here.
    ///
    /// On an HDR roll the pass renders each frame twice — SDR rendition and extended — so the
    /// dialog's HDR switch is a choice about the FILE and never sends the roll back through here.
    /// </summary>
    public async Task<ContactThumbs?> BuildContactThumbsAsync()
    {
        if (Frames.Count == 0) return null;
        if (!TryBeginLongTask(Loc.T("正在生成印样 …"), out var owner)) return null;
        CancellationToken ct = owner.Token;
        CommitLiveParams(CurrentFrame);
        try
        {
            var frames = Frames.Select(f => {
                var box = SplitCropOf(f);
                return (f.Path, Box: box, Params: f.Params.Clone(), Frame: f);
            }).ToList();
            var sourcesSnapshot = new SourceSnapshot(frames.Select(f => f.Path));
            int done = 0, total = frames.Count;
            var sources = new WorkingFrame[total];
            var cellParams = new FrameParams[total];
            ColorPipelineVersion pipelineVersion = _colorPipelineVersion;
            TiffInputAssumption tiffInputAssumption = _tiffInputAssumption;
            // Group cells by source and bound each shared decode to four preview buffers.
            foreach (var group in Enumerable.Range(0, total).GroupBy(i => frames[i].Path,
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                int[] indices = group.ToArray();
                if (indices.Length > 1)
                {
                    foreach (int[] batch in indices.Chunk(4))
                    {
                        ct.ThrowIfCancellationRequested();
                        var entries = await PreviewBatchAsync(group.Key, batch.Select(i => frames[i].Box).ToArray(),
                            pipelineVersion, tiffInputAssumption).WaitAsync(ct);
                        for (int k = 0; k < batch.Length; k++)
                        {
                            int i = batch[k];
                            sources[i] = entries[k].Working;
                            cellParams[i] = ForRegion(frames[i].Params, frames[i].Frame, frames[i].Box, sources[i].Pixels);
                            ReportLongTask(Loc.F($"印样 {++done}/{total} …"));
                        }
                    }
                }
                else
                    foreach (int i in indices)
                    {
                        ct.ThrowIfCancellationRequested();
                        sources[i] = (await PreviewAsync(frames[i].Path, frames[i].Box,
                            pipelineVersion, tiffInputAssumption).WaitAsync(ct)).Working;
                        cellParams[i] = ForRegion(frames[i].Params, frames[i].Frame, frames[i].Box, sources[i].Pixels);
                        ReportLongTask(Loc.F($"印样 {++done}/{total} …"));
                    }
            }

            // The roll's target, off the params the cells are rendered with. A LegacyV1 roll
            // ignores its peak (D-013) and would come back normalized, so it gets no extended set.
            OutputTarget target = cellParams[0].ResolvedOutputTarget;
            bool extended = target.IsExtended && pipelineVersion is ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3;
            ContactThumbs thumbs = await Task.Run(() =>
            {
                var sdr = new List<ImageBuffer>(total);
                var hdr = extended ? new List<ImageBuffer>(total) : null;
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    CalibrationSources.RequireCurrent(cellParams[i]);
                    WorkingFrame source = sources[i].WithPixels(
                        Resample.Box(sources[i].Pixels, 900));
                    if (hdr is null)
                        sdr.Add(Pipeline.Render(source, cellParams[i], pipelineVersion, ColorManagement).Pixels);
                    else
                    {
                        var pair = Pipeline.RenderHdrWithSdrBase(source, cellParams[i], pipelineVersion,
                            ColorManagement, ColorSpaces.Srgb, ct);
                        sdr.Add(pair.SdrBase.Pixels);
                        hdr.Add(pair.Master.Pixels);
                    }
                }
                return new ContactThumbs(sdr, hdr, target);
            });
            ct.ThrowIfCancellationRequested();
            sourcesSnapshot.RequireCurrent();
            StatusText = Loc.F($"印样已生成（{total} 帧）");
            return thumbs;
        }
        catch (OperationCanceledException) { StatusText = Loc.T("印样生成已取消"); return null; }
        catch (Exception ex) { StatusText = Loc.T("印样生成失败：") + ex.Message; return null; }
        finally { EndLongTask(owner); ReleaseBulkBuffers(); }
    }

    /// <summary>Compose the finished sheet at export resolution and write it. Must be called from
    /// the UI thread: the surround goes through Avalonia's rasteriser. Only the grid pass and the
    /// encode move to a worker.</summary>
    /// <param name="hdr">Write the HDR sheet (D-031): the same page with the frames at the roll's
    /// HDR target — a gain-map JPEG whose base is the SDR sheet, or a float32 TIFF. Ignored when
    /// <paramref name="thumbs"/> carries no extended set.</param>
    public async Task ExportContactSheetAsync(ContactThumbs thumbs, bool hdr, SheetStyle style,
                                              SheetAspect aspect, SheetOrientation orient,
                                              SheetExportSize size, string path)
    {
        if (!CanExportProject()) return;
        if (!TryBeginLongTask(Loc.T("正在导出印样 …"), out var owner)) return;
        CancellationToken ct = owner.Token;
        try
        {
            var notes = Notes.Clone();
            var opt = new SheetComposer.Options
            {
                Style = style, Aspect = aspect, Orientation = orient,
            };
            int gridLimit = SheetComposer.ExportGridLimit(thumbs.Sdr, opt, size);
            // Laid out at full width so the header, frame numbers and strip are rendered at
            // export resolution rather than upscaled from the dialog's cheap preview.
            SheetComposer.Grid grid = await Task.Run(
                () => SheetComposer.BuildGrid(thumbs.Sdr, gridLimit, opt));

            ct.ThrowIfCancellationRequested();
            using RenderTargetBitmap composed = SheetComposer.Compose(grid, notes, opt);
            ImageBuffer outImg = SheetComposer.ToBuffer(composed);
            // The page is composed ONCE, from the SDR cells: the HDR sheet is that page taken
            // back to linear with the frames swapped for their extended renders at the same
            // geometry, so the two files (or the two halves of one gain-map file) are one sheet.
            IReadOnlyList<ImageBuffer>? extendedCells = hdr ? thumbs.Extended : null;
            (int gridX, int gridY) = SheetComposer.GridOrigin(grid.Layout, opt);

            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } outDir) ExportFile.CleanupStale(outDir);
                ct.ThrowIfCancellationRequested();
                string ext = Path.GetExtension(path).ToLowerInvariant();
                bool jpeg = ext is ".jpg" or ".jpeg";
                RenderedFrame rendered = ContactSheetRenderedFrame(outImg);
                if (extendedCells is null)
                {
                    if (jpeg) JpegIO.ExportJpeg(rendered, path, quality: 92);
                    else TiffIO.ExportTiff(rendered, path, TiffIO.CompressionMode.Lzw);
                    return;
                }
                RenderedFrame extendedSheet = ExtendedContactSheetRenderedFrame(
                    ContactSheet.WithExtendedCells(
                        outImg, ColorSpaces.Srgb, extendedCells, grid.Layout, gridX, gridY),
                    thumbs.Target);
                if (jpeg)
                    JpegIO.ExportGainMapJpeg(rendered, extendedSheet, ColorSpaces.Srgb, thumbs.Target, path, quality: 92);
                else
                    TiffIO.ExportTiffFloat32(extendedSheet, path, TiffIO.CompressionMode.Lzw);
            });
            StatusText = extendedCells is null
                ? Loc.F($"印样已导出：{Path.GetFileName(path)}（{outImg.Width}×{outImg.Height}）")
                : Loc.F($"HDR 印样已导出：{Path.GetFileName(path)}（{outImg.Width}×{outImg.Height}）");
        }
        catch (OperationCanceledException) { StatusText = Loc.T("印样导出已取消"); }
        catch (Exception ex) { StatusText = Loc.T("印样导出失败：") + ex.Message; }
        finally { EndLongTask(owner); }
    }

    private static RenderedFrame ContactSheetRenderedFrame(ImageBuffer pixels)
    {
        ColorProfileRef profile = BuiltInColorProfiles.Srgb(ProfileRole.Output);
        var encoding = new CharacterizedPixelEncoding(
            profile,
            ColorReference.DisplayReferred,
            TransferState.ProfileEncoded,
            NumericRange.Normalized);
        var recipe = new OutputRecipe(
            ColorPipelineVersion.ManagedV2,
            profile,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            "contact sheet fixed exact sRGB",
            printLutIdentity: string.Empty,
            pixelProfileMismatch: false);
        return new RenderedFrame(
            pixels,
            encoding,
            recipe,
            RenderFingerprint.ComputeManaged(pixels, encoding, recipe));
    }

    /// <summary>The HDR sheet, typed the way an extended frame render is (linear in the canonical
    /// carrier, unbounded above) so the gain-map and float32 writers accept it as one.</summary>
    private static RenderedFrame ExtendedContactSheetRenderedFrame(ImageBuffer pixels, OutputTarget target)
    {
        ColorProfileRef profile = BuiltInColorProfiles.LinearExtendedSrgb(ProfileRole.Output);
        var encoding = new CharacterizedPixelEncoding(
            profile,
            ColorReference.SceneReferred,
            TransferState.LinearInProfilePrimaries,
            NumericRange.Extended);
        var recipe = new OutputRecipe(
            ColorPipelineVersion.ManagedV2,
            profile,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            $"contact sheet: frames scene-referred extended to {target.HighlightHeadroom:0.###}× diffuse white, surround pinned at diffuse white",
            printLutIdentity: string.Empty,
            pixelProfileMismatch: false);
        return new RenderedFrame(
            pixels,
            encoding,
            recipe,
            RenderFingerprint.ComputeManaged(pixels, encoding, recipe));
    }

    /// <summary>Full-resolution pixels for the sharp patch fallback.</summary>
    private WorkingFrame LoadFullWorking(
        string sourcePath,
        ColorPipelineVersion pipelineVersion,
        TiffInputAssumption tiffInputAssumption,
        (double X, double Y, double W, double H)? box = null)
        => LoadFullWorkingWithBounds(sourcePath, pipelineVersion, tiffInputAssumption, box).Working;

    // FullSlot.Box is the requested cache key. Keep the snapped bounds alongside it under
    // _fullSlotGate so a repeated detector request need not reopen the RAW for its geometry.
    private (double X, double Y, double W, double H) _fullSlotBounds;

    private (WorkingFrame Working, (double X, double Y, double W, double H) ActualBounds) LoadFullWorkingWithBounds(
        string sourcePath, ColorPipelineVersion pipelineVersion, TiffInputAssumption tiffInputAssumption,
        (double X, double Y, double W, double H)? box)
    {
        var stamp = SourceStamp.Capture(sourcePath);
        var key = new FullRequest(stamp, pipelineVersion, tiffInputAssumption, box,
            Settings.Current.DecodeBackend, Settings.Current.FbddMode);
        PendingFull pending;
        lock (_fullSlotGate)
        {
            FullSlot? current = _fullSlot is { } slot && slot.Source == stamp
                && slot.PipelineVersion == pipelineVersion && slot.TiffInputAssumption == tiffInputAssumption
                && slot.Backend == key.Backend && slot.Fbdd == key.Fbdd
                ? slot : null;
            if (current is not null && current.Box == box)
            {
                RenderTrace.Count("full.decode.hit");
                return (current.Working, _fullSlotBounds);
            }
            if (_pendingFull?.Key != key)
                _pendingFull = new(key, new(() => Load(current)));
            pending = _pendingFull;
        }

        try
        {
            var result = pending.Decode.Value;
            lock (_fullSlotGate)
            {
                if (!_disposed && ReferenceEquals(_pendingFull, pending))
                {
                    _fullSlot = new(sourcePath, pipelineVersion, tiffInputAssumption, result.Working, stamp, box, key.Backend, key.Fbdd);
                    _fullSlotBounds = result.Bounds;
                    _pendingFull = null;
                }
            }
            return result;
        }
        finally
        {
            lock (_fullSlotGate)
                if (ReferenceEquals(_pendingFull, pending)) _pendingFull = null;
        }

        (WorkingFrame, (double, double, double, double)) Load(FullSlot? current)
        {
            WorkingFrame full;
            (double X, double Y, double W, double H) bounds = (0, 0, 1, 1);
            if (box is { } crop && current is { Box: null })
            {
                RenderTrace.Count("full.decode.crop-hit");
                var pixels = current.Working.Pixels;
                bounds = SourceRegion.Resolve(crop, pixels.Width, pixels.Height).Bounds;
                full = current.Working.WithPixels(Geometry.ApplyCrop(pixels, bounds));
            }
            else
            {
                RenderTrace.Count("full.decode.miss");
                if (box is { } rect)
                    (full, _, _, bounds) = ImageIo.LoadWorkingRegionFull(
                        sourcePath, rect, pipelineVersion, ColorManagement, tiffInputAssumption);
                else
                    full = ImageIo.LoadWorking(sourcePath, pipelineVersion, ColorManagement, tiffInputAssumption);
            }
            stamp.RequireCurrent();
            DecodedSources.Track(full, stamp);
            return (full, bounds);
        }
    }

    private sealed record FullRequest(SourceStamp Stamp, ColorPipelineVersion Pipeline,
        TiffInputAssumption Assumption, (double X, double Y, double W, double H)? Box,
        RawDecode.RawBackend Backend, RawDecode.FbddMode Fbdd);
    private sealed record PendingFull(FullRequest Key,
        Lazy<(WorkingFrame Working, (double X, double Y, double W, double H) Bounds)> Decode);
    private PendingFull? _pendingFull;
    private readonly object _fullSlotGate = new();

}
