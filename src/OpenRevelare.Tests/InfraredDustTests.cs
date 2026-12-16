using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class InfraredDustTests
{
    [Fact]
    public void Cell_uses_rounded_edges_and_matches_full_detection_including_the_outside_fringe()
    {
        const int width = 241, height = 121;
        using var strip = new Strip(width, height, (x, y) => (x, y) switch
        {
            (10, 10) or (106, 44) or (156, 65) or (110, 20) or (146, 86) => 0,
            // The pixel just left of the cell needs the entire radius beyond it to
            // clear the absorption threshold. Only its fringe belongs to this cell.
            (80, 35) => 42598,
            (76, _) => 65535,
            _ => 51117,
        });
        var cell = InfraredDust.Detect(strip.Path, (.337, .173, .31, .54));
        Assert.Equal((75, 65), (cell.Width, cell.Height));
        Assert.Equal((81d / width, 21d / height, 75d / width, 65d / height), cell.Bounds);
        var expected = InfraredDust.Detect(strip.Path).EnumerateRuns()
            .Where(r => r.Y >= 21 && r.Y < 86 && r.End > 81 && r.Start < 156)
            .Select(r => new DustMask.Run(r.Y - 21, Math.Max(81, r.Start) - 81, Math.Min(156, r.End) - 81));
        Assert.Equal(expected, cell.EnumerateRuns());
        Assert.Contains(new DustMask.Run(14, 0, 1), cell.EnumerateRuns());
        Assert.Contains(new DustMask.Run(23, 24, 27), cell.EnumerateRuns());
        Assert.Equal(21, cell.PixelCount);
    }

    [Fact]
    public void Neighbour_with_over_four_million_anomalous_pixels_does_not_reject_a_clean_cell()
    {
        using var strip = new Strip(2304, 2048, (x, y) =>
            x < 2048 && (x + y) % 2 == 0 ? (ushort)0 : ushort.MaxValue);
        Assert.Throws<NotSupportedException>(() => InfraredDust.Detect(strip.Path));
        var cell = InfraredDust.Detect(strip.Path, (.9, .2, .1, .6));
        Assert.Equal(0, cell.PixelCount);
    }

    [Fact]
    public void Large_strip_support_and_detection_are_limited_by_the_cell_size()
    {
        using var strip = new Strip(12_000, 10_000);
        Assert.Equal(InfraredDust.Support.RegionTooLarge, InfraredDust.InspectSupport(strip.Path));
        Assert.False(InfraredDust.HasSupportedInfrared(strip.Path));
        Assert.Throws<NotSupportedException>(() => InfraredDust.Detect(strip.Path));
        var region = (.99, .99, .01, .01);
        Assert.Equal(InfraredDust.Support.Supported, InfraredDust.InspectSupport(strip.Path, region));
        Assert.True(InfraredDust.HasSupportedInfrared(strip.Path, region));
        var cell = InfraredDust.Detect(strip.Path, region);
        Assert.Equal((120, 100, 0), (cell.Width, cell.Height, cell.PixelCount));
    }

    // An uncompressed RGBI DNG with one scanline per strip. Uniform scans reuse the same
    // strip offset for every row so the 120 MP metadata test needs only a small fixture.
    private sealed class Strip : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.dng");

        public Strip(int width, int height, Func<int, int, ushort>? infrared = null)
        {
            using var writer = new BinaryWriter(File.Create(Path));
            int stride = width * 8, offsets = 256, counts = offsets + height * 4, data = counts + height * 4;
            writer.Write((ushort)0x4949);
            writer.Write((ushort)42);
            writer.Write(8);
            (ushort Tag, ushort Type, int Count, int Value)[] tags =
            [
                (256,4,1,width), (257,4,1,height), (258,3,4,200), (259,3,1,1),
                (262,3,1,34892), (273,4,height,offsets), (277,3,1,4), (278,4,1,1),
                (279,4,height,counts), (284,3,1,1), (305,2,8,208), (50706,1,4,257),
            ];
            writer.Write((ushort)tags.Length);
            foreach (var tag in tags)
            {
                writer.Write(tag.Tag);
                writer.Write(tag.Type);
                writer.Write(tag.Count);
                writer.Write(tag.Value);
            }
            writer.Write(0);
            writer.BaseStream.Position = 200;
            for (int c = 0; c < 4; c++) writer.Write((ushort)16);
            writer.Write("VueScan\0"u8);
            writer.BaseStream.Position = offsets;
            for (int y = 0; y < height; y++) writer.Write(data + (infrared is null ? 0 : y * stride));
            for (int y = 0; y < height; y++) writer.Write(stride);
            var row = new byte[stride];
            for (int y = 0; y < (infrared is null ? 1 : height); y++)
            {
                for (int x = 0; x < width; x++)
                    BitConverter.TryWriteBytes(row.AsSpan(x * 8 + 6), infrared?.Invoke(x, y) ?? ushort.MaxValue);
                writer.Write(row);
            }
        }

        public void Dispose() => File.Delete(Path);
    }

    [Fact]
    public void Smooth_shading_is_preserved_and_absorption_is_selected()
    {
        const int size = 80;
        var plane = Enumerable.Range(0, size * size).Select(i => .6f + i % size * .002f).ToArray();
        Assert.Equal(0, InfraredDust.Detect(plane, size, size).PixelCount);
        plane[40 * size + 40] = .1f;
        var mask = InfraredDust.Detect(plane, size, size);
        Assert.Equal(9, mask.PixelCount);
        Assert.Contains(mask.EnumerateRuns(), run => run.Y == 40 && run.Start == 39 && run.End == 42);
    }

    [Fact]
    public void Uniform_dark_plane_is_not_dust()
    {
        Assert.Equal(0, InfraredDust.Detect(new float[400], 20, 20).PixelCount);
    }

    [Fact]
    public void Cancelled_detection_stops()
    {
        using var ct = new CancellationTokenSource();
        ct.Cancel();
        Assert.Throws<OperationCanceledException>(() => InfraredDust.Detect(new float[400], 20, 20, ct.Token));
    }
}
