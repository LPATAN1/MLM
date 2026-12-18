using System;
using System.Globalization;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

public sealed class AscentSettings
{
    /// <summary>Target apoapsis altitude above mean radius (m).</summary>
    public double TargetAltitude { get; set; } = 120_000;

    /// <summary>Target inclination (deg). Values below the launch latitude give the minimum reachable.</summary>
    public double TargetInclination { get; set; } = 0;

    public bool Northbound { get; set; } = true;

    /// <summary>Vertical climb until this speed (m/s) before pitching over.</summary>
    public double TurnStartSpeed { get; set; } = 60;

    /// <summary>Altitude where the pitch program reaches horizontal (m). 0 = derived from the atmosphere.</summary>
    public double TurnEndAltitude { get; set; } = 0;

    /// <summary>Pitch program exponent: 0.4 aggressive .. 0.8 lofted.</summary>
    public double TurnShape { get; set; } = 0.55;

    /// <summary>Old pitch-program end angle, kept so existing config files load (unused).</summary>
    public double FinalPitch { get; set; } = 0;

    /// <summary>
    /// Share of the first stage's propellant kept for its own landing (0..0.8): ASCENT cuts the first stage (MECO)
    /// and separates when only this much is left, like a Falcon 9 keeping fuel for boostback and landing.
    /// </summary>
    public double BoosterReserve { get; set; } = 0;

    /// <summary>Propellant margin (share of the last stage) the ascent planner wants left in orbit.</summary>
    public double PlanMargin { get; set; } = 0.05;

    /// <summary>the classic autopilot's classic ascent (default) or KittenJeb's closed-loop guidance.</summary>
    public AscentMode Mode { get; set; } = AscentMode.Classic;

    /// <summary>the classic autopilot "automatic altitude turn": start/end from the atmosphere height (5 % / 85 %), start speed 98.9 m/s.</summary>
    public bool MjAutoPath { get; set; } = true;
    public double MjTurnStartAltitude { get; set; } = 500;
    public double MjTurnStartVelocity { get; set; } = 50;
    public double MjTurnEndAltitude { get; set; } = 60_000;
    /// <summary>the classic autopilot turnShapeExponent (default 0.4).</summary>
    public double MjTurnShapeExponent { get; set; } = 0.4;
    /// <summary>the classic autopilot turnEndAngle (default 0).</summary>
    public double MjTurnEndAngle { get; set; } = 0;

    /// <summary>Balanced (default), Lofted (steeper: leaves the dense air sooner) or Shallow.</summary>
    public AscentProfile Profile { get; set; } = AscentProfile.Auto;

    /// <summary>Flight-path angle (deg above the horizon) the gravity turn reaches at the turn-end altitude.</summary>
    public double TurnEndAngle { get; set; } = 20;

    /// <summary>
    /// Aerodynamic load limit q*alpha (kPa*deg): the angle of attack allowed is QAlpha / q, never below MaxAoA.
    /// Real launchers keep q*alpha to a few tens of kPa*deg through max-Q.
    /// </summary>
    public double QAlpha { get; set; } = 60;

    /// <summary>Maximum dynamic pressure (Pa); throttle is reduced to respect it. 0 = off.</summary>
    public double MaxQ { get; set; } = 30_000;

    /// <summary>Maximum angle of attack while dynamic pressure is significant (deg).</summary>
    public double MaxAoA { get; set; } = 5;

    public double MinThrottle { get; set; } = 0.0;
    public double MaxThrottle { get; set; } = 1.0;

    /// <summary>Limit acceleration (in g). 0 = off.</summary>
    public double MaxAccelG { get; set; } = 0;

    public bool AutoStage { get; set; } = true;
    public bool AutoCircularize { get; set; } = true;

    /// <summary>Keep burning prograde while in the atmosphere if drag drops the apoapsis by more than this (m).</summary>
    public double ApoapsisHoldTolerance { get; set; } = 500;

    public AscentSettings Clone() => (AscentSettings)MemberwiseClone();
}

public enum AscentProfile
{
    Balanced,
    Lofted,
    Shallow,
    /// <summary>Lofted when the vehicle's drag per mass is high (wide / cluttered in KSA's drag model), else Balanced.</summary>
    Auto,
}

public enum AscentPhase
{
    Idle,
    Liftoff,
    VerticalClimb,
    GravityTurn,
    Insertion,
    Coast,
    Circularize,
    Done,
    Aborted,
}

public struct AscentDiagnostics
{
    public string Status;
    public double Heading;
    public double PitchProgram;
    public double PitchCommand;
    public double AoA;
    public double DynamicPressure;
    public double MaxQSeen;
    public double Apoapsis;
    public double Periapsis;
    public double TimeToApoapsis;
    /// <summary>Orbital period (s), NaN when not bound.</summary>
    public double Period;
    public double CircularizeDv;
}

