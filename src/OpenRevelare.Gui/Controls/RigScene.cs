using System.Numerics;
using SkiaSharp;
using static OpenRevelare.Gui.Controls.DarkroomEnlargerRigMath;
using static OpenRevelare.Gui.Controls.RigCamera3D;
using static OpenRevelare.Gui.Controls.EnlargerHotZone;
using static System.Numerics.Vector3;

namespace OpenRevelare.Gui.Controls;

// Drawing and picking traverse the same faces in painter order. Decorative strokes
// inherit their underlying part. No native graphics objects are needed for picking.
internal sealed class RigScene(RigFrame frame, DarkroomEnlargerRigRenderer? draw, SKPoint pointer)
{
    readonly Mechanics k = Linkage(frame.Magnification);
    EnlargerHotZone zone, hit;
    const uint Black = 0xff0b0d10, Dark = 0xff20242a, Cast = 0xff444b52, Rim = 0xff838c94,
        Silver = 0xffc0c8cb, Amber = 0xffffbb62, White = 0xfff7f7ed;

    void Face(ReadOnlySpan<SKPoint> p, SKColor color, bool brushed = false)
    {
        if (draw != null)
        {
            draw.Face(p, color, zone, brushed);
            return;
        }
        bool inside = false;
        var a = p[^1];
        foreach (var b in p)
        {
            if ((a.Y > pointer.Y) != (b.Y > pointer.Y) &&
                pointer.X < a.X + (pointer.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y)) inside = !inside;
            a = b;
        }
        if (inside) hit = zone;
    }

    void Panel(Quad q, SKColor color)
    {
        Span<SKPoint> p = stackalloc SKPoint[4];
        ProjectQuad(q, p);
        Face(p, color);
    }

    void Line(Vector3 a, Vector3 b, SKColor color, float width = .65f) => draw?.Stroke(Project(a), Project(b), color, width);
    void Glow(Vector3 a, float w, float h, SKColor color)
    {
        var p = Project(a);
        draw?.Glow(p.X, p.Y, w, h, color);
    }

    static SKColor Shade(SKColor c, float factor) => new((byte)Math.Min(255, c.Red * factor), (byte)Math.Min(255, c.Green * factor), (byte)Math.Min(255, c.Blue * factor), c.Alpha);

    void Loft(Quad low, Quad high, SKColor front, SKColor top, bool brushed = false, bool open = false)
    {
        Span<SKPoint> p = stackalloc SKPoint[8];
        ProjectBox(low, high, p);
        Face([p[1], p[2], p[6], p[5]], Shade(front, .56f));
        Face([p[2], p[3], p[7], p[6]], front, brushed);
        if (!open) Face(p[4..], top);
        Line(high.D, high.C, 0x72ffffff, .48f);
    }

    void Block(Vector3 bottom, float w, float h, float depth, SKColor metal, bool brushed = false) =>
        Loft(Quad.Rect(bottom, w, depth), Quad.Rect(bottom + UnitY * h, w, depth), metal, Shade(metal, 1.65f), brushed);

    void Tube(Vector3 a, Vector3 b, float radius, SKColor body, SKColor cap, bool steel = false, float endRadius = 0, bool knurl = false)
    {
        Span<SKPoint> start = stackalloc SKPoint[32], end = stackalloc SKPoint[32], wall = stackalloc SKPoint[34];
        ProjectCylinder(a, b, radius, endRadius == 0 ? radius : endRadius, start, end);
        bool endNear = Dot(b - a, CameraPos - a) > 0;
        Face(endNear ? start : end, body);
        for (int i = 0; i <= 16; i++)
        {
            int j = (24 + i) % 32;
            wall[i] = start[j]; wall[33 - i] = end[j];
        }
        if (steel) draw?.Metal(start[24], start[8]);
        Face(wall, steel ? SKColors.White : body);
        if (steel) draw?.EndMetal();
        if (knurl) for (int i = 1; i < 16; i++) draw?.Stroke(wall[i], wall[33 - i], i % 2 == 0 ? 0x99ffffff : 0xcc000000, .65f);
        Face(endNear ? end : start, cap);
    }

    void Ring(Vector3 a, float height, float radius, SKColor metal, bool steel = false, bool knurl = false) =>
        Tube(a, a + UnitY * height, radius, metal, Shade(metal, 1.5f), steel, 0, knurl);

