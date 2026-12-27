using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace OpenRevelare.Gui.Controls;

public sealed class SerialWires : Control
{
    public bool Ribbon { get; set; }
    public override void Render(DrawingContext c)
    {
        double w = Bounds.Width, h = Bounds.Height;
        var dots = Brush.Parse("#40888888");
        if (!Ribbon)
            for (int y = 6; y < h; y += 14)
                for (int x = 6; x < w; x += 14) c.DrawEllipse(dots, null, new(x,y), 1, 1);
        var pen = new Pen(Brushes.Gray, 1.5);
        void Arrow(Point center, Vector direction, double half)
        {
            var tip = center + direction * (half - 2);
            var wing = new Vector(-direction.Y, direction.X) * 3;
            c.DrawLine(pen, center - direction * half, tip);
            c.DrawLine(pen, tip, tip - direction * 4 + wing);
            c.DrawLine(pen, tip, tip - direction * 4 - wing);
        }
        if (Ribbon)
        {
            for (int i = 1; i <= 3; i++) Arrow(new((w + 16) * i / 4 - 8, h/2), new(1,0), 8);
            return;
        }
        Arrow(new(w/2, (h-28)/4), new(1,0), 9);
        Arrow(new(w/2, (3*h+28)/4), new(-1,0), 9);
        Arrow(new((3*w+18)/4, h/2), new(0,1), Math.Max(14,h/4-46));
    }
}
