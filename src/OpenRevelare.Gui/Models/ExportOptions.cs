using System.Text.Json.Serialization;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Models;

/// <summary>Container the export writes into. Only what an encoder actually exists for.</summary>
public enum ExportFormat
{
    /// <summary>
    /// TIFF selection persisted for compatibility: normalized output is RGB16, while
    /// <see cref="ExportLinear"/> upgrades the same container choice to RGB float32.
    /// </summary>
    Tiff16,
    /// <summary>8-bit JPEG, 4:4:4.</summary>
    Jpeg,
    /// <summary>
    /// 16-bit LinearRaw DNG with the finished SDR grade and neutral rendering defaults.
    /// </summary>
    Dng,
    /// <summary>HEVC Main10: SDR with exact ICC, or direct PQ / Adaptive HDR.</summary>
    Heic,
}

/// <summary>
/// Effective ICC state shown by the export dialog. <see cref="CanChange"/> is true only when
/// the user may choose whether to embed a profile. Forced states include untagged DI log.
/// </summary>
public readonly record struct ExportIccUiState(bool EmbedIcc, bool CanChange)
{
    public bool IsForced => !CanChange;
}

/// <summary>
/// Pure UI policy mirroring the typed export boundary: only the exact built-in, display-referred
/// sRGB route may deliberately omit its ICC. All wider/different display encodings and every
/// scene-linear export require the exact profile describing their pixels.
/// </summary>
public static class ExportIccUiPolicy
{
    /// <param name="outputSpace">The space the FILE's display-referred pixels are in: the roll's
    /// output space, or for a gain-map JPEG its base space.</param>
    /// <param name="exportLinear">Float32 intermediate TIFF.</param>
    /// <param name="requestedEmbedIcc">The persisted preference.</param>
    /// <param name="hdrMaster">The file is the extended linear carrier (a float32 TIFF of an HDR
    /// roll); it is only readable with the carrier's exact profile, so the choice is forced.</param>
    /// <param name="isDiNegativeHandoff">The roll uses uncharacterized Cineon for its intermediate.</param>
    public static ExportIccUiState Resolve(
        ColorSpaceDef outputSpace,
        bool exportLinear,
        bool requestedEmbedIcc,
        bool hdrMaster = false,
        bool isDiNegativeHandoff = false, ExportDeliveryIntent deliveryIntent = ExportDeliveryIntent.Finished)
    {
        if (deliveryIntent == ExportDeliveryIntent.SceneLinearDng) return new(true, false);
        if (deliveryIntent is ExportDeliveryIntent.CineonBase or ExportDeliveryIntent.CineonGraded) return new(false, false);
        if (exportLinear && isDiNegativeHandoff) return new(EmbedIcc: false, CanChange: false);
        // Full record equality is intentional. A space merely named "sRGB" is not proof that its
        // primaries, white point and transfer function are the exact built-in sRGB definition.
        bool canOmit = !exportLinear && !hdrMaster && outputSpace == ColorSpaces.Srgb;
        return new ExportIccUiState(
            EmbedIcc: canOmit ? requestedEmbedIcc : true,
            CanChange: canOmit);
    }
}

