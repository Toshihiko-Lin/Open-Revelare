using System.Diagnostics;
using System.Runtime.InteropServices;
using BitMiracle.LibTiff.Classic;
using Microsoft.Win32.SafeHandles;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Core.NativeRaw;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

[CollectionDefinition("NativeRawScheduling", DisableParallelization = true)]
public sealed class NativeRawSchedulingCollection { }

[Collection("NativeRawScheduling")]
public sealed class LargeRawSupportTests
{
    private const int Width = 23_296, Height = 17_472;
    private const long Pixels = (long)Width * Height;

    [Theory]
    [InlineData(3, 2_442_166_272UL, 1_221_083_136)]
    [InlineData(4, 3_256_221_696UL, 1_628_110_848)]
    public void Large_bitmaps_fit_in_ushort_spans(int channels, ulong reportedBytes, int samples)
    {
        long bytes = ProcessedImage.ValidateBitmapByteLength(Width, Height, channels, 16, reportedBytes, 2);
        Assert.Equal(samples, ProcessedImage.SpanElementCount(bytes, sizeof(ushort)));
        Assert.Throws<NotSupportedException>(() => ProcessedImage.SpanElementCount(bytes, sizeof(byte)));
        Assert.Throws<NotSupportedException>(() => ProcessedImage.SpanElementCount(bytes - 1, sizeof(ushort)));
    }

    [Fact]
    public void Legacy_length_preserves_the_unsigned_bit_pattern()
    {
        ulong bytes = unchecked((uint)(-1_852_801_024));
        Assert.Equal(2_442_166_272UL, bytes);
        Assert.Equal((long)bytes, ProcessedImage.ValidateBitmapByteLength(Width, Height, 3, 16, bytes, 2));
    }

    [Theory]
    [InlineData(23296, 17472, 3, 16, 2_442_166_271UL, 2)]
    [InlineData(23296, 17472, 3, 8, 2_442_166_272UL, 2)]
    [InlineData(32768, 16384, 4, 16, 4_294_967_296UL, 2)]
    [InlineData(int.MaxValue, int.MaxValue, 4, 16, 0UL, 2)]
    [InlineData(16, 16, 3, 16, 1536UL, 1)]
    [InlineData(16, 16, 2, 16, 1024UL, 2)]
    [InlineData(0, 16, 3, 16, 0UL, 2)]
    public void Invalid_bitmaps_get_a_clean_error(int width, int height, int channels, int bits, ulong bytes, int type)
        => Assert.Throws<NotSupportedException>(() =>
            ProcessedImage.ValidateBitmapByteLength(width, height, channels, bits, bytes, type));

    [Theory]
    [InlineData(24_000_000)]
    [InlineData(60_000_000)]
    public void Ordinary_RAW_keeps_the_default_unpack_budget(long pixels)
        => Assert.Equal(2048, RawDecode.ComputeRawMemoryLimitMb(pixels, null));

    [Fact]
    public void Large_RAW_requires_a_known_sufficient_unpack_budget()
    {
        int limit = RawDecode.ComputeRawMemoryLimitMb(Pixels, 32L << 30);
        Assert.InRange(limit, (int)((Pixels * 8 + (1L << 20) - 1) >> 20), 6144);
        Assert.Equal(limit, RawDecode.ComputeRawMemoryLimitMb(Pixels, (long)limit << 20));
        foreach (long? available in new long?[] { 2L << 30, ((long)limit << 20) - 1, null })
        {
            var error = Assert.Throws<OutOfMemoryException>(() => RawDecode.ComputeRawMemoryLimitMb(Pixels, available));
            Assert.Contains($"{limit} MiB", error.Message);
            Assert.Contains("Free memory and retry", error.Message);
        }
        Assert.Throws<OutOfMemoryException>(() => RawDecode.ComputeRawMemoryLimitMb(long.MaxValue, long.MaxValue));
    }

