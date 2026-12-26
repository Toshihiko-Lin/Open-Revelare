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
            if (!SupportedExtension(path)) return Support.UnsupportedSource;
            using var tif = TiffIO.OpenRead(path);
            return tif is null ? Support.UnsupportedSource : InspectScan(tif, path, region, out _, out _);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Support.UnsupportedSource; }
    }

    private static bool SupportedExtension(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".dng" or ".tif" or ".tiff";

    private static Support InspectScan(Tiff tif, string path, (double X, double Y, double W, double H)? region,
        out SourceRegion main, out SourceRegion window)
    {
        main = window = default;
        int Field(TiffTag tag, int fallback = 0) => tif.GetField(tag)?[0].ToInt() ?? fallback;
        bool scanner = ScannerDng.IsScannerDng(path);
        bool interleaved = scanner && ScannerDng.HasKnownInfrared(path);
        if (interleaved) ScannerDng.SelectImage(tif);
        else if (Field(TiffTag.SAMPLESPERPIXEL) is not (3 or 4) || Field(TiffTag.PHOTOMETRIC) != (int)Photometric.RGB)
            return scanner ? Support.NoInfraredChannel : Support.UnsupportedSource;

        int w = Field(TiffTag.IMAGEWIDTH), h = Field(TiffTag.IMAGELENGTH);
        main = SourceRegion.Resolve(region ?? (0, 0, 1, 1), w, h);
        if (interleaved) window = main;
        else
        {
            for (short page = 1; page <= 7 && tif.SetDirectory(page); page++)
            {
                if ((Field(TiffTag.SUBFILETYPE) & 1) != 0 || Field(TiffTag.SAMPLESPERPIXEL, 1) != 1 ||
                    Field(TiffTag.BITSPERSAMPLE) != 16 || Field(TiffTag.SAMPLEFORMAT, 1) != (int)SampleFormat.UINT ||
                    Field(TiffTag.PHOTOMETRIC) != (int)Photometric.MINISBLACK) continue;
                int iw = Field(TiffTag.IMAGEWIDTH), ih = Field(TiffTag.IMAGELENGTH);
                if (!MatchesScale(w, h, iw, ih)) continue;
                // Include partially covered IR pixels at both edges of an odd-sized cell.
                var r = main.Pixels;
                window = new(Rectangle.FromLTRB((int)((long)r.Left * iw / w), (int)((long)r.Top * ih / h),
                    (int)(((long)r.Right * iw + w - 1) / w), (int)(((long)r.Bottom * ih + h - 1) / h)), iw, ih);
                break;
            }
            if (window == default) return Support.NoInfraredChannel;
        }
        return (long)window.Pixels.Width * window.Pixels.Height > 100_000_000 ||
               (long)main.Pixels.Width * main.Pixels.Height > 100_000_000
            ? Support.RegionTooLarge : Support.Supported;
    }

    private static bool MatchesScale(int w, int h, int iw, int ih)
    {
        if (iw <= 0 || ih <= 0 || 4L * iw < w || 4L * ih < h ||
            Math.Abs((double)iw * h / ((double)ih * w) - 1) > .01) return false;
        if (iw < w) (w, h, iw, ih) = (iw, ih, w, h);
        int scale = (int)Math.Round((double)iw / w);
        return scale >= 1 && Math.Abs((long)w * scale - iw) <= scale / 2 &&
            Math.Abs((long)h * scale - ih) <= scale / 2;
    }

    public static DustMask Detect(string path, CancellationToken ct = default)
        => Detect(path, null, ct);

    public static DustMask Detect(string path, (double X, double Y, double W, double H)? region,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Four TIFF samples alone are not evidence of infrared: the fourth may be alpha.
        if (!SupportedExtension(path))
            throw new NotSupportedException(CoreText.T("红外除尘需要 VueScan RGBI DNG 或带独立红外页的 TIFF 文件。"));
        using var tif = TiffIO.OpenRead(path) ?? throw new IOException("Cannot open scanner image.");
        var support = InspectScan(tif, path, region, out var main, out var window);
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
        ReadPlane(tif, new Rectangle(left, top, width, height), plane, ct);
        cell.Offset(-left, -top);
        var mask = DetectWindow(plane, width, height, radius, cell, window.Bounds, ct);
        if (main == window) return mask;

        // Project before clipping so odd crop edges do not shift a half-resolution scan.
        var rgb = main.Pixels;
        var covered = new bool[checked(rgb.Width * rgb.Height)];
        mask.RelativeTo(main.Bounds).AddTo(covered, rgb.Width, rgb.Height);
        return CollectRuns(covered, rgb.Width, new Rectangle(0, 0, rgb.Width, rgb.Height), main.Bounds, ct);
    }

    private static void ReadPlane(Tiff tif, Rectangle area, float[] plane, CancellationToken ct)
    {
        int stride = (tif.GetField(TiffTag.SAMPLESPERPIXEL)?[0].ToInt() ?? 1) * sizeof(ushort);
        if (tif.IsTiled())
        {
            int tw = tif.GetField(TiffTag.TILEWIDTH)[0].ToInt();
            int th = tif.GetField(TiffTag.TILELENGTH)[0].ToInt();
            var tile = new byte[tif.TileSize()];
            for (int ty = area.Top / th * th; ty < area.Bottom; ty += th)
            for (int tx = area.Left / tw * tw; tx < area.Right; tx += tw)
            {
                ct.ThrowIfCancellationRequested();
                if (tif.ReadTile(tile, 0, tx, ty, 0, 0) < 0) throw new IOException("Cannot read infrared tile.");
                var part = Rectangle.Intersect(area, new Rectangle(tx, ty, tw, th));
                for (int y = part.Top; y < part.Bottom; y++)
                for (int x = part.Left; x < part.Right; x++)
                    plane[(y - area.Top) * area.Width + x - area.Left] =
                        BitConverter.ToUInt16(tile, ((y - ty) * tw + x - tx) * 2) / 65535f;
            }
            return;
        }
        var row = new byte[tif.ScanlineSize()];
        // Compressed strips may require sequential decoding from their first row.
        int first = TiffRuntime.CompressionOf(tif) == Compression.NONE ? area.Top
            : area.Top - area.Top % TiffRuntime.RowsPerStrip(tif);
        for (int y = first; y < area.Bottom; y++)
        {
            ct.ThrowIfCancellationRequested();
            if (!tif.ReadScanline(row, y)) throw new IOException("Cannot read infrared scanline.");
            if (y < area.Top) continue;
            for (int x = area.Left; x < area.Right; x++)
                plane[(y - area.Top) * area.Width + x - area.Left] =
                    BitConverter.ToUInt16(row, (x + 1) * stride - 2) / 65535f;
        }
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
        return CollectRuns(detected, width, cell, bounds, ct);

        float Sample(int i) => float.IsFinite(plane[i]) ? Math.Clamp(plane[i], 0, 1) : 0;
    }

    private static DustMask CollectRuns(bool[] detected, int width, Rectangle cell,
        (double X, double Y, double W, double H) bounds, CancellationToken ct)
    {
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
    }
}
