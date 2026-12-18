using System;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Orbital;

/// <summary>Where a coast out of the body's sphere meets the parent: perigee and plane.</summary>
public struct ReturnArrival
{
    public bool Hit;
    public double TimeExit, TimePeri, PeriRadius;
    public Vec3 Normal, H;
}

public struct ReturnPlan
{
    public bool Ok;
    public double Time;
    public Vec3 DeltaV;
    public ReturnArrival Arrival;
    public string Message;
}

/// <summary>
/// Low orbit round the Moon back to a chosen perigee over the Earth (user 11-03: 250-300 km, where a tanker, a depot or a crew
/// ship can reach it). The perigee is solved exactly; the plane is only chosen: the burn point closest to the wanted plane. Holding
/// both does not converge, the exit from the Moon's sphere is rarely in that plane, and it is not needed: a tanker launches
/// into the plane of the HLS. All vectors in the Earth's axes; patched conics, like KSA.
/// </summary>
public static class ReturnTransfer
{
    /// <summary>The coast from a state relative to the body: out of its sphere, then round the parent.</summary>
    public static ReturnArrival Predict(TransferBodies b, Vec3 r0, Vec3 v0, double t0, double horizon)
    {
        const double step = 900;
        double prev = 0;
        for (double dt = step; dt <= horizon; dt += step)
        {
            var (r, _) = OrbitMath.Propagate(r0, v0, b.MuBody, dt);
            if (r.Length > b.Soi)
            {
                double lo = prev, hi = dt;
                for (int i = 0; i < 40 && hi - lo > 0.01; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (OrbitMath.Propagate(r0, v0, b.MuBody, mid).r.Length > b.Soi) hi = mid; else lo = mid;
                }
                var (rx, vx) = OrbitMath.Propagate(r0, v0, b.MuBody, hi);
                var (rm, vm) = b.Body(t0 + hi);
                return FromParentState(b, rx + rm, vx + vm, t0 + hi);
            }
            prev = dt;
        }
        return new ReturnArrival();
    }

    /// <summary>The ellipse round the parent from a state relative to the parent.</summary>
    public static ReturnArrival FromParentState(TransferBodies b, Vec3 r, Vec3 v, double time)
    {
        var a = new ReturnArrival { TimeExit = time };
        var el = OrbitMath.Elements(r, v, b.MuParent);
        if (!el.IsBound) return a;
        a.Hit = true;
        a.PeriRadius = el.PeriapsisRadius;
        a.H = Vec3.Cross(r, v);
        a.Normal = a.H.Normalized();
        a.TimePeri = time + OrbitMath.TimeToPeriapsis(r, v, b.MuParent);
        return a;
    }

    /// <summary>
    /// The signed root of the perigee: rp goes as h squared and touches zero on a radial ellipse, its root with the sign of
    /// the turn round the wanted normal is nearly linear in the velocity and tells prograde from retrograde.
    /// </summary>
    private static double Signed(in ReturnArrival a, Vec3 normalRef) =>
        System.Math.Sqrt(System.Math.Max(a.PeriRadius, 0)) * (Vec3.Dot(a.H, normalRef) >= 0 ? 1 : -1);

