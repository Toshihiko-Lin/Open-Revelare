using System.Buffers.Binary;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Presentation;

/// <summary>Managed equivalents of the exact bundled matrix/TRC profiles.</summary>
internal sealed class BuiltInPreviewTransform
{
    private static readonly BuiltInPreviewTransform Srgb = new(BuiltInColorProfiles.Srgb(ProfileRole.Output));
    private static readonly BuiltInPreviewTransform DisplayP3 = new(BuiltInColorProfiles.DisplayP3(ProfileRole.Output));
    private static readonly BuiltInPreviewTransform Adobe = new(BuiltInColorProfiles.AdobeRgb());
    private static readonly BuiltInPreviewTransform Rec709 = new(BuiltInColorProfiles.Rec709());
    private static readonly BuiltInPreviewTransform DciP3 = new(BuiltInColorProfiles.DciP3(ProfileRole.Output));
    private readonly double _gamma;
    private readonly ProfileIdentity _identity;
    private readonly float[]? _decode;
    private readonly double _m00, _m01, _m02, _m10, _m11, _m12, _m20, _m21, _m22;

    public static BuiltInPreviewTransform? Find(ProfileIdentity identity) =>
        identity == Srgb._identity ? Srgb : identity == DisplayP3._identity ? DisplayP3 :
        identity == Adobe._identity ? Adobe : identity == Rec709._identity ? Rec709 :
        identity == DciP3._identity ? DciP3 : null;

    // Power curves have a different negative/extended domain in the CMM.
    public bool Supports(ReadOnlySpan<float> rgb) =>
        _decode is not null || !rgb.ContainsAnyExceptInRange(0f, 1f);

    private const double XyzScale = 65535.0 / 32768;

    private BuiltInPreviewTransform(ColorProfileRef profile)
    {
        _identity = profile.Identity;
        byte[] icc = profile.IccBytes.ToArray();
        var tags = IccRead.ParseTags(icc);
        var matrix = new double[3, 3];
        string[] xyz = ["rXYZ", "gXYZ", "bXYZ"];
        for (int column = 0; column < 3; column++)
            for (int row = 0; row < 3; row++)
                matrix[row, column] = BinaryPrimitives.ReadInt32BigEndian(
                    icc.AsSpan(tags[xyz[column]].Offset + 8 + row * 4, 4)) / 65536.0;

        // The ICC matrix stage writes normalized float PCS. The XYZ float formatter
        // expands that rounded value before the D50 -> D65 transform. Combining
        // these matrices (even for sRGB) changes Half bits near rounding boundaries.
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++) matrix[i, j] /= XyzScale;
        (_m00, _m01, _m02) = (matrix[0, 0], matrix[0, 1], matrix[0, 2]);
        (_m10, _m11, _m12) = (matrix[1, 0], matrix[1, 1], matrix[1, 2]);
        (_m20, _m21, _m22) = (matrix[2, 0], matrix[2, 1], matrix[2, 2]);
        var tag = tags["rTRC"];
        if (!icc.AsSpan(tag.Offset, tag.Size).SequenceEqual(icc.AsSpan(tags["gTRC"].Offset, tags["gTRC"].Size)) ||
            !icc.AsSpan(tag.Offset, tag.Size).SequenceEqual(icc.AsSpan(tags["bTRC"].Offset, tags["bTRC"].Size)) ||
            !icc.AsSpan(tag.Offset, 4).SequenceEqual("curv"u8))
            throw new InvalidOperationException("Built-in preview profile must have identical sampled channel curves.");
        int count = BinaryPrimitives.ReadInt32BigEndian(icc.AsSpan(tag.Offset + 8, 4));
        if (count == 1)
        {
            _gamma = BinaryPrimitives.ReadUInt16BigEndian(icc.AsSpan(tag.Offset + 12, 2)) / 256.0;
            return;
        }
        if (count != 1024) throw new InvalidOperationException("Built-in preview curve changed.");
        var samples = new ushort[count];
        for (int i = 0; i < count; i++)
            samples[i] = BinaryPrimitives.ReadUInt16BigEndian(icc.AsSpan(tag.Offset + 12 + i * 2, 2));
        var decode = new float[65536];
        for (int code = 0; code < 65535; code++)
        {
            int position = (count - 1) * code;
            position += (position + 0x7fff) / 0xffff;
            int cell = position >> 16;
            int value = samples[cell] + (((samples[cell + 1] - samples[cell]) * (position & 0xffff) + 0x8000) >> 16);
            decode[code] = (float)(value / 65535.0);
        }
        decode[65535] = samples[^1] / 65535f;
        _decode = decode;
    }

    public void Pack(float[] rgb, Half[] rgba, int first, int count)
    {
        int source = first * 3, dest = first * 4;
        int end = source + count * 3;
        for (; source < end; source += 3, dest += 4)
        {
            double r = Decode(rgb[source]), g = Decode(rgb[source + 1]), b = Decode(rgb[source + 2]);
            float x = Xyz(_m00 * r + _m01 * g + _m02 * b);
            float y = Xyz(_m10 * r + _m11 * g + _m12 * b);
            float z = Xyz(_m20 * r + _m21 * g + _m22 * b);
            CanonicalPreviewConverter.PackXyz(rgba, dest, x, y, z);
        }
    }

    private static float Xyz(double v) => (float)((float)v * XyzScale);

    private float Decode(float v) => _decode is { } lut ? lut[DeviceCode(v)] : (float)Math.Pow(v, _gamma);

    private static int DeviceCode(float value)
    {
        // LittleCMS _cmsQuickFloorWord rounds to 16.16 before dropping the
        // fraction. Using an unsigned shift lets us omit its signed-word bias.
        double code = value * 65535.0 + 0.5;
        if (!(code > 0)) return 0;
        if (code >= 65535) return 65535;
        const double fixedPointBias = 1.5 * (1L << 36);
        return (int)((uint)BitConverter.DoubleToInt64Bits(code + fixedPointBias) >> 16);
    }
}
