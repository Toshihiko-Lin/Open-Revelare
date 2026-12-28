namespace OpenRevelare.Gui.Services;

/// <summary>Shared spacing rhythm for the archival contact print and lab record.</summary>
internal static class SheetDesign
{
    public const double ReferenceWidth = 2048;
    public const double SpacingUnit = 8;

    // Five frame gaps form the paper inset, matching the wordmark/metadata inset in the footer.
    public const double PaperInset = SpacingUnit * 5;
}
