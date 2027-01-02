using System;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Orbital;

public struct OrbitalElements
{
    public double SemiMajorAxis;
    public double Eccentricity;
    public double Inclination;
    public double LongitudeOfAscendingNode;
    public double ArgumentOfPeriapsis;
    public double TrueAnomaly;
    public double PeriapsisRadius;
    public double ApoapsisRadius;
    public double Period;
    public double SpecificEnergy;
    public Vec3 AngularMomentum;
    public Vec3 EccentricityVector;

    public bool IsBound => Eccentricity < 1 && SemiMajorAxis > 0;
}

/// <summary>Two-body orbital mechanics on state vectors (any inertial frame, +Z = reference pole).</summary>
public static class OrbitMath
{
    public static OrbitalElements Elements(Vec3 r, Vec3 v, double mu)
    {
        var el = new OrbitalElements();
        double rl = r.Length;
        Vec3 h = Vec3.Cross(r, v);
        Vec3 eVec = Vec3.Cross(v, h) / mu - r / rl;
        double e = eVec.Length;
        double energy = 0.5 * v.LengthSquared - mu / rl;
        double a = System.Math.Abs(energy) > 1e-12 ? -mu / (2 * energy) : double.PositiveInfinity;
        el.AngularMomentum = h;
        el.EccentricityVector = eVec;
        el.Eccentricity = e;
        el.SpecificEnergy = energy;
        el.SemiMajorAxis = a;
        double hl = h.Length;
        el.Inclination = hl > 0 ? System.Math.Acos(MathUtil.Clamp(h.Z / hl, -1, 1)) : 0;
        Vec3 n = Vec3.Cross(Vec3.UnitZ, h);
        el.LongitudeOfAscendingNode = n.Length > 1e-9 ? MathUtil.Wrap2Pi(System.Math.Atan2(n.Y, n.X)) : 0;
        if (e > 1e-9)
        {
            Vec3 refDir = n.Length > 1e-9 ? n.Normalized() : Vec3.UnitX;
            double w = Vec3.Angle(refDir, eVec);
            if (Vec3.Dot(Vec3.Cross(refDir, eVec), h) < 0) w = 2 * System.Math.PI - w;
            el.ArgumentOfPeriapsis = w;
            double nu = Vec3.Angle(eVec, r);
            if (Vec3.Dot(r, v) < 0) nu = 2 * System.Math.PI - nu;
            el.TrueAnomaly = nu;
        }
        else
        {
            Vec3 refDir = n.Length > 1e-9 ? n.Normalized() : Vec3.UnitX;
            double nu = Vec3.Angle(refDir, r);
            if (Vec3.Dot(Vec3.Cross(refDir, r), h) < 0) nu = 2 * System.Math.PI - nu;
            el.TrueAnomaly = nu;
        }
        double p = hl * hl / mu;
        el.PeriapsisRadius = p / (1 + e);
        el.ApoapsisRadius = e < 1 ? p / (1 - e) : double.PositiveInfinity;
        el.Period = e < 1 ? 2 * System.Math.PI * System.Math.Sqrt(a * a * a / mu) : double.PositiveInfinity;
        return el;
    }

    public static double CircularSpeed(double mu, double r) => System.Math.Sqrt(mu / r);

    /// <summary>Vis-viva speed at radius r on an orbit of semi-major axis a.</summary>
    public static double VisViva(double mu, double r, double a) => System.Math.Sqrt(System.Math.Max(mu * (2 / r - 1 / a), 0));

    /// <summary>Delta-v that makes the orbit circular at the current radius, keeping the orbital plane.</summary>
    public static Vec3 CircularizeDv(Vec3 r, Vec3 v, double mu)
    {
        Vec3 h = Vec3.Cross(r, v);
        if (h.LengthSquared < 1e-12) h = r.AnyPerpendicular();
        Vec3 horizontal = Vec3.Cross(h, r).Normalized();
        return horizontal * CircularSpeed(mu, r.Length) - v;
    }

    /// <summary>
    /// Delta-v applied along the current (horizontal) velocity so that the opposite apsis ends at
    /// <paramref name="oppositeRadius"/>. Exact when burning at an apsis.
    /// </summary>
    public static Vec3 SetOppositeApsisDv(Vec3 r, Vec3 v, double mu, double oppositeRadius)
    {
        double rl = r.Length;
        double a = 0.5 * (rl + oppositeRadius);
        Vec3 h = Vec3.Cross(r, v);
        if (h.LengthSquared < 1e-12) h = r.AnyPerpendicular();
        Vec3 horizontal = Vec3.Cross(h, r).Normalized();
        double speed = VisViva(mu, rl, a);
        return horizontal * speed - v;
    }

