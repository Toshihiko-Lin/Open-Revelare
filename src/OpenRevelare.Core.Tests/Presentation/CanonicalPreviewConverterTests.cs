using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Presentation;
using Xunit;

namespace OpenRevelare.Tests;

public class CanonicalPreviewConverterTests
{
    private const string FrozenD50XyzSha256 =
        "b8689e0c956615ecc56c49d2a007c28dfebb480c20c8edf7a40ce322252b8058";

    [Fact]
    public void D50_XYZ_connection_profile_has_a_frozen_identity_and_valid_XYZ_signature()
    {
        ColorProfileRef profile = PcsColorProfiles.D50Xyz;

        Assert.Equal(FrozenD50XyzSha256, profile.Identity.Sha256Hex);
        Assert.Equal(ProfileRole.CanonicalPresentation, profile.Role);
        ProfileSource.Generated source = Assert.IsType<ProfileSource.Generated>(profile.Source);
        Assert.Equal("LittleCMS.cmsCreateXYZProfile", source.GeneratorId);
        Assert.Equal("2.19.1/frozen-2024-01-01", source.GeneratorVersion);

        using var cmm = new LittleCmsEngine();
        ProfileValidationResult validation = cmm.Validate(profile);
        Assert.True(validation.IsValid, validation.Message);
        Assert.Equal(0x58595A20u, validation.ColorSpaceSignature); // 'XYZ '
        Assert.Equal(0x58595A20u, validation.PcsSignature);        // 'XYZ '
    }

    [Fact]
    public void XYZ_float_destination_uses_the_normal_complete_cache_key_and_lease_diagnostics()
    {
        using var cmm = new LittleCmsEngine();
        ColorProfileRef p3 = BuiltInColorProfiles.DisplayP3(ProfileRole.Output);
        var request = new ColorTransformRequest(
            p3,
            PcsColorProfiles.D50Xyz,
            TransformPurpose.CanonicalPreview,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            adaptationState: 1.0,
            sourceFormat: PixelFormatDescriptor.RgbFloat32,
            destinationFormat: PixelFormatDescriptor.XyzFloat32);

        float[] firstXyz = Transform(cmm, request, new[] { 1f, 0f, 0f }, out ColorTransformKey firstKey);
        float[] secondXyz = Transform(cmm, request, new[] { 1f, 0f, 0f }, out ColorTransformKey secondKey);

        Assert.Equal(firstKey, secondKey);
        Assert.Equal(p3.Identity, firstKey.Source);
        Assert.Equal(PcsColorProfiles.D50Xyz.Identity, firstKey.Destination);
        Assert.Equal(TransformPurpose.CanonicalPreview, firstKey.Purpose);
        Assert.Equal(PixelFormatDescriptor.RgbFloat32, firstKey.SourceFormat);
        Assert.Equal(PixelFormatDescriptor.XyzFloat32, firstKey.DestinationFormat);
        Assert.Equal(LittleCmsEngine.FixedTransformFlags, firstKey.EffectiveFlags);
        Assert.Equal(firstXyz, secondXyz);

        // Independent values frozen from the Display P3 profile's D50 rXYZ tag. This confirms
        // that XYZ float is PCS data, not RGB numbers merely relabelled as XYZ.
        Assert.InRange(firstXyz[0], 0.5149f, 0.5153f);
        Assert.InRange(firstXyz[1], 0.2410f, 0.2414f);
        Assert.InRange(firstXyz[2], -0.0013f, -0.0008f);

        CmmDiagnosticsSnapshot diagnostics = cmm.GetDiagnostics();
        Assert.Equal(2, diagnostics.LeaseRequests);
        Assert.Equal(1, diagnostics.CacheMisses);
        Assert.Equal(1, diagnostics.CacheHits);
        Assert.Equal(1, diagnostics.TransformsCreated);
        Assert.Equal(2, diagnostics.TransformCalls);
        Assert.Equal(2, diagnostics.PixelsTransformed);
        Assert.Equal(0, diagnostics.ActiveOperations);
    }

    [Fact]
    public void Pixel_format_and_profile_color_space_must_match_on_each_transform_side()
    {
        using var cmm = new LittleCmsEngine();
        var invalid = new ColorTransformRequest(
            BuiltInColorProfiles.DisplayP3(ProfileRole.Output),
            PcsColorProfiles.D50Xyz,
            TransformPurpose.CanonicalPreview,
            sourceFormat: PixelFormatDescriptor.XyzFloat32,
            destinationFormat: PixelFormatDescriptor.XyzFloat32);

        ColorManagementException error = Assert.Throws<ColorManagementException>(
            () => cmm.Lease(invalid));
        Assert.Contains("source profile", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(PixelFormatDescriptor.XyzFloat32), error.Message);
        Assert.Contains("RGB", error.Message);
    }

