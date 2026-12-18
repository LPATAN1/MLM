using System;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Game;
using KSA;

namespace KittenJeb.Modules;

/// <summary>
/// Maneuver planners. Everything is computed from the vehicle's (and target's) current state vectors with
/// two-body mechanics in the parent's CCI frame (whose +Z is the spin axis, so "inclination" is equatorial),
/// then turned into regular KSA maneuver nodes.
/// </summary>
internal static class OrbitalTools
{
    private static (Vec3 r, Vec3 v, double mu, double t0, IParentBody body) State(Vehicle v)
    {
        var sv = v.Orbit.StateVectors;
        return (KsaBridge.V(sv.PositionCci), KsaBridge.V(sv.VelocityCci), v.Orbit.Parent.Mu, KsaBridge.Now, v.Orbit.Parent);
    }

    public static string Circularize(Vehicle vehicle, bool atApoapsis)
    {
        var (r, v, mu, t0, _) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        if (!el.IsBound) return "Orbit is not bound";
        double dt = atApoapsis ? OrbitMath.TimeToApoapsis(r, v, mu) : OrbitMath.TimeToPeriapsis(r, v, mu);
        var (r1, v1) = OrbitMath.Propagate(r, v, mu, dt);
        Vec3 dv = OrbitMath.CircularizeDv(r1, v1, mu);
        ManeuverModule.CreateNode(vehicle, t0 + dt, dv, out var msg);
        return msg;
    }

    public static string CircularizeNow(Vehicle vehicle, double lead = 30)
    {
        var (r, v, mu, t0, _) = State(vehicle);
        var (r1, v1) = OrbitMath.Propagate(r, v, mu, lead);
        ManeuverModule.CreateNode(vehicle, t0 + lead, OrbitMath.CircularizeDv(r1, v1, mu), out var msg);
        return msg;
    }

    /// <summary>Changes the apoapsis (burn at periapsis) or the periapsis (burn at apoapsis).</summary>
    public static string SetApsis(Vehicle vehicle, double altitude, bool setApoapsis)
    {
        var (r, v, mu, t0, body) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        double target = body.MeanRadius + altitude;
        double dt;
        if (el.IsBound)
        {
            dt = setApoapsis ? OrbitMath.TimeToPeriapsis(r, v, mu) : OrbitMath.TimeToApoapsis(r, v, mu);
        }
        else
        {
            if (!setApoapsis) return "Orbit is not bound: set the apoapsis first";
            dt = 30;
        }
        var (r1, v1) = OrbitMath.Propagate(r, v, mu, dt);
        if (!setApoapsis && target > r1.Length) return "Periapsis cannot be above the apoapsis";
        if (setApoapsis && target < r1.Length) return "Apoapsis cannot be below the periapsis";
        Vec3 dv = OrbitMath.SetOppositeApsisDv(r1, v1, mu, target);
        ManeuverModule.CreateNode(vehicle, t0 + dt, dv, out var msg);
        return msg;
    }

    /// <summary>Two-node Hohmann transfer to a circular orbit at the given altitude.</summary>
    public static string Hohmann(Vehicle vehicle, double altitude)
    {
        var (r, v, mu, t0, body) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        if (!el.IsBound) return "Orbit is not bound";
        double target = body.MeanRadius + altitude;
        // Depart from the apsis that makes the transfer cheaper: periapsis when going up, apoapsis when going down.
        bool up = target > el.SemiMajorAxis;
        double dt1 = up ? OrbitMath.TimeToPeriapsis(r, v, mu) : OrbitMath.TimeToApoapsis(r, v, mu);
        if (el.Eccentricity < 0.01) dt1 = 60;
        var (r1, v1) = OrbitMath.Propagate(r, v, mu, dt1);
        Vec3 dv1 = OrbitMath.SetOppositeApsisDv(r1, v1, mu, target);
        var (r2, v2) = OrbitMath.Propagate(r1, v1 + dv1, mu, OrbitMath.Elements(r1, v1 + dv1, mu).Period * 0.5);
        Vec3 dv2 = OrbitMath.CircularizeDv(r2, v2, mu);
        double tArrive = t0 + dt1 + OrbitMath.Elements(r1, v1 + dv1, mu).Period * 0.5;
        ManeuverModule.CreateNode(vehicle, t0 + dt1, dv1, out var m1);
        ManeuverModule.CreateNode(vehicle, tArrive, dv2, out var m2);
        return $"Hohmann: {dv1.Length:0.0} + {dv2.Length:0.0} m/s";
    }

