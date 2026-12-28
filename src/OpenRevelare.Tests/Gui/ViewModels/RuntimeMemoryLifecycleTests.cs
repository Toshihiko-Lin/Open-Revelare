using System.Reflection;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class RuntimeMemoryLifecycleTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static FieldInfo Field(string name) => typeof(MainViewModel).GetField(name, Private)!;
    private static MethodInfo Method(string name) => typeof(MainViewModel).GetMethod(name, Private)!;

    private sealed class Corrector : IDeepWbCorrector, IDisposable
    {
        public int Disposals;
        public void Dispose() => Disposals++;
        public (ImageBuffer, ImageBuffer) CorrectOnce(ImageBuffer source) => (source, source);
    }

    [Fact]
    public void Low_memory_applies_to_live_decode_pools_before_any_parent_header_or_pixel_read()
    {
        var memory = RuntimeMemoryCoordinator.Shared;
        var previous = memory.Profile;
        try
        {
            using var vm = new MainViewModel();
            memory.ApplyProfile(MemoryProfile.LowMemory);
            Assert.Equal(1, ImageIo.PreviewWorkers);
            Assert.Equal(0, RawDecode.EffectiveSourceCacheCapacity);
            Assert.False(GpuAcceleration.MemoryGate!().AllowResidentFilm);
            Assert.True(memory.Limits.PreferBoundedExport);
            var parent = typeof(ImageIo).GetMethod("ParentFor", Private | BindingFlags.Static)!;
            Assert.Null(parent.Invoke(null, ["does-not-exist.tif", 1200, ColorPipelineVersion.ManagedV2,
                null, TiffInputAssumption.Linear]));
            memory.ApplyProfile(MemoryProfile.HighPerformance);
            Assert.True(GpuAcceleration.MemoryGate!().AllowResidentFilm);
            Assert.Equal(0, memory.CaptureSnapshot().Parent);
        }
        finally { memory.ApplyProfile(previous); }
    }

    [Fact]
    public async Task Full_slot_waiting_for_export_can_be_trimmed_without_waiting_for_the_decode()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.tif");
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var vm = new MainViewModel();
        SourceRevisionTests.WriteTiff(path, 90);
        var export = Task.Run(() => ImageIo.RunPhotoExport(default, () =>
        {
            entered.Set();
            return resume.Wait(TimeSpan.FromSeconds(10));
        }));
        Task<object?>? load = null;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            load = Task.Run(() => Method("LoadFullWorking").Invoke(vm, [path,
                ColorPipelineVersion.ManagedV2, TiffInputAssumption.Linear, null]));
            Assert.True(SpinWait.SpinUntil(() => Field("_pendingFull").GetValue(vm) is not null,
                TimeSpan.FromSeconds(5)));
            await Task.Run(() => ((IRuntimeMemoryParticipant)vm).TrimForPressure()).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(load.IsCompleted);
        }
        finally
        {
            resume.Set();
            try
            {
                Assert.True(await export);
                if (load is not null) Assert.IsType<WorkingFrame>(await load.WaitAsync(TimeSpan.FromSeconds(10)));
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public void Manual_release_preserves_edit_state_and_dispose_unregisters_and_closes_the_corrector()
    {
        var memory = RuntimeMemoryCoordinator.Shared;
        ImageIo.ClearParentDecode();
        int original = memory.ParticipantCount;
        using var vm = new MainViewModel();
        using var other = new MainViewModel();
        Assert.Equal(original + 2, memory.ParticipantCount);
        var corrector = new Corrector();
        Field("_deepWb").SetValue(vm, corrector);
        var preview = RawDecode.AdmitRawWorking(new ImageBuffer(32, 24), "current.dng", "test",
            RawDecode.FbddMode.Off, "preview");
        var cache = (PreviewCache)Field("_previews").GetValue(vm)!;
        cache.Put("current", preview, 32, 24);
        cache.Protect(["current", "old"], "current");
        cache.Put("old", preview.WithPixels(new ImageBuffer(100, 100)), 100, 100);
        Field("_previewWorking").SetValue(vm, preview);
        Field("_exposureEv").SetValue(vm, 0.75);
        var undo = Field("_undo").GetValue(vm);
        var calibration = Field("_rollCalibration").GetValue(vm);
        var result = memory.ReleaseRuntimeCaches();
        Assert.True(result.ReleasedEstimateBytes >= 120000);
        Assert.Null(cache.Get("old"));
        Assert.Same(preview, cache.Get("current")!.Working);
        Assert.Same(preview, Field("_previewWorking").GetValue(vm));
        Assert.Equal(.75, vm.ExposureEv);
        Assert.Same(undo, Field("_undo").GetValue(vm));
        Assert.Same(calibration, Field("_rollCalibration").GetValue(vm));
        Assert.Equal(0, corrector.Disposals);
        vm.Dispose();
        vm.Dispose();
        Assert.Equal(1, corrector.Disposals);
        Assert.Equal(original + 1, memory.ParticipantCount);
        other.Dispose();
        Assert.Equal(original, memory.ParticipantCount);
    }

    [Fact]
    public async Task Zoom_out_after_first_idle_timer_drops_both_slots()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.tif");
        try
        {
            SourceRevisionTests.WriteTiff(path, 125);
            using var vm = new MainViewModel();
            const ColorPipelineVersion version = ColorPipelineVersion.ManagedV2;
            const TiffInputAssumption assumption = TiffInputAssumption.Linear;
            var full = (WorkingFrame)Method("LoadFullWorking").Invoke(vm, [path, version, assumption, null])!;
            Method("RegionSliceFor").Invoke(vm, [path, (0, 0, 8, 6), 16, 12, version, assumption, full.Pixels.RawWhiteLevel]);
            vm.Patch = new(null!, null!, null!, 0, 0, 1, 1);
            Field("_patchDirty").SetValue(vm, true);
            Method("SchedulePatchCleanup").Invoke(vm, null);
            await Task.Delay(2000);
            Assert.False((bool)Field("_patchDirty").GetValue(vm)!);
            Assert.NotNull(Field("_regionSlot").GetValue(vm));
            Assert.Equal(16 * 12 * 12, ((IRuntimeMemoryParticipant)vm).Snapshot().FullAndRegion);
            vm.ClearSharpPatch();
            await Task.Delay(2000);
            Assert.Null(Field("_fullSlot").GetValue(vm));
            Assert.Null(Field("_regionSlot").GetValue(vm));
        }
        finally { File.Delete(path); }
    }
}
