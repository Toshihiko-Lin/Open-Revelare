namespace OpenRevelare.Core;

public enum RenderWorkflowMode
{
    /// <summary>Scene-linear optical-to-digital rendering.</summary>
    Modern = 0,
    Native = Modern,
    CinemaDi = 1,
    Darkroom = 2,
}

/// <summary>
/// Per-frame parameters. Port of the Stage-1 (FilmBase) fields of Python's
/// <c>FrameParams</c> dataclass (negative/types.py). Stage-2 (SceneBase) fields
/// and geometry arrive in phase 3; only what the density inversion reads lives
/// here for now.
///
/// Defaults match the Python dataclass exactly, so a frame processed by either
/// implementation with default calibration yields identical output.
/// </summary>
public sealed class FrameParams
{
    // ══ 反相的全部自由度：两端各三个绝对密度 ═══════════════════════════════════
    //
    // 渲染只消费 DensityEndpoints 的 scale[3] + offset[3] = 六个自由度。所以这里也只存六个数，
    // 一一对应，不多不少。历史上这里曾有 grade/pivot、wb_high、wb_offset、d_max、scan_ev 等
    // 十余个参数描述这同样的六个自由度——多出来的每一个都必然表现为「两个滑块做同一件事」，
    // 而且必然有一天会被同时写入、把同一个校正应用两遍。参数数量等于自由度数量是唯一的解。
    //
    // 两端都是**绝对密度**，量纲相同、可直接相减：
    //
    //   D_min[c]  该通道读作黑的密度      D_max[c]  该通道读作白的密度
    //
    // 由此导出的三件事，正好就是用户想调的三件事：
    //
    //   两端距离   -> 反差      两端拉近/拉远
    //   通道间差   -> 色偏      各通道端点各自调整
    //
    // 「整体明暗」不在其中，而且**做不到**：offset[c] = -OutputRange - scale[c]*D_min[c]，
    // 两端同加一个常数虽然保住了 scale（跨度不变），却让各通道的 offset 变得不一样多——
    // 实测 R/B 偏 ±3.5%。零色偏的亮度只能是线性域乘常数，那就是曝光，属于 Stage 2。
    //
    // 注意这三者**不需要额外参数**，它们就是这六个数的不同读法。任何试图为「亮度」「反差」
    // 「色温」单独立一个字段的做法，都是在重新制造上面那个十余参数的局面。

    /// <summary>
    /// 密度的参考透射率：<c>D = -log10(T / TBase)</c>。
    ///
    /// **恒为 1,1,1，不再承载片基。** 它曾经是片基透射率，于是片基信息藏在这里、而
    /// <see cref="DMinPerChannel"/> 恒为 0,0,0——两端说是同量纲，实际一个是绝对值一个恒为零，
    /// 而且界面上看不到黑端的任何客观数值（片基是自动测的，用户无从判断对错）。
    ///
    /// 固定成 1 之后参考点是「完全透光」，两端都成为对 T=1 的绝对密度：橙色片基读出
    /// ~0.09/0.29/0.54（R&lt;G&lt;B，一眼可验），高光读出 ~2.2/2.3/2.8，反差就是两者之差。
    /// 渲染逐位不变——把片基从除数移到减数是同一个仿射变换的两种写法。
    ///
    /// 保留字段而非删除：Path A 的解耦标定仍可能需要一个非中性的参考，且旧工程要能读回。
    /// </summary>
    public double[] TBase { get; set; } = { 1.0, 1.0, 1.0 };

    /// <summary>
    /// 输出范围：对数域的跨度，黑端落在 D_adj = -OutputRange，白端落在 D_adj = 0。
    ///
    /// **常量，不是参数。** 它曾经是可调的 d_max，于是与亮端端点争夺同一个自由度——两者都
    /// 同时改亮度和反差，用户看到两个滑块做同一件事。固定之后黑位恒定，明暗与反差改由两端
    /// 端点表达（见上），语义才各归其位。
    ///
    /// **v1/v2 冻结的跨度为 95→1032。** 这是 Stage 1 转线性**之前**的对数中间产物该有的跨度：
    /// Cineon 每码 0.002 密度，937 码即 1.874。用户框选的黑端落在码值 95、白端落在 1032，
    /// 与 <c>-log10</c> 域天然同构——这正是 DaVinci 把 CineonLog 交给下游 LUT 时的形状。
    ///
    /// 曾经是 2.0，那是个为消灭自由度而取的整数，不是照 Cineon 定的。差 0.126 密度 = 63 码，
    /// 表现为黑端落在码值 32 而非 95，即黑位过冲。
    ///
    /// 转线性（步骤 6 的 10^x）不改变基色，也不钳位——它是逐通道双射，超白与次黑都照常通过。
    /// DiV3 负片的指数密度不代表 ACEScg 线性光，须直接编码为印片密度。
    /// </summary>
    public const double OutputRange = (CineonWhiteCode - CineonBlackCode) * CineonDensityPerCode;

    /// <summary>Cineon 10-bit 每码步进的密度——该编码的定义常量。</summary>
    public const double CineonDensityPerCode = 0.002;

    /// <summary>Cineon 黑端码值：用户框选为黑的位置。</summary>
    public const double CineonBlackCode = 95.0;

    /// <summary>v1/v2 冻结的白端码值。</summary>
    public const double CineonWhiteCode = 1032.0;
    public const double CineonStandardWhiteCode = 1023.0;
    public const double CineonDiffuseWhiteCode = 685.0;
    public const double DiOutputRange = (CineonStandardWhiteCode - CineonBlackCode) * CineonDensityPerCode;
    // log10(2) is constant, as is the negative's response gamma.
    public const double CineonCodesPerStop = ColorPipeline.ResponseGamma * 0.3010299956639812 / CineonDensityPerCode;
    public const double CineonCodesPerPrinterPoint = 7.5; // 0.025 log E per printer point

