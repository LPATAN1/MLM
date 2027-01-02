using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Orbital;

/// <summary>Where a fall from the way between the planets ends, and what the ship feels in it.</summary>
public readonly record struct EntryRide(bool Down, double Time, Vec3 Point, double PeakG, double PeakQ, double Lowest, double Range);

/// <summary>
/// A Starship that goes straight into the air from the way between the planets, without an orbit first (user 01-01-2027). The fall is flown on paper with the hull's lift partly up, as the landing computer plans it:
/// the rest of the lift, up and down, is what it has in the air to reach the place. The low point the way would have without air (`LowPoint`) sets the angle it comes in at: higher it skips out, lower it
/// feels too many g (tools/MarsSim entry=1). Any axes: `Pole` is the planet's in them.
/// </summary>
public sealed class StraightEntry
{
    public PlanetModel Planet { get; init; } = null!;
    public Vec3 Pole { get; init; } = Vec3.UnitZ;
    /// <summary>Drag area flat on the belly, m2, and the mass it comes with, kg.</summary>
    public double Cda { get; init; } = 1233;
    public double Mass { get; init; } = 270e3;
    public HullModel Hull { get; init; }
    /// <summary>The angle the landing computer plans its entries with comes out at this.</summary>
    public double Aoa { get; init; } = 51;
    /// <summary>The speeds between which it lies down flat on its belly, m/s: the landing computer's (thin air 650 and 900, at home 1100 and 1500: with Mars's the fall ended 13 km beside the tower).</summary>
    public double FlatBelow { get; init; } = 650;
    public double FlatFrom { get; init; } = 900;
    /// <summary>The same as LandingSettings.BankCosPlan for a straight entry.</summary>
    public double Up { get; init; } = 0.7;
    /// <summary>The low point aimed at, m over the mean radius.</summary>
    public double LowPoint { get; init; } = 15e3;
    public double Ground { get; init; }
    public double Top => System.Math.Min(Planet.AtmosphereHeight, 125e3);

    /// <summary>The speed far out a ship still goes into the air with, m/s: a faster one brakes with its engines on passing `SlowAt` (m from the centre) down to what this one has there. Tested up to 4200 (423).</summary>
    public double Slow { get; init; } = 4200;
    public double SlowAt { get => Edge > 0 ? _near ??= Near() : _slowAt; init => _slowAt = value; }
    private readonly double _slowAt = 30_000e3; private double? _near;

