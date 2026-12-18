namespace KittenJeb.Core.Math;

/// <summary>3x3 matrix (rotation / inertia), columns C0..C2. As a rotation it maps body vectors to the outer frame:
/// world = M * body, so the columns are the body axes expressed in the outer frame.</summary>
public readonly struct Mat3
{
    public readonly Vec3 C0, C1, C2;

    public Mat3(Vec3 c0, Vec3 c1, Vec3 c2)
    {
        C0 = c0;
        C1 = c1;
        C2 = c2;
    }

    public static readonly Mat3 Identity = new(Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ);

    public static Mat3 Diagonal(double a, double b, double c) => new(new Vec3(a, 0, 0), new Vec3(0, b, 0), new Vec3(0, 0, c));

    public Vec3 Row0 => new(C0.X, C1.X, C2.X);
    public Vec3 Row1 => new(C0.Y, C1.Y, C2.Y);
    public Vec3 Row2 => new(C0.Z, C1.Z, C2.Z);

    public static Vec3 operator *(Mat3 m, Vec3 v) => m.C0 * v.X + m.C1 * v.Y + m.C2 * v.Z;

    public static Mat3 operator *(Mat3 a, Mat3 b) => new(a * b.C0, a * b.C1, a * b.C2);

    public Mat3 Transpose() => new(Row0, Row1, Row2);

    /// <summary>body = M^T * world for a rotation.</summary>
    public Vec3 TransposeTimes(Vec3 v) => new(Vec3.Dot(C0, v), Vec3.Dot(C1, v), Vec3.Dot(C2, v));

    /// <summary>Rotation about a unit axis (Rodrigues).</summary>
    public static Mat3 AxisAngle(Vec3 axis, double angle) =>
        new(Vec3.UnitX.RotateAbout(axis, angle), Vec3.UnitY.RotateAbout(axis, angle), Vec3.UnitZ.RotateAbout(axis, angle));

    /// <summary>Re-orthonormalise a rotation (Gram-Schmidt on X then Y).</summary>
    public Mat3 Orthonormalized()
    {
        Vec3 x = C0.Normalized();
        Vec3 y = C1.RejectFrom(x).Normalized();
        return new Mat3(x, y, Vec3.Cross(x, y));
    }

    /// <summary>Rotation vector (axis * angle) of a rotation matrix.</summary>
    public Vec3 RotationVector()
    {
        double tr = C0.X + C1.Y + C2.Z;
        double c = System.Math.Clamp((tr - 1) * 0.5, -1, 1);
        double ang = System.Math.Acos(c);
        Vec3 axis = new(C1.Z - C2.Y, C2.X - C0.Z, C0.Y - C1.X);   // 2 sin(ang) * axis
        double s = axis.Length;
        if (s > 1e-9) return axis * (ang / s);
        if (ang < 1e-6) return Vec3.Zero;
        // ~180 deg: axis from the largest diagonal term
        double xx = System.Math.Sqrt(System.Math.Max((C0.X + 1) * 0.5, 0));
        double yy = System.Math.Sqrt(System.Math.Max((C1.Y + 1) * 0.5, 0));
        double zz = System.Math.Sqrt(System.Math.Max((C2.Z + 1) * 0.5, 0));
        Vec3 a = xx >= yy && xx >= zz ? new Vec3(xx, C1.X / (2 * xx), C2.X / (2 * xx))
            : yy >= zz ? new Vec3(C0.Y / (2 * yy), yy, C2.Y / (2 * yy)) : new Vec3(C0.Z / (2 * zz), C1.Z / (2 * zz), zz);
        return a.Normalized() * ang;
    }

    /// <summary>Rotation taking body vectors a1, a2 to world vectors b1, b2 (a1 -> b1 exactly, a2 as close as possible).</summary>
    public static Mat3 FromTwoVectors(Vec3 a1, Vec3 a2, Vec3 b1, Vec3 b2)
    {
        Vec3 ax = a1.Normalized(), ay = a2.RejectFrom(ax).Normalized(), az = Vec3.Cross(ax, ay);
        Vec3 bx = b1.Normalized(), by = b2.RejectFrom(bx).Normalized(), bz = Vec3.Cross(bx, by);
        var a = new Mat3(ax, ay, az);
        var b = new Mat3(bx, by, bz);
        return b * a.Transpose();
    }
}
