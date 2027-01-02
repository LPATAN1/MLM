using System;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Orbital;

/// <summary>Two planets and their star, all in the star's inertial axes with the same orientation round each planet (KSA: the ecliptic). Knows no game types: planned on another thread.</summary>
public sealed class PlanetWorld
{
    public double MuSun, MuHome, MuThere, SoiHome, SoiThere, HomeRadius, ThereRadius;
    /// <summary>A departure may not come nearer to the ground than this, m over the mean radius.</summary>
    public double HomeClear = 150e3;
    public BodyState Home = _ => (Vec3.Zero, Vec3.Zero), There = _ => (Vec3.Zero, Vec3.Zero);
    /// <summary>The home's moon relative to it (its sphere of influence would bend the way out); radius 0: none.</summary>
    public BodyState Moon = _ => (Vec3.Zero, Vec3.Zero);
    public double MoonSoi;
    /// <summary>The axis the planet turns about.</summary>
    public Vec3 TherePole = Vec3.UnitZ;
    /// <summary>The low orbit it arrives in: its radius, its tilt to the planet's equator (rad, going east).</summary>
    public double LowOrbit, LowTilt = 0.84;
    /// <summary>Straight into the air at the landing place, without an orbit first; null: it brakes into the low orbit.</summary>
    public StraightEntry? Straight;
    /// <summary>Degrees inside the edge of what it can reach that a plan asks for; home 10: the speed it meets the air with is known only at the end, and each 100 m/s move that edge by a degree.</summary>
    public double Room = 5;
    /// <summary>No flight longer than this, days: the cheapest of the shorter ones (user 01-01-2027: six months, not nine).</summary>
    public double MostDays = 420;
    /// <summary>No way that costs more than this, m/s: what the ship's propellant gives.</summary>
    public double MostCost = double.PositiveInfinity;
    /// <summary>It still stands on the home planet: this latitude (rad), lifting off eastwards at the hour that puts its orbit under the way out. NaN: it is in orbit already.</summary>
    public double GroundLat = double.NaN;
    public Vec3 HomePole = Vec3.UnitZ;
    /// <summary>The moon of the planet it goes to: no way in may pass through its reach.</summary>
    public BodyState ThereMoon = _ => (Vec3.Zero, Vec3.Zero);
    public double ThereMoonSoi;

    /// <summary>The plane of a liftoff eastwards from that latitude that holds this direction, or comes nearest to it.</summary>
    public Vec3 PlaneUnder(Vec3 dir)
    {
        Vec3 k = HomePole.Normalized(), s = dir.Normalized(), x = s.RejectFrom(k); if (x.Length < 1e-6) x = k.AnyPerpendicular(); x = x.Normalized(); double d = System.Math.Asin(MathUtil.Clamp(Vec3.Dot(s, k), -1, 1)), i = System.Math.Max(System.Math.Abs(GroundLat), 1e-3), c = MathUtil.Clamp(-System.Math.Tan(d) / System.Math.Tan(i), -1, 1);
        return (k * System.Math.Cos(i) + (x * c + Vec3.Cross(k, x) * System.Math.Sqrt(1 - c * c)) * System.Math.Sin(i)).Normalized();
    }

    /// <summary>A planet from one state: the same Kepler orbit for ever, as KSA moves it.</summary>
    public static BodyState Kepler(Vec3 r, Vec3 v, double mu, double t0)
    {
        double period = OrbitMath.Elements(r, v, mu).Period;
        return t => { double dt = t - t0; if (double.IsFinite(period) && period > 0) dt -= System.Math.Floor(dt / period) * period; return OrbitMath.Propagate(r, v, mu, dt); };
    }
}

/// <summary>An engine for the burns that take minutes: what it gives and eats, and the mass at the start.</summary>
public readonly record struct BurnEngine(double Thrust, double Flow, double Mass)
{
    public double Exhaust => Thrust / Flow;
    public double Seconds(double dv) => Mass * (1 - System.Math.Exp(-dv / Exhaust)) / Flow;
    public BurnEngine After(double dv) => this with { Mass = Mass * System.Math.Exp(-dv / Exhaust) };
}

/// <summary>When to go and how much it costs.</summary>
public struct WindowPlan
{
    public bool Ok;
    public double Departure, Arrival, VInfOut, VInfIn;
    /// <summary>m/s: what leaves the home planet (the raise and the turn included), what brakes into the low orbit.</summary>
    public double Leave, Brake, Raise, Turn;
    public double Apogee;
    public string Message;
    public double Cost => Leave + Brake;
    public double Days => (Arrival - Departure) / 86400;
}

/// <summary>A burn of the departure.</summary>
public struct LeavePlan
{
    public bool Ok;
    public double Time, Rest;
    public Vec3 DeltaV;
    public string Message;
}

/// <summary>
/// From a parking orbit round one planet to a low orbit round another (user 01-01-2027: from the refuelling in orbit to the landing on Mars, always the best way).
/// The window: every day of departure and arrival in the next 26 months, Lambert between the planets, the price of leaving THIS orbit in that direction and of braking there.
/// An orbit whose plane does not hold the way out leaves in three burns (up to a high point, the plane turned there where it costs little, off at the low point).
/// Each burn is planned again from the real state, and aimed with the minutes it takes in mind.
/// </summary>
public static class PlanetTransfer
{
    private const double Day = 86400;
    /// <summary>Of two ways as cheap the sooner and the shorter: m/s that a day of waiting, a day of flight are worth.</summary>
    private const double WaitWorth = 0.25, FlightWorth = 0.8;
    /// <summary>Straight in, a fast arrival costs nothing: some months less on the way are worth more.</summary>
    private static double DayWorth(PlanetWorld w) => w.Straight != null ? 2.5 : FlightWorth;
    private static readonly double[] Apogees = { 60e6, 110e6, 180e6, 240e6 };