/// <summary>
/// Launch guidance as flown by real launchers:
/// 1. vertical rise until the turn-start speed;
/// 2. atmospheric gravity turn: the vehicle flies close to its air-relative velocity (small angle of attack, so it
///    stays aerodynamically stable), steering the flight-path angle onto a reference profile that goes from 90 deg
///    to <see cref="AscentSettings.TurnEndAngle"/> at the turn-end altitude. The angle of attack is only ever used to
///    pull the path towards that profile, limited by q*alpha - never to chase a velocity vector that is falling over
///    (that runaway laid a low-thrust booster flat at 5 km);
/// 3. closed-loop insertion once the air is thin: the pitch that makes the altitude reach the target exactly when
///    the horizontal speed reaches orbital speed (vertical speed brought linearly to zero over the time-to-go),
///    i.e. direct injection into the target orbit, as a second stage flies it. Staging gaps are flown through.
/// Max-Q throttling and the g limit apply throughout. Without auto-circularisation the engines cut when the
/// apoapsis reaches the target and the vehicle coasts (the classic autopilot classic).
/// </summary>
public sealed partial class AscentGuidance
{
    public AscentSettings Settings { get; set; }
    public AscentPhase Phase { get; private set; } = AscentPhase.Idle;
    public EventLog Events { get; } = new();
    public AscentDiagnostics Diag;

    private double _throttleQ = 1;
    private double _launchAzimuth;
    private double _lastTime = double.NaN;
    private double _turnStartAlt;
    private bool _circBurning;
    private double _circPrevErr = double.NaN, _circPrevT = double.NegativeInfinity, _circStartT = double.NegativeInfinity;
    private Vec3 _lastDir;

    public AscentGuidance(AscentSettings? settings = null)
    {
        Settings = settings ?? new AscentSettings();
    }

    public bool IsActive => Phase is not (AscentPhase.Idle or AscentPhase.Done or AscentPhase.Aborted);

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    public void Start(in VehicleState s, PlanetModel planet)
    {
        var (lat, _) = Geo.LatLonFromDirection(s.Position);
        double rTarget = planet.Radius + Settings.TargetAltitude;
        double vOrbit = OrbitMath.CircularSpeed(planet.Mu, rTarget);
        double vEq = planet.RotationRate * planet.Radius;
        _launchAzimuth = OrbitMath.LaunchAzimuth(lat, Settings.TargetInclination, vOrbit, vEq, Settings.Northbound);
        TargetPlaneNormal = default;
        Meet = null;
        MeetFullM = MeetEndM = double.NaN;
        MeetThrottle = 1;
        _throttleQ = 1;
        _lastTime = s.Time;
        _circBurning = false;
        _circPrevErr = double.NaN;
        _lastDir = s.ThrustAxis;
        Diag = default;
        _autoProfile = s.BallisticPrior > 3e-4 ? AscentProfile.Lofted : AscentProfile.Balanced;
        if (Settings.Profile == AscentProfile.Auto)
            Events.Add(s.Time, Inv($"profile Auto -> {_autoProfile} (drag/mass {s.BallisticPrior * 1e4:0.0}e-4 m2/kg)"));
        Events.Add(s.Time, Inv($"ASCENT engaged: target {Settings.TargetAltitude / 1000:0.0} km, inclination {Settings.TargetInclination:0.0} deg, azimuth {_launchAzimuth:0.0} deg from latitude {lat:0.00}"));
        double alt = s.Position.Length - planet.Radius;
        Vec3 vSurf = s.Velocity - planet.SurfaceVelocity(s.Position);
        double q = 0.5 * planet.DensityAt(alt) * vSurf.LengthSquared;
        double turnEnd = TurnEnd(planet);
        if (s.Contact || vSurf.Length < 5)
        {
            Phase = AscentPhase.Liftoff;
        }
        else if (alt < turnEnd && (q > 2000 || alt < 0.3 * turnEnd))
        {
            // engaged in flight low in the atmosphere: continue the turn from the present flight-path angle
            double gammaNow = LocalFrame.At(s.Position).PitchDeg(vSurf);
            var (shape, end) = Profile();
            double fr = System.Math.Pow(MathUtil.Clamp01((90 - gammaNow) / System.Math.Max(90 - end, 1)), 1 / MathUtil.Clamp(shape, 0.2, 1.5));
            fr = MathUtil.Clamp(fr, 0, 0.98);
            _turnStartAlt = System.Math.Min((alt - fr * turnEnd) / (1 - fr), alt);
            Phase = AscentPhase.GravityTurn;
        }
        else
        {
            Phase = AscentPhase.Insertion;
        }
    }

    public void Abort(double time)
    {
        if (Phase != AscentPhase.Aborted) Events.Add(time, "ASCENT aborted");
        Phase = AscentPhase.Aborted;
    }

    public double LaunchAzimuth => _launchAzimuth;