    /// <summary>Home to the Earth (435): it always brakes, close to the planet where it is worth most, down to this speed at the top of the air, m/s (0: the rule of `Slow`). As slow as its propellant gives: up to 10 km/s it comes down as
    /// from an orbit, at 11 with 8 g, over that ships are lost (tools/MarsSim direct=1 earth=1 edge=).</summary>
    public double Edge { get; init; }
    /// <summary>Seconds from the middle of that brake to the air: half the burn and the turn onto the belly.</summary>
    public double BrakeLead { get; init; } = 400;
    /// <summary>Twice the energy it has after the brake, m2/s2; below zero the planet holds it.</summary>
    private double After2 => Edge > 0 ? Edge * Edge - 2 * Planet.Mu / (Planet.Radius + Top) : Slow * Slow;
    /// <summary>Its speed right after the brake at this distance from the centre.</summary>
    public double SpeedAfter(double r) => System.Math.Sqrt(After2 + 2 * Planet.Mu / r);
    /// <summary>The distance from which, braked, it falls `BrakeLead` seconds to the air.</summary>
    private double Near()
    {
        double rp = Planet.Radius + LowPoint, top = Planet.Radius + Top, h = rp * SpeedAfter(rp), p = h * h / Planet.Mu, e = System.Math.Sqrt(System.Math.Max(0, 1 + After2 * h * h / (Planet.Mu * Planet.Mu))), lo = top, hi = top + 8000e3;
        if (e < 0.999) hi = System.Math.Min(hi, 0.98 * p / (1 - e)); double Nu(double r) => System.Math.Acos(System.Math.Clamp((p / r - 1) / e, -1, 1));
        double T(double r) => Fall(e, p, Nu(r)) - Fall(e, p, Nu(top)); for (int i = 0; i < 50; i++) { double m = (lo + hi) / 2; if (T(m) < BrakeLead) lo = m; else hi = m; }
        return lo;
    }
    /// <summary>The slowest edge speed this much braking gives to a ship that comes at this speed far out, m/s; between `least` and the speed it has without a brake.</summary>
    public static double EdgeFor(System.Func<double, StraightEntry> at, double vInf, double spend, double least, double most, System.Func<StraightEntry, bool>? can = null)
    {
        // a faster one reaches nearer: the slowest from which the place can still be reached
        if (can != null) { double first = EdgeFor(at, vInf, spend, least, most); if (!double.IsFinite(first)) return first; for (double e = first; e <= most; e += 50) if (can(at(e))) return e; return first; }
        double lo = least, hi = most; if (at(least).SlowCost(vInf) <= spend) return least; if (at(most).SlowCost(vInf) > spend) return double.NaN; for (int i = 0; i < 12; i++) { double m = (lo + hi) / 2; if (at(m).SlowCost(vInf) > spend) lo = m; else hi = m; } return hi;
    }
    /// <summary>The highest low point with which a ship that meets the air at `edge` still comes down with the air a quarter thinner and all its lift up: higher it may skip out, lower it feels more g.</summary>
    public static double HighestLow(Physics.PlanetModel p, HullModel hull, double cda, double mass, double aoa, double edge)
    {
        var thin = new Physics.PlanetModel { Mu = p.Mu, Radius = p.Radius, RotationRate = p.RotationRate, AtmosphereHeight = p.AtmosphereHeight, Density = h => 0.84 * p.DensityAt(h) };
        bool Down(double low) { var e = new StraightEntry { Planet = thin, Hull = hull, Cda = cda, Mass = mass, Aoa = aoa, FlatBelow = 1100, FlatFrom = 1500, Up = 1.0, Edge = edge, LowPoint = low }; double r = p.Radius + e.Top, rp = p.Radius + low, side = rp * e.SpeedAfter(rp) / r; if (side >= edge) return false; return e.Fly(Vec3.UnitX * r, new Vec3(-System.Math.Sqrt(edge * edge - side * side), side, 0), 0).Down; }
        double lo = 30e3, hi = 80e3; for (int i = 0; i < 8; i++) { double m = (lo + hi) / 2; if (Down(m)) lo = m; else hi = m; } return System.Math.Min(lo, 64e3);
    }
    /// <summary>What that brake takes, m/s, for this speed far out.</summary>
    public double SlowCost(double vInf) => Edge > 0 ? System.Math.Max(0, System.Math.Sqrt(vInf * vInf + 2 * Planet.Mu / SlowAt) - SpeedAfter(SlowAt)) : vInf <= Slow + 20 ? 0 : System.Math.Sqrt(vInf * vInf + 2 * Planet.Mu / SlowAt) - System.Math.Sqrt(Slow * Slow + 2 * Planet.Mu / SlowAt);
    /// <summary>The low point to aim at, m from the centre: with a brake still ahead, the one from which the brake brings it down to `LowPoint`.</summary>
    public double Low(double vInf, double from = double.PositiveInfinity)
    {
        double rp = Planet.Radius + LowPoint; if (SlowCost(vInf) <= 0 || from <= SlowAt) return rp;
        double h = rp * SpeedAfter(rp) * System.Math.Sqrt(vInf * vInf + 2 * Planet.Mu / SlowAt) / SpeedAfter(SlowAt);
        return (System.Math.Sqrt(Planet.Mu * Planet.Mu + h * h * vInf * vInf) - Planet.Mu) / (vInf * vInf);
    }
    /// <summary>Falling in, it comes to this distance: when, and its state there. False: it never does.</summary>
    public bool Comes(Vec3 r, Vec3 v, double t, double at, out double when, out Vec3 p, out Vec3 u)
    {
        (when, p, u) = (t, r, v); Vec3 h = Vec3.Cross(r, v), e = Vec3.Cross(v, h) / Planet.Mu - r.Normalized(); double ec = e.Length, q = h.LengthSquared / Planet.Mu, c = (q / at - 1) / ec; if (c >= 1 || r.Length <= at || Vec3.Dot(r, v) > 0 && ec >= 1) return false;
        double nu = -System.Math.Acos(System.Math.Clamp(c, -1, 1)); Vec3 n = h.Normalized(), x = e / ec, y = Vec3.Cross(n, x), a = r; double an = System.Math.Acos(System.Math.Clamp(Vec3.Dot(e, a) / (ec * a.Length), -1, 1));
        when = t + Fall(ec, q, an) - Fall(ec, q, -nu); p = (x * System.Math.Cos(nu) + y * System.Math.Sin(nu)) * at; u = (x * -System.Math.Sin(nu) + y * (ec + System.Math.Cos(nu))) * System.Math.Sqrt(Planet.Mu / q); return true;
    }

