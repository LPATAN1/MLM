using System;
using System.Collections.Generic;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Physics;

public struct ImpactPrediction
{
    /// <summary>True when the trajectory reaches the stop altitude above the terrain.</summary>
    public bool Hit;

    /// <summary>Seconds from the start of the prediction to impact (or to the end of the propagation).</summary>
    public double Time;

    public Vec3 PositionInertial;

    /// <summary>Impact point in the epoch body-fixed frame (comparable with today's site vector).</summary>
    public Vec3 PositionEpoch;

    public Vec3 VelocityInertial;

    /// <summary>Velocity relative to the ground/air at impact.</summary>
    public Vec3 SurfaceVelocity;

    public double MaxDynamicPressure;
    public double MaxDragAcceleration;

    /// <summary>Air-relative speed when descending through <see cref="TrajectoryPredictor.ProbeAltitude"/> (NaN if never).</summary>
    public double SpeedAtProbe;

    /// <summary>Number of integration steps actually taken (diagnostics).</summary>
    public int Steps;

    /// <summary>
    /// True when the propagation stopped because of the step/time budget while still descending: the
    /// answer is unknown, not "no impact".
    /// </summary>
    public bool Incomplete;

    public static ImpactPrediction None => new() { Hit = false, Time = double.PositiveInfinity };
}

/// <summary>
/// A planned retrograde entry burn: starts when descending below <see cref="Altitude"/> faster than
/// <see cref="SpeedLimit"/> (air-relative) and ends at <see cref="TargetSpeed"/>.
/// </summary>
public struct EntryBurnModel
{
    public bool Enabled;
    public double Altitude;
    public double SpeedLimit;
    public double TargetSpeed;

    /// <summary>Thrust acceleration during the burn (m/s^2).</summary>
    public double Accel;
}

/// <summary>
/// Ballistic trajectory integrator: point-mass gravity, drag against a co-rotating atmosphere and a
/// terrain stop condition. Used for impact prediction, boostback targeting and landing-burn simulation.
/// </summary>
public sealed class TrajectoryPredictor
{
    public double MaxTime { get; set; } = 4 * 3600;
    public int MaxSteps { get; set; } = 20000;

    /// <summary>Upper bound on the step size in vacuum.</summary>
    public double MaxStepVacuum { get; set; } = 20;

    /// <summary>Upper bound on the step size inside the atmosphere.</summary>
    public double MaxStepAtmosphere { get; set; } = 1.0;

    public double MinStep { get; set; } = 0.02;

    /// <summary>Step on the height over the ground really below under the highest peak (fewer terrain calls: the boostback /
    /// re-entry stutter, 10-22). OFF until the landing tests are checked with it.</summary>
    public static bool UseGroundStep = false;

    /// <summary>Entry burn flown on the way down (lets boostback target the real impact point).</summary>
    public EntryBurnModel EntryBurn { get; set; }

    /// <summary>Altitude (above mean radius) at which the descending air speed is recorded. NaN = off.</summary>
    public double ProbeAltitude { get; set; } = double.NaN;

    /// <summary>Optional drag schedule: multiplier on the ballistic coefficient as a function of the airspeed
    /// (a Starship flies its entry at 40-80 deg and ends the fall flat on its belly: much more drag).</summary>
    public System.Func<double, double>? BallisticScale { get; set; }

    /// <summary>Lift over drag in the vertical plane (positive: up, perpendicular to the air velocity). A belly-flopping
    /// Starship's flaps lift it by a few % of its drag, enough to stretch an entry from orbit by ~9 km.</summary>
    public double LiftRatio { get; set; }

    /// <summary>Lift over drag as a function of the air speed (along the angle-of-attack schedule); when set it replaces
    /// <see cref="LiftRatio"/>.</summary>
    public System.Func<double, double>? LiftScale { get; set; }

    /// <summary>Side lift over drag as a function of the air speed: along flow x up-across-the-flow (a banked lift's
    /// horizontal part; positive = the lift rotated by a positive bank about the air velocity).</summary>
    public System.Func<double, double>? LiftSideScale { get; set; }