    public static double OutputRangeFor(ColorPipelineVersion version) =>
        version == ColorPipelineVersion.DiV3 ? DiOutputRange : OutputRange;

    public static double CineonWhiteCodeFor(ColorPipelineVersion version) =>
        version == ColorPipelineVersion.DiV3 ? CineonStandardWhiteCode : CineonWhiteCode;

    public RenderWorkflowMode RenderWorkflow { get; set; } = RenderWorkflowMode.Modern;
    public ModernModeSettings ModernSettings { get; set; } = new();
    // The original flat API is used to reconstruct pre-v7 grades. Roll creation supplies new settings.
    public CinemaDiModeSettings CinemaDiSettings { get; set; } = new() { DigitalDrt = DigitalCinemaDrt.ClassicV1 };
    public DarkroomModeSettings DarkroomSettings { get; set; } = new();
    public FrameCalibrationOverride? CalibrationOverride { get; set; }

    public FinishAdjustments ActiveFinish => RenderWorkflow switch
    {
        RenderWorkflowMode.CinemaDi => CinemaDiSettings.ActiveFinish,
        RenderWorkflowMode.Darkroom => DarkroomSettings.Finish,
        _ => ModernSettings.Finish,
    };

    public double[] ColorBalanceShadows { get => ModernSettings.ColorBalanceShadows; set => ModernSettings.ColorBalanceShadows = value; }
    public double[] ColorBalanceMidtones { get => ModernSettings.ColorBalanceMidtones; set => ModernSettings.ColorBalanceMidtones = value; }
    public double[] ColorBalanceHighlights { get => ModernSettings.ColorBalanceHighlights; set => ModernSettings.ColorBalanceHighlights = value; }
    public bool HasColorBalance => ModernSettings.HasColorBalance;
    public double Vibrance { get => ModernSettings.Vibrance; set => ModernSettings.Vibrance = value; }
    public double PrintContrast { get => CinemaDiSettings.PrintContrast; set => CinemaDiSettings.PrintContrast = value; }

    /// <summary>Whether the stored LUT is a rendering dependency in this pipeline (D-039).</summary>
    public bool AllowsPrintLut(ColorPipelineVersion version) =>
        version != ColorPipelineVersion.DiV3 || (!IsPositiveFilm && RenderWorkflow == RenderWorkflowMode.CinemaDi
            && CinemaDiSettings.RenderBranch == CinemaDiRenderBranch.FilmPrint);

    /// <summary>DiV3 negative exposure in stops, before the LUT or analytic rendering.</summary>
    public double PrintExposureEv { get => CinemaDiSettings.PrintExposureEv; set => CinemaDiSettings.PrintExposureEv = value; }

    /// <summary>DiV3 colour negative RGB offsets in cinema printer points.</summary>
    public double[] PrinterLights { get => CinemaDiSettings.PrinterLights; set => CinemaDiSettings.PrinterLights = value; }

    /// <summary>
    /// Cineon 的 18% 标准灰码值。灰卡采样「锚定标准灰」时把灰卡钉在这里。
    ///
    /// **这是本仓库里 18% 灰唯一的出处。** 它与显示渲染自洽：
    /// <see cref="ColorPipeline.CineonToDisplay"/> 以 685 为 1.0、印片响应 0.6，
    /// 470 → 10^((470−685)·0.002/0.6) ≈ 0.19，片基归一后 0.183——正是 18%/90%。它落在
    /// toe 膝之上、shoulder 膝（码值 596）之下的纯线性段，两端修形都碰不到它。
    ///
    /// 不是 445：那是 LAD 灰块（视觉密度 1.0，印刷密度 0.89）的码值，不是 18% 灰卡。
    /// </summary>
    public const double CineonGreyCode = 470.0;

    /// <summary>
    /// 原始密度的数值上限，独立于 Cineon 码值和标定点。
    ///
    /// 它只做一件事：让 T→0 的像素得到一个有限密度。源文件里通道值为 0 的像素（LibRaw 0.21
    /// 的零填充边、齿孔的不透光芯、扫描件的黑边）取 -log10 会跑到无穷，必须夹住。
    ///
    /// **为什么不能用 <see cref="DMaxPerChannel"/> 夹。** 它是实测标定值，标定一改，密度的合法域
    /// 跟着变，而任何真实高于该端点的像素被静默截断。编码底座必须是常量，才谈得上"底座"。
    ///
    /// **为什么是 4.0 而不是更大。** 这个值要能被统计量无歧义地拒绝：真实底片密度上界约 3.0
    /// （见 <see cref="RealDensityCeiling"/>），4.0 落在"绝无可能是真实画面"的一侧，又没有大到
    /// 变成一个没人定义过的数字。曾经用的 1e-10 夹出密度 10，它不溢出——它以合法数值的身份
    /// 污染统计量，这正是三处启发式补丁要各自挡掉的东西。
    ///
    /// 不变式：<see cref="RealDensityCeiling"/> &lt; <c>DensityCeiling</c>。两者的关系是被
    /// **声明**的，而不是靠 3.0 &lt; 10 碰巧成立。
    /// </summary>
    public const double DensityCeiling = 4.0;

    /// <summary>
    /// 真实底片密度的上界——超过它的像素不是画面，是不透光的物件。
    ///
    /// 齿孔黑边、遮光卡、片框边缘完全不透光，密度直接顶到 <see cref="DensityCeiling"/>；而真实
    /// 高光只有 1.0–1.5。取 D_max 的统计量若不先剔除前者，会把死黑锁成白端。
    ///
    /// 曾经是 FilmBase 里两处各自写死的 <c>MaxRealDensity = 3.0</c>。同一个物理量在两个地方
    /// 各定义一次，就是等着有一天只改其中一个。
    /// </summary>
    public const double RealDensityCeiling = 3.0;

