using System.Collections.Concurrent;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public sealed record PrintLutPickerItem(string Label, bool IsAvailable, string DetailReason)
{
    public override string ToString() => Label;
}

internal readonly record struct LutAvailability(bool IsAvailable, bool NeedsConfirmation, string ShortBadge, string DetailReason,
    bool RequiresDerivedSdr = false)
{
    public static LutAvailability Ready => new(true, false, "", "", false);
}

internal static class PrintLutMetadata
{
    private readonly record struct FileStamp(long Length, long ModifiedTicks, long CreatedTicks);
    private static readonly ConcurrentDictionary<string, (FileStamp Stamp, LutProbeResult Probe)> Cache =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static LutProbeResult Read(string path)
    {
        try
        {
            if (PrintLuts.IsBuiltin(path)) return PrintLuts.Inspect(path);
            var info = new FileInfo(path);
            string fullPath = info.FullName;
            if (!info.Exists) { Cache.TryRemove(fullPath, out _); return CubeLut.Inspect(fullPath); }

            var stamp = new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
            if (Cache.TryGetValue(fullPath, out var cached) && cached.Stamp == stamp)
                return cached.Probe;

            var probe = CubeLut.Inspect(fullPath);
            if (probe.Status != LutProbeStatus.ReadError) Cache[fullPath] = (stamp, probe);
            return probe;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return CubeLut.Inspect(path); }
    }

    public static LutAvailability EvaluateLutAvailability(LutProbeResult probe, RenderWorkflowMode workflow,
        CinemaDiRenderBranch branch, bool hdrEnabled)
    {
        bool cinema = workflow == RenderWorkflowMode.CinemaDi;
        bool digital = cinema && branch == CinemaDiRenderBranch.DigitalCinema;
        static LutAvailability Off(string badge, string detail) => new(false, false, badge, detail);
        switch (probe.Status)
        {
            case LutProbeStatus.Missing:
                return Off(Loc.T("文件缺失"), Loc.T("文件缺失") + " · " + probe.Title);
            case LutProbeStatus.Unsupported1D:
                return Off(Loc.T("不支持 1D"), Loc.T("不支持 1D LUT，请使用 3D .cube 文件"));
            case LutProbeStatus.UnsupportedDeclaredInput:
                string supported = digital ? "Rec.709 γ2.4 / sRGB / Rec.2020 PQ" : "Cineon";
                return Off(Loc.F($"不支持 {probe.DeclaredInputText}"),
                    Loc.F($"不支持输入「{probe.DeclaredInputText}」，当前分支支持 {supported}。"));
            case LutProbeStatus.InvalidFormat:
                return Off(Loc.T("格式错误"), probe.ErrorMessage ?? Loc.T("格式错误"));
            case LutProbeStatus.ReadError:
                return Off(Loc.T("无法读取"), probe.ErrorMessage ?? Loc.T("无法读取"));
        }
        bool pqOutput = probe.OutputEncoding == LutOutputEncoding.Rec2020Pq;
        if (digital)
        {
            if (probe.IsBuiltin || probe.IsDeclaredCineon)
                return Off(Loc.T("仅限模拟拷贝片"), Loc.T("Cineon 拷贝片 LUT，请切至「模拟拷贝片」分支使用"));
            if (probe.IsDisplayReferredInput)
            {
                bool pq = probe.InputEncoding == LutInputEncoding.Rec2020Pq;
                if (pq != hdrEnabled)
                    return pq ? Off(Loc.T("仅限 HDR"), Loc.T("Rec.2020 PQ LUT，仅适用于 HDR 输出模式"))
                        : Off(Loc.T("仅限 SDR"), Loc.T("SDR 显示域 LUT，仅适用于 SDR 输出模式"));
                if (probe.OutputEncoding != LutOutputEncoding.Unknown && pq != pqOutput)
                    return Off(Loc.T("编码不匹配"), Loc.T("创意 LUT 的输入与输出必须同为 SDR 或同为 PQ。"));
            }
        }
        else
        {
            if (cinema && probe.IsBuiltin) return LutAvailability.Ready;
            if (probe.IsDisplayReferredInput)
                return Off(Loc.T("仅限数字电影"), Loc.T("显示域创意 LUT，请切至「现代数字电影」分支使用"));
            if (!cinema && pqOutput && !hdrEnabled)
                return Off(Loc.T("仅限 HDR"), Loc.T("Rec.2020 PQ LUT，仅适用于 HDR 输出模式"));
        }
        if (cinema && (!probe.HasDeclaredInput || probe.OutputEncoding == LutOutputEncoding.Unknown))
            return new(true, true, Loc.T("需确认契约"), Loc.T("请确认输入和输出编码，应用前保留当前成像。"),
                !digital && pqOutput && !hdrEnabled);
        if (cinema && !digital && pqOutput && !hdrEnabled)
            return new(true, true, Loc.T("需确认派生 SDR"), Loc.T("需要派生 SDR"), true);
        return LutAvailability.Ready;
    }
}