    /// <summary>The velocity at a point that leaves the planet along this direction at this speed.</summary>
    public static Vec3 ToInfinity(Vec3 r, Vec3 vInf, double mu)
    {
        double w = vInf.Length, rl = r.Length; Vec3 s = vInf / w, p = r / rl; double c = 1 + Vec3.Dot(p, s);
        if (c < 1e-5) return new Vec3(double.NaN, double.NaN, double.NaN);
        double d = System.Math.Sqrt(1 + 4 * mu / (rl * w * w * c)); return (s * (d + 1) + p * (d - 1)) * (w / 2);
    }

    /// <summary>It does not fly into the ground on its way.</summary>
    private static bool Clear(Vec3 r, Vec3 v, double mu, double lowest)
    {
        if (!v.IsFinite) return false;
        if (Vec3.Dot(r, v) >= 0) return true;
        double h = Vec3.Cross(r, v).Length, e = System.Math.Sqrt(System.Math.Max(0, 1 + (v.LengthSquared - 2 * mu / r.Length) * h * h / (mu * mu))); return h * h / mu / (1 + e) > lowest;
    }

    /// <summary>The cheapest way out of a round orbit: in one burn, or by a high point.</summary>
    private static (double cost, double raise, double turn, double apogee) Price(PlanetWorld w, double r0, Vec3 n, Vec3 vInf, double best)
    {
        double vc = System.Math.Sqrt(w.MuHome / r0), lowest = w.HomeRadius + w.HomeClear; var o = (cost: double.PositiveInfinity, raise: 0.0, turn: 0.0, apogee: 0.0); Vec3 a = n.AnyPerpendicular().Normalized(), b = Vec3.Cross(n, a);
        for (int i = 0; i < 90; i++)
        {
            double th = i * System.Math.PI / 45; Vec3 p = a * System.Math.Cos(th) + b * System.Math.Sin(th), t = Vec3.Cross(n, p), need = ToInfinity(p * r0, vInf, w.MuHome);
            if (!Clear(p * r0, need, w.MuHome, lowest)) continue;
            double one = (need - t * vc).Length; if (one < o.cost) o = (one, 0, 0, 0);
            Vec3 side = need.RejectFrom(p); double sl = side.Length; if (sl < 1) continue; double turn = Vec3.Angle(t, side / sl), up = Vec3.Dot(need, p);
            foreach (double ra in Apogees)
            {
                double sum = r0 + ra, vp = System.Math.Sqrt(2 * w.MuHome * ra / (r0 * sum)), va = vp * r0 / ra, raise = vp - vc, tn = 2 * va * System.Math.Sin(turn / 2), c = raise + tn + System.Math.Sqrt((sl - vp) * (sl - vp) + up * up) + 12;        // 12: a burn more is worth a little
                if (c < o.cost) o = (c, raise, tn, ra);
            }
        }
        return o;
    }

    /// <summary>What an arrival costs, m/s: the brake, or when it goes straight in only what it is too fast for the air (a faster one is a little worse: more heat, more g). Infinite: it cannot come down at the place from there.</summary>
    public static double Arrive(PlanetWorld w, Vec3 vIn, double t) => w.Straight is not { } e ? Brake(w, vIn.Length) : e.CanReach(vIn, t, w.Room) ? 0.1 * vIn.Length + e.SlowCost(vIn.Length) : double.PositiveInfinity;
    public static double Brake(PlanetWorld w, double vInf) => System.Math.Sqrt(vInf * vInf + 2 * w.MuThere / w.LowOrbit) - System.Math.Sqrt(w.MuThere / w.LowOrbit);