    /// <summary>
    /// <c>-log10(T)</c> clamped at <see cref="DensityCeiling"/> — the one place a transmittance
    /// becomes a density, so every measurement clamps at the same place the render does.
    ///
    /// Callers pass an ALREADY-NORMALISED transmittance (<c>T / t_base</c>). The divisor guard is
    /// a separate concern and stays at the call site: a near-zero t_base is a broken calibration,
    /// whereas a near-zero T is an ordinary opaque pixel.
    /// </summary>
    public static double DensityOf(double transmittance) =>
        -Math.Log10(Math.Max(transmittance, DensityFloorTransmittance));

    /// <summary>The transmittance <see cref="DensityCeiling"/> corresponds to. Precomputed —
    /// <see cref="DensityOf"/> runs per sample over multi-megapixel frames.</summary>
    private static readonly double DensityFloorTransmittance = Math.Pow(10.0, -DensityCeiling);

    /// <summary>
    /// 亮端：每个通道读作白的密度（典型 1.8–2.4）。
    ///
    /// **高光白平衡就是这三个数。** 它们是绝对密度，不是相对某个基准的修正量，所以不需要
    /// 参考零点——三个通道之间的差即色偏。凡是自动解白平衡的（整卷标定、高光对齐、Deep-WB）
    /// 都写这里，因为反相只从这里读白端。
    /// </summary>
    public double[] DMaxPerChannel { get; set; } = { 2.0, 2.0, 2.0 };

    /// <summary>
    /// 暗端：每个通道读作黑的密度，<see cref="DMaxPerChannel"/> 的对称伙伴。
    ///
    /// **裸片基的实测密度**，对 T=1 而言。C-41 的橙色片基必然 R&lt;G&lt;B（红光透过最多），
    /// 典型 ~0.09 / 0.29 / 0.54——这三个数本身就能让人判断标定对不对，这正是它要显示绝对值
    /// 而不是恒为 0 的原因。三通道之差即暗部色偏。
    /// </summary>
    public double[] DMinPerChannel { get; set; } = { 0.0, 0.0, 0.0 };

    /// <summary>
    /// 这卷是黑白负片：三个通道承载的是同一张银影，不是三层染料。
    ///
    /// 打开后，线性域校正做完、进密度域之前把三通道折成一路亮度信号，反相只用一对端点
    /// （见 <see cref="Monochrome"/>）。反相的结果按构造是中性的——不是"把色偏修掉了"，
    /// 而是根本没有可偏的东西。片基去色罩、高光白平衡这些概念对黑白片不成立，界面在这个
    /// 模式下也不再提供它们。
    ///
    /// 印片 LUT 接在反相之后，彩色印片自带色偏，所以选了印片风格的黑白卷不是中性的——
    /// 黑白印在彩色相纸上本就是一种做法，不该由软件否决。
    ///
    /// 属于胶卷层面的判断（一卷要么是黑白要么不是），随工程保存。
    /// </summary>
    public bool Monochrome { get; set; }

    /// <summary>
    /// 这卷是正片（反转片）：透明片基/高光处透光最多，乳剂深厚/暗部处透光最少。
    ///
    /// 校准前后共用 RAW 渲染链。手动光源/片基参考只产生线性采集校正，
    /// 不经过负片密度反转或 Cineon 印片曲线。
    /// </summary>
    public bool IsPositiveFilm { get; set; }

    // Camera rendering stays active after calibration. Reference samples stay camera-native.
    public bool PositiveCalibrated { get; set; }
    public bool PositiveWhiteReferenceSet { get; set; }
    public bool PositiveBlackReferenceSet { get; set; }
    public double[]? PositiveCameraWhiteBalance { get; set; }
    public double[,]? PositiveCameraToWorking { get; set; }
    public bool UsePositiveCameraWhiteBalance => IsPositiveFilm && !Monochrome && !PositiveWhiteReferenceSet
        && PositiveCameraWhiteBalance is { Length: 3 };


    /// <summary>Per-channel chroma compression for the RGB-decouple path (× before chroma_grade).</summary>
    public double[] ChromaChannelScale { get; set; } = { 1.0, 1.0, 1.0 };

    /// <summary>None requests a handoff (Cineon log for DiV3 negatives).
    /// Basic renders to the selected display target.</summary>
    public OutputIntent OutputIntent { get; set; } = OutputIntent.Basic;

    /// <summary>
    /// Which Stage-2 semantics this roll uses. Default <c>true</c> for new rolls; projects saved
    /// before the rework load as <c>false</c> and keep rendering exactly as they did.
    ///
    /// The rework splits Stage 2 by what each operation physically IS. White balance and exposure
    /// scale light, so they are only correct in linear; everything after them — levels, contrast,
    /// highlights/shadows, curves, saturation — is perceptual and is only meaningful once the
    /// data is display-encoded. The old chain ran all seven in linear light and had each
    /// perceptual op improvise its own encoding, which is why contrast pivoted on 0.5 while
    /// linear 0.5 is 73.5% display brightness, and why the curve step encoded and decoded a
    /// private gamma 2.2 that the sRGB exit then applied a second time.
    ///
    /// It is a version flag rather than a preference because the slider VALUES change meaning:
    /// the same contrast number produces a different picture under each. Nothing about an
    /// existing project can be reinterpreted safely, so it is pinned per roll.
    /// </summary>
    public bool DisplayReferredStage2 { get; set; } = true;

    /// <summary>
    /// The Cineon step-4 target: the space the positive is converted into, Stage 2 adjusts in, and
    /// the file is written in. By <see cref="ColorSpaceDef.Name"/>.
    ///
    /// A PER-ROLL RENDER PARAMETER, not a view setting and not an export setting. It has to be:
    /// Stage 2 runs inside this space, so it changes the rendered pixels, and the same adjustment
    /// numbers land differently in a narrower space. That is the intended behaviour — picking
    /// Kodak 2383 and then grading is how you grade FOR 2383 — but it means the choice belongs
    /// with the roll's other render parameters and must be saved alongside them.
    ///
    /// Stored as a string rather than an enum so a project written by a newer build naming a space
    /// this one lacks degrades to the default instead of failing to parse.
    /// </summary>
    public string OutputSpace { get; set; } = "sRGB";