    void Bolt(Vector3 p, Vector3 axis, float radius = 5)
    {
        Tube(p, p + axis * 2, radius, Black, Silver);
        Span<SKPoint> socket = stackalloc SKPoint[6];
        var across = Cross(axis, UnitX);
        if (across == Zero) across = UnitY;
        for (int i = 0; i < 6; i++)
        {
            float angle = i * MathF.PI / 3;
            socket[i] = Project(p + axis * 2 + radius * .56f * (across * MathF.Cos(angle) + Cross(axis, across) * MathF.Sin(angle)));
        }
        Face(socket, Black);
    }

    void Girder(float y, float height, float w, float d, SKColor color, bool sleeve = false) =>
        Loft(Quad.Rect(Column(y), w, d), Quad.Rect(Column(y + height), w, d), color, Shade(color, 1.7f), true, sleeve);

    internal void Chassis()
    {
        Glow(Board - 35 * UnitY, 152, 45, 0xe9000000);
        for (int x = -1; x <= 1; x += 2) for (int z = -1; z <= 1; z += 2)
            {
                var foot = new Vector3(x * 208, -37, z * 188);
                Glow(foot, 17, 4, 0xba000000);
                Ring(foot, 11, 15, Black);
            }
        Loft(Quad.Rect(Board - 26 * UnitY, 460, 420), BoardTop, 0xff373b40, 0xff858786, true);
        Line(new(-230, -5, 210), new(230, -5, 210), Black);
        Line(new(230, -5, 210), new(230, -5, -210), Black);
        Glow(Flange, 42, 17, 0xbb000000);
        Block(Flange, 102, 10, 104, Cast);
        Block(Flange + 10 * UnitY, 75, 9, 76, Dark);
        for (int x = -1; x <= 1; x += 2) for (int z = -1; z <= 1; z += 2) Bolt(Flange + new Vector3(x * 42, 10, z * 43), UnitY, 6);
        Girder(19, 639, 52, 48, 0xff373e45);
        for (int i = 50; i <= 650; i += 5)
        {
            var a = Column(i) + new Vector3(-18, 0, 24);
            if (i == 50) Panel(new(a, a + UnitX * 31, Column(650) + new Vector3(13, 0, 24), Column(650) + new Vector3(-18, 0, 24)), Silver);
            Line(a, a + UnitX * (i % 50 == 0 ? 12 : i % 10 == 0 ? 7 : 4), Black, .45f);
            if (i % 50 == 0) draw?.Engrave(a + UnitX * 21 - UnitY * 3, i.ToString(), 3.4f, Black);
            Line(a + UnitX * 36, a + UnitX * 44, Rim, 1);
        }
        for (int i = -1; i <= 1; i += 2)
        {
            var a = Flange + new Vector3(i * 20, 19, 37);
            var b = Column(80) + new Vector3(i * 20, 0, 24);
            Panel(new(a, a + UnitX * 7, b + UnitX * 7, b), Rim);
            Face([Project(a + UnitX * 7), Project(b + UnitX * 7), Project(a + UnitX * 7 - 12 * UnitZ)], Dark);
        }
        var toe = Flange + new Vector3(49, 10, 10);
        var shoulder = Column(78) + new Vector3(26, 0, 10);
        Panel(new(toe, shoulder, shoulder - 10 * UnitZ, toe - 10 * UnitZ), Rim);
        Face([Project(toe), Project(shoulder), Project(toe - 23 * UnitX)], Cast);
        Girder(658, 8, 63, 61, Black);
        Girder(666, 36, 77, 74, Cast);
        Tube(Column(684) + UnitX * 38, Column(684) + UnitX * 43, 17, Dark, Rim);
        Bolt(Column(684) + UnitX * 43, UnitX);
        Line(Column(666) + new Vector3(28, 0, -16), Column(666) + new Vector3(28, 0, 4), Black, 2);
    }

    internal EnlargerHotZone MovingParts()
    {
        zone = MiniEasel; Easel();
        draw?.BeamCone();
        zone = LiftCarriage; Carriage();
        zone = LensAperture; Lens();
        zone = RubySafeFilter; Ruby();
        zone = NegativeCarrier; Carrier();
        zone = LiftCarriage; Head();
        zone = FocusingLoupe; Loupe();
        return hit;
    }