    [Fact]
    public void Saturated_Display_P3_red_keeps_negative_and_above_one_canonical_components()
    {
        using var cmm = new LittleCmsEngine();
        RenderedFrame rendered = Rendered(
            BuiltInColorProfiles.DisplayP3(ProfileRole.Output),
            1f, 0f, 0f,
            0f, 1f, 0f);

        PresentationScene scene = CanonicalPreviewConverter.Convert(
            rendered,
            cmm,
            referenceWhiteScale: 1.25f);
        IReadOnlyList<Half> rgba = scene.LinearExtendedSrgbRgba;

        Assert.Equal(new PixelSize(2, 1), scene.Size);
        Assert.Equal(1.25f, scene.ReferenceWhiteScale);
        Assert.Equal(PresentationEncoding.LinearExtendedSrgbRgba16F, scene.Encoding);
        Assert.Equal(8, rgba.Count);

        // ICC -> D50 XYZ -> Bradford D65 -> linear sRGB, independently calculated from the
        // public Display P3 primaries. Half tolerance includes only the final F16 rounding.
        Assert.InRange((float)rgba[0], 1.223f, 1.227f);
        Assert.InRange((float)rgba[1], -0.043f, -0.041f);
        Assert.InRange((float)rgba[2], -0.021f, -0.018f);
        Assert.Equal((Half)1f, rgba[3]);

        // The second pixel proves RGBA is pixel-interleaved rather than planar and that alpha is
        // synthesized as opaque for every rendered RGB pixel.
        Assert.True((float)rgba[4] < 0f);
        Assert.True((float)rgba[5] > 1f);
        Assert.True((float)rgba[6] < 0f);
        Assert.Equal((Half)1f, rgba[7]);
    }

    [Fact]
    public void Saturated_Adobe_RGB_green_keeps_out_of_sRGB_negative_components()
    {
        using var cmm = new LittleCmsEngine();
        RenderedFrame rendered = Rendered(
            BuiltInColorProfiles.AdobeRgb(ProfileRole.Output),
            0f, 1f, 0f);

        PresentationScene scene = CanonicalPreviewConverter.Convert(
            rendered,
            cmm,
            referenceWhiteScale: 1f);
        IReadOnlyList<Half> rgba = scene.LinearExtendedSrgbRgba;

        Assert.InRange((float)rgba[0], -0.401f, -0.395f);
        Assert.InRange((float)rgba[1], 0.998f, 1.002f);
        Assert.InRange((float)rgba[2], -0.045f, -0.040f);
        Assert.Equal((Half)1f, rgba[3]);
    }

