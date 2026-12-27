using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Controls;

public sealed class DarkroomHdCurveView : Control
{
    public static readonly StyledProperty<DarkroomHdPlotData?> DataProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, DarkroomHdPlotData?>(nameof(Data));
    public static readonly StyledProperty<double> FlashProperty = AvaloniaProperty.Register<DarkroomHdCurveView, double>(nameof(Flash));
    public static readonly StyledProperty<double> MatteProperty = AvaloniaProperty.Register<DarkroomHdCurveView, double>(nameof(Matte));
    public DarkroomHdPlotData? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Flash { get => GetValue(FlashProperty); set => SetValue(FlashProperty, value); }
    public double Matte { get => GetValue(MatteProperty); set => SetValue(MatteProperty, value); }

    public static readonly StyledProperty<IBrush?> AxisBrushProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, IBrush?>(nameof(AxisBrush));
    public IBrush? AxisBrush { get => GetValue(AxisBrushProperty); set => SetValue(AxisBrushProperty, value); }
    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, IBrush?>(nameof(GridBrush));
    public IBrush? GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public static readonly StyledProperty<IBrush?> TextBrushProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, IBrush?>(nameof(TextBrush));
    public IBrush? TextBrush { get => GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public static readonly StyledProperty<IBrush?> CurveLumaBrushProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, IBrush?>(nameof(CurveLumaBrush));
    public IBrush? CurveLumaBrush { get => GetValue(CurveLumaBrushProperty); set => SetValue(CurveLumaBrushProperty, value); }
    public static readonly StyledProperty<IBrush?> CurveRBrushProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, IBrush?>(nameof(CurveRBrush));
    public IBrush? CurveRBrush { get => GetValue(CurveRBrushProperty); set => SetValue(CurveRBrushProperty, value); }
    public static readonly StyledProperty<IBrush?> CurveGBrushProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, IBrush?>(nameof(CurveGBrush));
    public IBrush? CurveGBrush { get => GetValue(CurveGBrushProperty); set => SetValue(CurveGBrushProperty, value); }
    public static readonly StyledProperty<IBrush?> CurveBBrushProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, IBrush?>(nameof(CurveBBrush));
    public IBrush? CurveBBrush { get => GetValue(CurveBBrushProperty); set => SetValue(CurveBBrushProperty, value); }
    public static readonly StyledProperty<FontFamily> LabelFontFamilyProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, FontFamily>(nameof(LabelFontFamily), new FontFamily("JetBrains Mono, Consolas, monospace"));
    public FontFamily LabelFontFamily { get => GetValue(LabelFontFamilyProperty); set => SetValue(LabelFontFamilyProperty, value); }

    static DarkroomHdCurveView() => AffectsRender<DarkroomHdCurveView>(
        DataProperty, FlashProperty, MatteProperty, AxisBrushProperty, GridBrushProperty, TextBrushProperty,
        CurveLumaBrushProperty, CurveRBrushProperty, CurveGBrushProperty, CurveBBrushProperty, LabelFontFamilyProperty);

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data || Bounds.Width < 80 || Bounds.Height < 80) return;
        var plot = new Rect(35, 12, Bounds.Width - 48, Bounds.Height - 60);
        double max = Math.Ceiling(data.DMax.Max() * 2) / 2;
        if ((TextBrush ?? AxisBrush ?? CurveLumaBrush) is not { } ink) return;
        var typeface = new Typeface(LabelFontFamily);
        var axis = new Pen(AxisBrush ?? ink, 1, DashStyle.Dash);
        void Label(string label, double x, double y) => context.DrawText(new FormattedText(label,
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, ink), new Point(x, y));
        var grid = new Pen(GridBrush ?? ink, .5);
        for (int i = 0; i <= 4; i++)
        {
            double x = plot.Left + i * plot.Width / 4, y = plot.Bottom - i * plot.Height / 4;
            context.DrawLine(i == 2 ? axis : grid, new(x, plot.Top), new(x, plot.Bottom));
            context.DrawLine(grid, new(plot.Left, y), new(plot.Right, y));
            Label($"{max * i / 4:0.00}", 4, y - 7);
            Label($"{data.LogExposure[0] + i * (data.LogExposure[^1] - data.LogExposure[0]) / 4:0.0}", x - 10, plot.Bottom + 2);
        }
        Label("D", 2, plot.Top + 8);
        Label("log H", plot.Center.X + 26, plot.Bottom + 2);
        IBrush[] colors = data.Density.Length == 1 ? [CurveLumaBrush ?? ink]
            : [CurveRBrush ?? ink, CurveGBrush ?? ink, CurveBBrush ?? ink];
        for (int c = 0; c < colors.Length; c++)
        {
            void Curve(double[] values, Pen pen)
            {
                Point At(int i) => new(plot.Left + i * plot.Width / (values.Length - 1), plot.Bottom - values[i] * plot.Height / max);
                var path = new StreamGeometry();
                using (var line = path.Open())
                {
                    line.BeginFigure(At(0), false);
                    for (int i = 1; i < values.Length; i++) line.LineTo(At(i));
                    line.EndFigure(false);
                }
                context.DrawGeometry(null, pen, path);
            }
            Curve(data.Density[c], new Pen(colors[c], 1.5));
            if (Flash > 0) Curve(data.PreflashedDensity[c], new Pen(colors[c], 1, DashStyle.Dash));
        }
        double floor = data.MatteFloorDensity.Average();
        if (Matte > 0)
        {
            double y = plot.Bottom - plot.Height * floor / max;
            context.DrawLine(axis, new(plot.Left, y), new(plot.Right, y));
        }
        double min = data.PaperBaseReflectance.Average(v => -Math.Log10(v));
        Label($"Dmin {min:0.00}    Dmax {data.DMax.Average():0.00}    Dmatte {floor:0.00}", 14, plot.Bottom + 25);
    }
}

public sealed class RingAroundPanel : Panel
{
    // Candidate order is centre, +Y, -Y, +M, -M, +C, -C.
    private static readonly Point[] Positions = [new(1, 1), new(.5, 0), new(1.5, 2), new(2, 1), new(0, 1), new(.5, 2), new(1.5, 0)];
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = Math.Min(availableSize.Width, 368);
        var cell = new Size(width / 3, width * 100 / 444);
        foreach (var child in Children) child.Measure(cell);
        return new Size(width, cell.Height * 3);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        double w = finalSize.Width / 3, h = finalSize.Height / 3;
        for (int i = 0; i < Children.Count; i++)
            Children[i].Arrange(new Rect(Positions[i].X * w, Positions[i].Y * h, w, h));
        return finalSize;
    }
}