    void Easel()
    {
        Glow(EaselCenter, 98, 29, 0x97000000);
        Panel(Quad.Rect(EaselCenter, 296, 222), Dark);
        Panel(Quad.Rect(EaselCenter, 270, 196), 0xfff2ede1);
        draw?.Print();
        for (int i = -1; i <= 1; i += 2)
        {
            Block(new(0, 0, i * 106), 296, 8, 10, Cast);
            Block(new(i * 143, 0, 0), 10, 8, 202, Cast);
            if (!frame.Blades) continue;
            Block(new(0, 0, i * 96), 276, 3, 10, Dark);
            Block(new(i * 132, 0, 0), 12, 3, 182, Black);
        }
        if (frame.Blades) for (int i = -125; i <= 125; i += 5)
            {
                int length = i % 25 == 0 ? 8 : 4;
                Line(new(i, 3, -100), new(i, 3, -100 + length), Silver, .45f);
                if (Math.Abs(i) < 90) Line(new(-137, 3, i), new(-137 + length, 3, i), Silver, .45f);
            }
    }

    void Carriage()
    {
        float y = k.StageY;
        var hub = Column(y);
        Vector3 Tape(float h, float z) => Column(h) + new Vector3(28, 0, z);
        Panel(new(Tape(y + 42, -16), Tape(y + 42, 4), Tape(666, 4), Tape(666, -16)), Silver);
        Line(Tape(y + 42, 2), Tape(666, 2), White);
        Girder(y - 46, 92, 76, 74, Cast, true);
        Girder(y - 46, 8, 82, 80, Dark, true);
        Girder(y + 38, 8, 82, 80, Dark, true);
        // The sleeve is open at the top around the continuing mast.
        var opening = Quad.Rect(Column(y + 46), 52, 48);
        var lip = Quad.Rect(Column(y + 46), 82, 80);
        Panel(new(lip.D, lip.C, opening.C, opening.D), Rim);
        Panel(new(lip.B, lip.C, opening.C, opening.B), Cast);
        for (int i = -1; i <= 1; i += 2) for (int j = -1; j <= 1; j += 2)
                Bolt(Column(y + 30 * i) + new Vector3(30 * j, 0, 37), UnitZ);
        var flange = hub + UnitZ * 39;
        Block(flange - UnitY * 31, 48, 62, 12, Dark);
        var boss = new Vector3(68, y, -55);
        Block(boss - UnitY * 19, 52, 38, 44, Cast);
        // Tapered web, machined recess and two proud flanges.
        var root = flange + UnitZ * 6;
        var tip = boss + UnitZ * 12;
        var web = new Quad(tip - UnitY * 15, root - UnitY * 29, root + UnitY * 29, tip + UnitY * 15);
        Panel(web, Cast);
        var l = Lerp(tip, root, .15f); var r = Lerp(tip, root, .86f);
        Panel(new(l - UnitY * 8, r - UnitY * 16, r + UnitY * 16, l + UnitY * 8), Dark);
        Line(l - UnitY * 8, r - UnitY * 16, Rim);
        for (int i = -1; i <= 1; i += 2)
        {
            var a = tip + UnitY * (15 * i); var b = root + UnitY * (29 * i);
            Panel(new(a, b, b - UnitZ * 24, a - UnitZ * 24), Rim);
            Line(a, b, Silver, 1);
            Bolt(root - UnitX * 5 + UnitY * (20 * i), UnitZ, 4);
        }
        Tube(hub + 38 * UnitX, hub + 55 * UnitX, 27, Dark, Rim, true);
        Tube(hub + 55 * UnitX, hub + 68 * UnitX, 9, Silver, Dark, true);
        var w = Wheel(k);
        Tube(w - 11 * UnitX, w, 36, Dark, Cast, true, 0, true);
        Tube(w, w + 2 * UnitX, 29, Black, Dark);
        var end = w + UnitY * (29 * MathF.Sin(k.Crank)) + UnitZ * (29 * MathF.Cos(k.Crank));
        Tube(w + 3 * UnitX, end + 3 * UnitX, 5, Silver, Rim, true);
        Bolt(w + 6 * UnitX, UnitX, 7);
        Tube(end + 3 * UnitX, end + 31 * UnitX, 7, Dark, Silver, true);
    }

    void Carrier()
    {
        float y = k.StageY;
        Block(new(0, y - 22, 0), 132, 5, 116, Black);
        Block(new(0, y - 17, 0), 192, 16, 146, Cast, true);
        Block(new(0, y - 1, 0), 189, 6, 144, Black);
        Block(new(0, y + 5, 0), 192, 13, 146, Dark, true);
        Block(new(0, y + 18, 0), 166, 7, 128, Black);
        float grip = -120 - 48 * (float)frame.Slide;
        Block(new((grip - 90) / 2, y, 15), -90 - grip, 5, 76, Rim);
        Tube(new(grip, y + 2, -28), new(grip, y + 2, 58), 8, Dark, Silver, true, 0, true);
        draw?.Engrave(new(0, y - 14, 74), "OPEN REVELARE", 5.4f, White);
        for (int i = -1; i <= 1; i += 2) Bolt(new(i * 84, y - 9, 73), UnitZ, 4);
    }

