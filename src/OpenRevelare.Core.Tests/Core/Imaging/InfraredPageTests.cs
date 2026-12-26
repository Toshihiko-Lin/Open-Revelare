using BitMiracle.LibTiff.Classic;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class InfraredPageTests
{
    [Theory]
    [InlineData(128, 96, ".tif", 9)]
    [InlineData(64, 48, ".tiff", 36)]
    [InlineData(64, 48, ".dng", 36)]
    public void Detection_maps_the_second_non_thumbnail_page_to_rgb_cells(int w, int h, string ext, int count)
    {
        string path = WritePages(w, h, ext);
        try
        {
            Assert.True(InfraredDust.HasSupportedInfrared(path));
            var full = InfraredDust.Detect(path);
            Assert.Equal((128, 96, count), (full.Width, full.Height, full.PixelCount));
            var cell = InfraredDust.Detect(path, (63d / 128, 47d / 96, 31d / 128, 19d / 96));
            Assert.Equal((31, 19), (cell.Width, cell.Height));
            Assert.Equal((63d / 128, 47d / 96, 31d / 128, 19d / 96), cell.Bounds);
            var expected = full.EnumerateRuns().Where(r => r.Y >= 47)
                .Select(r => new DustMask.Run(r.Y - 47, Math.Max(0, r.Start - 63), r.End - 63));
            Assert.Equal(expected, cell.EnumerateRuns());
            Assert.Throws<OperationCanceledException>(() => InfraredDust.Detect(path, new CancellationToken(true)));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(64, 48, ".fff", false)]
    [InlineData(128, 96, ".tiff", true)]
    [InlineData(32, 48, ".tif", false)]
    [InlineData(96, 72, ".tif", false)]
    [InlineData(16, 12, ".tif", false)]
    public void Rejects_flextight_reduced_and_unmatched_pages(int w, int h, string ext, bool thumbnail)
    {
        string path = WritePages(w, h, ext, thumbnail);
        try
        {
            Assert.False(InfraredDust.HasSupportedInfrared(path));
            Assert.Throws<NotSupportedException>(() => InfraredDust.Detect(path));
        }
        finally { File.Delete(path); }
    }

    private static string WritePages(int width, int height, string extension, bool thumbnail = false)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}{extension}");
        using var tif = Tiff.Open(path, "w")!;
        Page(128, 96, 3, false);
        Page(64, 48, 1, true);
        Page(width, height, 1, thumbnail);
        return path;

        void Page(int w, int h, int channels, bool reduced)
        {
            tif.SetField(TiffTag.IMAGEWIDTH, w);
            tif.SetField(TiffTag.IMAGELENGTH, h);
            tif.SetField(TiffTag.SUBFILETYPE, reduced ? 1 : 0);
            tif.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
            tif.SetField(TiffTag.SAMPLESPERPIXEL, channels);
            tif.SetField(TiffTag.BITSPERSAMPLE, 16);
            tif.SetField(TiffTag.PHOTOMETRIC, channels == 1 ? Photometric.MINISBLACK : Photometric.RGB);
            tif.SetField(TiffTag.ROWSPERSTRIP, 8);
            tif.SetField(TiffTag.COMPRESSION, Compression.LZW);
            var row = new byte[w * channels * 2];
            for (int y = 0; y < h; y++)
            {
                Array.Fill(row, (byte)255);
                if (channels == 1 && !reduced && y == h / 2) row[w] = row[w + 1] = 0;
                Assert.True(tif.WriteScanline(row, y));
            }
            Assert.True(tif.WriteDirectory());
        }
    }
}