    private double TurnEnd(PlanetModel planet) => Settings.TurnEndAltitude > 0
        ? Settings.TurnEndAltitude
        : (planet.HasAtmosphere ? planet.AtmosphereHeight * 0.55 : System.Math.Max(Settings.TargetAltitude * 0.3, 5000));

    /// <summary>Profile presets: shape and end angle of the flight-path reference.</summary>
    private AscentProfile _autoProfile = AscentProfile.Balanced;

    /// <summary>The profile flown: Auto resolves at start from the drag per mass (simulated: CdA/m above ~3e-4
    /// m2/kg - a 600 t rocket with KSA drag area ~250 m2 - fails Balanced but reaches orbit Lofted).</summary>
    public AscentProfile EffectiveProfile => Settings.Profile == AscentProfile.Auto ? _autoProfile : Settings.Profile;

    private (double shape, double end) Profile() => EffectiveProfile switch
    {
        AscentProfile.Lofted => (System.Math.Max(Settings.TurnShape, 0.8), System.Math.Max(Settings.TurnEndAngle, 30)),
        AscentProfile.Shallow => (System.Math.Min(Settings.TurnShape, 0.45), System.Math.Min(Settings.TurnEndAngle, 12)),
        _ => (Settings.TurnShape, Settings.TurnEndAngle),
    };

    private double GammaRef(double frac)
    {
        var (shape, end) = Profile();
        return 90 - (90 - MathUtil.Clamp(end, 0, 60)) * System.Math.Pow(MathUtil.Clamp01(frac), MathUtil.Clamp(shape, 0.2, 1.5));
    }

    /// <summary>Low thrust-to-weight rockets start the turn later: gravity bends their path over much faster.</summary>
    private double TurnStartSpeed(in VehicleState s, PlanetModel planet)
    {
        double twr = s.Mass > 0 ? s.MaxThrust / (s.Mass * planet.Gravity(s.Position).Length) : 2;
        double extra = twr < 1.6 ? (1.6 - twr) * 150 : 0;
        return Settings.TurnStartSpeed + MathUtil.Clamp(extra, 0, 90);
    }

    /// <summary>
    /// Stage hand-over: the upper stage continues the flight exactly where the lower one was (same turn, same
    /// max-Q memory), instead of restarting the pitch program.
    /// </summary>
    public void ContinueFrom(AscentGuidance other)
    {
        if (other == null) return;
        _launchAzimuth = other._launchAzimuth;
        TargetPlaneNormal = other.TargetPlaneNormal;
        _turnStartAlt = other._turnStartAlt;
        Diag.MaxQSeen = System.Math.Max(Diag.MaxQSeen, other.Diag.MaxQSeen);
        _throttleQ = other._throttleQ;
        if (other.Phase is AscentPhase.GravityTurn or AscentPhase.Insertion or AscentPhase.Coast or AscentPhase.Circularize)
            Phase = other.Phase;
        Events.Add(_lastTime, Inv($"continuing {Phase} from the previous stage"));
    }

    /// <summary>Largest angle of attack the air allows at dynamic pressure q (Pa).</summary>
    private double AoALimitDeg(double q)
    {
        double floor = System.Math.Max(Settings.MaxAoA, 0.5);
        if (q < 300) return 90;
        return MathUtil.Clamp(Settings.QAlpha / (q / 1000.0), floor, 90);
    }

