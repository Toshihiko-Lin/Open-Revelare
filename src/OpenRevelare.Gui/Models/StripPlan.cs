using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Models;

/// <summary>
/// How one scanned strip is to be cut into frames, while the user is still deciding.
///
/// A strip is described by its DIVIDERS rather than by a list of rects, because that is what
/// the user actually edits and what the detector actually gets wrong. Detection places the
/// frame boundaries accurately — measured frame heights come out even to within a percent —
/// but it can report one frame as two when a blown highlight band inside the picture reads
/// like bare film base. Fixing that means deleting one divider, a single action; the same fix
/// against a list of independent rects would mean editing two of them and keeping their shared
/// edge consistent by hand. Dividers make the shared edge structural: there is only one number,
/// so the frames cannot overlap or leave a gap.
/// </summary>
public sealed partial class StripPlan : ObservableObject
{
    /// <summary>Source scan this plan belongs to.</summary>
    public string Path { get; }

    /// <summary>Which strip of the scan this is, 0-based; 0 when the scan holds only one.</summary>
    public int Index { get; private init; }

    /// <summary>How many strips the scan was found to hold.</summary>
    public int StripCount { get; private init; } = 1;

    /// <summary>Label for the dialog's file list. A multi-strip scan produces several plans
    /// from the one file, so the bare filename would name all of them identically and give the
    /// user no way to tell which row is which; the strip's ordinal is appended in that case
    /// only, leaving the ordinary one-strip scan reading exactly as it did.</summary>
    public string FileName => StripCount > 1
        ? $"{System.IO.Path.GetFileName(Path)} ({Index + 1}/{StripCount})"
        : System.IO.Path.GetFileName(Path);

    /// <summary>Strip's extent across its short axis, normalised — the frames' fixed side edges.</summary>
    public double CrossLo { get; set; }
    public double CrossHi { get; set; }

    /// <summary>True when the strip runs top-to-bottom in the source image.</summary>
    public bool Vertical { get; }

    /// <summary>Where the frames begin and end along the strip, normalised. Two consecutive
    /// entries bound one frame, so N frames have N+1 edges.</summary>
    public List<double> Edges { get; } = new();

    /// <summary>Leave this scan whole — import it as a single frame, uncut.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FrameCount))]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _skipped;

    /// <summary>Low-resolution preview the dialog draws and the detector measured.</summary>
    [ObservableProperty] private Bitmap? _preview;

    /// <summary>Frames this plan currently yields — 1 when skipped or undetected.</summary>
    public int FrameCount => Skipped ? 1 : Math.Max(1, Edges.Count - 1);

    /// <summary>Film-strip caption: the count, or that the scan was left whole.</summary>
    public string Summary => Skipped ? "—" : FrameCount.ToString();

    /// <summary>True when detection found nothing and the edges are a fallback guess.</summary>
    public bool IsFallback { get; private set; }
    public bool UsedDpFallback { get; private set; }
    public StripFormatPreset Format { get; set; }
    public bool EstimateTilt { get; set; }
    public List<int> FrameQuarterTurns { get; } = [];
    private double _tiltAngle;
    public double TiltAngle
    {
        get => _tiltAngle;
        set => _tiltAngle = double.IsFinite(value) ? Math.Clamp(value, -5, 5) : 0;
    }

    // Existing projects may have gaps or per-frame straightening edits. A visit to the
    // workbench alone must not regularise those cells or overwrite individual angles.
    private SplitFrameSpec[]? _original;
    private double[]? _originalEdges;
    private double _originalTilt;

    private StripPlan(string path, bool vertical)
    {
        Path = path;
        Vertical = vertical;
    }

    /// <summary>
    /// Build the plans for <paramref name="image"/> — one per strip the detector found.
    ///
    /// A flatbed scan often holds several strips side by side, and each is cut independently:
    /// they are separate pieces of film, so their frame boundaries do not line up and one
    /// shared divider list could not describe both. Each strip therefore gets its own plan,
    /// with its own dividers and its own side edges, and the dialog lists them separately.
    ///
    /// When detection returns nothing the scan is still given one plan with evenly spaced
    /// edges rather than no plan at all: a dialog with no dividers gives the user nothing to
    /// grab, and an even split is a far better starting point than making them place every
    /// edge by hand. Such a plan is marked <see cref="IsFallback"/> so the UI can say the
    /// numbers are a guess.
    /// </summary>
    public static IReadOnlyList<StripPlan> Detect(string path, ImageBuffer image) =>
        Detect(path, image, StripSplitOptions.Default);