    /// <summary>Changes the inclination at the next equatorial node (keeping the node line).</summary>
    public static string ChangeInclination(Vehicle vehicle, double inclinationDeg)
    {
        var (r, v, mu, t0, _) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        if (!el.IsBound) return "Orbit is not bound";
        double dt = NextPlaneCrossing(r, v, mu, Vec3.UnitZ, el.Period);
        if (double.IsNaN(dt)) return "No equatorial crossing found";
        var (r1, v1) = OrbitMath.Propagate(r, v, mu, dt);
        Vec3 h = Vec3.Cross(r1, v1).Normalized();
        Vec3 w = Vec3.Cross(r1, Vec3.UnitZ).Normalized();
        double inc = inclinationDeg * MathUtil.Deg2Rad;
        Vec3 n1 = (Vec3.UnitZ * System.Math.Cos(inc) + w * System.Math.Sin(inc)).Normalized();
        Vec3 n2 = (Vec3.UnitZ * System.Math.Cos(inc) - w * System.Math.Sin(inc)).Normalized();
        Vec3 newNormal = Vec3.Dot(n1, h) >= Vec3.Dot(n2, h) ? n1 : n2;
        Vec3 dv = OrbitMath.PlaneChangeDv(r1, v1, newNormal);
        ManeuverModule.CreateNode(vehicle, t0 + dt, dv, out var msg);
        return msg;
    }

    /// <summary>Matches the orbital plane of the target at the next relative node.</summary>
    public static string MatchPlanes(Vehicle vehicle)
    {
        if (!TryTarget(vehicle, out var tr, out var tv, out string err)) return err;
        var (r, v, mu, t0, _) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        if (!el.IsBound) return "Orbit is not bound";
        Vec3 nT = Vec3.Cross(tr, tv).Normalized();
        double dt = NextPlaneCrossing(r, v, mu, nT, el.Period);
        if (double.IsNaN(dt)) return "Already coplanar";
        var (r1, v1) = OrbitMath.Propagate(r, v, mu, dt);
        Vec3 dv = OrbitMath.PlaneChangeDv(r1, v1, nT);
        ManeuverModule.CreateNode(vehicle, t0 + dt, dv, out var msg);
        return msg;
    }

    /// <summary>
    /// Transfer to intercept the target: scans departure times and flight times, solves Lambert for each and
    /// picks the cheapest departure + arrival (match velocity) pair. Creates both nodes.
    /// </summary>
    public static string InterceptTarget(Vehicle vehicle, bool includeArrivalBurn)
    {
        if (!TryTarget(vehicle, out var tr, out var tv, out string err)) return err;
        var (r, v, mu, t0, _) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        var elT = OrbitMath.Elements(tr, tv, mu);
        if (!el.IsBound || !elT.IsBound) return "Both orbits must be bound";

        double period = System.Math.Max(el.Period, elT.Period);
        double synodic = System.Math.Abs(1 / (1 / el.Period - 1 / elT.Period));
        double horizon = System.Math.Min(double.IsFinite(synodic) ? synodic : period * 3, period * 6);
        double best = double.PositiveInfinity;
        double bestDep = 0, bestTof = 0;
        Vec3 bestDv1 = Vec3.Zero, bestDv2 = Vec3.Zero;
        const int depSteps = 48, tofSteps = 30;
        for (int i = 0; i < depSteps; i++)
        {
            double dep = 60 + horizon * i / depSteps;
            var (r1, v1) = OrbitMath.Propagate(r, v, mu, dep);
            for (int j = 1; j <= tofSteps; j++)
            {
                double tof = period * (0.15 + 0.85 * j / tofSteps);
                var (r2, v2) = OrbitMath.Propagate(tr, tv, mu, dep + tof);
                if (!OrbitMath.Lambert(r1, r2, tof, mu, true, out var lv1, out var lv2)) continue;
                // Reject transfers that dip into the planet.
                var tEl = OrbitMath.Elements(r1, lv1, mu);
                if (tEl.PeriapsisRadius < vehicle.Orbit.Parent.MeanRadius * 1.01 && tEl.IsBound) continue;
                Vec3 dv1 = lv1 - v1;
                Vec3 dv2 = v2 - lv2;
                double cost = dv1.Length + (includeArrivalBurn ? dv2.Length : 0);
                if (cost < best)
                {
                    best = cost;
                    bestDep = dep;
                    bestTof = tof;
                    bestDv1 = dv1;
                    bestDv2 = dv2;
                }
            }
        }
        if (!double.IsFinite(best)) return "No transfer found";
        ManeuverModule.CreateNode(vehicle, t0 + bestDep, bestDv1, out _);
        if (includeArrivalBurn) ManeuverModule.CreateNode(vehicle, t0 + bestDep + bestTof, bestDv2, out _);
        return $"Intercept: depart in {bestDep:0} s, {bestDv1.Length:0.0} m/s, arrive after {bestTof:0} s ({bestDv2.Length:0.0} m/s to match)";
    }

