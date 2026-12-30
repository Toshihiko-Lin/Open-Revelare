using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenRevelare.Core;

internal static class ProjectCodec
{
    internal static string SerializeJson(Project.Data d, string? projectDirectory)
        => SerializeJson(BuildJson(d), d.UseRelativePaths, projectDirectory);

    internal static JsonObject BuildJson(Project.Data d)
    {
        ArgumentNullException.ThrowIfNull(d);
        ColorPipelineVersion colorPipelineVersion = ProjectMigrations.RequireSupportedColorPipelineVersion(
            d.ColorPipelineVersion);
        int schema = ProjectMigrations.FormatVersionFor(d);
        return new JsonObject
        {
            ["version"] = schema,
            ["color_pipeline_version"] = (int)colorPipelineVersion,
            ["created"] = DateTime.Now.ToString("yyyy-MM-dd"),
            ["roll_meta"] = SerRollMeta(d.Meta, colorPipelineVersion == ColorPipelineVersion.DiV3
                && (d.Frames.Count == 0 || d.Frames.Any(f => !f.Params.IsPositiveFilm))),
            ["frames"] = new JsonArray(d.Frames.Select(f => SerFrame(f, colorPipelineVersion, schema)).ToArray()),
            ["export"] = new JsonObject
            {
                ["format"] = "tiff",
                ["color_space"] = "AdobeRGB",
                ["output_dir"] = "./export",
            },
        };
    }

