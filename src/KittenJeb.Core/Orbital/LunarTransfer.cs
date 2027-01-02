using System;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Orbital;

/// <summary>A body's state relative to the parent, at an absolute time.</summary>
public delegate (Vec3 r, Vec3 v) BodyState(double time);

/// <summary>Everything in the parent body's axes: the transfer solver knows no game types.</summary>
public sealed class TransferBodies
{
    public double MuParent, MuBody, Soi;
    public BodyState Body = _ => (Vec3.Zero, Vec3.Zero);
    /// <summary>The landing site's direction from the body's centre, at an absolute time.</summary>
    public Func<double, Vec3> SiteDir = _ => Vec3.UnitZ;
    /// <summary>The arrival's plane from its direction, instead of the plane through the site (a planet that turns under it brings the site by itself).</summary>
    public Func<Vec3, Vec3>? WantNormal;
    /// <summary>Seconds between the looks at whether it has met the body.</summary>
    public double Step = 1800;
}

/// <summary>Where a coast from the parent's orbit meets the body (patched conics, like KSA).</summary>
public struct TransferArrival
{
    public bool Hit;
    public double TimeEntry, TimePeri, PeriRadius, VInf;
    public Vec3 BVector, Asymptote, Normal;
    /// <summary>The site's angle out of the arrival orbit's plane at perilune, radians.</summary>
    public double SitePlaneAngle;
}

public struct TransferPlan
{
    public bool Ok;
    public double DepartureTime;
    public Vec3 DeltaV;
    public TransferArrival Arrival;
    public string Message;
}

/// <summary>
/// Parent orbit to a chosen perilune over the body, in a plane through the landing site: Lambert for the first guess,
/// then Newton on the burn's three components for the arrival's B vector and time. The same solve flies the
/// mid-course corrections from the real state, so it adapts to whatever the finite burn left.
/// </summary>
public static class LunarTransfer
{
    public static TransferArrival Predict(TransferBodies b, Vec3 r0, Vec3 v0, double t0, double horizon)
    {
        double step = b.Step;
        double prevT = 0;
        for (double dt = 0; dt <= horizon; dt += step)
        {
            if (Distance(b, r0, v0, t0, dt) < b.Soi)
            {
                double lo = prevT, hi = dt;
                for (int i = 0; i < 40 && hi - lo > 0.01; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (Distance(b, r0, v0, t0, mid) < b.Soi) hi = mid; else lo = mid;
                }
                var (r, v) = OrbitMath.Propagate(r0, v0, b.MuParent, hi);
                var (rm, vm) = b.Body(t0 + hi);
                return FromBodyState(b, r - rm, v - vm, t0 + hi);
            }
            prevT = dt;
        }
        return new TransferArrival();
    }

    private static double Distance(TransferBodies b, Vec3 r0, Vec3 v0, double t0, double dt)
    {
        var (r, _) = OrbitMath.Propagate(r0, v0, b.MuParent, dt);
        return (r - b.Body(t0 + dt).r).Length;
    }

    /// <summary>The hyperbola from a state relative to the body.</summary>
    public static TransferArrival FromBodyState(TransferBodies b, Vec3 r, Vec3 v, double time)
    {
        var a = new TransferArrival { TimeEntry = time };
        double mu = b.MuBody, rl = r.Length;
        double energy = v.LengthSquared / 2 - mu / rl;
        if (energy <= 1e-3) return a;
        double vinf = System.Math.Sqrt(2 * energy);
        Vec3 h = Vec3.Cross(r, v);
        double hl = h.Length;
        if (hl < 1) return a;
        Vec3 hHat = h / hl;
        Vec3 eVec = Vec3.Cross(v, h) / mu - r / rl;
        double e = eVec.Length;
        Vec3 p = eVec / e, q = Vec3.Cross(hHat, p);
        double nuInf = System.Math.Acos(-1 / e);
        Vec3 s = -(p * System.Math.Cos(nuInf) - q * System.Math.Sin(nuInf));
        // time to perilune on the hyperbola; a state past it reads negative
        double cosNu = Vec3.Dot(r, p) / rl;
        double coshF = (e + cosNu) / (1 + e * cosNu);
        double f = System.Math.Log(coshF + System.Math.Sqrt(System.Math.Max(coshF * coshF - 1, 0)));
        double n = System.Math.Sqrt(mu / System.Math.Pow(mu / (2 * energy), 3));
        double toPeri = (e * System.Math.Sinh(f) - f) / n;
        if (Vec3.Dot(r, v) > 0) toPeri = -toPeri;
        a.Hit = true;
        a.TimePeri = time + toPeri;
        a.PeriRadius = hl * hl / mu / (1 + e);
        a.VInf = vinf;
        a.Asymptote = s;
        a.BVector = Vec3.Cross(s, hHat) * (hl / vinf);
        a.Normal = hHat;
        a.SitePlaneAngle = System.Math.Asin(MathUtil.Clamp(Vec3.Dot(hHat, b.SiteDir(a.TimePeri)), -1, 1));
        return a;
    }

