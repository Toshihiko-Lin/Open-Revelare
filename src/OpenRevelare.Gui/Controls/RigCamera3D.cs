using System.Numerics;
using SkiaSharp;

namespace OpenRevelare.Gui.Controls;

// Millimetres, Y up. The principal point is expressed in fitted instrument coordinates.
internal static class RigCamera3D
{
    const float Azimuth = 26 * MathF.PI / 180, Elevation = 16 * MathF.PI / 180;
    static readonly Vector3 LookAt = new(0, 325, 0);
    static readonly Vector3 Back = new(MathF.Sin(Azimuth) * MathF.Cos(Elevation), MathF.Sin(Elevation), MathF.Cos(Azimuth) * MathF.Cos(Elevation));
    internal static readonly Vector3 CameraPos = LookAt + Back * 2030;
    static readonly Vector3 Right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, Back));
    static readonly Vector3 Up = Vector3.Cross(Back, Right);
    static readonly float Focal = 206 / MathF.Tan(13 * MathF.PI / 180);

    static Vector3 Homogeneous(Vector3 d)
    {
        float w = -Vector3.Dot(d, Back);
        return new(163 * w + Focal * Vector3.Dot(d, Right), 159 * w - Focal * Vector3.Dot(d, Up), w);
    }

    internal static SKPoint Project(Vector3 p)
    {
        var h = Homogeneous(p - CameraPos);
        return new(h.X / h.Z, h.Y / h.Z);
    }

    internal static SKMatrix ProjectPlaneHomography(Vector3 origin, Vector3 u, Vector3 v)
    {
        var a = Homogeneous(u);
        var b = Homogeneous(v);
        var c = Homogeneous(origin - CameraPos);
        return new SKMatrix
        {
            ScaleX = a.X / c.Z,
            SkewX = b.X / c.Z,
            TransX = c.X / c.Z,
            SkewY = a.Y / c.Z,
            ScaleY = b.Y / c.Z,
            TransY = c.Y / c.Z,
            Persp0 = a.Z / c.Z,
            Persp1 = b.Z / c.Z,
            Persp2 = 1
        };
    }

    internal readonly record struct Quad(Vector3 A, Vector3 B, Vector3 C, Vector3 D)
    {
        public static Quad Rect(Vector3 center, float width, float depth)
        {
            var x = Vector3.UnitX * width / 2;
            var z = Vector3.UnitZ * depth / 2;
            return new(center - x - z, center + x - z, center + x + z, center - x + z);
        }
    }

    internal static void ProjectQuad(Quad q, Span<SKPoint> points)
    {
        points[0] = Project(q.A); points[1] = Project(q.B);
        points[2] = Project(q.C); points[3] = Project(q.D);
    }

    internal static void ProjectBox(Quad bottom, Quad top, Span<SKPoint> points)
    {
        ProjectQuad(bottom, points);
        ProjectQuad(top, points[4..]);
    }

    // Orthogonal ring basis with the first radius pointing toward the camera.
    static readonly Vector2[] Circle = Enumerable.Range(0, 32).Select(i => new Vector2(MathF.Cos(i * MathF.Tau / 32), MathF.Sin(i * MathF.Tau / 32))).ToArray();
    internal static void ProjectCylinder(Vector3 a, Vector3 b, float r, float endRadius, Span<SKPoint> start, Span<SKPoint> end)
    {
        var axis = Vector3.Normalize(b - a);
        var side = Vector3.Normalize(Vector3.Cross(axis, CameraPos - a));
        var front = Vector3.Cross(side, axis);
        for (int i = 0; i < Circle.Length; i++)
        {
            var d = front * Circle[i].X + side * Circle[i].Y;
            start[i] = Project(a + d * r);
            end[i] = Project(b + d * endRadius);
        }
    }
}
