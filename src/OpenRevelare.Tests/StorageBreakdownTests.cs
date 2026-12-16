using OpenRevelare.Gui.Services;
using Xunit;
using Kind = OpenRevelare.Gui.Services.StorageSegmentKind;

namespace OpenRevelare.Tests;

public sealed class StorageBreakdownTests
{
    [Fact]
    public void WholeDriveIncludesOtherUsageAndAvailableSpace()
    {
        StoragePathEntry[] entries =
        [
            new(Kind.DngCache, "dng", 100),
            new(Kind.SheetCache, "sheets", 20),
            new(Kind.DustTraining, "samples", 10),
            new(Kind.AiModels, "model", 5),
            new(Kind.TempWorkspace, "temp", 15),
        ];
        var bar = Assert.Single(StorageBreakdown.BuildDriveBars(entries, _ => new("C:", "C:", 1000, 300),
            minVisibleFraction: 0));

        Assert.Equal(1000, bar.TotalBytes);
        Assert.Equal(300, bar.AvailableFreeBytes);
        Assert.Equal(150, bar.AppBytes);
        Assert.Equal(new[] { Kind.OtherUsed, Kind.DngCache, Kind.SheetCache, Kind.DustTraining, Kind.AiModels, Kind.TempWorkspace, Kind.FreeSpace },
            bar.Segments.Select(segment => segment.Kind));
        Assert.Equal(new long[] { 550, 100, 20, 10, 5, 15, 300 }, bar.Segments.Select(segment => segment.Bytes));
        foreach (var segment in bar.Segments)
        {
            Assert.Equal(segment.Bytes / 1000.0, segment.ExactFraction, 12);
            Assert.Equal(segment.ExactFraction, segment.DisplayFraction, 12);
        }
        Assert.Equal(1, bar.Segments.Sum(segment => segment.DisplayFraction), 12);
    }

    [Theory]
    [InlineData(-10, 0, 80)]
    [InlineData(110, 100, 0)]
    public void AvailableSpaceIsClampedToDriveCapacity(long reportedFree, long clampedFree, long otherUsed)
    {
        var bar = Assert.Single(StorageBreakdown.BuildDriveBars([new(Kind.DngCache, "cache", 20)],
            _ => new("D:", "D:", 100, reportedFree)));

        Assert.Equal(clampedFree, bar.AvailableFreeBytes);
        Assert.Equal(clampedFree, Segment(bar, Kind.FreeSpace).Bytes);
        Assert.Equal(otherUsed, Segment(bar, Kind.OtherUsed).Bytes);
        Assert.Equal(1, bar.Segments.Sum(segment => segment.ExactFraction), 12);
    }

    [Fact]
    public void AppBytesExceedingReportedUsageDoNotProduceNegativeOtherUsage()
    {
        var bar = Assert.Single(StorageBreakdown.BuildDriveBars([new(Kind.DngCache, "cache", 30)],
            _ => new("D:", "D:", 100, 90)));

        Assert.Equal(0, Segment(bar, Kind.OtherUsed).Bytes);
        Assert.Equal(30, bar.AppBytes);
        Assert.Equal(90, bar.AvailableFreeBytes);
        Assert.Equal(0.25, Segment(bar, Kind.DngCache).ExactFraction, 12);
        Assert.Equal(0.75, Segment(bar, Kind.FreeSpace).ExactFraction, 12);
        Assert.Equal(1, bar.Segments.Sum(segment => segment.DisplayFraction), 12);
    }

    [Theory]
    [InlineData(0.014, 0.014)]
    [InlineData(0.90, 0.125)]
    public void TinySegmentsOnATerabyteDriveGetVisibleWidthsAndKeepTheirExactPercentages(
        double requestedFloor, double effectiveFloor)
    {
        const long total = 1L << 40;
        const long cache = 300L << 20;
        const long free = 600L << 30;
        var bar = Assert.Single(StorageBreakdown.BuildDriveBars([new(Kind.DngCache, "cache", cache), new(Kind.SheetCache, "sheets", 10)],
            _ => new("C:", "C:", total, free), requestedFloor));

        Assert.Equal((double)cache / total, Segment(bar, Kind.DngCache).ExactFraction, 12);
        Assert.Equal((double)free / total, Segment(bar, Kind.FreeSpace).ExactFraction, 12);
        Assert.Equal(effectiveFloor, Segment(bar, Kind.DngCache).DisplayFraction, 12);
        Assert.Equal(effectiveFloor, Segment(bar, Kind.SheetCache).DisplayFraction, 12);
        Assert.Equal(0, Segment(bar, Kind.DustTraining).DisplayFraction);
        Assert.Equal(1, bar.Segments.Sum(segment => segment.DisplayFraction), 12);
        var other = Segment(bar, Kind.OtherUsed);
        var available = Segment(bar, Kind.FreeSpace);
        Assert.Equal((double)other.Bytes / available.Bytes, other.DisplayFraction / available.DisplayFraction, 12);
    }