    public EntryRide Fly(Vec3 r, Vec3 v, double t)
    {
        if (r.Length > SlowAt && v.LengthSquared - 2 * Planet.Mu / r.Length is > 0 and var k2 && SlowCost(System.Math.Sqrt(k2)) > 0 && Comes(r, v, t, SlowAt, out double tb, out Vec3 pb, out Vec3 ub)) (t, r, v) = (tb, pb, ub.Normalized() * SpeedAfter(pb.Length));
        double top = Planet.Radius + Top; Vec3 h = Vec3.Cross(r, v), e = Vec3.Cross(v, h) / Planet.Mu - r.Normalized(); double ec = e.Length, p = h.LengthSquared / Planet.Mu, c = (p / top - 1) / ec;
        if (c >= 1) return default;                              // it never touches the air
        if (r.Length > top)
        {
            if (Vec3.Dot(r, v) > 0 && ec >= 1) return default;
            double nu = -System.Math.Acos(System.Math.Clamp(c, -1, 1)); Vec3 n = h.Normalized(), x = e / ec, y = Vec3.Cross(n, x);
            double at = System.Math.Acos(System.Math.Clamp(Vec3.Dot(e, r) / (ec * r.Length), -1, 1)); double to = Fall(ec, p, at) - Fall(ec, p, -nu); t += to; r = (x * System.Math.Cos(nu) + y * System.Math.Sin(nu)) * top; v = (x * -System.Math.Sin(nu) + y * (ec + System.Math.Cos(nu))) * System.Math.Sqrt(Planet.Mu / p);
        }
        double g = 0, q = 0, low = double.PositiveInfinity, t0 = t; Vec3 from = r.Normalized(), w = Pole * Planet.RotationRate; const double dt = 0.5;
        Vec3 Acc(Vec3 x, Vec3 u, out double load, out double press)
        {
            Vec3 a = u - Vec3.Cross(w, x); double s = a.Length, f = System.Math.Clamp((s - FlatBelow) / (FlatFrom - FlatBelow), 0, 1), aoa = 90 + (Aoa - 90) * f; press = .5 * Planet.DensityAt(x.Length - Planet.Radius) * s * s; double d = press * Cda * StarshipAero.BellyDrag(aoa) / Mass, l = f > 0 && Hull.Valid ? d * StarshipAero.HullLiftOverDrag(Hull, Cda, aoa, s) : 0;
            load = System.Math.Sqrt(d * d + l * l) / 9.80665; Vec3 flow = a / s; return Planet.Gravity(x) - flow * d + x.RejectFrom(flow).Normalized() * (l * Up);
        }
        for (int i = 0; i < 6000; i++)
        {
            Vec3 a1 = Acc(r, v, out double l, out double b), vm = v + a1 * (dt / 2), rm = r + v * (dt / 2), a2 = Acc(rm, vm, out _, out _); r += vm * dt; v += a2 * dt; t += dt; g = System.Math.Max(g, l); q = System.Math.Max(q, b); double alt = r.Length - Planet.Radius; low = System.Math.Min(low, alt);
            if (alt <= Ground) return new(true, t, r.Normalized(), g, q, low, Vec3.Angle(from, r) * Planet.Radius);
            if (alt > Top + 1e3 && Vec3.Dot(r, v) > 0) return new(false, t, r.Normalized(), g, q, low, 0);
        }
        return new(false, t, r.Normalized(), g, q, low, 0);
    }

