using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.Interop;

/// <summary>
/// Turns a Core <see cref="ImageBuffer"/> into an Avalonia bitmap for on-screen display.
///
/// The buffer handed in is already display-encoded in the ROLL'S OUTPUT SPACE — the render did the
/// step-4 conversion and Stage 2 ran inside that space — so there is no colour maths left to do
/// here. This is pure quantisation to 8-bit BGRA.
///
/// NO DISPLAY MANAGEMENT, deliberately — this class does not try to reach the user's PANEL
/// correctly. Doing that means what Photoshop and Lightroom do: convert through the OS's
/// registered display profile, a calibrator's MEASUREMENT of that individual panel. A dropdown of
/// standard spaces is not that, and a wrong guess is worse than none. Anyone who needs that
/// calibrates their display and lets the OS convert.
///
/// It does, however, DECLARE what space the pixels are in, via <see cref="ToBitmap(ImageBuffer,
/// ColorSpaceDef)"/>, so the draw path can convert correctly instead of guessing. Handing the
/// compositor an untagged buffer is what made a Display P3 roll oversaturate on macOS and made
/// the three platforms disagree with each other and with the export; see
/// <see cref="ColorManagedImage"/> for the mechanism and for what it still cannot fix.
///
/// Soft proofing also used to live here as a working→target→back round trip, simulating an export
/// the render itself was not doing. It is gone because it stopped being a simulation of anything:
/// the output space is a render parameter now, so the preview shows the real thing.
/// </summary>
public static class BitmapConvert
{
    /// <summary>Encodes canonical linear extended-sRGB directly into an opaque sRGB bitmap.</summary>
    public static WriteableBitmap FromCanonicalScene(PresentationScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        int width = scene.Size.Width, height = scene.Size.Height;
        var bitmap = new WriteableBitmap(new Avalonia.PixelSize(width, height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        try
        {
            using (ILockedFramebuffer framebuffer = bitmap.Lock())
            {
                unsafe { EncodeCanonicalSceneToBgra8(scene, framebuffer.Address, framebuffer.RowBytes); }
            }
            ColorManagedImage.Declare(bitmap, ColorSpaces.Srgb);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>Encodes into caller-owned rows, leaving stride padding untouched.</summary>
    internal static unsafe void EncodeCanonicalSceneToBgra8(PresentationScene scene, IntPtr address, int stride)
    {
        ArgumentNullException.ThrowIfNull(scene);
        int width = scene.Size.Width, height = scene.Size.Height;
        if (stride < checked(width * 4))
            throw new ArgumentOutOfRangeException(nameof(stride));
        if (address == IntPtr.Zero)
            throw new ArgumentNullException(nameof(address));

        // The caller keeps storage alive for the complete sweep. Each worker owns disjoint
        // rows. Native-sized arithmetic preserves the framebuffer's stride on every platform.
        void EncodeRow(int y)
        {
            byte* row = (byte*)address + (nint)y * stride;
            fixed (Half* pixels = scene.LinearExtendedSrgbRgba.AsSpan())
            fixed (byte* lut = HalfToSrgbByte)
            {
                ushort* source = (ushort*)pixels + y * width * 4;
                for (int x = 0; x < width; x++, source += 4, row += 4)
                {
                    row[0] = lut[source[2]];
                    row[1] = lut[source[1]];
                    row[2] = lut[source[0]];
                    row[3] = 255;
                }
            }
        }
        EncodeRows(width, height, EncodeRow);
    }

    // Compose the original two conversions for every Half bit pattern once,
    // including the platform's float-to-int behavior for NaN and infinities.
    internal static readonly byte[] ForwardLutByte = Array.ConvertAll(Srgb.ForwardLut, To8);
    private static readonly byte[] HalfToSrgbByte = BuildHalfTable();

    private static byte[] BuildHalfTable()
    {
        var table = new byte[65536];
        for (int bits = 0; bits < table.Length; bits++)
            table[bits] = ForwardLutByte[Srgb.LutIndex((float)BitConverter.UInt16BitsToHalf((ushort)bits))];
        return table;
    }

    private static void EncodeRows(int width, int height, Action<int> encode)
    {
        if (width * height >= 128 * 1024 && Environment.ProcessorCount > 1)
            Parallel.For(0, height, encode);
        else
            for (int y = 0; y < height; y++) encode(y);
    }

    /// <summary>Runs the framebuffer encoder against managed storage without a display server.</summary>
    internal static byte[] EncodeCanonicalSceneToBgra8(PresentationScene scene, int stride)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (stride < checked(scene.Size.Width * 4))
            throw new ArgumentOutOfRangeException(nameof(stride));
        var bytes = new byte[checked(stride * scene.Size.Height)];
        unsafe
        {
            fixed (byte* address = bytes)
                EncodeCanonicalSceneToBgra8(scene, (IntPtr)address, stride);
        }
        return bytes;
    }

    /// <summary>
    /// As <see cref="ToBitmap(ImageBuffer)"/>, additionally DECLARING the space the pixels are
    /// encoded in so <see cref="ColorManagedImage"/> can convert rather than assume.
    ///
    /// Every preview that the user grades against goes through here. The untagged overload stays
    /// for buffers that are genuinely sRGB by construction (contact sheets, UI patches).
    /// </summary>
    public static WriteableBitmap ToBitmap(ImageBuffer img, ColorSpaceDef space)
    {
        WriteableBitmap bmp = ToBitmap(img);
        ColorManagedImage.Declare(bmp, space);
        return bmp;
    }

    /// <summary>Display-encoded [0,1] interleaved RGB → 8-bit Bgra8888 WriteableBitmap.
    /// Safe to call off the UI thread (a WriteableBitmap is not a control).
    ///
    /// Untagged: the result is treated as sRGB when drawn. Correct for an sRGB roll and for the
    /// sRGB-by-construction UI surfaces; use the overload taking a space for anything else.</summary>
    public static WriteableBitmap ToBitmap(ImageBuffer srgb)
    {
        int w = srgb.Width, h = srgb.Height;
        var bmp = new WriteableBitmap(new Avalonia.PixelSize(w, h), new Vector(96, 96),
                                      PixelFormat.Bgra8888, AlphaFormat.Opaque);
        try
        {
            using ILockedFramebuffer fb = bmp.Lock();
            IntPtr address = fb.Address;
            int stride = fb.RowBytes;
            unsafe void EncodeRow(int y)
            {
                byte* row = (byte*)address + (nint)y * stride;
                fixed (float* data = srgb.Data)
                {
                    float* source = data + y * w * 3;
                    for (int x = 0; x < w; x++, source += 3, row += 4)
                    {
                        row[0] = To8(source[2]);
                        row[1] = To8(source[1]);
                        row[2] = To8(source[0]);
                        row[3] = 255;
                    }
                }
            }
            EncodeRows(w, h, EncodeRow);
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    /// <summary>Boolean mask → translucent-red Bgra8888 overlay (masked = red, else transparent).</summary>
    public static WriteableBitmap ToMaskOverlay(bool[] mask, int w, int h)
        => ToMaskOverlay(mask, w, h, r: 230, g: 0, b: 0, a: 140);

    public static WriteableBitmap ToRgbaOverlay(byte[] rgba, int width, int height)
    {
        var bitmap = new WriteableBitmap(new Avalonia.PixelSize(width, height), new Vector(96, 96),
            PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var framebuffer = bitmap.Lock();
        for (int y = 0; y < height; y++)
            System.Runtime.InteropServices.Marshal.Copy(rgba, y * width * 4,
                framebuffer.Address + y * framebuffer.RowBytes, width * 4);
        return bitmap;
    }

    /// <summary>Boolean mask → translucent colour Bgra8888 overlay (masked = colour, else transparent).</summary>
    public static WriteableBitmap ToMaskOverlay(bool[] mask, int w, int h, byte r, byte g, byte b, byte a)
    {
        var bmp = new WriteableBitmap(new Avalonia.PixelSize(w, h), new Vector(96, 96),
                                      PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using ILockedFramebuffer fb = bmp.Lock();
        unsafe
        {
            byte* basePtr = (byte*)fb.Address;
            int stride = fb.RowBytes;
            for (int y = 0; y < h; y++)
            {
                byte* row = basePtr + y * stride;
                int mi = y * w;
                for (int x = 0; x < w; x++)
                {
                    bool on = mask[mi + x];
                    row[x * 4 + 0] = on ? b : (byte)0;
                    row[x * 4 + 1] = on ? g : (byte)0;
                    row[x * 4 + 2] = on ? r : (byte)0;
                    row[x * 4 + 3] = on ? a : (byte)0;
                }
            }
        }
        return bmp;
    }

    /// <summary>Two boolean masks → dual-colour Bgra8888 overlay (shadow = blue, highlight = red, else transparent).</summary>
    public static WriteableBitmap ToClippingOverlay(bool[] shadows, bool[] highlights, int w, int h)
    {
        const byte sR = 13, sG = 87, sB = 255, sA = 140;   // underexposed: blue
        const byte hR = 255, hG = 31, hB = 15, hA = 140;   // overexposed:  red

        var bmp = new WriteableBitmap(new Avalonia.PixelSize(w, h), new Vector(96, 96),
                                      PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using ILockedFramebuffer fb = bmp.Lock();
        unsafe
        {
            byte* basePtr = (byte*)fb.Address;
            int stride = fb.RowBytes;
            for (int y = 0; y < h; y++)
            {
                byte* row = basePtr + y * stride;
                int mi = y * w;
                for (int x = 0; x < w; x++)
                {
                    int px = x * 4;
                    if (shadows[mi + x])
                    {
                        row[px + 0] = sB; row[px + 1] = sG; row[px + 2] = sR; row[px + 3] = sA;
                    }
                    else if (highlights[mi + x])
                    {
                        row[px + 0] = hB; row[px + 1] = hG; row[px + 2] = hR; row[px + 3] = hA;
                    }
                    else
                    {
                        row[px + 0] = 0; row[px + 1] = 0; row[px + 2] = 0; row[px + 3] = 0;
                    }
                }
            }
        }
        return bmp;
    }

    private static byte To8(float v)
    {
        float s = v * 255.0f + 0.5f;
        return s <= 0f ? (byte)0 : s >= 255f ? (byte)255 : (byte)s;
    }
}