    static readonly string[] Stops = ["2.8", "4", "5.6", "8", "11", "16"];

    void Lens()
    {
        float y = k.LensY;
        var top = Rail(k.StageY - 17);
        var stop = Rail(k.StageY - 151);
        Block(top - UnitY * 12, 31, 12, 58, Cast);
        Block(stop, 28, 9, 53, Cast);
        for (int i = -1; i <= 1; i += 2)
        {
            var offset = UnitZ * (16 * i);
            Tube(stop + offset + 9 * UnitY, top + offset - 12 * UnitY, 5, Silver, Rim, true);
            Bolt(top + offset + 15 * UnitX - UnitY * 6, UnitX, 4);
        }
        var slide = Rail(y);
        Block(slide - UnitY * 12, 37, 25, 58, Cast);
        Tube(slide + 18 * UnitX, slide + 42 * UnitX, 6, Dark, Rim, true);
        Tube(slide + 37 * UnitX, slide + 61 * UnitX, 19, Black, Dark, true, 0, true);
        var end = slide + UnitX * 61;
        Bolt(end, UnitX, 6);
        Line(end, end + 17 * (UnitY * MathF.Cos(k.U * .13f) + UnitZ * MathF.Sin(k.U * .13f)), Amber, 1.5f);

        Tube(new(0, y - 72, 0), new(0, y - 69, 0), 17, 0xff436a73, 0xff193442, false, 24);
        Ring(new(0, y - 69, 0), 4, 29, Black);
        Ring(new(0, y - 65, 0), 6, 32, Dark, true);
        Ring(new(0, y - 59, 0), 14, 36, Dark);
        Ring(new(0, y - 45, 0), 12, 38, Black, true, true);
        Ring(new(0, y - 33, 0), 12, 33, Dark, true);
        Ring(new(0, y - 21, 0), 6, 41, Cast, true);
        Block(new(0, y - 15, 0), 100, 5, 94, Black);
        Block(new(5, y - 10, 0), 142, 14, 113, Cast, true);
        Block(new(0, y + 4, 0), 102, 5, 102, Black);
        // Work upwards so the upper lip of each pleat overlaps the valley behind it.
        Quad Fold(int i)
        {
            float t = i / 20f;
            float width = 92 + 32 * t + (i % 2) * 13;
            return Quad.Rect(UnitY * (k.BellowsBottom + (k.BellowsTop - k.BellowsBottom) * t), width, width - 12 * t);
        }
        Loft(Fold(0), Fold(20), Black, Black);
        for (int i = 0; i < 20; i++)
        {
            var a = Fold(i); var b = Fold(i + 1);
            Panel(new(a.B, a.C, b.C, b.B), i % 2 == 0 ? Black : 0xff30353a);
            Panel(new(a.C, a.D, b.D, b.C), i % 2 == 0 ? 0xff101215 : 0xff45494e);
            if (i % 2 == 0) Line(b.C, b.D, 0x80959aa0, .5f);
        }

        Vector3 Scale(float a, float h) => new(36 * MathF.Sin(a), y + h, 36 * MathF.Cos(a));
        for (int i = 0; i < 6; i++) draw?.Engrave(Scale((i - 2.5f) * .46f + .45f, -56), Stops[i], 3.3f, White);
        float index = .45f - (float)Math.Clamp(frame.Exposure, -3, 3) * .36f;
        Line(Scale(index, -46), Scale(index, -41), Amber, 1.6f);
    }

    void Ruby()
    {
        var pivot = k.Pivot; var glass = k.Ruby(frame.Safe);
        Block(pivot + UnitY * 80, 21, 10, 24, Dark);
        Tube(pivot, pivot + UnitY * 80, 4, Silver, Rim, true);
        Ring(pivot - UnitY * 4, 12, 8, Cast, true);
        var edge = Lerp(pivot, glass, .47f);
        Tube(pivot, edge, 5, Cast, Dark, true);
        Span<SKPoint> bottom = stackalloc SKPoint[32], top = stackalloc SKPoint[32];
        ProjectCylinder(glass - 4 * UnitY, glass + 4 * UnitY, 35, 35, bottom, top);
        Face(top, 0xc5b2091d);
        for (int i = 0; i < 32; i++)
        {
            int j = (i + 1) % 32;
            if (i < 8 || i >= 24) Face([bottom[i], bottom[j], top[j], top[i]], i < 5 || i > 28 ? Rim : Dark);
            draw?.Stroke(top[i], top[j], i < 16 ? Silver : Dark, 1.3f);
        }
        Glow(glass + UnitY * 5, 16, 5, 0xbaff2835);
    }

