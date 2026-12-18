using System;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>
/// Positions in KSA: absolute "Ecl" coordinates = a body's PositionEcl + a vector in its CCE frame (same orientation as
/// Ecl). A point fixed to the ground is a CCF vector (turns with the body): Ecl = body Ecl + ccf.Transform(Ccf2Cce).
/// </summary>
internal static class Frames
{
    public static IParentBody? Body(Vehicle v)
    {
        try { return v.Orbit?.Parent; } catch { return null; }
    }

    public static double3 Normalize(double3 v)
    {
        double l = v.Length();
        return l > 1e-12 ? v / l : new double3(0, 0, 1);
    }

    public static double3 CcfToEcl(IParentBody b, double3 ccf) => b.GetPositionEcl() + ccf.Transform(b.GetCcf2Cce());
    public static double3 EclToCcf(IParentBody b, double3 ecl) => (ecl - b.GetPositionEcl()).Transform(b.GetCcf2Cce().Inverse());
    /// <summary>A direction (no position) from Ecl orientation into CCF.</summary>
    public static double3 DirEclToCcf(IParentBody b, double3 d) => d.Transform(b.GetCcf2Cce().Inverse());

    /// <summary>Local vertical at a point.</summary>
    public static double3 Up(IParentBody b, double3 ecl) => Normalize(ecl - b.GetPositionEcl());

    /// <summary>East, north, up at a point (Ecl orientation).</summary>
    public static (double3 e, double3 n, double3 u) Enu(IParentBody b, double3 ecl)
    {
        double3 u = Up(b, ecl);
        double3 pole = new double3(0, 0, 1).Transform(b.GetCci2Cce());
        double3 e = double3.Cross(pole, u);
        e = e.Length() < 1e-9 ? Normalize(double3.Cross(new double3(1, 0, 0), u)) : Normalize(e);
        return (e, double3.Cross(u, e), u);
    }

    /// <summary>Velocity over the ground (Ecl orientation).</summary>
    public static double3 SurfaceVelocity(Vehicle v)
    {
        var b = Body(v);
        if (b == null) return v.GetVelocityEcl();
        double3 r = v.GetPositionEcl() - b.GetPositionEcl();
        return v.GetVelocityEcl() - b.GetVelocityEcl() - double3.Cross(b.GetAngularVelocityCce(), r);
    }

    /// <summary>Velocity relative to the body's centre, not turning with it (orbital).</summary>
    public static double3 OrbitalVelocity(Vehicle v)
    {
        var b = Body(v);
        return b == null ? v.GetVelocityEcl() : v.GetVelocityEcl() - b.GetVelocityEcl();
    }

    /// <summary>Height of the ground (or the sea, if higher) above the body's mean radius under a point; 0 if unknown.</summary>
    public static double GroundHeight(IParentBody b, double3 ecl)
    {
        try
        {
            if (b is not Celestial c) return 0;
            double3 dirCci = Normalize(ecl - b.GetPositionEcl()).Transform(b.GetCce2Cci());
            double h = c.GetTerrainHeightFromDirCci(dirCci, accurate: false);
            return Math.Max(h, 0);
        }
        catch { return 0; }
    }

    /// <summary>Height of a point above the ground (or sea).</summary>
    public static double HeightAboveGround(IParentBody b, double3 ecl)
        => (ecl - b.GetPositionEcl()).Length() - b.MeanRadius - GroundHeight(b, ecl);

    /// <summary>A point lifted so it stays at least `clearance` metres above the ground.</summary>
    public static double3 KeepAboveGround(IParentBody b, double3 ecl, double clearance)
    {
        double h = HeightAboveGround(b, ecl);
        return h >= clearance ? ecl : ecl + Up(b, ecl) * (clearance - h);
    }

    /// <summary>Where the vehicle is looked at: its centre of mass or its control point.</summary>
    public static double3 LookPoint(Vehicle v, bool com)
    {
        double3 p = v.GetPositionEcl();
        if (com) return p;
        try { return p + v.HelmOriginBody.Transform(v.Body2Cce); } catch { return p; }
    }

    /// <summary>The vehicle's body axes in Ecl orientation (X is the long axis of a rocket).</summary>
    public static (double3 x, double3 y, double3 z) BodyAxes(Vehicle v)
    {
        doubleQuat q = v.Body2Cce;
        return (new double3(1, 0, 0).Transform(q), new double3(0, 1, 0).Transform(q), new double3(0, 0, 1).Transform(q));
    }

    public static double3 Rotate(double3 v, double3 axis, double deg)
    {
        double a = deg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        axis = Normalize(axis);
        return v * c + double3.Cross(axis, v) * s + axis * double3.Dot(axis, v) * (1 - c);
    }

    /// <summary>A unit vector made perpendicular to `n` (for an up vector next to a look direction).</summary>
    public static double3 PerpendicularTo(double3 v, double3 n)
    {
        double3 p = v - n * double3.Dot(v, n);
        if (p.Length() < 1e-6) p = double3.Cross(n, Math.Abs(n.Z) < 0.9 ? new double3(0, 0, 1) : new double3(1, 0, 0));
        return Normalize(p);
    }
}