    /// <summary>
    /// The resolved step-4 target; <see cref="ColorPipeline.DefaultOutput"/> when the stored name
    /// is unknown or names a scene-referred space.
    ///
    /// ACEScg is rejected here rather than trusted: it is a legitimate registered space and a
    /// legitimate WORKING space, but Stage 2's operations have no meaning in it (it is unbounded
    /// and scene-linear), so accepting it would silently produce a render whose contrast pivot
    /// sits nowhere near mid-grey.
    /// </summary>
    public ColorSpaceDef ResolvedOutputSpace
    {
        get
        {
            var s = ColorSpaces.ByName(OutputSpace, ColorPipeline.DefaultOutput);
            return OutputRender.IsDisplayReferred(s) ? s : ColorPipeline.DefaultOutput;
        }
    }

    /// <summary>
    /// Peak luminance, in nits, for a scene-referred extended (HDR) render. Zero — the default —
    /// means the roll renders to the established display-referred SDR terminal.
    ///
    /// <para>
    /// A PLAIN NUMBER RATHER THAN A MODE FLAG, and zero rather than a nullable, so that a project
    /// written before this existed loads as SDR without a migration and a project written by a
    /// newer build naming a peak this one cannot reach still loads (D-013's spirit: absent means
    /// the old behaviour, and the old behaviour is never rewritten underneath the user).
    /// </para>
    ///
    /// <para>
    /// IT IS A PROPERTY OF THE PROJECT, NOT OF THE MONITOR. Invariant I5 forbids the display
    /// environment from changing the render, so this is what the user asked the picture to BE.
    /// An SDR display showing it clips; that is the presentation contract's business.
    /// </para>
    /// </summary>
    public double HdrPeakNits { get; set; }

    /// <summary>
    /// The resolved step-4 terminal (D-022): an extended target when <see cref="HdrPeakNits"/>
    /// names a reachable peak, and otherwise the SDR target that reproduces today's rendering
    /// exactly.
    ///
    /// <para>
    /// A peak at or below <see cref="OutputTarget.ReferenceWhiteNits"/> resolves to SDR rather
    /// than throwing, for the same reason <see cref="ResolvedOutputSpace"/> falls back instead of
    /// failing: a stored value this build cannot honour must degrade to the safe rendering, not
    /// stop the roll from opening.
    /// </para>
    /// </summary>
    public OutputTarget ResolvedOutputTarget =>
        double.IsFinite(HdrPeakNits) && HdrPeakNits > OutputTarget.ReferenceWhiteNits
            ? OutputTarget.Hdr((float)HdrPeakNits)
            : OutputTarget.Sdr(ResolvedOutputSpace);

    /// <summary>
    /// The SDR member of the rendering these params describe (D-031): the same params with the
    /// HDR peak removed, an HDR LUT dropped (an SDR print stock is KEPT — it is the SDR member's
    /// own rendering, D-034), and the output space set to <paramref name="baseSpace"/> (sRGB
    /// when null). For an SDR roll it is <c>this</c>, untouched, so nothing that was
    /// bit-identical before HDR existed stops being so.
    ///
    /// <para>
    /// WHY ONE HELPER. An extended render (D-021) has exactly one SDR counterpart — the
    /// <c>asymptote = 1</c> member of its own shoulder family, bit-identical below the knee — and
    /// every surface that can only show SDR has to show THAT one, or the roll is a different
    /// picture in every window: the gain-map JPEG's base (D-030), the film-strip thumbnails, the
    /// catalog cover and the contact sheet all draw it from here. Clipping the extended render
    /// at 1.0 instead would blow the highlights that the preview and the export keep. A print
    /// stock stays: under D-034 the extended render is that very print with its highlights
    /// opened up, bit-identical below the knee, so the print IS what the HDR display shows in
    /// the shadows and mid-tones. An HDR LUT (PQ out) has no SDR member and is dropped.
    /// </para>
    /// </summary>
    public FrameParams SdrRendition(ColorSpaceDef? baseSpace = null,
        ColorPipelineVersion version = ColorPipelineVersion.ManagedV2)
    {
        if (!ResolvedOutputTarget.IsExtended) return this;
        FrameParams q = Clone();
        q.ApplySdrRendition(baseSpace ?? ColorSpaces.Srgb, version);
        return q;
    }

    internal FrameParams SdrProjection(ColorSpaceDef space, ColorPipelineVersion version)
    {
        // Source corrections and geometry are read-only, shared by the two finished plans.
        var projected = (FrameParams)MemberwiseClone();
        projected.CinemaDiSettings = CinemaDiSettings.Clone();
        projected.ApplySdrRendition(space, version);
        return projected;
    }

    public bool UsesCreativeLut(ColorPipelineVersion version, OutputTarget? target = null) =>
        version == ColorPipelineVersion.DiV3 && !IsPositiveFilm && RenderWorkflow == RenderWorkflowMode.CinemaDi
        && CinemaDiSettings.RenderBranch == CinemaDiRenderBranch.DigitalCinema
        && CinemaDiSettings.DigitalCreativeLutStrength > 0
        && CinemaDiSettings.DigitalCreativeContract?.AppliesTo((target ?? ResolvedOutputTarget).IsExtended || DerivedFromPeakNits.HasValue) == true;

    // Only the projected SDR template carries this value. A standalone SDR request
    // derives directly from the authored peak, without a delivery-specific shoulder.
    internal double? DerivedFromPeakNits { get; private set; }