    void Head()
    {
        float y = k.HeadSeat;
        var led = Beam(frame);
        SKColor diffuser = frame.Mode == EnlargerHeadMode.AdditiveRgbLed
            ? new SKColor((byte)(170 + 80 * led.R), (byte)(170 + 80 * led.G), (byte)(170 + 80 * led.B))
            : 0xffe8e4d4;
        Block(new(0, y, 0), 152, 8, 118, diffuser);
        if (frame.Mode == EnlargerHeadMode.AdditiveRgbLed)
        {
            Block(new(0, y + 8, 0), 178, 36, 128, Cast, true);
            for (int i = -8; i <= 8; i++) Block(new(i * 10, y + 44, 0), 4, 14, 120, Dark);
            Block(new(0, y + 13, 64), 160, 24, 2, 0xff1b1f23);
            Line(new(-79, y + 37, 66), new(79, y + 37, 66), 0x66ffffff, .7f);
            draw?.Engrave(new(-32, y + 23, 67), "LED · RGB", 5.0f, Silver);
            for (int i = 0; i < 3; i++)
            {
                SKColor color = i == 0 ? 0xffff4a44 : i == 1 ? 0xff4ee88d : 0xff52a0ff;
                byte power = (byte)(65 + 190 * (i == 0 ? led.R : i == 1 ? led.G : led.B));
                var p = new Vector3(28 + i * 18, y + 25, 66);
                Tube(p, p + UnitZ * 2.5f, 4.5f, Black, color.WithAlpha(power));
                Glow(p + UnitZ * 2.5f, 5.5f, 4.5f, color.WithAlpha((byte)(power * .65)));
            }
            for (int i = -1; i <= 1; i++)
                Block(new(89, y + 16 + (i + 1) * 7, 0), 3, 2, 92, Black);
        }
        else Dichroic(y);
    }

    void Dichroic(float y)
    {
        // Solid die-cast single-halogen dichroic color head (Durst CLS 605 / LPL 7452 silhouette).
        Block(new(0, y + 8, 0), 178, 96, 134, 0xff4c535b, true);
        Loft(Quad.Rect(new(0, y + 104, 0), 178, 134), Quad.Rect(new(0, y + 124, 0), 146, 102), 0xff656d76, 0xff8c949c, true);
        // Top single-bulb halogen lamp chimney with baffled louvers and warm internal tungsten glow.
        Ring(new(0, y + 124, 0), 6, 44, Dark, true);
        Ring(new(0, y + 130, 0), 22, 38, 0xff3b4046, true);
        Glow(new(0, y + 141, 20), 24, 9, 0x88ffbe58);
        for (int i = -4; i <= 4; i++)
        {
            float a = i * .24f + .35f;
            var p = new Vector3(38 * MathF.Sin(a), y + 133, 38 * MathF.Cos(a));
            Line(p, p + UnitY * 15, 0xffffc76a, 1.2f);
            Line(p + UnitX * 2, p + UnitX * 2 + UnitY * 15, Black, 1.4f);
        }
        Ring(new(0, y + 152, 0), 7, 42, Cast, true);
        // Side cooling louvers on right face.
        for (int i = 0; i < 7; i++) Block(new(89, y + 48 + i * 7, -6), 4, 3, 84, Black);
        // Recessed solid front instrument faceplate (no open cutaway).
        Block(new(0, y + 16, 67), 156, 78, 3, 0xff1d2126);
        Line(new(-77, y + 94, 70), new(77, y + 94, 70), 0x55ffffff, .7f);
        Bolt(new(-71, y + 87, 70), UnitZ, 2.6f);
        Bolt(new(71, y + 87, 70), UnitZ, 2.6f);
        Bolt(new(-71, y + 23, 70), UnitZ, 2.6f);
        Bolt(new(71, y + 23, 70), UnitZ, 2.6f);
        // Single halogen bulb pilot jewel + engraved head badge.
        var jewel = new Vector3(-52, y + 77, 70);
        Tube(jewel, jewel + UnitZ * 2.5f, 5.2f, Silver, 0xffffdf91);
        Glow(jewel + UnitZ * 2.5f, 11, 8, 0xccffbe52);
        draw?.Engrave(new(6, y + 74, 70), "CLS · HALOGEN", 4.6f, Silver);
        Line(new(-64, y + 64, 70), new(64, y + 64, 70), 0xff32383e, .8f);
        // Compact flush Y / M / C backlit scale windows and knurled adjustment drums.
        for (int i = 0; i < 3; i++)
        {
            double cc = i == 0 ? frame.Yellow : i == 1 ? frame.Magenta : frame.Cyan;
            SKColor color = i == 0 ? 0xffffdf41 : i == 1 ? 0xffff66ad : 0xff54d8fa;
            float cx = -44 + i * 44;
            // Tiny backlit numeric window.
            Block(new(cx, y + 46, 70), 34, 12, 2, 0xff0d1013);
            Line(new(cx - 16, y + 58, 72), new(cx + 16, y + 58, 72), color.WithAlpha(185), 1.2f);
            draw?.Engrave(new(cx, y + 49, 72), System.FormattableString.Invariant($"{"YMC"[i]}{cc:+0;-0;+0}"), 4.3f, color);
            // Recessed thumbwheel drum below scale window.
            Block(new(cx, y + 26, 70), 22, 13, 5, 0xff2b3036);
            for (int t = -3; t <= 3; t++)
                Line(new(cx + t * 2.8f, y + 27, 75), new(cx + t * 2.8f, y + 38, 75), Black, .9f);
            float marker = (float)Math.Clamp(cc, -100, 100) * .08f;
            Line(new(cx + marker, y + 27, 76), new(cx + marker, y + 38, 76), color, 1.3f);
        }
    }

