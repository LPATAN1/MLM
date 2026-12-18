using System;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>Which ascent guidance flies: the classic autopilot's classic ascent (default) or KittenJeb's closed-loop one.</summary>
public enum AscentMode
{
    /// <summary>the classic autopilot classic path in the atmosphere; once in thin air, if the apoapsis is still short, a
    /// closed-loop (PVG-like) insertion - what the classic autopilot itself uses on real-scale planets. Default.</summary>
    Classic,
    /// <summary>KittenJeb's flight-path-angle gravity turn + insertion.</summary>
    KittenJeb,
    /// <summary>the classic autopilot classic exactly, to the letter (pitch 0 after the turn end until the apoapsis is reached).</summary>
    ClassicPure,
}

/// <summary>
/// the classic autopilot 2's classic ascent path (the classic autopilotModuleAscentClassicPathMenu / AscentClassicProfile), same formulas and
/// defaults, with its "auto path" scaled to the planet's own atmosphere (KSA real-scale Earth instead of Kerbin):
///   vertical ascent until altitude >= 5 % of the atmosphere AND surface speed >= 18.5^3/64 = 98.9 m/s,
///   pitch = 90 - ((h - start) / (end - start))^0.4 * (90 - endAngle), end = min(85 % of the atmosphere, target),
///   attitude limited to 5 deg of angle of attack, the limit fading out (growing) below 2500 Pa like the classic autopilot,
///   heading from the classic autopilot's HeadingForLaunchInclination (the horizontal velocity still missing for the target
///   plane, not the present velocity: no yaw chasing), throttle cut when the apoapsis reaches the target
///   (throttled down over the last part, ThrottleToRaiseApoapsis), coast to the edge of the atmosphere topping up
///   the apoapsis, circularise at apoapsis.
/// </summary>
public sealed partial class AscentGuidance
{
    public const double MjAutoTurnPercent = 0.05;
    public const double MjAutoTurnSpdFactor = 18.5;
    public const double MjAoALimitFadeoutPressure = 2500;

    private double MjAtmo(PlanetModel p) => p.HasAtmosphere ? p.AtmosphereHeight : 0;

    /// <summary>the classic autopilot VerticalAscentEnd(): turn start altitude.</summary>
    public double MjTurnStartAltitude(PlanetModel p) => Settings.MjAutoPath
        ? (p.HasAtmosphere ? MjAtmo(p) * MjAutoTurnPercent : 25)
        : Settings.MjTurnStartAltitude;

    /// <summary>the classic autopilot autoTurnStartVelocity: 18.5^3 / 64 m/s.</summary>
    public double MjTurnStartVelocity(PlanetModel p) => Settings.MjAutoPath
        ? (p.HasAtmosphere ? MjAutoTurnSpdFactor * MjAutoTurnSpdFactor * MjAutoTurnSpdFactor * 0.015625 : 0)
        : Settings.MjTurnStartVelocity;

    /// <summary>the classic autopilot autoTurnEndAltitude: min(85 % of the atmosphere, target altitude).</summary>
    public double MjTurnEndAltitude(PlanetModel p) => Settings.MjAutoPath
        ? (p.HasAtmosphere ? System.Math.Min(MjAtmo(p) * 0.85, Settings.TargetAltitude) : Settings.TargetAltitude * 0.3)
        : Settings.MjTurnEndAltitude;

    /// <summary>
    /// the classic autopilot's turn shape exponent (0.4). The profile selector only changes it, as a the classic autopilot pilot would: Lofted
    /// (or Auto for a vehicle with a lot of KSA drag per mass) turns more slowly and leaves the dense air steeper.
    /// </summary>
    public double MjShape => EffectiveProfile switch
    {
        AscentProfile.Lofted => System.Math.Max(Settings.MjTurnShapeExponent, LoftedShape),
        AscentProfile.Shallow => System.Math.Min(Settings.MjTurnShapeExponent, 0.3),
        _ => Settings.MjTurnShapeExponent,
    };

    public static double LoftedShape = 0.6;