    [Fact]
    public void Header_probe_distinguishes_Bayer_from_linear_and_disabled_source_cache_opens_directly()
    {
        WithFixture("probe.dng", path =>
        {
            var operations = new List<string>();
            using var listener = ListenToRaw(stopped: activity =>
            {
                operations.Add(activity.OperationName == "raw.read"
                    ? (string)activity.GetTagItem("raw.source-cache")! : activity.OperationName);
            });
            CfaDngFixture.WriteBayerDng(path, width: 1024, height: 768, textured: true);
            Assert.Equal((1024L * 768, true), RawDecode.EstimateDecodeInfo(path));
            File.Delete(path);
            LinearDng.Write(new ImageBuffer(64, 48), ColorSpaces.Srgb, path);
            Assert.Equal((64L * 48, false), RawDecode.EstimateDecodeInfo(path));
            Assert.DoesNotContain("raw.unpack", operations);
            long previous = RawDecode.EffectiveSourceCacheCapacity;
            try
            {
                RawDecode.SetSourceCacheCapacity(0);
                RawDecode.DecodeRaw(path);
                Assert.Contains("direct", operations);
                Assert.Equal(0, RawDecode.SourceCacheStatistics().ResidentBytes);
            }
            finally { RawDecode.SetSourceCacheCapacity(previous); }
        });
    }

