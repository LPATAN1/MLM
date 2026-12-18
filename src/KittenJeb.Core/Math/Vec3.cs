using System;
using System.Globalization;

namespace KittenJeb.Core.Math;

/// <summary>Double precision 3-vector used by all guidance code. Game types are converted at the boundary.</summary>
public readonly struct Vec3 : IEquatable<Vec3>
{
    public readonly double X;
    public readonly double Y;
    public readonly double Z;

    public Vec3(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public static readonly Vec3 Zero = new(0, 0, 0);
    public static readonly Vec3 UnitX = new(1, 0, 0);
    public static readonly Vec3 UnitY = new(0, 1, 0);
    public static readonly Vec3 UnitZ = new(0, 0, 1);

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator *(double s, Vec3 a) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator /(Vec3 a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Vec3 Cross(Vec3 a, Vec3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public double LengthSquared => X * X + Y * Y + Z * Z;
    public double Length => System.Math.Sqrt(LengthSquared);

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public Vec3 Normalized()
    {
        double l = Length;
        return l > 1e-300 ? this / l : Zero;
    }

    /// <summary>Component of this vector perpendicular to the unit vector <paramref name="n"/>.</summary>
    public Vec3 RejectFrom(Vec3 n) => this - n * Dot(this, n);

    /// <summary>Component of this vector along the unit vector <paramref name="n"/>.</summary>
    public Vec3 ProjectOn(Vec3 n) => n * Dot(this, n);

    /// <summary>Rotates the vector about +Z by <paramref name="angle"/> radians (right handed).</summary>
    public Vec3 RotateZ(double angle)
    {
        double c = System.Math.Cos(angle), s = System.Math.Sin(angle);
        return new Vec3(c * X - s * Y, s * X + c * Y, Z);
    }

    /// <summary>Rodrigues rotation about a unit axis.</summary>
    public Vec3 RotateAbout(Vec3 axis, double angle)
    {
        double c = System.Math.Cos(angle), s = System.Math.Sin(angle);
        return this * c + Cross(axis, this) * s + axis * (Dot(axis, this) * (1 - c));
    }

    /// <summary>Angle between two vectors in radians, robust near 0 and pi.</summary>
    public static double Angle(Vec3 a, Vec3 b)
    {
        double cross = Cross(a, b).Length;
        double dot = Dot(a, b);
        return System.Math.Atan2(cross, dot);
    }

    /// <summary>Any unit vector perpendicular to this one.</summary>
    public Vec3 AnyPerpendicular()
    {
        Vec3 n = Normalized();
        Vec3 helper = System.Math.Abs(n.Z) < 0.9 ? UnitZ : UnitX;
        return Cross(n, helper).Normalized();
    }

    public static Vec3 Lerp(Vec3 a, Vec3 b, double t) => a + (b - a) * t;

    public bool Equals(Vec3 other) => X == other.X && Y == other.Y && Z == other.Z;
    public override bool Equals(object? obj) => obj is Vec3 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);

    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###}, {2:0.###})", X, Y, Z);
}