    public GuidanceCommand Step(in VehicleState s, PlanetModel planet)
    {
        double dt = double.IsFinite(_lastTime) ? System.Math.Max(s.Time - _lastTime, 0) : 0;
        _lastTime = s.Time;

        Vec3 r = s.Position, v = s.Velocity;
        var frame = LocalFrame.At(r);
        Vec3 vSurf = v - planet.SurfaceVelocity(r);
        double alt = r.Length - planet.Radius;
        double rho = planet.DensityAt(alt);
        double q = 0.5 * rho * vSurf.LengthSquared;
        var el = OrbitMath.Elements(r, v, planet.Mu);
        double ap = el.ApoapsisRadius - planet.Radius;
        double pe = el.PeriapsisRadius - planet.Radius;
        double rTarget = planet.Radius + Settings.TargetAltitude;
        Diag.DynamicPressure = q;
        Diag.MaxQSeen = System.Math.Max(Diag.MaxQSeen, q);
        Diag.Apoapsis = ap;
        Diag.Periapsis = pe;
        Diag.Heading = _launchAzimuth;
        Diag.TimeToApoapsis = el.IsBound ? OrbitMath.TimeToApoapsis(r, v, planet.Mu) : double.NaN;
        Diag.Period = el.IsBound ? el.Period : double.NaN;
        double turnEnd = TurnEnd(planet);

        if (Settings.Mode != AscentMode.KittenJeb && Phase is AscentPhase.Liftoff or AscentPhase.VerticalClimb or AscentPhase.GravityTurn
            || Settings.Mode == AscentMode.ClassicPure && Phase == AscentPhase.Insertion)
        {
            if (Phase == AscentPhase.Insertion) Phase = AscentPhase.GravityTurn;
            return StepClassic(s, planet, dt);
        }

        switch (Phase)
        {
            case AscentPhase.Liftoff:
            {
                Events.Add(s.Time, "liftoff: vertical climb");
                Phase = AscentPhase.VerticalClimb;
                goto case AscentPhase.VerticalClimb;
            }
            case AscentPhase.VerticalClimb:
            {
                if (vSurf.Length >= TurnStartSpeed(s, planet) && alt > 50)
                {
                    Events.Add(s.Time, Inv($"pitch program start at {vSurf.Length:0} m/s, {alt:0} m"));
                    _turnStartAlt = alt;
                    Phase = AscentPhase.GravityTurn;
                }
                Diag.PitchProgram = 90;
                Diag.PitchCommand = 90;
                Diag.AoA = 0;
                Diag.Status = Inv($"Vertical climb: {vSurf.Length:0}/{TurnStartSpeed(s, planet):0} m/s");
                return Out(GuidanceCommand.Burn(frame.Up, ThrottleLimit(s, q, dt, planet)) with { RollReference = frame.Direction(_launchAzimuth + 180, 0) });
            }
            case AscentPhase.GravityTurn:
            {
                if (!Settings.AutoCircularize && ap >= Settings.TargetAltitude)
                {
                    Events.Add(s.Time, Inv($"MECO: apoapsis {ap / 1000:0.0} km reached, coasting"));
                    Phase = AscentPhase.Coast;
                    goto case AscentPhase.Coast;
                }
                // thin air, or the turn is over: hand over to the closed-loop insertion guidance
                bool pastMaxQ = Diag.MaxQSeen > 0 && q < 0.25 * Diag.MaxQSeen;
                if (alt >= turnEnd || (pastMaxQ && q < 2500 && alt > 0.35 * turnEnd) || (planet.HasAtmosphere && alt > planet.AtmosphereHeight * 0.7))
                {
                    Events.Add(s.Time, Inv($"gravity turn done at {alt / 1000:0.0} km (q {q / 1000:0.0} kPa): closed-loop insertion"));
                    Phase = AscentPhase.Insertion;
                    goto case AscentPhase.Insertion;
                }

                double frac = MathUtil.Clamp01((alt - _turnStartAlt) / System.Math.Max(turnEnd - _turnStartAlt, 1000));
                double gammaEnd = MathUtil.Clamp(Settings.TurnEndAngle, 0, 60);
                double gammaRef = GammaRef(frac);
                double heading = HeadingNow(frame, r, v, planet, el, vSurf);
                double gamma = vSurf.Length > 1 ? frame.PitchDeg(vSurf) : 90;
                // steer the path onto the profile: command = reference plus a lead on the error (never simply "follow
                // the velocity down"), limited to the angle of attack the air allows around the air-relative velocity
                double pitchCmd = gammaRef + 2.0 * (gammaRef - gamma);
                double lim = AoALimitDeg(q);
                if (vSurf.Length > 30) pitchCmd = MathUtil.Clamp(pitchCmd, gamma - lim, gamma + lim);
                pitchCmd = MathUtil.Clamp(pitchCmd, -5, 90);
                Vec3 desired = frame.Direction(heading, pitchCmd);
                if (vSurf.Length > 30 && q > 300) desired = MathUtil.LimitAngle(desired, vSurf.Normalized(), lim * MathUtil.Deg2Rad);
                Diag.PitchProgram = gammaRef;
                Diag.PitchCommand = frame.PitchDeg(desired);
                Diag.AoA = vSurf.Length > 1 ? Vec3.Angle(desired, vSurf) * MathUtil.Rad2Deg : 0;
                double thr = ThrottleLimit(s, q, dt, planet);
                Diag.Status = Inv($"Gravity turn: path {gamma:0.0} -> {gammaRef:0.0} deg, AoA {Diag.AoA:0.0} (max {lim:0.0}), Ap {ap / 1000:0.0} km, q {q / 1000:0.0} kPa");
                return Out(GuidanceCommand.Burn(desired, System.Math.Max(thr, Settings.MinThrottle)) with { RollReference = frame.Up });
            }
            case AscentPhase.Insertion:
                return StepInsertion(s, planet, r, v, vSurf, frame, el, rTarget, q, dt);
            case AscentPhase.Coast:
            {
                Vec3 pro = v.Normalized();
                bool inAtmo = planet.HasAtmosphere && alt < planet.AtmosphereHeight;
                if (inAtmo && ap < Settings.TargetAltitude - Settings.ApoapsisHoldTolerance)
                {
                    Diag.Status = Inv($"Coast: topping up apoapsis ({ap / 1000:0.0} km)");
                    return Out(GuidanceCommand.Burn(pro, 0.2));
                }
                if (!inAtmo || (alt > planet.AtmosphereHeight * 0.9))
                {
                    if (Settings.AutoCircularize)
                    {
                        Events.Add(s.Time, "out of the atmosphere: circularisation armed");
                        Phase = AscentPhase.Circularize;
                    }
                    else
                    {
                        Events.Add(s.Time, "ASCENT complete (circularisation disabled)");
                        Phase = AscentPhase.Done;
                    }
                }
                Diag.Status = Inv($"Coast to apoapsis: {Diag.TimeToApoapsis:0} s");
                return Out(GuidanceCommand.Point(pro));
            }
            case AscentPhase.Circularize:
                return StepCircularize(s, planet, r, v, el, rTarget);
            default:
                return GuidanceCommand.Idle;
        }
    }