    /// <summary>A burn of a free size along one direction, for the perigee. Secant steps on the signed root.</summary>
    private static ReturnPlan SolveAlong(Func<double, ReturnArrival> coast, Vec3 dir, double x0, double rpWant, Vec3 normalRef, double time)
    {
        var plan = new ReturnPlan { Time = time };
        double want = System.Math.Sqrt(rpWant);
        double x = x0;
        ReturnArrival a = coast(x);
        if (!a.Hit) { plan.Message = "the first guess does not come home"; return plan; }
        for (int it = 0; it < 40; it++)
        {
            double f = Signed(a, normalRef) - want;
            if (System.Math.Abs(a.PeriRadius - rpWant) < 500 && Vec3.Dot(a.H, normalRef) > 0)
            {
                plan.Ok = true;
                plan.DeltaV = dir * x;
                plan.Arrival = a;
                return plan;
            }
            const double h = 0.05;
            ReturnArrival ap = coast(x + h);
            if (!ap.Hit) { plan.Message = "lost the way home"; return plan; }
            double slope = (Signed(ap, normalRef) - Signed(a, normalRef)) / h;
            if (System.Math.Abs(slope) < 1e-9) { plan.Message = "the perigee does not answer to this burn"; return plan; }
            double step = MathUtil.Clamp(-f / slope, -100, 100);
            double frac = 1;
            bool moved = false;
            for (int ls = 0; ls < 8; ls++, frac *= 0.5)
            {
                ReturnArrival an = coast(x + step * frac);
                if (!an.Hit) continue;
                if (System.Math.Abs(Signed(an, normalRef) - want) < System.Math.Abs(f) || ls == 7) { x += step * frac; a = an; moved = true; break; }
            }
            if (!moved) { plan.Message = "the line search lost the way home"; return plan; }
        }
        plan.Message = "did not converge";
        return plan;
    }

    /// <summary>
    /// From a low orbit round the body: a prograde burn at each point of the next revolutions, the closest to the wanted plane
    /// and perigee starts the solve. The first revolution that pays wins, the same rule as the way out.
    /// </summary>
    public static ReturnPlan Plan(TransferBodies b, Vec3 r, Vec3 v, double t0, double rpWant, Vec3 normalWant, Func<double, bool> affordable, int revolutions = 12, double minLead = 300)
    {
        var el = OrbitMath.Elements(r, v, b.MuBody);
        if (!el.IsBound) return new ReturnPlan { Message = "not in a closed orbit" };
        double period = el.Period;
        double[] vInfs = { 650, 750, 850, 950, 1100 };
        string last = "no way home in the revolutions tried";
        for (int rev = 0; rev < revolutions; rev++)
        {
            double bestScore = double.PositiveInfinity, bestDt = 0, bestX = 0;
            for (int i = 0; i < 72; i++)
            {
                double dt = minLead + (rev + i / 72.0) * period;
                var (r1, v1) = OrbitMath.Propagate(r, v, b.MuBody, dt);
                foreach (double vInf in vInfs)
                {
                    double x = System.Math.Sqrt(vInf * vInf + 2 * b.MuBody / r1.Length) - v1.Length;
                    ReturnArrival a = Predict(b, r1, v1 + v1.Normalized() * x, t0 + dt, 3 * 86400);
                    if (!a.Hit) continue;
                    double score = System.Math.Abs(a.PeriRadius - rpWant) / 2e7 + Vec3.Angle(a.Normal, normalWant);
                    if (score < bestScore) { bestScore = score; bestDt = dt; bestX = x; }
                }
            }
            if (!double.IsFinite(bestScore)) continue;
            var (rd, vd) = OrbitMath.Propagate(r, v, b.MuBody, bestDt);
            Vec3 dir = vd.Normalized();
            double t = t0 + bestDt;
            ReturnPlan p = SolveAlong(x => Predict(b, rd, vd + dir * x, t, 3 * 86400), dir, bestX, rpWant, normalWant, t);
            if (!p.Ok) { last = p.Message; continue; }
            if (affordable(p.DeltaV.Length)) return p;
            last = $"{p.DeltaV.Length:0} m/s, more than the ship can pay";
        }
        return new ReturnPlan { Message = last };
    }

    /// <summary>A correction on the way home, from a state round the parent: sideways in the orbit's plane, where h answers.</summary>
    public static ReturnPlan Correct(TransferBodies b, Vec3 r, Vec3 v, double t, double rpWant)
    {
        ReturnArrival now = FromParentState(b, r, v, t);
        if (!now.Hit) return new ReturnPlan { Time = t, Message = "not on a closed orbit round the parent" };
        Vec3 n = now.Normal;
        Vec3 dir = Vec3.Cross(n, r).Normalized();
        return SolveAlong(x => FromParentState(b, r, v + dir * x, t), dir, 0, rpWant, n, t);
    }
}
