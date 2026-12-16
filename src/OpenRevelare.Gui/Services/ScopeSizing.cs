namespace OpenRevelare.Gui.Services;

public static class ScopeSizing
{
    public const double DefaultHeight = 156;
    public const double ExpandedHeight = 276;
    public const double MinHeight = 112;
    public const double MaxHeight = 420;
    public const double ExpandedThreshold = 216;
    public const double ReservedInspectorHeight = 260;

    public static double MaxHeightForWorkspace(double workspaceHeight)
    {
        if (!double.IsFinite(workspaceHeight) || workspaceHeight <= 0)
            return MaxHeight;

        return Math.Clamp(workspaceHeight - ReservedInspectorHeight, MinHeight, MaxHeight);
    }

    public static double Clamp(double height, double workspaceHeight = 0)
    {
        double maxHeight = MaxHeightForWorkspace(workspaceHeight);
        if (!double.IsFinite(height) || height <= 0)
            return Math.Min(DefaultHeight, maxHeight);

        return Math.Clamp(Math.Round(height), MinHeight, maxHeight);
    }

    public static bool IsExpanded(double height) => height >= ExpandedThreshold;

    public static double Toggle(double currentHeight, double workspaceHeight = 0) =>
        IsExpanded(currentHeight) ? Clamp(DefaultHeight, workspaceHeight) : Clamp(ExpandedHeight, workspaceHeight);
}