    internal static string SerializeJson(JsonObject root, bool useRelativePaths, string? projectDirectory)
    {
        if (useRelativePaths) ProjectResourceResolver.MapResourcePaths(root, value =>
            Path.GetRelativePath(projectDirectory!, Path.GetFullPath(value, projectDirectory!)).Replace('\\', '/'));

        // Relaxed escaping matches Python's ensure_ascii=False: roll notes and paths are routinely
        // Chinese, and \uXXXX-escaping them makes the file unreadable and the two builds' output
        // pointlessly different.
        return root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    internal static Project.Data DeserializeJson(byte[] bytes, string projectPath)
    {
        JsonNode root = JsonNode.Parse(Encoding.UTF8.GetString(bytes))
                        ?? throw new InvalidDataException(CoreText.T("空的工程文件"));
        int version = (int?)root["version"] ?? 1;
        ProjectMigrations.RequireSupportedFormatVersion(version);

        var d = new Project.Data
        {
            LoadedFormatVersion = version,
            ColorPipelineVersion = ProjectMigrations.DesColorPipelineVersion(root["color_pipeline_version"]),
            Meta = DesRollMeta(root["roll_meta"]?.AsObject()),
        };
        ProjectResourceResolver.MapResourcePaths(root, value =>
        {
            if (!Path.IsPathRooted(value)) d.UseRelativePaths = true;
            return value;
        });
        if (root["frames"] is JsonArray frames)
            foreach (JsonNode? f in frames)
                if (f is JsonObject fo)
                {
                    d.Frames.Add(DesFrame(fo, d.ColorPipelineVersion, d.Meta, version));
                    // 任何一帧是旧模型就标记整卷：标定是卷级的，逐帧提示没有意义。
                    if (ProjectMigrations.NeedsRecalibration(fo)) d.NeedsRecalibration = true;
                }
        if (d.ColorPipelineVersion == ColorPipelineVersion.DiV3 && d.Meta.RollWorkflow is null
            && d.Frames.Any(f => !f.Params.IsPositiveFilm) && d.Frames.All(f => f.Params.RenderWorkflow == d.Frames[0].Params.RenderWorkflow))
            d.Meta.RollWorkflow = d.Frames[0].Params.RenderWorkflow;
        ProjectResourceResolver.ResolveRelativePaths(d, projectPath);
        return d;
    }

    internal static Project.Data Snapshot(Project.Data data) => new()
    {
        LoadedFormatVersion = data.LoadedFormatVersion,
        UseRelativePaths = data.UseRelativePaths, ColorPipelineVersion = data.ColorPipelineVersion,
        NeedsRecalibration = data.NeedsRecalibration, Meta = DesRollMeta(SerRollMeta(data.Meta)),
        Frames = data.Frames.Select(SnapshotFrame).ToList(),
    };

    private static Project.Frame SnapshotFrame(Project.Frame frame)
    {
        var parameters = frame.Params.Clone();
        if (frame.CalibrationOverride is { } rescue) parameters.CalibrationOverride = rescue.Clone();
        return new Project.Frame
        {
            PhysicalFrameId = frame.PhysicalFrameId, CalibrationOverride = parameters.CalibrationOverride,
            SourcePath = frame.SourcePath, IsVirtual = frame.IsVirtual, LccEnabled = frame.LccEnabled,
            SourceFingerprint = frame.SourceFingerprint, Params = parameters,
            AllowLegacySplitInference = frame.AllowLegacySplitInference,
        };
    }

    // ── roll_meta ─────────────────────────────────────────────────────────────
    private static JsonObject SerRollMeta(Project.RollMeta rm, bool di = true)
    {
        rm.CaptureWorkflow?.Validate();
        rm.FilmSystemProfile?.Validate();
        var d = new JsonObject
        {
            ["input_type"] = rm.InputType,
            ["source_path"] = rm.SourcePath,
            ["tiff_is_linear"] = rm.TiffIsLinear,
        };
        if (di && rm.RollWorkflow is { } workflow)
            d["render_workflow"] = RenderWorkflowModes.ToProjectString(workflow);
        if (di && rm.RollCalibration is { } roll)
        {
            roll.Validate();
            d["roll_calibration"] = JsonSerializer.SerializeToNode(roll, WorkflowJson);
        }
        if (rm.CalSourcePath is not null) d["cal_source_path"] = rm.CalSourcePath;
        if (rm.CalRgbPaths is not null)
        {
            var o = new JsonObject();
            foreach (var (k, v) in rm.CalRgbPaths) o[k] = v;
            d["cal_rgb_paths"] = o;
        }
        if (rm.LccPath is not null) d["lcc_path"] = rm.LccPath;
        if (rm.OpticalCalibrationStale) d["optical_calibration_stale"] = true;
        if (rm.FilmSystemProfile is not null)
            d["film_system_profile"] = JsonSerializer.SerializeToNode(rm.FilmSystemProfile);
        if (rm.CaptureWorkflow is not null)
            d["capture_workflow"] = JsonSerializer.SerializeToNode(rm.CaptureWorkflow);
        if (rm.LccEnabled is { } enabled) d["lcc_enabled"] = enabled;
        if (SerCalibrationDiagnostics(rm) is { } diagnostics)
            d["calibration_diagnostics"] = diagnostics;
        // Only emit non-empty annotation fields (tidy file; absent → "" on load).
        void Add(string k, string v) { if (!string.IsNullOrEmpty(v)) d[k] = v; }
        Add("camera_body", rm.CameraBody); Add("film_stock", rm.FilmStock); Add("film_iso", rm.FilmIso);
        Add("roll_number", rm.RollNumber); Add("dev_lab", rm.DevLab); Add("dev_process", rm.DevProcess);
        Add("dev_date", rm.DevDate); Add("location", rm.Location); Add("roll_note", rm.RollNote);
        Add("format", rm.Format);
        return d;
    }

    private static Project.RollMeta DesRollMeta(JsonObject? d)
    {
        if (d is null) return new Project.RollMeta();
        Dictionary<string, string>? rgb = null;
        if (d["cal_rgb_paths"] is JsonObject o)
        {
            rgb = new Dictionary<string, string>();
            foreach (var (k, v) in o) if (v is not null) rgb[k] = v.GetValue<string>();
        }
        var result = new Project.RollMeta
        {
            RollWorkflow = ReadWorkflow(d),
            RollCalibration = d["roll_calibration"]?.Deserialize<RollCalibration>(WorkflowJson),
            OpticalCalibrationStale = Bool(d, "optical_calibration_stale", false),
            FilmSystemProfile = d["film_system_profile"]?.Deserialize<FilmSystemProfile>(),
            CaptureWorkflow = d["capture_workflow"]?.Deserialize<CaptureWorkflowRun>(),
            InputType = Str(d, "input_type", "raw"),
            SourcePath = Str(d, "source_path", "B"),
            TiffIsLinear = d["tiff_is_linear"]?.GetValue<bool>(),
            CalSourcePath = d["cal_source_path"]?.GetValue<string>(),
            CalRgbPaths = rgb,
            LccPath = d["lcc_path"]?.GetValue<string>(),
            LccEnabled = d["lcc_enabled"]?.GetValue<bool>(),
            CameraBody = Str(d, "camera_body", ""), FilmStock = Str(d, "film_stock", ""),
            FilmIso = Str(d, "film_iso", ""), RollNumber = Str(d, "roll_number", ""),
            DevLab = Str(d, "dev_lab", ""), DevProcess = Str(d, "dev_process", ""),
            DevDate = Str(d, "dev_date", ""), Location = Str(d, "location", ""),
            RollNote = Str(d, "roll_note", ""), Format = Str(d, "format", ""),
        };
        DesCalibrationDiagnostics(d["calibration_diagnostics"] as JsonObject, result);
        result.RollCalibration?.Validate();
        result.CaptureWorkflow?.Validate();
        result.FilmSystemProfile?.Validate();
        return result;
    }

    private static JsonObject? SerCalibrationDiagnostics(Project.RollMeta meta)
    {
        if (meta.BaseCalibration is null && meta.HighlightCalibration is null
            && !meta.UsedFallbackHighlight) return null;

        var root = new JsonObject { ["used_fallback_highlight"] = meta.UsedFallbackHighlight };
        if (meta.BaseCalibration is { } b)
        {
            root["base"] = new JsonObject
            {
                ["t_base"] = Arr(b.TBase),
                ["evidence"] = b.Evidence.ToString(),
                ["confidence"] = b.Confidence,
                ["supporting_frames"] = b.SupportingFrames,
                ["total_frames"] = b.TotalFrames,
                ["log_dispersion"] = FiniteNumber(b.LogDispersion),
                ["quantization_risk"] = b.QuantizationRisk,
            };
        }
        if (meta.HighlightCalibration is { } h)
        {
            root["highlight"] = new JsonObject
            {
                ["density"] = Arr(h.Density),
                ["confidence"] = h.Confidence,
                ["candidate_frames"] = h.CandidateFrames,
                ["total_frames"] = h.TotalFrames,
                ["effective_frames"] = h.EffectiveFrames,
                ["representative_frame"] = h.RepresentativeFrame,
                ["log_chroma_dispersion"] = FiniteNumber(h.LogChromaDispersion),
                ["headroom_percentile"] = h.HeadroomPercentile,
                ["clipping_risk"] = h.ClippingRisk,
                ["quantization_risk"] = h.QuantizationRisk,
            };
        }
        return root;
    }

    private static JsonNode? FiniteNumber(double value) =>
        double.IsFinite(value) ? JsonValue.Create(value) : null;

    private static void DesCalibrationDiagnostics(JsonObject? root, Project.RollMeta meta)
    {
        if (root is null) return;
        meta.UsedFallbackHighlight = Bool(root, "used_fallback_highlight", false);
        if (root["base"] is JsonObject b
            && Enum.TryParse(Str(b, "evidence", ""), ignoreCase: true,
                             out FilmBaseEvidence evidence))
        {
            meta.BaseCalibration = new FilmBaseEstimate(
                Vec3(b, "t_base", 1, 1, 1), evidence,
                Dbl(b, "confidence", 0.0),
                (int)Dbl(b, "supporting_frames", 0.0),
                (int)Dbl(b, "total_frames", 0.0),
                Dbl(b, "log_dispersion", double.NaN),
                Bool(b, "quantization_risk", false));
        }
        if (root["highlight"] is JsonObject h)
        {
            meta.HighlightCalibration = new HighlightEndpointEstimate(
                Vec3(h, "density", 0, 0, 0),
                Dbl(h, "confidence", 0.0),
                (int)Dbl(h, "candidate_frames", 0.0),
                (int)Dbl(h, "total_frames", Dbl(h, "candidate_frames", 0.0)),
                Dbl(h, "effective_frames", Dbl(h, "candidate_frames", 0.0)),
                (int)Dbl(h, "representative_frame", 0.0),
                Dbl(h, "log_chroma_dispersion", double.NaN),
                Dbl(h, "headroom_percentile", 100.0),
                Bool(h, "clipping_risk", false),
                Bool(h, "quantization_risk", false));
        }
    }

    // ── frame ───────────────────────────────────────────────────────────────────
    private static JsonObject SerFrame(Project.Frame e, ColorPipelineVersion version, int schema)
    {
        // An original can be deliberately replaced during editing. A new save describes that
        // current source; retain the previous evidence only while the source is unavailable.
        e.SourceFingerprint = SourceFingerprint.TryCapture(e.SourcePath) ?? e.SourceFingerprint;
        FrameParams p = e.Params;
        bool di = version == ColorPipelineVersion.DiV3 && !p.IsPositiveFilm;
        FinishAdjustments finish = di ? p.ActiveFinish : p.ModernSettings.Finish;
        var o = new JsonObject
        {
            ["filename"] = System.IO.Path.GetFileName(e.SourcePath),
            // FilmBase calibration
            ["t_base"] = Arr(p.TBase),
            // ── 反相的六个自由度，就这两行 ──────────────────────────────────────
            ["d_min_per_channel"] = Arr(p.DMinPerChannel),
            ["d_max_per_channel"] = Arr(p.DMaxPerChannel),
            // ── 以下为兼容键，全部写成中性值 ────────────────────────────────────
            // 旧版本（及 Python 读端）仍会解析它们。写中性值而非真实值，是因为那些版本会把
            // 它们叠加到端点之上——写非中性就等于让旧版把同一个校正应用两遍。
            ["d_max"] = FrameParams.OutputRange,
            ["wb_high"] = new JsonArray(1.0, 1.0, 1.0),
            ["wb_offset"] = new JsonArray(0.0, 0.0, 0.0),
            ["chroma_channel_scale"] = Arr(p.ChromaChannelScale),
            ["scan_exposure_ev"] = 0.0,
            // Frozen Layer 2 inputs also travel with detached frame and batch snapshots.
            ["system_density_matrix"] = p.SystemDensityMatrix is { } sm ? SerializeDensity(sm) : null,
            ["input_primaries"] = p.InputPrimaries is { } ip
                ? new JsonArray(ip[0, 0], ip[0, 1], ip[1, 0], ip[1, 1], ip[2, 0], ip[2, 1])
                : null,
            ["input_white_point"] = p.InputWhitePoint is { Length: 2 } iw
                ? new JsonArray(iw[0], iw[1])
                : null,
            ["output_intent"] = p.OutputIntent == OutputIntent.Basic ? "basic" : "none",
            // Absent = false: a project written before the Stage-2 rework keeps the old chain.
            ["display_referred_stage2"] = p.DisplayReferredStage2,
            ["output_space"] = p.OutputSpace,
            // Absent = 0 = SDR, so every project written before HDR existed loads as the
            // display-referred rendering it was built against (D-013, D-021).
            ["hdr_peak_nits"] = p.HdrPeakNits,
            ["print_lut"] = p.PrintLut,
            // The roll's LUT output declaration (D-033). Absent = "" = defer to the cube's
            // header, which is what every project written before it existed rendered with.
            ["print_lut_output"] = p.PrintLutOutput,
            ["sprocket_enabled"] = p.SprocketEnabled,
            ["sprocket_threshold"] = p.SprocketThreshold,
            ["dust_enabled"] = p.DustEnabled,
            ["dust_spots"] = DustSpots(p.DustSpots),
            ["automatic_dust_mask"] = p.AutomaticDustMask is { } dust ? new JsonObject
            {
                ["width"] = dust.Width,
                ["height"] = dust.Height,
                ["bounds"] = new JsonArray(dust.Bounds.X, dust.Bounds.Y, dust.Bounds.W, dust.Bounds.H),
                ["runs"] = dust.Encode(),
            } : null,
            ["lensfun_override"] = null, // reserved for legacy Python project compatibility
            ["embedded_lens"] = p.EmbeddedLens is null ? null : JsonSerializer.SerializeToNode(p.EmbeddedLens),
            ["lensfun_calibration"] = p.Lensfun is null ? null : JsonSerializer.SerializeToNode(p.Lensfun),
            ["lensfun_enabled"] = p.LensfunEnabled,
            ["lens_correction_diagnostic"] = p.LensCorrectionDiagnostic,
            ["lens_correction_origin"] = p.LensCorrectionOrigin,
            ["lens_correction_has_vignette"] = p.LensCorrectionHasVignette,
            ["vignette_amount"] = p.VignetteAmount,
            ["vignette_falloff"] = p.VignetteFalloff,
            ["distortion_k1"] = p.DistortionK1,
            ["lcc_enabled"] = e.LccEnabled ?? p.LccFlatField != null,
            ["monochrome"] = p.Monochrome,
            ["is_positive_film"] = p.IsPositiveFilm,
            ["positive_calibrated"] = p.PositiveCalibrated,
            ["positive_white_reference"] = p.PositiveWhiteReferenceSet,
            ["positive_black_reference"] = p.PositiveBlackReferenceSet,
            // SceneBase adjustments
            ["wb_gains"] = Arr(p.WbGains),
            ["exposure_ev"] = p.ExposureEv,
            ["black_point"] = finish.BlackPoint,
            ["white_point"] = finish.WhitePoint,
            ["contrast"] = p.Contrast,
            ["highlights"] = finish.Highlights,
            ["shadows"] = finish.Shadows,
            ["saturation"] = finish.Saturation,
            ["curve_points_m"] = Pts(finish.CurvePointsM),
            ["curve_points_r"] = Pts(finish.CurvePointsR),
            ["curve_points_g"] = Pts(finish.CurvePointsG),
            ["curve_points_b"] = Pts(finish.CurvePointsB),
            ["curve_preserve_hue"] = finish.CurvePreserveHue,
            ["curve_has_endpoints"] = finish.CurveHasEndpoints,
            // Geometry
            ["auto_crop_review"] = p.AutoCropReviewReason,
            ["auto_crop_recovery"] = p.AutoCropRecovery is null ? null : JsonSerializer.SerializeToNode(p.AutoCropRecovery),
            ["crop_rect"] = p.CropRect is { } c ? new JsonArray(c.X, c.Y, c.W, c.H) : null,
            // The frame's cell of a split strip, which its crop overwrites and so cannot imply.
            // Reopening a roll has to restore it or a broadcast crop would collapse the copies.
            ["split_cell"] = p.SplitCell is { } sc ? new JsonArray(sc.X, sc.Y, sc.W, sc.H) : null,
            ["is_split_frame"] = p.IsSplitFrame,
            ["split_rects"] = null,                          // legacy Python key; unused here
            ["rotation"] = p.Rotation,
            ["quarter_turns"] = p.QuarterTurns,
            ["flip_h"] = p.FlipH,
            ["flip_v"] = p.FlipV,
            // Frame-level annotation (metadata only; not modelled in the C# UI)
            ["shot_date"] = "", ["shot_place"] = "", ["lens_model"] = "", ["frame_note"] = "",
            // Structure
            ["is_virtual"] = e.IsVirtual,
            ["source_path"] = e.SourcePath,
            ["source_fingerprint"] = e.SourceFingerprint,
        };

        if (version == ColorPipelineVersion.DiV3)
            o["render_workflow"] = p.IsPositiveFilm && p.RenderWorkflow == RenderWorkflowMode.Modern
                ? "native" : RenderWorkflowModes.ToProjectString(p.RenderWorkflow);
        if (di)
        {
            if (!string.IsNullOrEmpty(e.PhysicalFrameId)) o["physical_frame_id"] = e.PhysicalFrameId;
            if ((e.CalibrationOverride ?? p.CalibrationOverride) is { } rescue)
            {
                rescue.Validate();
                o["calibration_override"] = JsonSerializer.SerializeToNode(rescue, WorkflowJson);
            }
            p.ModernSettings.Validate();
            p.CinemaDiSettings.Validate();
            p.DarkroomSettings.Validate();
            var modern = JsonSerializer.SerializeToNode(p.ModernSettings, WorkflowJson)!.AsObject();
            if (!ModernModeSettings.HasShift(p.ColorBalanceShadows)) modern.Remove("color_balance_shadows");
            if (!ModernModeSettings.HasShift(p.ColorBalanceMidtones)) modern.Remove("color_balance_midtones");
            if (!ModernModeSettings.HasShift(p.ColorBalanceHighlights)) modern.Remove("color_balance_highlights");
            OmitNeutralFinishBalance(modern["finish"], p.ModernSettings.Finish);
            o["modern"] = modern;
            var cinema = p.CinemaDiSettings;
            var paper = p.DarkroomSettings;
            if (schema < 7)
            {
                // Explicit allowlist keeps the old nested wire format frozen.
                o["cinema_di"] = JsonSerializer.SerializeToNode(new
                {
                    cinema.PrintExposureEv, cinema.PrinterLights, cinema.PrintContrast, cinema.PrintLut,
                    cinema.PrintLutOutput, Finish = cinema.ActiveFinish,
                }, WorkflowJson);
                o["darkroom"] = JsonSerializer.SerializeToNode(new
                {
                    paper.PaperStock, paper.PaperBorderPercent, paper.PaperSurfaceMatte, paper.PaperGrade,
                    paper.PaperPreflash, paper.EnlargerLogExposure, paper.BwToning, paper.Finish,
                }, WorkflowJson);
                if (p.PrintContrast != 0) o["print_contrast"] = p.PrintContrast;
            }
            else
            {
                o.Remove("print_lut");
                o.Remove("print_lut_output");
                var nested = JsonSerializer.SerializeToNode(cinema, WorkflowJson)!.AsObject();
                nested.Remove("print_lut");
                nested.Remove("print_lut_output");
                nested.Remove("external_contract");
                if (cinema.DigitalCreativeLut.Length == 0)
                {
                    nested.Remove("digital_creative_lut");
                    nested.Remove("digital_creative_contract");
                }
                if (cinema.DigitalCreativeLutStrength == 1) nested.Remove("digital_creative_lut_strength");
                nested["film_print"] = new JsonObject
                {
                    ["source"] = PrintStockCatalog.Find(cinema.PrintLut) != null ? "pack" : cinema.ExternalContract is null ? "legacy" : "external",
                    ["path"] = cinema.PrintLut,
                    ["output"] = cinema.PrintLutOutput,
                    ["contract"] = JsonSerializer.SerializeToNode(cinema.ExternalContract, WorkflowJson),
                };
                if (PrintStockCatalog.Find(cinema.PrintLut) is { } pack)
                {
                    var print = nested["film_print"]!;
                    print["revision"] = PrintStockCatalog.Revision;
                    print["sdr_sha256"] = pack.Sdr.Sha256;
                    print["hdr_sha256"] = pack.Hdr.Sha256;
                }
                o["cinema_di"] = nested;
                o["darkroom"] = JsonSerializer.SerializeToNode(paper, WorkflowJson);
            }
            OmitNeutralFinishBalance(o["cinema_di"]?["finish"], schema < 7 ? cinema.ActiveFinish : cinema.Finish);
            if (schema >= 7 && cinema.PrintFinish is { } printFinish)
                OmitNeutralFinishBalance(o["cinema_di"]?["print_finish"], printFinish);
            OmitNeutralFinishBalance(o["darkroom"]?["finish"], paper.Finish);
            if (p.Vibrance != 0) o["vibrance"] = p.Vibrance;
        }
        else
        {
            // Slides and older pipelines have no nested workflow settings.
            p.ModernSettings.ValidateColorBalance();
            if (p.HasColorBalance) o["color_balance"] = new JsonArray(
                new JsonArray(p.ColorBalanceShadows[0], p.ColorBalanceShadows[1]),
                new JsonArray(p.ColorBalanceMidtones[0], p.ColorBalanceMidtones[1]),
                new JsonArray(p.ColorBalanceHighlights[0], p.ColorBalanceHighlights[1]));
        }
        if ((!di || schema < 7) && (p.PrintExposureEv != 0 || p.PrinterLights.Any(point => point != 0)))
        {
            o["print_exposure_ev"] = p.PrintExposureEv;
            o["printer_lights"] = Arr(p.PrinterLights);
        }

        // Library metadata edits can round-trip an old project before the editor has
        // inferred its split cells. Preserve the absent keys until the roll is opened.
        if (e.AllowLegacySplitInference && !p.IsSplitFrame && p.SplitCell is null)
        {
            o.Remove("is_split_frame");
            o.Remove("split_cell");
        }
        return o;
    }

    private static void OmitNeutralFinishBalance(JsonNode? node, FinishAdjustments finish)
    {
        if (node is not JsonObject json) return;
        if (!ModernModeSettings.HasShift(finish.ColorBalanceShadows)) json.Remove("color_balance_shadows");
        if (!ModernModeSettings.HasShift(finish.ColorBalanceMidtones)) json.Remove("color_balance_midtones");
        if (!ModernModeSettings.HasShift(finish.ColorBalanceHighlights)) json.Remove("color_balance_highlights");
    }

    private static readonly JsonSerializerOptions WorkflowJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters =
        {
            new CurvePointConverter(),
            new TokenConverter<CinemaDiRenderBranch>("digital_cinema", "film_print"),
            new TokenConverter<Aces2ReferenceMode>("modern_display", "cinema_reference"),
            new TokenConverter<DigitalCinemaDrt>("classic_v1", "aces2_v1"),
            new TokenConverter<DarkroomBlackPointMode>("paper_proof", "display_balanced"),
        },
    };

