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
        Assert.True(a.Lift > b.Lift && b.Lift > c.Lift);
        Assert.Equal((48f, 36f, 32f), (a.U, b.U, c.U));
        Assert.Equal(a.HalfWidth * 3, c.HalfWidth);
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
        var mg = neutral with
        {
            Mode = EnlargerHeadMode.CondenserMultigrade
        };
        Assert.True(Beam(mg).B < Beam(mg with { Grade = 6 }).B);
    }

    [Fact]
    public void PhysicalTargetsFollowMovingAssemblies()
    {
        foreach (var mode in Enum.GetValues<EnlargerHeadMode>())
            foreach (double m in new[]
            {
                1,
                2.25,
                3
            }

            )
            {
                var frame = default(RigFrame)with
                {
                    Mode = mode,
                    Magnification = m
                };
                var k = Linkage(m);
                bool mg = mode == EnlargerHeadMode.CondenserMultigrade;
                Assert.Equal(mg ? MultigradeFilter : HeadMode, Hit(50, -20, frame));
                Assert.Equal(mg ? MultigradeFilter : LiftCarriage, Hit(157, 113 + k.Lift, frame));
                Assert.Equal(LiftCarriage, Hit(300, 133 + k.Lift, frame));
                Assert.Equal(NegativeCarrier, Hit(60, 162 + k.Lift, frame));
                Assert.Equal(LensAperture, Hit(157, 226 + k.Lens, frame));
                Assert.Equal(MiniEasel, Hit(120, 303, frame));
                foreach (double safe in new[]
                {
                    0,
                    .5,
                    1
                }

                )
                {
                    var(x, y) = k.Ruby(safe);
                    Assert.Equal(RubySafeFilter, Hit(x, y, frame with { Safe = safe }));
                }

                Assert.Equal(FocusingLoupe, Hit(330, 300, frame));
                Assert.Equal(None, Hit(342, 249, frame));
                Assert.Equal(FocusingLoupe, Hit(342, 249, frame with { Picked = true }));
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
            view.MultigradeStepRequested += (_, e) => events.Add($"mg{e.Delta}");
            void Click(Point p, RawInputModifiers mods = RawInputModifiers.None)
            {
                window.MouseMove(p, mods);
                window.MouseDown(p, MouseButton.Left, mods);
                window.MouseUp(p, MouseButton.Left, mods);
            }

            Click(new(50, 20));
            Point lens = new(175, 275), carrier = new(80, 204);
            Click(lens);
            Click(lens, RawInputModifiers.Shift);
            window.MouseWheel(lens, new Vector(0, 1));
            Click(carrier);
            Click(carrier, RawInputModifiers.Shift);
            window.MouseWheel(carrier, new Vector(0, 1));
            Click(new(251, 322));
            Click(new(166, 342));
            Click(new(350, 343));
            view.HeadMode = EnlargerHeadMode.CondenserMultigrade;
            Click(new(175, 153));
            window.MouseWheel(new(175, 153), new Vector(0, -1));
            Assert.Equal(new[] { "head", "lens1", "lens-1", "lens1", "frame1", "box", "frame-1", "ruby", "easel", "loupe", "mg1", "mg-1" }, events);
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
            Point start = new(318, 173), end = new(318, 141);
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
            window.MouseWheel(start, new Vector(0, 1));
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
            Point start = new(318, 173);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(318, 141), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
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
            view.PreflashPercent = 6.5;
            await Task.Delay(350);
            Assert.False(view.Animating);
            Assert.Equal(1, view.Frame.Safe);
            Assert.Equal(1, view.Frame.Dip);
            Assert.Equal(0, view.Frame.Slide);
            Assert.Equal(6.5, view.Frame.Flash);
        }
        finally
        {
            window.Close();
        }
    }
}