    [Fact]
    public void GroupsCategoriesOnEachDriveAndPutsTheWorkspaceDriveFirst()
    {
        StoragePathEntry[] entries =
        [
            new(Kind.DngCache, @"E:\roll-one\.revelare-cache", 300),
            new(Kind.DngCache, @"E:\roll-two\.revelare-cache", 200),
            new(Kind.AiModels, @"D:\portable\models\net_awb.onnx", 50),
            new(Kind.SheetCache, @"D:\sheets", 100),
            new(Kind.DustTraining, @"D:\samples", 0),
            new(Kind.AiModels, @"C:\data\components", 50),
            new(Kind.TempWorkspace, @"C:\temp", 25),
        ];

        var bars = StorageBreakdown.BuildDriveBars(entries, path => new(path[..2], path[..2], 1000, 200));

        Assert.Equal(new[] { "C:", "D:", "E:" }, bars.Select(bar => bar.DisplayName));
        Assert.Equal(new long[] { 75, 150, 500 }, bars.Select(bar => bar.AppBytes));
        Assert.Equal(50, Segment(bars[1], Kind.AiModels).Bytes);
        Assert.Equal(500, Segment(bars[2], Kind.DngCache).Bytes);
        Assert.Equal(300, Segment(bars[2], Kind.OtherUsed).Bytes);
    }

    [Fact]
    public void LargestFootprintIsPrimaryWhenTheWorkspaceIsAbsent()
    {
        var bars = StorageBreakdown.BuildDriveBars([new(Kind.DngCache, "E:", 200), new(Kind.DngCache, "C:", 100),
            new(Kind.DngCache, "D:", 150)], path => new(path, path, 1000, 200));

        Assert.Equal(new[] { "E:", "C:", "D:" }, bars.Select(bar => bar.VolumeKey));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnavailableVolumesShowOnlyProportionalAppUsage(bool reportsZeroCapacity)
    {
        string root = OperatingSystem.IsWindows() ? @"\\server\share\" : "/";
        var bar = Assert.Single(StorageBreakdown.BuildDriveBars(
            [new(Kind.DngCache, Path.Combine(root, "cache"), 999), new(Kind.AiModels, Path.Combine(root, "model"), 1),
             new(Kind.SheetCache, Path.Combine(root, "sheets"), 0)],
            _ => reportsZeroCapacity ? new(root, root, 0, 0) : null));

        Assert.Null(bar.TotalBytes);
        Assert.Null(bar.AvailableFreeBytes);
        Assert.Equal(1000, bar.AppBytes);
        Assert.Collection(bar.Segments, segment => Assert.Equal(new(Kind.DngCache, 999, 0.999, 0.999), segment),
            segment => Assert.Equal(new(Kind.AiModels, 1, 0.001, 0.001), segment));
    }

    [Fact]
    public void FollowSourceCacheReportsEachRememberedDirectorySeparately()
    {
        string root = Directory.CreateTempSubdirectory("revelare-dng-breakdown-").FullName;
        try
        {
            foreach (var (name, contents) in new[] { ("first", "123"), ("second", "12345") })
            {
                string directory = Path.Combine(root, name);
                Directory.CreateDirectory(directory);
                string source = Path.Combine(directory, "photo.raf");
                File.WriteAllText(source, "raw");
                Assert.NotNull(DngCache.GetOrConvert(source, path => File.WriteAllText(path, contents),
                    overrideDir: null, persistent: true));
            }

            var entries = DngCache.CurrentBreakdown(null, persistent: true);
            Assert.Contains((DngCache.ConfiguredDirectory(Path.Combine(root, "first"), true), 3L), entries);
            Assert.Contains((DngCache.ConfiguredDirectory(Path.Combine(root, "second"), true), 5L), entries);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static DriveBarSegment Segment(DriveStorageBar bar, StorageSegmentKind kind) =>
        Assert.Single(bar.Segments, segment => segment.Kind == kind);
}
