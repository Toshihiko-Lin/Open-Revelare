using System.Buffers;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Presentation;

/// <summary>
/// Converts one rendered, profile-described RGB frame into the platform-neutral canonical
/// preview encoding: D65 linear extended-sRGB in interleaved opaque RGBA-half order.
/// </summary>
public static class CanonicalPreviewConverter
{
    private const int ParallelPixelThreshold = 128 * 1024;
    private const int MinimumPixelsPerWorker = 64 * 1024;
    private const int MaximumWorkers = 4;
    // ColorSpaces.Srgb.FromXyz() * Adaptation(D50, Srgb.White), pre-multiplied once.
    // The reference tests independently perform both original colorimetric steps.
    private const double M00 = 3.1342627174311906;
    private const double M01 = -1.6171838336527633;
    private const double M02 = -0.49068785846575491;
    private const double M10 = -0.97875119629829022;
    private const double M11 = 1.9161250126875262;
    private const double M12 = 0.033445252259580678;
    private const double M20 = 0.071943322088154626;
    private const double M21 = -0.22896018898103773;
    private const double M22 = 1.4052448352212068;

    /// <summary>
    /// Decodes <paramref name="renderedFrame"/>'s exact output profile through the shared CMM,
    /// connects through D50 PCS XYZ, then performs the shared Bradford D50-to-D65 and D65 XYZ-to-
    /// linear-sRGB matrix steps. RGB is never clamped; values outside [0,1] survive into half.
    /// </summary>
    public static PresentationScene Convert(
        RenderedFrame renderedFrame,
        IColorManagementEngine colorManagement,
        float referenceWhiteScale)
    {
        ArgumentNullException.ThrowIfNull(renderedFrame);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (!float.IsFinite(referenceWhiteScale) || referenceWhiteScale <= 0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(referenceWhiteScale),
                "Reference-white scale must be finite and positive.");
        }

        var size = new PixelSize(renderedFrame.Pixels.Width, renderedFrame.Pixels.Height);

        // A scene-referred extended render already IS the canonical carrier: linear, Rec709
        // primaries, D65, unbounded. The conversion is the identity, so it is performed as one.
        //
        // THIS IS NOT AN OPTIMISATION, IT IS THE CORRECT TRANSFORM. Routing these pixels through
        // the CMM would ask an ICC engine to round-trip them via D50 PCS XYZ and back, and a PCS
        // is a bounded, display-referred connection space — the negatives and the values above
        // one that the extended render exists to carry are exactly what such a round trip is
        // entitled to discard. Doing nothing preserves them by construction.
        if (IsCanonicalCarrier(renderedFrame))
            return PresentationScene.FromOwnedPixels(ToOpaqueRgbaHalf(renderedFrame), size, referenceWhiteScale);

        // Only the bundled engine's exact built-in profiles have a managed equivalent.
        // Wrappers, mocks, and arbitrary ICC payloads retain their normal lease contract.
        if (colorManagement is LittleCmsEngine &&
            renderedFrame.Encoding.Transfer == TransferState.ProfileEncoded &&
            BuiltInPreviewTransform.Find(renderedFrame.OutputProfile.Identity) is { } builtIn)
        {
            var pixels = new Half[checked(size.PixelCount * 4)];
            RunPixels(size.PixelCount, (first, count) =>
                builtIn.Pack(renderedFrame.Pixels.Data, pixels, first, count));
            return PresentationScene.FromOwnedPixels(pixels, size, referenceWhiteScale);
        }

        var request = new ColorTransformRequest(
            renderedFrame.OutputProfile,
            PcsColorProfiles.D50Xyz,
            TransformPurpose.CanonicalPreview,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            adaptationState: 1.0,
            sourceFormat: PixelFormatDescriptor.RgbFloat32,
            destinationFormat: PixelFormatDescriptor.XyzFloat32);