    /// <summary>Rotates the velocity into the plane with the given normal (pure plane change).</summary>
    public static Vec3 PlaneChangeDv(Vec3 r, Vec3 v, Vec3 newNormal)
    {
        Vec3 n = newNormal.Normalized();
        Vec3 horizontalNew = Vec3.Cross(n, r).Normalized();
        Vec3 radial = r.Normalized();
        double vr = Vec3.Dot(v, radial);
        double vh = v.RejectFrom(radial).Length;
        Vec3 vNew = radial * vr + horizontalNew * vh;
        return vNew - v;
    }

    /// <summary>Normal of an orbit with inclination i and ascending node Omega (radians).</summary>
    public static Vec3 OrbitNormal(double inclination, double lan) =>
        new(System.Math.Sin(inclination) * System.Math.Sin(lan), -System.Math.Sin(inclination) * System.Math.Cos(lan), System.Math.Cos(inclination));

    public struct HohmannResult
    {
        public double Dv1;
        public double Dv2;
        public double TransferTime;
        public double Total => System.Math.Abs(Dv1) + System.Math.Abs(Dv2);
    }

    public static HohmannResult Hohmann(double mu, double r1, double r2)
    {
        double a = 0.5 * (r1 + r2);
        double v1 = CircularSpeed(mu, r1), v2 = CircularSpeed(mu, r2);
        double vt1 = VisViva(mu, r1, a), vt2 = VisViva(mu, r2, a);
        return new HohmannResult
        {
            Dv1 = vt1 - v1,
            Dv2 = v2 - vt2,
            TransferTime = System.Math.PI * System.Math.Sqrt(a * a * a / mu),
        };
    }

    /// <summary>
    /// Phase angle (rad) the target must lead the chaser by at departure for a Hohmann rendezvous between
    /// circular coplanar orbits.
    /// </summary>
    public static double HohmannPhaseAngle(double mu, double r1, double r2)
    {
        double tt = Hohmann(mu, r1, r2).TransferTime;
        double nTarget = System.Math.Sqrt(mu / (r2 * r2 * r2));
        return System.Math.PI - nTarget * tt;
    }

    // ----------------------------------------------------------------------------------------------
    // Universal-variable Kepler propagation
    // ----------------------------------------------------------------------------------------------

    public static double StumpffC(double z)
    {
        if (z > 1e-6) return (1 - System.Math.Cos(System.Math.Sqrt(z))) / z;
        if (z < -1e-6) return (System.Math.Cosh(System.Math.Sqrt(-z)) - 1) / (-z);
        return 0.5 - z / 24 + z * z / 720;
    }

    public static double StumpffS(double z)
    {
        if (z > 1e-6)
        {
            double sz = System.Math.Sqrt(z);
            return (sz - System.Math.Sin(sz)) / (sz * sz * sz);
        }
        if (z < -1e-6)
        {
            double sz = System.Math.Sqrt(-z);
            return (System.Math.Sinh(sz) - sz) / (sz * sz * sz);
        }
        return 1.0 / 6 - z / 120 + z * z / 5040;
    }

