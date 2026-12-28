using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class MemoryPreferencesTests
{
    [Fact]
    public void Old_settings_keep_their_values_and_default_to_auto()
    {
        var settings = JsonSerializer.Deserialize<Settings.Model>(
            """{"Theme":"light","GpuMode":"On","DecodeConcurrency":5,"CacheEnabled":false}""")!;
        Assert.Equal(MemoryProfile.Auto, settings.MemoryProfile);
        Assert.Equal(("light", GpuAccelerationMode.On, 5, false),
            (settings.Theme, settings.GpuMode, settings.DecodeConcurrency, settings.CacheEnabled));
    }

    [Theory]
    [InlineData("\"Auto\"", MemoryProfile.Auto)]
    [InlineData("\"LowMemory\"", MemoryProfile.LowMemory)]
    [InlineData("\"lowmemory\"", MemoryProfile.LowMemory)]
    [InlineData("\"HighPerformance\"", MemoryProfile.HighPerformance)]
    [InlineData("\"HIGHPERFORMANCE\"", MemoryProfile.HighPerformance)]
    [InlineData("0", MemoryProfile.Auto)]
    [InlineData("1", MemoryProfile.LowMemory)]
    [InlineData("2", MemoryProfile.HighPerformance)]
    [InlineData("null")]
    [InlineData("\"Ultra\"")]
    [InlineData("\"1\"")]
    [InlineData("\"Auto, LowMemory\"")]
    [InlineData("\"\\uD800\"")]
    [InlineData("99")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("123456789012345678901234")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"nested":[null,{"MemoryProfile":2}]}""")]
    [InlineData("""[{"other":[1,2]}]""")]
    public void Profile_tokens_round_trip_without_losing_adjacent_preferences(string token,
        MemoryProfile expected = MemoryProfile.Auto)
    {
        var settings = JsonSerializer.Deserialize<Settings.Model>(
            $$"""{"Theme":"light","MemoryProfile":{{token}},"DecodeConcurrency":7,"GpuMode":"On"}""")!;
        Assert.Equal(expected, settings.MemoryProfile);
        var json = JsonSerializer.Serialize(settings);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected.ToString(), document.RootElement.GetProperty("MemoryProfile").GetString());
        var again = JsonSerializer.Deserialize<Settings.Model>(json)!;
        Assert.Equal(("light", expected, 7, GpuAccelerationMode.On),
            (again.Theme, again.MemoryProfile, again.DecodeConcurrency, again.GpuMode));
    }

    [Fact]
    public void Undefined_profile_writes_the_canonical_auto_string()
    {
        var json = JsonSerializer.Serialize(new Settings.Model { MemoryProfile = (MemoryProfile)42 });
        using var document = JsonDocument.Parse(json);
        Assert.Equal("Auto", document.RootElement.GetProperty("MemoryProfile").GetString());
    }

    private static T Field<T>(PreferencesDialog dialog, string name) =>
        (T)typeof(PreferencesDialog).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;

    private static void Click(PreferencesDialog dialog, string key) =>
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Loc.T(key)))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class Pool : IRuntimeMemoryParticipant
    {
        public int Samples, Releases, Applies, Trims;
        public void ApplyLimits(MemoryLimits limits) => Applies++;
        public void TrimForPressure() => Trims++;
        public void ReleaseRuntimeCaches() => Releases++;
        public RuntimePoolSnapshot Snapshot()
        {
            Samples++;
            return new(Preview: Releases == 0 ? 123L << 20 : 0, InFlightDecodeCount: 2,
                InFlightDecodeBytes: 64L << 20, ActiveInUseCount: 1);
        }
    }

    // The headless application shares process settings and the coordinator across tests.
    private sealed class DialogScope : IDisposable
    {
        private static readonly FieldInfo Current = typeof(Settings).GetField("_current",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly Settings.Model _saved = Settings.Current;
        private readonly MemoryProfile _active = RuntimeMemoryCoordinator.Shared.Profile;
        private readonly string _language = Loc.Current;
        private PreferencesDialog? _dialog;
        public PreferencesDialog Dialog => _dialog ??= new PreferencesDialog(initialCategory: _category);
        private readonly int _category;

        public DialogScope(int category = PreferencesDialog.PerformanceCategory)
        {
            Current.SetValue(null, new Settings.Model { Language = "en" });
            Loc.Apply("en");
            RuntimeMemoryCoordinator.Shared.ApplyProfile(MemoryProfile.Auto);
            _category = category;
        }

        public void Dispose()
        {
            if (_dialog?.IsVisible == true) _dialog.Close();
            Current.SetValue(null, _saved);
            Settings.Save();
            RuntimeMemoryCoordinator.Shared.ApplyProfile(_active);
            Loc.Apply(_language);
        }
    }

    [AvaloniaFact]
    public void Performance_samples_read_only_and_release_is_immediate_even_if_cancelled()
    {
        using var scope = new DialogScope(0);
        var dialog = scope.Dialog;
        var memory = RuntimeMemoryCoordinator.Shared;
        var pool = new Pool();
        using var registration = memory.Register(pool);
        GpuAcceleration.ReleaseResources();
        var raw = RawDecode.SourceCacheStatistics();
        var timer = Field<DispatcherTimer>(dialog, "_memoryTimer");
        dialog.Show();
        Assert.False(timer.IsEnabled);
        Assert.Equal(0, pool.Samples);
        Field<ListBox>(dialog, "_category").SelectedIndex = PreferencesDialog.PerformanceCategory;
        Assert.True(timer.IsEnabled);
        Assert.Equal(TimeSpan.FromSeconds(1), timer.Interval);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
            t => t.IsEffectivelyVisible && t.Text == "Memory management");
        var note = Field<TextBlock>(dialog, "_memoryNote");
        Assert.Contains("Active profile Auto", note.Text);
        Assert.Contains("Available memory", note.Text);
        Assert.Contains("process working set", note.Text);
        Assert.Contains("Estimated managed heap", note.Text);
        Assert.Contains("pinned object heap", note.Text);
        var details = dialog.GetVisualDescendants().OfType<Expander>()
            .Single(e => Equals(e.Header, "Runtime cache details"));
        Assert.False(details.IsExpanded);
        details.IsExpanded = true;
        var breakdown = Assert.IsType<TextBlock>(details.Content);
        Assert.Contains(StorageBreakdown.FormatBytes(123L << 20), breakdown.Text);
        Assert.Contains("RAW source data", breakdown.Text);
        Assert.Contains("Decodes in progress 2", breakdown.Text);
        Assert.Contains("Estimated GPU compute cache", breakdown.Text);
        Assert.Equal((1, 1, 0, 0), (pool.Samples, pool.Applies, pool.Trims, pool.Releases));
        Assert.False(GpuAcceleration.IsSessionActive);
        Assert.Equal(raw, RawDecode.SourceCacheStatistics());

        Settings.Current.CacheDirectory = Path.Combine(TestDataIsolation.Root, Guid.NewGuid().ToString("N"));
        string dir = DngCache.ConfiguredDirectory(Settings.Current.CacheDirectory, false);
        Directory.CreateDirectory(dir);
        string diskCache = Path.Combine(dir, "keep.dng");
        File.WriteAllText(diskCache, "keep");
        Field<ComboBox>(dialog, "_memoryProfile").SelectedIndex = (int)MemoryProfile.LowMemory;
        Click(dialog, "立即释放运行时缓存");
        Assert.Equal((1, 0), (pool.Releases, pool.Trims));
        Assert.DoesNotContain(StorageBreakdown.FormatBytes(123L << 20), breakdown.Text);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
            t => t.IsEffectivelyVisible && t.Text?.StartsWith("Released cache references for ") == true);
        Assert.Equal("keep", File.ReadAllText(diskCache));
        Click(dialog, "取消");
        Assert.False(timer.IsEnabled);
        Assert.Equal(1, pool.Releases);
        Assert.Equal(MemoryProfile.Auto, Settings.Current.MemoryProfile);
        Assert.Equal(MemoryProfile.Auto, memory.Profile);
    }

    [AvaloniaFact]
    public async Task Language_rebuild_preserves_draft_and_only_one_visible_page_timer()
    {
        using var scope = new DialogScope();
        var dialog = scope.Dialog;
        var pool = new Pool();
        using var registration = RuntimeMemoryCoordinator.Shared.Register(pool);
        var timer = Field<DispatcherTimer>(dialog, "_memoryTimer");
        Assert.False(timer.IsEnabled);
        dialog.Show();
        Assert.True(timer.IsEnabled);
        Field<ComboBox>(dialog, "_concurrency").SelectedIndex = 8;
        Field<ComboBox>(dialog, "_memoryProfile").SelectedIndex = (int)MemoryProfile.LowMemory;
        Assert.StartsWith("Concurrent decode limit 1.", Field<TextBlock>(dialog, "_concurrencyNote").Text);
        Assert.Contains("Active profile Auto", Field<TextBlock>(dialog, "_memoryNote").Text);
        Field<ComboBox>(dialog, "_concurrency").SelectedIndex = 0;
        Assert.Contains("1 for previews or 1 at full size", Field<TextBlock>(dialog, "_concurrencyNote").Text);

        foreach (int language in new[] { 1, 2 })
        {
            var oldNote = Field<TextBlock>(dialog, "_memoryNote");
            Field<ComboBox>(dialog, "_language").SelectedIndex = language;
            Assert.NotSame(oldNote, Field<TextBlock>(dialog, "_memoryNote"));
            Assert.Contains(language == 1 ? "当前生效模式" : "Active profile", Field<TextBlock>(dialog, "_memoryNote").Text);
            Assert.Equal((int)MemoryProfile.LowMemory, Field<ComboBox>(dialog, "_memoryProfile").SelectedIndex);
            Assert.True(timer.IsEnabled);
        }
        var category = Field<ListBox>(dialog, "_category");
        category.SelectedIndex = 0;
        Assert.False(timer.IsEnabled);
        int samples = pool.Samples;
        Field<ComboBox>(dialog, "_language").SelectedIndex = 1;
        Assert.False(timer.IsEnabled);
        Assert.Equal(samples, pool.Samples);
        Field<ListBox>(dialog, "_category").SelectedIndex = PreferencesDialog.PerformanceCategory;
        Assert.True(timer.IsEnabled);
        Assert.Equal(samples + 1, pool.Samples);
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        timer.Tick += (_, _) => tick.TrySetResult();
        await tick.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(samples + 2, pool.Samples);
        Assert.Equal((1, 0, 0), (pool.Applies, pool.Trims, pool.Releases));
        Click(dialog, "取消");
        Assert.False(timer.IsEnabled);
        Assert.Equal("en", Loc.Current);
        Assert.Equal(MemoryProfile.Auto, Settings.Current.MemoryProfile);
        Assert.Equal(MemoryProfile.Auto, RuntimeMemoryCoordinator.Shared.Profile);
    }

    [AvaloniaFact]
    public void Save_applies_limits_and_reopens_with_the_persisted_profile()
    {
        using var scope = new DialogScope();
        var dialog = scope.Dialog;
        dialog.Show();
        Field<ComboBox>(dialog, "_memoryProfile").SelectedIndex = (int)MemoryProfile.LowMemory;
        Field<ComboBox>(dialog, "_concurrency").SelectedIndex = 8;
        Assert.Equal(MemoryProfile.Auto, RuntimeMemoryCoordinator.Shared.Profile);
        Click(dialog, "保存");
        Assert.False(Field<DispatcherTimer>(dialog, "_memoryTimer").IsEnabled);
        Assert.Equal(MemoryProfile.LowMemory, Settings.Current.MemoryProfile);
        Assert.Equal(MemoryProfile.LowMemory, RuntimeMemoryCoordinator.Shared.Profile);
        Assert.Equal(1, ImageIo.PreviewWorkers);
        var file = Path.Combine(Settings.ConfigDir, "settings.json");
        var saved = JsonSerializer.Deserialize<Settings.Model>(File.ReadAllText(file))!;
        Assert.Equal((MemoryProfile.LowMemory, 8), (saved.MemoryProfile, saved.DecodeConcurrency));

        var reopened = new PreferencesDialog(initialCategory: PreferencesDialog.PerformanceCategory);
        reopened.Show();
        try
        {
            Assert.Equal((int)MemoryProfile.LowMemory, Field<ComboBox>(reopened, "_memoryProfile").SelectedIndex);
            Assert.Contains("Active profile Low memory · Concurrent decode limit 1", Field<TextBlock>(reopened, "_memoryNote").Text);
            Assert.Contains("Previews use the CPU", Field<TextBlock>(reopened, "_memoryDetailsNote").Text);
            Field<ComboBox>(reopened, "_memoryProfile").SelectedIndex = (int)MemoryProfile.HighPerformance;
            int expected = Math.Min(Environment.ProcessorCount, RuntimeMemoryPolicy.Resolve(MemoryProfile.HighPerformance,
                RuntimeMemoryCoordinator.Shared.CaptureSnapshot().TotalBytes).DecodeConcurrencyCap);
            Assert.StartsWith($"Concurrent decode limit {expected}.", Field<TextBlock>(reopened, "_concurrencyNote").Text);
            Assert.Equal(MemoryProfile.LowMemory, RuntimeMemoryCoordinator.Shared.Profile);
        }
        finally { reopened.Close(); }
        Assert.False(Field<DispatcherTimer>(reopened, "_memoryTimer").IsEnabled);
    }

    [AvaloniaFact]
    public void Environment_and_unchanged_gpu_selections_preserve_calibration_and_explicit_on()
    {
        using var scope = new DialogScope(0);
        const string variable = "OPENREVELARE_GPU";
        string? original = Environment.GetEnvironmentVariable(variable);
        var mode = GpuAcceleration.Mode;
        var decisions = (Dictionary<string, GpuWorkloadMeasurement>)typeof(GpuAcceleration)
            .GetField("Decisions", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var saved = GpuAcceleration.Measurements();
        var marker = new GpuWorkloadMeasurement("preferences-test", 20, 10, true);
        try
        {
            void Save(string? environment, GpuAccelerationMode stored, GpuAccelerationMode runtime,
                int? selection, GpuAccelerationMode expectedStored, GpuAccelerationMode expectedRuntime)
            {
                Environment.SetEnvironmentVariable(variable, environment);
                Settings.Current.GpuMode = stored;
                GpuAcceleration.Mode = runtime;
                decisions.Add(marker.Workload, marker);
                var dialog = new PreferencesDialog(initialCategory: PreferencesDialog.PerformanceCategory);
                dialog.Show();
                try
                {
                    var gpu = Field<ComboBox>(dialog, "_gpu");
                    Assert.Equal(string.IsNullOrWhiteSpace(environment), gpu.IsEnabled);
                    if (!gpu.IsEnabled)
                        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                            t => t.IsEffectivelyVisible && t.Text == "Controlled by the environment");
                    if (selection.HasValue) gpu.SelectedIndex = selection.Value;
                    Click(dialog, "保存");
                    Assert.Equal(expectedStored, Settings.Current.GpuMode);
                    Assert.Equal(expectedRuntime, GpuAcceleration.Mode);
                    if (runtime == expectedRuntime) Assert.Contains(marker, GpuAcceleration.Measurements());
                    else Assert.Empty(GpuAcceleration.Measurements());
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }

            const GpuAccelerationMode auto = GpuAccelerationMode.Auto, off = GpuAccelerationMode.Off, on = GpuAccelerationMode.On;
            Save("off", on, off, 1, on, off);
            Save("on", off, on, 0, off, on);
            Save(null, on, on, null, on, on);
            Save(null, auto, auto, null, auto, auto);
            Save(null, off, off, null, off, off);
            Save(" ", on, on, 1, off, off);
            Save(null, off, auto, 0, auto, auto);
            Save(null, off, off, 0, auto, auto);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, original);
            GpuAcceleration.Mode = mode;
            foreach (var measurement in saved) decisions.Add(measurement.Workload, measurement);
        }
    }
}
