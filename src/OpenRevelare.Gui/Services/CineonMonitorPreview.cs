using OpenRevelare.ColorManagement;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Services;

internal static class CineonMonitorPreview
{
    internal static (RenderedFrame Frame, ImageBuffer Raw, float Underflow, float Overflow) Render(
        PreparedFilmFrame film, FrameParams? lightGrade, ColorPipelineVersion version, CancellationToken ct)
    {
        var raw = new ImageBuffer(film.Width, film.Height, film.Density.ToArray());
        LogEncoding.ToCineonDi(raw.Data, lightGrade);
        ct.ThrowIfCancellationRequested();
        var proxy = new ImageBuffer(raw.Width, raw.Height);
        int under = 0, over = 0, total = 0;
        Parallel.For(0, raw.Height, new ParallelOptions { CancellationToken = ct }, y =>
        {
            int low = 0, high = 0, finite = 0;
            int end = (y + 1) * raw.Width * 3;
            for (int i = y * raw.Width * 3; i < end; i++)
            {
                float v = raw.Data[i];
                proxy.Data[i] = Math.Clamp(v, 0, 1);
                if (!float.IsFinite(v)) continue;
                finite++;
                if (v < 0) low++;
                if (v > 1) high++;
            }
            Interlocked.Add(ref under, low);
            Interlocked.Add(ref over, high);
            Interlocked.Add(ref total, finite);
        });
        float Percent(int count) => total > 0 ? count * 100f / total : 0;
        var profile = BuiltInColorProfiles.For(ColorSpaces.Srgb, ProfileRole.Output);
        var encoding = new CharacterizedPixelEncoding(profile, ColorReference.DisplayReferred,
            TransferState.ProfileEncoded, NumericRange.Normalized);
        var recipe = new OutputRecipe(version, profile, RenderingIntent.RelativeColorimetric,
            false, "Cineon diagnostic SDR proxy", string.Empty, false) { SignalKind = RenderSignalKind.DisplayReferred };
        var rendered = new RenderedFrame(proxy, encoding, recipe,
            new RenderFingerprint.Unavailable(FingerprintUnavailableReason.TransientPreview));
        return (rendered, raw, Percent(under), Percent(over));
    }
}