    void Loupe()
    {
        var p = LoupeBase;
        Glow(p, 31, 10, 0xb5000000);
        if (frame.Picked)
        {
            Span<SKPoint> points = stackalloc SKPoint[4];
            ProjectQuad(Quad.Rect(p, 70, 126), points);
            draw?.Footprint(points);
            p += UnitY * 28;
            Glow(p + UnitY * 49, 41, 49, 0x8cffaf45);
        }
        Loft(Quad.Rect(p, 70, 126), Quad.Rect(p + UnitY * 12, 62, 116), Dark, Cast);
        var mirror = p + new Vector3(0, 13, 45);
        var up = mirror + new Vector3(0, 44, -44);
        for (int i = -1; i <= 1; i += 2)
        {
            var side = UnitX * (25 * i);
            Face([Project(mirror + side), Project(up + side), Project(up + side - 44 * UnitY)], Dark);
        }
        Panel(new(mirror - UnitX * 25, mirror + UnitX * 25, up + UnitX * 25, up - UnitX * 25), Black);
        Panel(new(mirror - UnitX * 20, mirror + UnitX * 20, up + UnitX * 20, up - UnitX * 20), 0xffa6c6d4);
        Line(mirror - UnitX * 18, up + UnitX * 12, White, 1.4f);
        var hinge = p + new Vector3(0, 78, -23);
        Loft(Quad.Rect(p + UnitY * 12 - UnitZ * 28, 54, 57), Quad.Rect(hinge, 46, 32), Cast, Rim);
        var a = p + new Vector3(27, 12, -49); var b = hinge + UnitX * 25;
        Panel(new(a, a + UnitZ * 66, b + UnitZ * 16, b - UnitZ * 18), Dark);
        Line(a + UnitZ * 66, b + UnitZ * 16, frame.Picked ? Amber : Rim, 1);
        Tube(hinge + UnitX * 22, hinge + UnitX * 31, 14, Black, Rim, true);
        Bolt(hinge + UnitX * 31, UnitX, 8);
        Line(a, b - UnitZ * 18, frame.Picked ? Amber : Rim, .8f);
        var axis = Normalize(new Vector3(-.38f, 1, .68f));
        Tube(hinge, hinge + axis * 39, 18, Dark, Black, true);
        Tube(hinge + axis * 35, hinge + axis * 49, 21, 0xff946630, Amber, false, 0, true);
        Tube(hinge + axis * 49, hinge + axis * 67, 23, Black, Cast);
        Tube(hinge + axis * 67, hinge + axis * 68, 18, Black, Black);
        Tube(hinge + axis * 68, hinge + axis * 69, 12, Dark, 0xff33516a);
        Glow(hinge + axis * 69 - UnitX * 5, 4, 3, 0xa6d4efff);
    }
}
