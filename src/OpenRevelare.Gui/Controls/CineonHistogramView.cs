using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Controls;

public sealed class CineonHistogramView : Control
{
    public static readonly StyledProperty<CodeHistogram?> DataProperty =
        AvaloniaProperty.Register<CineonHistogramView, CodeHistogram?>(nameof(Data));
    public CodeHistogram? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    static CineonHistogramView() => AffectsRender<CineonHistogramView>(DataProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty)
            AutomationProperties.SetHelpText(this, Data is { } ? Loc.T("Cineon 直方图，0–1023") : null);
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 2 || Bounds.Height < 16) return;
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        double baseline = Bounds.Height - (Bounds.Height >= 36 ? 14 : 0);
        if (Data is { Count: > 0 } data) DrawTrace(context, data, baseline);
        var guide = new Pen(Brushes.Gold, 1, DashStyle.Dash);
        double lastRight = -4;
        foreach (int marker in CineonPlacement.Markers)
        {
            double x = marker * Bounds.Width / 1024;
            context.DrawLine(guide, new(x, 0), new(x, baseline));
            if (Bounds.Height < 36 || marker == 1023 && Bounds.Height <= 100) continue;
            var label = new FormattedText(marker.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.Gold);
            // Nearby references (445 and 470) label opposite sides of their marker.
            double left = marker == 445 ? x - label.Width - 2 : x + 2;
            left = Math.Clamp(left, 0, Math.Max(0, Bounds.Width - label.Width));
            if (left < lastRight + 2 || left + label.Width > Bounds.Width) continue;
            context.DrawText(label, new(left, baseline));
            lastRight = left + label.Width;
        }
    }

    private void DrawTrace(DrawingContext context, CodeHistogram data, double baseline)
    {
        IBrush[] colors = [Brushes.OrangeRed, Brushes.LimeGreen, Brushes.CornflowerBlue, Brushes.White];
        double max = Math.Log(1 + data.Bins.Max(c => c.Max()));
        for (int c = 0; c < 4; c++)
        {
            var pen = new Pen(colors[c], .8);
            for (int i = 0; i < 1024; i++)
            {
                int count = data.Bins[c][i];
                if (count == 0) continue;
                double x = i * Bounds.Width / 1024;
                double y = baseline * (1 - Math.Log(1 + count) / max);
                context.DrawLine(pen, new(x, baseline), new(x, y));
            }
        }
    }
}
