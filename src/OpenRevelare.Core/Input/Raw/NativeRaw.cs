using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenRevelare.Core.NativeRaw;

// Only primitives and flat arrays cross this ABI; no libraw_data_t offsets or marshalled
// LibRaw structs. The native bridge is compiled against the pinned upstream headers.
internal static class Native
{
    private const string Library = "OpenRevelare.Raw.Native";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_version();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr or_raw_build_info();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int or_raw_levels_v1(RawHandle raw, [Out] double[] values);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_create();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void or_raw_close(IntPtr raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_open(RawHandle raw, IntPtr data, nuint size);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_open_file(RawHandle raw, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_open_file_wide(RawHandle raw, [MarshalAs(UnmanagedType.LPWStr)] string path);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_unpack(RawHandle raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_set_max_memory_mb_v1(RawHandle raw, uint maxMb);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_mosaic_v1(RawHandle raw, [Out] int[] info, [Out] double[] exposure);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_body_serial_v1(RawHandle raw);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_error(int error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_value(RawHandle raw, int key);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_model(RawHandle raw, int model);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void or_raw_matrix(RawHandle raw, [Out] float[] values);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void or_raw_wb(RawHandle raw, [Out] float[] values);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void or_raw_crop(RawHandle raw, [Out] int[] values);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void or_raw_geometry_v1(RawHandle raw, [Out] int[] info);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_process(RawHandle raw, int fbdd, int half, uint[]? crop);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int or_raw_process_v2(RawHandle raw, int fbdd, int half, uint[]? crop, int white);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_image(RawHandle raw, out int error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void or_raw_image_free(IntPtr image);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_image_data(ImageHandle image, [Out] int[] info);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr or_raw_image_data_v2(ImageHandle image, [Out] ulong[] info);
    internal static string Version => Marshal.PtrToStringAnsi(or_raw_version()) ?? "unknown";
    internal static string BuildInfo
    {
        get { try { return Marshal.PtrToStringAnsi(or_raw_build_info()) ?? "unknown"; }
            catch (EntryPointNotFoundException) { return "legacy bridge; extended diagnostics unavailable"; } }
    }

    internal static RawLevelMetadata? ReadLevels(RawHandle raw)
    {
        var v = new double[16];
        try { if (or_raw_levels_v1(raw, v) != 1 || v.Any(n => !double.IsFinite(n))) return null; }
        catch (EntryPointNotFoundException) { return null; }
        return new(v[0], v[1..5], v[5], v[6], v[7..11], v[11], v[12], v[13], (int)v[14], (uint)v[15]);
    }

    internal static RawGeometry? ReadGeometry(RawHandle raw)
    {
        var info = new int[10];
        try { or_raw_geometry_v1(raw, info); }
        catch (EntryPointNotFoundException) { return null; }
        return new(info[0], info[1], info[2], info[3], info[4], (uint)info[5],
            info[6], info[7], info[8] != 0, info[9]);
    }

    internal static void Check(int error)
    {
        const int insufficientMemory = -100007; // LIBRAW_UNSUFFICIENT_MEMORY
        if (error == insufficientMemory) throw new OutOfMemoryException("LibRaw could not allocate enough memory to decode the image.");
        if (error != 0) throw new LibRawException(error);
    }
}

internal sealed class LibRawException(int code)
    : Exception($"LibRaw ({code}): {Marshal.PtrToStringAnsi(Native.or_raw_error(code))}");

internal sealed class RawHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private GCHandle _buffer;
    internal RawHandle(byte[]? bytes = null) : base(true)
    {
        SetHandle(Native.or_raw_create());
        if (IsInvalid) throw new OutOfMemoryException("LibRaw context allocation failed");
        try { if (bytes is not null) _buffer = GCHandle.Alloc(bytes, GCHandleType.Pinned); }
        catch { Dispose(); throw; }
    }
    internal IntPtr Buffer => _buffer.AddrOfPinnedObject();
    protected override bool ReleaseHandle()
    {
        Native.or_raw_close(handle);
        if (_buffer.IsAllocated) _buffer.Free();
        return true;
    }
}

internal sealed class ImageHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ImageHandle(IntPtr image) : base(true) => SetHandle(image);
    protected override bool ReleaseHandle() { Native.or_raw_image_free(handle); return true; }
}

internal readonly record struct RawGeometry(
    int Width, int Height, int IWidth, int IHeight, int Flip, uint Filters,
    int LeftMargin, int TopMargin, bool Rectangular, int MinimumCropSize)
{
    public int Orientation => Flip switch { 90 => 6, 180 => 3, 270 => 5, _ => Flip };
}

internal sealed class RawContext : IDisposable
{
    private readonly RawHandle _raw;
    private RawContext(byte[]? bytes, string? path = null)
    {
        if (Native.Version != "0.22.3-Release")
            throw new NotSupportedException($"Expected LibRaw 0.22.3, loaded {Native.Version}");
        _raw = new RawHandle(bytes);
        try
        {
            int error = bytes is not null ? Native.or_raw_open(_raw, _raw.Buffer, (nuint)bytes.Length)
                : OperatingSystem.IsWindows() ? Native.or_raw_open_file_wide(_raw, path!)
                : Native.or_raw_open_file(_raw, path!);
            Native.Check(error);
        }
        catch { _raw.Dispose(); throw; }
    }
    public static RawContext FromBuffer(byte[] bytes) => new(bytes);
    public static RawContext OpenFile(string path) => new(null, path);
    public int Width => Native.or_raw_value(_raw, 0);
    public int Height => Native.or_raw_value(_raw, 1);
    public int RawWidth => Native.or_raw_value(_raw, 2);
    public int RawHeight => Native.or_raw_value(_raw, 3);
    public int ColorMaximum => Native.or_raw_value(_raw, 4);
    public RawLevelMetadata? Levels => Native.ReadLevels(_raw);
    public RawGeometry? Geometry => Native.ReadGeometry(_raw);
    public (string Make, string Model) ImageParams => (
        Marshal.PtrToStringAnsi(Native.or_raw_model(_raw, 0)) ?? "",
        Marshal.PtrToStringAnsi(Native.or_raw_model(_raw, 1)) ?? "");
    public float[,] RgbCamera
    {
        get
        {
            var values = new float[12]; Native.or_raw_matrix(_raw, values);
            var result = new float[3, 4];
            Buffer.BlockCopy(values, 0, result, 0, 48);
            return result;
        }
    }
    public float[] CameraMultipler
    {
        get { var values = new float[4]; Native.or_raw_wb(_raw, values); return values; }
    }
    public System.Drawing.Rectangle? InsetCrop
    {
        get
        {
            var c = new int[4]; Native.or_raw_crop(_raw, c);
            if (c[0] == 65535 || c[1] == 65535 || c[2] <= 0 || c[3] <= 0
                || c[0] + c[2] > RawWidth || c[1] + c[3] > RawHeight) return null;
            if (c[0] == 0 && c[1] == 0 && c[2] == RawWidth && c[3] == RawHeight) return null;
            return new(c[0], c[1], c[2], c[3]);
        }
    }
    public void Unpack() => Native.Check(Native.or_raw_unpack(_raw));
    internal bool TrySetMaxMemoryMb(int maxMb)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMb, 256);
        try { Native.Check(Native.or_raw_set_max_memory_mb_v1(_raw, (uint)maxMb)); }
        catch (EntryPointNotFoundException) { return false; }
        return true;
    }
    internal unsafe CameraRawMosaic CopyUnprocessedMosaic(string sourcePath, string sessionId)
    {
        var info = new int[12]; var exposure = new double[5];
        IntPtr pointer;
        try { pointer = Native.or_raw_mosaic_v1(_raw, info, exposure); }
        catch (EntryPointNotFoundException ex) { throw new NotSupportedException("Rebuild the native RAW bridge for physical CFA capture.", ex); }
        if (pointer == IntPtr.Zero) throw new NotSupportedException("Physical capture currently requires an unpacked integer Bayer RAW mosaic.");
        var samples = new ushort[checked(info[0] * info[1])];
        var source = (ushort*)pointer.ToPointer();
        for (int y = 0; y < info[1]; y++)
            new ReadOnlySpan<ushort>(source + checked((long)(y + info[5]) * info[6] + info[4]), info[0])
                .CopyTo(samples.AsSpan(y * info[0], info[0]));
        var camera = ImageParams;
        string serial = Marshal.PtrToStringAnsi(Native.or_raw_body_serial_v1(_raw)) ?? "";
        return new(samples, new(info[0], info[1], info[2], info[3], info[4], info[5], info[7],
            string.Join(",", info[8..12]), camera.Make, camera.Model, serial,
            exposure[0], exposure[1], exposure[2], sessionId, Native.BuildInfo, exposure[3], exposure[4]), Path.GetFullPath(sourcePath));
    }
    public void Process(int fbdd, bool halfSize, Rectangle? crop)
        => TryProcess(fbdd, halfSize, crop, whiteLevel: 0);

    public bool TryProcess(int fbdd, bool halfSize, Rectangle? crop, int whiteLevel)
    {
        uint[]? box = crop is { } c ? [(uint)c.X, (uint)c.Y, (uint)c.Width, (uint)c.Height] : null;
        int half = halfSize ? 1 : 0;
        if (whiteLevel > 0)
        {
            try { Native.Check(Native.or_raw_process_v2(_raw, fbdd, half, box, whiteLevel)); }
            catch (EntryPointNotFoundException) { return false; }
        }
        else Native.Check(Native.or_raw_process(_raw, fbdd, half, box));
        return true;
    }
    public ProcessedImage MakeDcrawMemoryImage()
    {
        var pointer = Native.or_raw_image(_raw, out int error);
        var image = new ImageHandle(pointer);
        try
        {
            Native.Check(error);
            if (image.IsInvalid) throw new InvalidOperationException("LibRaw returned no image");
            return new ProcessedImage(image);
        }
        catch { image.Dispose(); throw; }
    }
    public void Dispose() => _raw.Dispose();
}

internal sealed class ProcessedImage : IDisposable
{
    private readonly ImageHandle _image;
    private readonly IntPtr _data;
    private readonly long _bytes;
    public int Width { get; }
    public int Height { get; }
    public int Channels { get; }
    public int Bits { get; }
    internal ProcessedImage(ImageHandle image)
    {
        _image = image;
        ulong reportedBytes;
        int type;
        try
        {
            var info = new ulong[6];
            _data = Native.or_raw_image_data_v2(image, info);
            (Width, Height, Channels, Bits) = ((int)info[0], (int)info[1], (int)info[2], (int)info[3]);
            reportedBytes = info[4];
            type = (int)info[5];
        }
        catch (EntryPointNotFoundException)
        {
            var info = new int[6];
            _data = Native.or_raw_image_data(image, info);
            (Width, Height, Channels, Bits) = (info[0], info[1], info[2], info[3]);
            reportedBytes = unchecked((uint)info[4]);
            type = info[5];
        }
        _bytes = ValidateBitmapByteLength(Width, Height, Channels, Bits, reportedBytes, type);
    }