    /// <summary>Propagates a two-body state by <paramref name="dt"/> seconds (any conic).</summary>
    public static (Vec3 r, Vec3 v) Propagate(Vec3 r0, Vec3 v0, double mu, double dt)
    {
        if (System.Math.Abs(dt) < 1e-9) return (r0, v0);
        double r0l = r0.Length;
        double vr0 = Vec3.Dot(r0, v0) / r0l;
        double alpha = 2 / r0l - v0.LengthSquared / mu;
        double sqmu = System.Math.Sqrt(mu);

        double chi = alpha > 1e-9 ? sqmu * dt * alpha : sqmu * System.Math.Abs(alpha) * dt;
        if (System.Math.Abs(alpha) <= 1e-9) chi = sqmu * dt / r0l;
        if (alpha < -1e-9)
        {
            double a = 1 / alpha;
            chi = System.Math.Sign(dt) * System.Math.Sqrt(-a) *
                  System.Math.Log((-2 * mu * alpha * dt) / (Vec3.Dot(r0, v0) + System.Math.Sign(dt) * System.Math.Sqrt(-mu * a) * (1 - r0l * alpha)));
            if (!double.IsFinite(chi) || chi * dt <= 0) chi = sqmu * dt / r0l;      // a short step far out: the guess came out backwards and ended on another orbit (01-01-2027)
        }

        // what is sought grows with chi always: kept between the two sides already seen, so that it cannot run off to another orbit (01-01-2027: far out on an escape it did, 3.9 km/s became 94)
        double lo = dt > 0 ? 0 : double.NegativeInfinity, hi = dt > 0 ? double.PositiveInfinity : 0;
        for (int i = 0; i < 200; i++)
        {
            double z = alpha * chi * chi;
            double c = StumpffC(z), s = StumpffS(z);
            double f = r0l * vr0 / sqmu * chi * chi * c + (1 - alpha * r0l) * chi * chi * chi * s + r0l * chi - sqmu * dt;
            double fp = r0l * vr0 / sqmu * chi * (1 - alpha * chi * chi * s) + (1 - alpha * r0l) * chi * chi * c + r0l;
            if (double.IsFinite(f) ? f > 0 : chi > 0) hi = chi; else lo = chi;
            double next = chi - f / fp;
            if (!double.IsFinite(next) || next <= lo || next >= hi)
            {
                if (next == chi) break;
                next = double.IsInfinity(hi) ? chi * 2 : double.IsInfinity(lo) ? chi * 2 : (lo + hi) / 2;
            }
            double step = next - chi;
            chi = next;
            if (System.Math.Abs(step) < 1e-9 * System.Math.Max(1, System.Math.Abs(chi))) break;
        }

        double zf = alpha * chi * chi;
        double cf = StumpffC(zf), sf = StumpffS(zf);
        double fL = 1 - chi * chi / r0l * cf;
        double gL = dt - chi * chi * chi / sqmu * sf;
        Vec3 r = r0 * fL + v0 * gL;
        double rl = r.Length;
        double fdot = sqmu / (rl * r0l) * (alpha * chi * chi * chi * sf - chi);
        double gdot = 1 - chi * chi / rl * cf;
        Vec3 v = r0 * fdot + v0 * gdot;
        return (r, v);
    }

    /// <summary>Time until the orbit next reaches the given true anomaly (bound orbits).</summary>
    public static double TimeToTrueAnomaly(Vec3 r, Vec3 v, double mu, double targetNu)
    {
        var el = Elements(r, v, mu);
        if (!el.IsBound) return double.NaN;
        double m0 = MeanAnomaly(el.TrueAnomaly, el.Eccentricity);
        double m1 = MeanAnomaly(targetNu, el.Eccentricity);
        double n = 2 * System.Math.PI / el.Period;
        double dm = MathUtil.Wrap2Pi(m1 - m0);
        return dm / n;
    }

    public static double MeanAnomaly(double nu, double e)
    {
        double E = 2 * System.Math.Atan(System.Math.Sqrt((1 - e) / (1 + e)) * System.Math.Tan(nu / 2));
        return MathUtil.Wrap2Pi(E - e * System.Math.Sin(E));
    }

    public static double TimeToApoapsis(Vec3 r, Vec3 v, double mu) => TimeToTrueAnomaly(r, v, mu, System.Math.PI);

    public static double TimeToPeriapsis(Vec3 r, Vec3 v, double mu) => TimeToTrueAnomaly(r, v, mu, 0);

