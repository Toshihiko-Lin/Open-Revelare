using System.Runtime.InteropServices;
using BitMiracle.LibTiff.Classic;

using RegionRequest = OpenRevelare.Core.TiffIO.RegionRequest;

namespace OpenRevelare.Core;

internal static class TiffRegionDecoder
{
    /// <summary>
    /// The pixels a decode produces, in source coordinates: a crop box and an integer box
    /// factor. Resolved from a <see cref="RegionRequest"/> against the file's dimensions with the
    /// SAME arithmetic as <see cref="Geometry.ApplyCrop"/> and <see cref="Resample.BoxFactor"/>,
    /// so that decoding a window and decoding the whole frame then cropping and boxing it land on
    /// the same pixel grid — every Stage-1 measurement is taken on the preview, so a grid that
    /// moved with the decode path would silently move the numbers.
    /// </summary>
    internal readonly record struct SampleWindow(int X0, int Y0, int X1, int Y1, int Factor)
    {
        public int OutWidth => (X1 - X0) / Factor;
        public int OutHeight => (Y1 - Y0) / Factor;

        public static SampleWindow Whole(int width, int height) => new(0, 0, width, height, 1);

        /// <summary>One window per requested crop and edge, in request order; the whole frame
        /// at full resolution when there is no request.</summary>
        public static SampleWindow[] Resolve(int width, int height, RegionRequest[]? region)
        {
            if (region is null) return new[] { Whole(width, height) };
            return region.SelectMany(r => ResolveOne(width, height, r)).ToArray();
        }

        private static SampleWindow[] ResolveOne(int width, int height, RegionRequest r)
        {
            if (r.MaxEdges is not { Length: > 0 })
                throw new ArgumentException("a region request needs at least one edge", nameof(r));
            var rect = r.Rect;
            // Geometry.ApplyCrop, verbatim — including its refusal of an empty crop.
            int x0 = Math.Max(0, (int)Math.Round(rect.X * width));
            int y0 = Math.Max(0, (int)Math.Round(rect.Y * height));
            int x1 = Math.Min(width, (int)Math.Round((rect.X + rect.W) * width));
            int y1 = Math.Min(height, (int)Math.Round((rect.Y + rect.H) * height));
            if (x1 <= x0 || y1 <= y0)
                throw new ArgumentException($"crop rect {rect} yields empty region for {width}×{height}");
            var windows = new SampleWindow[r.MaxEdges.Length];
            for (int k = 0; k < windows.Length; k++)
            {
                int factor = r.MaxEdges[k] > 0 ? Resample.BoxFactor(x1 - x0, y1 - y0, r.MaxEdges[k]) : 1;
                windows[k] = new SampleWindow(x0, y0, x1, y1, factor);
            }
            return windows;
        }
    }

    /// <summary>A per-row hook on the decoded, scaled samples of one window row — <c>count</c>
    /// pixels, interleaved RGB — before they are stored or averaged.</summary>
    internal delegate void RowTransform(Span<float> rgb, int count);

    /// <summary>
    /// A row transform bound to the thread that asked for it, plus whatever must be released
    /// when that thread is done with it. A stateless transform (the v1 TRC/matrix, sRGB) has no
    /// owner; a LittleCMS lease is thread-affine and IS the owner.
    /// </summary>
    internal readonly record struct RowStage(RowTransform? Transform, IDisposable? Owner);

    /// <summary>Makes the <see cref="RowStage"/> for the calling thread. Called once per worker.</summary>
    internal delegate RowStage RowStageFactory();

