using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class RasterInputTests
{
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
            using var image = new Image<Rgb24>(12, 8);
            image.Metadata.IccProfile = new IccProfile(adobeRgb);
            image.Metadata.ExifProfile = new ExifProfile();
            image.Metadata.ExifProfile.SetValue(ExifTag.Orientation, (ushort)6);
            image.SaveAsJpeg(path);

            using var engine = new LittleCmsEngine();
            var frame = RasterInput.LoadWorkingFrame(path, TiffInputAssumption.Linear, ColorPipelineVersion.ManagedV2, engine);
            Assert.Equal((8, 12), RasterInput.ReadSize(path));
            Assert.Equal((8, 12), (frame.Pixels.Width, frame.Pixels.Height));
            var source = Assert.IsType<CharacterizedPixelEncoding>(frame.Source.OriginalEncoding);
            Assert.Equal(adobeRgb, source.Profile.IccBytes.ToArray());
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
    public void Rejects_16_bit_png_instead_of_silently_truncating()
    {
        string path = Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.png");
        try
        {
            using var image = new Image<Rgb48>(2, 2);
            image.SaveAsPng(path, new PngEncoder { BitDepth = PngBitDepth.Bit16 });
            using var engine = new LittleCmsEngine();
            Assert.Throws<NotSupportedException>(() => RasterInput.LoadWorkingFrame(path,
                TiffInputAssumption.Unspecified, ColorPipelineVersion.ManagedV2, engine));
        }
        finally { File.Delete(path); }
    }
}
