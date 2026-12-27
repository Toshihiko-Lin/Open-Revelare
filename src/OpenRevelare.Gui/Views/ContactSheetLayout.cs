namespace OpenRevelare.Gui.Views;

public readonly record struct ContactSheetMetrics(
    double SheetWidth, double SheetHeight, int Columns, int Rows, double CellWidth,
    double ThumbHeight, double CellHeight, double GridHeight, int PageSize, int PageCount,
    int PageIndex, int StartIndex, int VisibleCount);

public static class ContactSheetLayout
{
    public const int BorderThickness = 1, InnerPadding = 12, CellGap = 8;
    // Card border, two 40 DIP toolbars, table padding and 8 DIP above/below the film.
    public const int FixedChromeHeight = 2 * (BorderThickness + 40 + InnerPadding + 8);

    public static ContactSheetMetrics Compute(double cardWidth, double cardHeight,
        int frameCount, int requestedPageIndex = 0)
    {
        frameCount = Math.Max(0, frameCount);
        double width = Math.Max(0, Math.Floor(cardWidth));
        double inner = Math.Max(0, width - 2 * (BorderThickness + InnerPadding));
        double available = Math.Max(0, Math.Floor(cardHeight) - FixedChromeHeight);
        // Choose the nearest whole grid, then share the remaining space across every cell.
        int columns = frameCount == 1 ? 1 : Math.Max(1, (int)Math.Round(inner / 152));
        int rows = frameCount == 1 ? 1 : Math.Max(1, (int)Math.Round(available / 130));
        double cellWidth = Math.Floor((inner + CellGap) / columns) - CellGap;
        double cellHeight = Math.Floor((available + CellGap) / rows) - CellGap;
        double gridHeight = rows * cellHeight + (rows - 1) * CellGap;
        int size = columns * rows;
        int count = PageForFrame(frameCount - 1, size) + 1;
        int page = Math.Clamp(requestedPageIndex, 0, count - 1);
        int start = page * size;
        return new(width, gridHeight + FixedChromeHeight, columns, rows, cellWidth, cellHeight,
            cellHeight, gridHeight, size, count, page, start, Math.Min(size, frameCount - start));
    }

    public static int PageForFrame(int frameIndex, int pageSize) => Math.Max(0, frameIndex) / Math.Max(1, pageSize);

    public static int MoveFocus(int focusedIndex, int deltaCol, int deltaRow, int frameCount, int columns) =>
        frameCount <= 0 ? -1 : (int)Math.Clamp(focusedIndex + (long)deltaCol + (long)deltaRow * Math.Max(1, columns), 0, frameCount - 1);
}
