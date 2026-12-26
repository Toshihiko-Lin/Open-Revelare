using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Media;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Views;

internal sealed class SplitDialogOverlay(Canvas scene, StripPlan plan, Rect imageRect, double margin,
    int selected, int viewTurns, double zoom)
{
    private static readonly IBrush Frame = Brush.Parse("#3DD598");
    private static readonly IBrush SelectionWash = Brush.Parse("#1A69A3DE");
    private static readonly IBrush Top = Brush.Parse("#69A3DE");
    private static readonly IBrush SelectedTop = Brush.Parse("#8EC0F2");
    private static readonly IBrush TopOutline = Brush.Parse("#AA121212");
    private static readonly IBrush Badge = Brush.Parse("#CC121212");
    private static readonly IBrush SelectedBadge = Brush.Parse("#E04177B0");
    private static readonly IBrush BadgeRim = Brush.Parse("#38FFFFFF");
    private static readonly IBrush SelectedBadgeRim = Brush.Parse("#66FFFFFF");
    private static readonly IBrush BadgeText = Brush.Parse("#F0F1F4");
    private static readonly FontFamily BadgeFont = new("JetBrains Mono, Consolas, monospace");

    public void Draw()
    {
        DrawMarginBoxes();
        DrawFrameBoxes();
        DrawDividers();
        DrawEndHandles();
    }

    private void MarkTop(Rect r, int index)
    {
        int turns = plan.FrameQuarterTurns[index] & 3;
        bool active = index == selected;
        bool side = (turns & 1) != 0;
        double thickness = (active ? 6 : 5) / zoom;
        double length = Math.Min(42 / zoom, (side ? r.Height : r.Width) * .55);
        double inset = Math.Min(6, Math.Min(r.Width, r.Height) / 4);
        var centre = turns switch
        {
            1 => new Point(r.Left + inset, r.Center.Y),
            2 => new Point(r.Center.X, r.Bottom - inset),
            3 => new Point(r.Right - inset, r.Center.Y),
            _ => new Point(r.Center.X, r.Top + inset),
        };
        var bar = new Border
        {
            Width = side ? thickness : length, Height = side ? length : thickness,
            Background = active ? SelectedTop : Top, CornerRadius = new CornerRadius(thickness / 2),
            BorderBrush = TopOutline, BorderThickness = new Thickness(1 / zoom),
            UseLayoutRounding = false, IsHitTestVisible = false,
        };
        Canvas.SetLeft(bar, centre.X - bar.Width / 2);
        Canvas.SetTop(bar, centre.Y - bar.Height / 2);
        scene.Children.Add(bar);
        var badge = new Border
        {
            Width = 34 / zoom, Height = 20 / zoom, CornerRadius = new CornerRadius(10 / zoom),
            Background = active ? SelectedBadge : Badge, UseLayoutRounding = false,
            BorderBrush = active ? SelectedBadgeRim : BadgeRim, BorderThickness = new Thickness(1 / zoom),
            Child = new TextBlock
            {
                Text = $"#{index + 1}", FontFamily = BadgeFont, FontSize = 12 / zoom, FontWeight = FontWeight.SemiBold,
                TextAlignment = TextAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Foreground = active ? Brushes.White : BadgeText,
            },
            RenderTransform = new RotateTransform(-viewTurns * 90), IsHitTestVisible = false,
        };
        Canvas.SetLeft(badge, r.Center.X - badge.Width / 2);
        Canvas.SetTop(badge, r.Center.Y - badge.Height / 2);
        scene.Children.Add(badge);
    }

    /// <summary>One outline per frame, so the user sees what will be imported.</summary>
    private void DrawFrameBoxes()
    {
        for (int i = 0; i < plan.Edges.Count - 1; i++)
        {
            double lo = plan.Edges[i], hi = plan.Edges[i + 1];
            Rect r = plan.Vertical
                ? new Rect(imageRect.X + plan.CrossLo * imageRect.Width,
                           imageRect.Y + lo * imageRect.Height,
                           (plan.CrossHi - plan.CrossLo) * imageRect.Width,
                           (hi - lo) * imageRect.Height)
                : new Rect(imageRect.X + lo * imageRect.Width,
                           imageRect.Y + plan.CrossLo * imageRect.Height,
                           (hi - lo) * imageRect.Width,
                           (plan.CrossHi - plan.CrossLo) * imageRect.Height);

            var box = new Border
            {
                Width = Math.Max(1, r.Width - 2),
                Height = Math.Max(1, r.Height - 2),
                Background = i == selected ? SelectionWash : null,
                BorderBrush = i == selected ? PreviewOverlayStyle.MarqueeBrush : Frame,
                BorderThickness = new Thickness(i == selected ? 2 : PreviewOverlayStyle.FrameStrokeThickness),
                UseLayoutRounding = false,
                CornerRadius = new CornerRadius(2),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(box, r.X + 1);
            Canvas.SetTop(box, r.Y + 1);
            scene.Children.Add(box);
            MarkTop(r, i);
        }
    }

    /// <summary>
    /// Short tick marks on the strip's four outer edges, at their midpoints.
    ///
    /// The frame outlines already draw those edges, but as a plain rectangle they read as a static
    /// annotation — nothing distinguishes them from a label, and a user who can see the box cutting
    /// into their photograph will not think to try dragging it. The ticks borrow the dividers'
    /// colour, which is the dialog's existing vocabulary for "this one moves".
    /// </summary>
    private void DrawEndHandles()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xFF, 0xC1, 0x07));
        double aOrigin = plan.Vertical ? imageRect.Y : imageRect.X;
        double aExtent = plan.Vertical ? imageRect.Height : imageRect.Width;
        double cOrigin = plan.Vertical ? imageRect.X : imageRect.Y;
        double cExtent = plan.Vertical ? imageRect.Width : imageRect.Height;

        // Centre of the strip on each axis, so a tick sits in the middle of the edge it marks.
        double aMid = aOrigin + (plan.Edges[0] + plan.Edges[^1]) / 2 * aExtent;
        double cMid = cOrigin + (plan.CrossLo + plan.CrossHi) / 2 * cExtent;
        const double len = 22, thick = 3;

        void Tick(double alongPx, double crossPx, bool acrossStrip)
        {
            // acrossStrip: the tick lies along the strip's short axis (marks an END);
            // otherwise it lies along its length (marks a SIDE).
            bool horizontalBar = plan.Vertical ? acrossStrip : !acrossStrip;
            var bar = new Border
            {
                Background = brush,
                Width = horizontalBar ? len : thick,
                Height = horizontalBar ? thick : len,
                CornerRadius = new CornerRadius(1.5),
                IsHitTestVisible = false,
            };
            double x = plan.Vertical ? crossPx : alongPx;
            double y = plan.Vertical ? alongPx : crossPx;
            Canvas.SetLeft(bar, x - (horizontalBar ? len : thick) / 2);
            Canvas.SetTop(bar, y - (horizontalBar ? thick : len) / 2);
            scene.Children.Add(bar);
        }

        Tick(aOrigin + plan.Edges[0] * aExtent, cMid, acrossStrip: true);
        Tick(aOrigin + plan.Edges[^1] * aExtent, cMid, acrossStrip: true);
        Tick(aMid, cOrigin + plan.CrossLo * cExtent, acrossStrip: false);
        Tick(aMid, cOrigin + plan.CrossHi * cExtent, acrossStrip: false);
    }

    /// <summary>How far a divider sticks out past each side of its strip, in pixels. Enough to
    /// read as a handle that spans the strip rather than as an edge flush with it, and not so
    /// much that it reaches a neighbouring strip on a multi-strip scan.</summary>
    private const double DividerOverhang = 4;

    /// <summary>
    /// The draggable interior dividers, drawn over the boxes.
    ///
    /// Spans the STRIP, not the whole preview — a divider belongs to one piece of film and says
    /// nothing about what is beside it. Drawn full-width it ran clean across the OTHER strips of
    /// a multi-strip scan, laying strip 1's frame boundaries over strip 2's photographs, where
    /// they are both wrong and impossible to attribute to the strip that owns them.
    /// </summary>
    private void DrawDividers()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xFF, 0xC1, 0x07));

        double cOrigin = plan.Vertical ? imageRect.X : imageRect.Y;
        double cExtent = plan.Vertical ? imageRect.Width : imageRect.Height;
        double cLo = cOrigin + plan.CrossLo * cExtent - DividerOverhang;
        double cLen = (plan.CrossHi - plan.CrossLo) * cExtent + DividerOverhang * 2;

        for (int i = 1; i < plan.Edges.Count - 1; i++)
        {
            double t = plan.Edges[i];
            var bar = new Border
            {
                Background = brush,
                Width = plan.Vertical ? cLen : 3,
                Height = plan.Vertical ? 3 : cLen,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(bar, plan.Vertical ? cLo : imageRect.X + t * imageRect.Width - 1.5);
            Canvas.SetTop(bar, plan.Vertical ? imageRect.Y + t * imageRect.Height - 1.5 : cLo);
            scene.Children.Add(bar);
        }
    }

    /// <summary>
    /// The margin drawn as a dashed box outside each frame — what the crop tool will have to work
    /// with later, shown at the moment the dividers are being decided.
    ///
    /// Clipped to the image, which is not cosmetic: the outermost frames sit against the file edge
    /// and genuinely get less slack (or none) on that side, and a band drawn past the picture would
    /// promise room that will not exist.
    /// </summary>
    private void DrawMarginBoxes()
    {
        if (margin <= 0.0005) return;
        double m = margin;
        var stroke = new SolidColorBrush(Color.FromRgb(0x3D, 0xD5, 0x98), 0.45);
        for (int i = 0; i < plan.Edges.Count - 1; i++)
        {
            double lo = plan.Edges[i], hi = plan.Edges[i + 1];
            double span = hi - lo, pad = span * m;
            double alo = Math.Max(0.0, lo - pad), ahi = Math.Min(1.0, hi + pad);
            double clo = plan.CrossLo, chi = plan.CrossHi;
            double cpad = (chi - clo) * m;
            double aclo = Math.Max(0.0, clo - cpad), achi = Math.Min(1.0, chi + cpad);

            Rect r = plan.Vertical
                ? new Rect(imageRect.X + aclo * imageRect.Width,
                           imageRect.Y + alo * imageRect.Height,
                           (achi - aclo) * imageRect.Width,
                           (ahi - alo) * imageRect.Height)
                : new Rect(imageRect.X + alo * imageRect.Width,
                           imageRect.Y + aclo * imageRect.Height,
                           (ahi - alo) * imageRect.Width,
                           (achi - aclo) * imageRect.Height);

            // Rectangle, not Border: only a Shape carries StrokeDashArray, and the dashes are what
            // distinguish "room available" from the solid frame edge itself.
            var box = new Avalonia.Controls.Shapes.Rectangle
            {
                Width = Math.Max(1, r.Width),
                Height = Math.Max(1, r.Height),
                Stroke = stroke,
                StrokeThickness = 1,
                StrokeDashArray = new AvaloniaList<double>(4, 3),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(box, r.X);
            Canvas.SetTop(box, r.Y);
            scene.Children.Add(box);
        }
    }

}
