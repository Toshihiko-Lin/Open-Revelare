using System.Text;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class CaptureWorkflowTests
{
    private static string NewDirectory()
    {
        string path = Path.Combine(TestDataIsolation.Root, "capture-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path); return path;
    }
    private static DeviceCalibrationProfile Scanner => new()
    {
        Name = "Test input", DeviceModel = "Test scanner", Kind = CalibrationDeviceKind.Scanner,
        InputState = CaptureSignalState.LinearDeviceChannels,
        Scanner = new() { Workflow = ScannerCalibrationWorkflow.ArgyllCms, Mode = ScannerAcquisitionMode.Transmission },
    };

    [Fact]
    public void Camera_calibration_precedes_rgb_interpolation_and_orientation_without_clamping()
    {
        var meta = new CameraRawMosaicMetadata(4, 2, 4, 2, 0, 0, 0, "0,1,3,2",
            "Test", "Bayer", "unit", 100, .25, 4095, "session", "test");
        var dark = new CameraRawMosaic(Enumerable.Repeat((ushort)100, 8).ToArray(), meta, "dark.raw");
        var open = new CameraRawMosaic(Enumerable.Repeat((ushort)1100, 8).ToArray(), meta, "open.raw");
        // Native R=1.2, G=.4, B=.2 at every measured site.
        var sample = new CameraRawMosaic([1300, 500, 1300, 500, 500, 300, 500, 300], meta, "sample.raw");
        var measured = CameraCaptureCalibration.Measure(sample, dark, open);
        var rgb = CaptureWorkflow.ToBilinearRgb(measured);
        for (int i = 0; i < rgb.PixelCount; i++)
        {
            Assert.Equal(1.2f, rgb.Data[i * 3]); Assert.Equal(.4f, rgb.Data[i * 3 + 1]); Assert.Equal(.2f, rgb.Data[i * 3 + 2]);
        }
        // A spatially varying red site survives exactly, then rotates with the lattice.
        measured.Transmission[0] = .8f;
        var rotated = CaptureWorkflow.ToBilinearRgb(measured with { Metadata = meta with { Orientation = 6 } });
        Assert.Equal(2, rotated.Width); Assert.Equal(4, rotated.Height);
        Assert.Equal(.8f, rotated.Data[3]);
        measured.Transmission[1] = float.NaN;
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.ToBilinearRgb(measured));
    }

    [Fact]
    public void Scanner_icc_workflow_creates_reopenable_float_input_and_persists_frozen_provenance()
    {
        string directory = NewDirectory();
        using var engine = new LittleCmsEngine();
        string icc = Path.Combine(directory, "scanner.icc"), source = Path.Combine(directory, "input.tif");
        // Matrix input fixture; class changed deliberately, not presented as a vendor profile.
        byte[] bytes = BuiltInColorProfiles.Srgb().IccBytes.ToArray(); Encoding.ASCII.GetBytes("scnr").CopyTo(bytes, 12);
        File.WriteAllBytes(icc, bytes);
        var input = new ImageBuffer(2, 2, Enumerable.Repeat(.5f, 12).ToArray()) { SourceQuantisationStep = 1.0 / 65535 };
        TiffIO.ExportCaptureIntermediate(input, source, false, "test untagged scanner device codes");
        byte[] original = File.ReadAllBytes(source);
        var profile = Scanner with { References = [DeviceCalibrationStore.Register(CalibrationReferenceRole.InputIcc, icc)] };
        var run = CaptureWorkflow.Prepare(profile, CaptureWorkflowMode.ScannerInputIcc, [source], Path.Combine(directory, "work"), engine);
        var output = Assert.Single(run.Sources);
        Assert.Equal(original, File.ReadAllBytes(source)); Assert.NotEqual(source, output.WorkingPath);
        Assert.Equal(64, output.WorkingSha256.Length);
        var reopened = TiffIO.LoadWorkingFrame(output.WorkingPath, TiffInputAssumption.Linear, ColorPipelineVersion.ManagedV2, engine);
        var expected = TiffIO.LoadWithScannerInputProfile(source,
            ColorProfileRef.Create(bytes, "test", ProfileRole.Input, new ProfileSource.Embedded("test", "fixture")), engine);
        Assert.Equal(expected.Pixels.Width, reopened.Pixels.Width);
        for (int i = 0; i < input.Data.Length; i++) Assert.InRange(Math.Abs(reopened.Pixels.Data[i] - expected.Pixels.Data[i]), 0, .00001f);
        Assert.InRange(Math.Abs(reopened.Pixels.SourceQuantisationStep - expected.Pixels.SourceQuantisationStep), 0, .000001);
        string projectPath = Path.Combine(directory, "workflow.ncproj");
        var data = new Project.Data { Meta = new() { CaptureWorkflow = run, TiffIsLinear = true } };
        data.Frames.Add(new() { SourcePath = output.WorkingPath });
        Project.Save(projectPath, data);
        File.Delete(icc); File.Delete(source); // Derived input is self-contained; re-open does not reapply references.
        var loaded = Project.Load(projectPath);
        Assert.Equal(run.Recipe, loaded.Meta.CaptureWorkflow!.Recipe);
        Assert.Equal(output.OriginalSha256, Assert.Single(loaded.Meta.CaptureWorkflow.Sources).OriginalSha256);
        Assert.Equal(WorkingAdmission.ConvertedFromCharacterized,
            TiffIO.LoadWorkingFrame(loaded.Frames[0].SourcePath, TiffInputAssumption.Linear, ColorPipelineVersion.ManagedV2, engine).Admission);
    }

    [Fact]
    public void Tagged_scanner_input_or_changed_reference_aborts_without_publishing_partial_batch()
    {
        string directory = NewDirectory(); using var engine = new LittleCmsEngine();
        string icc = Path.Combine(directory, "scanner.icc"), clean = Path.Combine(directory, "clean.tif"), tagged = Path.Combine(directory, "tagged.tif");
        byte[] bytes = BuiltInColorProfiles.Srgb().IccBytes.ToArray(); Encoding.ASCII.GetBytes("scnr").CopyTo(bytes, 12); File.WriteAllBytes(icc, bytes);
        var profile = Scanner with { References = [DeviceCalibrationStore.Register(CalibrationReferenceRole.InputIcc, icc)] };
        var image = new ImageBuffer(2, 2, Enumerable.Repeat(.5f, 12).ToArray());
        TiffIO.ExportCaptureIntermediate(image, clean, false, "fixture");
        TiffIO.ExportCaptureIntermediate(image, tagged, true, "already characterized");
        string work = Path.Combine(directory, "work");
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.Prepare(profile, CaptureWorkflowMode.ScannerInputIcc, [clean, tagged], work, engine));
        Assert.Empty(Directory.GetDirectories(work)); Assert.True(File.Exists(clean)); Assert.True(File.Exists(tagged));
        File.WriteAllBytes(icc, new byte[40]);
        Assert.Throws<IOException>(() => CaptureWorkflow.Prepare(profile, CaptureWorkflowMode.ScannerInputIcc, [clean], work, engine));
    }

    [Fact]
    public void Record_only_preserves_inputs_without_generating_files_and_wrong_device_is_rejected()
    {
        string directory = NewDirectory(); using var engine = new LittleCmsEngine();
        string source = Path.Combine(directory, "scan.tif"), output = Path.Combine(directory, "unused");
        TiffIO.ExportCaptureIntermediate(new ImageBuffer(2, 2), source, false, "fixture");
        var run = CaptureWorkflow.Prepare(Scanner, CaptureWorkflowMode.RecordUpstream, [source], output, engine);
        Assert.False(Directory.Exists(output)); Assert.Equal(source, Assert.Single(run.Sources).WorkingPath);
        CaptureWorkflow.CleanupRun(run);
        Assert.True(File.Exists(source));
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.ValidateSelection(Scanner, CaptureWorkflowMode.CameraTransmission, true));
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.ValidateSelection(Scanner with { InputState = CaptureSignalState.ColorManagedPixels }, CaptureWorkflowMode.ScannerInputIcc, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cleanup_deletes_only_the_run_outputs_and_never_recurses(bool unrelatedFile)
    {
        string root = NewDirectory(), source = Path.Combine(root, "source.tif"), icc = Path.Combine(root, "input.icc");
        TiffIO.ExportCaptureIntermediate(new ImageBuffer(2, 2), source, false, "fixture");
        byte[] bytes = BuiltInColorProfiles.Srgb().IccBytes.ToArray();
        Encoding.ASCII.GetBytes("scnr").CopyTo(bytes, 12);
        File.WriteAllBytes(icc, bytes);
        using var engine = new LittleCmsEngine();
        var profile = Scanner with { References = [DeviceCalibrationStore.Register(CalibrationReferenceRole.InputIcc, icc)] };
        var run = CaptureWorkflow.Prepare(profile, CaptureWorkflowMode.ScannerInputIcc, [source, source], root, engine);
        string directory = Path.GetDirectoryName(run.Sources[0].WorkingPath)!;
        string other = Path.Combine(directory, "keep.tif"), manifest = Path.Combine(directory, "capture-workflow.json");
        Assert.True(File.Exists(manifest));
        if (unrelatedFile) File.WriteAllText(other, "keep");
        CaptureWorkflow.CleanupRun(run);
        CaptureWorkflow.CleanupRun(run);
        Assert.All(run.Sources, s => Assert.False(File.Exists(s.WorkingPath)));
        Assert.False(File.Exists(manifest));
        Assert.Equal(unrelatedFile, File.Exists(other));
        Assert.Equal(unrelatedFile, Directory.Exists(directory));
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(icc));
    }

    [Fact]
    public void Camera_float_intermediate_preserves_extended_values_and_source_lattice_on_preview_and_full_load()
    {
        string directory = NewDirectory(), path = Path.Combine(directory, "camera.tif");
        using var engine = new LittleCmsEngine();
        var input = new ImageBuffer(4, 4, Enumerable.Repeat(1.2f, 48).ToArray()) { SourceQuantisationStep = .001 };
        TiffIO.ExportCaptureIntermediate(input, path, false, "camera-relative-transmission");
        var full = TiffIO.LoadWorkingFrame(path, TiffInputAssumption.Linear, ColorPipelineVersion.ManagedV2, engine);
        var preview = TiffIO.LoadWorkingRegion(path, (0, 0, 1, 1), 2, TiffInputAssumption.Linear, ColorPipelineVersion.ManagedV2, engine);
        Assert.All(full.Pixels.Data, v => Assert.Equal(1.2f, v));
        Assert.All(preview.Pixels.Data, v => Assert.Equal(1.2f, v));
        Assert.Equal(.001, full.Pixels.SourceQuantisationStep, 7);
        Assert.Equal(.001, preview.Pixels.SourceQuantisationStep, 7);
        Assert.IsType<UncharacterizedPixelEncoding>(full.Source.OriginalEncoding);
    }

    [Fact]
    public void Legacy_source_without_repair_count_defaults_to_zero()
    {
        var source = System.Text.Json.JsonSerializer.Deserialize<CaptureWorkflowSource>(
            """{"OriginalPath":"a","OriginalSha256":"b","WorkingPath":"c","WorkingSha256":"d","AboveOpenSamples":4}""");
        Assert.Equal(0, source!.RepairedSamples);
        Assert.Equal(4, source.AboveOpenSamples);
    }

    [Fact]
    public void Practical_repairs_original_same_colour_medians_and_rejects_clipping_and_over_budget()
    {
        var meta = new CameraRawMosaicMetadata(50, 40, 50, 40, 0, 0, 0, "0,1,3,2",
            "Test", "Bayer", "unit", 100, .25, 4095, "session", "test");
        var data = Enumerable.Repeat(.5f, 2000).ToArray();
        var flags = new CaptureSampleIssue[2000];
        var measured = new CameraTransmissionMeasurement(data, flags, meta, 1998, []);
        const int green = 511, red = 1020;
        data[green] = data[red] = float.NaN;
        flags[green] = CaptureSampleIssue.ZeroTransmission;
        data[green - 51] = .1f; data[green - 49] = .2f; data[green + 49] = .4f; data[green + 51] = .9f;
        data[red + 2] = 2;
        flags[red + 2] = CaptureSampleIssue.AboveOpenReference;
        var original = data.ToArray();
        var issues = flags.ToArray();
        const CameraBadPixelPolicy practical = CameraBadPixelPolicy.PracticalRepairIsolated;
        var rgb = CaptureWorkflow.ToBilinearRgb(measured, practical, .001, out var d);
        Assert.Equal(new CameraDemosaicDiagnostics(2000, 1998, 1, 2, 2, 0), d);
        Assert.Equal(.3f, rgb.Data[green * 3 + 1], 6);
        Assert.Equal(.5f, rgb.Data[red * 3]);
        Assert.Equal(original, data);
        Assert.Equal(issues, flags);
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.ToBilinearRgb(measured, practical, .0009, out _));
        data[red] = .5f;
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.ToBilinearRgb(measured, CameraBadPixelPolicy.StrictZeroTolerance, .001, out _));
        flags[green] = CaptureSampleIssue.ReferenceSaturated;
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.ToBilinearRgb(measured, practical, .001, out _));
        flags[green] = flags[green + 1] = CaptureSampleIssue.SampleSaturated;
        Assert.Throws<InvalidOperationException>(() => CaptureWorkflow.ToBilinearRgb(measured, practical, .001, out _));
    }

    [Theory]
    [InlineData(CaptureWorkflowMode.CameraFlatField)]
    [InlineData(CaptureWorkflowMode.CameraRgbLight)]
    public void Optical_profiles_verify_files_and_keep_original_raw(CaptureWorkflowMode mode)
    {
        string root = NewDirectory(), output = Path.Combine(root, "absent");
        CalibrationReference Register(CalibrationReferenceRole role)
        {
            string path = Path.Combine(root, role + ".dng");
            File.WriteAllText(path, role.ToString());
            return DeviceCalibrationStore.Register(role, path);
        }
        var flat = Register(CalibrationReferenceRole.FlatField);
        var profile = new DeviceCalibrationProfile { Name = "Camera", DeviceModel = "Bayer",
            References = mode == CaptureWorkflowMode.CameraFlatField ? [flat] : [flat, Register(CalibrationReferenceRole.RgbLightRed),
                Register(CalibrationReferenceRole.RgbLightGreen), Register(CalibrationReferenceRole.RgbLightBlue)] };
        string source = Register(CalibrationReferenceRole.TargetImage).Path;
        using var engine = new LittleCmsEngine();
        var run = CaptureWorkflow.Prepare(profile, mode, [source], output, engine);
        var entry = Assert.Single(run.Sources);
        Assert.Equal(source, entry.WorkingPath);
        Assert.Equal(entry.OriginalSha256, entry.WorkingSha256);
        Assert.False(Directory.Exists(output));
        Assert.Equal(mode == CaptureWorkflowMode.CameraFlatField, CapturePreflight.CheckSelection(profile, mode, [source], true).CanProceed);
        File.Delete(flat.Path);
        Assert.Throws<IOException>(() => CaptureWorkflow.Prepare(profile, mode, [source], output, engine));
    }

    [Fact]
    public void Cache_cleanup_preserves_known_runs_unrelated_folders_and_projects()
    {
        string root = NewDirectory();
        string WorkingFile(string name)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            File.WriteAllText(Path.Combine(dir, "working.tif"), "pixels");
            return dir;
        }
        string keep = WorkingFile(Guid.NewGuid().ToString("N")), remove = WorkingFile(Guid.NewGuid().ToString()),
            other = WorkingFile("other"), project = WorkingFile(Guid.NewGuid().ToString("N"));
        File.WriteAllText(Path.Combine(project, "roll.ncproj"), "project");
        Assert.Equal(3, CaptureWorkflow.InspectCaptureDirectory(root).Length);
        Assert.Equal(1, CaptureWorkflow.CleanupOrphanedRuns(root, new HashSet<string> { keep + Path.DirectorySeparatorChar }));
        Assert.False(Directory.Exists(remove));
        foreach (string path in new[] { keep, other, project }) Assert.True(File.Exists(Path.Combine(path, "working.tif")));
    }
}