    /// <summary>the classic autopilot FlightPathAngle(altitude): the pitch the classic path flies.</summary>
    public double MjPitch(PlanetModel p, double altitude)
    {
        double start = MjTurnStartAltitude(p);
        double end = System.Math.Max(MjTurnEndAltitude(p), start + 1);
        if (altitude < start) return 90.0;
        if (altitude > end) return Settings.MjTurnEndAngle;
        double f = System.Math.Pow((altitude - start) / (end - start), MjShape);
        return MathUtil.Clamp(90.0 - f * (90.0 - Settings.MjTurnEndAngle), 0.01, 90.0);
    }

    /// <summary>the classic autopilot HeadingForInclination (degrees from north).</summary>
    private static double MjHeadingForInclination(double incDeg, double latDeg)
    {
        double c = System.Math.Cos(incDeg * MathUtil.Deg2Rad) / System.Math.Cos(latDeg * MathUtil.Deg2Rad);
        double angleFromEast;
        if (System.Math.Abs(c) > 1.0) angleFromEast = System.Math.Abs(incDeg) < 90 ? 0 : 180;
        else
        {
            angleFromEast = System.Math.Acos(c) * MathUtil.Rad2Deg;
            if (incDeg < 0) angleFromEast = -angleFromEast;
        }
        return ((90 - angleFromEast) % 360 + 360) % 360;
    }

    /// <summary>
    /// the classic autopilot HeadingForLaunchInclination: steer the horizontal velocity towards the circular-orbit velocity of the
    /// target plane (so the Earth's rotation is compensated); depends on the orbital velocity, not on where the nose
    /// happens to point.
    /// </summary>
    private double MjHeading(in LocalFrame frame, Vec3 r, Vec3 v, PlanetModel p)
    {
        var (lat, _) = Geo.LatLonFromDirection(r);
        double inc = Settings.Northbound ? Settings.TargetInclination : -Settings.TargetInclination;
        double h = MjHeadingForInclination(inc, lat) * MathUtil.Deg2Rad;
        double orbVel = OrbitMath.CircularSpeed(p.Mu, r.Length);
        Vec3 desired = (frame.East * System.Math.Sin(h) + frame.North * System.Math.Cos(h)) * orbVel;
        Vec3 actual = v.RejectFrom(frame.Up);
        Vec3 d = desired - actual;
        double hd = System.Math.Atan2(Vec3.Dot(d, frame.East), Vec3.Dot(d, frame.North)) * MathUtil.Rad2Deg;
        return (hd % 360 + 360) % 360;
    }

    /// <summary>the classic autopilot's AoA limiter: keep the attitude within maxAoA of the surface velocity; the limit grows below the fade-out pressure.</summary>
    private Vec3 MjLimitAoA(Vec3 desired, Vec3 vSurf, double q)
    {
        if (!(Settings.MaxAoA > 0) || vSurf.Length < 1) return desired;
        double fade = q < MjAoALimitFadeoutPressure ? MjAoALimitFadeoutPressure / System.Math.Max(q, 1e-3) : 1;
        double limit = System.Math.Min(fade * Settings.MaxAoA, 180) * MathUtil.Deg2Rad;
        Diag.AoA = Vec3.Angle(desired, vSurf) * MathUtil.Rad2Deg;
        return MathUtil.LimitAngle(desired, vSurf.Normalized(), limit);
    }

    /// <summary>the classic autopilot ThrottleToRaiseApoapsis: full throttle while the apoapsis is in the atmosphere, then ease off as it nears the target.</summary>
    private double MjThrottleToRaiseApoapsis(PlanetModel p, double ap)
    {
        double target = Settings.TargetAltitude;
        if (ap > target + 5) return 0;
        if (ap < MjAtmo(p)) return 1;
        double remaining = target - ap;
        return MathUtil.Clamp(remaining / System.Math.Max(0.05 * target, 1000), 0.05, 1);
    }

