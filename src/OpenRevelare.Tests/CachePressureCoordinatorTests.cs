using OpenRevelare.Application;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class CachePressureCoordinatorTests
{
    [Fact]
    public void Clear_all_invokes_the_registered_invalidation()
    {
        int clears = 0;
        var coordinator = new CachePressureCoordinator(() => clears++, UnexpectedCall,
            () => throw new InvalidOperationException("Unexpected memory probe."), UnexpectedCall);

        coordinator.ClearAll();

        Assert.Equal(1, clears);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(400, 500)]
    [InlineData(4L << 30, (4L << 30) + (512L << 20))]
    public void Headroom_adds_a_quarter_up_to_512_MiB(long estimated, long required) =>
        Assert.Equal(required, CachePressureCoordinator.RequiredExportHeadroom(estimated));

    [Theory]
    [InlineData(400, 500L, 1)]
    [InlineData(400, null, 1)]
    [InlineData(0, 0L, 0)]
    [InlineData(-1, 0L, 0)]
    public void Sufficient_unknown_or_unneeded_memory_skips_trim_and_reclaim(long estimated, long? free, int expectedProbes)
    {
        int probes = 0;
        var coordinator = new CachePressureCoordinator(UnexpectedCall, UnexpectedCall, () =>
        {
            probes++;
            return free;
        }, UnexpectedCall);

        coordinator.EnsureExportMemory(estimated, "Insufficient memory.");

        Assert.Equal(expectedProbes, probes);
    }

    [Theory]
    [InlineData(500L)]
    [InlineData(null)]
    public void Low_memory_trims_and_reclaims_before_rechecking(long? recovered)
    {
        var calls = new List<string>();
        var samples = new Queue<long?>([499, recovered]);
        var coordinator = RecordingCoordinator(calls, samples);

        coordinator.EnsureExportMemory(400, "Insufficient memory.");

        Assert.Equal(new[] { "probe", "trim", "reclaim", "probe" }, calls);
    }

    [Fact]
    public void Persistent_pressure_throws_the_supplied_message_after_reclaiming()
    {
        var calls = new List<string>();
        var coordinator = RecordingCoordinator(calls, new Queue<long?>([450, 499]));

        var error = Assert.Throws<InsufficientMemoryException>(() =>
            coordinator.EnsureExportMemory(400, "Export memory message."));

        Assert.Equal("Export memory message.", error.Message);
        Assert.Equal(new[] { "probe", "trim", "reclaim", "probe" }, calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(400)]
    public void Precancelled_request_skips_probing_and_reclaiming(long estimated)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var coordinator = new CachePressureCoordinator(UnexpectedCall, UnexpectedCall,
            () => throw new InvalidOperationException("Unexpected memory probe."), UnexpectedCall);

        var error = Assert.Throws<OperationCanceledException>(() =>
            coordinator.EnsureExportMemory(estimated, "Insufficient memory.", cts.Token));

        Assert.Equal(cts.Token, error.CancellationToken);
    }

    [Fact]
    public void Cancellation_during_reclaim_skips_the_second_probe()
    {
        using var cts = new CancellationTokenSource();
        var calls = new List<string>();
        var coordinator = RecordingCoordinator(calls, new Queue<long?>([499]), cts.Cancel);

        var error = Assert.Throws<OperationCanceledException>(() =>
            coordinator.EnsureExportMemory(400, "Insufficient memory.", cts.Token));

        Assert.Equal(cts.Token, error.CancellationToken);
        Assert.Equal(new[] { "probe", "trim", "reclaim" }, calls);
    }

    private static CachePressureCoordinator RecordingCoordinator(List<string> calls, Queue<long?> samples,
        Action? onReclaim = null) => new(UnexpectedCall, () => calls.Add("trim"), () =>
    {
        calls.Add("probe");
        return samples.Dequeue();
    }, () =>
    {
        calls.Add("reclaim");
        onReclaim?.Invoke();
    });

    private static void UnexpectedCall() => throw new InvalidOperationException("Unexpected cache or reclaim action.");
}