    // For a render-owned projection only, once the master has been finished.
    internal void ApplySdrRendition(ColorSpaceDef baseSpace, ColorPipelineVersion version)
    {
        if (!ResolvedOutputTarget.IsExtended) return;
        // The companion follows the HDR grade, including bypass of dormant SDR looks.
        if (version == ColorPipelineVersion.DiV3 && RenderWorkflow == RenderWorkflowMode.CinemaDi
            && CinemaDiSettings.RenderBranch == CinemaDiRenderBranch.DigitalCinema)
        {
            if (UsesCreativeLut(version)) DerivedFromPeakNits = HdrPeakNits;
            else if (CinemaDiSettings.DigitalCreativeContract != null) CinemaDiSettings.DigitalCreativeLutStrength = 0;
        }
        if (version == ColorPipelineVersion.DiV3 && AllowsPrintLut(version) &&
            CinemaDiSettings.ExternalContract is { DeriveSdr: true } pq && HdrPeakNits < pq.MasterPeakNits)
            DerivedFromPeakNits = HdrPeakNits;
        HdrPeakNits = 0d;
        OutputSpace = baseSpace.Name;
        if (!AllowsPrintLut(version)) return;
        if (version == ColorPipelineVersion.DiV3 && (CinemaDiSettings.ExternalContract != null ||
            PrintStockCatalog.Find(PrintLut) != null)) return;
        // Resolve rather than parse: whether the cube is an HDR LUT is a fact about the file
        // (or the roll's declaration), and an unloadable cube is dropped exactly as before so
        // the SDR surfaces still render.
        CubeLut? lut = PrintLuts.Resolve(PrintLut);
        if (lut is null || LutContractFor(lut).IsExtendedOutput)
        {
            // Legacy PQ-only companions use the analytic SDR transform with the SAME trim.
            if (version == ColorPipelineVersion.DiV3)
            {
                CinemaDiSettings.Finish = ActiveFinish;
                CinemaDiSettings.RenderBranch = CinemaDiRenderBranch.DigitalCinema;
                CinemaDiSettings.DigitalDrt = DigitalCinemaDrt.ClassicV1;
                CinemaDiSettings.DigitalCreativeLutStrength = 0;
                CinemaDiSettings.ExternalContract = null;
            }
            PrintLut = "";
            PrintLutOutput = "";
        }
    }

    /// <summary>
    /// The print-film emulation applied between Stage 1 and the output space — a path to a
    /// <c>.cube</c> file, or empty for none.
    ///
    /// WHY THIS IS NOT AN OUTPUT SPACE. The picker used to carry "Kodak2383" as a
    /// <see cref="ColorSpaceDef"/>, i.e. three chromaticity coordinates standing in for a print
    /// stock. That was a category error and it was removed: a stock's look is per-channel density
    /// curves plus cross-channel coupling, which no set of primaries can express. It is a
    /// function of three variables, so a cube is the right shape for it and a gamut is not.
    /// The two choices stay orthogonal — a roll picks a stock AND a space to write, because
    /// after the emulation the picture still has to be encoded into something.
    ///
    /// WHY IT DOES NOT ADD ADJUSTMENT CONTROLS. In a DI suite the grade before the print
    /// emulation is a separate log-domain stage (printer lights). Here that stage already exists
    /// and is already on screen: it is <see cref="DMaxPerChannel"/> and
    /// <see cref="DMinPerChannel"/>, whose distance is the roll's contrast and whose per-channel
    /// differences are its colour balance. Adding a second set of log-domain sliders under
    /// Stage 2 would put two differently-named controls on one degree of freedom — the exact
    /// failure <see cref="DensityEndpoints"/> exists to prevent, and the one the Display tab
    /// already refuses for colour balance. So Stage 2 is untouched by this feature: everything it
    /// does happens AFTER the cube, in the display domain where its definitions hold.
    ///
    /// Stored as a path rather than a built-in name because the cubes cannot be redistributed
    /// with the app — vendors license them individually — and because a path generalises to any
    /// stock the user owns without this enum growing a case per film.
    /// </summary>
    public string PrintLut
    {
        get => CinemaDiSettings.PrintLut;
        set => CinemaDiSettings.SetLegacyPath(value);
    }

    /// <summary>
    /// The roll's declaration of what <see cref="PrintLut"/> emits — a
    /// <see cref="LutOutputEncoding"/> name, or empty to take whatever the cube's own header
    /// prefilled (D-033). Empty in every project written before the contract existed, which
    /// keeps those rendering exactly as they did: the header is what they rendered with. The
    /// input side has no field: it is Cineon, always (<see cref="LutInputEncoding"/>).
    /// </summary>
    public string PrintLutOutput { get => CinemaDiSettings.PrintLutOutput; set => CinemaDiSettings.PrintLutOutput = value; }

    /// <summary>
    /// The contract <paramref name="lut"/> is rendered through on this roll: the roll's own
    /// output declaration where it has one, else the cube's header. This is the ONLY place the
    /// two sources meet, so a declaration by the person who chose the file always outranks a
    /// comment in it, and a file that says nothing is not a file that says Rec709.
    /// </summary>
    public LutContract LutContractFor(CubeLut lut, ColorPipelineVersion version = ColorPipelineVersion.ManagedV2)
    {
        ArgumentNullException.ThrowIfNull(lut);
        PrintLuts.RequireCineon(lut);
        LutOutputEncoding output = Enum.TryParse(PrintLutOutput, ignoreCase: true, out LutOutputEncoding o)
                                   && Enum.IsDefined(o)
            ? o : lut.OutputEncoding;
        return new LutContract(lut.InputEncoding, output, version);
    }


