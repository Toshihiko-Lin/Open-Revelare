using BitMiracle.LibTiff.Classic;
using System.Drawing;

namespace OpenRevelare.Core;

/// <summary>Dust detection from the independently acquired infrared plane of a scanner RGBI file.</summary>
public static class InfraredDust
{
    public enum Support { Supported, UnsupportedSource, NoInfraredChannel, RegionTooLarge }

    public static bool HasSupportedInfrared(string path) => InspectSupport(path) == Support.Supported;

    public static bool HasSupportedInfrared(string path, (double X, double Y, double W, double H)? region)
        => InspectSupport(path, region) == Support.Supported;

    /// <summary>Inspect metadata only; never treat an arbitrary fourth sample as infrared.</summary>
    public static Support InspectSupport(string path, (double X, double Y, double W, double H)? region = null)
    {
        try
        {
            if (!ScannerDng.IsScannerDng(path)) return Support.UnsupportedSource;
            using var tif = TiffIO.OpenInput(path);
            return tif is null ? Support.UnsupportedSource : InspectScan(tif, path, region, out _);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Support.UnsupportedSource; }
    }

    private static Support InspectScan(Tiff tif, string path, (double X, double Y, double W, double H)? region,
        out SourceRegion window)
    {
        window = default;
        if (tif.GetField(TiffTag.SAMPLESPERPIXEL)?[0].ToInt() != 4 || !ScannerDng.HasKnownInfrared(path))
            return Support.NoInfraredChannel;
        int width = tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        int height = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        window = SourceRegion.Resolve(region ?? (0, 0, 1, 1), width, height);
        return (long)window.Pixels.Width * window.Pixels.Height > 100_000_000
            ? Support.RegionTooLarge : Support.Supported;
    }

    public static DustMask Detect(string path, CancellationToken ct = default)
        => Detect(path, null, ct);

    public static DustMask Detect(string path, (double X, double Y, double W, double H)? region,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Four TIFF samples alone are not evidence of infrared: the fourth may be alpha.
        if (!ScannerDng.IsScannerDng(path))
            throw new NotSupportedException(CoreText.T("红外除尘需要 VueScan 的 16 位 RGBI DNG 文件。"));
        using var tif = TiffIO.OpenInput(path) ?? throw new IOException("Cannot open scanner image.");
        var support = InspectScan(tif, path, region, out var window);
        if (support == Support.RegionTooLarge)
            throw new NotSupportedException(CoreText.T("当前图像或区域超过红外除尘的 1 亿像素上限。"));
        if (support != Support.Supported)
            throw new NotSupportedException(CoreText.T("此扫描文件没有红外通道。"));

        // One extra pixel lets a defect just outside the cell contribute its fringe.
        Rectangle cell = window.Pixels;
        int radius = Radius(cell.Width, cell.Height), pad = radius + 1;
        int left = Math.Max(0, cell.Left - pad), top = Math.Max(0, cell.Top - pad);
        int width = (int)Math.Min(window.FullWidth, (long)cell.Right + pad) - left;
        int height = (int)Math.Min(window.FullHeight, (long)cell.Bottom + pad) - top;
        var plane = new float[checked(width * height)];
        var row = new byte[tif.ScanlineSize()];
        for (int y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            if (!tif.ReadScanline(row, top + y)) throw new IOException("Cannot read infrared scanline.");
            for (int x = 0; x < width; x++)
                plane[y * width + x] = BitConverter.ToUInt16(row, (left + x) * 8 + 6) / 65535f;
        }
        cell.Offset(-left, -top);
        return DetectWindow(plane, width, height, radius, cell, window.Bounds, ct);
    }

    private static int Radius(int width, int height) => Math.Clamp(Math.Min(width, height) / 100, 4, 32);

    /// <summary>Find local IR absorption, rejecting broad shading. Samples are linear transmission.</summary>
    public static DustMask Detect(float[] plane, int width, int height, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plane);
        if (width <= 0 || height <= 0 || (long)width * height != plane.Length)
            throw new ArgumentException("Invalid infrared plane dimensions.");
        return DetectWindow(plane, width, height, Radius(width, height),
            new Rectangle(0, 0, width, height), (0, 0, 1, 1), ct);
    }

    private static DustMask DetectWindow(float[] plane, int width, int height, int radius,
        Rectangle cell, (double X, double Y, double W, double H) bounds, CancellationToken ct)
    {
        // Separable box background needs one float buffer rather than a full double integral image.
        var horizontal = new float[plane.Length];
        for (int y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            double sum = 0;
            int start = y * width;
            for (int x = 0; x < Math.Min(width, radius); x++) sum += Sample(start + x);
            for (int x = 0; x < width; x++)
            {
                if (x + radius < width) sum += Sample(start + x + radius);
                if (x - radius - 1 >= 0) sum -= Sample(start + x - radius - 1);
                horizontal[start + x] = (float)(sum / (Math.Min(width - 1, x + radius) - Math.Max(0, x - radius) + 1));
            }
        }
        var sums = new double[width];
        for (int y = 0; y < Math.Min(height, radius); y++)
            for (int x = 0; x < width; x++) sums[x] += horizontal[y * width + x];
        var detected = new bool[plane.Length];
        for (int y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 1;
            for (int x = 0; x < width; x++)
            {
                if (y + radius < height) sums[x] += horizontal[(y + radius) * width + x];
                if (y - radius - 1 >= 0) sums[x] -= horizontal[(y - radius - 1) * width + x];
                float value = plane[y * width + x];
                double background = sums[x] / count;
                if (float.IsFinite(value) && value >= 0 && background - value > Math.Max(.025, background * .18))
                    // Include the defect fringe, without enlarging the selection on every pass.
                    for (int yy = Math.Max(0, y - 1); yy <= Math.Min(height - 1, y + 1); yy++)
                        for (int xx = Math.Max(0, x - 1); xx <= Math.Min(width - 1, x + 1); xx++)
                            detected[yy * width + xx] = true;
            }
        }
        var runs = new List<DustMask.Run>();
        int pixels = 0;
        for (int y = cell.Top; y < cell.Bottom; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = cell.Left; x < cell.Right;)
            {
                if (!detected[y * width + x]) { x++; continue; }
                int start = x++;
                while (x < cell.Right && detected[y * width + x]) x++;
                pixels += x - start;
                if (pixels > 4_000_000 || runs.Count >= 1_000_000)
                    throw new NotSupportedException(CoreText.T("红外异常区域过多，请检查胶片是否适合红外除尘。"));
                runs.Add(new(y - cell.Top, start - cell.Left, x - cell.Left));
            }
        }
        return new DustMask(cell.Width, cell.Height, bounds, runs);

        float Sample(int i) => float.IsFinite(plane[i]) ? Math.Clamp(plane[i], 0, 1) : 0;
    }
}