    /// <summary>The best day of the next <paramref name="days"/> days from this parking orbit (state relative to the home planet). keep: how far it is, 0..1.</summary>
    public static WindowPlan Window(PlanetWorld w, Vec3 r, Vec3 v, double t0, double days = 800, double lead = 0.5, Func<bool>? stop = null, Action<double>? keep = null)
    {
        double r0 = r.Length; Vec3 n = Vec3.Cross(r, v).Normalized(); var best = new WindowPlan { Message = "no way found" }; double bestV = double.PositiveInfinity;
        double Try(double dep, double tof)
        {
            if (tof > w.MostDays * Day) return double.PositiveInfinity;
            var (r1, v1) = w.Home(dep); var (r2, v2) = w.There(dep + tof);
            if (w.Straight != null && Vec3.Angle(r1, r2) > 174 * MathUtil.Deg2Rad) return double.PositiveInfinity;          // straight across the star the plane of the way hangs by a thread: some m/s off at the start ask for 1500 on the way
            if (!OrbitMath.Lambert(r1, r2, tof, w.MuSun, true, out Vec3 a, out Vec3 b)) return double.PositiveInfinity;
            Vec3 o = a - v1; double vi = o.Length, vIn = (b - v2).Length, brake = Arrive(w, b - v2, dep + tof), vc = System.Math.Sqrt(w.MuHome / r0), extra = (dep - t0) / Day * (w.Straight != null ? 1.0 : WaitWorth) + tof / Day * DayWorth(w);
            double floor = System.Math.Sqrt(vi * vi + 2 * w.MuHome / r0) - vc + brake + extra; if (!(floor < bestV)) return double.PositiveInfinity;
            var p = Price(w, r0, double.IsNaN(w.GroundLat) ? n : w.PlaneUnder(o), o, bestV); double c = p.cost + brake + extra; if (!(c < bestV)) return c; if (p.cost + (w.Straight != null ? w.Straight.SlowCost(vIn) : brake) > w.MostCost) return double.PositiveInfinity;
            bestV = c; best = new WindowPlan { Ok = true, Departure = dep, Arrival = dep + tof, VInfOut = vi, VInfIn = vIn, Leave = p.cost, Brake = w.Straight != null ? w.Straight.SlowCost(vIn) : brake, Raise = p.raise, Turn = p.turn, Apogee = p.apogee, Message = "" }; return c;
        }
        for (double d = lead; d < days; d += 5) { if (stop?.Invoke() == true) return new WindowPlan { Message = "stopped" }; keep?.Invoke(d / days); for (double f = 110; f <= w.MostDays; f += 10) Try(t0 + d * Day, f * Day); }
        if (!best.Ok) return best;
        for (double s = 2.5, q = 5; s > 0.04; s /= 2, q /= 2)
            for (bool on = true; on;)
            {
                on = false; double d = best.Departure, f = best.Arrival - best.Departure, was = bestV;
                foreach (var (i, k) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) }) if (d + i * s * Day > t0 + lead * Day) Try(d + i * s * Day, f + k * q * Day);
                on = bestV < was - 0.01;
            }
        return best;
    }

    /// <summary>Six months, or as near to them as the propellant lets it (`afford`, m/s): the longest flight allowed grows step by step until there is a way it can pay. None: the one of six months, with its price.</summary>
    public static readonly int[] Quick = { 183, 195, 210, 225, 240, 260 };
    public static WindowPlan QuickWindow(PlanetWorld w, Vec3 r, Vec3 v, double t0, double afford, Func<bool>? stop = null, Action<double>? keep = null)
    {
        w.MostCost = afford; for (int i = 0; i < Quick.Length; i++) { int n = i; w.MostDays = Quick[i]; var p = Window(w, r, v, t0, stop: stop, keep: x => keep?.Invoke((n + x) / Quick.Length)); if (p.Ok || stop?.Invoke() == true) return p; }
        w.MostCost = double.PositiveInfinity; w.MostDays = Quick[0]; return Window(w, r, v, t0, stop: stop);
    }

    /// <summary>The window home: as slow into the air as the propellant gives (`afford`, m/s, for leaving and for the brake). None it can pay: the one with the fastest entry, with its price.</summary>
    public static readonly double[] Edges = { 9000, 9500, 10000, 10500, 11000 };
    public static WindowPlan HomeWindow(PlanetWorld w, Func<double, StraightEntry> at, Vec3 r, Vec3 v, double t0, double afford, out double edge, Func<bool>? stop = null, Action<double>? keep = null)
    {
        // one look at the fastest entry says if there is any sense in the slower ones
        edge = Edges[^1]; w.Straight = at(edge); w.MostCost = afford; var p = Window(w, r, v, t0, stop: stop, keep: x => keep?.Invoke(x / 3));
        if (!p.Ok) { w.MostCost = double.PositiveInfinity; return Window(w, r, v, t0, stop: stop); }
        double best = StraightEntry.EdgeFor(at, p.VInfIn, afford - p.Leave, Edges[0], edge); if (!double.IsFinite(best)) return p;
        // slower if it can be paid: another edge reaches another ring of places, so the day is looked for again with it
        for (double e = System.Math.Max(Edges[0], best - 300); e < edge - 20; e += 100) { if (stop?.Invoke() == true) break; w.Straight = at(e); w.MostCost = afford; var q = Window(w, r, v, t0, stop: stop); if (q.Ok) { edge = e; return q; } keep?.Invoke(System.Math.Min(0.95, 1 / 3.0 + (e - best + 300) / 1500)); }
        edge = Edges[^1]; w.Straight = at(edge); w.MostCost = afford; return p;
    }

    /// <summary>When to lift off for that departure: the latest moment, `room` s before it at least, at which the liftoff's plane (east from `site`, a direction at a time) holds the way out; off = how far it stays from it, rad.</summary>
    public static double LiftOffAt(PlanetWorld w, Func<double, Vec3> site, double turn, double departure, double arrival, double room, out double off)
    {
        off = double.NaN; if (!Asked(w, departure, arrival, out Vec3 inf)) return departure - room; Vec3 s = inf.Normalized(), k = w.HomePole.Normalized(); double Off(double t) { Vec3 u = site(t).Normalized(); return System.Math.Abs(System.Math.Asin(MathUtil.Clamp(Vec3.Dot(Vec3.Cross(u, Vec3.Cross(k, u)).Normalized(), s), -1, 1))); }
        double at = departure - room, best = double.PositiveInfinity, step = turn / 720; for (int i = 0; i <= 720; i++) { double t = departure - room - i * step, o = Off(t); if (o < best - 2e-4) { best = o; at = t; } }
        for (double d = step; d > 1; d /= 2) foreach (double t in new[] { at - d, at + d }) if (t <= departure - room && Off(t) < best) { best = Off(t); at = t; }
        off = best; return at;
    }

    /// <summary>The same arrival from a departure on this day (the day may have moved a little): the speed it must leave with.</summary>
    public static bool Asked(PlanetWorld w, double departure, double arrival, out Vec3 vInf)
    {
        var (r1, v1) = w.Home(departure); vInf = Vec3.Zero; if (!OrbitMath.Lambert(r1, w.There(arrival).r, arrival - departure, w.MuSun, true, out Vec3 a, out _)) return false; vInf = a - v1; return true;
    }

    /// <summary>The arrival near this one that is the cheapest, leaving (at the price given, which knows the orbit's plane) and braking there.</summary>
    public static double Nearby(PlanetWorld w, double departure, double near, Func<double, double> leave)
    {
        double C(double t) { var (r1, _) = w.Home(departure); var (r2, v2) = w.There(t); return OrbitMath.Lambert(r1, r2, t - departure, w.MuSun, true, out _, out Vec3 b) ? leave(t) + Arrive(w, b - v2, t) + (t - departure) / Day * DayWorth(w) + 60 * System.Math.Max(0, (t - departure) / Day - w.MostDays - 2) : double.PositiveInfinity; }
        double x = near, c = C(x); for (double s = 8 * Day; s > 0.2 * Day; s /= 2) for (int go = 0; go < 6; go++) { bool on = false; foreach (double y in new[] { x - s, x + s }) { double k = C(y); if (k < c - 0.01) { c = k; x = y; on = true; break; } } if (!on) break; }
        return x;
    }

    // ------------------------------------------------------------------ the burns that leave
    /// <summary>Up to the high point: where in this orbit, so that the turn and the last burn cost the least. The low point comes back near <paramref name="departure"/>.</summary>
    public static LeavePlan Raise(PlanetWorld w, Vec3 r, Vec3 v, double t0, double departure, double arrival, double apogee, double lead)
    {
        if (!Asked(w, departure, arrival, out Vec3 inf)) return new LeavePlan { Message = "no way to the planet on that day" };
        double period = OrbitMath.Elements(r, v, w.MuHome).Period, a = (r.Length + apogee) / 2, back = 2 * System.Math.PI * System.Math.Sqrt(a * a * a / w.MuHome), from = System.Math.Max(departure - back - period / 2 - t0, lead); var o = new LeavePlan { Message = "no place to burn", Rest = double.PositiveInfinity }; double best = double.PositiveInfinity;
        for (int i = 0; i < 180; i++)
        {
            double dt = from + period * i / 180; var (p, u) = OrbitMath.Propagate(r, v, w.MuHome, dt); double rl = p.Length, vp = System.Math.Sqrt(2 * w.MuHome * apogee / (rl * (rl + apogee))); Vec3 x = p / rl, t = u.RejectFrom(x).Normalized(), need = ToInfinity(p, inf, w.MuHome);
            if (!Clear(p, need, w.MuHome, w.HomeRadius + w.HomeClear)) continue;
            Vec3 side = need.RejectFrom(x); double turn = Vec3.Angle(t, side.Normalized()), last = System.Math.Sqrt(System.Math.Pow(side.Length - vp, 2) + System.Math.Pow(Vec3.Dot(need, x), 2)) + 2 * vp * rl / apogee * System.Math.Sin(turn / 2), c = (t * vp - u).Length + last;
            if (c < best) { best = c; o = new LeavePlan { Ok = true, Time = t0 + dt, DeltaV = t * vp - u, Rest = last, Message = "" }; }
        }
        return o;
    }

    /// <summary>At the high point: the plane turned (and the low point kept clear of the air) so that the last burn costs the least.</summary>
    public static LeavePlan Turn(PlanetWorld w, Vec3 r, Vec3 v, double t0, double arrival, double lead)
    {
        var el = OrbitMath.Elements(r, v, w.MuHome); double dt = OrbitMath.TimeToApoapsis(r, v, w.MuHome); if (dt < lead) dt += el.Period;
        var (p, u) = OrbitMath.Propagate(r, v, w.MuHome, dt); double at = t0 + dt, back = at + el.Period / 2;
        if (!Asked(w, back, arrival, out Vec3 inf)) return new LeavePlan { Message = "no way to the planet on that day" };
        Vec3 x = p.Normalized(); double rp = System.Math.Max(el.PeriapsisRadius, w.HomeRadius + System.Math.Max(w.HomeClear, 200e3)), va = System.Math.Sqrt(2 * w.MuHome * rp / (p.Length * (p.Length + rp))), best = double.PositiveInfinity; var o = new LeavePlan { Message = "no turn found" };
        Vec3 side = u.RejectFrom(x).Normalized() * va; double c0 = 0, sp = 3 * System.Math.PI / 180;
        void Look(double from, double to, double st) { for (double q = from; q <= to; q += st) { Vec3 n = side.RotateAbout(x, q); var leave = Leave(w, p, n, at, arrival, el.Period * 0.25, el.Period * 0.5, 240); double c = (n - u).Length + leave.DeltaV.Length; if (leave.Ok && c < best) { best = c; c0 = q; o = new LeavePlan { Ok = true, Time = at, DeltaV = n - u, Rest = leave.DeltaV.Length, Message = "" }; } } }
        Look(-System.Math.PI / 2, System.Math.PI / 2, sp); if (o.Ok) Look(c0 - sp, c0 + sp, sp / 8);
        return o;
    }

    /// <summary>The burn that leaves for good: the cheapest place of the orbit from <paramref name="from"/> seconds on, for <paramref name="span"/> seconds.</summary>
    public static LeavePlan Leave(PlanetWorld w, Vec3 r, Vec3 v, double t0, double arrival, double from, double span, int parts = 360)
    {
        var o = new LeavePlan { Message = "no place to burn" }; double best = double.PositiveInfinity, e = OrbitMath.Elements(r, v, w.MuHome).Eccentricity;
        if (!Asked(w, t0 + from + span / 2, arrival, out Vec3 inf)) { o.Message = "no way to the planet on that day"; return o; }
        void At(double dt, bool fine)
        {
            var (p, u) = OrbitMath.Propagate(r, v, w.MuHome, dt); if (fine && !Asked(w, t0 + dt, arrival, out inf)) return; Vec3 need = ToInfinity(p, inf, w.MuHome); if (!Clear(p, need, w.MuHome, w.HomeRadius + w.HomeClear)) return;
            double c = (need - u).Length; if (c < best) { best = c; o = new LeavePlan { Ok = true, Time = t0 + dt, DeltaV = need - u, Message = "" }; }
        }
        // on a long ellipse all happens near the low point: the steps are even in angle, not in time
        double low = e > 0.3 ? OrbitMath.TimeToPeriapsis(r, v, w.MuHome) : double.NaN, per = OrbitMath.Elements(r, v, w.MuHome).Period;
        if (double.IsFinite(low)) { while (low < from) low += per; for (int i = -parts / 2; i <= parts / 2; i++) { double q = 2.0 * i / parts, d = q * System.Math.Abs(q) * 2400 + q * 300; if (low + d >= from) At(low + d, false); } }
        else for (int i = 0; i <= parts; i++) At(from + span * i / parts, false);
        if (!o.Ok) return o;
        double s = double.IsFinite(low) ? 30 : span / parts; for (best = double.PositiveInfinity; s > 0.2; s /= 2) { double c = o.Time - t0; best = double.PositiveInfinity; At(c, true); At(System.Math.Max(from, c - s), true); At(c + s, true); }
        return o;
    }

    // ------------------------------------------------------------------ burns of minutes
    /// <summary>Flown as our pilot flies it: one direction, centred on its moment, cut when it has given all. From the state at the node without the burn -> the state at the cut-off.</summary>
    public static (double t, Vec3 r, Vec3 v) Fly(Vec3 r, Vec3 v, double mu, double node, Vec3 dv, BurnEngine e)
    {
        double len = dv.Length, T = e.Seconds(len); if (len < 1e-6) return (node, r, v); var (p, u) = OrbitMath.Propagate(r, v, mu, -T / 2); Vec3 d = dv / len; int n = System.Math.Max(8, (int)System.Math.Ceiling(T / 2)); double h = T / n;
        for (int i = 0; i < n; i++)
        {
            double t = i * h; Vec3 A(Vec3 q, double s) => q * (-mu / System.Math.Pow(q.Length, 3)) + d * (e.Thrust / (e.Mass - e.Flow * s));
            Vec3 k1 = A(p, t), v2 = u + k1 * (h / 2), k2 = A(p + u * (h / 2), t + h / 2), v3 = u + k2 * (h / 2), k3 = A(p + v2 * (h / 2), t + h / 2), v4 = u + k3 * h, k4 = A(p + v3 * h, t + h);
            p += (u + v2 * 2 + v3 * 2 + v4) * (h / 6); u += (k1 + k2 * 2 + k3 * 2 + k4) * (h / 6);
        }
        return (node + T / 2, p, u);
    }

    /// <summary>A burn corrected so that what is measured after it (three numbers) comes out as asked. Returns false when it cannot.</summary>
    public static bool Aim(ref Vec3 dv, Func<Vec3, Vec3> miss, double close, double most)
    {
        Vec3 x = dv, f = miss(x); if (!f.IsFinite) return false; Vec3[] ax = { Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ };
        for (int it = 0; it < 20 && f.Length > close; it++)
        {
            var j = new Vec3[3]; for (int c = 0; c < 3; c++) { j[c] = (miss(x + ax[c] * 0.5) - f) / 0.5; if (!j[c].IsFinite) return false; }
            double det = Vec3.Dot(j[0], Vec3.Cross(j[1], j[2])); if (System.Math.Abs(det) < 1e-30) return false;
            Vec3 step = new(Vec3.Dot(f, Vec3.Cross(j[1], j[2])) / det, Vec3.Dot(j[0], Vec3.Cross(f, j[2])) / det, Vec3.Dot(j[0], Vec3.Cross(j[1], f)) / det); if (!step.IsFinite) return false; if (step.Length > 200) step *= 200 / step.Length;
            double k = 1; bool on = false; for (int q = 0; q < 8; q++, k /= 2) { Vec3 y = x - step * k, g = miss(y); if (g.IsFinite && g.Length < f.Length) { x = y; f = g; on = true; break; } }
            if (!on) break;
        }
        if (f.Length > close * 20 || (x - dv).Length > most) return false; dv = x; return true;
    }

    /// <summary>Speed and direction at infinity of a state on its way out (NaN: it stays).</summary>
    public static Vec3 AtInfinity(Vec3 r, Vec3 v, double mu)
    {
        double e2 = v.LengthSquared - 2 * mu / r.Length; if (e2 <= 1) return new Vec3(double.NaN, double.NaN, double.NaN);
        Vec3 h = Vec3.Cross(r, v), ev = Vec3.Cross(v, h) / mu - r / r.Length; double e = ev.Length, nu = System.Math.Acos(-1 / e); Vec3 p = ev / e, q = Vec3.Cross(h.Normalized(), p); return (p * System.Math.Cos(nu) + q * System.Math.Sin(nu)) * System.Math.Sqrt(e2);
    }

    /// <summary>Where and how fast it crosses the edge of the home planet's reach, in the star's axes.</summary>
    public static (double t, Vec3 r, Vec3 v, bool moon) Exit(PlanetWorld w, Vec3 r, Vec3 v, double t)
    {
        double a = 0, b = 3600; while (OrbitMath.Propagate(r, v, w.MuHome, b).r.Length < w.SoiHome && b < 60 * Day) { a = b; b *= 1.3; }
        for (int i = 0; i < 50; i++) { double m = (a + b) / 2; if (OrbitMath.Propagate(r, v, w.MuHome, m).r.Length < w.SoiHome) a = m; else b = m; }
        bool hit = false; if (w.MoonSoi > 0) for (double q = 0; q < b && !hit; q += 1800) hit = (OrbitMath.Propagate(r, v, w.MuHome, q).r - w.Moon(t + q).r).Length < w.MoonSoi;
        var (p, u) = OrbitMath.Propagate(r, v, w.MuHome, b); var (hr, hv) = w.Home(t + b); return (t + b, p + hr, u + hv, hit);
    }

    /// <summary>The last burn, aimed with the time it takes and the way out of the home planet's reach in mind: the planet is met on the day asked. moon: the way passes the moon.</summary>
    public static LeavePlan AimLeave(PlanetWorld w, Vec3 r, Vec3 v, double t0, LeavePlan p, double arrival, BurnEngine e, out bool moon)
    {
        moon = false; var (rn, vn) = OrbitMath.Propagate(r, v, w.MuHome, p.Time - t0); if (!Asked(w, p.Time, arrival, out Vec3 want)) return p; Vec3 dv = p.DeltaV;
        for (int i = 0; i < 6; i++)
        {
            Vec3 goal = want, try_ = dv; if (!Aim(ref try_, x => { var (_, a, b) = Fly(rn, vn, w.MuHome, p.Time, x, e); return AtInfinity(a, b, w.MuHome) - goal; }, 0.05, 900)) break; dv = try_;
            var (tc, rc, vc) = Fly(rn, vn, w.MuHome, p.Time, dv, e); var x = Exit(w, rc, vc, tc); moon = x.moon;
            if (!OrbitMath.Lambert(x.r, w.There(arrival).r, arrival - x.t, w.MuSun, true, out Vec3 need, out _)) break; Vec3 off = need - x.v; want += off; if (off.Length < 0.02) break;
        }
        p.DeltaV = dv; return p;
    }

    /// <summary>The same, at the moment near the one found where the burn really flown costs the least.</summary>
    public static LeavePlan BestLeave(PlanetWorld w, Vec3 r, Vec3 v, double t0, LeavePlan p, double arrival, BurnEngine e, out bool moon)
    {
        var best = AimLeave(w, r, v, t0, p, arrival, e, out moon);
        for (double s = 160; s > 8; s /= 2)
            for (int go = 0; go < 6; go++)
            {
                bool on = false;
                foreach (double at in new[] { best.Time - s, best.Time + s })
                {
                    if (at < t0 + 60 || !Asked(w, at, arrival, out Vec3 inf)) continue; var (q, u) = OrbitMath.Propagate(r, v, w.MuHome, at - t0); Vec3 need = ToInfinity(q, inf, w.MuHome); if (!Clear(q, need, w.MuHome, w.HomeRadius + w.HomeClear)) continue;
                    var c = AimLeave(w, r, v, t0, new LeavePlan { Ok = true, Time = at, DeltaV = need - u, Message = "" }, arrival, e, out bool m); if (c.DeltaV.Length < best.DeltaV.Length - 0.2 && (!m || moon)) { best = c; moon = m; on = true; break; }
                }
                if (!on) break;
            }
        return best;
    }

    /// <summary>Up to the high point with the minutes the burn takes: the height is reached.</summary>
    public static LeavePlan AimRaise(PlanetWorld w, Vec3 r, Vec3 v, double t0, LeavePlan p, double apogee, BurnEngine e)
    {
        var (rn, vn) = OrbitMath.Propagate(r, v, w.MuHome, p.Time - t0); double lo = 0.9, hi = 1.25;
        double Top(double k) { var (_, a, b) = Fly(rn, vn, w.MuHome, p.Time, p.DeltaV * k, e); var el = OrbitMath.Elements(a, b, w.MuHome); return el.IsBound ? el.SemiMajorAxis * (1 + el.Eccentricity) : double.PositiveInfinity; }
        for (int i = 0; i < 40; i++) { double m = (lo + hi) / 2; if (Top(m) < apogee) lo = m; else hi = m; }
        p.DeltaV *= (lo + hi) / 2; return p;
    }

    // ------------------------------------------------------------------ the way there and the arrival
    /// <summary>The plane it arrives in: going east, tilted as asked, or as little as the direction of arrival lets it.</summary>
    public static Vec3 ArrivalNormal(PlanetWorld w, Vec3 s, int side)
    {
        Vec3 k = w.TherePole.Normalized(), u = k - s * Vec3.Dot(k, s); double c = u.Length; if (c < 1e-6) return s.AnyPerpendicular().Normalized(); u /= c; double a = MathUtil.Clamp(System.Math.Cos(w.LowTilt) / c, -1, 1); return (u * a + Vec3.Cross(s, u) * (side * System.Math.Sqrt(1 - a * a))).Normalized();
    }

    public static TransferBodies Bodies(PlanetWorld w, int side) => new() { MuParent = w.MuSun, MuBody = w.MuThere, Soi = w.SoiThere, Body = w.There, Step = 20000, WantNormal = s => ArrivalNormal(w, s, side) };

    /// <summary>A correction on the way, from a state round the star: over the planet at the low orbit's height, in a plane that passes over the landing place.</summary>
    public static TransferPlan Correct(PlanetWorld w, Vec3 r, Vec3 v, double t, double arrival)
    {
        if (w.Straight != null)
        {
            // by day if it costs nothing much: where the two planets stand nearly opposite, half a day later can take another plane and 1500 m/s
            bool far = arrival - t > 100 * Day; var c = CorrectStraight(w, r, v, t, arrival, far);
            // the way in goes through the moon's reach: a day sooner or later it is somewhere else
            if (c.Ok && arrival - t > 5 * Day && PassesMoon(w, r, v + c.DeltaV, t, c.Arrival)) { var o = new TransferPlan { Message = "the moon is in the way" }; foreach (double d in new[] { 1, -1, 2, -2 }) { var q = CorrectStraight(w, r, v, t, c.Arrival.TimePeri + d * Day, false, true); if (q.Ok && !PassesMoon(w, r, v + q.DeltaV, t, q.Arrival) && (!o.Ok || q.DeltaV.Length < o.DeltaV.Length)) o = q; } return o.Ok ? o : c; }
            if (!far || c.Ok && c.DeltaV.Length < 60) return c; var n = CorrectStraight(w, r, v, t, arrival, false); return n.Ok && (!c.Ok || n.DeltaV.Length < c.DeltaV.Length - 20) ? n : c;
        }
        var b = Bodies(w, 1); var now = LunarTransfer.Predict(b, r, v, t, arrival - t + 20 * Day); double when = now.Hit ? now.TimePeri : arrival; var best = new TransferPlan { Message = "no correction found" };
        Vec3 guess = Vec3.Zero; if (!now.Hit) { if (!OrbitMath.Lambert(r, w.There(when).r, when - t, w.MuSun, true, out Vec3 l, out _)) return best; guess = l - v; }
        foreach (int side in new[] { 1, -1 }) { var p = LunarTransfer.Solve(Bodies(w, side), r, v, t, guess, w.LowOrbit, 1, when, when - t + 20 * Day); if (p.Ok && (!best.Ok || p.DeltaV.Length < best.DeltaV.Length)) best = p; }
        return best;
    }

    /// <summary>Does this way in pass through the reach of the planet's moon (and 20 % round it)?</summary>
    public static bool PassesMoon(PlanetWorld w, Vec3 r, Vec3 v, double t, in TransferArrival a)
    {
        if (!(w.ThereMoonSoi > 0) || !a.Hit) return false; var (p, u) = OrbitMath.Propagate(r, v, w.MuSun, a.TimeEntry - t); var (hr, hv) = w.There(a.TimeEntry); p -= hr; u -= hv;
        for (double q = 0; q < a.TimePeri - a.TimeEntry; q += 1800) if ((OrbitMath.Propagate(p, u, w.MuThere, q).r - w.ThereMoon(a.TimeEntry + q).r).Length < 1.2 * w.ThereMoonSoi) return true; return false;
    }

    /// <summary>The same for a way straight in: the low point at its height, in the plane and at the hour that bring it down at the place. Far out the hour is free (a landing by day); near, the nearest.</summary>
    private static TransferPlan CorrectStraight(PlanetWorld w, Vec3 r, Vec3 v, double t, double arrival, bool byDay, bool thatDay = false)
    {
        var e = w.Straight!; var b = Bodies(w, 1); var a = LunarTransfer.Predict(b, r, v, t, arrival - t + 20 * Day); double when = a.Hit && !thatDay ? a.TimePeri : arrival; Vec3 guess = Vec3.Zero, vIn = a.Asymptote * a.VInf; var p = new TransferPlan { Message = "no correction found" };
        if (!a.Hit || thatDay) { var (q, u) = w.There(when); if (!OrbitMath.Lambert(r, q, when - t, w.MuSun, true, out Vec3 l, out Vec3 m)) return p; guess = l - v; vIn = m - u; }
        for (int go = 0; go < 4; go++)
        {
            if (!e.Goal(vIn, when, -w.There(when).r.Normalized(), byDay ? 60_000 : 0, out double low, out Vec3 n)) { p.Ok = false; p.Message = "the place is out of reach from this way in"; return p; }
            b.WantNormal = _ => n; var was = p; p = LunarTransfer.Solve(b, r, v, t, guess, e.Low(vIn.Length), 1, low, low - t + 20 * Day); if (!p.Ok) return was.Ok ? was : p;
            bool same = go > 0 && System.Math.Abs(p.Arrival.TimePeri - when) < 20 && Vec3.Angle(p.Arrival.Normal, was.Arrival.Normal) < 1e-3; guess = p.DeltaV; when = p.Arrival.TimePeri; vIn = p.Arrival.Asymptote * p.Arrival.VInf; if (same) break;
        }
        return p;
    }

    /// <summary>Inside the planet's reach, straight in: the fall comes down at the place. First the low point and the plane, then the fall itself.</summary>
    public static LeavePlan TrimStraight(PlanetWorld w, Vec3 r, Vec3 v, double t, double lead, out double along, out double across)
    {
        var e = w.Straight!; var (p, u) = OrbitMath.Propagate(r, v, w.MuThere, lead); double t1 = t + lead; var body = new TransferBodies { MuBody = w.MuThere }; var a = LunarTransfer.FromBodyState(body, p, u, t1); (along, across) = e.Miss(p, u, t1); if (!a.Hit || a.TimePeri < t1) return new LeavePlan { Message = "it does not come from outside" };
        double left = a.TimePeri - t1, unit = 1000 / left; Vec3 dv = Vec3.Zero, f = u.Normalized();          // the sums in steps that move the low point by half a km
        if (!(System.Math.Abs(a.PeriRadius - e.Low(a.VInf, p.Length)) < 6e3) || !(System.Math.Abs(across) < 60e3) || !(System.Math.Abs(along) < 300e3))
        {
            if (!e.Goal(a.Asymptote * a.VInf, a.TimePeri, Vec3.Zero, 0, out double low, out Vec3 n)) return new LeavePlan { Message = "the place is out of reach from this way in" };
            // the hour is moved too while that is cheap: days before it costs some m/s, and without it the place has turned away by a few degrees (435)
            double shift = low - a.TimePeri; bool hour = e.Edge > 0 && System.Math.Abs(shift) > 20 && System.Math.Abs(shift) / left * u.Length < 40;
            Vec3 x = Vec3.Zero; double rp = e.Low(a.VInf, p.Length); Func<Vec3, Vec3> way = k => { var b = LunarTransfer.FromBodyState(body, p, u + k * unit, t1); if (!b.Hit) return new Vec3(double.NaN, 0, 0); Vec3 o = b.BVector - Vec3.Cross(b.Asymptote, n) * (rp * System.Math.Sqrt(1 + 2 * w.MuThere / (rp * b.VInf * b.VInf))); return o.RejectFrom(f) + f * (hour ? (b.TimePeri - low) * u.Length : Vec3.Dot(k, f) * 1000); };
            if (!Aim(ref x, way, 50, 1e6)) { bool was = hour; hour = false; x = Vec3.Zero; if (!was || !Aim(ref x, way, 50, 1e6)) return new LeavePlan { Message = "the way in cannot be put right" }; }
            dv = x * unit;
        }
        Vec3 y = dv / unit, s1 = f.AnyPerpendicular().Normalized(), s2 = Vec3.Cross(f, s1); Vec3 z = y;
        if (Aim(ref z, k => { var (l, c) = e.Miss(p, u + k * unit, t1); return new Vec3(l / 20, c, Vec3.Dot(k - y, f) * 1000); }, 400, 1e6)) dv = z * unit;
        return new LeavePlan { Ok = true, Time = t1, DeltaV = dv, Message = "" };
    }

    /// <summary>Straight in and too fast for the air: the brake on passing `SlowAt`, flown with the minutes it takes, after which the fall comes down at the place. Ok with no speed: it is slow enough.</summary>
    public static LeavePlan SlowDown(PlanetWorld w, Vec3 r, Vec3 v, double t, BurnEngine e)
    {
        var s = w.Straight!; double k2 = v.LengthSquared - 2 * w.MuThere / r.Length; if (k2 <= 0 || s.SlowCost(System.Math.Sqrt(k2)) < 1) return new LeavePlan { Ok = true };
        double at = System.Math.Min(s.SlowAt, r.Length * 0.999); double when = t + 1; Vec3 p = r, u = v; double half = e.Seconds(s.SlowCost(System.Math.Sqrt(k2)) * 1.1) / 2;
        if (s.Comes(r, v, t, at, out double tb, out _, out _)) when = System.Math.Max(tb, t + half + PlanetTrip.Lead); else return new LeavePlan { Message = "it does not fall towards the planet" };
        (p, u) = OrbitMath.Propagate(r, v, w.MuThere, when - t); Vec3 f = u.Normalized(), dv = f * (s.SpeedAfter(p.Length) - u.Length);
        Vec3 Off(Vec3 x) { var (tc, a, b) = Fly(p, u, w.MuThere, when, x, e); var (l, c) = s.Miss(a, b, tc); return new Vec3(l / 20, c, (b.Length - s.SpeedAfter(a.Length)) * 1000); }
        Aim(ref dv, Off, 500, 400); return new LeavePlan { Ok = true, Time = when, DeltaV = dv, Message = "" };
    }

    /// <summary>Inside the planet's reach: the low point put right, in the same plane.</summary>
    public static LeavePlan Trim(PlanetWorld w, Vec3 r, Vec3 v, double t, double lead)
    {
        var (p, u) = OrbitMath.Propagate(r, v, w.MuThere, lead); Vec3 n = Vec3.Cross(p, u).Normalized(), across = Vec3.Cross(n, u.Normalized()); double lo = -400, hi = 400;
        double Low(double k) { var a = LunarTransfer.FromBodyState(new TransferBodies { MuBody = w.MuThere }, p, u + across * k, t + lead); return a.Hit ? (Vec3.Dot(a.Normal, n) < 0 ? -1 : 1) * a.PeriRadius : double.NaN; }
        double a0 = Low(lo), b0 = Low(hi); if (!double.IsFinite(a0) || !double.IsFinite(b0) || (a0 - w.LowOrbit) * (b0 - w.LowOrbit) > 0) return new LeavePlan { Message = "the low point is out of reach" };
        for (int i = 0; i < 60; i++) { double m = (lo + hi) / 2; if ((Low(m) - w.LowOrbit) * (a0 - w.LowOrbit) > 0) lo = m; else hi = m; }
        return new LeavePlan { Ok = true, Time = t + lead, DeltaV = across * ((lo + hi) / 2), Message = "" };
    }

    /// <summary>The brake at the low point into a round orbit, aimed with the minutes it takes in mind.</summary>
    public static LeavePlan Capture(PlanetWorld w, Vec3 r, Vec3 v, double t, BurnEngine e)
    {
        var a = LunarTransfer.FromBodyState(new TransferBodies { MuBody = w.MuThere }, r, v, t); if (!a.Hit) return new LeavePlan { Message = "it does not come from outside" };
        var (p, u) = OrbitMath.Propagate(r, v, w.MuThere, a.TimePeri - t); Vec3 n = a.Normal, dv = Vec3.Cross(n, p.Normalized()) * System.Math.Sqrt(w.MuThere / p.Length) - u;
        // the orbit after it round: the eccentricity's two numbers and the plane
        double scale = System.Math.Sqrt(w.MuThere / p.Length); Aim(ref dv, x => { var (_, q, s) = Fly(p, u, w.MuThere, a.TimePeri, x, e); Vec3 h = Vec3.Cross(q, s), ev = Vec3.Cross(s, h) / w.MuThere - q.Normalized(); Vec3 k = q.Normalized(), f = Vec3.Cross(n, k).Normalized(); return new Vec3(Vec3.Dot(ev, k), Vec3.Dot(ev, f), Vec3.Dot(h.Normalized(), k.RejectFrom(n).Normalized()) + Vec3.Dot(s, n) / scale) * scale; }, 0.3, 600);
        return new LeavePlan { Ok = true, Time = a.TimePeri, DeltaV = dv, Message = "" };
    }
}
