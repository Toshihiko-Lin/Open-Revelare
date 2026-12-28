using OpenRevelare.Application;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class RuntimeMemoryCoordinatorTests
{
    private const long GiB = 1L << 30;

    private sealed class Pool : IRuntimeMemoryParticipant
    {
        internal int Applies, Trims;
        internal long Bytes = 100;
        internal Action? OnTrim;
        internal MemoryLimits? Limits;
        public void ApplyLimits(MemoryLimits limits) { Applies++; Limits = limits; }
        public void TrimForPressure() { Interlocked.Increment(ref Trims); OnTrim?.Invoke(); Bytes = 10; }
        public RuntimePoolSnapshot Snapshot() => new(Preview: Bytes, ActiveInUseCount: 1);
    }

    [Fact]
    public void Pressure_requires_five_seconds_at_each_recovery_threshold()
    {
        long? free = 2 * GiB;
        long now = 0;
        var memory = new RuntimeMemoryCoordinator(() => free, () => 32 * GiB, () => now);
        var pool = new Pool();
        using var registration = memory.Register(pool);
        Assert.Equal(MemoryPressureLevel.Normal, memory.SamplePressure());
        free--;
        Assert.Equal(MemoryPressureLevel.Moderate, memory.SamplePressure());
        Assert.Equal(384L << 20, memory.Limits.PreviewBytes);
        Assert.False(memory.Limits.AllowGpuResident);
        free = GiB;
        Assert.Equal(MemoryPressureLevel.Moderate, memory.SamplePressure());
        free--;
        Assert.Equal(MemoryPressureLevel.Critical, memory.SamplePressure());
        Assert.Equal(0, memory.Limits.RawSourceBytes);
        free = null;
        Assert.Equal(MemoryPressureLevel.Critical, memory.SamplePressure());
        Assert.Equal(1, pool.Trims);
        free = 3 * GiB / 2;
        memory.SamplePressure();
        now = 4999;
        Assert.Equal(MemoryPressureLevel.Critical, memory.SamplePressure());
        now++;
        Assert.Equal(MemoryPressureLevel.Moderate, memory.SamplePressure());
        free = 5 * GiB / 2;
        memory.SamplePressure();
        now += 4999;
        free--;
        Assert.Equal(MemoryPressureLevel.Moderate, memory.SamplePressure());
        free++;
        memory.SamplePressure();
        now += 4999;
        Assert.Equal(MemoryPressureLevel.Moderate, memory.SamplePressure());
        now++;
        Assert.Equal(MemoryPressureLevel.Normal, memory.SamplePressure());
        Assert.True(memory.Limits.AllowGpuResident);
    }

    [Fact]
    public void Registration_snapshot_and_release_are_independent_of_pressure_sampling()
    {
        int reclaimed = 0;
        var memory = new RuntimeMemoryCoordinator(() => 10, () => 16 * GiB, reclaimMemory: () => reclaimed++);
        var first = new Pool();
        var second = new Pool();
        using var a = memory.Register(first);
        using var b = memory.Register(second);
        Assert.Equal(200, memory.CaptureSnapshot().Preview);
        Assert.Equal(MemoryPressureLevel.Normal, memory.CaptureSnapshot().Pressure);
        Assert.Equal((1, 0, 0), (first.Applies, first.Trims, reclaimed));
        memory.ApplyProfile(MemoryProfile.LowMemory);
        Assert.Equal(memory.Limits, second.Limits);
        Assert.Equal(0, first.Limits!.ParentBytes);
        b.Dispose();
        memory.ApplyProfile(MemoryProfile.HighPerformance);
        Assert.Equal(2, second.Applies);
        Assert.Equal(new MemoryReleaseResult(90, 1, 10), memory.ReleaseRuntimeCaches());
        Assert.Equal((1, 0, 1), (first.Trims, second.Trims, reclaimed));
        Assert.Equal(10, memory.CaptureSnapshot().Preview);
        a.Dispose();
        Assert.Equal(0, memory.ParticipantCount);
    }

    [Fact]
    public async Task Concurrent_pretrim_visits_each_pool_once_and_allows_snapshot_during_callback()
    {
        var memory = new RuntimeMemoryCoordinator();
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var pool = new Pool { OnTrim = () => { entered.Set(); Assert.True(resume.Wait(TimeSpan.FromSeconds(5))); } };
        using var registration = memory.Register(pool);
        var first = Task.Run(() => memory.PreLargeDecodeTrim(GiB, 2 * GiB));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            memory.PreLargeDecodeTrim(GiB, 2 * GiB);
            Assert.Equal(100, memory.CaptureSnapshot().Preview);
        }
        finally { resume.Set(); }
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, pool.Trims);
    }
}
