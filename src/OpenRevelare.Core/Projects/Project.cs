using System.Text.Json.Nodes;
using static OpenRevelare.Core.ProjectMigrations;

namespace OpenRevelare.Core;

/// <summary>
/// <c>.ncproj</c> project-file serialisation supports format versions 2–7.
/// Version 2 remains byte-schema-compatible with Python's <c>negative/project.py</c>
/// so a v2 roll edited in either build round-trips.
///
/// The file stores only calibration <em>source paths</em> (Path-A RGB cal files, LCC flat
/// field); the decouple matrix and flat field are recomputed on load, exactly as Python does.
/// Per-frame it stores the full <see cref="FrameParams"/>. Fields the C# build does not model
/// (lensfun_override, split_rects, per-frame text annotations) are echoed as Python-shaped
/// defaults so the file stays valid for the Python reader.
/// </summary>
public static class Project
{
    // ── Public data model ───────────────────────────────────────────────────────
    public sealed class RollMeta
    {
        public RenderWorkflowMode? RollWorkflow;
        public RollCalibration? RollCalibration;
        public CaptureWorkflowRun? CaptureWorkflow;
        public FilmSystemProfile? FilmSystemProfile { get; set; }
        public bool OpticalCalibrationStale { get; set; }
        public string InputType = "raw";      // "raw" | "tiff"
        public string SourcePath = "B";       // "A" (RGB light) | "B" (white light)

        public bool? TiffIsLinear;
        public string? CalSourcePath;         // Path-A calibration directory
        public Dictionary<string, string>? CalRgbPaths;   // {"R":…,"G":…,"B":…}
        public string? LccPath;
        // Availability is transient; a missing reference must not erase the saved choice.
        public bool? LccEnabled;
        /// <summary>Structured, roll-wide provenance for the exact automatic endpoints stored in
        /// the frames. Optional so old/Python projects remain valid and unknown keys stay benign.</summary>
        public FilmBaseEstimate? BaseCalibration;
        public HighlightEndpointEstimate? HighlightCalibration;
        public bool UsedFallbackHighlight;
        public string CameraBody = "", FilmStock = "", FilmIso = "", RollNumber = "";
        public string DevLab = "", DevProcess = "", DevDate = "", Location = "", RollNote = "";

        /// <summary>Frame format — 135, 120 (6x6), 4x5 … Free text on disk even though the UI
        /// offers a fixed list, because the list is a convenience and a roll shot on something
        /// the list does not name is still a roll.</summary>
        public string Format = "";
    }

    public sealed class Frame
    {
        public string SourcePath = "";
        public string? PhysicalFrameId;
        public FrameCalibrationOverride? CalibrationOverride;
        public bool IsVirtual;
        // Only frames from files with neither split metadata key can use crop-based migration.
        public bool AllowLegacySplitInference { get; init; }
        public bool? LccEnabled;
        public string? SourceFingerprint;
        public FrameParams Params = new();
    }

    public static FilmCalibrationSnapshot ResolveEffectiveCalibration(RollMeta? meta, Frame frame) =>
        (frame.CalibrationOverride ?? frame.Params.CalibrationOverride)?.Calibration
        ?? meta?.RollCalibration?.Baseline ?? FilmCalibrationSnapshot.From(frame.Params);

    public sealed class Data
    {
        public int LoadedFormatVersion { get; set; }
        // Preserve portable archives when an opened project is edited and autosaved.
        public bool UseRelativePaths;
        /// <summary>
        /// Version of the colour-rendering semantics, independent of the project-file schema.
        /// New projects use DiV3; <see cref="Load"/> assigns legacy v1 when the
        /// top-level key is absent so merely opening and autosaving an old roll cannot change it.
        /// </summary>
        public ColorPipelineVersion ColorPipelineVersion = CurrentColorPipelineVersion;

        public RollMeta Meta = new();
        public List<Frame> Frames = new();

        /// <summary>
        /// 这一卷存的是旧标定模型（没有 d_min_per_channel），载入后画面与保存时不同。
        /// 界面据此提示用户重跑标定；见 <see cref="NeedsRecalibration"/> 说明为何不静默折算。
        /// </summary>
        public bool NeedsRecalibration;
    }

    // ── Save ────────────────────────────────────────────────────────────────────
    public static void Save(string path, Data d) => ProjectStore.SaveCore(path, d, null, false);

    /// <summary>Save only if the file still has the revision read when this editor opened it.
    /// A null revision means a new file that must not already exist.</summary>
    public static string SaveIfUnchanged(string path, Data d, string? expectedRevision)
        => ProjectStore.SaveCore(path, d, expectedRevision, true);

    // ── Load ────────────────────────────────────────────────────────────────────
    public static Data Load(string path) => LoadWithRevision(path).Data;

    public static (Data Data, string Revision) LoadWithRevision(string path)
        => ProjectStore.LoadWithRevision(path);

    internal static Data Snapshot(Data data) => ProjectCodec.Snapshot(data);

    /// <summary>
    /// Explicitly opts a loaded legacy project into the current colour-rendering semantics.
    /// Loading and saving deliberately never call this method: callers must make the migration
    /// decision at an interaction boundary where the possible appearance change can be disclosed.
    /// </summary>
    public static void MigrateColorPipelineToV2(Data data)
        => ProjectMigrations.MigrateColorPipelineToV2(data);

    /// <summary>Explicitly adopt D-038 calibration and rendering for this project.</summary>
    public static void MigrateColorPipelineToV3(Data data)
        => ProjectMigrations.MigrateColorPipelineToV3(data);

    // ── Relink ──────────────────────────────────────────────────────────────────

    /// <summary>Distinct source files this project references that are no longer on disk. Virtual
    /// copies are skipped: they share a real frame's path and would double-count it.</summary>
    public static IReadOnlyList<string> MissingSources(Data data)
        => ProjectResourceResolver.MissingSources(data);

    /// <summary>
    /// Re-point missing frames at same-named files in <paramref name="folder"/>; returns how many
    /// distinct source files were found there.
    ///
    /// Matching is by FILE NAME, which is what survives copying a roll to another disk. The remap
    /// is built per unique path and then applied to every frame, so virtual copies follow their
    /// parent instead of being left behind. Frames still not found keep their stored path: they
    /// simply fail to decode, which is recoverable, whereas dropping them would discard their
    /// adjustments.
    /// </summary>
    public static int Relink(Data data, string folder)
        => ProjectResourceResolver.Relink(data, folder);

    /// <inheritdoc cref="ProjectMigrations.NeedsRecalibration"/>
    public static bool NeedsRecalibration(JsonObject frame)
        => ProjectMigrations.NeedsRecalibration(frame);
}
