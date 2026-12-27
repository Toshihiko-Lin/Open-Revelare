using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ContactSheetLayoutTests
{
    [Theory]
    [InlineData(594, 574, 562, 480, 4, 3, 128, 96)]
    [InlineData(874, 674, 820, 534, 5, 3, 152, 114)]
    [InlineData(1022, 774, 820, 680, 5, 4, 152, 114)]
    public void Every_frame_appears_once_in_whole_rows(int width, int height, int sheetWidth,
        int sheetHeight, int columns, int rows, int cellWidth, int thumbHeight)
    {
        foreach (int count in new[] { 0, 1, 12, 13, 15, 16, 20, 21, 36, 37 })
        {
            int size = columns * rows;
            int pages = Math.Max(1, (count + size - 1) / size);
            Assert.Equal(0, ContactSheetLayout.Compute(width, height, count, -1).PageIndex);
            Assert.Equal(pages - 1, ContactSheetLayout.Compute(width, height, count, int.MaxValue).PageIndex);
            int seen = 0;
            for (int page = 0; page < pages; page++)
            {
                var m = ContactSheetLayout.Compute(width, height, count, page);
                Assert.Equal(sheetWidth, m.SheetWidth);
                Assert.Equal(sheetHeight, m.SheetHeight);
                Assert.Equal((columns, rows, size, pages), (m.Columns, m.Rows, m.PageSize, m.PageCount));
                Assert.Equal(cellWidth, m.CellWidth);
                Assert.Equal(thumbHeight, m.ThumbHeight);
                Assert.Equal(seen, m.StartIndex);
                Assert.Equal(Math.Min(size, count - seen), m.VisibleCount);
                seen += m.VisibleCount;
                VerifyBounds(m, width, height);
            }
            Assert.Equal(count, seen);
        }
    }

    [Theory]
    [InlineData(671, 620, 4)]
    [InlineData(672, 620, 5)]
    [InlineData(380, 1100, 4)]
    [InlineData(2000, 290, 5)]
    [InlineData(190, 380, 2)]
    public void Threshold_and_aspect_ratios(double width, double height, int columns)
    {
        var m = ContactSheetLayout.Compute(width, height, 37);
        Assert.Equal(columns, m.Columns);
        VerifyBounds(m, width, height);
    }

    [Fact]
    public void Expanding_the_light_table_beyond_the_grid_preserves_page_and_focus()
    {
        var normal = ContactSheetLayout.Compute(900, 700, 48, 1);
        var wide = ContactSheetLayout.Compute(1920, 700, 48, 1);
        Assert.Equal(normal, wide);
        Assert.Equal(1, ContactSheetLayout.PageForFrame(wide.StartIndex, wide.PageSize));
    }

    private static void VerifyBounds(ContactSheetMetrics m, double width, double height)
    {
        Assert.True(m.SheetWidth <= width - 32 && m.SheetHeight <= height - 32);
        for (int i = 0; i < m.PageSize; i++)
        {
            double x = 12 + i % m.Columns * (m.CellWidth + 8);
            double y = 52 + i / m.Columns * (m.CellHeight + 8);
            Assert.True(x + m.CellWidth <= m.SheetWidth - 12);
            Assert.True(y + m.CellHeight <= m.SheetHeight - 52);
        }
        Assert.Equal(m.SheetHeight, 104 + m.Rows * m.CellHeight + (m.Rows - 1) * 8);
        Assert.True(m.SheetHeight + 8 + m.CellHeight > height - 32);
    }

    [Fact]
    public void Unmeasured_viewport_and_empty_roll_have_safe_defaults()
    {
        var m = ContactSheetLayout.Compute(0, 0, 0, 100);
        Assert.Equal((1, 1, 1, 0, 0), (m.Columns, m.Rows, m.PageCount, m.StartIndex, m.VisibleCount));
        Assert.Equal(0, ContactSheetLayout.PageForFrame(-1, 0));
        Assert.Equal(-1, ContactSheetLayout.MoveFocus(0, 1, 0, 0, 0));
    }

    [Fact]
    public void Focus_wraps_rows_and_pages_and_stops_at_roll_ends()
    {
        Assert.Equal(0, ContactSheetLayout.PageForFrame(11, 12));
        Assert.Equal(1, ContactSheetLayout.PageForFrame(12, 12));
        Assert.Equal(0, ContactSheetLayout.MoveFocus(0, -1, 0, 14, 4));
        Assert.Equal(12, ContactSheetLayout.MoveFocus(11, 1, 0, 14, 4));
        Assert.Equal(8, ContactSheetLayout.MoveFocus(12, 0, -1, 14, 4));
        Assert.Equal(13, ContactSheetLayout.MoveFocus(11, 0, 1, 14, 4));
        Assert.Equal(13, ContactSheetLayout.MoveFocus(13, 1, 0, 14, 4));
    }
}