    private GuidanceCommand Out(GuidanceCommand c)
    {
        if (c.HoldAttitude && c.Direction.LengthSquared > 0.5) _lastDir = c.Direction;
        return c;
    }

    /// <summary>
    /// Closed-loop insertion: pitch so that the vertical speed falls linearly to zero over the time-to-go while
    /// the altitude climbs to the target, the time-to-go being the burn time to orbital speed at the target.
    /// </summary>
    private GuidanceCommand StepInsertion(in VehicleState s, PlanetModel planet, Vec3 r, Vec3 v, Vec3 vSurf, LocalFrame frame,
        in OrbitalElements el, double rTarget, double q, double dt)
    {
        double ap = el.ApoapsisRadius - planet.Radius;
        double pe = el.PeriapsisRadius - planet.Radius;
        Vec3 up = frame.Up;
        double vz = Vec3.Dot(v, up);
        double vh = v.RejectFrom(up).Length;
        double heading = HeadingNow(frame, r, v, planet, el, vSurf);
        Vec3 horiz = frame.Direction(heading, 0);

        if (!Settings.AutoCircularize && ap >= Settings.TargetAltitude)
        {
            Events.Add(s.Time, Inv($"MECO: apoapsis {ap / 1000:0.0} km reached, coasting"));
            Phase = AscentPhase.Coast;
            return Out(GuidanceCommand.Point(v.Normalized()));
        }

        double atmoTop = planet.HasAtmosphere ? planet.AtmosphereHeight : 0;
        double vCircHere = OrbitMath.CircularSpeed(planet.Mu, r.Length);
        // tight: e 0.0015 / 0.002 let it stop anywhere from 243 to 269 km periapsis, a different orbit each flight - the
        // tanker meeting needs the same insertion every time (10-22: 7.5 and 16.4 km off on the same plan)
        bool orbit = el.IsBound && pe > atmoTop + 1000 &&
                     (pe >= System.Math.Min(Settings.TargetAltitude, ap) * 0.995 || el.Eccentricity < 0.0001);
        if (orbit)
        {
            Events.Add(s.Time, Inv($"ORBIT: Ap {ap / 1000:0.0} km, Pe {pe / 1000:0.0} km, e {el.Eccentricity:0.0000}"));
            Phase = AscentPhase.Done;
            return GuidanceCommand.Point(v.Normalized());
        }

        double aMax = s.MaxAccel;
        // Apoapsis at the target: when the engines can circularise there, cut now and coast (burn-coast-burn, as a
        // high-thrust stage flies it); low-thrust stages keep burning straight into orbit (direct insertion).
        if (Settings.AutoCircularize && aMax > 0.05 && ap >= Settings.TargetAltitude - Settings.ApoapsisHoldTolerance && el.IsBound)
        {
            double rAp = el.ApoapsisRadius;
            double dvCirc = System.Math.Max(OrbitMath.CircularSpeed(planet.Mu, rAp) - OrbitMath.VisViva(planet.Mu, rAp, el.SemiMajorAxis), 0);
            double tb = ManeuverLogic.BurnTime(dvCirc, s);
            double tAp = Diag.TimeToApoapsis;
            // only when the stage now burning can do the whole circularisation (a booster would stage mid-burn)
            bool stageCanDoIt = s.DeltaVLeft >= dvCirc * 1.1 + 50;
            // the apoapsis AHEAD: right at it the time to it flips to a whole period (3188 s) - that cut the engines with
            // 1900 m/s still to go, the ship turned 15 deg and relit in Circularize 5 s later (10-22 06:21 flight)
            bool apAhead = tAp < 0.5 * el.Period;
            if (stageCanDoIt && apAhead && double.IsFinite(tb) && double.IsFinite(tAp) && tb < 0.4 * tAp)
            {
                Events.Add(s.Time, Inv($"MECO: apoapsis {ap / 1000:0.0} km, circularisation {dvCirc:0} m/s ({tb:0} s) at apoapsis in {tAp:0} s"));
                Phase = AscentPhase.Coast;
                return Out(GuidanceCommand.Point(v.Normalized()));
            }
        }
        if (!(aMax > 0.05))
        {
            // staging gap: hold the attitude, engines commanded on so the next stage lights
            Diag.Status = "Insertion: waiting for thrust (staging)";
            return GuidanceCommand.Burn(_lastDir.LengthSquared > 0.5 ? _lastDir : v.Normalized(), 1) with { RollReference = up };
        }

        // horizontal speed needed at the target altitude (angular momentum kept: v_h * r = const)
        double vCircT = OrbitMath.CircularSpeed(planet.Mu, rTarget);
        double vhAtTarget = vh * r.Length / rTarget;
        double dvh = System.Math.Max(vCircT - vhAtTarget, 0);
        double tGo = ManeuverLogic.BurnTime(dvh, s);
        if (!double.IsFinite(tGo)) tGo = dvh / aMax;
        tGo = System.Math.Max(tGo, 3);
        double dh = rTarget - r.Length;
        double gEff = planet.Mu / r.LengthSquared - vh * vh / r.Length;
        // never climb faster than a coast would carry the vehicle to the target altitude (no apoapsis overshoot)
        double vzBall = gEff > 0 ? System.Math.Sqrt(2 * gEff * System.Math.Max(dh, 0)) : 3000;
        double vzRef = MathUtil.Clamp(System.Math.Min(2 * dh / tGo, vzBall), -150, 3000);
        double tau = MathUtil.Clamp(tGo / 4, 4, 40);
        double azCmd = (vzRef - vz) / tau;
        double thrustAcc = aMax * System.Math.Min(1, Settings.MaxThrottle);
        double sinT = MathUtil.Clamp((azCmd + gEff) / thrustAcc, -0.35, 0.82);
        double pitch = System.Math.Asin(sinT) * MathUtil.Rad2Deg;
        Vec3 desired = (horiz * System.Math.Cos(pitch * MathUtil.Deg2Rad) + up * sinT).Normalized();
        double lim = AoALimitDeg(q);
        if (q > 300 && vSurf.Length > 30) desired = MathUtil.LimitAngle(desired, vSurf.Normalized(), lim * MathUtil.Deg2Rad);

        // throttle: full, eased at the very end so the orbit is not overshot
        double thr = ThrottleLimit(s, q, dt, planet);
        double dvLeft = System.Math.Max(vCircHere - vh, 0);
        if (Meet != null) thr = System.Math.Min(thr, MeetLimit(s, r, v));
        if (dvLeft < aMax * 2) thr = System.Math.Min(thr, MathUtil.Clamp(dvLeft / (aMax * 2), 0.05, 1));
        Diag.PitchProgram = pitch;
        Diag.PitchCommand = frame.PitchDeg(desired);
        Diag.AoA = vSurf.Length > 1 ? Vec3.Angle(desired, vSurf) * MathUtil.Rad2Deg : 0;
        Diag.CircularizeDv = dvh;
        Diag.Status = Inv($"Insertion: pitch {Diag.PitchCommand:0.0} deg, vz {vz:0}/{vzRef:0} m/s, {dvh:0} m/s to orbit in {tGo:0} s, Ap {ap / 1000:0.0} km");
        return Out(GuidanceCommand.Burn(desired, System.Math.Max(thr, Settings.MinThrottle)) with { RollReference = up });
    }