    /// <summary>Node at the closest approach that cancels the relative velocity.</summary>
    public static string MatchVelocityAtClosestApproach(Vehicle vehicle)
    {
        if (!TryTarget(vehicle, out var tr, out var tv, out string err)) return err;
        var (r, v, mu, t0, _) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        double horizon = el.IsBound ? el.Period : 3600;
        var (t, d) = OrbitMath.ClosestApproach(r, v, tr, tv, mu, horizon);
        var (_, v1) = OrbitMath.Propagate(r, v, mu, t);
        var (_, v2) = OrbitMath.Propagate(tr, tv, mu, t);
        ManeuverModule.CreateNode(vehicle, t0 + System.Math.Max(t, 10), v2 - v1, out var msg);
        return $"Closest approach {d:0} m in {t:0} s. {msg}";
    }

    public static (double time, double distance, double relSpeed)? ClosestApproachInfo(Vehicle vehicle)
    {
        if (!TryTarget(vehicle, out var tr, out var tv, out _)) return null;
        var (r, v, mu, _, _) = State(vehicle);
        var el = OrbitMath.Elements(r, v, mu);
        double horizon = el.IsBound ? el.Period : 3600;
        var (t, d) = OrbitMath.ClosestApproach(r, v, tr, tv, mu, horizon, 200);
        var (_, v1) = OrbitMath.Propagate(r, v, mu, t);
        var (_, v2) = OrbitMath.Propagate(tr, tv, mu, t);
        return (t, d, (v2 - v1).Length);
    }

    public static bool TryTarget(Vehicle vehicle, out Vec3 r, out Vec3 v, out string error)
    {
        r = v = Vec3.Zero;
        IOrbiter? target = vehicle.Target;
        if (target == null)
        {
            error = "No target selected";
            return false;
        }
        if (target.Parent != vehicle.Orbit.Parent)
        {
            error = "Target orbits a different body";
            return false;
        }
        r = KsaBridge.V(target.GetPositionCci());
        v = KsaBridge.V(target.GetVelocityCci());
        error = "";
        return true;
    }

    /// <summary>Time until the orbit next crosses the plane with the given normal (NaN if never).</summary>
    private static double NextPlaneCrossing(Vec3 r, Vec3 v, double mu, Vec3 normal, double period)
    {
        double f(double t) => Vec3.Dot(OrbitMath.Propagate(r, v, mu, t).r, normal);
        int n = 180;
        double step = period / n;
        double prev = f(1);
        for (int i = 1; i <= n; i++)
        {
            double t = 1 + i * step;
            double cur = f(t);
            if (prev * cur <= 0)
            {
                double lo = t - step, hi = t;
                for (int k = 0; k < 50; k++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (f(lo) * f(mid) <= 0) hi = mid; else lo = mid;
                }
                return 0.5 * (lo + hi);
            }
            prev = cur;
        }
        return double.NaN;
    }
}
