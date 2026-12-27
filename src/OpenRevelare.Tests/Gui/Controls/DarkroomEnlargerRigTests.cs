using System.Numerics;
using SkiaSharp;
using static OpenRevelare.Gui.Controls.RigCamera3D;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using OpenRevelare.Gui.Controls;
using static OpenRevelare.Gui.Controls.DarkroomEnlargerRigMath;
using static OpenRevelare.Gui.Controls.EnlargerHotZone;
using Xunit;

namespace OpenRevelare.Tests;
[Collection("Workbench controls")]
public sealed class DarkroomEnlargerRigTests
{
    [Fact]
    public void ThinLensAndCropShareClampedMagnification()
    {
        var a = Linkage(1);
        var b = Linkage(2);
        var c = Linkage(3);
        Assert.True(a.StageY < b.StageY && b.StageY < c.StageY);
        Assert.Equal((132f, 99f, 88f), (a.U, b.U, c.U));
        Assert.Equal(66 * (1 + 1 / 2.25), Linkage(2.25).U, 4);
        Assert.Equal(a, Linkage(0));
        Assert.Equal(c, Linkage(4));
        Assert.Equal((.5, 0d, .5, .5), CropRect(2, 1, -1));
        var fit = Fit(900, 824);
        Assert.Equal((0d, 0d), fit.Local(106, 80));
    }

    [Fact]
    public void ShutterAndMechanicalTiming()
    {
        Assert.Equal(1, ShutterDip(0));
        Assert.Equal(.77, ShutterDip(37.5), 8);
        Assert.Equal(.08, ShutterDip(75), 8);
        Assert.Equal(.885, ShutterDip(135), 8);
        Assert.Equal(1, ShutterDip(195));
        Assert.Equal(1, ShutterDip(75, true));
        Assert.Equal(1, Ease(0, 180, true));
        Assert.Equal(.875, Ease(90, 180));
        Assert.Equal(1, CarrierSlide(110));
        Assert.Equal(0, CarrierSlide(220));
        Assert.Equal(0, CarrierSlide(110, true));
    }

    [Fact]
    public void OnlyLedPowerTracksSeconds()
    {
        var neutral = default(RigFrame);
        Assert.Equal(Beam(neutral), Beam(neutral with { Exposure = 4 }));
        Assert.True(Beam(neutral with { Yellow = 55 }).B < Beam(neutral).B);
        var led = neutral with
        {
            Mode = EnlargerHeadMode.AdditiveRgbLed,
            Red = 1
        };
        Assert.Equal(1 - Math.Exp(-20d / 11), Beam(led).R, 10);
        Assert.True(Beam(led with { Exposure = -1 }).Power < Beam(led).Power);
    }

    [Fact]
    public void FourBoardCornersAndContactsShareThePaperPlane()
    {
        var q = BoardTop;
        Vector3[] corners = [q.A, q.B, q.C, q.D];
        Assert.Equal(4, corners.Distinct().Count());
        Assert.Equal(460, Vector3.Distance(q.A, q.B));
        Assert.Equal(420, Vector3.Distance(q.B, q.C));
        Assert.Equal(0, Vector3.Dot(q.B - q.A, q.C - q.B));
        var matrix = ProjectPlaneHomography(Board, Vector3.UnitX, Vector3.UnitZ);
        foreach (var v in corners.Concat(new[] { Flange, EaselCenter, LoupeBase, new Vector3(-122, 0, 87) }))
        {
            Assert.Equal(0, v.Y);
            var p = Project(v); var mapped = matrix.MapPoint(v.X, v.Z);
            Assert.InRange(Math.Abs(p.X - mapped.X) + Math.Abs(p.Y - mapped.Y), 0, .001f);
        }
        foreach (var rect in new[] { Quad.Rect(Flange, 102, 104), Quad.Rect(EaselCenter, 296, 222), Quad.Rect(LoupeBase, 70, 126) })
        {
            Assert.InRange(rect.A.X, q.A.X, q.B.X); Assert.InRange(rect.C.X, q.A.X, q.B.X);
            Assert.InRange(rect.A.Z, q.A.Z, q.C.Z); Assert.InRange(rect.C.Z, q.A.Z, q.C.Z);
        }
    }

    static Point Screen(Vector3 v)
    {
        var p = Project(v);
        return new(p.X + 18, p.Y + 40);
    }