    /// <summary>
    /// Circularisation centred on the apoapsis. At the apoapsis the required delta-v is purely horizontal,
    /// so the burn thrusts along the in-plane horizontal prograde direction with a small radial term that
    /// drives the vertical speed to zero, and stops when the periapsis reaches the apoapsis (or the target).
    /// </summary>
    private GuidanceCommand StepCircularize(in VehicleState s, PlanetModel planet, Vec3 r, Vec3 v, in OrbitalElements el, double rTarget)
    {
        Vec3 up = r.Normalized();
        Vec3 h = Vec3.Cross(r, v);
        Vec3 horizontal = Vec3.Cross(h, r).Normalized();
        double vr = Vec3.Dot(v, up);
        double vh = Vec3.Dot(v, horizontal);
        double rAp = el.IsBound ? el.ApoapsisRadius : r.Length;
        double vCircAp = OrbitMath.CircularSpeed(planet.Mu, rAp);
        double vAp = el.IsBound ? OrbitMath.VisViva(planet.Mu, rAp, el.SemiMajorAxis) : vh;
        double dvNeeded = System.Math.Max(vCircAp - vAp, 0);
        double aMax = System.Math.Max(s.MaxAccel, 1e-3);
        double burnTime = ManeuverLogic.BurnTime(dvNeeded, s);
        if (!double.IsFinite(burnTime)) burnTime = dvNeeded / aMax;
        Diag.CircularizeDv = dvNeeded;
        double tAp = Diag.TimeToApoapsis;
        double pe = el.PeriapsisRadius - planet.Radius;
        double ap = el.ApoapsisRadius - planet.Radius;

        double atmoTop = planet.HasAtmosphere ? planet.AtmosphereHeight : 0;
        bool done = (pe >= System.Math.Min(ap, Settings.TargetAltitude) * 0.995 && pe > 0)
                    || (el.Eccentricity < 0.0001 && pe > 0)
                    || (_circBurning && pe > atmoTop + 1000 && vh >= OrbitMath.CircularSpeed(planet.Mu, r.Length) - 0.5);
        if (done)
        {
            _circBurning = false;
            _circPrevErr = double.NaN;
        _circPrevErr = double.NaN;
            Events.Add(s.Time, Inv($"ORBIT: Ap {ap / 1000:0.0} km, Pe {pe / 1000:0.0} km, e {el.Eccentricity:0.0000}"));
            Phase = AscentPhase.Done;
            return GuidanceCommand.Point(v.Normalized());
        }

        // Plane trim: a normal component changes the inclination by di = dv_n cos(u) / v, where u is the
        // argument of latitude. Spread the correction over the remaining circularisation burn.
        Vec3 nHat = h.Normalized();
        double normalTerm = 0;
        double incErr = Settings.TargetInclination * MathUtil.Deg2Rad - el.Inclination;
        var (latNow, _) = Geo.LatLonFromDirection(r);
        bool reachable = Settings.TargetInclination >= System.Math.Abs(latNow) - 0.5;
        Vec3 node = Vec3.Cross(Vec3.UnitZ, nHat);
        if (HasTargetPlane)
        {
            // straight onto the target plane: the out-of-plane speed (and the distance from it) nulled along the burn
            nHat = TargetPlaneNormal;
            normalTerm = MathUtil.Clamp(PlaneSpeedError(r, v) / System.Math.Max(dvNeeded, 100), -0.3, 0.3);
        }
        else if (reachable && System.Math.Abs(incErr) > 0.0005 && node.LengthSquared > 1e-12)
        {
            node = node.Normalized();
            double cosU = Vec3.Dot(node, up);
            if (System.Math.Abs(cosU) > 0.3)
            {
                double dvN = incErr * v.Length / cosU;
                double budget = System.Math.Max(dvNeeded, 30);
                // +n raises inclination when cos(u) > 0 in this convention: normal thrust tilts h towards the node.
                normalTerm = MathUtil.Clamp(dvN / budget, -0.3, 0.3);
            }
        }
        Vec3 dir = (horizontal + up * MathUtil.Clamp(-vr / 40.0, -0.35, 0.35) + nHat * normalTerm).Normalized();
        // Already past the apoapsis (descending towards a periapsis below the ground): burn now. The "just passed it"
        // window (Period - burn/2) is only ~20 s wide; a time-warp step jumped it right after MECO and the ship waited
        // a whole (sub-orbital) period for the next apoapsis while it fell back in (17:29 flight, lost).
        bool pastApoapsis = el.IsBound && vr < 0 && tAp > 0.5 * el.Period;
        bool start = _circBurning || !el.IsBound || !double.IsFinite(tAp) || tAp <= burnTime * 0.5 || tAp > el.Period - burnTime * 0.5 || pastApoapsis;
        if (!start)
        {
            Diag.Status = Inv($"Circularise in {tAp - burnTime * 0.5:0} s ({dvNeeded:0} m/s)");
            return GuidanceCommand.Point(dir);
        }

        double err = Vec3.Angle(s.ThrustAxis, dir) * MathUtil.Rad2Deg;
        if (!_circBurning)
        {
            // light up only once the ship points where it should and has stopped turning: lit 10 deg off, full
            // thrust swung it through at ~10 deg/s and back (2026-10-07: the pilot saw it sway at orbit insertion).
            // A ship already falling back cannot wait as long.
            double rate = double.IsNaN(_circPrevErr) || s.Time <= _circPrevT ? double.PositiveInfinity
                : System.Math.Abs(_circPrevErr - err) / (s.Time - _circPrevT);
            if (s.Time - _circPrevT > 0.2) { _circPrevErr = err; _circPrevT = s.Time; }
            bool urgent = !el.IsBound || pastApoapsis;
            if (err > (urgent ? 8 : 3) || (!urgent && rate > 1.0))
            {
                Diag.Status = Inv($"Circularise: turning ({err:0.0} deg)");
                return GuidanceCommand.Point(dir);
            }
            _circStartT = s.Time;
        }
        _circBurning = true;
        double remainingRaw = OrbitMath.CircularSpeed(planet.Mu, r.Length) - vh;
        double remaining = System.Math.Max(remainingRaw, 0.5);
        // never under the engines' floor; it burns on at the floor down to the last 0.1 s of it (1 s left 2.5 m/s, a
        // 261 km periapsis under a 269 km tanker, 10-22)
        double floor = System.Math.Max(0.05, s.MinThrottle);
        if (pe > atmoTop + 1000 && remainingRaw < aMax * floor * 0.1)
        {
            _circBurning = false;
            _circPrevErr = double.NaN;
            Events.Add(s.Time, Inv($"ORBIT: Ap {ap / 1000:0.0} km, Pe {pe / 1000:0.0} km, e {el.Eccentricity:0.0000} (cut at the engines' floor, {remainingRaw:0.00} m/s left)"));
            Phase = AscentPhase.Done;
            return GuidanceCommand.Point(v.Normalized());
        }
        double thr = MathUtil.Clamp(remaining / (aMax * 2), floor, Settings.MaxThrottle);
        // the throttle comes up over 4 s (no kick on the gimbals at ignition)
        thr *= MathUtil.Clamp(0.25 + 0.75 * (s.Time - _circStartT) / 4.0, 0.25, 1.0);
        Diag.Status = Inv($"Circularising: Pe {pe / 1000:0.0} km, {remaining:0} m/s to go");
        return GuidanceCommand.Burn(dir, thr);
    }