    internal static long ValidateBitmapByteLength(int width, int height, int channels, int bits,
                                                   ulong reportedBytes, int type)
    {
        if (type != 2 || width <= 0 || height <= 0 || channels is not (1 or 3 or 4) || bits != 16)
            throw new NotSupportedException("LibRaw returned an invalid 16-bit bitmap");
        if ((long)width * height > int.MaxValue / channels)
            throw new NotSupportedException("LibRaw bitmap exceeds the maximum addressable sample count.");
        long expected = checked((long)width * height * channels * sizeof(ushort));
        if ((ulong)expected != reportedBytes)
            throw new NotSupportedException("LibRaw returned an invalid 16-bit bitmap byte length.");
        return expected;
    }

    internal static int SpanElementCount(long bytes, int elementSize)
    {
        long count = bytes / elementSize;
        if (bytes % elementSize != 0 || count > int.MaxValue)
            throw new NotSupportedException("LibRaw bitmap cannot be represented as a span of the requested element type.");
        return (int)count;
    }

    public unsafe ReadOnlySpan<T> AsSpan<T>() where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_image.IsClosed, this);
        return new ReadOnlySpan<T>(_data.ToPointer(), SpanElementCount(_bytes, sizeof(T)));
    }
    public void Dispose() => _image.Dispose();
}
