using System.Reflection;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Presentation;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ArchitectureDependencyTests
{
    [Fact]
    public void ColorManagementDependencies()
        => AssertNoForbiddenReferences(typeof(ColorProfileRef).Assembly,
            "OpenRevelare.Core", "OpenRevelare.Application", "OpenRevelare.Presentation*");

    [Fact]
    public void CoreDependencies()
        => AssertNoForbiddenReferences(typeof(ImageBuffer).Assembly,
            "OpenRevelare.Application", "OpenRevelare.Presentation*");

    [Fact]
    public void ApplicationDependencies()
        => AssertNoForbiddenReferences(typeof(WbMath).Assembly, "OpenRevelare.Presentation*");

    [Fact]
    public void CliDependencies()
        => AssertNoForbiddenReferences(typeof(ManagedCliPipeline).Assembly, "OpenRevelare.Presentation*");

    [Fact]
    public void PresentationDependencies()
        => AssertNoForbiddenReferences(typeof(PresentationScene).Assembly,
            "OpenRevelare.Presentation.Win32", "OpenRevelare.Presentation.MacOS");

    private static void AssertNoForbiddenReferences(Assembly assembly, params string[] forbiddenLayers)
    {
        // The GUI project currently emits OpenRevelare.dll.
        string[] forbidden = ["OpenRevelare", "OpenRevelare.Gui", "Avalonia*", "SkiaSharp*", .. forbiddenLayers];
        var violations = assembly.GetReferencedAssemblies()
            .Where(reference => reference.Name is { } name && forbidden.Any(pattern => pattern.EndsWith('*')
                ? name.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
                : name.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
            .Select(reference => $"{assembly.GetName().Name} references {reference.Name}");

        Assert.Empty(violations);
    }
}