    [Fact]
    public void Sparse_DNG_over_two_GiB_bypasses_buffering_and_matches_the_original_pixels()
    {
        WithFixture("原片.dng", path =>
        {
            var source = new ImageBuffer(64, 48);
            for (int i = 0; i < source.Data.Length; i++) source.Data[i] = (i % 251) / 255f;
            LinearDng.Write(source, ColorSpaces.Srgb, path);
            using (var ctx = RawContext.OpenFile(path))
                Assert.True(ctx.TrySetMaxMemoryMb(4096));

            var statuses = new List<string>();
            using var listener = ListenToRaw(stopped: activity =>
            {
                if (activity.OperationName == "raw.read")
                    statuses.Add(Assert.IsType<string>(activity.GetTagItem("raw.source-cache")));
            });
            ImageBuffer buffered = RawDecode.DecodeRaw(path);

            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                MarkSparse(file);
                file.SetLength((2L << 30) + 4096);
            }
            ImageBuffer direct = RawDecode.DecodeRaw(path);
            Assert.Equal(new[] { "miss", "direct" }, statuses);
            Assert.Equal((buffered.Width, buffered.Height), (direct.Width, direct.Height));
            Assert.Equal(buffered.Data, direct.Data);
        });
    }

    [Fact]
    public void Linear_RAW_shares_a_single_process_pass_between_preview_and_full_decode()
    {
        WithFixture("linear.dng", path =>
        {
            var input = new ImageBuffer(64, 48);
            for (int i = 0; i < input.Data.Length; i++) input.Data[i] = (i % 251) / 255f;
            LinearDng.Write(input, ColorSpaces.Srgb, path);
            ImageBuffer expected = RawDecode.DecodeRaw(path);
            var processPhases = new List<string>();
            using var listener = ListenToRaw(started: activity =>
            {
                if (activity.OperationName.StartsWith("raw.process.", StringComparison.Ordinal))
                    processPhases.Add(activity.OperationName);
            });
            var result = RawDecode.DecodeRawWithPreview(path, RawDecode.RawBackend.LibRaw, RawDecode.FbddMode.Off, 32);
            Assert.Equal(new[] { "raw.process.full" }, processPhases);
            Assert.Equal(expected.Data, result.Full.Data);
            Assert.Equal(Resample.Box(expected, 32).Data, result.Preview.Data);
        });
    }

    [Fact]
    public void Preview_admission_budgets_for_the_full_pixel_shift_bitmap()
    {
        const long sourceBytes = 1100L << 20, previewBytes = 32L << 20;
        long slot = ImageIo.EstimateRawDecodeBytes(Pixels, sourceBytes, false, previewBytes);
        Assert.Equal(ImageIo.EstimateRawDecodeBytes(Pixels, sourceBytes, true, previewBytes), slot);
        Assert.Equal((64L << 20) + 26 * Pixels + previewBytes, slot);
        Assert.False(ImageIo.CanShareDecodeSlot(1, 8, slot, slot, 12L << 30));
    }

    [Theory]
    [InlineData("raw.open")]
    [InlineData("raw.unpack")]
    public void Direct_decode_detects_a_new_revision_through_unpack(string phase)
    {
        WithFixture("changed.dng", path =>
        {
            LinearDng.Write(new ImageBuffer(64, 48), ColorSpaces.Srgb, path);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                MarkSparse(file);
                file.SetLength(RawDecode.BufferedReadMaxBytes + 1);
            }
            DateTime changed = File.GetLastWriteTimeUtc(path).AddHours(-1);
            bool writeDenied = false;
            void ChangeRevision(Activity activity)
            {
                if (activity.OperationName != phase) return;
                try
                {
                    using (File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) { }
                    File.SetLastWriteTimeUtc(path, changed);
                }
                catch (IOException) when (OperatingSystem.IsWindows() && phase == "raw.unpack")
                {
                    // LibRaw's Windows file handle denies writers until the session closes.
                    writeDenied = true;
                }
            }
            using var listener = phase == "raw.open" ? ListenToRaw(started: ChangeRevision)
                : ListenToRaw(stopped: ChangeRevision);
            Exception? error = Record.Exception(() => RawDecode.DecodeRaw(path));
            if (writeDenied) Assert.Null(error);
            else Assert.Contains("RAW source changed during decode", Assert.IsType<IOException>(error).Message);
        });
    }

    [Fact]
    public void Failed_Adobe_rescue_keeps_both_original_errors()
    {
        var first = new LibRawException(-2);
        var fallback = new InvalidOperationException("converter exited with code 7");
        var error = Assert.Throws<InvalidOperationException>(() => RawDecode.WithBackend<int>("source.dng",
            RawDecode.RawBackend.Auto, _ => throw first, out _, (_, _) => throw fallback, () => true));
        Assert.Contains($"LibRaw decode failed: {first.Message}", error.Message);
        Assert.Contains($"Adobe DNG fallback failed: {fallback.Message}", error.Message);
        var cause = Assert.IsType<AggregateException>(error.InnerException);
        Assert.Collection(cause.InnerExceptions, e => Assert.Same(first, e), e => Assert.Same(fallback, e));
    }

    [Fact]
    public void Adobe_conversion_selects_lossless_compression_for_either_large_input_or_large_output()
    {
        Assert.Equal("-u", RawDecode.LinearDngCompressionFlag(RawDecode.BufferedReadMaxBytes, 60_000_000));
        Assert.Equal("-c", RawDecode.LinearDngCompressionFlag(RawDecode.BufferedReadMaxBytes + 1, 0));
        Assert.Equal("-c", RawDecode.LinearDngCompressionFlag(64L << 20, Pixels));
    }

    [Fact]
    public void Linear_DNG_cache_ignores_the_previous_encoding_recipe()
    {
        WithFixture("source.dng", path =>
        {
            var settings = Settings.Current;
            var previous = (settings.CacheEnabled, settings.CachePersistent, settings.CacheDirectory, settings.CacheBudgetGb);
            try
            {
                settings.CacheEnabled = settings.CachePersistent = true;
                settings.CacheDirectory = Path.GetDirectoryName(path)!;
                settings.CacheBudgetGb = 1;
                File.WriteAllText(path, "source revision");
                string oldKey = SourceStamp.Capture(path).Key + "|adobe-linear-v1";
                string hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(
                    System.Text.Encoding.UTF8.GetBytes(oldKey)))[..12];
                string directory = DngCache.DirectoryFor(path);
                Directory.CreateDirectory(directory);
                string oldPath = Path.Combine(directory, $"source-{hash}.dng");
                File.WriteAllText(oldPath, "old encoding");

                string? cached = DngCache.GetOrConvert(path, dest => File.WriteAllText(dest, "current encoding"));
                Assert.NotNull(cached);
                Assert.Equal("current encoding", File.ReadAllText(cached));
                Assert.Equal(cached, DngCache.GetOrConvert(path, _ => throw new InvalidOperationException("Unexpected conversion")));
            }
            finally
            {
                (settings.CacheEnabled, settings.CachePersistent, settings.CacheDirectory, settings.CacheBudgetGb) = previous;
            }
        });
    }

    [Fact]
    public void Export_chooses_BigTIFF_when_uncompressed_size_nears_the_classic_limit()
    {
        Assert.Equal("w", TiffIO.TiffOpenWriteMode(6000, 4000, sizeof(float)));
        Assert.Equal("w", TiffIO.TiffOpenWriteMode(Width, Height, sizeof(ushort)));
        Assert.Equal("w8", TiffIO.TiffOpenWriteMode(Width, Height, sizeof(float)));
        Assert.Equal("w8", TiffIO.TiffOpenWriteMode(30_000, 20_000, sizeof(ushort)));
    }

    [Fact]
    public void BigTIFF_round_trips_pixels_and_EXIF_beyond_the_classic_offset_limit()
    {
        WithFixture("large.tiff", path =>
        {
            float[] pixels = [-0.25f, 0.5f, 1.75f, 0.125f, -0.5f, 2.25f];
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                MarkSparse(file);
                using Tiff tif = Assert.IsType<Tiff>(Tiff.ClientOpen(path, "w8", file, new TiffStream()));
                tif.SetField(TiffTag.IMAGEWIDTH, 2);
                tif.SetField(TiffTag.IMAGELENGTH, 1);
                tif.SetField(TiffTag.SAMPLESPERPIXEL, 3);
                tif.SetField(TiffTag.BITSPERSAMPLE, 32);
                tif.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.IEEEFP);
                tif.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
                tif.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                tif.SetField(TiffTag.ROWSPERSTRIP, 1);
                file.SetLength(4L << 30);
                byte[] row = MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
                Assert.Equal(row.Length, tif.WriteRawStrip(0, row, row.Length));
                Assert.True(tif.WriteDirectory());
            }

            SourceExif metadata = Assert.IsType<SourceExif>(SourceExif.ForExport(null, false, new FilmCaptureMetadata
            {
                Camera = new CaptureDevice { Model = "Synthetic camera" },
                Iso = "400",
            }));
            metadata.ApplyToTiff(path, 2, 1, exactSrgb: false);

            Assert.Equal((2, 1), TiffIO.ReadTiffSize(path));
            Assert.Equal(pixels, TiffIO.LoadTiff(path, inputIsSrgb: false).Data);
            Assert.Equal(pixels, TiffIO.LoadWorkingFrame(path, inputIsSrgb: false).Pixels.Data);
            using Tiff reopened = Assert.IsType<Tiff>(Tiff.Open(path, "r"));
            Assert.Equal("Synthetic camera", reopened.GetField(TiffTag.MODEL)[0].ToString());
            // LibTiff.NET's built-in EXIFIFD field only registers the classic LONG type.
            // Read the BigTIFF IFD8 pointer, then let LibTiff parse the EXIF directory itself.
            using var reader = new BinaryReader(File.OpenRead(path));
            Assert.Equal(0x4949, reader.ReadUInt16());
            Assert.Equal(43, reader.ReadUInt16());
            reader.BaseStream.Position = 8;
            reader.BaseStream.Position = reader.ReadInt64();
            ulong fields = reader.ReadUInt64();
            long exifOffset = 0;
            for (ulong i = 0; i < fields; i++)
            {
                ushort tag = reader.ReadUInt16(), type = reader.ReadUInt16();
                ulong count = reader.ReadUInt64();
                long offset = reader.ReadInt64();
                if (tag != (ushort)TiffTag.EXIFIFD) continue;
                Assert.Equal(18, type);
                Assert.Equal(1UL, count);
                exifOffset = offset;
                break;
            }
            Assert.True(exifOffset > uint.MaxValue);
            Assert.True(reopened.ReadEXIFDirectory(exifOffset));
        });
    }

    private static ActivityListener ListenToRaw(Action<Activity>? started = null, Action<Activity>? stopped = null)
    {
        // Initialize the source before listener registration. Creating it inside the
        // predicate can re-enter the predicate before the static field is assigned.
        var rawSource = RawDecode.Diagnostics;
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source == rawSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = started,
            ActivityStopped = stopped,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static void WithFixture(string name, Action<string> test)
    {
        string directory = Path.Combine(TestDataIsolation.Root, $"large-raw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try { test(Path.Combine(directory, name)); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void MarkSparse(FileStream file)
    {
        const uint setSparse = 0x900c4; // FSCTL_SET_SPARSE; extending a Windows file can allocate its full length.
        if (OperatingSystem.IsWindows())
            Assert.NotEqual(0, DeviceIoControl(file.SafeFileHandle, setSparse,
                IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero));
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int DeviceIoControl(SafeFileHandle file, uint controlCode, IntPtr input,
        uint inputSize, IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
}
