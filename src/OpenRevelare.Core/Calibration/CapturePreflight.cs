namespace OpenRevelare.Core;

public enum CapturePreflightSeverity { Info, Warning, Blocker }
public sealed record CapturePreflightIssue(string Code, CapturePreflightSeverity Severity, string Message, string? RecoveryHint = null);
public sealed record CapturePreflightResult(bool CanProceed, CapturePreflightIssue[] Issues, long EstimatedWorkingBytes = 0, CaptureSampleDiagnostics? Sample = null);
public sealed record CaptureSampleDiagnostics(int Width, int Height, long TotalSamples, long UsableSamples, long AboveOpenSamples, long InvalidSamples,
    long RepairedSamples = 0, long UnrepairedSamples = 0);

/// <summary>Checks the declared input contract without creating working files. Only a trial decodes CFA data.</summary>
public static class CapturePreflight
{
    public static CapturePreflightResult CheckSelection(DeviceCalibrationProfile profile, CaptureWorkflowMode mode,
        IReadOnlyList<string> inputPaths, bool isPositiveFilm = false, bool checkReferences = true,
        bool confirmUnconvertedScannerInput = false)
    {
        return CheckSelection(profile, mode, inputPaths.Select(RawDecode.IsRawExtension), inputPaths.Count,
            checkReferences, confirmUnconvertedScannerInput, isPositiveFilm);
    }

    internal static CapturePreflightResult CheckSelection(DeviceCalibrationProfile profile, CaptureWorkflowMode mode,
        IEnumerable<bool> cameraInputs, int count, bool checkReferences, bool confirmUnconvertedScannerInput, bool isPositiveFilm = false)
    {
        try { profile.Validate(); }
        catch (InvalidDataException ex) { return Blocked("InvalidProfile", ex.Message); }
        if (count == 0) return Blocked("NoInputs", CoreText.T("请选择要导入的文件。"));
        bool camera = profile.Kind == CalibrationDeviceKind.CameraCopy;
        if (cameraInputs.Any(raw => raw != camera))
            return Blocked("DeviceMismatch", camera ? CoreText.T("相机配置仅适用于相机 RAW 文件。")
                : CoreText.T("扫描仪配置仅适用于扫描件，请移除相机 RAW 文件。"));

        int Count(CalibrationReferenceRole role) => profile.References.Count(r => r.Role == role);
        var issues = new List<CapturePreflightIssue>();
        switch (mode)
        {
            case CaptureWorkflowMode.RecordUpstream:
                break;
            case CaptureWorkflowMode.CameraTransmission:
                if (!camera || profile.InputState != CaptureSignalState.RawSensorSamples
                    || profile.MeasurementTarget != CaptureMeasurementTarget.DeviceRelativeTransmission)
                    return Blocked("CameraState", CoreText.T("请在相机配置中选择传感器原始采样和设备通道相对透射率。"));
                int dark = Count(CalibrationReferenceRole.Dark), open = Count(CalibrationReferenceRole.OpenGate);
                if (dark == 0 || open == 0)
                    return Blocked("CameraReferences", CoreText.T("请至少登记一张暗场和一张无片场 RAW。"));
                if (profile.StackingPolicy == ReferenceStackingPolicy.SingleFrame && (dark > 1 || open > 1))
                    return Blocked("CameraReferences", CoreText.T("单帧模式只能各选一张暗场和无片场。"));
                break;
            case CaptureWorkflowMode.CameraRgbLight:
                if (isPositiveFilm)
                    return Blocked("PositiveRgb", CoreText.T("正片不支持 RGB 分光解耦，请选择仅记录或白光平场配置。"));
                if (!camera || Count(CalibrationReferenceRole.RgbLightRed) != 1 || Count(CalibrationReferenceRole.RgbLightGreen) != 1
                    || Count(CalibrationReferenceRole.RgbLightBlue) != 1 || Count(CalibrationReferenceRole.FlatField) > 1)
                    return Blocked("RgbReferences", CoreText.T("相机 RGB 灯板配置需要红、绿、蓝各一张 RAW，平场最多一张。"));
                break;
            case CaptureWorkflowMode.CameraFlatField:
                if (!camera || Count(CalibrationReferenceRole.FlatField) != 1)
                    return Blocked("FlatReference", CoreText.T("相机平场配置需要一张 LCC 平场参考图。"));
                break;
            case CaptureWorkflowMode.ScannerInputIcc:
                if (camera || profile.InputState == CaptureSignalState.ColorManagedPixels)
                    return Blocked("ScannerState", CoreText.T("输入 ICC 仅适用于未经颜色转换的扫描仪设备值。已转换时请选择仅记录。"));
                if (profile.InputState == CaptureSignalState.Unknown)
                {
                    issues.Add(new("UnknownScannerState", CapturePreflightSeverity.Warning,
                        CoreText.T("尚未核实扫描件是否已在上游进行颜色转换。")));
                    if (!confirmUnconvertedScannerInput)
                        issues.Add(new("ConfirmationRequired", CapturePreflightSeverity.Blocker,
                            CoreText.T("请核实扫描设置并在设备配置中更新输入数据状态，或选择仅记录。")));
                }
                if (profile.References.Count(r => r.Role == CalibrationReferenceRole.InputIcc) != 1)
                    issues.Add(new("ScannerReference", CapturePreflightSeverity.Blocker, CoreText.T("请登记且仅登记一个扫描仪输入 ICC。")));
                break;
            default:
                return Blocked("InvalidMode", CoreText.T("不支持所选的采集校准模式。"));
        }

        if (checkReferences && CheckReferences(profile, mode) is { } issue) issues.Add(issue);
        // Planning estimate for a 48 MP, three-channel float TIFF per input, before compression.
        long bytes = mode is CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.ScannerInputIcc
            ? count * 48_000_000L * 3 * sizeof(float) : 0;
        return new(issues.All(i => i.Severity != CapturePreflightSeverity.Blocker), issues.ToArray(), bytes);
    }