    [Theory]
    [InlineData("sRGB", 131071)]
    [InlineData("sRGB", 131072)]
    [InlineData("P3", 262147)]
    [InlineData("AdobeRGB", 262147)]
    [InlineData("ACEScg", 262147)]
    public void Large_conversion_matches_serial_batches_bit_for_bit_including_extended_values(
        string space, int pixelCount)
    {
        ColorProfileRef profile = space switch
        {
            "P3" => BuiltInColorProfiles.DisplayP3(ProfileRole.Output),
            "AdobeRGB" => BuiltInColorProfiles.AdobeRgb(ProfileRole.Output),
            "ACEScg" => BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output),
            _ => BuiltInColorProfiles.Srgb(ProfileRole.Output),
        };
        var random = new Random(173);
        float[] rgb = new float[pixelCount * 3];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = random.NextSingle() * 1.6f - 0.1f;
        using var cmm = new LittleCmsEngine();
        var actual = CanonicalPreviewConverter.Convert(Rendered(profile, rgb), cmm, 1.25f);
        var expected = new Half[pixelCount * 4];
        // Deliberately use small, uneven batches: these cannot use parallel conversion, and
        // their boundaries differ from the production worker partitions.
        const int batchSize = 4093;
        for (int first = 0; first < pixelCount; first += batchSize)
        {
            int count = Math.Min(batchSize, pixelCount - first);
            var batch = Rendered(profile, rgb.AsSpan(first * 3, count * 3).ToArray());
            var serial = CanonicalPreviewConverter.Convert(batch, cmm, 1.25f);
            serial.LinearExtendedSrgbRgba.AsSpan().CopyTo(expected.AsSpan(first * 4));
        }
        Assert.True(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(actual.LinearExtendedSrgbRgba.AsSpan())));
        Assert.Equal(1.25f, actual.ReferenceWhiteScale);
        Assert.Equal(pixelCount, actual.Size.PixelCount);
        Assert.Equal(0, cmm.GetDiagnostics().ActiveOperations);
        Assert.Equal(0, cmm.GetDiagnostics().NativeErrors);
    }

    [Fact]
    public async Task Concurrent_large_conversions_with_one_engine_keep_independent_pixel_storage()
    {
        const int pixelCount = 131073;
        float[] rgb = new float[pixelCount * 3];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = (i % 257) / 256f;
        var rendered = Rendered(BuiltInColorProfiles.DisplayP3(ProfileRole.Output), rgb);
        float[] original = (float[])rgb.Clone();
        using var cmm = new LittleCmsEngine();
        var reference = CanonicalPreviewConverter.Convert(rendered, cmm, 1);
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(
            () => CanonicalPreviewConverter.Convert(rendered, cmm, 1))));
        foreach (var result in results)
            Assert.True(reference.LinearExtendedSrgbRgba.AsSpan().SequenceEqual(result.LinearExtendedSrgbRgba.AsSpan()));
        Assert.Equal(original, rgb);
        Assert.Equal(0, cmm.GetDiagnostics().ActiveOperations);
    }

    [Theory]
    [InlineData("sRGB", 16384)]
    [InlineData("P3", 16384)]
    [InlineData("sRGB", 131073)]
    [InlineData("P3", 131073)]
    public void Built_in_fast_path_matches_forwarded_LittleCms_for_uniform_saturated_and_extended_values(
        string space, int pixelCount)
    {
        ColorProfileRef profile = space == "P3"
            ? BuiltInColorProfiles.DisplayP3(ProfileRole.Output)
            : BuiltInColorProfiles.Srgb(ProfileRole.Output);
        var rgb = new float[pixelCount * 3];
        var random = new Random(174);
        for (int pixel = 0; pixel < pixelCount; pixel++)
        {
            float v = (pixel % 4096) / 4095f;
            for (int channel = 0; channel < 3; channel++)
                rgb[pixel * 3 + channel] = pixel switch
                {
                    < 4096 => v,
                    < 8192 => -0.1f + 1.7f * v,
                    < 12288 => ((pixel >> channel) & 1) == 0 ? 0f : 1f,
                    _ => -0.1f + random.NextSingle() * 1.7f,
                };
        }
        var rendered = Rendered(profile, rgb);
        using var cmm = new LittleCmsEngine();
        using var forwarded = new ForwardingEngine(cmm);

        var actual = CanonicalPreviewConverter.Convert(rendered, cmm, 1.25f);
        var directDiagnostics = cmm.GetDiagnostics();
        Assert.Equal(0, directDiagnostics.LeaseRequests);
        Assert.Equal(0, directDiagnostics.TransformCalls);
        Assert.Equal(0, directDiagnostics.ActiveOperations);
        Assert.Equal(0, directDiagnostics.NativeErrors);

        var expected = CanonicalPreviewConverter.Convert(rendered, forwarded, 1.25f);
        Assert.Equal(1, forwarded.LeaseCalls);
        Assert.Equal(1, cmm.GetDiagnostics().TransformCalls);
        Assert.Equal(pixelCount, cmm.GetDiagnostics().PixelsTransformed);
        float maxDifference = 0f;
        for (int i = 0; i < actual.LinearExtendedSrgbRgba.Length; i++)
        {
            float value = (float)actual.LinearExtendedSrgbRgba[i];
            float reference = (float)expected.LinearExtendedSrgbRgba[i];
            Assert.True(float.IsFinite(value) && float.IsFinite(reference));
            maxDifference = Math.Max(maxDifference, Math.Abs(value - reference));
        }
        Assert.InRange(maxDifference, 0f, 0.001f);
        Assert.True(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected.LinearExtendedSrgbRgba.AsSpan())
            .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(actual.LinearExtendedSrgbRgba.AsSpan())));
        Assert.Equal(expected.Size, actual.Size);
        Assert.Equal(expected.ReferenceWhiteScale, actual.ReferenceWhiteScale);
        Assert.Equal(0, cmm.GetDiagnostics().ActiveOperations);
        Assert.Equal(0, cmm.GetDiagnostics().NativeErrors);
    }

    [Theory]
    [InlineData("sRGB", 4)]
    [InlineData("P3", 4)]
    [InlineData("sRGB", 131073)]
    [InlineData("P3", 131073)]
    public void Built_in_fast_path_maps_NaN_channels_to_zero_without_native_calls(string space, int pixelCount)
    {
        ColorProfileRef profile = space == "P3"
            ? BuiltInColorProfiles.DisplayP3(ProfileRole.Output)
            : BuiltInColorProfiles.Srgb(ProfileRole.Output);
        var rgb = new float[pixelCount * 3];
        var sanitized = new float[rgb.Length];
        for (int pixel = 0; pixel < pixelCount; pixel++)
            for (int channel = 0; channel < 3; channel++)
            {
                int i = pixel * 3 + channel;
                bool nan = pixel % 4 == 0 || channel == pixel % 3;
                rgb[i] = nan ? float.NaN : (channel + 1) / 4f;
                sanitized[i] = nan ? 0f : rgb[i];
            }
        using var cmm = new LittleCmsEngine();
        var actual = CanonicalPreviewConverter.Convert(Rendered(profile, rgb), cmm, 1);
        var expected = CanonicalPreviewConverter.Convert(Rendered(profile, sanitized), cmm, 1);
        Assert.True(expected.LinearExtendedSrgbRgba.AsSpan().SequenceEqual(actual.LinearExtendedSrgbRgba.AsSpan()));
        Assert.All(actual.LinearExtendedSrgbRgba, value => Assert.True(Half.IsFinite(value)));
        Assert.Equal((Half)0, actual.LinearExtendedSrgbRgba[0]);
        Assert.Equal((Half)0, actual.LinearExtendedSrgbRgba[1]);
        Assert.Equal((Half)0, actual.LinearExtendedSrgbRgba[2]);
        Assert.Equal((Half)1, actual.LinearExtendedSrgbRgba[3]);
        Assert.Equal(0, cmm.GetDiagnostics().LeaseRequests);
        Assert.Equal(0, cmm.GetDiagnostics().ActiveOperations);
        Assert.Equal(0, cmm.GetDiagnostics().NativeErrors);
    }

    [Theory]
    [InlineData("AdobeRGB")]
    [InlineData("ACEScg")]
    public async Task Concurrent_pooled_LittleCms_conversions_match_serial_references_without_corruption(string space)
    {
        ColorProfileRef profile = space == "AdobeRGB"
            ? BuiltInColorProfiles.AdobeRgb(ProfileRole.Output)
            : BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output);
        var frames = Enumerable.Range(0, 4).Select(worker =>
        {
            var random = new Random(175 + worker);
            var rgb = new float[(131073 + worker * 137) * 3];
            for (int i = 0; i < rgb.Length; i++) rgb[i] = -0.1f + random.NextSingle() * 1.7f;
            return Rendered(profile, rgb);
        }).ToArray();
        var originals = frames.Select(frame => (float[])frame.Pixels.Data.Clone()).ToArray();
        using var cmm = new LittleCmsEngine();
        using var serial = new ForwardingEngine(cmm);
        var expected = frames.Select(frame => CanonicalPreviewConverter.Convert(frame, serial, 1)).ToArray();
        Assert.Equal(frames.Length, serial.LeaseCalls);
        var results = await Task.WhenAll(frames.Select(frame => Task.Run(() =>
            Enumerable.Range(0, 3).Select(_ => CanonicalPreviewConverter.Convert(frame, cmm, 1)).ToArray())));

        for (int worker = 0; worker < frames.Length; worker++)
        {
            foreach (var result in results[worker])
            {
                Assert.True(System.Runtime.InteropServices.MemoryMarshal.AsBytes(expected[worker].LinearExtendedSrgbRgba.AsSpan())
                    .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(result.LinearExtendedSrgbRgba.AsSpan())));
                Assert.NotSame(System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsArray(expected[worker].LinearExtendedSrgbRgba),
                    System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsArray(result.LinearExtendedSrgbRgba));
            }
            Assert.Equal(originals[worker], frames[worker].Pixels.Data);
        }
        Assert.True(cmm.GetDiagnostics().TransformCalls > frames.Length);
        Assert.Equal(0, cmm.GetDiagnostics().ActiveOperations);
        Assert.Equal(0, cmm.GetDiagnostics().NativeErrors);
    }

    [Theory]
    [InlineData("sRGB")]
    [InlineData("P3")]
    [InlineData("Adobe")]
    [InlineData("Rec709")]
    [InlineData("DciP3")]
    public void Built_in_grid_and_device_code_boundaries_match_native_half_bits(string name)
    {
        var profile = name switch
        {
            "P3" => BuiltInColorProfiles.DisplayP3(),
            "Adobe" => BuiltInColorProfiles.AdobeRgb(),
            "Rec709" => BuiltInColorProfiles.Rec709(),
            "DciP3" => BuiltInColorProfiles.DciP3(ProfileRole.Output),
            _ => BuiltInColorProfiles.Srgb(),
        };
        var rgb = new float[3 * (65 * 65 * 65 + 3 * 65536)];
        int index = 0;
        for (int r = 0; r <= 64; r++)
        for (int g = 0; g <= 64; g++)
        for (int b = 0; b <= 64; b++)
        {
            rgb[index++] = r / 64f;
            rgb[index++] = g / 64f;
            rgb[index++] = b / 64f;
        }
        for (int code = 0; code <= 65535; code++)
        {
            float edge = Math.Min((code + .5f) / 65535f, 1f);
            rgb[index++] = MathF.BitDecrement(edge);
            rgb[index++] = edge;
            rgb[index++] = Math.Min(MathF.BitIncrement(edge), 1f);
        }
        var random = new Random(174);
        for (int code = 0; code <= 65535; code++)
        {
            rgb[index++] = code / 65535f;
            rgb[index++] = (65535 - code) / 65535f;
            rgb[index++] = ((code * 71) & 65535) / 65535f;
        }
        while (index < rgb.Length) rgb[index++] = random.NextSingle();
        using var cmm = new LittleCmsEngine();
        var frame = Rendered(profile, rgb);
        var actual = CanonicalPreviewConverter.Convert(frame, cmm, 1).LinearExtendedSrgbRgba;
        Assert.Equal(0, cmm.GetDiagnostics().TransformCalls);
        var expected = CanonicalPreviewConverter.Convert(frame, new ForwardingEngine(cmm), 1).LinearExtendedSrgbRgba;
        for (int i = 0; i < actual.Length; i++)
            if (BitConverter.HalfToUInt16Bits(expected[i]) != BitConverter.HalfToUInt16Bits(actual[i]))
                Assert.Fail($"Component {i}: expected {expected[i]}, actual {actual[i]}");
    }

    // A forwarding implementation retains the real CMM and forces the converter's lease path.
    // It borrows the engine so disposal remains with the test that created it.
    private sealed class ForwardingEngine(IColorManagementEngine inner) : IColorManagementEngine
    {
        public int LeaseCalls { get; private set; }
        public CmmBuildIdentity Build => inner.Build;
        public ProfileValidationResult Validate(ColorProfileRef profile) => inner.Validate(profile);
        public IColorTransformLease Lease(ColorTransformRequest request)
        {
            LeaseCalls++;
            return inner.Lease(request);
        }
        public CmmDiagnosticsSnapshot GetDiagnostics() => inner.GetDiagnostics();
        public void Dispose() { }
    }

    private static float[] Transform(
        IColorManagementEngine cmm,
        ColorTransformRequest request,
        float[] source,
        out ColorTransformKey key)
    {
        float[] destination = new float[source.Length];
        using IColorTransformLease lease = cmm.Lease(request);
        key = lease.Key;
        lease.Apply(source, destination, source.Length / 3);
        return destination;
    }

    private static RenderedFrame Rendered(ColorProfileRef profile, params float[] rgb)
    {
        var pixels = new ImageBuffer(rgb.Length / 3, 1, rgb);
        var encoding = new CharacterizedPixelEncoding(
            profile,
            ColorReference.DisplayReferred,
            TransferState.ProfileEncoded,
            NumericRange.Normalized);
        var recipe = new OutputRecipe(
            ColorPipelineVersion.ManagedV2,
            profile,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            gamutPolicy: "test-vector",
            printLutIdentity: "",
            pixelProfileMismatch: false);
        return new RenderedFrame(
            pixels,
            encoding,
            recipe,
            new RenderFingerprint.Unavailable(FingerprintUnavailableReason.TransientPreview));
    }
}