    // ── Pre-inversion linear-domain corrections (before density inversion) ─────
    public EmbeddedLensCalibration? EmbeddedLens { get; set; }
    public LensfunCalibration? Lensfun { get; set; }
    public bool LensfunEnabled { get; set; }
    /// <summary>Provenance of the values filled into manual sliders; retained after fine tuning.</summary>
    public string LensCorrectionDiagnostic { get; set; } = "";
    public string LensCorrectionOrigin { get; set; } = "";
    public bool LensCorrectionHasVignette { get; set; }
    /// <summary>Manual radial distortion coefficient. k1&lt;0 barrel, k1&gt;0 pincushion; 0 = off.</summary>
    public double DistortionK1 { get; set; } = 0.0;
    /// <summary>Manual radial vignette corner gain strength. 0 = pass-through.</summary>
    public double VignetteAmount { get; set; } = 0.0;
    /// <summary>Vignette radial falloff exponent (larger = corners only).</summary>
    public double VignetteFalloff { get; set; } = 2.5;
    /// <summary>Mean-normalised LCC flat field (from <see cref="Lcc.LoadFlatField"/>); null = off.
    /// Applied after distortion, before vignette. Resized to the frame if dimensions differ.</summary>
    public ImageBuffer? LccFlatField { get; set; }
    /// <summary>
    /// The colour space the decoded negative is treated as being in — CIE xy for the R, G and B
    /// primaries, in that order. Null = sRGB's primaries, which is what the pipeline has always
    /// assumed implicitly.
    ///
    /// WHY THIS EXISTS. Nothing ever declared what space the decoded negative occupied. Nothing
    /// converted it either, so the density inversion silently treated the sensor's own primaries
    /// as sRGB's — an assumption, never a measurement. Measured against DiVERE's Kodak Gold 200
    /// dataset, letting these primaries move instead of pinning them to sRGB drops the fit error
    /// by 28% (docs/calibration/solve_input_primaries.py). The fixed assumption is a real,
    /// quantifiable error, and it sits at the INPUT — which is where it has to be fixed, not in a
    /// downstream scalar like chroma_grade.
    ///
    /// WHAT IT IS NOT: the camera manufacturer's ColorMatrix. That describes how the sensor sees
    /// a real SCENE, and a negative holds no scene — it holds dye densities. Three separate
    /// attempts to push the camera matrix through this pipeline all failed on real film for that
    /// reason. What belongs here is the EQUIVALENT primaries of the
    /// whole chain, sensor spectral response composed with the film's dye transmission, and that
    /// can only be solved from a chart — which is exactly what DiVERE's primaries_xy is.
    ///
    /// COUPLED TO t_base. The base is sampled in whatever space this declares, so changing one
    /// invalidates the other. Both are roll-level calibration and must be re-established together.
    ///
    /// NOTHING SETS THIS TODAY, and that is deliberate rather than an oversight. Two shortcuts
    /// look obvious and are both wrong:
    ///
    ///   • Defaulting it to sRGB would apply a real transform to data that is not in sRGB —
    ///     swapping one error for another and re-rendering every existing roll.
    ///   • Solving it from a chart the way docs/calibration/solve_input_primaries.py does returns
    ///     a blue primary sitting on the white point and a triangle spanning 7% of sRGB's area.
    ///     The optimiser used the primaries as free matrix coefficients to absorb the model's
    ///     residual; it measured nothing about any sensor.
    ///
    /// The real calibration needs a chart PHOTOGRAPHED ONTO the film, copied on the rig being
    /// calibrated, and solved JOINTLY with t_base and the endpoints — see THEORY.md, "Known
    /// limitation: the input primaries are never declared". Until that exists, leaving this null
    /// costs an off-diagonal residual on saturated colour (~0.53 on G→R); the diagonal part is
    /// absorbed by t_base and the endpoints, which is why the picture still looks right.
    /// </summary>
    public double[,]? InputPrimaries { get; set; }

    /// <summary>Runtime-only RAW negative-view transform; never enters film inversion or projects.</summary>
    public double[,]? NegativeCameraToWorking { get; set; }

    /// <summary>
    /// White point of <see cref="InputPrimaries"/> as CIE xy.
    ///
    /// Null means NO CHROMATIC ADAPTATION, which is only the same thing as "the working space's
    /// own white" — ACEScg's ~D60, not D65. <see cref="InputTransform.ToWorking"/> is where that
    /// is implemented, and it is the correct default: an absent declaration is the file declining
    /// to say, and adapting from an assumed D65 would apply a real Bradford transform to data
    /// nobody claimed was D65.
    ///
    /// This comment used to read "null = D65" while the implementation used the working white.
    /// The two never disagreed in practice because <see cref="InputPrimaries"/> is null on every
    /// roll, so the white point is never read — but a project file can carry a declared pair in,
    /// and then the comment would have been the only description of a transform it got wrong.
    /// </summary>
    public double[]? InputWhitePoint { get; set; }

    /// <summary>Path-A decouple matrix applied to the linear RAW before inversion (row-major
    /// 3×3, t_dec = t·Mᵀ); null = white-light passthrough. From import-time calibration.</summary>
    public double[,]? DecoupleMatrix { get; set; }
    /// <summary>Domain for <see cref="DecoupleMatrix"/> (default linear).</summary>
    public DecoupleMode DecoupleMode { get; set; } = DecoupleMode.Linear;
    /// <summary>Axis-accurate 3×3 chroma-compensation matrix fed into inversion; null = off.</summary>
    public double[,]? DecoupleChromaMatrix { get; set; }

    /// <summary>
    /// Use the C-41 process crosstalk matrix (<see cref="C41Crosstalk.Direction"/>) in place of
    /// chroma_grade's isotropic scalar. Off by default, so existing projects render unchanged.
    ///
    /// This is the structurally correct form of what chroma_grade approximates. The chroma C-41
    /// loses is an inter-channel effect, so no per-channel operation reaches it and no scalar
    /// describes it; measured across eight modelled stocks the relationship is one shared matrix
    /// direction with a per-stock strength (cosine similarity 0.9957–0.9997, and giving each
    /// stock its own matrix improves the fit by 0.1%). See docs/calibration/universal_crosstalk.py.
    ///
    /// When on, <see cref="Grade"/> scales the matrix — the direction is universal, the amount
    /// follows the single Cineon gamma. Ignored on Path A rolls, whose
    /// <see cref="DecoupleChromaMatrix"/> already occupies the same slot in the inversion and is
    /// solved for that roll's own light source.
    /// </summary>
    public bool UseC41Crosstalk { get; set; }
    /// <summary>Per-channel chroma amplification fed into inversion (chroma_grade ÷ amp); null = 1.
    /// IGNORED when <see cref="DecoupleChromaMatrix"/> is set — the two are alternatives, and the
    /// matrix already carries the amplification per chroma axis. Only callers without a matrix
    /// (the CLI's --decouple-chroma-amp) need this; the GUI sets the matrix instead.</summary>
    public double[]? DecoupleChromaAmp { get; set; }
    /// <summary>Enable sprocket/light-board masking (fill masked pixels white after inversion).</summary>
    public bool SprocketEnabled { get; set; } = false;
    /// <summary>Absolute luma cut for the sprocket mask; null = disabled.</summary>
    public double? SprocketThreshold { get; set; } = 0.9;

