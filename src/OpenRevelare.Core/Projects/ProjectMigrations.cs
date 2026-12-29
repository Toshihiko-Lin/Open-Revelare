using System.Text.Json.Nodes;

namespace OpenRevelare.Core;

internal static class ProjectMigrations
{
    // Bumped to 3 by the managed colour pipeline and to 4 when a project first stores dust
    // repairs. A ManagedV2 project without dust remains v3 so older builds can still open it.
    // The v3 schema itself gained only one key, so
    // this is not about parsing: a build that predates `color_pipeline_version` reads a v2 file's
    // absent key as "legacy", which is right, but would read a NEW file's key as absent too and
    // render it through the v1 pipeline without a word. Refusing to open is the only honest
    // answer an old build can give, and it can only give it if the version says so.
    internal const int FormatVersion = 7;

    /// <summary>Oldest schema this build still reads. v2 files have no colour-pipeline key.</summary>
    internal const int MinimumSupportedFormatVersion = 2;

    internal const ColorPipelineVersion CurrentColorPipelineVersion = ColorPipelineVersion.DiV3;

    /// <summary>
    /// Only a managed-pipeline project needs the newer floor. A legacy-pipeline project is still
    /// rendered correctly by a pre-v3 build — that build ignores the colour key and falls back to
    /// v1, which is exactly what the file asks for — so locking it out would cost compatibility
    /// and buy nothing.
    /// </summary>
    internal static int FormatVersionFor(Project.Data data)
    {
        if (data.LoadedFormatVersion >= 7) return FormatVersion;
        if (data.ColorPipelineVersion == ColorPipelineVersion.DiV3)
            return data.Frames.Any(f => !f.Params.IsPositiveFilm &&
                RequiresV7(f.Params, data.Meta.RollWorkflow ?? f.Params.RenderWorkflow)) ? 7 : 6;
        if (data.Frames.Any(f => f.Params.AutomaticDustMask is not null)) return 5;
        if (data.Frames.Any(f => f.Params.DustEnabled || f.Params.DustSpots.Count > 0)) return 4;
        return data.ColorPipelineVersion == ColorPipelineVersion.ManagedV2 ? 3 : MinimumSupportedFormatVersion;
    }

    private static bool RequiresV7(FrameParams p, RenderWorkflowMode workflow)
    {
        var di = p.CinemaDiSettings;
        var inferredBranch = string.IsNullOrWhiteSpace(di.PrintLut)
            ? CinemaDiRenderBranch.DigitalCinema : CinemaDiRenderBranch.FilmPrint;
        // V6 infers Classic only for Cinema DI. A dormant ACES default round-trips in
        // other workflows, but a real legacy DI grade switched away from DI needs its token.
        bool explicitDrt = workflow == RenderWorkflowMode.CinemaDi
            ? di.DigitalDrt != DigitalCinemaDrt.ClassicV1 : di.LegacyDigital;
        return p.DarkroomSettings.BlackPointMode != DarkroomBlackPointMode.PaperProof
            || p.DarkroomSettings.PrePaperContrast != 1 || explicitDrt
            || PrintStockCatalog.Find(di.PrintLut) != null || di.ExternalContract != null || (di.PrintFinish != null && di.DigitalInitialized)
            || di.DigitalCreativeContract != null || di.DigitalCreativeLutStrength != 1 || di.DigitalCreativeLut.Length > 0
            || di.RenderBranch != inferredBranch;
    }

    internal static void RequireSupportedFormatVersion(int version)
    {
        if (version < MinimumSupportedFormatVersion || version > FormatVersion)
        {
            throw new InvalidDataException(CoreText.F(
                $"不支持的 .ncproj 版本 {version}（本版本支持 {MinimumSupportedFormatVersion}–{FormatVersion}）"));
        }
    }

    internal static void MigrateColorPipelineToV2(Project.Data data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _ = RequireSupportedColorPipelineVersion(data.ColorPipelineVersion);
        if (data.ColorPipelineVersion == ColorPipelineVersion.LegacyV1)
            data.ColorPipelineVersion = ColorPipelineVersion.ManagedV2;
    }

    internal static void MigrateColorPipelineToV3(Project.Data data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _ = RequireSupportedColorPipelineVersion(data.ColorPipelineVersion);
        // A v3 roll may deliberately keep a dormant grade while using Native.
        if (data.ColorPipelineVersion == ColorPipelineVersion.DiV3) return;
        var workflow = data.Frames.Any(f => HasDiSettings(f.Params))
            ? RenderWorkflowMode.CinemaDi : RenderWorkflowMode.Native;
        data.Meta.RollWorkflow = workflow;
        foreach (var frame in data.Frames) frame.Params.RenderWorkflow = workflow;
        data.ColorPipelineVersion = ColorPipelineVersion.DiV3;
    }

    internal static bool HasDiSettings(FrameParams p) =>
        !string.IsNullOrWhiteSpace(p.PrintLut) || Math.Abs(p.PrintExposureEv) > 1e-12
        || Math.Abs(p.PrintContrast) > 1e-12 || p.PrinterLights.Any(point => Math.Abs(point) > 1e-12);

