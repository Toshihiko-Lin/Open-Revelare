using OpenRevelare.Core;

namespace OpenRevelare.Tests;

internal sealed class SyntheticPrintCube : IDisposable
{
    internal const string Identity = """
        0 0 0
        1 0 0
        0 1 0
        1 1 0
        0 0 1
        1 0 1
        0 1 1
        1 1 1
        """;

    private readonly string _path;
    public string Locator { get; }

    public SyntheticPrintCube(string samples = Identity, bool bundled = false)
    {
        string name = $"synthetic-print-{Guid.NewGuid():N}.cube";
        string directory = bundled ? PrintLuts.BundledDir : Path.GetTempPath();
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, name);
        Locator = bundled ? PrintLuts.BundledPrefix + name : _path;
        File.WriteAllText(_path, "#   Input: Cineon Log\n# Display: ITU-Rec.709, Gamma 2.4\nLUT_3D_SIZE 2\n" + samples);
    }

    public void Dispose()
    {
        PrintLuts.Forget(Locator);
        File.Delete(_path);
    }
}