    /// <summary>
    /// Integrates from (r0, v0) until the height above terrain drops to <paramref name="stopHeight"/>.
    /// </summary>
    /// <param name="ballistic">Drag area over mass, CdA/m (m^2/kg). 0 for no drag.</param>
    /// <param name="pathEpoch">Optional list receiving sampled positions in the epoch body-fixed frame.</param>
    /// <summary>Running counts over every predictor (for timing the guidance in the game).</summary>
    public static long TotalPredicts, TotalSteps;

    public ImpactPrediction Predict(PlanetModel planet, Vec3 r0, Vec3 v0, double ballistic0, double stopHeight = 0,
        List<Vec3>? pathEpoch = null, int pathEvery = 4, List<Vec3>? pathInertial = null)
    {
        TotalPredicts++;
        double ballistic = ballistic0;
        var scale = BallisticScale;
        var result = ImpactPrediction.None;
        result.SpeedAtProbe = double.NaN;
        Vec3 r = r0, v = v0;
        double t = 0;
        double maxQ = 0, maxDrag = 0;
        pathEpoch?.Clear();
        pathInertial?.Clear();

        double terrainCeiling = planet.Radius + planet.MaxTerrainHeight + System.Math.Max(stopHeight, 0) + 50;
        double agl = HeightAboveTerrain(planet, r0, 0, terrainCeiling);
        var entry = EntryBurn;
        bool entryActive = false, entryDone = !entry.Enabled || entry.Accel <= 0;

        for (int step = 0; step < MaxSteps && t < MaxTime; step++)
        {
            TotalSteps++;
            if (scale != null) ballistic = ballistic0 * scale((v - planet.SurfaceVelocity(r)).Length);
            double liftB = LiftScale != null ? LiftScale((v - planet.SurfaceVelocity(r)).Length) * ballistic : 0;
            double sideB = LiftSideScale != null ? LiftSideScale((v - planet.SurfaceVelocity(r)).Length) * ballistic : 0;
            double rl = r.Length;
            double alt = rl - planet.Radius;

            if (step % pathEvery == 0)
            {
                pathEpoch?.Add(planet.ToEpoch(r, t));
                pathInertial?.Add(r);
            }

            // Escape check: outside the atmosphere, climbing, hyperbolic.
            double energy = 0.5 * v.LengthSquared - planet.Mu / rl;
            if (energy > 0 && Vec3.Dot(r, v) > 0 && alt > planet.AtmosphereHeight)
            {
                break;
            }

            double retro = 0;
            if (!entryDone)
            {
                double vAirNow = (v - planet.SurfaceVelocity(r)).Length;
                if (!entryActive && alt < entry.Altitude && vAirNow > entry.SpeedLimit && Vec3.Dot(r, v) < 0) entryActive = true;
                if (entryActive && vAirNow <= entry.TargetSpeed)
                {
                    entryActive = false;
                    entryDone = true;
                }
                if (entryActive) retro = entry.Accel;
            }

            double dt = ChooseStep(planet, r, v, alt, ballistic, stopHeight, agl);
            if (retro > 0) dt = System.Math.Min(dt, 0.25);
            var (rn, vn) = Rk4(planet, r, v, dt, ballistic, retro, LiftScale != null ? 0 : LiftRatio, liftB, sideB);

            if (double.IsNaN(result.SpeedAtProbe) && double.IsFinite(ProbeAltitude) && alt >= ProbeAltitude
                && rn.Length - planet.Radius < ProbeAltitude)
            {
                result.SpeedAtProbe = (vn - planet.SurfaceVelocity(rn)).Length;
            }

            double hNext = HeightAboveTerrain(planet, rn, t + dt, terrainCeiling);
            if (hNext <= stopHeight)
            {
                // Bisect the step for the crossing time.
                double lo = 0, hi = dt;
                Vec3 rHit = rn, vHit = vn;
                for (int i = 0; i < 18; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    var (rm, vm) = Rk4(planet, r, v, mid, ballistic, retro, LiftScale != null ? 0 : LiftRatio, liftB, sideB);
                    if (HeightAboveTerrain(planet, rm, t + mid, terrainCeiling) <= stopHeight)
                    {
                        hi = mid;
                        rHit = rm;
                        vHit = vm;
                    }
                    else
                    {
                        lo = mid;
                    }
                }

                double tHit = t + hi;
                result.Hit = true;
                result.Time = tHit;
                result.PositionInertial = rHit;
                result.PositionEpoch = planet.ToEpoch(rHit, tHit);
                result.VelocityInertial = vHit;
                result.SurfaceVelocity = vHit - planet.SurfaceVelocity(rHit);
                result.MaxDynamicPressure = maxQ;
                result.MaxDragAcceleration = maxDrag;
                result.Steps = step + 1;
                pathEpoch?.Add(result.PositionEpoch);
                pathInertial?.Add(rHit);
                return result;
            }

            // Track aero loads for diagnostics.
            double rho = planet.DensityAt(alt);
            if (rho > 0)
            {
                Vec3 vAir = v - planet.SurfaceVelocity(r);
                double q = 0.5 * rho * vAir.LengthSquared;
                if (q > maxQ) maxQ = q;
                double aDrag = q * ballistic;
                if (aDrag > maxDrag) maxDrag = aDrag;
            }

            r = rn;
            v = vn;
            agl = hNext;
            t += dt;
            result.Steps = step + 1;
        }

        result.Hit = false;
        result.Incomplete = (t >= MaxTime || result.Steps >= MaxSteps) && Vec3.Dot(r, v) < 0;
        result.Time = t;
        result.PositionInertial = r;
        result.PositionEpoch = planet.ToEpoch(r, t);
        result.VelocityInertial = v;
        result.SurfaceVelocity = v - planet.SurfaceVelocity(r);
        result.MaxDynamicPressure = maxQ;
        result.MaxDragAcceleration = maxDrag;
        return result;
    }