    /// <summary>The B vector that gives this perilune in the plane through the asymptote and the site.</summary>
    private static Vec3 WantedB(TransferBodies b, in TransferArrival a, double periRadius, int side)
    {
        double bMag = periRadius * System.Math.Sqrt(1 + 2 * b.MuBody / (periRadius * a.VInf * a.VInf));
        if (b.WantNormal != null) return Vec3.Cross(a.Asymptote, b.WantNormal(a.Asymptote)) * (side * bMag);
        Vec3 n = Vec3.Cross(a.Asymptote, b.SiteDir(a.TimePeri));
        n = n.Length > 1e-6 ? n.Normalized() : a.Asymptote.AnyPerpendicular().Normalized();
        return Vec3.Cross(a.Asymptote, n) * (side * bMag);
    }

    private static double[] Miss(TransferBodies b, in TransferArrival a, Vec3 axisU, Vec3 axisV, double periRadius, int side, double wantTime)
    {
        Vec3 d = a.BVector - WantedB(b, a, periRadius, side);
        return new[] { Vec3.Dot(d, axisU), Vec3.Dot(d, axisV), (a.TimePeri - wantTime) * 100 };
    }

    /// <summary>
    /// Newton on the burn's three components, from a guess: the arrival's B vector (two equations) and its time.
    /// B in metres, the time scaled by 100 m/s so that the three weigh alike.
    /// </summary>
    public static TransferPlan Solve(TransferBodies b, Vec3 r, Vec3 v, double t, Vec3 dv, double periRadius, int side, double wantTime, double horizon)
    {
        var plan = new TransferPlan { DepartureTime = t };
        TransferArrival a = Predict(b, r, v + dv, t, horizon);
        if (!a.Hit) { plan.Message = "the first guess misses the body"; return plan; }
        Vec3[] axes = { Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ };
        for (int it = 0; it < 25; it++)
        {
            Vec3 u = a.Asymptote.AnyPerpendicular().Normalized(), w = Vec3.Cross(a.Asymptote, u);
            double[] f0 = Miss(b, a, u, w, periRadius, side, wantTime);
            double err = System.Math.Sqrt(f0[0] * f0[0] + f0[1] * f0[1] + f0[2] * f0[2]);
            if (err < 200) { plan.Ok = true; break; }
            var jac = new double[3, 3];
            const double h = 0.02;
            bool good = true;
            for (int c = 0; c < 3 && good; c++)
            {
                TransferArrival ap = Predict(b, r, v + dv + axes[c] * h, t, horizon);
                if (!ap.Hit) { good = false; break; }
                double[] fp = Miss(b, ap, u, w, periRadius, side, wantTime);
                for (int k = 0; k < 3; k++) jac[k, c] = (fp[k] - f0[k]) / h;
            }
            if (!good || !Solve3(jac, f0, out Vec3 step)) { plan.Message = "no solution near this burn"; return plan; }
            // no step longer than 100 m/s, and halved until the arrival still exists and the miss shrinks
            if (step.Length > 100) step = step.Normalized() * 100;
            double frac = 1;
            bool moved = false;
            for (int ls = 0; ls < 8; ls++, frac *= 0.5)
            {
                TransferArrival an = Predict(b, r, v + dv - step * frac, t, horizon);
                if (!an.Hit) continue;
                double[] fn = Miss(b, an, u, w, periRadius, side, wantTime);
                double en = System.Math.Sqrt(fn[0] * fn[0] + fn[1] * fn[1] + fn[2] * fn[2]);
                if (en < err || ls == 7) { dv -= step * frac; a = an; moved = true; break; }
            }
            if (!moved) { plan.Message = "the line search lost the body"; return plan; }
        }
        plan.DeltaV = dv;
        plan.Arrival = a;
        plan.Message = plan.Ok ? "" : "did not converge";
        return plan;
    }

    private static bool Solve3(double[,] m, double[] f, out Vec3 x)
    {
        x = Vec3.Zero;
        double C(int i, int j) => m[(i + 1) % 3, (j + 1) % 3] * m[(i + 2) % 3, (j + 2) % 3] - m[(i + 1) % 3, (j + 2) % 3] * m[(i + 2) % 3, (j + 1) % 3];
        double det = m[0, 0] * C(0, 0) + m[0, 1] * C(0, 1) + m[0, 2] * C(0, 2);
        if (System.Math.Abs(det) < 1e-30 || !double.IsFinite(det)) return false;
        x = new Vec3(
            (C(0, 0) * f[0] + C(1, 0) * f[1] + C(2, 0) * f[2]) / det,
            (C(0, 1) * f[0] + C(1, 1) * f[1] + C(2, 1) * f[2]) / det,
            (C(0, 2) * f[0] + C(1, 2) * f[1] + C(2, 2) * f[2]) / det);
        return x.IsFinite;
    }

