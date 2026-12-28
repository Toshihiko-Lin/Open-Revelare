using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ParentDecodeCacheTests
{
    private static readonly ParentDecodeCache.Key Key = new(new("strip.tif", 20, 10, 1, "tiff"),
        ColorPipelineVersion.ManagedV2, TiffInputAssumption.Linear, RawDecode.RawBackend.Auto, RawDecode.FbddMode.Off, 1200);

    private static ParentDecodeCache.Parent Decode()
    {
        var image = new ImageBuffer(40, 20);
        Array.Fill(image.Data, .3f);
        return new(RawDecode.AdmitRawWorking(image, "strip.tif", "test", RawDecode.FbddMode.Off, "test"), 80, 40);
    }

    [Fact]
    public void One_slot_honours_stamp_path_settings_and_clear_and_never_exposes_mutable_parent_pixels()
    {
        var cache = new ParentDecodeCache(available: () => long.MaxValue);
        ParentDecodeCache.Parent Read(ParentDecodeCache.Key key) => cache.GetOrDecode(key, 9600, Decode)!;
        var parent = Read(Key);
        Assert.Same(parent, Read(Key));
        Assert.NotSame(parent.Frame.Pixels, parent.Slice((0, 0, 1, 1), 0).Working.Pixels);
        var (slice, region) = parent.Slice((.5, 0, .5, 1), 0);
        Assert.Equal((40, 40), (region.Pixels.Width, region.Pixels.Height));
        slice.Pixels.Data[0] = 1;
        Assert.Equal(.3f, parent.Slice((.5, 0, .5, 1), 0).Working.Pixels.Data[0]);
        foreach (var key in new[] { Key with { Stamp = Key.Stamp with { ModifiedTicks = 11 } },
            Key with { Stamp = Key.Stamp with { Path = "sibling" } }, Key with { MaxEdge = 0 },
            Key with { Version = ColorPipelineVersion.LegacyV1 }, Key with { Assumption = TiffInputAssumption.Srgb },
            Key with { Backend = RawDecode.RawBackend.LibRaw }, Key with { Fbdd = RawDecode.FbddMode.Full } })
        {
            var hit = Read(Key);
            Assert.NotSame(hit, Read(key));
            Assert.NotSame(hit, Read(Key));
        }
        parent = Read(Key);
        cache.Clear();
        Assert.NotSame(parent, Read(Key));
    }

    [Fact]
    public void Budget_is_checked_before_decode_and_against_actual_storage()
    {
        var cache = new ParentDecodeCache(9599, () => long.MaxValue);
        Assert.Null(cache.GetOrDecode(Key, 9600, () => throw new Exception()));
        Assert.Null(cache.GetOrDecode(Key, 100, Decode));
        cache.ApplyLimit(9600);
        Assert.NotNull(cache.GetOrDecode(Key, 9600, Decode));
        Assert.Equal(9600, cache.Snapshot().ResidentBytes);
        cache.ApplyLimit(0);
        Assert.Equal(0, cache.Snapshot().ResidentBytes);
        Assert.Null(cache.GetOrDecode(Key, 1, () => throw new Exception("Disabled parent decoded")));
        var tight = new ParentDecodeCache(available: () => 1);
        Assert.Null(tight.GetOrDecode(Key, 100, () => throw new Exception()));
    }

    [Fact]
    public void Pretrim_keeps_a_running_factory_joinable_and_drops_an_idle_parent()
    {
        var cache = new ParentDecodeCache(available: () => long.MaxValue);
        var result = cache.GetOrDecode(Key, 9600, () =>
        {
            cache.TrimForPressure();
            Assert.Equal((0L, true), cache.Snapshot());
            return Decode();
        });
        Assert.Same(result, cache.GetOrDecode(Key, 9600, () => throw new Exception()));
        cache.TrimForPressure();
        Assert.Equal((0L, false), cache.Snapshot());
    }

    [Fact]
    public async Task Concurrent_siblings_join_one_decode_and_failures_can_be_retried()
    {
        var cache = new ParentDecodeCache(available: () => long.MaxValue);
        Assert.Throws<IOException>(() => cache.GetOrDecode(Key, 9600, () => throw new IOException()));
        int calls = 0;
        var hits = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            cache.GetOrDecode(Key, 9600, () => { Interlocked.Increment(ref calls); return Decode(); }))));
        Assert.Equal(1, calls);
        Assert.All(hits, hit => Assert.Same(hits[0], hit));
    }
}