    // ----------------------------------------------------------------------------------------------
    // Lambert (universal variables, single revolution)
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Velocities at r1 and r2 of the conic joining them in <paramref name="tof"/> seconds.
    /// Returns false if no solution converged.
    /// </summary>
    public static bool Lambert(Vec3 r1, Vec3 r2, double tof, double mu, bool prograde, out Vec3 v1, out Vec3 v2)
    {
        v1 = v2 = Vec3.Zero;
        double r1l = r1.Length, r2l = r2.Length;
        Vec3 c12 = Vec3.Cross(r1, r2);
        double cosDnu = MathUtil.Clamp(Vec3.Dot(r1, r2) / (r1l * r2l), -1, 1);
        double dnu = System.Math.Acos(cosDnu);
        if (prograde ? c12.Z < 0 : c12.Z >= 0) dnu = 2 * System.Math.PI - dnu;
        double A = System.Math.Sin(dnu) * System.Math.Sqrt(r1l * r2l / (1 - cosDnu));
        if (System.Math.Abs(A) < 1e-12) return false;

        double Y(double z) => r1l + r2l + A * (z * StumpffS(z) - 1) / System.Math.Sqrt(StumpffC(z));
        double F(double z)
        {
            double y = Y(z);
            if (y < 0) return double.NaN;
            return System.Math.Pow(y / StumpffC(z), 1.5) * StumpffS(z) + A * System.Math.Sqrt(y) - System.Math.Sqrt(mu) * tof;
        }

        // Bracket z so that y(z) >= 0, then bisect/secant.
        double lo = -4 * System.Math.PI * System.Math.PI, hi = 4 * System.Math.PI * System.Math.PI * 0.999;
        while (double.IsNaN(F(lo)) && lo < hi) lo += 0.1;
        double flo = F(lo), fhi = F(hi);
        if (double.IsNaN(flo) || double.IsNaN(fhi) || flo * fhi > 0) return false;
        double zc = 0;
        for (int i = 0; i < 200; i++)
        {
            zc = 0.5 * (lo + hi);
            double fm = F(zc);
            if (double.IsNaN(fm)) { lo = zc; continue; }
            if (System.Math.Abs(fm) < 1e-8 * System.Math.Sqrt(mu) * System.Math.Max(tof, 1)) break;
            if (fm * flo < 0) { hi = zc; fhi = fm; }
            else { lo = zc; flo = fm; }
        }
        double yz = Y(zc);
        double f = 1 - yz / r1l;
        double g = A * System.Math.Sqrt(yz / mu);
        double gdot = 1 - yz / r2l;
        if (System.Math.Abs(g) < 1e-12) return false;
        v1 = (r2 - r1 * f) / g;
        v2 = (r2 * gdot - r1) / g;
        return v1.IsFinite && v2.IsFinite;
    }

    // ----------------------------------------------------------------------------------------------
    // Launch
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Launch azimuth (deg from north, clockwise) for a target inclination from a given latitude,
    /// corrected for the surface rotation speed. Northbound when <paramref name="northbound"/>.
    /// </summary>
    public static double LaunchAzimuth(double latitudeDeg, double inclinationDeg, double orbitalSpeed, double surfaceSpeedAtEquator,
        bool northbound = true)
    {
        double lat = latitudeDeg * MathUtil.Deg2Rad;
        double inc = inclinationDeg * MathUtil.Deg2Rad;
        double cosLat = System.Math.Cos(lat);
        double sinBeta = cosLat > 1e-6 ? MathUtil.Clamp(System.Math.Cos(inc) / cosLat, -1, 1) : 0;
        double betaInertial = System.Math.Asin(sinBeta);
        if (!northbound) betaInertial = System.Math.PI - betaInertial;
        double vx = orbitalSpeed * System.Math.Sin(betaInertial) - surfaceSpeedAtEquator * cosLat;
        double vy = orbitalSpeed * System.Math.Cos(betaInertial);
        return MathUtil.Wrap2Pi(System.Math.Atan2(vx, vy)) * MathUtil.Rad2Deg;
    }

    /// <summary>Closest approach between two Keplerian states over [0, horizon] (coarse scan + refine).</summary>
    public static (double time, double distance) ClosestApproach(Vec3 r1, Vec3 v1, Vec3 r2, Vec3 v2, double mu, double horizon, int samples = 400)
    {
        double bestT = 0, bestD = (r1 - r2).Length;
        double dt = horizon / samples;
        for (int i = 1; i <= samples; i++)
        {
            double t = i * dt;
            var (a, _) = Propagate(r1, v1, mu, t);
            var (b, _) = Propagate(r2, v2, mu, t);
            double d = (a - b).Length;
            if (d < bestD) { bestD = d; bestT = t; }
        }
        // Golden-section refine around the best sample.
        double lo = System.Math.Max(bestT - dt, 0), hi = System.Math.Min(bestT + dt, horizon);
        const double gr = 0.6180339887498949;
        for (int i = 0; i < 40; i++)
        {
            double x1 = hi - gr * (hi - lo), x2 = lo + gr * (hi - lo);
            double d1 = (Propagate(r1, v1, mu, x1).r - Propagate(r2, v2, mu, x1).r).Length;
            double d2 = (Propagate(r1, v1, mu, x2).r - Propagate(r2, v2, mu, x2).r).Length;
            if (d1 < d2) hi = x2; else lo = x1;
        }
        double tb = 0.5 * (lo + hi);
        double db = (Propagate(r1, v1, mu, tb).r - Propagate(r2, v2, mu, tb).r).Length;
        return db < bestD ? (tb, db) : (bestT, bestD);
    }
}
