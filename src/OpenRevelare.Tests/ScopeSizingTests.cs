using System.Text.Json;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ScopeSizingTests
{
    [Theory]
    [InlineData(double.NaN, 420)]
    [InlineData(double.PositiveInfinity, 420)]
    [InlineData(0, 420)]
    [InlineData(-100, 420)]
    [InlineData(300, 112)]
    [InlineData(480.5, 220.5)]
    [InlineData(700, 420)]
    public void Workspace_reserves_inspector_space_within_scope_limits(double workspaceHeight, double expected)
        => Assert.Equal(expected, ScopeSizing.MaxHeightForWorkspace(workspaceHeight));

    [Theory]
    [InlineData(double.NaN, 0, 156)]
    [InlineData(double.NegativeInfinity, 390, 130)]
    [InlineData(0, 0, 156)]
    [InlineData(-1, 300, 112)]
    [InlineData(75, 700, 112)]
    [InlineData(200.6, 700, 201)]
    [InlineData(200.5, 700, 200)]
    [InlineData(420.8, 0, 420)]
    [InlineData(300, 480.5, 220.5)]
    public void Clamp_handles_invalid_heights_rounding_and_workspace_bounds(
        double height, double workspaceHeight, double expected)
        => Assert.Equal(expected, ScopeSizing.Clamp(height, workspaceHeight));

    [Theory]
    [InlineData(156, 0, false, 276)]
    [InlineData(215, 0, false, 276)]
    [InlineData(216, 0, true, 156)]
    [InlineData(276, 0, true, 156)]
    [InlineData(156, 490, false, 230)]
    [InlineData(230, 400, true, 140)]
    public void Toggle_uses_the_expanded_threshold_and_workspace_limit(
        double height, double workspaceHeight, bool expanded, double expected)
    {
        Assert.Equal(expanded, ScopeSizing.IsExpanded(height));
        Assert.Equal(expected, ScopeSizing.Toggle(height, workspaceHeight));
    }

    [Fact]
    public void Settings_default_scope_height_for_existing_files_and_round_trip_a_preference()
    {
        var settings = JsonSerializer.Deserialize<Settings.Model>("{}")!;
        Assert.Equal(156, settings.ScopeHeight);

        settings.ScopeHeight = 333;
        var reloaded = JsonSerializer.Deserialize<Settings.Model>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(333, reloaded.ScopeHeight);
    }
}
