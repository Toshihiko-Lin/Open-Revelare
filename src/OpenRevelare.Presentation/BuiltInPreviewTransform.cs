using System.Buffers.Binary;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Presentation;

/// <summary>Managed equivalents of the exact bundled sRGB and Display P3 matrix/table profiles.</summary>
internal sealed class BuiltInPreviewTransform
{
    private static readonly BuiltInPreviewTransform Srgb = new(BuiltInColorProfiles.Srgb(ProfileRole.Output));
    private static readonly BuiltInPreviewTransform DisplayP3 = new(BuiltInColorProfiles.DisplayP3(ProfileRole.Output));
    private readonly ProfileIdentity _identity;
    private readonly float[] _decode;
    private readonly double _m00, _m01, _m02, _m10, _m11, _m12, _m20, _m21, _m22;

    public static BuiltInPreviewTransform? Find(ProfileIdentity identity) =>
        identity == Srgb._identity ? Srgb : identity == DisplayP3._identity ? DisplayP3 : null;

    private BuiltInPreviewTransform(ColorProfileRef profile)
    {
        _identity = profile.Identity;
        byte[] icc = profile.IccBytes.ToArray();
        var tags = IccRead.ParseTags(icc);
        var primaries = new double[3, 3];
        string[] xyz = ["rXYZ", "gXYZ", "bXYZ"];
        for (int column = 0; column < 3; column++)
            for (int row = 0; row < 3; row++)
                primaries[row, column] = BinaryPrimitives.ReadInt32BigEndian(
                    icc.AsSpan(tags[xyz[column]].Offset + 8 + row * 4, 4)) / 65536.0;

        double[,] matrix = ColorSpaces.Mul(ColorSpaces.Mul(ColorSpaces.Srgb.FromXyz(),
            ColorSpaces.Adaptation(ColorSpaces.D50, ColorSpaces.Srgb.White)), primaries);
        (_m00, _m01, _m02) = (matrix[0, 0], matrix[0, 1], matrix[0, 2]);
        (_m10, _m11, _m12) = (matrix[1, 0], matrix[1, 1], matrix[1, 2]);
        (_m20, _m21, _m22) = (matrix[2, 0], matrix[2, 1], matrix[2, 2]);
        _decode = BuildDecode(icc, tags);
    }

    private static float[] BuildDecode(byte[] icc, Dictionary<string, (int Offset, int Size)> tags)
    {
        // These profiles contain one shared 1024-entry 'curv', not a parametric TRC.
        // Match LittleCMS 2.19 cmsEvalToneCurveFloat -> cmsEvalToneCurve16 -> LinLerp1D.
        // Enumerating every 16-bit device code once removes interpolation from the hot loop.
        var tag = tags["rTRC"];
        if (!icc.AsSpan(tag.Offset, tag.Size).SequenceEqual(icc.AsSpan(tags["gTRC"].Offset, tags["gTRC"].Size)) ||
            !icc.AsSpan(tag.Offset, tag.Size).SequenceEqual(icc.AsSpan(tags["bTRC"].Offset, tags["bTRC"].Size)) ||
            !icc.AsSpan(tag.Offset, 4).SequenceEqual("curv"u8))
            throw new InvalidOperationException("Built-in preview profile must have identical sampled channel curves.");
        int count = BinaryPrimitives.ReadInt32BigEndian(icc.AsSpan(tag.Offset + 8, 4));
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
        return decode;
    }

    public void Pack(float[] rgb, Half[] rgba, int first, int count)
    {
        for (int pixel = first; pixel < first + count; pixel++)
        {
            int source = pixel * 3, destination = pixel * 4;
            double r = _decode[DeviceCode(rgb[source])];
            double g = _decode[DeviceCode(rgb[source + 1])];
            double b = _decode[DeviceCode(rgb[source + 2])];
            rgba[destination] = (Half)(_m00 * r + _m01 * g + _m02 * b);
            rgba[destination + 1] = (Half)(_m10 * r + _m11 * g + _m12 * b);
            rgba[destination + 2] = (Half)(_m20 * r + _m21 * g + _m22 * b);
            rgba[destination + 3] = (Half)1f;
        }
    }

    private static int DeviceCode(float value)
    {
        // cmsEvalToneCurveFloat saturates table inputs and rounds in double precision.
        // Srgb.LutIndex uses float arithmetic and would change half-code boundary cases.
        double code = value * 65535.0 + 0.5;
        return !(code > 0.0) ? 0 : code >= 65535.0 ? 65535 : (int)code;
    }
}
