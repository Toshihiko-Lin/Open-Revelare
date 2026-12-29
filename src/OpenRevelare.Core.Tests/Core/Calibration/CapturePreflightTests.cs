using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class CapturePreflightTests
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(TestDataIsolation.Root, $"trial-{Guid.NewGuid():N}")).FullName;
    private static DeviceCalibrationProfile Camera => new()
    {
        Name = "Rig", DeviceModel = "Bayer", InputState = CaptureSignalState.RawSensorSamples,
    };
    private static DeviceCalibrationProfile Scanner => new()
    {
        Name = "Scan", Kind = CalibrationDeviceKind.Scanner, DeviceModel = "Scanner", InputState = CaptureSignalState.LinearDeviceChannels,
    };

    [Fact]
    public void Selection_rejects_invalid_profiles_empty_mixed_and_wrong_inputs()
    {
        const CaptureWorkflowMode mode = CaptureWorkflowMode.RecordUpstream;
        Assert.False(CapturePreflight.CheckSelection(Camera, mode, []).CanProceed);
        Assert.False(CapturePreflight.CheckSelection(Camera, mode, ["scan.tif"]).CanProceed);
        Assert.False(CapturePreflight.CheckSelection(Scanner, mode, ["raw.CR3"]).CanProceed);
        Assert.False(CapturePreflight.CheckSelection(Camera, mode, ["raw.CR3", "scan.tif"]).CanProceed);
        var invalid = Camera with { SchemaVersion = 3 };
        Assert.False(CapturePreflight.CheckSelection(invalid, mode, ["raw.CR3"]).CanProceed);
        Assert.Throws<InvalidDataException>(() => CaptureWorkflow.ValidateSelection(invalid, mode, true));
    }

    [Fact]
    public void Changed_and_missing_assets_block_only_active_modes()
    {
        string path = Path.Combine(_root, "ref.icc"), scan = Path.Combine(_root, "scan.tif");
        File.WriteAllText(scan, "record only");
        File.WriteAllText(path, "reference");
        var icc = DeviceCalibrationStore.Register(CalibrationReferenceRole.InputIcc, path);
        var scanner = Scanner with { References = [icc] };
        var camera = Camera with { References = [icc with { Role = CalibrationReferenceRole.Dark }, icc with { Role = CalibrationReferenceRole.OpenGate }] };
        File.WriteAllText(path, "changed");
        using var engine = new LittleCmsEngine();
        for (int i = 0; i < 2; i++)
        {
            var recorded = CapturePreflight.CheckSelection(scanner, CaptureWorkflowMode.RecordUpstream, [scan]);
            Assert.True(recorded.CanProceed);
            Assert.Equal(CapturePreflightSeverity.Warning, Assert.Single(recorded.Issues).Severity);
            Assert.Equal(0, recorded.EstimatedWorkingBytes);
            CaptureWorkflow.Prepare(scanner, CaptureWorkflowMode.RecordUpstream, [scan], _root, engine);
            Assert.False(CapturePreflight.CheckSelection(scanner, CaptureWorkflowMode.ScannerInputIcc, [scan]).CanProceed);
            Assert.False(CapturePreflight.CheckSelection(camera, CaptureWorkflowMode.CameraTransmission, ["raw.CR3"]).CanProceed);
            File.Delete(path);
        }
    }

    [Fact]
    public void Unverified_scanner_needs_confirmation_and_managed_pixels_cannot_be_overridden()
    {
        const CaptureWorkflowMode mode = CaptureWorkflowMode.ScannerInputIcc;
        var profile = Scanner with { InputState = CaptureSignalState.Unknown,
            References = [new(CalibrationReferenceRole.InputIcc, Path.Combine(_root, "ref.icc"), new string('a', 64))] };
        var result = CapturePreflight.CheckSelection(profile, mode, ["scan.tif"], checkReferences: false);
        Assert.False(result.CanProceed);
        Assert.Contains(result.Issues, i => i.Severity == CapturePreflightSeverity.Warning);
        Assert.Contains(result.Issues, i => i.Severity == CapturePreflightSeverity.Blocker);
        var confirmed = CapturePreflight.CheckSelection(profile, mode, ["scan.tif"], true, false, true);
        Assert.True(confirmed.CanProceed);
        Assert.True(confirmed.EstimatedWorkingBytes > 0);
        Assert.Equal(CapturePreflightSeverity.Warning, Assert.Single(confirmed.Issues).Severity);
        Assert.False(CapturePreflight.CheckSelection(profile with { InputState = CaptureSignalState.ColorManagedPixels },
            mode, ["scan.tif"], true, false, true).CanProceed);
        Assert.False(CapturePreflight.CheckSelection(Scanner, mode, ["scan.tif"]).CanProceed);
    }

    [Fact]
    public void Trial_and_batch_agree_on_identity_invalid_sites_and_above_open_samples()
    {
        string Dng(string name, Func<int, int, int> signal)
        {
            string path = Path.Combine(_root, name + ".dng");
            CfaDngFixture.WriteCfaDng(path, 160, 128, signal: signal, includeExposure: true);
            return path;
        }
        string dark = Dng("dark", (_, _) => 0), open = Dng("open", (_, _) => 1000);
        string sample = Dng("sample", (x, y) => x == 40 && y == 40 ? 1200 : 500);
        string invalid = Dng("invalid", (x, y) => x == 40 && y == 40 ? 0 : 500);
        var profile = Camera with { References = [DeviceCalibrationStore.Register(CalibrationReferenceRole.Dark, dark),
            DeviceCalibrationStore.Register(CalibrationReferenceRole.OpenGate, open)] };
        using var engine = new LittleCmsEngine();
        CaptureWorkflowRun Prepare(DeviceCalibrationProfile p, string path) =>
            CaptureWorkflow.Prepare(p, CaptureWorkflowMode.CameraTransmission, [path], _root, engine);
        foreach (var wrong in new[] { profile with { DeviceModel = "Other" }, profile with { DeviceSerial = "other" },
                     profile with { InputState = CaptureSignalState.Unknown }, profile with { References = [] } })
        {
            var trial = CapturePreflight.CheckCameraSample(wrong, sample);
            Assert.False(trial.CanProceed);
            Assert.Equal(Assert.Single(trial.Issues).Message, Assert.Throws<InvalidOperationException>(() => Prepare(wrong, sample)).Message);
        }
        var stacked = profile with { References = [.. profile.References, .. profile.References] };
        Assert.False(CapturePreflight.CheckCameraSample(stacked with { StackingPolicy = ReferenceStackingPolicy.SingleFrame }, sample).CanProceed);
        var repaired = CapturePreflight.CheckCameraSample(stacked, invalid);
        Assert.True(repaired.CanProceed);
        Assert.Equal(1, repaired.Sample!.RepairedSamples);
        Assert.Equal(0, repaired.Sample.UnrepairedSamples);
        var run = Prepare(stacked, invalid);
        Assert.Equal(1, Assert.Single(run.Sources).RepairedSamples);
        Assert.Contains("stacking=AutoMedianOrMean(dark=2,open=2)", run.Recipe);
        Assert.Contains("bad-pixel=PracticalRepairIsolated(max=0.1%)", run.Recipe);
        profile = profile with { BadPixelPolicy = CameraBadPixelPolicy.StrictZeroTolerance };
        var failed = CapturePreflight.CheckCameraSample(profile, invalid);
        Assert.False(failed.CanProceed);
        Assert.Equal(1, failed.Sample?.InvalidSamples);
        Assert.Equal(Assert.Single(failed.Issues).Message, Assert.Throws<InvalidOperationException>(() => Prepare(profile, invalid)).Message);
        var valid = CapturePreflight.CheckCameraSample(profile, sample);
        Assert.True(valid.CanProceed);
        Assert.Equal(1, valid.Sample!.AboveOpenSamples);
        Assert.Equal(valid.Sample.TotalSamples, valid.Sample.UsableSamples);
        Assert.Equal(valid.Sample.AboveOpenSamples, Assert.Single(Prepare(profile, sample).Sources).AboveOpenSamples);
    }
}