    private GuidanceCommand StepClassic(in VehicleState s, PlanetModel planet, double dt)
    {
        Vec3 r = s.Position, v = s.Velocity;
        var frame = LocalFrame.At(r);
        Vec3 vSurf = v - planet.SurfaceVelocity(r);
        double alt = r.Length - planet.Radius;
        double q = 0.5 * planet.DensityAt(alt) * vSurf.LengthSquared;
        var el = OrbitMath.Elements(r, v, planet.Mu);
        double ap = el.ApoapsisRadius - planet.Radius;

        if (Phase == AscentPhase.Liftoff)
        {
            Events.Add(s.Time, Inv($"liftoff (classic path: turn from {MjTurnStartAltitude(planet) / 1000:0.0} km / {MjTurnStartVelocity(planet):0} m/s to {MjTurnEndAltitude(planet) / 1000:0.0} km, shape {MjShape:0.00})"));
            Phase = AscentPhase.VerticalClimb;
        }
        // stop the intermediate burn when the apoapsis reaches the target (the classic autopilot: mode = CoastToApoapsis)
        if (ap > Settings.TargetAltitude && Phase is AscentPhase.VerticalClimb or AscentPhase.GravityTurn)
        {
            Events.Add(s.Time, Inv($"MECO: apoapsis {ap / 1000:0.0} km reached, coasting to apoapsis"));
            Phase = AscentPhase.Coast;
            return GuidanceCommand.Point(v.Normalized());
        }
        double heading = MjHeading(frame, r, v, planet);
        double thr = System.Math.Min(ThrottleLimit(s, q, dt, planet), MjThrottleToRaiseApoapsis(planet, ap));
        thr = System.Math.Max(thr, System.Math.Max(Settings.MinThrottle, s.MinThrottle));

        if (Phase == AscentPhase.VerticalClimb)
        {
            bool vertical = alt < MjTurnStartAltitude(planet) || vSurf.Length < MjTurnStartVelocity(planet);
            if (!vertical)
            {
                Events.Add(s.Time, Inv($"gravity turn start at {alt / 1000:0.0} km, {vSurf.Length:0} m/s"));
                Phase = AscentPhase.GravityTurn;
            }
            else
            {
                Diag.PitchProgram = 90;
                Diag.PitchCommand = 90;
                Diag.AoA = vSurf.Length > 1 ? Vec3.Angle(frame.Up, vSurf) * MathUtil.Rad2Deg : 0;
                Diag.Status = Inv($"Vertical ascent: {alt / 1000:0.0}/{MjTurnStartAltitude(planet) / 1000:0.0} km, {vSurf.Length:0}/{MjTurnStartVelocity(planet):0} m/s");
                return Out(GuidanceCommand.Burn(frame.Up, thr) with { RollReference = frame.Direction(heading + 180, 0) });
            }
        }

        // real-scale planets: past the classic turn (or out of the dense air past max-Q) with the apoapsis still
        // short, the classic path would push horizontally and a low-thrust upper stage falls back - hand over to
        // the closed-loop insertion, as the classic autopilot does with PVG on real-scale planets
        if (Settings.Mode == AscentMode.Classic && Phase == AscentPhase.GravityTurn)
        {
            bool thinAir = Diag.MaxQSeen > 0 && q < 0.1 * Diag.MaxQSeen && alt > 0.35 * MjTurnEndAltitude(planet);
            if (alt >= MjTurnEndAltitude(planet) * 0.8 || thinAir)
            {
                Events.Add(s.Time, Inv($"classic path handed to closed-loop insertion at {alt / 1000:0.0} km (Ap {ap / 1000:0.0} km)"));
                Phase = AscentPhase.Insertion;
                return StepInsertion(s, planet, r, v, vSurf, frame, el, planet.Radius + Settings.TargetAltitude, q, dt);
            }
        }
        // gravity turn: pitch straight from the path, AoA limited, heading for the target plane
        double pitch = MjPitch(planet, alt);
        Vec3 desired = frame.Direction(heading, pitch);
        desired = MjLimitAoA(desired, vSurf, q);
        Diag.PitchProgram = pitch;
        Diag.PitchCommand = frame.PitchDeg(desired);
        Diag.Status = Inv($"Gravity turn: pitch {pitch:0.0} deg (cmd {Diag.PitchCommand:0.0}), heading {heading:0.0}, Ap {ap / 1000:0.0}/{Settings.TargetAltitude / 1000:0} km, q {q / 1000:0.0} kPa");
        return Out(GuidanceCommand.Burn(desired, thr) with { RollReference = frame.Up });
    }
}
