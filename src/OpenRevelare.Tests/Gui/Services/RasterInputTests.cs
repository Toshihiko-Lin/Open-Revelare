using System.Buffers.Binary;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class RasterInputTests
{
    [Fact]
    public void Four_cell_photo_reduction_matches_cropped_boxes_without_allocating_the_crops()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.png");
        try
        {
            using var photo = new Image<Rgb24>(1027, 773);
            photo.ProcessPixelRows(rows =>
            {
                var random = new Random(28);
                for (int y = 0; y < rows.Height; y++)
                    random.NextBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(rows.GetRowSpan(y)));
            });
            photo.SaveAsPng(path);
            using var engine = new LittleCmsEngine();
            const ColorPipelineVersion version = ColorPipelineVersion.ManagedV2;
            const TiffInputAssumption assumption = TiffInputAssumption.Unspecified;
            var requests = new[] { new TiffIO.RegionRequest((0,0,.5,.5), 91),
                new((.5,0,.5,.5), 91), new((0,.5,.5,.5), 91), new((.5,.5,.5,.5), 91) };
            var full = RasterInput.LoadWorkingFrame(path, assumption, version, engine).Pixels;
            var frames = RasterInput.LoadWorkingRegionBatch(path, requests, assumption, version, engine);
            for (int i = 0; i < requests.Length; i++)
            {
                var expected = Resample.Box(Geometry.ApplyCrop(full, requests[i].Rect), 91);
                Assert.Equal(expected.Data, frames[i].Pixels.Data);
                Assert.Equal(expected.SourceQuantisationStep, frames[i].Pixels.SourceQuantisationStep);
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var request in requests) Resample.BoxRegion(full, request.Rect, 91);
            long direct = GC.GetAllocatedBytesForCurrentThread() - before;
            before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var request in requests) Resample.Box(Geometry.ApplyCrop(full, request.Rect), 91);
            long copied = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(copied - direct > full.Data.LongLength * 3);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(".JPG")]
    [InlineData(".jpeg")]
    [InlineData(".jpe")]
    [InlineData(".JFIF")]
    [InlineData(".bmp")]
    [InlineData(".PNG")]
    public void Full_decode_and_cropped_preview_use_linear_light(string extension)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}{extension}");
        try
        {
            using var image = new Image<Rgb24>(16, 8, new Rgb24(128, 128, 128));
            for (int y = 0; y < 8; y++)
                for (int x = 8; x < 16; x++) image[x, y] = new Rgb24(255, 255, 255);
            if (extension is ".jpe" or ".JFIF") image.SaveAsJpeg(path);
            else image.Save(path);

            Assert.Equal(new[] { path }, ImportFiles.Collect([path]).Images);
            using var engine = new LittleCmsEngine();
            var full = ImageIo.LoadWorking(path, ColorPipelineVersion.ManagedV2, engine, TiffInputAssumption.Unspecified);
            var previews = ImageIo.LoadWorkingPreviewBatch(path, [null, (0.5, 0, 0.5, 1)], 4,
                ColorPipelineVersion.ManagedV2, engine, TiffInputAssumption.Unspecified);
            Assert.Equal((16, 8), (full.Pixels.Width, full.Pixels.Height));
            Assert.InRange(full.Pixels.Data[0], 0.20f, 0.23f); // sRGB code 128 ~= 0.216, not 0.502
            Assert.Equal((4, 2), (previews[0].Preview.Pixels.Width, previews[0].Preview.Pixels.Height));
            Assert.InRange(previews[0].Preview.Pixels.Data[0], 0.20f, 0.23f);
            Assert.Equal((8, 8), (previews[1].SourceWidth, previews[1].SourceHeight));
            Assert.InRange(previews[1].Preview.Pixels.Data[0], 0.98f, 1.01f);
            Assert.True(full.Pixels.SourceQuantisationStep > 0);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Embedded_profile_and_exif_orientation_survive_import()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.jpg");
        try
        {
            byte[] adobeRgb = IccProfiles.Build(ColorSpaces.AdobeRgb);
            using var image = new Image<Rgb24>(12, 8, new Rgb24(180, 95, 45));
            for (int y = 4; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++) image[x, y] = new Rgb24(55, 140, 200);
            image.Metadata.IccProfile = new IccProfile(adobeRgb);
            image.Metadata.ExifProfile = new ExifProfile();
            image.Metadata.ExifProfile.SetValue(ExifTag.Orientation, (ushort)6);
            image.SaveAsJpeg(path, new JpegEncoder { ColorType = JpegEncodingColor.Rgb, Quality = 100 });

            using var engine = new LittleCmsEngine();
            var frame = RasterInput.LoadWorkingFrame(path, TiffInputAssumption.Linear, ColorPipelineVersion.ManagedV2, engine);
            var batch = RasterInput.LoadWorkingRegionBatch(path, [new((0, 0, 1, 1), 0), new((0, 0, 0.5, 1), 6)],
                TiffInputAssumption.Linear, ColorPipelineVersion.ManagedV2, engine);
            Assert.Equal((8, 12), RasterInput.ReadSize(path));
            Assert.Equal((8, 12), (frame.Pixels.Width, frame.Pixels.Height));
            var source = Assert.IsType<CharacterizedPixelEncoding>(frame.Source.OriginalEncoding);
            Assert.Equal(adobeRgb, source.Profile.IccBytes.ToArray());
            Assert.Equal(frame.Source.DecodeRecipe, batch[0].Source.DecodeRecipe);
            Assert.Equal(source.Profile.Identity, Assert.IsType<CharacterizedPixelEncoding>(batch[0].Source.OriginalEncoding).Profile.Identity);
            Assert.Equal((8, 12), (batch[0].Pixels.Width, batch[0].Pixels.Height));
            Assert.Equal(frame.Pixels.Data, batch[0].Pixels.Data);
            Assert.Equal((2, 6), (batch[1].Pixels.Width, batch[1].Pixels.Height));
            var expectedPreview = Resample.Box(Geometry.ApplyCrop(frame.Pixels, (0, 0, 0.5, 1)), 6);
            Assert.Equal(expectedPreview.Data, batch[1].Pixels.Data);

            // ImageSharp provides the actual JPEG codes. Apply orientation 6 and an independent exact ICC lease.
            using var jpeg = Image.Load<Rgb24>(path);
            var expected = new float[frame.Pixels.Data.Length];
            for (int y = 0; y < frame.Pixels.Height; y++)
                for (int x = 0; x < frame.Pixels.Width; x++)
                {
                    Rgb24 pixel = jpeg[y, jpeg.Height - 1 - x];
                    int i = (y * frame.Pixels.Width + x) * 3;
                    expected[i] = pixel.R / 255f;
                    expected[i + 1] = pixel.G / 255f;
                    expected[i + 2] = pixel.B / 255f;
                }
            using var exact = engine.Lease(new ColorTransformRequest(BuiltInColorProfiles.AdobeRgb(ProfileRole.Input),
                BuiltInColorProfiles.LinearAcesCg(), TransformPurpose.InputToWorking));
            exact.Apply(expected, expected, frame.Pixels.PixelCount);
            Assert.Equal(expected, frame.Pixels.Data);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Excluded_formats_are_not_offered_or_decoded_as_photos()
    {
        using var image = new Image<Rgb24>(2, 2);
        foreach (string extension in new[] { ".webp", ".gif" })
        {
            string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.jpg");
            try
            {
                Assert.False(ImportFiles.IsImage("scan" + extension));
                if (extension == ".webp") image.SaveAsWebp(path);
                else image.SaveAsGif(path);
                Assert.Throws<UnknownImageFormatException>(() => RasterInput.ReadSize(path));
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public void Photo_decoder_does_not_accept_TIFF_content_under_a_photo_extension()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.jpg");
        try
        {
            TiffIO.ExportTiff16(new ImageBuffer(2, 2), path);
            Assert.Throws<UnknownImageFormatException>(() => RasterInput.ReadSize(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Rejects_16_bit_png_from_header_without_pixel_data()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.png");
        try
        {
            using var image = new Image<Rgb48>(2, 2);
            using var png = new MemoryStream();
            image.SaveAsPng(png, new PngEncoder { BitDepth = PngBitDepth.Bit16 });
            byte[] bytes = png.ToArray();
            // Keep the signature, IHDR and IEND only. A pixel decode cannot succeed.
            using (var file = File.Create(path))
            {
                file.Write(bytes.AsSpan(0, 33));
                file.Write(bytes.AsSpan(bytes.Length - 12));
            }
            using var engine = new LittleCmsEngine();
            var error = Assert.Throws<NotSupportedException>(() => RasterInput.LoadWorkingFrame(path,
                TiffInputAssumption.Unspecified, ColorPipelineVersion.ManagedV2, engine));
            Assert.Contains("16-bit PNG", error.Message);
            Assert.Contains("16-bit TIFF", error.Message);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(1.0f, 0.502f, TransferState.LinearInProfilePrimaries, "gAMA=1")]
    [InlineData(0.45455f, 0.216f, TransferState.ProfileEncoded, "gAMA=0.45455")]
    public void Png_gamma_selects_the_source_transfer(float gamma, float expected, TransferState transfer, string basis)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.png");
        try
        {
            using var image = new Image<Rgb24>(2, 2, new Rgb24(128, 128, 128));
            image.Metadata.GetPngMetadata().Gamma = gamma;
            image.SaveAsPng(path);

            using var engine = new LittleCmsEngine();
            WorkingFrame frame = RasterInput.LoadWorkingFrame(path, TiffInputAssumption.Unspecified,
                ColorPipelineVersion.ManagedV2, engine);
            Assert.All(frame.Pixels.Data, value => Assert.InRange(value, expected - 0.001f, expected + 0.001f));
            Assert.Equal(transfer, frame.Source.OriginalEncoding.Transfer);
            Assert.Contains(basis, frame.Source.DecodeRecipe);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("sRGB", true, "sRGB chunk")]
    [InlineData("sRGB", false, "sRGB chunk")]
    [InlineData("cHRM", false, "sRGB cHRM")]
    [InlineData("cHRM", true, "non-sRGB cHRM")]
    [InlineData("gAMA", true, "unsupported gAMA=0.8")]
    [InlineData("iCCP", false, "iCCP payload could not be read")]
    public void Png_color_chunks_determine_admission(string chunk, bool custom, string diagnostic)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.png");
        try
        {
            using var image = new Image<Rgb24>(2, 2, new Rgb24(128, 128, 128));
            if (custom && chunk != "gAMA") image.Metadata.GetPngMetadata().Gamma = 1.0f;
            using var png = new MemoryStream();
            image.SaveAsPng(png);
            byte[] data = chunk switch
            {
                "sRGB" => [0],
                "cHRM" => PngIntegers(31270, 32900, custom ? 68000u : 64000u, 33000, 30000, 60000, 15000, 6000),
                "iCCP" => "bad\0\x01"u8.ToArray(), // Unrecognized compression method.
                _ => PngIntegers(80000),
            };
            byte[] bytes = png.ToArray();
            using (var file = File.Create(path))
            {
                file.Write(bytes.AsSpan(0, 33)); // Signature and IHDR.
                WritePngChunk(file, chunk, data);
                file.Write(bytes.AsSpan(33));
            }

            using var engine = new LittleCmsEngine();
            WorkingFrame Load() => RasterInput.LoadWorkingFrame(path, TiffInputAssumption.Unspecified,
                ColorPipelineVersion.ManagedV2, engine);
            if (chunk is "sRGB" || chunk == "cHRM" && !custom)
            {
                WorkingFrame frame = Load();
                Assert.Contains(diagnostic, frame.Source.DecodeRecipe);
                Assert.InRange(frame.Pixels.Data[0], 0.215f, 0.217f);
            }
            else
            {
                var error = Assert.Throws<NotSupportedException>(() => Load());
                Assert.Contains(diagnostic, error.Message);
                Assert.Contains("embedded RGB ICC profile", error.Message);
                Assert.Contains("16-bit RGB TIFF", error.Message);
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(".png", "GRAY", "non-RGB")]
    [InlineData(".jpg", "CMYK", "non-RGB")]
    [InlineData(".png", "truncated", "invalid or unreadable")]
    [InlineData(".jpg", "truncated", "invalid or unreadable")]
    [InlineData(".png", "no tags", "invalid or unreadable")]
    public void Rejects_unsupported_or_corrupt_embedded_icc(string extension, string kind, string diagnostic)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}{extension}");
        try
        {
            byte[] bytes = IccProfiles.Build(ColorSpaces.AdobeRgb);
            if (kind == "truncated") bytes = bytes[..64];
            else if (kind == "no tags")
            {
                bytes = bytes[..132];
                BinaryPrimitives.WriteUInt32BigEndian(bytes, 132);
                bytes.AsSpan(128).Clear();
            }
            else System.Text.Encoding.ASCII.GetBytes(kind, bytes.AsSpan(16, 4));

            using var image = new Image<Rgb24>(2, 2);
            image.Metadata.IccProfile = new IccProfile(bytes);
            image.Save(path);

            using var engine = new LittleCmsEngine();
            var error = Assert.Throws<NotSupportedException>(() => RasterInput.LoadWorkingFrame(path,
                TiffInputAssumption.Unspecified, ColorPipelineVersion.ManagedV2, engine));
            Assert.Contains(diagnostic, error.Message);
            Assert.Contains("embedded RGB ICC profile", error.Message);
            Assert.Contains("16-bit RGB TIFF", error.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Png_embedded_rgb_icc_takes_precedence_over_gamma()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.png");
        try
        {
            byte[] srgb = IccProfiles.Build(ColorSpaces.Srgb);
            using var image = new Image<Rgb24>(2, 2, new Rgb24(128, 128, 128));
            image.Metadata.GetPngMetadata().Gamma = 1.0f;
            image.Metadata.IccProfile = new IccProfile(srgb);
            image.SaveAsPng(path);

            using var engine = new LittleCmsEngine();
            WorkingFrame frame = RasterInput.LoadWorkingFrame(path, TiffInputAssumption.Unspecified,
                ColorPipelineVersion.ManagedV2, engine);
            Assert.InRange(frame.Pixels.Data[0], 0.215f, 0.217f);
            var encoding = Assert.IsType<CharacterizedPixelEncoding>(frame.Source.OriginalEncoding);
            Assert.Equal(srgb, encoding.Profile.IccBytes.ToArray());
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(JpegEncodingColor.Cmyk)]
    [InlineData(JpegEncodingColor.Ycck)]
    public void Rejects_cmyk_and_ycck_jpeg_without_an_icc(JpegEncodingColor colorType)
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.jpg");
        try
        {
            using var image = new Image<Rgb24>(2, 2);
            image.SaveAsJpeg(path, new JpegEncoder { ColorType = colorType });
            Assert.Equal(colorType, Image.Identify(path).Metadata.GetJpegMetadata().ColorType);

            using var engine = new LittleCmsEngine();
            var error = Assert.Throws<NotSupportedException>(() => RasterInput.LoadWorkingFrame(path,
                TiffInputAssumption.Unspecified, ColorPipelineVersion.ManagedV2, engine));
            Assert.Contains("CMYK/YCCK JPEG", error.Message);
            Assert.Contains("8-bit RGB", error.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Photo_budget_rejects_invalid_oversized_and_memory_limited_dimensions()
    {
        const string path = "scan.png";
        Assert.Contains("Invalid photo dimensions", Assert.Throws<NotSupportedException>(() =>
            RasterInput.ValidatePhotoBudget(0, 100, path)).Message);
        Assert.Contains("decode size limit", Assert.Throws<NotSupportedException>(() =>
            RasterInput.ValidatePhotoBudget(10_001, 10_000, path)).Message);
        Assert.Contains("decode size limit", Assert.Throws<NotSupportedException>(() =>
            RasterInput.ValidatePhotoBudget(int.MaxValue, int.MaxValue, path, maxPixels: long.MaxValue)).Message);
        Assert.Contains("available", Assert.Throws<NotSupportedException>(() =>
            RasterInput.ValidatePhotoBudget(1024, 1024, path, availableBytes: 1024)).Message);
        RasterInput.ValidatePhotoBudget(1024, 1024, path, availableBytes: 64L << 20);
    }

    [Fact]
    public void Photo_working_routes_reject_unknown_pipeline_versions_before_opening_the_file()
    {
        using var engine = new LittleCmsEngine();
        var unknown = (ColorPipelineVersion)99;
        Assert.Throws<ArgumentOutOfRangeException>("version", () =>
            RasterInput.LoadWorkingFrame("missing.png", TiffInputAssumption.Unspecified, unknown, engine));
        Assert.Throws<ArgumentOutOfRangeException>("version", () =>
            RasterInput.LoadWorkingRegionBatch("missing.png", [new((0, 0, 1, 1), 0)],
                TiffInputAssumption.Unspecified, unknown, engine));
    }

    private static byte[] PngIntegers(params uint[] values)
    {
        byte[] data = new byte[4 * values.Length];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4 * i), values[i]);
        return data;
    }

    private static void WritePngChunk(Stream stream, string type, byte[] data)
    {
        stream.Write(PngIntegers((uint)data.Length));
        byte[] payload = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data];
        stream.Write(payload);
        uint crc = uint.MaxValue;
        foreach (byte value in payload)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        }
        stream.Write(PngIntegers(~crc));
    }
}
