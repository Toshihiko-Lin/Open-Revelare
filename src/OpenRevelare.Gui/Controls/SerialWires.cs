using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace OpenRevelare.Gui.Controls;

public enum SerialGraphTopology { Horizontal, Grid2x2, Vertical }

public sealed class SerialGraphGrid : Control
{
    public static readonly StyledProperty<IBrush> DotBrushProperty =
        AvaloniaProperty.Register<SerialGraphGrid, IBrush>(nameof(DotBrush), Brushes.Gray);
    public IBrush DotBrush { get => GetValue(DotBrushProperty); set => SetValue(DotBrushProperty, value); }

    static SerialGraphGrid() => AffectsRender<SerialGraphGrid>(DotBrushProperty);

    public override void Render(DrawingContext context)
    {
        for (int y = 6; y < Bounds.Height; y += 14)
            for (int x = 6; x < Bounds.Width; x += 14)
                context.DrawEllipse(DotBrush, null, new(x, y), 1, 1);
    }
}

public sealed class SerialWires : Control
{
    internal IReadOnlyList<Grid> Cards { get; set; } = [];
    public SerialGraphTopology Topology { get; internal set; }
    public bool Ribbon { get; internal set; }
    public int ActiveThroughNode { get; internal set; } = 3;

    internal static SerialGraphTopology ChooseTopology(bool ribbon, Size slot)
    {
        double aspect = slot.Width / Math.Max(1, slot.Height);
        if (ribbon || slot.Width >= 440 && (slot.Height < 156 || aspect >= 2.2))
            return SerialGraphTopology.Horizontal;
        if (slot.Width < 272 || slot.Height >= 260 && aspect < .78)
            return SerialGraphTopology.Vertical;
        return SerialGraphTopology.Grid2x2;
    }

    // The wire layer spans the same grid as the cards, including rounded star-track edges.
    internal (Point Start, Point Tip) Connection(int index)
    {
        Rect from = Cards[index].Bounds, to = Cards[index + 1].Bounds;
        if (to.Top >= from.Bottom)
            return (new(from.Center.X, from.Bottom + 1), new(to.Center.X, to.Top - 2));
        if (to.Left >= from.Right)
            return (new(from.Right + 1, from.Center.Y), new(to.Left - 2, to.Center.Y));
        return (new(from.Left - 1, from.Center.Y), new(to.Right + 2, to.Center.Y));
    }

    public override void Render(DrawingContext c)
    {
        var active = ActiveThroughNode < 3 && this.TryFindResource("AccentBrush", ActualThemeVariant, out var resource)
            && resource is IBrush accent ? accent : Brushes.Gray;
        var pen = new Pen(active, 1.5);
        var disconnected = new Pen(Brushes.Gray, 1.5, DashStyle.Dash);
        var marker = new Pen(Brushes.Gray, 1.5);
        for (int i = 0; i + 1 < Cards.Count; i++)
        {
            var (start, tip) = Connection(i);
            Vector delta = tip - start;
            if (delta.Length < 5) continue;
            var direction = delta / delta.Length;
            var wing = new Vector(-direction.Y, direction.X) * 3;
            if (i >= ActiveThroughNode)
            {
                using (c.PushOpacity(.6)) c.DrawLine(disconnected, start, tip);
                // Keep the slash clear of the LOG badge in the vertical gap.
                var center = direction.Y != 0 ? tip - direction * 3 : start + delta / 2;
                var slash = wing - direction * 1.5;
                c.DrawLine(marker, center - slash, center + slash);
                continue;
            }
            c.DrawLine(pen, start, tip);
            c.DrawLine(pen, tip, tip - direction * 4 + wing);
            c.DrawLine(pen, tip, tip - direction * 4 - wing);
        }
    }
}