    [Fact]
    public void MovingJointsMeetAndPillsStayInsideTheFittedStage()
    {
        for (int step = 0; step <= 40; step++)
        {
            var k = Linkage(1 + step / 20d);
            Assert.Equal(k.StageY - 17 - 5, k.BellowsTop);
            Assert.Equal(k.LensY + 4 + 5, k.BellowsBottom, 3);
            Assert.True(k.BellowsBottom < k.BellowsTop);
            Assert.InRange(k.LensY, k.StageY - 151 + 9, k.StageY - 29);
            Assert.Equal(k.LensY - 10, k.Pivot.Y + 90, 3);
            Assert.Equal(new Vector3(0, k.Pivot.Y, 0), k.Ruby(1));
            Assert.Equal(60, Vector3.Distance(k.Pivot, k.Ruby(.5)), 3);
            foreach (bool picked in new[] { false, true })
            {
                var rects = new List<SKRect>();
                foreach (var zone in new[] { HeadMode, LiftCarriage, RubySafeFilter, FocusingLoupe })
                {
                    var (x, y, w) = Badge(zone, k, picked);
                    var rect = SKRect.Create(x + 18, y + 40, w, 22);
                    Assert.True(SKRect.Create(380, 412).Contains(rect));
                    Assert.DoesNotContain(rects, r => r.IntersectsWith(rect));
                    rects.Add(rect);
                }
            }
        }
    }

    [Fact]
    public void PhysicalTargetsFollowMovingAssemblies()
    {
        foreach (var mode in Enum.GetValues<EnlargerHeadMode>())
            foreach (double m in new[] { 1, 2.25, 3 })
            {
                var frame = default(RigFrame) with { Mode = mode, Magnification = m };
                var k = Linkage(m);
                EnlargerHotZone At(Vector3 v, RigFrame state)
                {
                    var p = Project(v); return Hit(p.X, p.Y, state);
                }
                Assert.Equal(HeadMode, Hit(50, -20, frame));
                Assert.Equal(LiftCarriage, At(Wheel(k), frame));
                Assert.Equal(NegativeCarrier, At(new(0, k.StageY - 9, 73), frame));
                Assert.Equal(NegativeCarrier, At(new(-168, k.StageY + 2, 15), frame with { Slide = 1 }));
                Assert.Equal(LensAperture, At(new(0, k.LensY - 40, 38), frame));
                Assert.Equal(MiniEasel, At(EaselCenter, frame));
                foreach (double safe in new[] { 0, .5, 1 })
                    Assert.Equal(RubySafeFilter, At(k.Ruby(safe), frame with { Safe = safe }));
                Assert.Equal(FocusingLoupe, At(LoupeBase + Vector3.UnitY * 8, frame));
                Assert.Equal(FocusingLoupe, At(LoupeBase + Vector3.UnitY * 36, frame with { Picked = true }));
                Assert.Equal(None, Hit(-12, 170, frame));
            }
    }

    static Window Show(DarkroomEnlargerRigView view)
    {
        var window = new Window
        {
            Width = 380,
            Height = 412,
            Content = view,
            SystemDecorations = SystemDecorations.None
        };
        window.Show();
        return window;
    }