    /// <summary>Enable the non-destructive source-domain dust repair layer.</summary>
    public bool DustEnabled { get; set; } = false;
    /// <summary>Editable manual repairs in source-normalised space.</summary>
    public List<DustSpot> DustSpots { get; set; } = new();
    public DustMask? AutomaticDustMask { get; set; }

    // ── SceneBase adjustments (Stage 2, active only when intent == BASIC) ──────
    /// <summary>Per-channel white-balance gains (linear). Default 1 = pass-through.</summary>
    public double[] WbGains { get => ModernSettings.WbGains; set => ModernSettings.WbGains = value; }
    /// <summary>Exposure in stops (linear ×2^ev). 0 = pass-through.</summary>
    public double ExposureEv { get => ModernSettings.ExposureEv; set => ModernSettings.ExposureEv = value; }
    /// <summary>Levels black point (remap [black,white]→[0,1]). 0 = default.</summary>
    public double BlackPoint { get => ActiveFinish.BlackPoint; set => ActiveFinish.BlackPoint = value; }
    /// <summary>Levels white point. 1 = default.</summary>
    public double WhitePoint { get => ActiveFinish.WhitePoint; set => ActiveFinish.WhitePoint = value; }
    /// <summary>Contrast about mid-grey (gain 2^contrast). 0 = pass-through.</summary>
    public double Contrast { get => ModernSettings.Contrast; set => ModernSettings.Contrast = value; }
    /// <summary>Highlights lift/crush [-1,1]. 0 = pass-through.</summary>
    public double Highlights { get => ActiveFinish.Highlights; set => ActiveFinish.Highlights = value; }
    /// <summary>Shadows lift/crush [-1,1]. 0 = pass-through.</summary>
    public double Shadows { get => ActiveFinish.Shadows; set => ActiveFinish.Shadows = value; }
    /// <summary>Dedicated chroma scale (factor 1+sat). 0 = pass-through.</summary>
    public double Saturation { get => ActiveFinish.Saturation; set => ActiveFinish.Saturation = value; }

    // Per-channel tone curves: control points (x,y) in [0,1]. LegacyV1 preserves its historical
    // private gamma-2.2 interpretation; ManagedV2 samples these coordinates directly in the exact
    // target-profile encoding. Empty = identity. Master (M) applies first, then R/G/B.
    public List<(double X, double Y)> CurvePointsM { get => ActiveFinish.CurvePointsM; set => ActiveFinish.CurvePointsM = value; }
    public List<(double X, double Y)> CurvePointsR { get => ActiveFinish.CurvePointsR; set => ActiveFinish.CurvePointsR = value; }
    public List<(double X, double Y)> CurvePointsG { get => ActiveFinish.CurvePointsG; set => ActiveFinish.CurvePointsG = value; }
    public List<(double X, double Y)> CurvePointsB { get => ActiveFinish.CurvePointsB; set => ActiveFinish.CurvePointsB = value; }
    /// <summary>Master curve: true = hue-preserving luminance map; false = per-channel RGB.</summary>
    public bool CurvePreserveHue { get => ActiveFinish.CurvePreserveHue; set => ActiveFinish.CurvePreserveHue = value; }

    /// <summary>
    /// The curves' first and last points are the user's own endpoints — do NOT anchor to (0,0)
    /// and (1,1), and hold the endpoint value beyond them instead.
    ///
    /// Set by the curve editor, which materialises both ends the moment a curve is touched, so
    /// its first and last point always mean "the curve's black / white point, wherever it sits".
    ///
    /// Curves written before endpoints were draggable have interior points only, with the corners
    /// implied — they load with this FALSE and keep ramping into the corners exactly as they
    /// always did. That is why this is a stored flag rather than something inferred from the
    /// points: a dragged endpoint and an ordinary interior point are indistinguishable by
    /// geometry, and guessing wrong either bends a straight line or silently re-renders every
    /// S-curve ever saved.
    /// </summary>
    public bool CurveHasEndpoints { get => ActiveFinish.CurveHasEndpoints; set => ActiveFinish.CurveHasEndpoints = value; }

    // ── Geometry (export path: orientation → rotation → crop) ──────────────────
    /// <summary>Normalised crop rect (x,y,w,h) in [0,1]; null = no crop.</summary>
    public (double X, double Y, double W, double H)? CropRect { get; set; }

    /// <summary>
    /// The share of the source file this frame was cut from at import — its cell of a split
    /// strip — or null when the frame owns the whole file.
    ///
    /// Recorded because <see cref="CropRect"/> cannot carry it: a split frame starts with the two
    /// equal, and the first crop the user draws OVERWRITES the rect, at which point nothing is
    /// left to say which negative of the strip this frame is. That is only a problem for the one
    /// operation that has to compare frames — broadcasting a crop across the roll. A crop is
    /// stored against the whole FILE, so on a split strip the source frame's rect names a patch
    /// of ITS negative; handing that same rect to the siblings points them all at that one patch
    /// and the copies collapse into a single repeated image. The fix needs each frame's own cell
    /// to re-anchor against, and this is it.
    ///
    /// Null for ordinary frames, where the cell IS the file and the verbatim copy was always
    /// right. Also null for virtual copies of a whole frame — they genuinely share every pixel.
    /// </summary>
    public (double X, double Y, double W, double H)? SplitCell
    {
        get => _splitCell;
        set
        {
            _splitCell = value;
            IsSplitFrame = value is { W: > 0, H: > 0 };
        }
    }
    private (double X, double Y, double W, double H)? _splitCell;