    private double ChooseStep(PlanetModel planet, Vec3 r, Vec3 v, double alt, double ballistic, double stopHeight, double agl = double.NaN)
    {
        double rl = r.Length;
        double vr = Vec3.Dot(r, v) / rl;
        double h = System.Math.Max(alt - stopHeight - planet.MaxTerrainHeight, 1.0);
        // under the highest peak the height over the ground really below (it was over the highest peak: ~0, steps at the
        // 0.02 s floor, ~4000 per prediction with a terrain call each - 44 ms, a hitch twice a second in the boostback
        // and the re-entry, 10-22); not much ground covered per step there, so a ridge ahead is not jumped
        bool nearGround = false;
        if (UseGroundStep && double.IsFinite(agl) && agl - stopHeight > h)
        {
            h = agl - stopHeight;
            nearGround = true;
        }

        // Resolve the approach to the ground: never cover more than ~5 % of the remaining height per step.
        double dt = vr < 0 ? 0.05 * h / System.Math.Max(-vr, 1.0) : MaxStepVacuum;

        bool inAtmo = planet.HasAtmosphere && alt < planet.AtmosphereHeight;
        if (inAtmo)
        {
            dt = System.Math.Min(dt, MaxStepAtmosphere);
            double rho = planet.DensityAt(alt);
            if (rho > 0 && ballistic > 0)
            {
                Vec3 vAir = v - planet.SurfaceVelocity(r);
                double speed = vAir.Length;
                double aDrag = 0.5 * rho * speed * speed * ballistic;
                if (aDrag > 1e-6)
                {
                    // Drag time constant v / a; keep steps well inside it for RK4 stability.
                    dt = System.Math.Min(dt, 0.2 * speed / aDrag);
                }
            }
        }
        else if (planet.HasAtmosphere && vr < 0)
        {
            // Do not jump deep into the atmosphere in one step.
            double toAtmo = alt - planet.AtmosphereHeight;
            dt = System.Math.Min(dt, System.Math.Max(toAtmo / System.Math.Max(-vr, 1.0), MaxStepAtmosphere));
        }

        // Orbital resolution: at most ~1/200 of a revolution per step.
        double period = 2 * System.Math.PI * System.Math.Sqrt(rl * rl * rl / planet.Mu);
        dt = System.Math.Min(dt, period / 200);
        if (nearGround)
        {
            double vh = (v - r * (vr / rl)).Length;
            if (vh > 1) dt = System.Math.Min(dt, System.Math.Max(250 / vh, MinStep));
        }

        return MathUtil.Clamp(dt, MinStep, MaxStepVacuum);
    }

