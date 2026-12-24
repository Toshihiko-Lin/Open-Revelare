using System.Reflection;
using System.Runtime.InteropServices;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Presentation;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class BitmapConvertCanonicalTests
{
    [Theory]
    [InlineData(19, 7, 0)]
    [InlineData(19, 7, 13)]
    [InlineData(257, 511, 0)]
    [InlineData(257, 511, 13)]
    public void Canonical_encoder_matches_fallback_pixels_with_serial_parallel_and_padded_rows(
        int width, int height, int padding)
    {
        var rendered = RenderedLinearFrame(width, height);
        float[] original = (float[])rendered.Pixels.Data.Clone();
        using var cmm = new LittleCmsEngine();
        var scene = CanonicalPreviewConverter.Convert(rendered, cmm, 1);
        ImageBuffer reference = MainViewModel.BuildFallbackSrgbPixels(rendered, cmm);

        AssertEncodingMatches(reference, scene, checked(width * 4 + padding));

        Assert.Equal(original, rendered.Pixels.Data);
        Assert.Equal(0, cmm.GetDiagnostics().LeaseRequests);
    }

    [Theory]
    [InlineData(19, 7)]
    [InlineData(257, 511)]
    public void Canonical_encoder_matches_legacy_encoding_for_Half_NaN_without_a_display_server(int width, int height)
    {
        using var cmm = new LittleCmsEngine();
        var scene = CanonicalPreviewConverter.Convert(RenderedLinearFrame(width, height), cmm, 1);

        // Public scene construction forbids NaN. Corrupt only this test-owned storage to
        // exercise defensive encoding with the same legacy LUT behavior, without weakening
        // scene validation or requiring an Avalonia framebuffer/display server.
        Half[] pixels = ImmutableCollectionsMarshal.AsArray(scene.LinearExtendedSrgbRgba)!;
        for (int pixel = 0; pixel < scene.Size.PixelCount; pixel++)
            pixels[pixel * 4 + pixel % 3] = Half.NaN;
        var encode = typeof(MainViewModel).GetMethod("EncodeCanonicalFallbackSrgb",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var reference = Assert.IsType<ImageBuffer>(encode.Invoke(null, [scene]));
        for (int pixel = 0; pixel < scene.Size.PixelCount; pixel++)
            Assert.Equal(0f, reference.Data[pixel * 3 + pixel % 3]);

        AssertEncodingMatches(reference, scene, width * 4 + 13);
    }

    [Fact]
    public void Canonical_encoder_rejects_short_stride_and_null_destination()
    {
        var scene = new PresentationScene(new Half[] { (Half)0f, (Half)0f, (Half)0f, (Half)1f }, new PixelSize(1, 1), 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapConvert.EncodeCanonicalSceneToBgra8(scene, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitmapConvert.EncodeCanonicalSceneToBgra8(scene, IntPtr.Zero, 3));
        Assert.Throws<ArgumentNullException>(() => BitmapConvert.EncodeCanonicalSceneToBgra8(scene, IntPtr.Zero, 4));
        Assert.Throws<ArgumentNullException>(() => BitmapConvert.EncodeCanonicalSceneToBgra8(null!, 4));
    }

    private static void AssertEncodingMatches(ImageBuffer reference, PresentationScene scene, int stride)
    {
        int width = reference.Width, height = reference.Height;
        var expected = new byte[checked(stride * height)];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int source = (y * width + x) * 3, destination = y * stride + x * 4;
                expected[destination] = To8(reference.Data[source + 2]);
                expected[destination + 1] = To8(reference.Data[source + 1]);
                expected[destination + 2] = To8(reference.Data[source]);
                expected[destination + 3] = 255;
            }
        Assert.Equal(expected, BitmapConvert.EncodeCanonicalSceneToBgra8(scene, stride));

        // The native framebuffer entry point must leave every padding and guard byte alone,
        // including padding between parallel rows and the bytes after the final row.
        const int guard = 31;
        byte[] destinationBytes = Enumerable.Repeat((byte)0xa5, expected.Length + guard * 2).ToArray();
        byte[] expectedWithGuards = (byte[])destinationBytes.Clone();
        for (int y = 0; y < height; y++)
            Array.Copy(expected, y * stride, expectedWithGuards, guard + y * stride, width * 4);
        var pin = GCHandle.Alloc(destinationBytes, GCHandleType.Pinned);
        try
        {
            BitmapConvert.EncodeCanonicalSceneToBgra8(scene, pin.AddrOfPinnedObject() + guard, stride);
        }
        finally
        {
            pin.Free();
        }
        Assert.Equal(expectedWithGuards, destinationBytes);
    }

    private static RenderedFrame RenderedLinearFrame(int width, int height)
    {
        // Values are representable in Half so both conversion routes enter encoding with
        // exactly the same samples. Include all 4096 uniform steps and extended edge values.
        Half[] edges = [(Half)(-2), (Half)(-0.1f), -Half.Epsilon, (Half)0, Half.Epsilon,
            (Half)0.0031308f, (Half)0.18f, (Half)0.5f, (Half)1, (Half)1.01f, (Half)1.6f, (Half)4];
        var image = new ImageBuffer(width, height);
        for (int i = 0; i < image.Data.Length; i++)
            image.Data[i] = (float)(i % 5 == 0 ? (Half)((i % 4096) / 4095f) : edges[i % edges.Length]);
        var profile = BuiltInColorProfiles.LinearExtendedSrgb(ProfileRole.Output);
        return new RenderedFrame(image,
            new CharacterizedPixelEncoding(profile, ColorReference.SceneReferred,
                TransferState.LinearInProfilePrimaries, NumericRange.Extended),
            new OutputRecipe(ColorPipelineVersion.ManagedV2, profile, RenderingIntent.RelativeColorimetric,
                false, "test-vector", "", false),
            new RenderFingerprint.Unavailable(FingerprintUnavailableReason.TransientPreview));
    }

    private static byte To8(float value)
    {
        float scaled = value * 255f + 0.5f;
        return scaled <= 0f ? (byte)0 : scaled >= 255f ? (byte)255 : (byte)scaled;
    }
}