/// <summary>
/// Everything the export dialog decides. Persisted in settings.json, because an export preset is
/// the kind of thing a person picks once and then wants every time.
///
/// Output colour space is NOT here any more, only carried through: it became a render parameter
/// when Stage 2 started running inside it, so it lives on the roll and is picked in the main
/// window. The export writes what the render already produced and labels it accordingly — which
/// is what makes the preview WYSIWYG rather than an approximation of the file.
///
/// Resizing lands on the requested long edge exactly, via <see cref="Resample.ToLongEdge"/>. It used
/// to be an integer box factor — right for a preview, wrong for a delivery file, where "2048" came
/// out as 1943 and read as a bug.
/// </summary>
public sealed class ExportOptions
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ExportFormat Format { get; set; } = ExportFormat.Tiff16;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TiffIO.CompressionMode TiffCompression { get; set; } = TiffIO.CompressionMode.Lzw;

    public int JpegQuality { get; set; } = 95;

    public int HeicQuality { get; set; } = 90;

    /// <summary>Use ISO gain-map HEIC instead of direct PQ.</summary>
    public bool HeicAdaptiveHdr { get; set; }

    public bool PhotoLabCompatibleDng { get; set; }

    /// <summary>Copy portable source capture EXIF; rendering/geometry tags are regenerated.</summary>
    public bool KeepSourceExif { get; set; } = true;

    /// <summary>One export's film exposure; never silently reused on the next roll.</summary>
    [JsonIgnore]
    public FilmCaptureMetadata? FilmCapture { get; set; }

    /// <summary>Detached per-frame metadata in roll export order; never a reusable preset.</summary>
    [JsonIgnore]
    public FilmCaptureMetadata[]? FrameFilmCaptures { get; set; }

    public ExportOptions ForFrame(int index)
    {
        var result = Clone();
        result.FilmCapture = FrameFilmCaptures is { } frames ? frames[index] : FilmCapture;
        result.FrameFilmCaptures = null;
        return result;
    }

    /// <summary>
    /// Embed the profile describing what was written. This is a user preference only for exact
    /// display-referred sRGB; wider/different display spaces and scene-linear output normalize it
    /// to <see langword="true"/> before export.
    /// </summary>
    public bool EmbedIcc { get; set; } = true;

    /// <summary>
    /// Write a float32 intermediate, skipping the display render and Stage 2. DiV3 negatives
    /// carry untagged Cineon density, graded only in Cinema DI. Other rolls carry tagged linear ACEScg.
    ///
    /// This is what the old roll-level "线性" output intent became. It is an EXPORT property, not
    /// a roll mode — the file is an intermediate for someone else's grading suite, so the person
    /// asking for it wants this one file linear, not their working preview stripped of every
    /// adjustment. Keeping it here is also what lets the preview stay honest: the main window
    /// always shows the full render, so the output-space picker means what it says.
    ///
    /// Not persisted: an export preset that silently defaulted to linear would hand somebody an
    /// unviewable file the next time they exported without looking.
    /// </summary>
    [JsonIgnore]
    public bool ExportLinear { get; set; }

    [JsonIgnore] public ExportDeliveryIntent DeliveryIntent { get; set; } = ExportDeliveryIntent.Finished;
    public bool IncludeDarkroomPaperBorder { get; set; } = true;
    public bool IncludeDiPrintGradeInHandoff { get; set; } = true;

    internal ExportDeliveryIntent ResolveIntent(ColorPipelineVersion version, FrameParams p) =>
        DeliveryIntent != ExportDeliveryIntent.Finished || !ExportLinear || version != ColorPipelineVersion.DiV3 || p.IsPositiveFilm
            ? DeliveryIntent
            : IncludeDiPrintGradeInHandoff && p.RenderWorkflow == RenderWorkflowMode.CinemaDi
                ? ExportDeliveryIntent.CineonGraded : ExportDeliveryIntent.CineonBase;

    [JsonIgnore]
    public bool IsDiNegativeHandoff { get; set; }

    [JsonIgnore]
    public RenderWorkflowMode RenderWorkflow { get; set; }

    /// <summary>
    /// The space the file is written in, by <see cref="ColorSpaceDef.Name"/> — CARRIED from the
    /// roll, not chosen here.
    ///
    /// It moved to the main window because it stopped being an export decision: Stage 2 runs
    /// inside this space, so it changes the picture, and choosing it at export time would mean
    /// grading against one space and writing another. The dialog reports it; the roll owns it.
    ///
    /// Not persisted in settings for the same reason — an export preset that pinned a colour space
    /// would silently override the roll's own on the next export.
    /// </summary>
    [JsonIgnore]
    public string ColorSpace { get; set; } = "sRGB";

    /// <summary>The resolved destination space; the pipeline default when the name is unknown.</summary>
    [JsonIgnore]
    public ColorSpaceDef ResolvedColorSpace => ColorSpaces.ByName(ColorSpace, ColorPipeline.DefaultOutput);

    /// <summary>
    /// The roll's HDR limit in stops above SDR white, zero while HDR is off — CARRIED from the
    /// roll like <see cref="ColorSpace"/>, for the same reason: it is the render's master
    /// parameter (D-029), not an export decision. It decides what a format means: a TIFF of an
    /// HDR roll is the float32 linear master, a JPEG of one is a gain-map JPEG.
    /// </summary>
    [JsonIgnore]
    public double HdrLimitStops { get; set; }

    [JsonIgnore]
    public bool IsHdr => HdrLimitStops > 0d;

    /// <summary>An HDR JPEG or Adaptive HDR HEIC: SDR base plus gain map.</summary>
    [JsonIgnore]
    public bool WritesGainMap => DeliveryIntent == ExportDeliveryIntent.Finished && IsHdr && (Format == ExportFormat.Jpeg || (Format == ExportFormat.Heic && HeicAdaptiveHdr)) && !ExportLinear;

    /// <summary>
    /// The colour space of a gain-map JPEG's SDR base, by name — the file's container primaries.
    /// This IS an export decision, unlike <see cref="ColorSpace"/>: the HDR rendering has no
    /// output space (its carrier is unbounded, D-024), and which display space the base is
    /// written in changes the file's compatibility, not the picture. Persisted, because it is a
    /// delivery preference. sRGB by default: every reader assumes it; Display P3 is what phone
    /// cameras write and keeps more of a wide-gamut highlight.
    /// </summary>
    public string HdrBaseSpace { get; set; } = "sRGB";

    /// <summary>The base spaces a gain-map JPEG may be written in.</summary>
    [JsonIgnore]
    public static IReadOnlyList<ColorSpaceDef> GainMapBaseSpaces { get; } =
        [ColorSpaces.Srgb, ColorSpaces.DisplayP3];

    [JsonIgnore]
    public ColorSpaceDef ResolvedHdrBaseSpace
    {
        get
        {
            ColorSpaceDef s = ColorSpaces.ByName(HdrBaseSpace, ColorSpaces.Srgb);
            return GainMapBaseSpaces.Contains(s) ? s : ColorSpaces.Srgb;
        }
    }

    /// <summary>
    /// The space the file's display-referred pixels are in: the gain-map base for an HDR JPEG,
    /// otherwise the roll's output space. This is what the ICC policy is resolved against.
    /// </summary>
    [JsonIgnore]
    public ColorSpaceDef FileDisplaySpace => WritesGainMap ? ResolvedHdrBaseSpace : ResolvedColorSpace;

    public bool Downsample { get; set; }

    /// <summary>The long edge when <see cref="Downsample"/> is on, hit EXACTLY (see
    /// <see cref="Resample.ToLongEdge"/>).</summary>
    public int MaxLongEdge { get; set; } = 2048;

    /// <summary>
    /// Also ENLARGE a frame whose long edge is already under <see cref="MaxLongEdge"/>. Off by
    /// default and stated as a choice, because interpolation cannot add detail the scan did not
    /// record — the person asking for a fixed delivery size wants it anyway, and the person asking
    /// for "no bigger than 2048" would be startled by it.
    /// </summary>
    public bool AllowUpscale { get; set; }

    /// <summary>
    /// Output sharpening for the delivered file; see <see cref="OutputSharpen"/>. Persisted, because
    /// it follows from where the files go and that rarely changes between sessions.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OutputSharpen.Level Sharpen { get; set; } = OutputSharpen.Level.None;

    /// <summary>
    /// Whether sharpening applies to the file this export is about to write.
    ///
    /// It is an operation on FINISHED, bounded, display-encoded pixels, so three of the four
    /// deliveries are out and each for its own reason. A scene-linear TIFF and a linear DNG are
    /// material for another program's grade: the receiving application sharpens at ITS output size,
    /// and detail baked in here would be sharpened twice. An HDR render is unbounded, and an unsharp
    /// mask's overshoot on a 4-stop highlight is not a halo but a hole. What is left — the ordinary
    /// TIFF and JPEG — is exactly the case output sharpening exists for.
    /// </summary>
    [JsonIgnore]
    public bool SharpenApplies => DeliveryIntent == ExportDeliveryIntent.Finished && !IsDng && !ExportLinear && !IsHdr;

    /// <summary>
    /// The filename template a ROLL export names its files with; see <see cref="ExportNaming"/>.
    /// Single-frame export only borrows it for the save dialog's suggested name, because that
    /// dialog already asks.
    /// </summary>
    public string NameTemplate { get; set; } = ExportNaming.Default;

    /// <summary>
    /// Keep a JPEG or HEIC under <see cref="MaxFileSizeMb"/> by reducing quality before size.
    /// Lossless TIFF and linear DNG have no lossy quality setting to search.
    /// </summary>
    public bool LimitFileSize { get; set; }

    /// <summary>The ceiling, in MiB (1 MB = 1024 × 1024 bytes — what Windows Explorer shows).</summary>
    public double MaxFileSizeMb { get; set; } = 10d;

    /// <summary>The complete-file byte ceiling for JPEG/HEIC, null when none applies.</summary>
    [JsonIgnore]
    public long? MaxFileBytes =>
        DeliveryIntent == ExportDeliveryIntent.Finished && LimitFileSize && Format is (ExportFormat.Jpeg or ExportFormat.Heic) && !ExportLinear && MaxFileSizeMb > 0d
            ? (long)Math.Round(MaxFileSizeMb * 1024d * 1024d)
            : null;

    /// <summary>What a roll export does when the name is taken. Single-frame export ignores this —
    /// its save dialog already asked.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ExportFile.ConflictPolicy Conflict { get; set; } = ExportFile.ConflictPolicy.Unique;

    public string Extension => DeliveryIntent == ExportDeliveryIntent.SceneLinearDng ? "dng"
        : DeliveryIntent is ExportDeliveryIntent.CineonBase or ExportDeliveryIntent.CineonGraded ? "tif"
        : Format switch
    {
        ExportFormat.Jpeg => "jpg",
        ExportFormat.Dng => "dng",
        ExportFormat.Heic => "heic",
        _ => "tiff",
    };

    /// <summary>
    /// A DNG is linear by construction and carries its colour as DNG tags rather than as an ICC
    /// profile, so the two options that describe a display-referred file do not apply to it.
    /// </summary>
    [JsonIgnore]
    public bool IsDng => DeliveryIntent == ExportDeliveryIntent.SceneLinearDng ||
        (DeliveryIntent == ExportDeliveryIntent.Finished && Format == ExportFormat.Dng);

    public ExportOptions Clone()
    {
        var copy = (ExportOptions)MemberwiseClone();
        copy.FrameFilmCaptures = FrameFilmCaptures?.ToArray();
        return copy;
    }

    /// <summary>The picker's label for a level — named after the delivery, as the levels are.</summary>
    public static string SharpenName(OutputSharpen.Level level) => level switch
    {
        OutputSharpen.Level.Low => Loc.T("低（屏幕）"),
        OutputSharpen.Level.Standard => Loc.T("标准"),
        OutputSharpen.Level.High => Loc.T("高（送印）"),
        _ => Loc.T("无（保留颗粒）"),
    };

    /// <summary>The levels, in the order the picker offers them.</summary>
    public static IReadOnlyList<OutputSharpen.Level> SharpenLevels { get; } =
    [
        OutputSharpen.Level.None,
        OutputSharpen.Level.Low,
        OutputSharpen.Level.Standard,
        OutputSharpen.Level.High,
    ];

    /// <summary>
    /// The ready-made naming schemes, in the order the picker offers them. A template is exact and
    /// unreadable — "{Roll}_{Seq}" says nothing until something expands it — so what the dialog
    /// offers is this list by name, with the expanded result of the choice shown beside it. A
    /// preset is only a spelling of a template, not a second kind of setting: what is stored and
    /// what the export reads is still <see cref="NameTemplate"/>.
    ///
    /// The scan's own name comes first because it is <see cref="ExportNaming.Default"/> — what a
    /// roll export did before templates existed. Anything not in this list is a template the user
    /// wrote, and the dialog says so rather than pretending one of these was chosen.
    /// </summary>
    public static IReadOnlyList<string> NameTemplates { get; } =
    [
        ExportNaming.Default,          // {Original}
        "{Roll}_{Seq}",
        "{RollNo}_{Seq}",
        "{Date}_{Roll}_{Seq}",
        "{Roll}_{Film}_{Seq}",
        "{Roll}_{Original}",
    ];

    /// <summary>
    /// What a scheme is called. Named after what it spends, in the order it spends it, so the name
    /// and the example under it say the same thing twice — once in words, once in a filename.
    /// Anything unrecognised is the user's own template.
    /// </summary>
    public static string NameTemplateName(string? template) => (template ?? "").Trim() switch
    {
        "{Original}" => Loc.T("原文件名"),
        "{Roll}_{Seq}" => Loc.T("卷名 + 序号"),
        "{RollNo}_{Seq}" => Loc.T("卷号 + 序号"),
        "{Date}_{Roll}_{Seq}" => Loc.T("冲洗日期 + 卷名 + 序号"),
        "{Roll}_{Film}_{Seq}" => Loc.T("卷名 + 胶卷 + 序号"),
        "{Roll}_{Original}" => Loc.T("卷名 + 原文件名"),
        _ => Loc.T("自定义…"),
    };

    /// <summary>One line naming the decisions that change the file, for the dialog footer and the
    /// status bar — the same summary in both places, so what you confirmed is what gets reported.</summary>
    public string Summary() => SummaryCore() + " · "
        + (FilmCapture is not null || FrameFilmCaptures is not null
            ? (KeepSourceExif ? Loc.T("胶片 EXIF + 数字化来源") : Loc.T("胶片 EXIF"))
            : KeepSourceExif ? Loc.T("保留源 EXIF") : Loc.T("不保留源 EXIF"));

    private string SummaryCore()
    {
        string size = Downsample
            ? Loc.F($"长边 {MaxLongEdge}px") + (AllowUpscale ? Loc.T("（含放大）") : "")
            : Loc.T("原始尺寸");
        if (DeliveryIntent == ExportDeliveryIntent.SceneLinearDng) return Loc.F($"场景线性 DNG · {size} · DNG 色度标签");
        if (DeliveryIntent is ExportDeliveryIntent.CineonBase or ExportDeliveryIntent.CineonGraded || (ExportLinear && IsDiNegativeHandoff))
        {
            bool graded = DeliveryIntent == ExportDeliveryIntent.CineonGraded ||
                (DeliveryIntent == ExportDeliveryIntent.Finished && IncludeDiPrintGradeInHandoff && RenderWorkflow == RenderWorkflowMode.CinemaDi);
            return $"32-bit float TIFF · {size} · " + (graded ? Loc.T("Cineon 对数 · 含印片配光 · 无 ICC")
                : Loc.T("Cineon 对数 · 基础密度 · 无 ICC"));
        }
        if (SharpenApplies && Sharpen != OutputSharpen.Level.None)
            size += " · " + Loc.F($"锐化{SharpenName(Sharpen)}");
        string compression = TiffCompression switch
        {
            TiffIO.CompressionMode.None => Loc.T("不压缩"),
            TiffIO.CompressionMode.Deflate => "Deflate",
            _ => "LZW",
        };
        if (IsDng)
            return Loc.F($"16-bit 线性 DNG · {size} · {ResolvedColorSpace.Name} 原色")
                + (PhotoLabCompatibleDng ? " · " + Loc.T("PhotoLab 兼容") : "");
        if (Format == ExportFormat.Heic)
        {
            if (MaxFileBytes is not null) size += " · " + Loc.F($"≤ {MaxFileSizeMb:0.#} MB");
            string encoding = IsHdr
                ? (HeicAdaptiveHdr ? Loc.F($"Adaptive HDR +{HdrLimitStops:0.0} 档 · ISO 增益图") + " · " + ResolvedHdrBaseSpace.Name
                    : Loc.F($"HDR +{HdrLimitStops:0.0} 档 · BT.2020 PQ"))
                : ResolvedColorSpace.Name + " · " + Loc.T("嵌入 ICC");
            return Loc.F($"10-bit HEIC 品质 {HeicQuality}") + $" · {size} · {encoding}";
        }
        string format = ExportLinear
            ? Loc.F($"32-bit float TIFF · {compression}")
            : Format == ExportFormat.Jpeg
            ? Loc.F($"JPEG 品质 {JpegQuality}")
            : Loc.F($"16-bit TIFF · {compression}");
        if (MaxFileBytes is not null) size += " · " + Loc.F($"≤ {MaxFileSizeMb:0.#} MB");
        if (ExportLinear)
            return $"{format} · {size} · " + Loc.T("场景线性 ACEScg · 嵌入 ICC");
        if (IsHdr && Format != ExportFormat.Jpeg)
        {
            // The master: the carrier itself, which only its own profile describes.
            return Loc.F($"32-bit float TIFF · {compression}") + $" · {size} · "
                + Loc.F($"HDR 母版 +{HdrLimitStops:0.0} 档 · 嵌入 ICC");
        }
        if (WritesGainMap)
            format = Loc.F($"增益图 JPEG 品质 {JpegQuality}") + " · " + Loc.F($"HDR +{HdrLimitStops:0.0} 档");
        string space = WritesGainMap
            ? Loc.F($"基底 {ResolvedHdrBaseSpace.Name}")
            : ResolvedColorSpace.Name;
        ExportIccUiState icc = ExportIccUiPolicy.Resolve(
            FileDisplaySpace,
            exportLinear: false,
            EmbedIcc);
        string profile = icc.IsForced
            ? Loc.F($"嵌入 {FileDisplaySpace.Name} ICC")
            : icc.EmbedIcc
                ? Loc.T("嵌入 sRGB ICC")
                : Loc.T("不嵌入 ICC");
        return $"{format} · {size} · {space} · {profile}";
    }
}