    private static double HeightAboveTerrain(PlanetModel planet, Vec3 r, double t, double terrainCeiling)
    {
        double rl = r.Length;
        if (rl > terrainCeiling || planet.TerrainHeight == null)
        {
            return rl - planet.Radius - (planet.TerrainHeight == null ? 0 : planet.MaxTerrainHeight);
        }
        Vec3 dirEpoch = planet.ToEpoch(r / rl, t);
        return rl - planet.Radius - planet.TerrainAt(dirEpoch);
    }

    public static Vec3 Acceleration(PlanetModel planet, Vec3 r, Vec3 v, double ballistic, double retroThrust = 0, double liftRatio = 0, double liftBallistic = 0,
        double sideBallistic = 0)
    {
        Vec3 a = planet.Gravity(r);
        if (retroThrust > 0)
        {
            Vec3 vAir = v - planet.SurfaceVelocity(r);
            double sp = vAir.Length;
            if (sp > 1e-6) a -= vAir * (retroThrust / sp);
        }
        if (ballistic > 0 && planet.HasAtmosphere)
        {
            double alt = r.Length - planet.Radius;
            double rho = planet.DensityAt(alt);
            if (rho > 0)
            {
                Vec3 vAir = v - planet.SurfaceVelocity(r);
                double sp = vAir.Length;
                a -= vAir * (0.5 * rho * sp * ballistic);
                if ((liftRatio != 0 || liftBallistic != 0 || sideBallistic != 0) && sp > 1)
                {
                    Vec3 lift = r.Normalized().RejectFrom(vAir / sp);
                    // only while the path is not steep (straight down, "up across the flow" is undefined)
                    if (lift.LengthSquared > 0.09)
                    {
                        Vec3 up = lift.Normalized();
                        double qq = 0.5 * rho * sp * sp;
                        a += up * (qq * (ballistic * liftRatio + liftBallistic));
                        if (sideBallistic != 0) a += Vec3.Cross(vAir / sp, up) * (qq * sideBallistic);
                    }
                }
            }
        }
        return a;
    }

    private static (Vec3 r, Vec3 v) Rk4(PlanetModel p, Vec3 r, Vec3 v, double dt, double b, double retro = 0, double lift = 0, double liftB = 0, double sideB = 0)
    {
        Vec3 a1 = Acceleration(p, r, v, b, retro, lift, liftB, sideB);
        Vec3 r2 = r + v * (0.5 * dt), v2 = v + a1 * (0.5 * dt);
        Vec3 a2 = Acceleration(p, r2, v2, b, retro, lift, liftB, sideB);
        Vec3 r3 = r + v2 * (0.5 * dt), v3 = v + a2 * (0.5 * dt);
        Vec3 a3 = Acceleration(p, r3, v3, b, retro, lift, liftB, sideB);
        Vec3 r4 = r + v3 * dt, v4 = v + a3 * dt;
        Vec3 a4 = Acceleration(p, r4, v4, b, retro, lift, liftB, sideB);
        Vec3 rn = r + (v + v2 * 2 + v3 * 2 + v4) * (dt / 6);
        Vec3 vn = v + (a1 + a2 * 2 + a3 * 2 + a4) * (dt / 6);
        return (rn, vn);
    }
}
