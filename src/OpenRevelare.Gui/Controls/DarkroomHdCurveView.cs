using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Controls;

public sealed class DarkroomHdCurveView : Control
{
    public static readonly StyledProperty<DarkroomHdPlotData?> DataProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, DarkroomHdPlotData?>(nameof(Data));
    public static readonly StyledProperty<double[]?> MarkersProperty =
        AvaloniaProperty.Register<DarkroomHdCurveView, double[]?>(nameof(Markers));
    public double[]? Markers { get => GetValue(MarkersProperty); set => SetValue(MarkersProperty, value); }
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
        DataProperty, MarkersProperty, FlashProperty, MatteProperty, AxisBrushProperty, GridBrushProperty, TextBrushProperty,
        CurveLumaBrushProperty, CurveRBrushProperty, CurveGBrushProperty, CurveBBrushProperty, LabelFontFamilyProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty)
            AutomationProperties.SetHelpText(this, Data is { LogExposure.Length: > 0, DMax.Length: > 0 } data
                ? Loc.F($"相纸 H&D 曲线，log H {data.LogExposure[0]:0.0}–{data.LogExposure[^1]:0.0}，最大密度 {data.DMax.Max():0.00}")
                : Loc.T("暂无相纸曲线"));
    }

    public override void Render(DrawingContext context)
    {
        if ((TextBrush ?? AxisBrush ?? CurveLumaBrush) is not { } ink) return;
        var face = new Typeface(LabelFontFamily);
        FormattedText Measure(string text) => new(text, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, face, 11, ink);
        if (Data is not { } data)
        {
            var empty = Measure(Loc.T("暂无相纸曲线"));
            context.DrawText(empty, new((Bounds.Width - empty.Width) / 2, (Bounds.Height - empty.Height) / 2));
            return;
        }

        var axis = new Pen(AxisBrush ?? ink, 1, DashStyle.Dash);
        var floorPen = new Pen(ink, 1.25, DashStyle.Dot);
        var grid = new Pen(GridBrush ?? ink, .5);
        double max = Math.Ceiling(data.DMax.Max() * 2) / 2;
        var density = Measure("D");
        var exposure = Measure("log H");
        var xs = Enumerable.Range(0, 5).Select(i => Measure($"{data.LogExposure[0] + i * (data.LogExposure[^1] - data.LogExposure[0]) / 4:0.0}")).ToArray();
        var ys = Enumerable.Range(0, 5).Select(i => Measure($"{max * i / 4:0.00}")).ToArray();
        double left = density.Width + ys.Max(t => t.Width) + 12;
        double lineHeight = Math.Max(density.Height, exposure.Height) + 4;
        double right = Bounds.Width - Math.Max(exposure.Width, xs[^1].Width / 2) - 4;
        double top = lineHeight + ys[^1].Height / 2;
        double bottom = Bounds.Height - lineHeight - ys[0].Height / 2;
        if (right <= left || bottom <= top) return;
        var plot = new Rect(left, top, right - left, bottom - top);
        context.DrawText(density, new(1, plot.Center.Y - density.Height / 2));
        context.DrawText(exposure, new(plot.Right + 4, plot.Bottom - exposure.Height));

        double cursor = 2;
        void Legend(string text, Pen pen)
        {
            var label = Measure(text);
            if (cursor + 22 + label.Width > Bounds.Width) return;
            context.DrawLine(pen, new(cursor, label.Height / 2), new(cursor + 18, label.Height / 2));
            context.DrawText(label, new(cursor + 22, 0));
            cursor += label.Width + 36;
        }
        Legend(Loc.T("实测"), new Pen(ink, 1.5));
        if (Flash > 0) Legend(Loc.T("预闪"), axis);
        if (Matte > 0) Legend(Loc.T("哑光下限"), floorPen);

        double lastRight = 0, lastTop = Bounds.Height;
        for (int i = 0; i <= 4; i++)
        {
            double x = plot.Left + i * plot.Width / 4, y = plot.Bottom - i * plot.Height / 4;
            context.DrawLine(i == 2 ? axis : grid, new(x, plot.Top), new(x, plot.Bottom));
            context.DrawLine(grid, new(plot.Left, y), new(plot.Right, y));
            if (y + ys[i].Height / 2 <= lastTop)
            {
                context.DrawText(ys[i], new(plot.Left - ys[i].Width - 5, y - ys[i].Height / 2));
                lastTop = y - ys[i].Height / 2 - 2;
            }
            if (x - xs[i].Width / 2 >= lastRight)
            {
                context.DrawText(xs[i], new(x - xs[i].Width / 2, plot.Bottom + ys[0].Height / 2 + 2));
                lastRight = x + xs[i].Width / 2 + 6;
            }
        }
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
        if (Markers is { Length: 2 } markers)
        {
            for (int i = 0; i < 2; i++)
            {
                double fraction = (markers[i]-data.LogExposure[0])/(data.LogExposure[^1]-data.LogExposure[0]);
                if (fraction is < 0 or > 1) continue;
                double x = plot.Left + plot.Width*fraction;
                context.DrawLine(new Pen(i == 0 ? CurveGBrush ?? ink : CurveBBrush ?? ink, 1.5, DashStyle.Dash),
                    new(x,plot.Top), new(x,plot.Bottom));
                context.DrawText(Measure(i == 0 ? "G" : "S"),new(x+2,plot.Top));
            }
        }
        double floor = data.ActualFloorDensity.Average();
        if (Matte > 0)
        {
            double y = plot.Bottom - plot.Height * floor / max;
            context.DrawLine(floorPen, new(plot.Left, y), new(plot.Right, y));
        }
    }
}

public sealed class RingAroundPanel : Panel
{
    // Candidate order is centre, +Y, -Y, +M, -M, +C, -C.
    private static readonly Point[] Positions = [new(1, 1), new(.5, 0), new(1.5, 2), new(2, 1), new(0, 1), new(.5, 2), new(1.5, 0)];
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = Math.Min(availableSize.Width, 368);
        var cell = new Size(width / 3, Math.Min(availableSize.Height / 3, width * 100 / 444));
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
