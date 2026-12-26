using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

/// <summary>One dialog's colour settings and source grids. Keep just the most recently
/// measured linear preview, independent of the display bitmaps in the strip list.</summary>
internal sealed class StripSource(ColorPipelineVersion version, IColorManagementEngine engine,
    TiffInputAssumption assumption)
{
    internal ColorPipelineVersion Version => version;
    internal IColorManagementEngine Engine => engine;
    internal TiffInputAssumption Assumption => assumption;
    private readonly Dictionary<string, (SourceStamp Stamp, int Width, int Height)> _grids = new();
    private string? _current;
    private WorkingFrame? _preview;

    internal (WorkingFrame Preview, int Width, int Height) Preview(string path)
    {
        if (_grids.TryGetValue(path, out var grid))
        {
            grid.Stamp.RequireCurrent();
            if (_current == path && _preview is not null) return (_preview, grid.Width, grid.Height);
        }
        var stamp = SourceStamp.Capture(path);
        var result = ImageIo.LoadWorkingPreview(path, 1200, version, engine, assumption);
        stamp.RequireCurrent();
        _grids[path] = (stamp, result.SourceWidth, result.SourceHeight);
        _current = path;
        _preview = result.Preview;
        return result;
    }

    internal (int Width, int Height) Size(string path)
    {
        if (_grids.TryGetValue(path, out var grid))
        {
            grid.Stamp.RequireCurrent();
            return (grid.Width, grid.Height);
        }
        if (!RawDecode.IsRawExtension(path)) return RasterInput.ReadSize(path);
        var (_, width, height) = Preview(path);
        return (width, height);
    }
}