    internal static CapturePreflightIssue? CheckReferences(DeviceCalibrationProfile profile, CaptureWorkflowMode mode)
    {
        var required = mode switch
        {
            CaptureWorkflowMode.CameraTransmission => profile.References.Where(r =>
                r.Role is CalibrationReferenceRole.Dark or CalibrationReferenceRole.OpenGate).ToArray(),
            CaptureWorkflowMode.CameraRgbLight => profile.References.Where(r => r.Role is CalibrationReferenceRole.RgbLightRed
                or CalibrationReferenceRole.RgbLightGreen or CalibrationReferenceRole.RgbLightBlue or CalibrationReferenceRole.FlatField).ToArray(),
            CaptureWorkflowMode.CameraFlatField => profile.References.Where(r => r.Role == CalibrationReferenceRole.FlatField).ToArray(),
            CaptureWorkflowMode.ScannerInputIcc => profile.References.Where(r => r.Role == CalibrationReferenceRole.InputIcc).ToArray(),
            _ => profile.References,
        };
        string[] missing = DeviceCalibrationStore.CheckReferences(required);
        if (missing.Length == 0) return null;
        return new("ReferenceChanged", mode == CaptureWorkflowMode.RecordUpstream
            ? CapturePreflightSeverity.Warning : CapturePreflightSeverity.Blocker,
            CoreText.T("以下参考缺失、已改变或无法读取：") + string.Join(", ", missing));
    }

    public static CapturePreflightResult CheckCameraSample(DeviceCalibrationProfile profile, string samplePath)
    {
        const CaptureWorkflowMode mode = CaptureWorkflowMode.CameraTransmission;
        var selection = CheckSelection(profile, mode, [samplePath]);
        if (!selection.CanProceed) return selection;
        try
        {
            var sample = CameraCaptureCalibration.ReadRaw(samplePath, profile.Id);
            if (PhysicalMemory.TryGetAvailableBytes(out long free) && free < sample.Samples.LongLength * 16 + (256L << 20))
                return Blocked("Memory", CoreText.T("当前可用内存不足以测量整幅原始采样。"));
            var (dark, open) = CaptureWorkflow.ReadCameraReferences(profile);
            var measurement = CameraCaptureCalibration.Measure(sample, dark, open);
            var trial = CaptureWorkflow.EvaluateLattice(measurement, profile.BadPixelPolicy, profile.MaxRepairedSampleFraction, false);
            var d = trial.Diagnostics;
            var diagnostics = new CaptureSampleDiagnostics(sample.Metadata.Width, sample.Metadata.Height,
                d.TotalSamples, d.UsableSamples, d.AboveOpenSamples, d.InvalidSamples, d.RepairedSamples, d.UnrepairedSamples);
            if (CheckReferences(profile, mode) is { } issue) return new(false, [issue], Sample: diagnostics);
            return trial.Error is null ? selection with { Sample = diagnostics }
                : Blocked("InvalidSamples", trial.Error) with { Sample = diagnostics };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or ArgumentException or UnauthorizedAccessException or NotSupportedException or NativeRaw.LibRawException)
        {
            return Blocked("CameraSample", ex.Message);
        }
    }

    private static CapturePreflightResult Blocked(string code, string message) =>
        new(false, [new(code, CapturePreflightSeverity.Blocker, message)]);
}
