using System;

namespace KittenJeb.Core.Math;

/// <summary>
/// East-North-Up frame at a point on a body whose spin axis is +Z of the inertial frame.
/// </summary>
public readonly struct LocalFrame
{
    public readonly Vec3 Up;
    public readonly Vec3 East;
    public readonly Vec3 North;

    public LocalFrame(Vec3 up, Vec3 east, Vec3 north)
    {
        Up = up;
        East = east;
        North = north;
    }

    public static LocalFrame At(Vec3 position)
    {
        Vec3 up = position.Normalized();
        Vec3 east = Vec3.Cross(Vec3.UnitZ, up);
        if (east.LengthSquared < 1e-12)
        {
            // At a pole east is undefined; pick a stable axis.
            east = Vec3.UnitY;
        }
        east = east.Normalized();
        Vec3 north = Vec3.Cross(up, east).Normalized();
        return new LocalFrame(up, east, north);
    }

    public Vec3 ToLocal(Vec3 v) => new(Vec3.Dot(v, East), Vec3.Dot(v, North), Vec3.Dot(v, Up));

    public Vec3 FromLocal(Vec3 enu) => East * enu.X + North * enu.Y + Up * enu.Z;

    /// <summary>Unit direction from heading (deg clockwise from north) and pitch (deg above horizon).</summary>
    public Vec3 Direction(double headingDeg, double pitchDeg)
    {
        double h = headingDeg * MathUtil.Deg2Rad;
        double p = pitchDeg * MathUtil.Deg2Rad;
        double c = System.Math.Cos(p);
        return (East * (c * System.Math.Sin(h)) + North * (c * System.Math.Cos(h)) + Up * System.Math.Sin(p)).Normalized();
    }

    public double HeadingDeg(Vec3 v)
    {
        double e = Vec3.Dot(v, East), n = Vec3.Dot(v, North);
        return MathUtil.Wrap2Pi(System.Math.Atan2(e, n)) * MathUtil.Rad2Deg;
    }

    public double PitchDeg(Vec3 v)
    {
        double len = v.Length;
        if (len < 1e-12) return 0;
        return System.Math.Asin(MathUtil.Clamp(Vec3.Dot(v, Up) / len, -1, 1)) * MathUtil.Rad2Deg;
    }
}

/// <summary>Latitude/longitude helpers for a body-fixed frame whose +Z is the spin axis.</summary>
public static class Geo
{
    public static Vec3 DirectionFromLatLon(double latDeg, double lonDeg)
    {
        double lat = latDeg * MathUtil.Deg2Rad, lon = lonDeg * MathUtil.Deg2Rad;
        return new Vec3(System.Math.Cos(lat) * System.Math.Cos(lon), System.Math.Cos(lat) * System.Math.Sin(lon), System.Math.Sin(lat));
    }

    public static (double latDeg, double lonDeg) LatLonFromDirection(Vec3 dir)
    {
        Vec3 n = dir.Normalized();
        double lat = System.Math.Asin(MathUtil.Clamp(n.Z, -1, 1));
        double lon = System.Math.Atan2(n.Y, n.X);
        return (lat * MathUtil.Rad2Deg, lon * MathUtil.Rad2Deg);
    }

    /// <summary>Great circle distance along a sphere of the given radius.</summary>
    public static double SurfaceDistance(Vec3 a, Vec3 b, double radius) => Vec3.Angle(a, b) * radius;
}