    [AvaloniaFact]
    public void HeadlessFramesAreDistinctAndRepeatable()
    {
        var view = new DarkroomEnlargerRigView();
        var window = Show(view);
        try
        {
            byte[] Capture()
            {
                view.InvalidateVisual();
                using var bitmap = window.CaptureRenderedFrame()!;
                using var stream = new MemoryStream();
                bitmap.Save(stream);
                return stream.ToArray();
            }

            var hashes = new HashSet<string>();
            foreach (var theme in new[]
            {
                ThemeVariant.Dark,
                ThemeVariant.Light
            }

            )
                foreach (var mode in Enum.GetValues<EnlargerHeadMode>())
                {
                    window.RequestedThemeVariant = theme;
                    view.HeadMode = mode;
                    var image = Capture();
                    Assert.Equal(image, Capture());
                    Assert.True(hashes.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image))));
                }

            Assert.False(view.Animating);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void GesturesRouteToRequestedOperations()
    {
        var view = new DarkroomEnlargerRigView();
        var window = Show(view);
        try
        {
            var events = new List<string>();
            view.HeadModeToggleRequested += (_, _) => events.Add("head");
            view.ExposureStopStepRequested += (_, e) => events.Add($"lens{e.DeltaStops}");
            view.CarrierAdvanceRequested += (_, e) => events.Add(e.OpenLightbox ? "box" : $"frame{e.Delta}");
            view.NegativeViewToggleRequested += (_, _) => events.Add("ruby");
            view.EaselBladesToggleRequested += (_, _) => events.Add("easel");
            view.LoupeToggleRequested += (_, _) => events.Add("loupe");
            void Click(Point p, RawInputModifiers mods = RawInputModifiers.None)
            {
                window.MouseMove(p, mods);
                window.MouseDown(p, MouseButton.Left, mods);
                window.MouseUp(p, MouseButton.Left, mods);
            }

            Click(new(50, 20));
            var k = Linkage(1);
            Point lens = Screen(new(0, k.LensY - 40, 38)), carrier = Screen(new(0, k.StageY - 9, 73));
            Click(lens);
            Click(lens, RawInputModifiers.Shift);
            window.MouseWheel(lens, new Avalonia.Vector(0, 1));
            Click(carrier);
            Click(carrier, RawInputModifiers.Shift);
            window.MouseWheel(carrier, new Avalonia.Vector(0, 1));
            Click(Screen(k.Ruby(0)));
            Click(Screen(EaselCenter));
            Click(Screen(LoupeBase + 8 * Vector3.UnitY));
            Assert.Equal(new[] { "head", "lens1", "lens-1", "lens1", "frame1", "box", "frame-1", "ruby", "easel", "loupe" }, events);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void LiftDragCommitsOnceAndDoubleClickResets()
    {
        var view = new DarkroomEnlargerRigView();
        var window = Show(view);
        try
        {
            var commits = new List<double>();
            int resets = 0;
            view.MagnificationCommitted += (_, e) => commits.Add(e.Magnification);
            view.MagnificationResetRequested += (_, _) => resets++;
            Point start = Screen(Wheel(Linkage(1))), end = new(start.X, start.Y - 32);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(2, Assert.Single(commits));
            for (int i = 0; i < 2; i++)
            {
                window.MouseDown(end, MouseButton.Left);
                window.MouseUp(end, MouseButton.Left);
            }

            Assert.Equal(1, resets);
            Assert.Equal(1, view.CropMagnification);
            window.MouseWheel(start, new Avalonia.Vector(0, 1));
            Assert.Equal(2, commits.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FineDragRollsBackOnCaptureLoss()
    {
        var view = new DarkroomEnlargerRigView();
        var window = Show(view);
        try
        {
            int commits = 0;
            var changes = new List<double>();
            view.MagnificationChanging += (_, e) => changes.Add(e.Magnification);
            view.MagnificationCommitted += (_, _) => commits++;
            Point start = Screen(Wheel(Linkage(1)));
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X, start.Y - 32), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            Assert.Equal(1.15, view.CropMagnification, 6);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.MouseUp(start, MouseButton.Left);
            Assert.Equal(1, view.CropMagnification);
            Assert.Equal(0, commits);
            Assert.Equal(new[] { 1.15, 1 }, changes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnimationsSettleWithoutIdleTimer()
    {
        var view = new DarkroomEnlargerRigView();
        var window = Show(view);
        try
        {
            view.TriggerCarrierSlide();
            view.IsNegativeView = true;
            await Task.Delay(350);
            Assert.False(view.Animating);
            Assert.Equal(1, view.Frame.Safe);
            Assert.Equal(1, view.Frame.Dip);
            Assert.Equal(0, view.Frame.Slide);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void HeadExteriorTracksMechanicalFiltersOnly()
    {
        using var renderer = new DarkroomEnlargerRigRenderer();
        using var surface = SKSurface.Create(new SKImageInfo(380, 412));
        var neutral = new DarkroomEnlargerRigView().Frame;
        byte[] UpperRig(RigFrame frame)
        {
            renderer.Draw(surface.Canvas, 380, 412, false, frame);
            // At 1x the upper rig includes the seat and excludes the lens and beam.
            using var image = surface.Snapshot(new SKRectI(0, 0, 380, 180));
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        var led = neutral with { Mode = EnlargerHeadMode.AdditiveRgbLed };
        Assert.Equal(UpperRig(led), UpperRig(led with { Red = 2, Green = -2, Blue = 1 }));
        var baseline = UpperRig(neutral);
        Assert.NotEqual(baseline, UpperRig(neutral with { Yellow = 55 }));
        Assert.NotEqual(baseline, UpperRig(neutral with { Magenta = -35 }));
        Assert.NotEqual(baseline, UpperRig(neutral with { Cyan = 20 }));
    }
}
