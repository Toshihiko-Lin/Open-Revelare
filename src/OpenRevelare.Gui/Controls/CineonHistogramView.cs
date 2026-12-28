using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Controls;

public sealed class CineonHistogramView : Control
{
    public static readonly StyledProperty<CodeHistogram?> DataProperty =
        AvaloniaProperty.Register<CineonHistogramView, CodeHistogram?>(nameof(Data));
    public CodeHistogram? Data { get => GetValue(DataProperty); set => SetValue(DataProperty,value); }
    static CineonHistogramView() => AffectsRender<CineonHistogramView>(DataProperty);

    public override void Render(DrawingContext context)
    {
        if (Data is not { Count: > 0 } data) return;
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        IBrush[] colors = [Brushes.OrangeRed,Brushes.LimeGreen,Brushes.CornflowerBlue,Brushes.White];
        double max = Math.Log(1+data.Bins.Max(c => c.Max()));
        for (int c = 0; c < 4; c++)
        {
            var pen = new Pen(colors[c],.8);
            for (int i = 0; i < 1024; i++)
            {
                int count = data.Bins[c][i];
                if (count == 0) continue;
                double x = i*Bounds.Width/1024, y = Bounds.Height*(1-Math.Log(1+count)/max);
                context.DrawLine(pen,new(x,Bounds.Height),new(x,y));
            }
        }
        var guide = new Pen(Brushes.Gold,1,DashStyle.Dash);
        foreach (int marker in CineonPlacement.Markers)
        {
            double x = marker*Bounds.Width/1024;
            context.DrawLine(guide,new(x,0),new(x,Bounds.Height));
        }
    }
}
