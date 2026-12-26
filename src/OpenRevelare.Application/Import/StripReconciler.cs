using OpenRevelare.Core;
using Cell = (double X, double Y, double W, double H);

namespace OpenRevelare.Application;

public static class StripReconciler
{
    private const double Epsilon = 1e-4;

    public static IReadOnlyList<FrameParams> Reconcile(IReadOnlyList<FrameParams> existingFrames,
        IReadOnlyList<SplitFrameSpec> newSpecs, double splitMargin,
        Func<FrameParams, Cell>? initialCrop = null)
    {
        var matched = new FrameParams?[newSpecs.Count];
        var used = new bool[existingFrames.Count];
        // Reserve exact identities before a moved or newly added neighbour can claim them.
        for (int i = 0; i < newSpecs.Count; i++)
        {
            int j = Enumerable.Range(0, existingFrames.Count)
                .Where(j => !used[j] && existingFrames[j].SplitCell is { } old && Same(old, newSpecs[i].Cell))
                .OrderBy(j => Math.Abs(i - j)).FirstOrDefault(-1);
            if (j < 0) continue;
            matched[i] = existingFrames[j];
            used[j] = true;
        }

        var candidates = from i in Enumerable.Range(0, newSpecs.Count)
                         where matched[i] is null
                         from j in Enumerable.Range(0, existingFrames.Count)
                         where !used[j]
                         let score = IoU(existingFrames[j].SplitCell ?? (0, 0, 1, 1), newSpecs[i].Cell)
                         where score > .15
                         orderby score descending, Math.Abs(i - j)
                         select (i, j);
        foreach (var (i, j) in candidates)
        {
            if (matched[i] is not null || used[j]) continue;
            matched[i] = existingFrames[j];
            used[j] = true;
        }

        double margin = double.IsFinite(splitMargin) ? Math.Max(0, splitMargin) : 0;
        return newSpecs.Select((spec, i) =>
        {
            FrameParams? old = matched[i];
            var p = (old ?? existingFrames.FirstOrDefault())?.Clone() ?? new FrameParams();
            var cell = spec.Cell;
            if (old?.SplitCell is { } previous && Same(previous, cell)
                && Math.Abs(old.Rotation - spec.Rotation) < Epsilon && old.QuarterTurns == spec.QuarterTurns)
                return p;

            if (old is null)
            {
                ResetScene(p);
                p.FlipH = p.FlipV = p.DustEnabled = false;
                p.DustSpots.Clear();
                p.AutomaticDustMask = null;
            }
            else
            {
                bool Inside(double x, double y) =>
                    x >= cell.X - margin * cell.W && x <= cell.X + cell.W * (1 + margin) &&
                    y >= cell.Y - margin * cell.H && y <= cell.Y + cell.H * (1 + margin);
                p.DustSpots.RemoveAll(spot => !Inside(spot.X, spot.Y)
                    && spot.Path?.Any(v => Inside(v.X, v.Y)) != true);
                ClearPartialMask(p, cell);
            }
            p.SplitCell = cell;
            p.Rotation = spec.Rotation;
            p.QuarterTurns = spec.QuarterTurns & 3;
            // The editor stores crops after orientation. Unchanged inner crops never pass here.
            p.CropRect = initialCrop?.Invoke(p) ?? cell;
            p.AutoCropReviewReason = "";
            p.AutoCropRecovery = null;
            return p;
        }).ToArray();
    }

    public static FrameParams RestoreWholeFrame(IReadOnlyList<FrameParams> existingFrames)
    {
        var p = existingFrames.First().Clone();
        p.SplitCell = p.CropRect = null;
        p.AutoCropReviewReason = "";
        p.AutoCropRecovery = null;
        ClearPartialMask(p, (0, 0, 1, 1));
        return p;
    }

    private static void ClearPartialMask(FrameParams p, Cell cell)
    {
        if (p.AutomaticDustMask?.Bounds is { } b &&
            (cell.X < b.X || cell.Y < b.Y || cell.X + cell.W > b.X + b.W + 1e-12 ||
             cell.Y + cell.H > b.Y + b.H + 1e-12))
            p.AutomaticDustMask = null;
    }

    private static bool Same(Cell a, Cell b) =>
        Math.Abs(a.X - b.X) < Epsilon && Math.Abs(a.Y - b.Y) < Epsilon &&
        Math.Abs(a.W - b.W) < Epsilon && Math.Abs(a.H - b.H) < Epsilon;

    private static double IoU(Cell a, Cell b)
    {
        double w = Math.Max(0, Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X));
        double h = Math.Max(0, Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y));
        return w * h / (a.W * a.H + b.W * b.H - w * h);
    }

    public static void ResetScene(FrameParams p)
    {
        p.PrintExposureEv = 0;
        p.PrinterLights = [0, 0, 0];
        ResetStage2(p);
    }

    public static void ResetStage2(FrameParams p)
    {
        p.WbGains = [1, 1, 1];
        p.ExposureEv = p.BlackPoint = p.Contrast = p.Highlights = p.Shadows = p.Saturation = 0;
        p.WhitePoint = 1;
        p.CurvePointsM = [];
        p.CurvePointsR = [];
        p.CurvePointsG = [];
        p.CurvePointsB = [];
        p.CurvePreserveHue = true;
        p.CurveHasEndpoints = false;
    }
}
