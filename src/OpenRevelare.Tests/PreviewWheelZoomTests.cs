using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class PreviewWheelZoomTests
{
    [Fact]
    public void Mac_scroll_deltas_have_the_same_effect_whether_delivered_in_one_event_or_many()
    {
        // AppKit can send the same movement in several small events. A full 15% per event
        // exaggerated that movement and made the result depend on how the events were split.
        double oneEvent = MainWindow.WheelZoomFactor(1, proportional: true);
        double tenEvents = Math.Pow(MainWindow.WheelZoomFactor(0.1, proportional: true), 10);
        Assert.Equal(oneEvent, tenEvents, 12);
        Assert.Equal(1, tenEvents * MainWindow.WheelZoomFactor(-1, proportional: true), 12);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Zero_vertical_delta_does_not_zoom_on_horizontal_scroll(bool proportional)
    {
        Assert.Equal(1, MainWindow.WheelZoomFactor(0, proportional));
    }
}
