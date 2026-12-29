using System.Security.Cryptography;
using System.Text.Json;
using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

public enum CaptureWorkflowMode { RecordUpstream, CameraTransmission, ScannerInputIcc, CameraRgbLight, CameraFlatField }
public sealed record CaptureWorkflowSource(string OriginalPath, string OriginalSha256,
    string WorkingPath, string WorkingSha256, long AboveOpenSamples, long RepairedSamples = 0);

/// <summary>Frozen provenance. Only transmission and ICC modes bake calibration into self-contained working files.</summary>
public sealed record CaptureWorkflowRun(DeviceCalibrationProfile Profile, CaptureWorkflowMode Mode,
    string Recipe, CaptureWorkflowSource[] Sources)
{
    public void Validate()
    {
        if (Profile is null) throw new InvalidDataException("Missing capture workflow profile.");
        Profile.Validate();
        if (!Enum.IsDefined(Mode) || string.IsNullOrWhiteSpace(Recipe) || Sources is null || Sources.Length == 0
            || Sources.Any(s => s is null || !Path.IsPathFullyQualified(s.OriginalPath)
                || !Path.IsPathFullyQualified(s.WorkingPath) || !Digest(s.OriginalSha256)
                || !Digest(s.WorkingSha256) || s.AboveOpenSamples < 0 || s.RepairedSamples < 0))
            throw new InvalidDataException("Invalid capture workflow provenance.");
        if (Mode is CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.CameraRgbLight or CaptureWorkflowMode.CameraFlatField
                && Profile.Kind != CalibrationDeviceKind.CameraCopy
            || Mode == CaptureWorkflowMode.ScannerInputIcc && Profile.Kind != CalibrationDeviceKind.Scanner)
            throw new InvalidDataException("Capture workflow device type does not match its mode.");
    }
    private static bool Digest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public static partial class CaptureWorkflow
{
    public static void ValidateSelection(DeviceCalibrationProfile profile, CaptureWorkflowMode mode, bool camera)
    {
        RequireSelection(CapturePreflight.CheckSelection(profile, mode, [camera], 1,
            checkReferences: false, confirmUnconvertedScannerInput: false));
    }

    private static void RequireSelection(CapturePreflightResult result)
    {
        if (result.CanProceed) return;
        var issue = result.Issues.First(i => i.Severity == CapturePreflightSeverity.Blocker);
        throw issue.Code switch
        {
            "InvalidProfile" => new InvalidDataException(issue.Message),
            "ReferenceChanged" => new IOException(issue.Message),
            "NoInputs" => new ArgumentException(issue.Message),
            _ => new InvalidOperationException(issue.Message),
        };
    }

    /// <summary>Sequential batch, with private new output directory and manifest committed last.</summary>
    public static CaptureWorkflowRun Prepare(DeviceCalibrationProfile profile, CaptureWorkflowMode mode,
        IReadOnlyList<string> paths, string outputRoot, IColorManagementEngine engine, Action<int, int>? progress = null,
        bool confirmUnconvertedScannerInput = false, bool isPositiveFilm = false)
    {
        RequireSelection(CapturePreflight.CheckSelection(profile, mode, paths, isPositiveFilm,
            confirmUnconvertedScannerInput: confirmUnconvertedScannerInput));
        int Count(CalibrationReferenceRole role) => profile.References.Count(r => r.Role == role);
        string flatField = profile.References.FirstOrDefault(r => r.Role == CalibrationReferenceRole.FlatField) is not { } flat
            ? "none" : RawDecode.HasRawExtension(flat.Path) ? "per-channel RAW" : "brightness-only TIFF";
        string recipe = mode switch
        {
            CaptureWorkflowMode.RecordUpstream => "upstream calibration recorded; source pixels unchanged",
            CaptureWorkflowMode.CameraRgbLight => $"camera-rgb-light-v1; explicit R/G/B; LCC={flatField}; original RAW",
            CaptureWorkflowMode.CameraFlatField => $"camera-flat-field-v1; LCC={flatField}; original RAW",
            CaptureWorkflowMode.CameraTransmission => FormattableString.Invariant(
                $"camera-transmission-v1; stacking={profile.StackingPolicy}(dark={Count(CalibrationReferenceRole.Dark)},open={Count(CalibrationReferenceRole.OpenGate)}); bad-pixel={profile.BadPixelPolicy}(max={profile.MaxRepairedSampleFraction * 100:G}%); active CFA (sample-dark)/(open-dark); bilinear RGB; LibRaw orientation; float32; no extra black, ICC or inversion"),
            _ => "scanner-input-icc-v1; exact LittleCMS relative-colorimetric -> linear ACEScg; no BPC; float32; no inversion",
        };
        string? directory = mode is not (CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.ScannerInputIcc) ? null
            : Path.Combine(Path.GetFullPath(outputRoot), Guid.NewGuid().ToString("N"));
        var created = new List<string>(); var sources = new List<CaptureWorkflowSource>();
        try
        {
            if (directory is not null) Directory.CreateDirectory(directory);
            CameraRawMosaic? dark = null, open = null;
            ColorProfileRef? icc = null;
            if (mode == CaptureWorkflowMode.CameraTransmission)
                (dark, open) = ReadCameraReferences(profile);
            if (mode == CaptureWorkflowMode.ScannerInputIcc)
            {
                var reference = profile.References.Single(r => r.Role == CalibrationReferenceRole.InputIcc);
                var asset = ScannerStandardAssets.Read(reference.Path);
                if (asset.Role != CalibrationReferenceRole.InputIcc) throw new InvalidDataException("Expected scanner input ICC.");
                icc = ColorProfileRef.Create(File.ReadAllBytes(reference.Path), profile.Name,
                    ProfileRole.Input, new ProfileSource.Embedded(profile.Id, "capture calibration"));
            }
            for (int i = 0; i < paths.Count; i++)
            {
                string path = Path.GetFullPath(paths[i]);
                string originalHash = Hash(path);
                string output = path; long above = 0, repaired = 0;
                if (directory is not null)
                {
                    ImageBuffer pixels;
                    if (mode == CaptureWorkflowMode.CameraTransmission)
                    {
                        var sample = CameraCaptureCalibration.ReadRaw(path, profile.Id);
                        var measured = CameraCaptureCalibration.Measure(sample, dark!, open!);
                        pixels = ToBilinearRgb(measured, profile.BadPixelPolicy, profile.MaxRepairedSampleFraction, out var diagnostics);
                        above = diagnostics.AboveOpenSamples;
                        repaired = diagnostics.RepairedSamples;
                        int minDenominator = int.MaxValue;
                        for (int p = 0; p < open!.Samples.Length; p++)
                            if (open.Samples[p] > dark!.Samples[p])
                                minDenominator = Math.Min(minDenominator, open.Samples[p] - dark.Samples[p]);
                        // Conservative source-code lattice; float storage does not add measurement precision.
                        pixels.SourceQuantisationStep = 1.0 / minDenominator;
                    }
                    else pixels = TiffIO.LoadWithScannerInputProfile(path, icc!, engine).Pixels;
                    if (pixels.Data.Any(v => !float.IsFinite(v))) throw new InvalidDataException("Capture transform produced non-finite pixels.");
                    output = Path.Combine(directory, $"{i + 1:D4}-{Path.GetFileNameWithoutExtension(path)}.tif");
                    TiffIO.ExportCaptureIntermediate(pixels, output, mode == CaptureWorkflowMode.ScannerInputIcc,
                        recipe + $"; repaired={repaired}; above-open={above}; original-sha256=" + originalHash);
                    created.Add(output);
                }
                if (Hash(path) != originalHash) throw new IOException("Capture input changed during preparation.");
                sources.Add(new(path, originalHash, output, output == path ? originalHash : Hash(output), above, repaired));
                progress?.Invoke(i + 1, paths.Count);
            }
            if (mode != CaptureWorkflowMode.RecordUpstream && CapturePreflight.CheckReferences(profile, mode) is { } issue)
                throw new IOException(issue.Message);
            var run = new CaptureWorkflowRun(profile, mode, recipe, sources.ToArray()); run.Validate();
            if (directory is not null)
            {
                string manifest = Path.Combine(directory, "capture-workflow.json");
                ExportFile.Write(manifest, temp => File.WriteAllText(temp, JsonSerializer.Serialize(run, new JsonSerializerOptions { WriteIndented = true })));
                created.Add(manifest);
            }
            return run;
        }
        catch
        {
            // Only exact files created by this run; no recursive deletion or broad cache cleanup.
            if (directory is not null) CleanupFiles(directory, created);
            throw;
        }
    }

    /// <summary>Roll back a freshly prepared run before adoption. Never sweep the output root.</summary>
    public static void CleanupRun(CaptureWorkflowRun? run)
    {
        if (run is null || run.Mode == CaptureWorkflowMode.RecordUpstream || run.Sources.Length == 0) return;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var originals = run.Sources.Select(s => Path.GetFullPath(s.OriginalPath)).ToHashSet(comparer);
        var files = run.Sources.Select(s => Path.GetFullPath(s.WorkingPath)).Where(p => !originals.Contains(p)).ToArray();
        if (files.Length == 0 || Path.GetDirectoryName(files[0]) is not { } directory
            || !Guid.TryParseExact(Path.GetFileName(directory), "N", out _)
            || files.Any(p => !comparer.Equals(Path.GetDirectoryName(p), directory))) return;
        string manifest = Path.Combine(directory, "capture-workflow.json");
        CleanupFiles(directory, originals.Contains(manifest) ? files : files.Append(manifest));
    }

    private static void CleanupFiles(string directory, IEnumerable<string> files)
    {
        foreach (string path in files)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        try { Directory.Delete(directory, recursive: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static ImageBuffer ToBilinearRgb(CameraTransmissionMeasurement measurement) =>
        ToBilinearRgb(measurement, CameraBadPixelPolicy.StrictZeroTolerance, 0, out _);

    public static ImageBuffer ToBilinearRgb(CameraTransmissionMeasurement measurement, CameraBadPixelPolicy policy,
        double maxRepairedFraction, out CameraDemosaicDiagnostics diagnostics)
    {
        var lattice = EvaluateLattice(measurement, policy, maxRepairedFraction, true);
        diagnostics = lattice.Diagnostics;
        if (lattice.Error is not null) throw new InvalidOperationException(lattice.Error);
        int w = measurement.Metadata.Width, h = measurement.Metadata.Height;
        int[] cfa = lattice.Cfa;
        int flip = measurement.Metadata.Orientation;
        bool rotate = flip is 5 or 6;
        var rgb = new ImageBuffer(rotate ? h : w, rotate ? w : h);
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                (int ox, int oy) = flip switch { 3 => (w - 1 - x, h - 1 - y), 5 => (y, w - 1 - x), 6 => (h - 1 - y, x), _ => (x, y) };
                for (int c = 0; c < 3; c++)
                {
                    float value;
                    if (cfa[(y % 2) * 2 + x % 2] == c) value = lattice.Values[y * w + x];
                    else
                    {
                        double sum = 0; int count = 0;
                        for (int yy = Math.Max(0, y - 1); yy <= Math.Min(h - 1, y + 1); yy++)
                            for (int xx = Math.Max(0, x - 1); xx <= Math.Min(w - 1, x + 1); xx++)
                                if (cfa[(yy % 2) * 2 + xx % 2] == c) { sum += lattice.Values[yy * w + xx]; count++; }
                        value = (float)(sum / count);
                    }
                    rgb.Data[(oy * rgb.Width + ox) * 3 + c] = value;
                }
            }
        });
        return rgb;
    }

    internal static (CameraRawMosaic Dark, CameraRawMosaic Open) ReadCameraReferences(DeviceCalibrationProfile profile)
    {
        CameraRawMosaic Read(CalibrationReferenceRole role) =>
            CameraCaptureCalibration.Stack(profile.References.Where(r => r.Role == role)
                .Select(r => CameraCaptureCalibration.ReadRaw(r.Path, profile.Id)).ToArray(), profile.StackingPolicy);
        var dark = Read(CalibrationReferenceRole.Dark);
        var open = Read(CalibrationReferenceRole.OpenGate);
        CheckCameraIdentity(profile, open.Metadata);
        return (dark, open);
    }

    internal static void CheckCameraIdentity(DeviceCalibrationProfile profile, CameraRawMosaicMetadata meta)
    {
        if (!profile.DeviceModel.Equals(meta.Model, StringComparison.OrdinalIgnoreCase)
            && !profile.DeviceModel.Equals(meta.Make + " " + meta.Model, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(CoreText.F($"配置中的相机型号 {profile.DeviceModel} 与 RAW 参考型号 {meta.Model} 不符。"));
        if (!string.IsNullOrEmpty(profile.DeviceSerial) && profile.DeviceSerial != meta.Serial)
            throw new InvalidOperationException(CoreText.T("配置中的相机序列号与 RAW 参考不符。"));
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream));
    }
}