    /// <summary>Seconds from the true anomaly `nu` before the low point to it.</summary>
    private double Fall(double e, double p, double nu)
    {
        double mu = Planet.Mu;
        if (e > 1) { double a = p / (e * e - 1), f = 2 * System.Math.Atanh(System.Math.Sqrt((e - 1) / (e + 1)) * System.Math.Tan(nu / 2)); return System.Math.Sqrt(a * a * a / mu) * (e * System.Math.Sinh(f) - f); }
        double b = p / (1 - e * e), k = 2 * System.Math.Atan(System.Math.Sqrt((1 - e) / (1 + e)) * System.Math.Tan(nu / 2)); return System.Math.Sqrt(b * b * b / mu) * (k - e * System.Math.Sin(k));
    }

    /// <summary>The way in whose low point is `Low`, coming from `s` (the direction it flies in, far out) over the ground towards `to`: its state at the low point's place without air.</summary>
    public (Vec3 r, Vec3 v) AtLow(Vec3 s, double vInf, Vec3 normal)
    {
        double rp = Low(vInf), e = 1 + rp * vInf * vInf / Planet.Mu, nu = System.Math.Acos(-1 / e); Vec3 x = (-s).RotateAbout(normal, nu).Normalized(); return (x * rp, Vec3.Cross(normal, x) * System.Math.Sqrt(vInf * vInf + 2 * Planet.Mu / rp));
    }

    /// <summary>The landing place's direction at a moment, in the same axes.</summary>
    public System.Func<double, Vec3> Site { get; init; } = _ => Vec3.UnitX;
    /// <summary>Fastest arrival it takes, m/s far out.</summary>
    public double MostVInf { get; init; } = 8000;

    /// <summary>Angle from where it comes from to where it lands, rad, and the seconds from the low point to the ground, for this speed far out (flown once per 50 m/s).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, (double angle, double after)> _reach = new();
    public (double angle, double after) Reach(double vInf) => _reach.GetOrAdd((int)System.Math.Round(vInf / 50), k => Edge > 0 ? Polar(k * 50.0) : Measure(-Vec3.Cross(Pole, Pole.AnyPerpendicular()).Normalized(), k * 50.0, null));
    /// <summary>Over the pole: at both ends of what can be reached the way goes along the place's own meridian, where the planet's turn gives nothing (435: measured eastwards the edge was 2 to 3 degrees off, and ships came down 200 km beside the tower).</summary>
    private (double, double) Polar(double vInf) { Vec3 s = Pole.AnyPerpendicular().Normalized(); return Measure(s, vInf, Vec3.Cross(Pole, s).Normalized()); }
    private (double angle, double after) Measure(Vec3 s, double vInf, Vec3? normal)
    {
        Vec3 n = normal ?? (Pole + Vec3.Cross(Pole, s).Normalized() * 0.9).RejectFrom(s).Normalized(); var (r, v) = AtLow(s, vInf, n); double back = -1500; if (SlowCost(vInf) > 0) { back = -3000; while (OrbitMath.Propagate(r, v, Planet.Mu, back).r.Length < SlowAt * 1.02) back -= 300; } var (a, b) = OrbitMath.Propagate(r, v, Planet.Mu, back); var f = Fly(a, b, back); if (!f.Down) return (double.NaN, double.NaN);
        double ang = System.Math.Atan2(Vec3.Dot(Vec3.Cross(-s, f.Point), n), Vec3.Dot(-s, f.Point)); return (ang < 0 ? ang + 2 * System.Math.PI : ang, f.Time);
    }

    /// <summary>Can a way in from this direction come down at the place at some hour of the day? The place's circle round the pole has to cross the circle of landings round the direction it comes from.</summary>
    /// <param name="room">Degrees inside the edge: a plan takes more than a correction asks for, or the smallest change on the way puts the place out of reach (S93, 01-01: planned straight in, 8 days before it had to go into an orbit).</param>
    public bool CanReach(Vec3 vIn, double t, double room = 0.7)
    {
        double w = vIn.Length; if (w > MostVInf || w < 500) return false; var (a, after) = Reach(w); if (!double.IsFinite(a)) return false; double s = Vec3.Angle(Pole, -vIn), c = Vec3.Angle(Pole, Site(t)), m = room * MathUtil.Deg2Rad; if (a > System.Math.PI) a = 2 * System.Math.PI - a;
        return a > System.Math.Abs(s - c) + m && a < System.Math.Min(s + c, 2 * System.Math.PI - s - c) - m;
    }