    /// <summary>
    /// The one scanline loop every TIFF decode here runs through.
    ///
    /// Reads the rows the windows cover, scales each sample to its encoded range (1/255, 1/65535,
    /// or 1.0 for IEEE float), hands the row's crop segment to the row transform, then for each
    /// window either stores it (factor 1) or folds it into that window's box accumulator. The
    /// accumulator is <see cref="Resample.Box"/> unrolled: the same float sums in the same order
    /// (row by row, left to right within a row) and the same final multiply by <c>1/factor²</c>,
    /// so the result is bit-identical to boxing a full decode — that identity is what lets a
    /// split scan or a preview be decoded WITHOUT the full frame ever existing.
    ///
    /// Several windows share one pass, including independent or overlapping crops and multiple
    /// sizes of each. A scanline is decoded and its active crop span is colour-converted once,
    /// then distributed to each window's accumulator.
    ///
    /// IN PARALLEL, by bands of rows, when the file lets rows be reached without decoding
    /// everything above them (<see cref="ParallelBands"/>). Each band has its own LibTiff handle
    /// (a <see cref="Tiff"/> is not thread-safe) and its own <see cref="RowStage"/> (a LittleCMS
    /// lease is thread-affine). Band boundaries respect every active window's box grid, so each
    /// output row's sum is formed by exactly one band from exactly its own input rows, in the
    /// same order as before — the identity above survives the parallelism untouched, and the
    /// tests that pin it are the regression suite for this loop. Measured on a 12-core machine:
    /// a 127 MP Flextight strip's preview from 2.5 s to under a second, and a 61 MP FlexColor
    /// export carrying the scanner's LUT profile — where LittleCMS was 13 s of a 14 s decode —
    /// to about 2 s.
    ///
    /// Memory is the outputs plus one scanline per band. That is the point: a whole Flextight
    /// strip is 127–190 MP, 1.5–2.3 GB as float, and the previous shape of every preview —
    /// decode the frame, crop it, box it — could not be run on an 8 GB machine, let alone eight
    /// cells of it side by side.
    /// </summary>
    internal static float[][] ReadWindows(
        Tiff tif,
        string path,
        int spp,
        int bps,
        float sampleScale,
        SampleWindow[] windows,
        RowStageFactory? stage)
    {
        if (windows.Length == 0) throw new ArgumentException("at least one window", nameof(windows));
        int firstRow = windows.Min(w => w.Y0);
        int lastRow = firstRow;
        var outputs = new float[windows.Length][];
        for (int k = 0; k < windows.Length; k++)
        {
            SampleWindow w = windows[k];
            outputs[k] = new float[checked(w.OutWidth * w.OutHeight * 3)];
            lastRow = Math.Max(lastRow, w.Y0 + w.OutHeight * w.Factor);
        }

        // A compressed strip can only be read from its first row (the codec has no random
        // access), so a band that starts inside one starts reading at the strip's top and drops
        // the rows above its own. Uncompressed rows are addressed directly.
        int rowsPerStrip = TiffRuntime.RowsPerStrip(tif);
        bool compressed = TiffRuntime.CompressionOf(tif) != BitMiracle.LibTiff.Classic.Compression.NONE;
        int SeekBase(int y) => compressed ? y / rowsPerStrip * rowsPerStrip : y;

        int rows = lastRow - firstRow;
        int bands = ParallelBands(rows, compressed, rowsPerStrip);
        var boundaries = BandBoundaries(windows, firstRow, lastRow, bands);
        if (boundaries.Count == 2)
        {
            ReadBand(tif, path, spp, bps, sampleScale, windows, outputs, stage, SeekBase(firstRow), firstRow, lastRow);
        }
        else
        {
            ParallelSweep.For(0, boundaries.Count - 1, band =>
            {
                int y0 = boundaries[band], y1 = boundaries[band + 1];
                using Tiff own = TiffRuntime.OpenInput(path)
                    ?? throw new IOException($"could not open TIFF: {path}");
                ReadBand(own, path, spp, bps, sampleScale, windows, outputs, stage, SeekBase(y0), y0, y1);
            });
        }

        for (int k = 0; k < windows.Length; k++)
        {
            int factor = windows[k].Factor;
            if (factor == 1) continue;
            float inv = 1.0f / (factor * factor);
            float[] data = outputs[k];
            for (int i = 0; i < data.Length; i++) data[i] *= inv;
        }
        return outputs;
    }

