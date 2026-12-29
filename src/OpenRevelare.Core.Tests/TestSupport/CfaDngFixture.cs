namespace OpenRevelare.Tests;

internal static class CfaDngFixture
{
    // Independent, minimal TIFF/DNG fixture: RGGB, constant per-channel sensor values,
    // deliberately non-unit as-shot WB, and a vendor crop smaller than the sensor.
    internal static void WriteBayerDng(string path, int width = 160, int height = 128, bool textured = false, ushort blackLevel = 0)
        => WriteCfaDng(path, width, height, blackLevel, signal: textured ? (x, y) => (x * 17 + y * 29) % 1000 : null);

    internal static void WriteCfaDng(string path, int width, int height, ushort blackLevel = 0,
        ushort orientation = 1, bool xTrans = false, Func<int, int, int>? signal = null, bool includeExposure = false)
    {
        byte[] cfa = xTrans
            ? [1, 2, 1, 1, 0, 1,
               0, 1, 0, 2, 1, 2,
               1, 2, 1, 1, 0, 1,
               1, 0, 1, 1, 2, 1,
               2, 1, 2, 0, 1, 0,
               1, 0, 1, 1, 2, 1]
            : [0, 1, 1, 2];
        ushort period = xTrans ? (ushort)6 : (ushort)2;
        byte[] Shorts(params ushort[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();
        byte[] Longs(params uint[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();
        var entries = new List<(ushort Tag, ushort Type, uint Count, byte[] Data)>
        {
            (256, 4, 1, Longs((uint)width)), (257, 4, 1, Longs((uint)height)),
            (258, 3, 1, Shorts(16)), (259, 3, 1, Shorts(1)),
            (262, 3, 1, Shorts(32803)),
            (271, 2, 10, System.Text.Encoding.ASCII.GetBytes("Synthetic\0")),
            (272, 2, 6, System.Text.Encoding.ASCII.GetBytes("Bayer\0")),
            (273, 4, 1, Longs(0)), (274, 3, 1, Shorts(orientation)), (277, 3, 1, Shorts(1)),
            (278, 4, 1, Longs((uint)height)), (279, 4, 1, Longs((uint)(width * height * 2))),
            (284, 3, 1, Shorts(1)), (33421, 3, 2, Shorts(period, period)),
            (33422, 1, (uint)cfa.Length, cfa),
            (50706, 1, 4, new byte[] { 1, 4, 0, 0 }),
            (50713, 3, 2, Shorts(1, 1)), (50714, 5, 1, Longs(blackLevel, 1)),
            (50717, 4, 1, Longs(65535)),
            (50719, 4, 2, Longs(8, 6)), (50720, 4, 2, Longs((uint)(width - 16), (uint)(height - 12))),
            (50721, 10, 9, Longs(1,1, 0,1, 0,1, 0,1, 1,1, 0,1, 0,1, 0,1, 1,1)),
            (50728, 5, 3, Longs(1,2, 1,1, 1,3)),
            (50778, 3, 1, Shorts(21)),
        };
        if (includeExposure)
        {
            // EXIF IFD with ExposureTime (1/4 s) and ISOSpeedRatings (100).
            int offset = 8 + 2 + (entries.Count + 1) * 12 + 4 + entries.Where(e => e.Data.Length > 4).Sum(e => e.Data.Length);
            entries.Add((34665, 4, 1, Longs((uint)offset)));
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0 });
        writer.Write((ushort)entries.Count);
        int extra = 8 + 2 + entries.Count * 12 + 4;
        int pixels = extra + entries.Where(e => e.Data.Length > 4).Sum(e => e.Data.Length);
        if (includeExposure) pixels += 38;
        foreach (var (tag, type, count, data) in entries)
        {
            writer.Write(tag); writer.Write(type); writer.Write(count);
            if (tag == 273) writer.Write((uint)pixels);
            else if (data.Length <= 4) { writer.Write(data); writer.Write(new byte[4 - data.Length]); }
            else { writer.Write((uint)extra); extra += data.Length; }
        }
        writer.Write(0u);
        foreach (var e in entries.Where(e => e.Data.Length > 4)) writer.Write(e.Data);
        if (includeExposure)
        {
            writer.Write(Shorts(2, 33434, 5)); writer.Write(Longs(1, (uint)(pixels - 8)));
            writer.Write(Shorts(34855, 3)); writer.Write(Longs(1, 100, 0));
            writer.Write(Longs(1, 4));
        }
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                writer.Write((ushort)((cfa[y % period * period + x % period] + 1) * 10000
                    + (signal?.Invoke(x, y) ?? 0) + blackLevel));
        File.WriteAllBytes(path, stream.ToArray());
    }
}
