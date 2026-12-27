using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

internal static class StripWorkbenchActions
{
    internal static int ApplyLayout(StripPlan source, IEnumerable<StripPlan> plans)
    {
        int count = 0;
        foreach (var other in LayoutTargets(source, plans))
        {
            other.ApplyLayoutFrom(source);
            count++;
        }
        return count;
    }

    internal static IEnumerable<StripPlan> LayoutTargets(StripPlan source, IEnumerable<StripPlan> plans)
    {
        if (source.Skipped || source.Preview is not { } preview) yield break;
        double aspect = (double)preview.PixelSize.Width / preview.PixelSize.Height;
        foreach (var other in plans)
        {
            if (other == source || other.Skipped || other.Vertical != source.Vertical ||
                other.Preview is not { } target) continue;
            double ratio = (double)target.PixelSize.Width / target.PixelSize.Height / aspect;
            if (ratio < .8 || ratio > 1.2) continue;
            yield return other;
        }
    }
}
