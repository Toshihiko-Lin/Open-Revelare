namespace OpenRevelare.Gui.Views;

public readonly record struct ContactSheetMetrics(
    double SheetWidth, double SheetHeight, int Columns, int Rows, double CellWidth,
    double ThumbHeight, double CellHeight, double GridHeight, int PageSize, int PageCount,
    int PageIndex, int StartIndex, int VisibleCount);

public static class ContactSheetLayout
{
    // The table fills the viewport. Only the paginated thumbnail grid is width-limited.
    public const int OuterMargin = 16, MaxSheetWidth = 820, FiveColumnThreshold = 640;
    public const int InnerPadding = 12, CellGap = 8, CaptionHeight = 24, FixedChromeHeight = 104;

    public static ContactSheetMetrics Compute(double viewportWidth, double viewportHeight,
        int frameCount, int requestedPageIndex = 0)
    {
        frameCount = Math.Max(0, frameCount);
        double width = Math.Clamp(Math.Floor(viewportWidth - 2 * OuterMargin), 0, MaxSheetWidth);
        double inner = width - 2 * InnerPadding;
        int columns = width >= FiveColumnThreshold ? 5 : Math.Clamp((int)((inner + CellGap) / (48 + CellGap)), 1, 4);
        double cellWidth = Math.Max(48, Math.Floor((inner - (columns - 1) * CellGap) / columns));
        double thumb = Math.Floor(cellWidth * .75);
        double cellHeight = thumb + CaptionHeight;
        double available = Math.Max(cellHeight, Math.Floor(viewportHeight - 2 * OuterMargin - FixedChromeHeight));
        int rows = Math.Max(1, (int)Math.Floor((available + CellGap) / (cellHeight + CellGap)));
        double gridHeight = rows * cellHeight + (rows - 1) * CellGap;
        int size = columns * rows;
        int count = PageForFrame(frameCount - 1, size) + 1;
        int page = Math.Clamp(requestedPageIndex, 0, count - 1);
        int start = page * size;
        return new(width, gridHeight + FixedChromeHeight, columns, rows, cellWidth, thumb,
            cellHeight, gridHeight, size, count, page, start, Math.Min(size, frameCount - start));
    }

    public static int PageForFrame(int frameIndex, int pageSize) => Math.Max(0, frameIndex) / Math.Max(1, pageSize);

    public static int MoveFocus(int focusedIndex, int deltaCol, int deltaRow, int frameCount, int columns) =>
        frameCount <= 0 ? -1 : (int)Math.Clamp(focusedIndex + (long)deltaCol + (long)deltaRow * Math.Max(1, columns), 0, frameCount - 1);
}