    /// <summary>Rows <paramref name="yFrom"/> (inclusive) to <paramref name="yTo"/> (exclusive) of
    /// every window, on the calling thread with the given handle, reading from
    /// <paramref name="readFrom"/> (≤ <paramref name="yFrom"/>; the rows between are decoded and
    /// dropped). See <see cref="ReadWindows"/>.</summary>
    private static void ReadBand(
        Tiff tif,
        string path,
        int spp,
        int bps,
        float sampleScale,
        SampleWindow[] windows,
        float[][] outputs,
        RowStageFactory? stage,
        int readFrom,
        int yFrom,
        int yTo)
    {
        int maxWidth = windows.Max(w => w.X1) - windows.Min(w => w.X0);
        var row = new float[checked(maxWidth * 3)];
        byte[] scanline = new byte[tif.ScanlineSize()];
        RowStage rowStage = stage?.Invoke() ?? default;
        try
        {
            for (int y = readFrom; y < yTo; y++)
            {
                if (!tif.ReadScanline(scanline, y))
                    throw new IOException($"failed reading TIFF scanline {y} from '{Path.GetFileName(path)}'");
                if (y < yFrom) continue;
                int xFrom = int.MaxValue, xTo = 0;
                foreach (SampleWindow window in windows)
                    if (y >= window.Y0 && y < window.Y0 + window.OutHeight * window.Factor)
                    {
                        xFrom = Math.Min(xFrom, window.X0);
                        xTo = Math.Max(xTo, window.X1);
                    }
                if (xFrom == int.MaxValue) continue;
                int segW = xTo - xFrom;

                if (spp == 3 && bps == 16)
                {
                    var words = MemoryMarshal.Cast<byte, ushort>(scanline.AsSpan());
                    SampleConversion.ToFloat(words.Slice(xFrom * 3, segW * 3), row, sampleScale);
                }
                else if (spp == 3 && bps == 32)
                {
                    MemoryMarshal.Cast<byte, float>(scanline.AsSpan()).Slice(xFrom * 3, segW * 3).CopyTo(row);
                }
                else
                {
                    for (int x = 0; x < segW; x++)
                    {
                        int sx = (xFrom + x) * spp, d = x * 3;
                        if (spp >= 3)
                        {
                            row[d] = TiffRuntime.Sample(scanline, sx, bps) * sampleScale;
                            row[d + 1] = TiffRuntime.Sample(scanline, sx + 1, bps) * sampleScale;
                            row[d + 2] = TiffRuntime.Sample(scanline, sx + 2, bps) * sampleScale;
                        }
                        else
                        {
                            float grey = TiffRuntime.Sample(scanline, sx, bps) * sampleScale;   // grey -> replicate
                            row[d] = grey; row[d + 1] = grey; row[d + 2] = grey;
                        }
                    }
                }
                rowStage.Transform?.Invoke(row.AsSpan(0, segW * 3), segW);

                for (int k = 0; k < windows.Length; k++)
                {
                    SampleWindow win = windows[k];
                    int factor = win.Factor, outW = win.OutWidth;
                    if (y < win.Y0) continue;
                    int oy = (y - win.Y0) / factor;
                    if (oy >= win.OutHeight) continue;          // trailing rows outside this box
                    float[] data = outputs[k];
                    if (factor == 1)
                    {
                        Array.Copy(row, (win.X0 - xFrom) * 3, data, oy * outW * 3, outW * 3);
                        continue;
                    }
                    int rowBase = oy * outW * 3;
                    for (int ox = 0; ox < outW; ox++)
                    {
                        int di = rowBase + ox * 3, si = (win.X0 - xFrom + ox * factor) * 3;
                        float r = data[di], g = data[di + 1], b = data[di + 2];
                        for (int fx = 0; fx < factor; fx++, si += 3)
                        {
                            r += row[si]; g += row[si + 1]; b += row[si + 2];
                        }
                        data[di] = r; data[di + 1] = g; data[di + 2] = b;
                    }
                }
            }
        }
        finally
        {
            rowStage.Owner?.Dispose();
        }
    }

    /// <summary>
    /// How many bands <see cref="ReadWindows"/> may cut <paramref name="rows"/> into.
    ///
    /// Parallel reading needs a band's first row to be reachable without decoding the rows above
    /// it. An uncompressed file always is: LibTiff addresses any row of an uncompressed strip
    /// directly (and chops oversized strips on open). A compressed strip is decoded from its
    /// start, so a band beginning inside one pays for the strip's rows above it; that is cheap
    /// while strips are small against the band and ruinous when the whole image is one strip —
    /// every band would decode from row 0. So compressed files parallelise only when a strip is
    /// at most a quarter of a band, and a single-strip LZW/Deflate scan stays sequential, as it
    /// always was. Never more bands than cores or than minimum-sized pieces; box-grid alignment is applied afterwards.
    /// </summary>
    internal static int ParallelBands(int rows, bool compressed, int rowsPerStrip)
    {
        int cores = Environment.ProcessorCount;
        int maxByRows = Math.Max(1, rows / MinBandRows);
        int bands = Math.Min(cores, maxByRows);
        if (bands <= 1 || !compressed) return bands;
        int bandRows = (rows + bands - 1) / bands;
        return (long)rowsPerStrip * 4 <= bandRows ? bands : 1;
    }

    /// <summary>A band shorter than this is not worth a thread and a file handle.</summary>
    private const int MinBandRows = 64;

    private static List<int> BandBoundaries(SampleWindow[] windows, int first, int last, int bands)
    {
        var boundaries = new List<int> { first };
        int bandRows = (last - first + bands - 1) / bands;
        int target = first + bandRows;
        for (int y = target; y < last; y++)
        {
            bool safe = true;
            foreach (SampleWindow w in windows)
                if (y > w.Y0 && y < w.Y0 + w.OutHeight * w.Factor && (y - w.Y0) % w.Factor != 0)
                {
                    safe = false;
                    break;
                }
            if (!safe) continue;
            boundaries.Add(y);
            if (last - y <= bandRows) break;
            target = y + bandRows;
            y = target - 1;
        }
        boundaries.Add(last);
        return boundaries;
    }

    /// <summary>The windows' samples as buffers, each stamped with the same source lattice.</summary>
    internal static ImageBuffer[] Buffers(SampleWindow[] windows, float[][] samples, double quantisationStep)
    {
        var buffers = new ImageBuffer[windows.Length];
        for (int k = 0; k < windows.Length; k++)
        {
            buffers[k] = new ImageBuffer(windows[k].OutWidth, windows[k].OutHeight, samples[k])
            {
                SourceQuantisationStep = quantisationStep,
            };
        }
        return buffers;
    }
}