    /// <summary>Split provenance, independent of the current crop. A legacy split frame may
    /// still have this flag when its original cell is unavailable.</summary>
    public bool IsSplitFrame { get; set; }
    /// <summary>Straighten rotation in degrees (clockwise). 0 = none.</summary>
    public string AutoCropReviewReason { get; set; } = "";
    public AutoCropRecovery? AutoCropRecovery { get; set; }
    public double Rotation { get; set; } = 0.0;
    /// <summary>Discrete 90° clockwise turns (0–3), applied before straighten + crop.</summary>
    public int QuarterTurns { get; set; } = 0;
    /// <summary>Mirror left↔right (after the 90° turns).</summary>
    public bool FlipH { get; set; } = false;
    /// <summary>Mirror top↔bottom.</summary>
    public bool FlipV { get; set; } = false;

    /// <summary>Deep copy for undo snapshots. Arrays/lists are cloned; large immutable
    /// roll-level references (LCC field, decouple matrices) are shared by reference.</summary>
    public FrameParams Clone() => new()
    {
        TBase = (double[])TBase.Clone(),
        DMaxPerChannel = (double[])DMaxPerChannel.Clone(),
        DMinPerChannel = (double[])DMinPerChannel.Clone(),
        ChromaChannelScale = (double[])ChromaChannelScale.Clone(),
        Monochrome = Monochrome,
        IsPositiveFilm = IsPositiveFilm,
        PositiveCalibrated = PositiveCalibrated,
        PositiveWhiteReferenceSet = PositiveWhiteReferenceSet,
        PositiveBlackReferenceSet = PositiveBlackReferenceSet,
        PositiveCameraToWorking = PositiveCameraToWorking is null ? null : (double[,])PositiveCameraToWorking.Clone(),
        PositiveCameraWhiteBalance = PositiveCameraWhiteBalance is null ? null : (double[])PositiveCameraWhiteBalance.Clone(),
        OutputIntent = OutputIntent,
        DisplayReferredStage2 = DisplayReferredStage2,
        OutputSpace = OutputSpace,
        HdrPeakNits = HdrPeakNits,
        DerivedFromPeakNits = DerivedFromPeakNits,
        RenderWorkflow = RenderWorkflow,
        ModernSettings = ModernSettings.Clone(),
        CinemaDiSettings = CinemaDiSettings.Clone(),
        DarkroomSettings = DarkroomSettings.Clone(),
        CalibrationOverride = CalibrationOverride?.Clone(),
        DistortionK1 = DistortionK1,
        EmbeddedLens = EmbeddedLens?.Copy(),
        Lensfun = Lensfun,
        LensfunEnabled = LensfunEnabled,
        LensCorrectionDiagnostic = LensCorrectionDiagnostic,
        LensCorrectionOrigin = LensCorrectionOrigin,
        LensCorrectionHasVignette = LensCorrectionHasVignette,
        VignetteAmount = VignetteAmount,
        VignetteFalloff = VignetteFalloff,
        LccFlatField = LccFlatField,
        InputPrimaries = InputPrimaries,
        NegativeCameraToWorking = NegativeCameraToWorking,
        InputWhitePoint = InputWhitePoint,
        DecoupleMatrix = DecoupleMatrix,
        DecoupleMode = DecoupleMode,
        DecoupleChromaMatrix = DecoupleChromaMatrix,
        UseC41Crosstalk = UseC41Crosstalk,
        DecoupleChromaAmp = DecoupleChromaAmp,
        SprocketEnabled = SprocketEnabled,
        SprocketThreshold = SprocketThreshold,
        DustEnabled = DustEnabled,
        DustSpots = DustSpots.ConvertAll(s => s with { Path = s.Path?.ToArray() }),
        AutomaticDustMask = AutomaticDustMask,
        AutoCropReviewReason = AutoCropReviewReason,
        AutoCropRecovery = AutoCropRecovery,
        CropRect = CropRect,
        SplitCell = SplitCell,
        IsSplitFrame = IsSplitFrame,
        Rotation = Rotation,
        QuarterTurns = QuarterTurns,
        FlipH = FlipH,
        FlipV = FlipV,
    };

    /// <summary>Validate the invariants Python enforces in <c>__post_init__</c>.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(RenderWorkflow))
            throw new ArgumentOutOfRangeException(nameof(RenderWorkflow));
        ModernSettings.Validate();
        CinemaDiSettings.Validate();
        DarkroomSettings.Validate();
        CalibrationOverride?.Validate();
        Require3(TBase, nameof(TBase));
        Require3(DMaxPerChannel, nameof(DMaxPerChannel));
        Require3(DMinPerChannel, nameof(DMinPerChannel));
        Require3(ChromaChannelScale, nameof(ChromaChannelScale));

        foreach (var v in TBase)
            if (v <= 0) throw new ArgumentException($"TBase values must be positive, got [{string.Join(',', TBase)}]");
        // 白端必须严格高于黑端，否则该通道的跨度反号，斜率变负，画面正负颠倒。这是两端模型
        // 唯一的硬约束——两端各自的绝对值都可以是任意实数（暗端为负也合法：比裸片基还透光的
        // 区域确实存在），只有它们的**顺序**不能颠倒。
        for (int c = 0; c < 3; c++)
            if (DMaxPerChannel[c] <= DMinPerChannel[c])
                throw new ArgumentException(
                    $"DMax must exceed DMin per channel, got DMax=[{string.Join(',', DMaxPerChannel)}] " +
                    $"DMin=[{string.Join(',', DMinPerChannel)}]");
    }

    private static void Require3(double[] v, string name)
    {
        if (v is null || v.Length != 3)
            throw new ArgumentException($"{name} must have length 3");
    }
}