        var rgba = new Half[checked(size.PixelCount * 4)];
        // Only the bundled engine guarantees independent thread-local native transforms.
        // Keep other implementations on their original calling thread. Every worker acquires,
        // uses and releases its own lease; no native handle or XYZ scratch is shared.
        int workers = colorManagement is LittleCmsEngine && size.PixelCount >= ParallelPixelThreshold
            ? Math.Min(MaximumWorkers, Math.Min(Environment.ProcessorCount,
                (size.PixelCount + MinimumPixelsPerWorker - 1) / MinimumPixelsPerWorker))
            : 1;
        if (workers == 1)
        {
            ConvertRange(0, size.PixelCount);
        }
        else
        {
            Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
            {
                int first = (int)((long)size.PixelCount * worker / workers);
                int end = (int)((long)size.PixelCount * (worker + 1) / workers);
                ConvertRange(first, end - first);
            });
        }

        return PresentationScene.FromOwnedPixels(rgba, size, referenceWhiteScale);

        void ConvertRange(int firstPixel, int count)
        {
            int length = checked(count * 3);
            float[] d50Xyz = ArrayPool<float>.Shared.Rent(length);
            try
            {
                Span<float> xyz = d50Xyz.AsSpan(0, length);
                using (IColorTransformLease lease = colorManagement.Lease(request))
                    lease.Apply(renderedFrame.Pixels.Data.AsSpan(firstPixel * 3, length), xyz, count);
                PackD50Xyz(xyz, rgba, firstPixel, count);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(d50Xyz);
            }
        }
    }

    private static void PackD50Xyz(ReadOnlySpan<float> d50Xyz, Half[] rgba, int firstPixel, int count)
    {
        // Retain the scalar operation order and exact CMM precision. Parallelism changes only
        // which independent pixels run together, never profiles, clipping or rounding.
        for (int pixel = 0; pixel < count; pixel++)
        {
            int rgbOffset = pixel * 3;
            double x50 = d50Xyz[rgbOffset];
            double y50 = d50Xyz[rgbOffset + 1];
            double z50 = d50Xyz[rgbOffset + 2];

            int rgbaOffset = (firstPixel + pixel) * 4;
            rgba[rgbaOffset] = (Half)(M00 * x50 + M01 * y50 + M02 * z50);
            rgba[rgbaOffset + 1] = (Half)(M10 * x50 + M11 * y50 + M12 * z50);
            rgba[rgbaOffset + 2] = (Half)(M20 * x50 + M21 * y50 + M22 * z50);
            rgba[rgbaOffset + 3] = (Half)1f;
        }
    }

    /// <summary>
    /// True when the rendered pixels are already canonical presentation values — linear in the
    /// carrier's own primaries, tagged with the carrier's own profile.
    ///
    /// <para>
    /// Both halves are required. The transfer state alone would also admit scene-linear ACEScg
    /// (<c>OutputIntent.None</c>), whose primaries are emphatically not the carrier's, and the
    /// profile alone cannot be trusted to imply a linear encoding.
    /// </para>
    /// </summary>
    private static bool IsCanonicalCarrier(RenderedFrame frame) =>
        frame.Encoding.Transfer == TransferState.LinearInProfilePrimaries &&
        frame.OutputProfile.Identity ==
            BuiltInColorProfiles.LinearExtendedSrgb(ProfileRole.Output).Identity;

    /// <summary>
    /// Widens interleaved RGB float to premultiplied RGBA-half with alpha exactly one. The render
    /// boundary produces opaque pixels, so premultiplication is a no-op and the scene can be
    /// declared opaque on arrival.
    /// </summary>
    private static Half[] ToOpaqueRgbaHalf(RenderedFrame frame)
    {
        float[] rgb = frame.Pixels.Data;
        int pixelCount = rgb.Length / 3;
        var rgba = new Half[checked(pixelCount * 4)];
        RunPixels(pixelCount, (first, count) =>
        {
            for (int pixel = first; pixel < first + count; pixel++)
            {
            int source = pixel * 3;
            int destination = pixel * 4;
            rgba[destination] = (Half)rgb[source];
            rgba[destination + 1] = (Half)rgb[source + 1];
            rgba[destination + 2] = (Half)rgb[source + 2];
            rgba[destination + 3] = (Half)1f;
            }
        });

        return rgba;
    }

    private static void RunPixels(int pixelCount, Action<int, int> body)
    {
        int workers = pixelCount >= ParallelPixelThreshold
            ? Math.Min(MaximumWorkers, Math.Min(Environment.ProcessorCount,
                (pixelCount + MinimumPixelsPerWorker - 1) / MinimumPixelsPerWorker))
            : 1;
        if (workers == 1)
        {
            body(0, pixelCount);
            return;
        }
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
        {
            int first = (int)((long)pixelCount * worker / workers);
            int end = (int)((long)pixelCount * (worker + 1) / workers);
            body(first, end - first);
        });
    }
}
