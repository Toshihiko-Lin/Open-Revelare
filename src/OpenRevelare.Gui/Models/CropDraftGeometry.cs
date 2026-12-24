using OpenRevelare.Core;
using Rect = (double X, double Y, double W, double H);

namespace OpenRevelare.Gui.Models;

internal readonly record struct CropDragSnapshot(
    (double X, double Y) StartNorm,
    Rect StartRect,
    (int W, int H)? FrameSize);

/// <summary>Drafts live in the unit square. Only an in-progress drag can have zero area.</summary>
internal static class CropDraftGeometry
{
    internal const double BoundarySnapEpsilon = CropRebase.BoundarySnapEpsilon;
    internal const double MinDragExtent = 0.01;
    internal const double OrientSwapMargin = 0.12;

    internal static bool NeedsFrameSize(string? handle, double? cropAspect) =>
        handle != "move" && cropAspect is not null;

    internal static bool IsFiniteRect(Rect r) => double.IsFinite(r.X) && double.IsFinite(r.Y)
        && double.IsFinite(r.W) && double.IsFinite(r.H);

    internal static Rect? TryClampToUnit(Rect r, double minExtent = 0) =>
        CropRebase.TryNormalizeUnit(r, out var clean, minExtent) ? clean : null;

    internal static Rect ClampPointAndSizeForMove(Rect startRect, double dx, double dy)
    {
        if (!IsFiniteRect(startRect)) return default;
        double w = Math.Clamp(startRect.W, 0, 1), h = Math.Clamp(startRect.H, 0, 1);
        double x = startRect.X + (double.IsFinite(dx) ? dx : 0);
        double y = startRect.Y + (double.IsFinite(dy) ? dy : 0);
        return (Math.Clamp(x, 0, 1 - w), Math.Clamp(y, 0, 1 - h), w, h);
    }

    internal static double? NormAspect(double? cropAspect, (int W, int H)? frameSize)
    {
        if (cropAspect is not double r || frameSize is not { W: > 0, H: > 0 } size) return null;
        double ratio = r * size.H / size.W;
        return double.IsFinite(ratio) && ratio > 0 ? ratio : null;
    }

    internal static Rect CreateInitialDraft(double? cropAspect, (int W, int H)? frameSize)
    {
        double w = .9, h = .9;
        if (NormAspect(cropAspect, frameSize) is double a)
        {
            if (a < 1) w *= a;
            else h /= a;
        }
        return ((1 - w) / 2, (1 - h) / 2, w, h);
    }

    // Keep the longest on-screen edge and centre when switching presets.
    internal static Rect ReseedFromCurrent(Rect? currentDraft, ref double? cropAspect, (int W, int H)? frameSize)
    {
        if (currentDraft is not { } draft || TryClampToUnit(draft) is not { } c ||
            frameSize is not { } size || NormAspect(cropAspect, size) is null)
            return CreateInitialDraft(cropAspect, frameSize);

        bool portrait = c.H * size.H > c.W * size.W;
        double a = cropAspect!.Value;
        if ((a < 1) != portrait && Math.Abs(a - 1) > 1e-6 && double.IsFinite(1 / a))
            cropAspect = 1 / a;
        if (NormAspect(cropAspect, size) is not double ratio) return c;
        double w = portrait ? c.H * ratio : c.W, h = portrait ? c.H : c.W / ratio;
        Fit(ref w, ref h, 1, 1);
        return CropRebase.Clamp01((c.X + (c.W - w) / 2, c.Y + (c.H - h) / 2, w, h));
    }

    // Read intent from the unconstrained box. Hysteresis avoids flipping near the diagonal.
    internal static void MaybeSwapOrientation(double dw, double dh, ref double? cropAspect, (int W, int H)? frameSize)
    {
        if (cropAspect is not double a || Math.Abs(a - 1) < 1e-6 || NormAspect(a, frameSize) is null ||
            frameSize is not { } size || dw <= 1e-6 || dh <= 1e-6) return;
        double dragged = dw * size.W / (dh * size.H);
        if ((a > 1 ? dragged < 1 / (1 + OrientSwapMargin) : dragged > 1 + OrientSwapMargin)
            && double.IsFinite(1 / a)) cropAspect = 1 / a;
    }

    private static double Unit(double x) => double.IsNaN(x) ? 0 : Math.Clamp(x, 0, 1);

    private static void Fit(ref double w, ref double h, double availableW, double availableH)
    {
        // An extreme ratio can overflow the derived side before fitting.
        if (double.IsPositiveInfinity(w)) { w = availableW; h = 0; return; }
        if (double.IsPositiveInfinity(h)) { w = 0; h = availableH; return; }
        double scale = Math.Min(1, Math.Min(w > 0 ? availableW / w : 1, h > 0 ? availableH / h : 1));
        w = Math.Min(w * scale, availableW);
        h = Math.Min(h * scale, availableH);
    }

    internal static Rect ApplyDrag(string? handle, Rect startRect, (double X, double Y) startNorm,
        (double X, double Y) pointerNorm, ref double? cropAspect, (int W, int H)? frameSize)
    {
        if (handle == "move")
            return ClampPointAndSizeForMove(startRect, pointerNorm.X - startNorm.X, pointerNorm.Y - startNorm.Y);

        double mx = Unit(pointerNorm.X), my = Unit(pointerNorm.Y);
        double ax, ay, w, h;
        bool left, up, corner;
        if (handle == "new")
        {
            ax = Unit(startNorm.X);
            ay = Unit(startNorm.Y);
            left = mx < ax;
            up = my < ay;
            w = Math.Abs(mx - ax);
            h = Math.Abs(my - ay);
            corner = true;
        }
        else
        {
            string hd = handle ?? "";
            var r = TryClampToUnit(startRect) ?? startRect;
            double x = Unit(r.X), y = Unit(r.Y);
            double x2 = Math.Max(x, Unit(r.X + r.W)), y2 = Math.Max(y, Unit(r.Y + r.H));
            left = hd.Contains('l');
            up = hd.Contains('t');
            if (left) x = Math.Min(mx, Math.Max(0, x2 - MinDragExtent));
            if (up) y = Math.Min(my, Math.Max(0, y2 - MinDragExtent));
            if (hd.Contains('r')) x2 = Math.Max(mx, Math.Min(1, x + MinDragExtent));
            if (hd.Contains('b')) y2 = Math.Max(my, Math.Min(1, y + MinDragExtent));
            ax = left ? x2 : x;
            ay = up ? y2 : y;
            w = x2 - x;
            h = y2 - y;
            corner = hd is "tl" or "tr" or "bl" or "br";
        }

        if (corner) MaybeSwapOrientation(w, h, ref cropAspect, frameSize);
        if (NormAspect(cropAspect, frameSize) is double aspect)
        {
            if (corner ? w / Math.Max(h, 1e-6) > aspect : handle is "l" or "r") h = w / aspect;
            else if (corner || handle is "t" or "b") w = h * aspect;
            // Scale both dimensions together about the fixed opposite edge/corner.
            Fit(ref w, ref h, left ? ax : 1 - ax, up ? ay : 1 - ay);
        }
        double rx = Unit(left ? ax - w : ax), ry = Unit(up ? ay - h : ay);
        return (rx, ry, Math.Min(w, 1 - rx), Math.Min(h, 1 - ry));
    }
}