    public static IReadOnlyList<StripPlan> Detect(string path, ImageBuffer image, StripSplitOptions? options)
    {
        options ??= StripSplitOptions.Default;
        var result = StripSplit.DetectStripsDetailed(image, options);
        int count = Math.Max(1, result.Strips.Count);
        var plans = new List<StripPlan>(count);
        for (int i = 0; i < count; i++)
        {
            var band = result.Strips.ElementAtOrDefault(i);
            var plan = FromRects(path, image.Height >= image.Width, band?.Frames ?? [], i, count);
            plan.Format = options.Format;
            plan.EstimateTilt = options.EstimateTilt;
            plan.IsFallback = band is null;
            plan.UsedDpFallback = band?.UsedDpFallback ?? false;
            plan.TiltAngle = result.EstimatedAngleDegrees;
            plans.Add(plan);
        }
        return plans;
    }

    public IReadOnlyList<StripPlan> ReDetect(ImageBuffer image, StripSplitOptions options) =>
        Detect(Path, image, options);

    public static IReadOnlyList<StripPlan> FromExistingFrames(string path, int fullWidth, int fullHeight,
        IReadOnlyList<FrameParams> existingFrames)
    {
        bool vertical = fullHeight >= fullWidth;
        var cells = existingFrames.Where(p => p.SplitCell.HasValue)
            .Select(p => new SplitFrameSpec(p.SplitCell!.Value, p.Rotation, p.QuarterTurns)).ToList();
        if (cells.Count == 0)
        {
            var first = existingFrames.FirstOrDefault();
            cells.Add(new((0, 0, 1, 1), first?.Rotation ?? 0, first?.QuarterTurns ?? 0));
        }
        var bands = cells.GroupBy(s => vertical ? (s.Cell.X, s.Cell.W) : (s.Cell.Y, s.Cell.H))
            .OrderBy(g => g.Key.Item1).ToList();
        return bands.Select((band, index) =>
        {
            var ordered = band.DistinctBy(s => s.Cell).OrderBy(s => vertical ? s.Cell.Y : s.Cell.X).ToArray();
            var rects = ordered.Select(s => new StripSplit.Rect(s.Cell.X, s.Cell.Y, s.Cell.W, s.Cell.H)).ToArray();
            var plan = FromRects(path, vertical, rects, index, bands.Count);
            plan.TiltAngle = ordered[0].Rotation;
            if (ordered.Length == plan.FrameCount)
            {
                plan._original = ordered;
                plan._originalEdges = plan.Edges.ToArray();
                plan._originalTilt = plan.TiltAngle;
                for (int i = 0; i < ordered.Length; i++) plan.FrameQuarterTurns[i] = ordered[i].QuarterTurns & 3;
            }
            return plan;
        }).ToArray();
    }

    public void RotateFrameQuarterTurns(int frameIndex, int delta)
    {
        if ((uint)frameIndex < FrameQuarterTurns.Count)
            FrameQuarterTurns[frameIndex] = (FrameQuarterTurns[frameIndex] + delta) & 3;
    }

    public void ApplyOrientationToAllFrames(int quarterTurns)
    {
        for (int i = 0; i < FrameQuarterTurns.Count; i++) FrameQuarterTurns[i] = quarterTurns & 3;
    }

    public void ApplyLayoutFrom(StripPlan source)
    {
        if (Vertical != source.Vertical || ReferenceEquals(this, source)) return;
        var edges = source.Edges.Where(double.IsFinite).Select(x => Math.Clamp(x, 0, 1)).Distinct().Order().ToArray();
        double lo = Math.Clamp(source.CrossLo, 0, 1), hi = Math.Clamp(source.CrossHi, 0, 1);
        if (edges.Length < 2 || !(lo < hi)) return;
        CrossLo = lo;
        CrossHi = hi;
        Edges.Clear();
        Edges.AddRange(edges);
        Format = Enum.IsDefined(source.Format) ? source.Format : StripFormatPreset.Auto;
        TiltAngle = source.TiltAngle;
        EstimateTilt = source.EstimateTilt;
        IsFallback = source.IsFallback;
        OnPropertyChanged(nameof(IsFallback));
        UsedDpFallback = source.UsedDpFallback;
        _original = null;
        FrameQuarterTurns.Clear();
        FrameQuarterTurns.AddRange(source.FrameQuarterTurns.Select(q => q & 3));
        Notify();
    }

