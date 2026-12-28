using OpenRevelare.Application;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class DecodeSchedulerTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private static MemoryLimits TestLimits() => RuntimeMemoryPolicy.Resolve(MemoryProfile.HighPerformance, 32L << 30);
    private const long Slot = DecodeScheduler.PreviewSlotBytes;
    private const long Reserve = DecodeScheduler.ReserveBytes;

    [Fact]
    public void Oversized_first_decode_retries_once_outside_lock_and_fails_before_allocating()
    {
        int trims = 0, collections = 0;
        DecodeScheduler scheduler = null!;
        void CheckUnlocked()
        {
            var snapshot = StartWorker(() => scheduler.Snapshot());
            BlockUntil(snapshot);
        }
        scheduler = new DecodeScheduler(availableMemoryBytes: () => 6L << 30,
            preTrim: _ => { trims++; CheckUnlocked(); }, reclaimMemory: () => { collections++; CheckUnlocked(); });
        var error = Assert.Throws<InsufficientMemoryException>(() =>
            scheduler.RunDecode<int>(10L << 30, () => throw new InvalidOperationException()));
        Assert.Contains("MiB", error.Message);
        Assert.Equal((1, 1), (trims, collections));
        Assert.Equal((0, 0L), scheduler.Snapshot());
    }

    [Fact]
    public void Small_first_request_can_proceed_serially_and_large_request_can_recover()
    {
        long free = 256L << 20;
        int trims = 0;
        var scheduler = new DecodeScheduler(availableMemoryBytes: () => free,
            preTrim: _ => trims++, reclaimMemory: () => free = 8L << 30);
        Assert.Equal(42, scheduler.RunDecode(Slot, () => 42));
        Assert.Equal(256L << 20, free);
        Assert.Equal(43, scheduler.RunDecode(1L << 30, () => 43));
        Assert.Equal(2, trims);
    }

    [Fact]
    public async Task Cancelled_preparation_wakes_exclusive_export_and_queued_workers()
    {
        using var cts = new CancellationTokenSource();
        var entered = Signal();
        var resume = Signal();
        var scheduler = new DecodeScheduler(availableMemoryBytes: () => 8L << 30,
            preTrim: _ => { entered.SetResult(); BlockUntil(resume.Task); });
        var decode = StartWorker(() => scheduler.RunDecode(1L << 30, () => 0, cts.Token));
        await entered.Task.WaitAsync(TestTimeout);
        try
        {
            var export = await StartWaiting(() => scheduler.RunExclusiveExport(default, () => 1));
            var worker = await StartWaiting(() => scheduler.RunDecode(Slot, () => 2));
            cts.Cancel();
            resume.SetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => decode.WaitAsync(TestTimeout));
            Assert.Equal(1, await export.WaitAsync(TestTimeout));
            Assert.Equal(2, await worker.WaitAsync(TestTimeout));
        }
        finally { resume.TrySetResult(); }
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(8, 2)]
    public async Task Decode_admission_obeys_both_the_manual_limit_and_memory_budget(int manualLimit, int budgetSlots)
    {
        var scheduler = SchedulerWithBudget(manualLimit, budgetSlots);
        var firstEntered = Signal();
        var secondEntered = Signal();
        var releaseFirst = Signal();
        var releaseSecond = Signal();

        Task first = StartWorker(() => HoldDecode(scheduler, firstEntered, releaseFirst));
        try
        {
            await firstEntered.Task.WaitAsync(TestTimeout);
            Task second = StartWorker(() => HoldDecode(scheduler, secondEntered, releaseSecond));
            await secondEntered.Task.WaitAsync(TestTimeout);

            Task<int> third = await StartWaiting(() => scheduler.RunDecode(Slot, () => 3));
            releaseFirst.SetResult();
            Assert.Equal(3, await third.WaitAsync(TestTimeout));
            Assert.False(second.IsCompleted);

            releaseSecond.SetResult();
            await Task.WhenAll(first, second).WaitAsync(TestTimeout);
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
        }
    }

    [Fact]
    public async Task Fresh_headroom_and_runtime_cap_both_constrain_an_active_wave()
    {
        long free = Reserve + 4 * Slot;
        var limits = TestLimits();
        var scheduler = new DecodeScheduler(() => 8, () => Interlocked.Read(ref free),
            processorCount: 8, policyProvider: () => Volatile.Read(ref limits), waitSliceMs: 10);
        var entered = Signal();
        var release = Signal();
        var first = StartWorker(() => HoldDecode(scheduler, entered, release));
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            Interlocked.Exchange(ref free, Reserve + Slot - 1);
            var second = await StartWaiting(() => scheduler.RunDecode(Slot, () => 2));
            Volatile.Write(ref limits, RuntimeMemoryPolicy.Resolve(MemoryProfile.LowMemory, 8L << 30));
            Interlocked.Exchange(ref free, Reserve + 4 * Slot);
            Assert.Equal(1, scheduler.PreviewWorkers);
            var third = await StartWaiting(() => scheduler.RunDecode(Slot, () => 3));
            Assert.False(second.IsCompleted);
            Volatile.Write(ref limits, TestLimits());
            Assert.Equal(2, await second.WaitAsync(TestTimeout));
            Assert.Equal(3, await third.WaitAsync(TestTimeout));
        }
        finally { release.TrySetResult(); await first.WaitAsync(TestTimeout); }
    }

    [Fact]
    public async Task Active_wave_cannot_grow_its_budget_until_all_decodes_finish()
    {
        long free = Reserve + Slot;
        long time = 0;
        var scheduler = new DecodeScheduler(() => 4, () => Interlocked.Read(ref free),
            clockMs: () => Interlocked.Read(ref time), policyProvider: TestLimits);
        var entered = Signal();
        var release = Signal();
        Task first = StartWorker(() => HoldDecode(scheduler, entered, release));
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            Interlocked.Exchange(ref free, Reserve + 3 * Slot);
            Interlocked.Add(ref time, DecodeScheduler.LimitRefreshMs);
            var secondEntered = Signal();
            var releaseSecond = Signal();
            Task<int> second = await StartWaiting(() => HoldDecode(scheduler, secondEntered, releaseSecond));
            try
            {
                Assert.False(secondEntered.Task.IsCompleted);
                release.SetResult();
                await secondEntered.Task.WaitAsync(TestTimeout);
                Task<int> third = StartWorker(() => scheduler.RunDecode(Slot, () => 3));
                Assert.Equal(3, await third.WaitAsync(TestTimeout));
            }
            finally { releaseSecond.TrySetResult(); }

            await Task.WhenAll(first, second).WaitAsync(TestTimeout);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task Export_drains_decodes_and_owns_nested_decodes_across_a_continuation()
    {
        var scheduler = SchedulerWithBudget(4, 4);
        var otherScheduler = SchedulerWithBudget(4, 4);
        var firstEntered = Signal();
        var releaseFirst = Signal();
        var exportEntered = Signal();
        var releaseExport = Signal();

        Task first = StartWorker(() => HoldDecode(scheduler, firstEntered, releaseFirst));
        try
        {
            await firstEntered.Task.WaitAsync(TestTimeout);
            Task<int> export = await StartWaiting(() => scheduler.RunExclusiveExport(default, () =>
            {
                Assert.True(scheduler.OwnsExport);
                Assert.False(otherScheduler.OwnsExport);
                Assert.Equal(1, scheduler.RunDecode(Slot, () => 1));
                BlockUntil(DecodeAfterYield(scheduler));
                exportEntered.SetResult();
                BlockUntil(releaseExport.Task);
                return 2;
            }));
            Assert.False(exportEntered.Task.IsCompleted);
            Task<int> queued = await StartWaiting(() => scheduler.RunDecode(Slot, () => 3));

            releaseFirst.SetResult();
            await exportEntered.Task.WaitAsync(TestTimeout);
            Assert.False(scheduler.OwnsExport);
            Assert.False(queued.IsCompleted);
            Assert.Equal(4, otherScheduler.RunExclusiveExport(default, () =>
            {
                Assert.True(otherScheduler.OwnsExport);
                Assert.False(scheduler.OwnsExport);
                return 4;
            }));

            releaseExport.SetResult();
            Assert.Equal(2, await export.WaitAsync(TestTimeout));
            Assert.Equal(3, await queued.WaitAsync(TestTimeout));
            await first.WaitAsync(TestTimeout);
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseExport.TrySetResult();
        }
    }

    [Fact]
    public async Task A_captured_context_loses_ownership_when_its_export_ends()
    {
        var scheduler = SchedulerWithBudget(4, 4);
        var readOwnership = Signal();
        Task<bool>? captured = null;

        scheduler.RunExclusiveExport(default, () =>
        {
            captured = Task.Run(async () =>
            {
                await readOwnership.Task;
                return scheduler.OwnsExport;
            });
            return 0;
        });

        readOwnership.SetResult();
        Assert.False(await captured!.WaitAsync(TestTimeout));
        Assert.False(scheduler.OwnsExport);
    }

    [Fact]
    public async Task Cancelling_a_waiting_export_wakes_decodes_while_an_earlier_decode_is_still_running()
    {
        var scheduler = SchedulerWithBudget(4, 4, waitSliceMs: Timeout.Infinite);
        using var cts = new CancellationTokenSource();
        var entered = Signal();
        var release = Signal();
        Task first = StartWorker(() => HoldDecode(scheduler, entered, release));
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            Task<int> export = await StartWaiting(() => scheduler.RunExclusiveExport<int>(cts.Token,
                () => throw new InvalidOperationException("Cancelled export ran.")));
            Task<int> queued = await StartWaiting(() => scheduler.RunDecode(Slot, () => 42));

            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.WaitAsync(TestTimeout));
            Assert.Equal(42, await queued.WaitAsync(TestTimeout));
            Assert.False(first.IsCompleted);
        }
        finally
        {
            cts.Cancel();
            release.TrySetResult();
            await first.WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Cancelling_a_waiting_decode_preserves_the_occupied_count_and_bytes()
    {
        var scheduler = SchedulerWithBudget(2, 2);
        using var cts = new CancellationTokenSource();
        var entered = Signal();
        var release = Signal();
        Task first = StartWorker(() => HoldDecode(scheduler, entered, release));
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            Task<int> waiting = await StartWaiting(() => scheduler.RunDecode<int>(2 * Slot,
                () => throw new InvalidOperationException("Cancelled decode ran."), cts.Token));

            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TestTimeout));
            Task<int> fitting = StartWorker(() => scheduler.RunDecode(Slot, () => 42));
            Assert.Equal(42, await fitting.WaitAsync(TestTimeout));
            Assert.False(first.IsCompleted);
        }
        finally
        {
            cts.Cancel();
            release.TrySetResult();
            await first.WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public void Decode_rechecks_cancellation_before_charging_an_available_slot()
    {
        using var cts = new CancellationTokenSource();
        var scheduler = new DecodeScheduler(availableMemoryBytes: () =>
        {
            cts.Cancel();
            return Reserve + Slot;
        });

        Assert.Throws<OperationCanceledException>(() => scheduler.RunDecode(Slot, () => 1, cts.Token));
        Assert.Equal(2, scheduler.RunDecode(Slot, () => 2));
    }

    [Fact]
    public void Automatic_concurrency_reports_the_available_memory_sample_and_caps_workers()
    {
        long free = Reserve + 3 * DecodeScheduler.FullSlotBytes;
        var scheduler = new DecodeScheduler(availableMemoryBytes: () => free, processorCount: 4, policyProvider: TestLimits);

        Assert.Equal((4, 3, (long?)free), scheduler.AutoConcurrencyInfo());
        Assert.Equal(2, scheduler.PreviewWorkers);
    }

    [Theory]
    [InlineData(8, 8, 2, 1)]
    [InlineData(12, 8, 4, 2)]
    [InlineData(24, 8, 6, 3)]
    [InlineData(32, 2, 2, 2)]
    public void Automatic_concurrency_falls_back_to_total_memory(int totalGiB, int cores, int preview, int full)
    {
        var scheduler = new DecodeScheduler(() => 20, () => null,
            () => (long)totalGiB << 30, processorCount: cores);

        Assert.Equal((preview, full, (long?)null), scheduler.AutoConcurrencyInfo());
        Assert.Equal(Math.Min(cores, RuntimeMemoryPolicy.Resolve(MemoryProfile.Auto, (long)totalGiB << 30).DecodeConcurrencyCap), scheduler.PreviewWorkers);
    }

    private static DecodeScheduler SchedulerWithBudget(int manualLimit, int budgetSlots, int waitSliceMs = 250) =>
        new(() => manualLimit, () => Reserve + budgetSlots * Slot, clockMs: () => 0,
            processorCount: 8, waitSliceMs: waitSliceMs, exportWaitSliceMs: 20, policyProvider: TestLimits);

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task<T> StartWorker<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static async Task<Task<T>> StartWaiting<T>(Func<T> work)
    {
        var started = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<T> worker = StartWorker(() =>
        {
            started.SetResult(Thread.CurrentThread);
            return work();
        });
        Thread thread = await started.Task.WaitAsync(TestTimeout);
        // Observe a blocked worker before releasing another worker or cancelling.
        // Callers with a blocking callback also check that the callback hasn't entered.
        Assert.True(SpinWait.SpinUntil(() => worker.IsCompleted ||
            (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TestTimeout));
        Assert.False(worker.IsCompleted);
        return worker;
    }

    private static int HoldDecode(DecodeScheduler scheduler, TaskCompletionSource entered, TaskCompletionSource release) =>
        scheduler.RunDecode(Slot, () =>
        {
            entered.SetResult();
            BlockUntil(release.Task);
            return 1;
        });

    private static void BlockUntil(Task task) => task.WaitAsync(TestTimeout).GetAwaiter().GetResult();

    private static async Task DecodeAfterYield(DecodeScheduler scheduler)
    {
        await Task.Yield();
        Assert.True(scheduler.OwnsExport);
        Assert.Equal(2, scheduler.RunDecode(Slot, () => 2));
    }
}