    /// <summary>
    /// From a parking orbit: the FIRST revolution with a departure the ship can pay for (user 11-03: asked on every orbit, unless
    /// it costs so much that the way home is gone). <paramref name="affordable"/> gets burn + capture, m/s. Lambert to the
    /// body's centre scans the revolution, the solve then aims for both sides and the cheaper wins.
    /// </summary>
    public static TransferPlan Plan(TransferBodies b, Vec3 r, Vec3 v, double t0, double periRadius, double parentMinRadius, double window, Func<double, bool> affordable, double minLead = 600)
    {
        var el = OrbitMath.Elements(r, v, b.MuParent);
        if (!el.IsBound) return new TransferPlan { Message = "not in a closed orbit" };
        double period = el.Period;
        double[] tofs = { 3.0 * 86400, 3.5 * 86400, 4.0 * 86400, 4.5 * 86400, 5.0 * 86400 };
        double cheapest = double.PositiveInfinity;
        for (double rev = minLead; rev < window; rev += period)
        {
            double bestCost = double.PositiveInfinity, bestDep = 0, bestTof = 0;
            Vec3 bestDv = Vec3.Zero;
            for (double dep = rev; dep < rev + period; dep += period / 36)
            {
                var (r1, v1) = OrbitMath.Propagate(r, v, b.MuParent, dep);
                foreach (double tof in tofs)
                {
                    var (target, targetV) = b.Body(t0 + dep + tof);
                    double far = Vec3.Dot(target.Normalized(), r1.Normalized());
                    if (far < -0.99) continue;     // (exactly opposite, Lambert has no plane to work in)
                    if (!OrbitMath.Lambert(r1, target, tof, b.MuParent, true, out Vec3 lv1, out Vec3 lv2)) continue;
                    var tel = OrbitMath.Elements(r1, lv1, b.MuParent);
                    if (tel.PeriapsisRadius < parentMinRadius) continue;
                    double vInf = (lv2 - targetV).Length;
                    double cost = (lv1 - v1).Length + Capture(b, vInf, periRadius);
                    if (cost < bestCost) { bestCost = cost; bestDep = dep; bestTof = tof; bestDv = lv1 - v1; }
                }
            }
            cheapest = System.Math.Min(cheapest, bestCost);
            if (!double.IsFinite(bestCost) || !affordable(bestCost)) continue;
            var (rd, vd) = OrbitMath.Propagate(r, v, b.MuParent, bestDep);
            TransferArrival first = Predict(b, rd, vd + bestDv, t0 + bestDep, bestTof * 2);
            if (!first.Hit) continue;
            TransferPlan best = new() { Message = "no solution on either side" };
            foreach (int side in new[] { 1, -1 })
            {
                TransferPlan p = Solve(b, rd, vd, t0 + bestDep, bestDv, periRadius, side, first.TimePeri, bestTof * 2);
                if (p.Ok && (!best.Ok || p.DeltaV.Length < best.DeltaV.Length)) best = p;
            }
            if (best.Ok && affordable(best.DeltaV.Length + Capture(b, best.Arrival.VInf, periRadius))) return best;
        }
        return new TransferPlan { Message = $"nothing the ship can pay for in the window (cheapest {cheapest:0} m/s with the capture)" };
    }

    /// <summary>The burn at this perilune from this speed at infinity to a circular orbit.</summary>
    public static double Capture(TransferBodies b, double vInf, double periRadius) =>
        System.Math.Sqrt(vInf * vInf + 2 * b.MuBody / periRadius) - System.Math.Sqrt(b.MuBody / periRadius);

    /// <summary>A mid-course correction from the state now, keeping the planned arrival time and the side it is on.</summary>
    public static TransferPlan Correct(TransferBodies b, Vec3 r, Vec3 v, double t, double periRadius, double wantTime)
    {
        double horizon = wantTime - t + 86400;
        TransferArrival now = Predict(b, r, v, t, horizon);
        if (now.Hit)
        {
            int side = Vec3.Dot(now.BVector, WantedB(b, now, periRadius, 1)) >= 0 ? 1 : -1;
            return Solve(b, r, v, t, Vec3.Zero, periRadius, side, wantTime, horizon);
        }
        // the finite burn left it outside the sphere altogether: Lambert back to the body, then the same solve
        if (!OrbitMath.Lambert(r, b.Body(wantTime).r, wantTime - t, b.MuParent, true, out Vec3 lv, out _))
            return new TransferPlan { Message = "the coast misses the body and Lambert found no way back" };
        TransferPlan best = new() { Message = "the coast misses the body, no solution on either side" };
        foreach (int s in new[] { 1, -1 })
        {
            TransferPlan p = Solve(b, r, v, t, lv - v, periRadius, s, wantTime, horizon);
            if (p.Ok && (!best.Ok || p.DeltaV.Length < best.DeltaV.Length)) best = p;
        }
        return best;
    }
}
