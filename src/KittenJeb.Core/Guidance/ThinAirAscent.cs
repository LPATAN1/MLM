using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// A Starship alone from the ground of a world with thin air (Mars) to a low round orbit (user 01-01-2027): straight up until clear, a turn that lies down with height until the path reaches the
/// orbit's height, engines off up to there, and a last burn that makes it round. Inertial frame; flown offline by tools/MarsSim (ascent=1). Flying straight into the orbit ran the same ship dry.
/// </summary>
public sealed class ThinAirAscent
{
    public enum Leg { Up, Turn, Coast, Round, Over }

    /// <summary>Of the orbit, over the mean radius; its plane (unit normal).</summary>
    public double Altitude { get; set; } = 250_000;
    public Vec3 Normal { get; set; }
    /// <summary>The most it pushes (m/s2), and for the last burn.</summary>
    public double MaxAccel { get; set; } = 18;
    public double RoundAccel { get; set; } = 10;
    /// <summary>Under this over the ground it goes straight up.</summary>
    public double ClearOf { get; set; } = 250;
    /// <summary>Height over the ground at which the path lies flat, and how fast it gets there.</summary>
    public double FlatAt { get; set; } = 48_000;
    public double Bend { get; set; } = 0.35;

    public Leg Now { get; private set; }
    /// <summary>Seconds to the end of this burn, or of the coast to the last one.</summary>
    public double TimeLeft { get; private set; } = double.NaN;
    public bool Done => Now == Leg.Over;

    public void Start() { TimeLeft = double.NaN; Now = Leg.Up; }

    /// <summary>A low orbit clear of the air.</summary>
    public static double OrbitFor(PlanetModel p) => System.Math.Max(200_000, p.AtmosphereHeight + 40_000);

    /// <summary>Eastwards from where it stands.</summary>
    public static Vec3 PlaneEast(Vec3 r) { Vec3 up = r.Normalized(); return Vec3.Cross(up, Vec3.Cross(Vec3.UnitZ, up)).Normalized(); }

    /// <summary>height: over the ground. The push wanted: a unit direction and its size (m/s2; 0: engines off).</summary>
    public (Vec3 dir, double accel) Step(PlanetModel p, Vec3 r, Vec3 v, double height, double aMax)
    {
        Vec3 up = r.Normalized();
        double g = p.Gravity(r).Length, vUp = Vec3.Dot(v, up), rl = r.Length, rT = p.Radius + Altitude;
        Vec3 vh = v - up * vUp, ahead = Vec3.Cross(Normal, up).Normalized();
        double e = v.LengthSquared / 2 - p.Mu / rl, sma = e < 0 ? -p.Mu / (2 * e) : double.PositiveInfinity, hm = Vec3.Cross(r, v).Length;
        double ecc = e < 0 ? System.Math.Sqrt(System.Math.Max(0, 1 - hm * hm / (p.Mu * sma))) : 1, apo = e < 0 ? sma * (1 + ecc) : double.PositiveInfinity;
        double lim = System.Math.Min(MaxAccel, aMax);
        if (Now == Leg.Up && height >= ClearOf) Now = Leg.Turn;
        if (Now == Leg.Turn && apo >= rT) Now = Leg.Coast;
        if (Now == Leg.Up) return (up, System.Math.Min(g + 6, aMax));
        if (Now == Leg.Turn)
        {
            // the way the air sees it go: with it the nose never stands across the wind
            double x = MathUtil.Clamp((height - ClearOf) / FlatAt, 0, 1), path = (1 - System.Math.Pow(x, Bend)) * 88 * MathUtil.Deg2Rad + 2 * MathUtil.Deg2Rad;
            Vec3 air = v - p.SurfaceVelocity(r), side = Normal * Vec3.Dot(v, Normal);
            Vec3 want = ahead * System.Math.Cos(path) + up * System.Math.Sin(path);
            double sp = System.Math.Max(air.Length, 60);
            // towards that path, the weight across it held, the drift out of the plane taken off slowly
            Vec3 across = want * sp - air, a = want * lim + (across - want * Vec3.Dot(across, want)) * 0.05 + up * (g * System.Math.Cos(path) * (1 - vh.LengthSquared / (p.Mu / rl))) - side * 0.02;
            double vNeed = System.Math.Sqrt(System.Math.Max(0, 2 * p.Mu * (1 / rl - 1 / (rl + rT))));
            TimeLeft = System.Math.Max(0, (vNeed - v.Length) / lim);
            // the last metres a second of it gently: the orbit's height is very sensitive to them
            double soft = MathUtil.Clamp((rT - apo) / 25_000, 0.45, 1);
            return (a.Normalized(), System.Math.Min(a.Length, lim) * soft);
        }
        double vc = System.Math.Sqrt(p.Mu / rl);
        Vec3 miss = ahead * vc - v;
        double left = miss.Length, ra = System.Math.Min(RoundAccel, aMax), half = System.Math.Max(0, vc - vh.Length) / ra / 2;
        if (Now == Leg.Coast)
        {
            // time to the top: from the eccentric anomaly
            double n = System.Math.Sqrt(p.Mu / (sma * sma * sma)), cosE = ecc > 1e-6 ? MathUtil.Clamp((1 - rl / sma) / ecc, -1, 1) : -1, E = System.Math.Acos(cosE), toTop = vUp > 0 ? (System.Math.PI - E + ecc * System.Math.Sin(E)) / n : 0;
            TimeLeft = toTop - half;
            if (TimeLeft > 0) return (ahead, 0);
            Now = Leg.Round;
        }
        TimeLeft = left / ra;
        if (left < 1.2 || vh.Length > vc + 1) { Now = Leg.Over; TimeLeft = 0; return (ahead, 0); }
        // the pull that its speed does not hold up yet is added to the burn
        Vec3 push = miss * (1 / System.Math.Max(TimeLeft, 1.5)) + up * (g - vh.LengthSquared / rl);
        return (push.Normalized(), System.Math.Min(push.Length, aMax));
    }
}