    private sealed class TokenConverter<T>(params string[] tokens) : System.Text.Json.Serialization.JsonConverter<T>
        where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            int index = reader.TokenType == JsonTokenType.String ? Array.IndexOf(tokens, reader.GetString()) : -1;
            if (index < 0) throw new JsonException($"Invalid {typeof(T).Name} token.");
            return (T)Enum.ToObject(typeof(T), index);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(tokens[Convert.ToInt32(value)]);
    }

    private sealed class CurvePointConverter : System.Text.Json.Serialization.JsonConverter<(double X, double Y)>
    {
        public override (double X, double Y) Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray || !reader.Read()) throw new JsonException();
            double x = reader.GetDouble();
            if (!reader.Read()) throw new JsonException();
            double y = reader.GetDouble();
            if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray) throw new JsonException();
            return (x, y);
        }

        public override void Write(Utf8JsonWriter writer, (double X, double Y) value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(value.X);
            writer.WriteNumberValue(value.Y);
            writer.WriteEndArray();
        }
    }

    private static RenderWorkflowMode? ReadWorkflow(JsonObject d)
    {
        if (!d.TryGetPropertyValue("render_workflow", out var workflow)) return null;
        if (workflow is JsonValue value && value.TryGetValue<string>(out var name)
            && RenderWorkflowModes.TryParseProject(name, out var mode)) return mode;
        throw new InvalidDataException("Invalid render_workflow.");
    }

    private static Project.Frame DesFrame(JsonObject d, ColorPipelineVersion version, Project.RollMeta meta, int schema)
    {
        bool di = version == ColorPipelineVersion.DiV3 && !Bool(d, "is_positive_film", false);
        bool v7 = di && schema >= 7;
        var explicitMode = ReadWorkflow(d);
        var workflow = di ? meta.RollWorkflow ?? explicitMode : explicitMode;
        var p = new FrameParams
        {
            RenderWorkflow = di ? workflow ?? RenderWorkflowMode.Modern : RenderWorkflowMode.Modern,
            PrintContrast = di && !v7 ? Dbl(d, "print_contrast", 0) : 0,
            Vibrance = di ? Dbl(d, "vibrance", 0) : 0,
            // TBase 恒为中性：片基改由黑端以绝对密度承载。旧工程存在 t_base 里的片基由
            // RebaseToNeutral 折进两端——把片基从除数移到减数是同一个仿射变换，所以这一步
            // 渲染逐位不变（与 NeedsRecalibration 提示的那种真正会变的迁移不同）。
            TBase = new[] { 1.0, 1.0, 1.0 },
            // 两端，按文件写入时的 schema 迁移——见 MigrateHighlightEndpoint / MigrateShadowEndpoint。
            DMaxPerChannel = ProjectMigrations.MigrateHighlightEndpoint(d),
            DMinPerChannel = ProjectMigrations.MigrateShadowEndpoint(d),
            ChromaChannelScale = Vec3(d, "chroma_channel_scale", 1, 1, 1),
            // Deliberately not read back. A stored 3.05 described a chroma boost compensating for
            // a colour-space conversion the pipeline was missing; that conversion now exists
            // (InputTransform / OutputRender), so honouring the old number would double up.
            SystemDensityMatrix = DeserializeDensity(d["system_density_matrix"]),
            InputPrimaries = Xy3(d, "input_primaries"),
            InputWhitePoint = d["input_white_point"] is JsonArray wa && wa.Count == 2
                ? new[] { wa[0]!.GetValue<double>(), wa[1]!.GetValue<double>() }
                : null,
            OutputIntent = Str(d, "output_intent", "basic") == "none" ? OutputIntent.None : OutputIntent.Basic,
            DisplayReferredStage2 = Bool(d, "display_referred_stage2", false),
            // Projects saved before the colour-managed rework carry no output space. They were
            // rendered in sRGB throughout, so sRGB is the name that describes their stored
            // adjustment values — but they are MIGRATED to the new pipeline rather than pinned to
            // the old one, which means the working space is now ACEScg for them too and step 4 is
            // a real conversion. Their pixels will differ from what the old build produced.
            OutputSpace = Str(d, "output_space", "sRGB"),
            // Absent means SDR, and an unreachable stored peak degrades to SDR in
            // ResolvedOutputTarget rather than refusing to open the roll.
            HdrPeakNits = Dbl(d, "hdr_peak_nits", 0.0),
            // Absent in every project written before print-film emulation existed, and empty
            // means pass-through — so those rolls render bit-identically to before.
            PrintLut = v7 ? "" : Str(d, "print_lut", ""),
            PrintLutOutput = v7 ? "" : Str(d, "print_lut_output", ""),
            SprocketEnabled = Bool(d, "sprocket_enabled", false),
            Monochrome = Bool(d, "monochrome", false),
            IsPositiveFilm = Bool(d, "is_positive_film", false),
            PositiveWhiteReferenceSet = Bool(d, "positive_white_reference",
                Bool(d, "positive_calibrated", false) || (Bool(d, "is_positive_film", false) && ProjectMigrations.MigrateShadowEndpoint(d).Any(v => v != 0))),
            PositiveBlackReferenceSet = Bool(d, "positive_black_reference",
                Bool(d, "is_positive_film", false) && d["d_max_per_channel"] is JsonArray oldBlack
                    && oldBlack.Any(v => v is not null && v.GetValue<double>() != 2.0)),
            PositiveCalibrated = Bool(d, "positive_calibrated", false)
                || (Bool(d, "is_positive_film", false) && ProjectMigrations.MigrateShadowEndpoint(d).Any(v => v != 0)),
            SprocketThreshold = d["sprocket_threshold"] is { } st ? st.GetValue<double>() : 0.9,
            DustEnabled = Bool(d, "dust_enabled", false),
            DustSpots = DesDustSpots(d["dust_spots"]),
            AutomaticDustMask = ReadAutomaticDustMask(d["automatic_dust_mask"]),
            VignetteAmount = Dbl(d, "vignette_amount", 0.0),
            VignetteFalloff = Dbl(d, "vignette_falloff", 2.5),
            DistortionK1 = Dbl(d, "distortion_k1", 0.0),
            EmbeddedLens = d["embedded_lens"]?.Deserialize<EmbeddedLensCalibration>() is { IsUsable: true } embedded ? embedded : null,
            Lensfun = d["lensfun_calibration"]?.Deserialize<LensfunCalibration>(),
            LensfunEnabled = Bool(d, "lensfun_enabled", false),
            LensCorrectionDiagnostic = Str(d, "lens_correction_diagnostic", ""),
            LensCorrectionOrigin = Str(d, "lens_correction_origin", ""),
            LensCorrectionHasVignette = Bool(d, "lens_correction_has_vignette", false),
            WbGains = Vec3(d, "wb_gains", 1, 1, 1),
            PrintExposureEv = v7 ? 0 : Dbl(d, "print_exposure_ev", 0.0),
            PrinterLights = v7 ? [0, 0, 0] : Vec3(d, "printer_lights", 0, 0, 0),
            ExposureEv = Dbl(d, "exposure_ev", 0.0),
            BlackPoint = Dbl(d, "black_point", 0.0),
            WhitePoint = Dbl(d, "white_point", 1.0),
            Contrast = Dbl(d, "contrast", 0.0),
            Highlights = Dbl(d, "highlights", 0.0),
            Shadows = Dbl(d, "shadows", 0.0),
            Saturation = Dbl(d, "saturation", 0.0),
            CurvePointsM = DesPts(d["curve_points_m"]),
            CurvePointsR = DesPts(d["curve_points_r"]),
            CurvePointsG = DesPts(d["curve_points_g"]),
            CurvePointsB = DesPts(d["curve_points_b"]),
            CurvePreserveHue = Bool(d, "curve_preserve_hue", true),
            // Absent in projects written before endpoints were draggable: those curves have
            // interior points only and must keep ramping into the corners.
            CurveHasEndpoints = Bool(d, "curve_has_endpoints", false),
            AutoCropReviewReason = Str(d,"auto_crop_review",""),
            AutoCropRecovery = d["auto_crop_recovery"]?.Deserialize<AutoCropRecovery>(),
            CropRect = DesRect(d["crop_rect"]),
            SplitCell = DesRect(d["split_cell"]),
            Rotation = Dbl(d, "rotation", 0.0),
            QuarterTurns = (int)Dbl(d, "quarter_turns", 0),
            FlipH = Bool(d, "flip_h", false),
            FlipV = Bool(d, "flip_v", false),
        };
        if (workflow is null && ProjectMigrations.HasDiSettings(p))
        {
            workflow = RenderWorkflowMode.CinemaDi;
            if (di)
            {
                p.CinemaDiSettings.Finish = p.ModernSettings.Finish;
                p.ModernSettings.Finish = new();
            }
        }
        p.RenderWorkflow = workflow ?? RenderWorkflowMode.Modern;
        if (di)
        {
            p.ModernSettings = d["modern"]?.Deserialize<ModernModeSettings>(WorkflowJson) ?? p.ModernSettings;
            string flatLut = p.PrintLut;
            p.CinemaDiSettings = d["cinema_di"]?.Deserialize<CinemaDiModeSettings>(WorkflowJson) ?? p.CinemaDiSettings;
            if (d["cinema_di"] is JsonObject settings && !settings.ContainsKey("aces2_reference") &&
                settings["hdr_white_mode"]?.GetValue<string>() == "absolute_cinema")
                p.CinemaDiSettings.Aces2Reference = Aces2ReferenceMode.CinemaReference;
            p.DarkroomSettings = d["darkroom"]?.Deserialize<DarkroomModeSettings>(WorkflowJson) ?? p.DarkroomSettings;
            var cinema = p.CinemaDiSettings;
            if (v7)
            {
                if (d["cinema_di"]?["render_branch"] is null || d["cinema_di"]?["digital_drt"] is null
                    || d["darkroom"]?["black_point_mode"] is null)
                    throw new InvalidDataException("Missing v7 render settings.");
                if (d["cinema_di"]?["scene_adapter"] is { } adapter &&
                    !NegativeSceneAdapter.IsSupportedId(adapter.GetValue<string>()))
                    throw new InvalidDataException("Unsupported Cinema DI scene adapter.");
                var stock = d["cinema_di"]?["film_print"];
                cinema.PrintLut = stock?["path"]?.GetValue<string>() ?? "";
                cinema.PrintLutOutput = stock?["output"]?.GetValue<string>() ?? "";
                cinema.ExternalContract = stock?["contract"]?.Deserialize<ExternalPrintContract>(WorkflowJson);
                if (stock != null && stock["source"]?.GetValue<string>() != (PrintStockCatalog.Find(cinema.PrintLut) != null ? "pack" : cinema.ExternalContract == null ? "legacy" : "external"))
                    throw new InvalidDataException("Inconsistent film_print source.");
                if (PrintStockCatalog.Find(cinema.PrintLut) != null)
                {
                    int? revision = stock?["revision"]?.GetValue<int>();
                    string? sdrSha = stock?["sdr_sha256"]?.GetValue<string>();
                    string? hdrSha = stock?["hdr_sha256"]?.GetValue<string>();
                    if (cinema.ExternalContract != null || revision is null or < 1 or > PrintStockCatalog.Revision ||
                        string.IsNullOrWhiteSpace(sdrSha) || string.IsNullOrWhiteSpace(hdrSha))
                        throw new InvalidDataException("Invalid print stock pack metadata.");
                }
                if (cinema.RenderBranch == CinemaDiRenderBranch.FilmPrint)
                    cinema.PrintFinish ??= cinema.Finish.Clone();
            }
            else
            {
                // Earlier relink tools could update only the flat path.
                if (string.IsNullOrEmpty(p.PrintLut)) cinema.PrintLut = flatLut;
                cinema.MigrateLegacy(preserveLegacyDigital: p.RenderWorkflow == RenderWorkflowMode.CinemaDi);
                p.DarkroomSettings.BlackPointMode = DarkroomBlackPointMode.PaperProof;
                p.DarkroomSettings.PrePaperContrast = 1;
            }
            p.CalibrationOverride = d["calibration_override"]?.Deserialize<FrameCalibrationOverride>(WorkflowJson);
            p.ModernSettings.Validate();
            p.CinemaDiSettings.Validate();
            p.DarkroomSettings.Validate();
            p.CalibrationOverride?.Validate();
        }
        else if (d["color_balance"] is { } balance)
        {
            if (balance.Deserialize<double[][]>() is not [var shadows, var midtones, var highlights])
                throw new JsonException("Expected three color balance zones.");
            (p.ColorBalanceShadows, p.ColorBalanceMidtones, p.ColorBalanceHighlights) = (shadows, midtones, highlights);
            p.ModernSettings.ValidateColorBalance();
        }
        if (d.ContainsKey("is_split_frame"))
            p.IsSplitFrame = Bool(d, "is_split_frame", false);
        ProjectMigrations.RebaseToNeutral(d, p);
        // lcc_enabled is stored, but the flat-field object is roll-level and re-baked by the loader.
        if (di) meta.RollCalibration?.Baseline.ApplyTo(p);
        string src = d["source_path"]?.GetValue<string>() ?? Str(d, "filename", "");
        return new Project.Frame
        {
            PhysicalFrameId = di ? d["physical_frame_id"]?.GetValue<string>() : null,
            CalibrationOverride = p.CalibrationOverride,
            SourcePath = src, IsVirtual = Bool(d, "is_virtual", false), Params = p,
            AllowLegacySplitInference = !d.ContainsKey("is_split_frame") && !d.ContainsKey("split_cell"),
            LccEnabled = d["lcc_enabled"]?.GetValue<bool>(),
            SourceFingerprint = d["source_fingerprint"]?.GetValue<string>(),
        };
    }

    // ── JSON helpers ──────────────────────────────────────────────────────────
    private static JsonArray SerializeDensity(double[,] matrix)
    {
        FilmSystemProfile.ValidateDensity(matrix);
        var rows = new JsonArray();
        for (int i = 0; i < 3; i++) rows.Add(new JsonArray(matrix[i, 0], matrix[i, 1], matrix[i, 2]));
        return rows;
    }

    private static double[,]? DeserializeDensity(JsonNode? node)
    {
        if (node is null) return null;
        var rows = node.Deserialize<double[][]>();
        if (rows is not { Length: 3 } || rows.Any(row => row is not { Length: 3 }))
            throw new InvalidDataException("Invalid system density matrix.");
        var matrix = new double[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++) matrix[i, j] = rows[i][j];
        FilmSystemProfile.ValidateDensity(matrix);
        return matrix;
    }

    private static JsonArray Arr(double[] v) => new(v[0], v[1], v[2]);
    private static JsonArray Pts(List<(double X, double Y)> pts)
        => new(pts.Select(p => (JsonNode)new JsonArray(p.X, p.Y)).ToArray());

    private static JsonArray DustSpots(List<DustSpot> spots) => new(spots.Select(s =>
    {
        var row = new JsonArray(s.X, s.Y, s.Radius, s.Automatic, s.Confidence);
        var options = new JsonObject();
        if (s.Mode == DustSpotMode.Clone) options["mode"] = "clone";
        if (s.SourceX is double x && s.SourceY is double y)
        {
            options["sx"] = x;
            options["sy"] = y;
        }
        if (Math.Abs(s.Feather - .22) >= 1e-6) options["feather"] = s.Feather;
        if (Math.Abs(s.Opacity - 1) >= 1e-6) options["opacity"] = s.Opacity;
        if (s.Path is { Count: >= 2 } path) options["path"] = Pts(path.ToList());
        if (options.Count > 0) row.Add(options);
        return (JsonNode)row;
    }).ToArray());

    private static DustSpot ReadDustOptions(DustSpot spot, JsonObject options)
    {
        static double? Number(JsonNode? node) => node is JsonValue value &&
            value.TryGetValue<double>(out double n) && double.IsFinite(n) ? n : null;

        if (options["mode"] is JsonValue mode && mode.TryGetValue<string>(out var name) && name == "clone")
            spot = spot with { Mode = DustSpotMode.Clone };
        if (Number(options["sx"]) is double sx && Number(options["sy"]) is double sy)
            spot = spot with { SourceX = sx, SourceY = sy };
        List<(double, double)>? path = null;
        if (options["path"] is JsonArray points)
        {
            path = [];
            foreach (var node in points)
                if (node is JsonArray { Count: 2 } pair && Number(pair[0]) is double x && Number(pair[1]) is double y)
                    path.Add((x, y));
        }
        return spot with { Feather = Number(options["feather"]) ?? .22,
            Opacity = Number(options["opacity"]) ?? 1, Path = path };
    }

    private static DustMask? ReadAutomaticDustMask(JsonNode? node)
    {
        if (node is null) return null;
        if (node is not JsonObject mask || mask["bounds"] is not JsonArray { Count: 4 } b)
            throw new FormatException("Invalid automatic dust mask in project.");
        return DustMask.Decode(mask["width"]!.GetValue<int>(), mask["height"]!.GetValue<int>(),
            (b[0]!.GetValue<double>(), b[1]!.GetValue<double>(), b[2]!.GetValue<double>(), b[3]!.GetValue<double>()),
            mask["runs"]!.GetValue<string>());
    }

    private static List<DustSpot> DesDustSpots(JsonNode? node)
    {
        var result = new List<DustSpot>();
        if (node is not JsonArray array) return result;
        foreach (JsonNode? item in array)
        {
            if (item is not JsonArray a || a.Count < 3) continue;
            try
            {
                var spot = new DustSpot(
                    a[0]!.GetValue<double>(),
                    a[1]!.GetValue<double>(),
                    a[2]!.GetValue<double>(),
                    a.Count > 3 && a[3]!.GetValue<bool>(),
                    a.Count > 4 ? a[4]!.GetValue<double>() : 1.0);
                if (a.Count > 5 && a[5] is JsonObject options) spot = ReadDustOptions(spot, options);
                result.Add(spot.Clamped());
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                // One malformed candidate must not make the rest of a roll unrecoverable.
            }
        }
        return result;
    }

    private static List<(double X, double Y)> DesPts(JsonNode? n)
    {
        var list = new List<(double, double)>();
        if (n is JsonArray a)
            foreach (JsonNode? pt in a)
                if (pt is JsonArray xy && xy.Count >= 2)
                    list.Add((xy[0]!.GetValue<double>(), xy[1]!.GetValue<double>()));
        return list;
    }

    private static (double, double, double, double)? DesRect(JsonNode? n)
    {
        if (n is not JsonArray { Count: >= 4 } a) return null;
        static double Number(JsonNode? node) =>
            node is JsonValue v && v.TryGetValue<double>(out double d) ? d : double.NaN;
        var rect = (Number(a[0]), Number(a[1]), Number(a[2]), Number(a[3]));
        return CropRebase.TryNormalizeUnit(rect, out var clean) ? clean : null;
    }

    /// <summary>Six flat numbers → the 3×2 CIE xy primaries array; null when absent or malformed.</summary>
    private static double[,]? Xy3(JsonObject d, string key)
    {
        if (d[key] is not JsonArray a || a.Count != 6) return null;
        var m = new double[3, 2];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 2; j++)
                m[i, j] = a[i * 2 + j]!.GetValue<double>();
        return m;
    }

    /// <summary>A scalar as a neutral three-channel endpoint set.</summary>
    internal static double[] Repeat3(double v) => new[] { v, v, v };

    internal static double[] Vec3(JsonObject d, string key, double a, double b, double c)
        => d[key] is JsonArray arr && arr.Count >= 3
            ? new[] { arr[0]!.GetValue<double>(), arr[1]!.GetValue<double>(), arr[2]!.GetValue<double>() }
            : new[] { a, b, c };

    internal static double Dbl(JsonObject d, string key, double def)
        => d[key] is { } n ? n.GetValue<double>() : def;
    private static bool Bool(JsonObject d, string key, bool def)
        => d[key] is { } n ? n.GetValue<bool>() : def;
    private static string Str(JsonObject d, string key, string def)
        => d[key]?.GetValue<string>() ?? def;
}
