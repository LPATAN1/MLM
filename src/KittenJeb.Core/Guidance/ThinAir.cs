using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>A belly flop in thin air (Mars): the ship never slows to a gentle fall, so everything the Earth's numbers tie to a height or a
/// speed is worked out from the air over the landing place and the ship's own weight.</summary>
public static class ThinAir
{
    /// <summary>The speed (m/s) at which the air holds the ship up, falling on its belly at this height.</summary>
    public static double FallSpeed(PlanetModel p, double mass, double cda, double alt)
    {
        double r = p.Radius + alt, rho = System.Math.Max(p.DensityAt(alt), 1e-9);
        return System.Math.Sqrt(2 * mass * p.Mu / (r * r) / (rho * System.Math.Max(cda, 1)));
    }

    /// <summary>Thin = a belly flop there ends faster than 200 m/s (the Earth: about 75).</summary>
    public static bool Is(PlanetModel p, double mass, double cda, double ground) => p.HasAtmosphere && FallSpeed(p, mass, cda, ground) > 200;

    public static void Tune(LandingSettings s, PlanetModel p, double mass, double cda, double ground)
    {
        if (!Is(p, mass, cda, ground)) return;
        double fall = FallSpeed(p, mass, cda, ground);
        s.BurnAhead = true;
        s.BellyIgnitionMaxSpeed = System.Math.Max(s.BellyIgnitionMaxSpeed, 4 * fall);          // it may still be that fast when the burn has to start
        // the heights and speeds at which the Earth's entry turns into a fall, moved to where that happens here
        s.BellyAoAHighSpeed = System.Math.Min(s.BellyAoAHighSpeed, 3.0 * fall); s.BellyAoALowSpeed = System.Math.Min(s.BellyAoALowSpeed, 2.2 * fall);
        s.DragModulationMinSpeed = System.Math.Min(s.DragModulationMinSpeed, 2.0 * fall);
        s.DragModulationMinAltitude = ground + 4_000;
        s.BellyGlideEndAltitude = ground + 4_000;
        s.GateHeight = System.Math.Max(s.GateHeight, 70);          // upright and still up here, then straight down (user 01-01-2027: "bajar en vertical ya los ultimos 5-10 segundos")
    }

    /// <summary>The landing legs are all the way out this long (s) before the touch (user 01-01-2027: "unos 3 segundos, 5 como mucho"). Opened at 2.7 km and 350 m/s, as they were,
    /// the air would tear real ones off. Under LegsLast metres they come out whatever the sum says.</summary>
    public const double LegsSpare = 3.5, LegsLast = 28;
    public static bool LegsOut(LandingPhase phase, double toTouch, double takes, double height) =>
        phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover && (toTouch <= takes + LegsSpare || height < LegsLast);

    /// <summary>The sideways speed is gone at this share of the time the fall takes to stop.</summary>
    private const double SideFirst = 0.7;

    /// <summary>Low down the engines have thrust to spare: `sooner` 1 = that much sooner. Planned so from the ignition it cost up to 13 t more.</summary>
    private const double SideSooner = 0.15;

    /// <summary>The push (m/s2, air and engines together) that stops the fall at the gate `h` below and, before that, the sideways motion over the
    /// landing place. `lat` = where it is from the place, across the vertical.</summary>
    public static Vec3 Needed(double h, double down, double gate, Vec3 side, Vec3 lat, Vec3 up, double g, double sooner = 0, double ahead = 0)
    {
        double t = System.Math.Max((SideFirst - SideSooner * sooner) * Time(h, down, gate) - ahead, 9 - ahead);
        return up * Lift(h, down, gate, g) + lat * (-6 / (t * t)) - side * (4 / t);
    }
    private static double Time(double h, double down, double gate) => 2 * System.Math.Max(h, 1) / System.Math.Max(down + gate, 1);
    private static double Lift(double h, double down, double gate, double g) => g + (down * System.Math.Abs(down) - gate * gate) / (2 * System.Math.Max(h, 1));

