using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

internal static class StripWorkbenchActions
{
    internal static int ApplyLayout(StripPlan source, IEnumerable<StripPlan> plans)
    {
        if (source.Skipped || source.Preview is not { } preview) return 0;
        double aspect = (double)preview.PixelSize.Width / preview.PixelSize.Height;
        int count = 0;
        foreach (var other in plans)
        {
            if (other == source || other.Skipped || other.Vertical != source.Vertical ||
                other.Preview is not { } target) continue;
            double ratio = (double)target.PixelSize.Width / target.PixelSize.Height / aspect;
            if (ratio < .8 || ratio > 1.2) continue;
            other.ApplyLayoutFrom(source);
            count++;
        }
        return count;
    }
}
