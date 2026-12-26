using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

/// <summary>
/// The linear DNG export. A writer nobody can read is worth nothing, so the central test does not
/// inspect our own tags — it hands the file to LibRaw, a decoder that had no part in writing it, and
/// checks that what comes back is the linear light that went in.
/// </summary>
public sealed class LinearDngTests
{
    /// <summary>A display-referred frame: sRGB-encoded, the way a finished render arrives here.</summary>
    [Fact]
    public void Scene_linear_DNG_has_independent_preview_and_exact_float_raw_tags_and_samples()
    {
        string path = NewPath();
        float[] samples = [0, .18f, 1, 13.52f, 16, 20, -1, float.NaN, float.PositiveInfinity];
        var raw = new ImageBuffer(3, 1, [.. samples]);
        var preview = Encoded(2, 2, (_, _) => (1, .5f, 0));
        LinearDng.WriteSceneLinear(raw, preview, ColorPipeline.Working, ColorSpaces.Srgb, path, "Test model");
        Assert.Equal(samples, raw.Data);
        Assert.True(LinearDng.IsOpenRevelareLinearPositiveDng(path));
        Assert.False(LinearDng.IsOpenRevelareLinearPositiveDng(path + ".missing"));
        byte[] file = File.ReadAllBytes(path);
        int Int(int offset) => BitConverter.ToInt32(file, offset);
        int Short(int offset) => BitConverter.ToUInt16(file, offset);
        int Tag(int directory, int tag, int type, int count)
        {
            int entry = Enumerable.Range(0, Short(directory)).Select(i => directory + 2 + 12 * i)
                .Single(offset => Short(offset) == tag);
            Assert.Equal(type, Short(entry + 2));
            Assert.Equal(count, Int(entry + 4));
            int size = type switch { 3 => 2, 4 => 4, 5 or 10 => 8, _ => 1 };
            return count * size <= 4 ? entry + 8 : Int(entry + 8);
        }
        int root = Int(4), main = Int(Tag(root, 330, 4, 1));
        foreach (int tag in new[] { 50706, 50707 })
            Assert.Equal(0x0401, Int(Tag(root, tag, 1, 4)));
        Assert.Equal(1, Int(Tag(root, 254, 4, 1)));
        Assert.Equal(0, Int(Tag(main, 254, 4, 1)));
        Assert.Equal(0, Short(Tag(root, 50879, 3, 1)));
        Assert.Equal(23, Short(Tag(root, 50778, 3, 1)));
        Assert.Equal(1, Int(Tag(root, 51110, 4, 1)));
        Assert.Equal(34892, Short(Tag(main, 262, 3, 1)));
        Assert.Equal(1, Short(Tag(main, 259, 3, 1)));
        Assert.Equal(36, Int(Tag(main, 279, 4, 1)));
        void Rational(int offset, int numerator)
        {
            Assert.Equal(numerator, Int(offset));
            Assert.Equal(1_000_000, Int(offset + 4));
        }
        Rational(Tag(root, 50730, 10, 1), 4_000_000);
        Rational(Tag(root, 50734, 5, 1), 1_000_000);
        double[,] matrix = ColorSpaces.Invert3(ColorSpaces.ToXyzD50(ColorPipeline.Working));
        for (int i = 0; i < 9; i++)
            Rational(Tag(root, 50721, 10, 9) + 8 * i, (int)Math.Round(matrix[i / 3, i % 3] * 1_000_000));
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(8, Short(Tag(root, 258, 3, 3) + 2 * i));
            Assert.Equal(32, Short(Tag(main, 258, 3, 3) + 2 * i));
            Assert.Equal(3, Short(Tag(main, 339, 3, 3) + 2 * i));
            Assert.Equal(1, Int(Tag(main, 50717, 4, 3) + 4 * i));
            Rational(Tag(main, 50714, 5, 3) + 8 * i, 0);
            Rational(Tag(root, 50728, 5, 3) + 8 * i, 1_000_000);
        }
        int thumb = Int(Tag(root, 273, 4, 1));
        Assert.Equal(new byte[] { 255, 128, 0 }, file[thumb..(thumb + 3)]);
        var icc = IccProfiles.Build(ColorSpaces.Srgb);
        int profile = Tag(root, 34675, 7, icc.Length);
        Assert.Equal(icc, file[profile..(profile + icc.Length)]);
        Assert.Contains(LinearDng.LinearPositiveMarker, System.Text.Encoding.ASCII.GetString(file));
        int strip = Int(Tag(main, 273, 4, 1));
        for (int i = 0; i < samples.Length; i++)
            Assert.Equal(float.IsFinite(samples[i]) && samples[i] > 0 ? samples[i] / 16 : 0,
                BitConverter.ToSingle(file, strip + i * 4));
        LinearDng.Write(preview, ColorSpaces.Srgb, path);
        Assert.False(LinearDng.IsOpenRevelareLinearPositiveDng(path));
    }

    [Fact]
    public void Scene_strip_checks_the_end_offset_before_narrowing_the_byte_count()
    {
        Assert.Equal(12u, LinearDng.SceneStripBytes(uint.MaxValue - 12, 3));
        Assert.Throws<InvalidOperationException>(() => LinearDng.SceneStripBytes(uint.MaxValue - 11, 3));
        Assert.Throws<InvalidOperationException>(() => LinearDng.SceneStripBytes(1024, 1 << 30));
    }

    private static ImageBuffer Encoded(int w, int h, Func<int, int, (float R, float G, float B)> f)
    {
        var img = new ImageBuffer(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = f(x, y);
                int i = (y * w + x) * 3;
                img.Data[i] = r; img.Data[i + 1] = g; img.Data[i + 2] = b;
            }
        return img;
    }

    private static string NewPath() =>
        Path.Combine(TestDataIsolation.ExportRoot, $"linear-{Guid.NewGuid():N}.dng");

    [Fact]
    public void Both_image_directories_use_the_required_long_type_for_new_subfile_type()
    {
        string path = NewPath();
        LinearDng.Write(Encoded(64, 48, (_, _) => (0.5f, 0.5f, 0.5f)), ColorSpaces.Srgb, path);
        byte[] bytes = File.ReadAllBytes(path);
        int root = BitConverter.ToInt32(bytes, 4);
        int main = 0;
        for (int i = 0; i < BitConverter.ToUInt16(bytes, root); i++)
        {
            int entry = root + 2 + i * 12;
            if (BitConverter.ToUInt16(bytes, entry) == 330) main = BitConverter.ToInt32(bytes, entry + 8);
        }
        Assert.True(main > 0);
        foreach ((int offset, uint value) in new[] { (root, 1u), (main, 0u) })
        {
            // Sorted IFDs put NewSubfileType first; TIFF 6.0 specifies LONG, count 1.
            int entry = offset + 2;
            Assert.Equal(254, BitConverter.ToUInt16(bytes, entry));
            Assert.Equal(4, BitConverter.ToUInt16(bytes, entry + 2));
            Assert.Equal(1u, BitConverter.ToUInt32(bytes, entry + 4));
            Assert.Equal(value, BitConverter.ToUInt32(bytes, entry + 8));
        }
    }

    [Fact]
    public void Requests_the_finished_render_as_the_raw_readers_starting_point()
    {
        string path = NewPath();
        LinearDng.Write(Encoded(64, 48, (_, _) => (0.5f, 0.25f, 0.75f)), ColorSpaces.Srgb, path);

        byte[] bytes = File.ReadAllBytes(path);
        int root = BitConverter.ToInt32(bytes, 4);
        var entries = new Dictionary<int, (ushort Type, uint Count, uint Value)>();
        for (int i = 0; i < BitConverter.ToUInt16(bytes, root); i++)
        {
            int entry = root + 2 + i * 12;
            entries.Add(BitConverter.ToUInt16(bytes, entry),
                (BitConverter.ToUInt16(bytes, entry + 2), BitConverter.ToUInt32(bytes, entry + 4),
                 BitConverter.ToUInt32(bytes, entry + 8)));
        }

        Assert.Equal(((ushort)3, 1u, 1u), entries[50879]); // ColorimetricReference: output-referred
        Assert.Equal(((ushort)4, 1u, 1u), entries[51110]); // DefaultBlackRender: none
        var (type, count, offset) = entries[50940];       // ProfileToneCurve: identity
        Assert.Equal((11, 4u), ((int)type, count));
        Assert.Equal(new[] { 0f, 0f, 1f, 1f },
            Enumerable.Range(0, 4).Select(i => BitConverter.ToSingle(bytes, (int)offset + i * 4)));
    }

    [Fact]
    public void Writes_a_file_libraw_can_decode()
    {
        string path = NewPath();
        ImageBuffer src = Encoded(64, 48, (x, y) => (x / 64f, y / 48f, 0.5f));

        LinearDng.Write(src, ColorSpaces.Srgb, path);
        ImageBuffer decoded = RawDecode.DecodeRaw(path);

        Assert.Equal((64, 48), (decoded.Width, decoded.Height));
    }

    /// <summary>
    /// The point of the format: the file holds LINEAR light, not the encoded values on screen. A
    /// mid-grey sRGB 0.5 is 0.2140 of the light, and that is what a reader must find.
    /// </summary>
    ///
    /// <remarks>
    /// The test frames are at least 32 px on a side because LibRaw refuses anything under 22 —
    /// its own sanity floor for a raw file, reached before it looks at a single tag. The written
    /// file is well-formed below that; nothing can read it back here to prove it.
    /// </remarks>
    [Fact]
    public void Carries_linear_light_rather_than_the_display_encoding()
    {
        string path = NewPath();
        LinearDng.Write(Encoded(32, 32, (_, _) => (0.5f, 0.5f, 0.5f)), ColorSpaces.Srgb, path);

        ImageBuffer decoded = RawDecode.DecodeRaw(path);

        float expected = Srgb.SrgbToLinear(0.5f);
        int centre = ((16 * decoded.Width) + 16) * 3;
        Assert.Equal(expected, decoded.Data[centre], 3);
        Assert.Equal(expected, decoded.Data[centre + 1], 3);
        Assert.Equal(expected, decoded.Data[centre + 2], 3);
    }

    /// <summary>Black and white have to land exactly on the ends, or every subsequent grade in the
    /// host starts from a file that cannot reach them.</summary>
    [Fact]
    public void Puts_black_at_zero_and_white_at_full_scale()
    {
        string path = NewPath();
        // Left half black, right half white.
        LinearDng.Write(Encoded(64, 32, (x, _) => x < 32 ? (0f, 0f, 0f) : (1f, 1f, 1f)),
                        ColorSpaces.Srgb, path);

        ImageBuffer decoded = RawDecode.DecodeRaw(path);

        int black = ((16 * decoded.Width) + 8) * 3;
        int white = ((16 * decoded.Width) + 56) * 3;
        Assert.Equal(0f, decoded.Data[black], 4);
        Assert.Equal(1f, decoded.Data[white], 4);
    }

    /// <summary>
    /// The colour tags are what make the numbers mean something to a host. ColorMatrix1 is XYZ(D50)
    /// → the output space, so applying it to the space's own white point must give a neutral: if it
    /// is transposed or inverted the wrong way, this is where it shows.
    /// </summary>
    [Theory]
    [InlineData("sRGB")]
    [InlineData("AdobeRGB")]
    [InlineData("DisplayP3")]
    public void States_a_colour_matrix_that_turns_d50_white_into_a_neutral(string spaceName)
    {
        ColorSpaceDef space = ColorSpaces.ByName(spaceName, ColorSpaces.Srgb);
        double[,] xyzToSpace = ColorSpaces.Invert3(ColorSpaces.ToXyzD50(space));

        // D50 as XYZ (Y = 1), the illuminant the matrix is declared against.
        double[] d50 = ColorSpaces.Apply(xyzToSpace, [0.9642, 1.0000, 0.8249]);

        Assert.Equal(d50[0], d50[1], 3);
        Assert.Equal(d50[1], d50[2], 3);
    }

    /// <summary>
    /// The embedded preview is display-referred in the ROLL's output space, so it carries that
    /// space's profile — without it a file browser reads an Adobe RGB or P3 roll's thumbnail as
    /// sRGB and shows it undersaturated. Checked by the profile's own signature rather than by
    /// re-parsing the IFD: what matters is that the bytes are in the file and the file still
    /// decodes (which the tests above establish), not where exactly the tag sits.
    /// </summary>
    [Theory]
    [InlineData("sRGB")]
    [InlineData("AdobeRGB")]
    [InlineData("DisplayP3")]
    public void Tags_the_preview_with_the_output_spaces_profile(string spaceName)
    {
        string path = NewPath();
        ColorSpaceDef space = ColorSpaces.ByName(spaceName, ColorSpaces.Srgb);

        LinearDng.Write(Encoded(64, 48, (_, _) => (0.5f, 0.5f, 0.5f)), space, path);

        byte[] file = File.ReadAllBytes(path);
        byte[] profile = IccProfiles.Build(space);
        Assert.Contains("acsp"u8.ToArray(), Window(file));          // an ICC profile is in there
        Assert.True(IndexOf(file, profile) >= 0, "the space's own profile bytes are not in the file");
    }

    /// <summary>Every 4-byte window of the file, for a signature search.</summary>
    private static IEnumerable<byte[]> Window(byte[] file)
    {
        for (int i = 0; i + 4 <= file.Length; i++) yield return file[i..(i + 4)];
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && haystack[i + j] == needle[j]) j++;
            if (j == needle.Length) return i;
        }
        return -1;
    }

    [Fact]
    public void Leaves_the_buffer_it_was_given_untouched()
    {
        string path = NewPath();
        ImageBuffer src = Encoded(32, 32, (_, _) => (0.5f, 0.25f, 0.75f));
        float[] before = (float[])src.Data.Clone();

        LinearDng.Write(src, ColorSpaces.Srgb, path);

        Assert.Equal(before, src.Data);
    }
}