    /// <summary>
    /// Heading that steers the orbital plane towards the target inclination: the launch azimuth near the
    /// ground, then a feedback on the current inclination so the plane is corrected continuously.
    /// </summary>
    /// <summary>A target's orbital plane (unit normal, CCI; zero: none): above 1200 m/s the ascent steers into that plane
    /// itself instead of an inclination - a rendezvous launch reaches the tanker's plane whatever the window, the asked
    /// inclination or the measured node shift (10-22: 0.5 deg of plane, 189 m/s off the tanker on a learnt offset).</summary>
    public Vec3 TargetPlaneNormal { get; set; }

    private bool HasTargetPlane => TargetPlaneNormal.LengthSquared > 0.5;

    /// <summary>Out-of-plane speed to aim for: the distance from the target plane closed over ~60 s (m/s).</summary>
    private double PlaneSpeedError(Vec3 r, Vec3 v)
    {
        double z = Vec3.Dot(r, TargetPlaneNormal);
        double vn = Vec3.Dot(v, TargetPlaneNormal);
        return MathUtil.Clamp(-z / 60.0, -200, 200) - vn;
    }

    private double HeadingNow(in LocalFrame frame, Vec3 r, Vec3 v, PlanetModel planet, in OrbitalElements el, Vec3 vSurf = default)
    {
        Vec3 vh = v.RejectFrom(frame.Up);
        if (vh.Length < 300) return _launchAzimuth;
        // low in the atmosphere turn in the air-relative plane (no sideslip) until inertial speed dominates
        Vec3 vsh = vSurf.RejectFrom(frame.Up);
        if (vsh.Length > 50 && vh.Length < 1200)
        {
            double hs = frame.HeadingDeg(vsh);
            double d = ((_launchAzimuth - hs + 540) % 360) - 180;
            return hs + MathUtil.Clamp(d, -3, 3);
        }
        if (HasTargetPlane)
        {
            // along the target plane's horizontal (the way the ship goes), yawed to null the out-of-plane speed and the
            // distance from the plane together
            Vec3 along = Vec3.Cross(TargetPlaneNormal, frame.Up).Normalized();
            if (Vec3.Dot(along, vh) < 0) along = -along;
            double k = MathUtil.Clamp(PlaneSpeedError(r, v) / 400.0, -0.3, 0.3);
            return frame.HeadingDeg(along + TargetPlaneNormal * k);
        }
        double currentHeading = frame.HeadingDeg(vh);
        double currentInc = el.Inclination * MathUtil.Rad2Deg;
        double err = Settings.TargetInclination - currentInc;
        // Moving north increases inclination when heading north-east (ascending), opposite when descending.
        double sign = Vec3.Dot(vh, frame.North) >= 0 ? -1 : 1;
        double correction = MathUtil.Clamp(err * 2.0, -10, 10) * sign;
        if (Settings.TargetInclination <= System.Math.Abs(Geo.LatLonFromDirection(frame.Up).latDeg) + 0.1) correction = 0;
        return currentHeading + correction;
    }

    private double ThrottleLimit(in VehicleState s, double q, double dt, PlanetModel planet)
    {
        double thr = Settings.MaxThrottle;
        if (Settings.MaxQ > 0 && q > 0)
        {
            double target = q > Settings.MaxQ ? _throttleQ * Settings.MaxQ / q : System.Math.Min(1, _throttleQ + 0.5 * dt);
            _throttleQ = MathUtil.Clamp(dt > 0 ? MathUtil.LowPass(_throttleQ, target, dt, 0.5) : target, 0.05, 1);
            thr = System.Math.Min(thr, _throttleQ);
        }
        if (Settings.MaxAccelG > 0 && s.MaxAccel > 0)
        {
            thr = System.Math.Min(thr, Settings.MaxAccelG * MathUtil.G0 / s.MaxAccel);
        }
        return MathUtil.Clamp(thr, System.Math.Max(Settings.MinThrottle, s.MinThrottle), 1);
    }
}