    /// <summary>What lies between the end of the landing burn and the end of the fall without it (m, along the ground, pointing onwards), or
    /// null when neither can be told. `plan` = the braking the burn is planned with (m/s2).</summary>
    public static Vec3? BurnShort(PlanetModel p, Vec3 r0, Vec3 vRel0, double plan, double ballistic, double siteRadius, double bottom, double lead, double gate, double gateSpeed)
    {
        // the fall, every half second; the burn starts where an even braking, sideways first, needs what it is planned with
        Vec3 r = r0, v = vRel0; const double dt = 0.5; Vec3? stop = null;
        for (int i = 0; i < 1400; i++)
        {
            Vec3 a = Pull(p, r, v, ballistic);
            if (stop == null)
            {
                Vec3 r1 = r + v * lead + a * (lead * lead / 2), v1 = v + a * lead, up = r1.Normalized(), vh = v1.RejectFrom(up); double h = r1.Length - siteRadius - bottom - gate, down = -Vec3.Dot(v1, up);
                if (down > 0 && h < 60_000)
                {
                    Vec3 on = vh * (SideFirst * Time(h, down, gateSpeed) / 2); double side = on.Length > 1 ? vh.LengthSquared / (2 * on.Length) : 0, lift = Lift(h, down, gateSpeed, p.Gravity(r1).Length);
                    if (h < 50 || side * side + lift * lift >= plan * plan) { if (i == 0) return null; stop = r1 + on; }
                }
            }
            if (r.Length - siteRadius - bottom <= 0) return stop is { } q ? r.Normalized() * siteRadius - q.Normalized() * siteRadius : null;
            Vec3 vm = v + a * (dt / 2), rm = r + v * (dt / 2); a = Pull(p, rm, vm, ballistic); r += vm * dt; v += a * dt;
        }
        return null;
    }

    /// <summary>Propellant (kg) a landing from a low orbit needs with this mass at the edge of the air: the deorbit, the fall on the belly and the
    /// burn, flown on paper. NaN: the engines cannot stop it.</summary>
    public static double Propellant(PlanetModel p, double mass, double cda, double thrust, double flow, double ground, LandingSettings s, double bottom = 25)
    {
        double exhaust = thrust / System.Math.Max(flow, 1e-3), m = mass * System.Math.Exp(-90 / exhaust), site = p.Radius + ground, h0 = System.Math.Min(p.AtmosphereHeight, 110_000), b = cda / m;
        double r0 = p.Radius + h0, v0 = System.Math.Sqrt(p.Mu / r0), angle = -2.0 * MathUtil.Deg2Rad;
        double plan = System.Math.Min(thrust / m * (1 - s.BurnMargin), s.MaxBrakingG * MathUtil.G0), lead = s.IgnitionLeadTime + s.FlipLeadTime, gate = 10;
        if (plan < 1.5 * p.Mu / (site * site)) return double.NaN;
        Vec3 r = Vec3.UnitX * r0, v = new Vec3(System.Math.Sin(angle), System.Math.Cos(angle), 0) * v0; const double dt = 0.25;
        for (int i = 0; i < 12_000; i++)
        {
            Vec3 drag = v * (-0.5 * p.DensityAt(r.Length - p.Radius) * v.Length * b), lift = r.Normalized().RejectFrom(v.Normalized()).Normalized() * (drag.Length * 0.12);
            Vec3 a = p.Gravity(r) + drag + lift, r1 = r + v * lead, v1 = v + a * lead, up = r1.Normalized(), vh = v1.RejectFrom(up); double h = r1.Length - site - bottom - s.GateHeight, down = -Vec3.Dot(v1, up), g = p.Gravity(r1).Length;
            if (down > 0 && h < 60_000)
            {
                double side = vh.Length * (1 / (SideFirst * Time(h, down, gate))), liftUp = Lift(h, down, gate, g);
                if (h < 50 || side * side + liftUp * liftUp >= plan * plan)
                {
                    // the burn: sideways for its 70 %, the stop of the fall all along, less what the air does meanwhile; then the last metres
                    double T = Time(h, down, gate), t1 = SideFirst * T, q = drag.Length, dv = 0; const int n = 40;
                    for (int k = 0; k < n; k++)
                    {
                        double t = (k + .5) / n * T, sx = t < t1 ? vh.Length / t1 : 0, left = System.Math.Max(1 - t / T, 0), air = q * left * left;
                        dv += System.Math.Max(System.Math.Sqrt(sx * sx + liftUp * liftUp) - air, 0.3 * g) * T / n;
                    }
                    dv += g * (s.SoftHeight > 0 ? 15 : 6) + 40 + lead * 0.13 * thrust / m;          // (the last metres slowly: nine seconds more on the engines)
                    double used = (mass - m * System.Math.Exp(-dv / exhaust)) * 1.2;          // (flown landings took 7 - 20 % more than this sum)
                    return used;
                }
            }
            v += a * dt; r += v * dt;
            if (r.Length < site) return double.NaN;
        }
        return double.NaN;
    }

    private static Vec3 Pull(PlanetModel p, Vec3 r, Vec3 v, double ballistic) =>
        p.EffectiveGravity(r) - Vec3.Cross(p.Omega, v) * 2.0 - v * (0.5 * p.DensityAt(r.Length - p.Radius) * v.Length * ballistic);
}