    public IReadOnlyList<SplitFrameSpec> ToFrameSpecs()
    {
        var rects = ToCropRects();
        if (Skipped) return [new(rects[0])];
        return rects.Select((cell, i) =>
        {
            double angle = TiltAngle;
            if (_original is { } original && original.Length == rects.Count &&
                _originalEdges![i] == Edges[i] && _originalEdges[i + 1] == Edges[i + 1])
            {
                var old = original[i].Cell;
                if ((Vertical ? old.X : old.Y) == CrossLo &&
                    (Vertical ? old.X + old.W : old.Y + old.H) == CrossHi) cell = old;
                if (TiltAngle == _originalTilt) angle = original[i].Rotation;
            }
            return new SplitFrameSpec(cell, angle, FrameQuarterTurns.ElementAtOrDefault(i) & 3);
        }).ToArray();
    }

    /// <summary>One strip's plan, from that strip's rects.</summary>
    internal static StripPlan FromRects(string path, bool vertical, IReadOnlyList<StripSplit.Rect> rects,
                                       int index, int total)
    {
        var plan = new StripPlan(path, vertical)
        {
            Index = index,
            StripCount = total,
        };

        var cells = new List<(double X, double Y, double W, double H)>();
        foreach (var r in rects)
            if (CropRebase.TryNormalizeUnit((r.X, r.Y, r.W, r.H), out var cell)) cells.Add(cell);
        if (cells.Count == 0) cells.Add((0, 0, 1, 1));
        cells.Sort((a, b) => vertical ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        plan.CrossLo = vertical ? cells[0].X : cells[0].Y;
        plan.CrossHi = plan.CrossLo + (vertical ? cells[0].W : cells[0].H);

        // Consecutive rects share an edge, so the boundary list is each rect's start plus the
        // final rect's end. Where the detector left a gap between two frames (the gutter it
        // measured), the edge is placed at the middle of that gap.
        foreach (var cell in cells)
        {
            double lo = vertical ? cell.Y : cell.X;
            double hi = lo + (vertical ? cell.H : cell.W);
            if (plan.Edges.Count == 0) plan.Edges.Add(lo);
            else
            {
                double prevHi = plan.Edges[^1];
                if (hi <= prevHi) continue;
                plan.Edges[^1] = (prevHi + lo) / 2.0;
            }
            plan.Edges.Add(hi);
        }
        plan.SyncTurns();
        return plan;
    }

    /// <summary>Re-cut into <paramref name="count"/> evenly spaced frames, keeping the strip's
    /// measured extent. This is what the count stepper does — the user overriding the detector
    /// wants a clean regular split, not their previous manual edges rescaled.</summary>
    public void SetFrameCount(int count)
    {
        double lo = Edges.Count > 0 ? Edges[0] : 0.0;
        double hi = Edges.Count > 0 ? Edges[^1] : 1.0;
        if (!double.IsFinite(lo) || !double.IsFinite(hi) || hi <= lo) return;
        double span = hi - lo;
        int maxBySpan = span >= MinGap ? (int)Math.Floor(span / MinGap) : 1;
        count = Math.Clamp(count, 1, Math.Clamp(maxBySpan, 1, 24));
        Edges.Clear();
        for (int i = 0; i < count; i++) Edges.Add(lo + span * i / count);
        Edges.Add(hi);
        Notify();
    }

    /// <summary>Remove the divider nearest <paramref name="position"/>, merging the two frames
    /// it separated. The outer two edges are the strip's ends and are never removed.</summary>
    public void RemoveDividerNear(double position)
    {
        if (Edges.Count <= 2) return;
        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 1; i < Edges.Count - 1; i++)
        {
            double d = Math.Abs(Edges[i] - position);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        if (best < 0) return;
        SyncTurns();
        FrameQuarterTurns.RemoveAt(best);
        Edges.RemoveAt(best);
        Notify();
    }

    /// <summary>Add a divider at <paramref name="position"/>, splitting the frame it lands in.</summary>
    public void AddDivider(double position)
    {
        if (Edges.Count < 2) return;
        if (position <= Edges[0] || position >= Edges[^1]) return;
        int at = Edges.FindIndex(e => e > position);
        if (at <= 0 || !double.IsFinite(position) ||
            position - Edges[at - 1] < MinGap || Edges[at] - position < MinGap) return;
        SyncTurns();
        FrameQuarterTurns.Insert(at, FrameQuarterTurns[at - 1]);
        Edges.Insert(at, position);
        Notify();
    }

    private const double MinGap = 0.005;

    private static double? Constrain(double position, double min, double max) =>
        double.IsFinite(position) && double.IsFinite(min) && double.IsFinite(max) && min <= max
            ? Math.Clamp(position, min, max) : null;

    /// <summary>Move divider <paramref name="index"/>, kept strictly between its neighbours so
    /// frames can never invert or collapse to nothing.</summary>
    public void MoveDivider(int index, double position)
    {
        if (index <= 0 || index >= Edges.Count - 1) return;
        if (Constrain(position, Edges[index - 1] + MinGap, Edges[index + 1] - MinGap) is not double value) return;
        Edges[index] = value;
        Notify();
    }

    /// <summary>
    /// Move the strip's own END — the first or last edge, which bound the outermost frames.
    ///
    /// These are as fallible as any interior divider and were previously fixed for the life of the
    /// plan: detection derives them from where the film reads as film, which lands inside the
    /// picture whenever the frame runs to the very edge of the strip (nothing bright and flat marks
    /// where it stops) or when the scan's blank tail is mistaken for the end of the last frame. The
    /// user could see the box clipping the photograph and had no way to say so.
    /// </summary>
    public void MoveEnd(bool last, double position)
    {
        if (Edges.Count < 2) return;
        if (Constrain(position, last ? Edges[^2] + MinGap : 0, last ? 1 : Edges[1] - MinGap) is not double value) return;
        Edges[last ? ^1 : 0] = value;
        Notify();
    }

    /// <summary>
    /// Move one of the strip's SIDE edges — the frames' shared long edges, across the strip.
    ///
    /// Shared by every frame on the strip by construction: they are all the same width, cut from
    /// the same piece of film. Detection reads them off the film/surround boundary, which is a
    /// different measurement from the frame's own edge — on a scan trimmed close, or one where the
    /// carrier overlaps the image, the two do not coincide and the box eats into the picture.
    /// </summary>
    public void MoveSide(bool high, double position)
    {
        if (Constrain(position, high ? CrossLo + MinGap : 0, high ? 1 : CrossHi - MinGap) is not double value) return;
        if (high) CrossHi = value;
        else CrossLo = value;
        Notify();
    }

    /// <summary>
    /// The crop rects this plan yields, in source-image coordinates.
    ///
    /// Skipping means "do not cut this strip", which for a lone strip is the whole file. Where
    /// the scan holds several, it is the strip's own box instead: the file also holds the other
    /// strips, so handing back the whole file would import their frames a second time inside
    /// one oversized frame, and the sibling plans would still contribute theirs.
    /// </summary>
    public IReadOnlyList<(double X, double Y, double W, double H)> ToCropRects()
    {
        if (Skipped || Edges.Count < 2)
        {
            if (StripCount <= 1 || Edges.Count < 2)
                return new[] { (0.0, 0.0, 1.0, 1.0) };
            double a = Edges[0], span = Edges[^1] - Edges[0];
            return new[] { Vertical
                ? (CrossLo, a, CrossHi - CrossLo, span)
                : (a, CrossLo, span, CrossHi - CrossLo) };
        }

        var rects = new List<(double, double, double, double)>(Edges.Count - 1);
        for (int i = 0; i < Edges.Count - 1; i++)
        {
            double lo = Edges[i], size = Edges[i + 1] - Edges[i];
            rects.Add(Vertical
                ? (CrossLo, lo, CrossHi - CrossLo, size)
                : (lo, CrossLo, size, CrossHi - CrossLo));
        }
        return rects;
    }

    private void SyncTurns()
    {
        int count = Math.Max(0, Edges.Count - 1);
        if (FrameQuarterTurns.Count > count) FrameQuarterTurns.RemoveRange(count, FrameQuarterTurns.Count - count);
        while (FrameQuarterTurns.Count < count) FrameQuarterTurns.Add(FrameQuarterTurns.LastOrDefault());
    }

    private void Notify()
    {
        SyncTurns();
        OnPropertyChanged(nameof(Edges));
        OnPropertyChanged(nameof(FrameCount));
        OnPropertyChanged(nameof(Summary));
    }
}