    internal static ColorPipelineVersion DesColorPipelineVersion(JsonNode? node)
    {
        // Projects written before this independent version existed are the frozen v1 pipeline.
        if (node is null) return ColorPipelineVersion.LegacyV1;
        if (node is not JsonValue value || !value.TryGetValue(out int raw))
            throw new InvalidDataException(CoreText.T(
                "color_pipeline_version 必须是整数 1（旧版）、2（色彩管理版）或 3（DI 版）"));
        return RequireSupportedColorPipelineVersion((ColorPipelineVersion)raw);
    }

    internal static ColorPipelineVersion RequireSupportedColorPipelineVersion(
        ColorPipelineVersion version) => version switch
        {
            ColorPipelineVersion.LegacyV1 => version,
            ColorPipelineVersion.ManagedV2 => version,
            ColorPipelineVersion.DiV3 => version,
            _ => throw new InvalidDataException(CoreText.F(
                $"不支持的 color_pipeline_version {(int)version}（本版本支持 1、2 和 3）")),
        };

    /// <summary>
    /// 把存在 <c>t_base</c> 里的片基折进两端，使 TBase 归于中性 1,1,1。
    ///
    /// 密度定义是 <c>D = -log10(T / t_base)</c>；把除数换成 1 相当于给每个通道的密度加上
    /// <c>-log10(t_base[c])</c>。两端同时加同一个量，端点之差（即反差与色偏）完全不变，
    /// 渲染逐位相同——这只是同一个仿射变换的另一种写法，不是重新标定。
    ///
    /// 这样做是为了让黑端显示**可验证的绝对密度**（橙色片基必然 R&lt;G&lt;B，典型
    /// 0.09/0.29/0.54），而不是恒为 0,0,0 的哨兵值——后者把真实信息藏在一个界面上看不到的
    /// 字段里，用户无从判断自动标定是否正确。
    /// </summary>
    internal static void RebaseToNeutral(JsonObject d, FrameParams p)
    {
        double[] stored = ProjectCodec.Vec3(d, "t_base", 1, 1, 1);
        for (int c = 0; c < 3; c++)
        {
            double shift = -Math.Log10(Math.Max(stored[c], 1e-10));
            if (Math.Abs(shift) < 1e-12) continue;
            p.DMinPerChannel[c] += shift;
            p.DMaxPerChannel[c] += shift;
        }
    }

    /// <summary>
    /// 这一帧的标定是否来自旧模型、需要重跑。
    ///
    /// 判据是 <c>d_min_per_channel</c> 缺失——那是新模型独有的键。旧工程的 d_max/scan_ev 与
    /// 现在固定的输出范围不是同一个量纲，**渲染结果一定会变**，所以不做静默折算（试过：把
    /// 增益折进端点在薄部偏 -18%、浓部 +53%，比不折算更糟），而是如实告诉用户重跑标定。
    /// </summary>
    internal static bool NeedsRecalibration(JsonObject frame) => frame["d_min_per_channel"] is not JsonArray;

    /// <summary>
    /// 亮端三个密度。<c>d_max_per_channel</c> 在任何写过端点的版本里都存在，直接读取；
    /// 更早的工程只有标量 d_max，复制成三个通道作为一组中性起点。
    ///
    /// 旧版的 <c>wb_high</c> 乘数**不再折算**：它与固定输出范围下的端点不是同一量纲，折算
    /// 反而引入跨色调的大幅偏差。带旧参数的工程由 <see cref="NeedsRecalibration"/> 标记，
    /// 界面提示重跑标定。
    /// </summary>
    internal static double[] MigrateHighlightEndpoint(JsonObject d)
        => d["d_max_per_channel"] is JsonArray dpc && dpc.Count == 3
            ? new[] { dpc[0]!.GetValue<double>(), dpc[1]!.GetValue<double>(), dpc[2]!.GetValue<double>() }
            : ProjectCodec.Repeat3(ProjectCodec.Dbl(d, "d_max", FrameParams.OutputRange));

    /// <summary>
    /// 暗端三个密度。新键 <c>d_min_per_channel</c> 优先；其次是上一版的
    /// <c>wb_offset_density</c>（同为绝对密度，语义一致）；再早的加性 <c>wb_offset</c> 翻号。
    /// </summary>
    internal static double[] MigrateShadowEndpoint(JsonObject d)
    {
        if (d["d_min_per_channel"] is JsonArray n && n.Count >= 3)
            return new[] { n[0]!.GetValue<double>(), n[1]!.GetValue<double>(), n[2]!.GetValue<double>() };
        if (d["wb_offset_density"] is JsonArray a && a.Count >= 3)
            return new[] { a[0]!.GetValue<double>(), a[1]!.GetValue<double>(), a[2]!.GetValue<double>() };

        double[] legacy = ProjectCodec.Vec3(d, "wb_offset", 0, 0, 0);
        return new[] { -legacy[0], -legacy[1], -legacy[2] };
    }
}
