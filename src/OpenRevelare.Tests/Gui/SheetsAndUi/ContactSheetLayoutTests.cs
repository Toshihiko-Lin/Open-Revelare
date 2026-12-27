using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ContactSheetLayoutTests
{
    [Theory]
    [InlineData(594, 574, 4, 3)]
    [InlineData(874, 674, 5, 4)]
    [InlineData(1022, 774, 6, 5)]
    [InlineData(1000, 630, 6, 4)]
    [InlineData(1280, 730, 8, 4)]
    [InlineData(1440, 830, 9, 5)]
    public void Every_frame_appears_once_in_whole_rows(int width, int height, int columns, int rows)
    {
        foreach (int count in new[] { 0, 1, 12, 13, 15, 16, 20, 21, 24, 36, 37, 72 })
        {
            int size = count == 1 ? 1 : columns * rows;
            int pages = Math.Max(1, (count + size - 1) / size);
            Assert.Equal(0, ContactSheetLayout.Compute(width, height, count, -1).PageIndex);
            Assert.Equal(pages - 1, ContactSheetLayout.Compute(width, height, count, int.MaxValue).PageIndex);
            int seen = 0;
            for (int page = 0; page < pages; page++)
            {
                var m = ContactSheetLayout.Compute(width, height, count, page);
                Assert.Equal(width - 32, m.SheetWidth);
                Assert.Equal(count == 1 ? (1, 1) : (columns, rows), (m.Columns, m.Rows));
                Assert.Equal((size, pages), (m.PageSize, m.PageCount));
                Assert.Equal(m.CellHeight, m.ThumbHeight);
                Assert.InRange(m.Columns * m.CellWidth + (m.Columns - 1) * 8,
                               (width - 56) * .99, width - 56);
                Assert.Equal(seen, m.StartIndex);
                Assert.Equal(Math.Min(size, count - seen), m.VisibleCount);
                seen += m.VisibleCount;
                VerifyBounds(m, width, height);
            }
            Assert.Equal(count, seen);
        }
    }

    [Theory]
    [InlineData(739, 620, 4)]
    [InlineData(741, 620, 5)]
    [InlineData(380, 1100, 2)]
    [InlineData(2000, 290, 13)]
    [InlineData(190, 380, 1)]
    public void Threshold_and_aspect_ratios(double width, double height, int columns)
    {
        var m = ContactSheetLayout.Compute(width, height, 37);
        Assert.Equal(columns, m.Columns);
        VerifyBounds(m, width, height);
    }

    [Fact]
    public void Resize_repages_around_the_same_frame()
    {
        const int focus = 35;
        foreach (int width in new[] { 900, 1920, 1000 })
        {
            var first = ContactSheetLayout.Compute(width, 700, 48);
            int page = ContactSheetLayout.PageForFrame(focus, first.PageSize);
            var resized = ContactSheetLayout.Compute(width, 700, 48, page);
            Assert.Equal(width == 1920 ? 0 : 1, resized.PageIndex);
            Assert.InRange(focus, resized.StartIndex, resized.StartIndex + resized.VisibleCount - 1);
        }
    }

    private static void VerifyBounds(ContactSheetMetrics m, double width, double height)
    {
        Assert.True(m.SheetWidth <= width - 32 && m.SheetHeight <= height - 32);
        for (int i = 0; i < m.PageSize; i++)
        {
            double x = 12 + i % m.Columns * (m.CellWidth + 8);
            double y = 60 + i / m.Columns * (m.CellHeight + 8);
            Assert.True(x + m.CellWidth <= m.SheetWidth - 12);
            Assert.True(y + m.CellHeight <= m.SheetHeight - 60);
        }
        Assert.Equal(m.SheetHeight, 120 + m.Rows * m.CellHeight + (m.Rows - 1) * 8);
        Assert.InRange(height - 32 - m.SheetHeight, 0, m.Rows - 1);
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