    /// <summary>The moment of the low point, near this one, and the plane, with which it comes down at the place. `sun` = towards the star from the planet: a landing by day is worth `day` seconds of difference.</summary>
    public bool Goal(Vec3 vIn, double near, Vec3 sun, double day, out double low, out Vec3 normal)
    {
        low = near; normal = Vec3.UnitZ; double w = vIn.Length; if (!CanReach(vIn, near)) return false; Vec3 s = vIn / w; var (a, after) = Reach(w); double turn = 2 * System.Math.PI / Planet.RotationRate, best = double.PositiveInfinity, step = turn / 120;
        double Off(double t) => Vec3.Angle(-s, Site(t + after)) - a; double was = Off(near - 1.02 * turn / 2);
        for (double t = near - 1.02 * turn / 2 + step; t < near + 1.02 * turn / 2; t += step)
        {
            double now = Off(t); if (was * now > 0) { was = now; continue; } double lo = t - step, hi = t, f = was; was = now; for (int i = 0; i < 40; i++) { double m = (lo + hi) / 2; if (Off(m) * f > 0) lo = m; else hi = m; }
            Vec3 u = Site(lo + after), n = Vec3.Cross(-s, u).Normalized(); double c = System.Math.Abs(lo - near) + (Vec3.Dot(u, sun) < 0.25 ? day : 0) + (Vec3.Dot(n, Pole) < 0 ? 0.3 * day : 0); if (c < best) { best = c; low = lo; normal = n; }
        }
        if (!double.IsFinite(best)) return false;
        // once more with the fall of this very plane: the planet turns under it
        for (int go = 0; go < (Edge > 0 ? 3 : 1); go++)
        {
            var (a2, af2) = Measure(s, w, normal); if (!double.IsFinite(a2)) return true; double Off2(double t) => Vec3.Angle(-s, Site(t + af2)) - a2; double x = low - 1800, y = low + 1800;
            if (Off2(x) * Off2(y) >= 0)
            {
                // near the edge of what it reaches two hours lie close together: the nearest one that fits, or the one that comes nearest to it (435)
                double c0 = double.PositiveInfinity, c1 = double.PositiveInfinity, at = low, st = turn / 720; bool found = false; for (double t = low - turn / 4; t < low + turn / 4; t += st) { double f0 = Off2(t), f1 = Off2(t + st); if (f0 * f1 <= 0 && System.Math.Abs(t - low) < c0) { c0 = System.Math.Abs(t - low); (x, y) = (t, t + st); found = true; } if (System.Math.Abs(f0) < c1) { c1 = System.Math.Abs(f0); at = t; } }
                if (!found) { low = at; normal = Vec3.Cross(-s, Site(at + af2)).Normalized(); continue; }
            }
            double f = Off2(x); for (int i = 0; i < 40; i++) { double m = (x + y) / 2; if (Off2(m) * f > 0) x = m; else y = m; } low = x; normal = Vec3.Cross(-s, Site(x + af2)).Normalized();
        }
        return true;
    }

    /// <summary>How far from the place a way in comes down: along it and across it, m (along: beyond it is more). NaN: it does not come down.</summary>
    public (double along, double across) Miss(Vec3 r, Vec3 v, double t)
    {
        var f = Fly(r, v, t); if (!f.Down) return (double.NaN, double.NaN); Vec3 n = Vec3.Cross(r, v).Normalized(), u = Site(f.Time); double across = System.Math.Asin(MathUtil.Clamp(Vec3.Dot(n, u), -1, 1)); Vec3 q = u.RejectFrom(n).Normalized();
        return (System.Math.Atan2(Vec3.Dot(Vec3.Cross(q, f.Point), n), Vec3.Dot(q, f.Point)) * Planet.Radius, -across * Planet.Radius);
    }
}
