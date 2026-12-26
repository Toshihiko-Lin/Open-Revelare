using System.Buffers;
using System.Numerics;

namespace OpenRevelare.Core;

/// <summary>Display-only detail view. Never writes into the rendered positive.</summary>
public static class DustVisualize
{
    public static ImageBuffer Render(ImageBuffer positiveRgb, double threshold = .5)
    {
        ArgumentNullException.ThrowIfNull(positiveRgb);
        int w = positiveRgb.Width, h = positiveRgb.Height;
        var output = new ImageBuffer(w, h, GC.AllocateUninitializedArray<float>(positiveRgb.Data.Length));
        if (output.PixelCount == 0) return output;
        float[] src = positiveRgb.Data, dst = output.Data;
        float gain = (float)Math.Pow(10, .3 + 1.7 * (double.IsFinite(threshold) ? Math.Clamp(threshold, 0, 1) : .5));
        int stride = w + 2;
        var luma = ArrayPool<float>.Shared.Rent(checked(stride * h));
        try
        {
            RenderRows(src, dst, luma, w, h, stride, gain);
            return output;
        }
        finally { ArrayPool<float>.Shared.Return(luma); }
    }

    private static void RenderRows(float[] src, float[] dst, float[] luma, int w, int h, int stride, float gain)
    {
        ParallelSweep.For(0, h, y =>
        {
            int row = y * stride, p = y * w * 3;
            for (int x = 1; x <= w; x++, p += 3)
                luma[row + x] = .2126f * src[p] + .7152f * src[p + 1] + .0722f * src[p + 2];
            luma[row] = luma[row + 1];
            luma[row + w + 1] = luma[row + w];
        });
        ParallelSweep.For(0, h, y =>
        {
            int a = Math.Max(0, y - 1) * stride, b = y * stride, c = Math.Min(h - 1, y + 1) * stride;
            int p = y * w * 3;
            int x = 0;
            // Contiguous luma rows let each vector evaluate a full group of 3x3 neighbourhoods.
            int lanes = Vector<float>.Count;
            for (; Vector.IsHardwareAccelerated && x <= w - lanes; x += lanes)
            {
                var tl = new Vector<float>(luma, a + x);
                var t = new Vector<float>(luma, a + x + 1);
                var tr = new Vector<float>(luma, a + x + 2);
                var l = new Vector<float>(luma, b + x);
                var m = new Vector<float>(luma, b + x + 1);
                var r = new Vector<float>(luma, b + x + 2);
                var bl = new Vector<float>(luma, c + x);
                var bottom = new Vector<float>(luma, c + x + 1);
                var br = new Vector<float>(luma, c + x + 2);
                var gx = (tr - tl) + 2f * (r - l) + (br - bl);
                var gy = (bl - tl) + 2f * (bottom - t) + (br - tr);
                var residual = Vector.Abs(8f * m - ((tl + tr + bl + br) + (t + bottom + l + r))) * (1f / 9);
                var detail = residual + .25f * Vector.SquareRoot(gx * gx + gy * gy);
                var values = Vector.Min(Vector<float>.One, detail * gain);
                for (int i = 0; i < lanes; i++, p += 3) dst[p] = dst[p + 1] = dst[p + 2] = values[i];
            }
            for (; x < w; x++, p += 3)
            {
                float tl = luma[a + x], t = luma[a + x + 1], tr = luma[a + x + 2];
                float l = luma[b + x], m = luma[b + x + 1], r = luma[b + x + 2];
                float bl = luma[c + x], bottom = luma[c + x + 1], br = luma[c + x + 2];
                float gx = (tr - tl) + 2 * (r - l) + (br - bl);
                float gy = (bl - tl) + 2 * (bottom - t) + (br - tr);
                float residual = MathF.Abs(8 * m - ((tl + tr + bl + br) + (t + bottom + l + r))) / 9;
                float detail = residual + .25f * MathF.Sqrt(gx * gx + gy * gy);
                dst[p] = dst[p + 1] = dst[p + 2] = Math.Min(1, detail * gain);
            }
        });
    }
}
