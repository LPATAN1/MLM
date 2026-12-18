using System;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Forward simulation of a retrograde (air-relative) braking burn, used to decide when the landing burn
/// must start. Unlike the textbook v^2/2a suicide-burn formula it includes drag, the change of air density
/// with height, gravity, the body's rotation and the mass lost during the burn.
/// </summary>
public static class StoppingBurn
{
    public struct Result
    {
        /// <summary>Height of the vehicle bottom above the pad plane when the speed reaches the gate speed (negative = hits first).</summary>
        public double StopHeight;

        /// <summary>Burn duration until the gate speed (s).</summary>
        public double Duration;

        /// <summary>Delta-v spent by the engine (m/s).</summary>
        public double DeltaV;

        /// <summary>Propellant consumed (kg).</summary>
        public double Propellant;

        public bool Stopped;

        /// <summary>Position relative to the reference point where the burn ended.</summary>
        public Vec3 EndPosition;
    }

    /// <param name="rRel">Position relative to the site (inertial axes).</param>
    /// <param name="vRel">Ground-relative velocity.</param>
    /// <param name="site">Site position (inertial) — used for density lookups and local vertical.</param>
    /// <param name="thrust">Engine thrust to simulate with (N).</param>
    /// <param name="massFlow">Propellant flow at that thrust (kg/s).</param>
    /// <param name="bottom">Height of the vehicle origin above its lowest point.</param>
    public static Result Simulate(PlanetModel planet, Vec3 site, Vec3 rRel, Vec3 vRel, double mass, double thrust,
        double massFlow, double ballistic, double gateSpeed, double bottom, double maxTime = 600)
    {
        var res = new Result();
        Vec3 up = site.Normalized();
        Vec3 r = rRel, v = vRel;
        double m = mass;
        double t = 0, dvSum = 0;
        double minMass = mass * 0.05;

        while (t < maxTime)
        {
            double h = Vec3.Dot(r, up) - bottom;
            double speed = v.Length;
            if (speed <= gateSpeed)
            {
                res.Stopped = true;
                res.StopHeight = h;
                break;
            }
            if (h <= 0)
            {
                // Hit the ground before slowing down: report how hard, as a negative height.
                res.StopHeight = h - speed;
                break;
            }

            double dt = MathUtil.Clamp(0.02 * h / System.Math.Max(speed, 1), 0.01, 0.25);
            Vec3 pos = site + r;
            double alt = pos.Length - planet.Radius;
            double rho = planet.DensityAt(alt);
            Vec3 g = planet.EffectiveGravity(pos) - Vec3.Cross(planet.Omega, v) * 2.0;
            Vec3 dir = speed > 1e-6 ? -v / speed : up;
            double aT = m > minMass ? thrust / m : 0;
            Vec3 a = g + dir * aT - v * (0.5 * rho * speed * ballistic);

            // Semi-implicit Euler is plenty for a decision heuristic evaluated every tick.
            v += a * dt;
            r += v * dt;
            m -= massFlow * dt;
            dvSum += aT * dt;
            t += dt;
        }

        res.EndPosition = r;
        res.Duration = t;
        res.DeltaV = dvSum;
        res.Propellant = mass - m;
        if (t >= maxTime) res.StopHeight = double.NegativeInfinity;
        return res;
    }
}
