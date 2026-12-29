using Avalonia.Platform.Storage;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Goal = OpenRevelare.Core.DeviceCalibrationCapability;
using Role = OpenRevelare.Core.CalibrationReferenceRole;

namespace OpenRevelare.Gui.Views;

internal sealed partial class DeviceCalibrationDialog
{
    private static readonly Role[] RgbRoles = [Role.RgbLightRed, Role.RgbLightGreen, Role.RgbLightBlue];

    private async Task ChooseCameraReference(Role role)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = ((string[])_role.ItemsSource!)[(int)role],
            AllowMultiple = role is Role.Dark or Role.OpenGate,
        });
        if (_closed || files.Count == 0) return;
        var paths = files.Select(f => f.TryGetLocalPath() ?? throw new IOException(Loc.T("请选择本地文件。"))).ToArray();
        await RegisterCameraReferences(paths.Select(path => (role, path)).ToArray());
    }

    private async Task IdentifyRgb()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = Loc.T("选择 RGB 校正图文件夹") });
        if (_closed || folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        Report(Loc.T("识别 R/G/B 校正图 …"));
        var rgb = await Task.Run(() => DecoupleCalibration.AutoIdentifyRgbFiles(folder));
        if (_closed) return;
        var indices = DecoupleCalibration.IdentifyRgbIndices(rgb.Vecs);
        await RegisterCameraReferences([(Role.RgbLightRed, rgb.R), (Role.RgbLightGreen, rgb.G), (Role.RgbLightBlue, rgb.B)],
            [rgb.Vecs[indices.R], rgb.Vecs[indices.G], rgb.Vecs[indices.B]]);
    }

    internal async Task RegisterCameraReferences((Role Role, string Path)[] files, double[][]? means = null)
    {
        Report(Loc.T("正在读取参考文件…"));
        string session = _id;
        var replacing = files.Select(f => f.Role).ToHashSet();
        bool extract = !_references.Any(r => RawDecode.HasRawExtension(r.Path) && !replacing.Contains(r.Role));
        bool darkOpen = _goal == Goal.CameraDarkOpen;
        var result = await Task.Run(() =>
        {
            CameraRawMosaicMetadata? metadata = null;
            string lens = "";
            var references = new List<CalibrationReference>();
            foreach (var (role, path) in files)
            {
                bool raw = RawDecode.IsRawExtension(path);
                if (!raw && (role != Role.FlatField || Path.GetExtension(path).ToLowerInvariant() is not (".tif" or ".tiff")))
                    throw new InvalidOperationException(Loc.T("请选择相机 RAW 文件，平场也可使用 TIFF。"));
                if (extract && raw && metadata is null)
                {
                    try { metadata = CameraCaptureCalibration.ReadRaw(path, session).Metadata; }
                    catch (NotSupportedException) when (!darkOpen) { /* Optical references can be non-Bayer RAW. */ }
                    try { lens = LensCaptureInfo.Read(path).Lens; }
                    catch (Exception ex) when (ex is IOException or MetadataExtractor.ImageProcessingException) { }
                }
                references.Add(DeviceCalibrationStore.Register(role, path));
            }
            return (references, metadata, lens);
        });
        if (_closed) return;
        if (result.metadata is { } m)
        {
            _model.Text = m.Model;
            _serial.Text = m.Serial;
            _lens.Text = result.lens.Length > 0 ? result.lens : m.FocalLength > 0 ? $"{m.FocalLength:G} mm" : "";
            _aperture.Text = m.Aperture > 0 ? $"f/{m.Aperture:G}" : "";
            _iso.Text = m.Iso > 0 ? $"{m.Iso:G}" : "";
            _exposure.Text = m.ExposureSeconds > 0 ? $"{m.ExposureSeconds:G5} s" : "";
            _inputState.SelectedIndex = (int)CaptureSignalState.RawSensorSamples;
            _measurement.SelectedIndex = (int)CaptureMeasurementTarget.DeviceRelativeTransmission;
            _metadata.Text = $"EXIF · {m.Make} {m.Model} · {_lens.Text} · {_aperture.Text} · ISO {_iso.Text} · {_exposure.Text}";
        }
        _references.RemoveAll(r => replacing.Contains(r.Role));
        foreach (var reference in result.references) _missingFiles.Remove(reference.Path);
        _references.AddRange(result.references);
        RefreshFiles();
        Report(Loc.T("已登记参考 · 请保存配置，尚未验证测量内容。"));
        if (_goal == Goal.CameraRgbLight) await CheckMatrix(means);
    }

    private async Task CheckMatrix(double[][]? means = null)
    {
        if (RgbRoles.Any(role => _references.Count(r => r.Role == role) != 1)) return;
        var paths = RgbRoles.Select(role => _references.Single(r => r.Role == role).Path).ToArray();
        _matrix.Text = Loc.T("识别 R/G/B 校正图 …");
        try
        {
            double condition = await Task.Run(() =>
            {
                var v = means ?? paths.Select(RawDecode.RoiMeanProbe).ToArray();
                return DecoupleCalibration.CheckRgbCondition(v[0], v[1], v[2]);
            });
            if (_closed) return;
            _matrix.Text = Loc.F($"RGB 光源可分离 · 3×3 矩阵条件数 {condition:F2}");
            ReportMeasurement(Loc.T("RGB 参考检查通过。"), _matrix.Text);
        }
        catch (Exception ex)
        {
            _matrix.Text = ex.GetBaseException().Message;
            _stage = EvidenceStage.Registered;
            _measurementMetrics = null;
            UpdateReadiness();
            throw;
        }
    }

    private async Task Relocate(int index)
    {
        if ((uint)index >= (uint)_references.Count) return;
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = Loc.T("重定位选中参考…") + Path.GetFileName(_references[index].Path) });
        if (_closed || files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        var draft = new DeviceCalibrationProfile { References = _references.ToArray() };
        var updated = await Task.Run(() => DeviceCalibrationStore.RelocateReference(draft, index, path));
        if (_closed) return;
        _references[index] = updated.References[index];
        _missingFiles.Remove(_references[index].Path);
        RefreshFiles();
        Report(Loc.T("已更新路径和 SHA-256，请核验并保存配置。"));
    }
}
