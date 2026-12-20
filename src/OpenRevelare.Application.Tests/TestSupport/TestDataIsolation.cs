using System.Runtime.CompilerServices;
using Xunit;

namespace OpenRevelare.Tests;

public static class TestDataIsolation
{
    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "OpenRevelare-application-tests");

    internal static string ExportRoot =>
        Environment.GetEnvironmentVariable("OPENREVELARE_EXPORT_TEST_DIRECTORY") ?? Root;

    [ModuleInitializer]
    internal static void Redirect()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        string config = Path.Combine(Root, "config");
        string data = Path.Combine(Root, "data");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(data);

        Environment.SetEnvironmentVariable("OPENREVELARE_CONFIG_DIR", config);
        Environment.SetEnvironmentVariable("OPENREVELARE_DATA_DIR", data);
    }
}

public sealed class ApplicationTestDataIsolationTests
{
    [Fact]
    public void Config_and_data_directories_are_under_the_test_root()
    {
        Assert.Equal(Path.Combine(TestDataIsolation.Root, "config"),
            Environment.GetEnvironmentVariable("OPENREVELARE_CONFIG_DIR"));
        Assert.Equal(Path.Combine(TestDataIsolation.Root, "data"),
            Environment.GetEnvironmentVariable("OPENREVELARE_DATA_DIR"));
    }

    [Fact]
    public void Assembly_has_only_headless_references()
    {
        Assert.DoesNotContain(typeof(ApplicationTestDataIsolationTests).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is string name
                && (name is "OpenRevelare" or "OpenRevelare.Gui"
                || name.StartsWith("OpenRevelare.Presentation", StringComparison.Ordinal)
                || name.StartsWith("Avalonia", StringComparison.Ordinal)
                || name.StartsWith("SkiaSharp", StringComparison.Ordinal)));
    }
}
