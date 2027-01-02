using System;
using System.Globalization;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

public sealed class ManeuverSettings
{
    /// <summary>Stop when the remaining delta-v drops below this (m/s).</summary>
    public double Tolerance { get; set; } = 0.1;

    /// <summary>Only burn when pointing within this angle of the burn vector (deg).</summary>
    public double AlignTolerance { get; set; } = 3.0;

    /// <summary>Seconds of burn over which the throttle is feathered at the end.</summary>
    public double TaperTime { get; set; } = 1.5;

    public double MaxThrottle { get; set; } = 1.0;

    /// <summary>The engines' lowest thrust (fraction of full) the burn uses; the vehicle's own floor if higher.</summary>
    public double EngineFloor { get; set; } = 0.05;

    /// <summary>When what is left takes less than this at the floor (s), the engines stop and the RCS trims the rest
    /// (when the vehicle has RCS): no more engine flicker on the last few cm/s.</summary>
    public double RcsTailSeconds { get; set; } = 1.0;

    /// <summary>The longest RCS trim (s) before the burn is called done with what is left.</summary>
    public double RcsTrimMaxSeconds { get; set; } = 60;

    /// <summary>Remove the maneuver node when the burn completes.</summary>
    public bool RemoveNodeWhenDone { get; set; } = true;

    /// <summary>Warp towards the burn automatically (host decides how).</summary>
    public bool AutoWarp { get; set; } = false;

    public ManeuverSettings Clone() => (ManeuverSettings)MemberwiseClone();
}

public enum ManeuverState
{
    Idle,
    Orienting,
    Waiting,
    Burning,
    Done,
}

/// <summary>
/// Executes one impulsive maneuver: orient along the remaining delta-v, ignite so the burn is centred on
/// the node, feather the throttle and cut precisely when the remaining delta-v reverses.
/// </summary>
public sealed class ManeuverLogic
{
    public ManeuverSettings Settings { get; set; } = new();
    public ManeuverState State { get; private set; } = ManeuverState.Idle;
    public string Status { get; private set; } = "";
    public double BurnTimeEstimate { get; private set; }

    /// <summary>Seconds that can be warped through before something has to be done: to the turn while it drifts, to the ignition once it points right.</summary>
    public double WarpFor { get; private set; }

    /// <summary>A vehicle whose RCS burns its main propellant and pushes it about as it turns (the HLS, jets at the nose; 11-03 16:25: 32 t on a
    /// 1.4 m/s burn). The turn aims at the node's fixed direction and starts late, the RCS rests once aligned, the end of the burn is left to the engines.</summary>
    public bool SaveRcs { get; set; }

    private const double TurnLeadSeconds = 120;   // the HLS's slowest turn seen: under 150 s of game time from any attitude
    // no RCS rest once aimed: holding costs nothing (11-03 16:09: 0 kg/s, 0.02 deg/s). 11-03 18:21: released under 1 deg while still turning, it
    // coasted to 2 deg, woke, braked and went back: 110 kg/s for 90 s before each burn, and the jets' push moved the perigee 440 -> 195 km
    // 0.25 s here was 6.8 m/s on the light ship: Hcc2 ended before the engines lit (no throttle in its whole CSV)
    private const double SaveRcsTailSeconds = 0.05;

    /// <summary>A burn up to this (m/s) is a push of the RCS with the ship as it stands: no turn, no engine (436; user 02-01-2027: "por que no usa los propios rcs si es un empujon tan simple"). 0: always the engines.</summary>
    public double PushMost { get; set; }
    private const double PushSeconds = 90, PushLook = 8;
    private bool _pushFailed, _pushing; private double _pushLook, _pushWas, _pushSign = 1; private Vec3 _pushHold;

    private bool _burnStarted;
    private double _rcsSince = double.NaN;

    public void Reset()
    {
        State = ManeuverState.Idle;
        _burnStarted = _pushFailed = _pushing = false; _pushSign = 1; _pushHold = Vec3.Zero;
        _rcsSince = double.NaN;
        Status = "";
    }

    /// <param name="dvToGo">Remaining delta-v vector (inertial).</param>
    /// <param name="dvTarget">Total delta-v vector of the node (to detect overshoot).</param>
    /// <param name="timeToNode">Seconds until the impulsive instant of the node.</param>
    public GuidanceCommand Step(in VehicleState s, Vec3 dvToGo, Vec3 dvTarget, double timeToNode)
    {
        double dv = dvToGo.Length;
        double aMax = s.MaxAccel;
        BurnTimeEstimate = aMax > 0 ? BurnTime(dv, s) : double.PositiveInfinity;

        if (dv < Settings.Tolerance || (_burnStarted && Vec3.Dot(dvToGo, dvTarget) <= 0))
        {
            State = ManeuverState.Done;
            Status = string.Create(CultureInfo.InvariantCulture, $"Burn complete ({dv:0.00} m/s residual)");
            return GuidanceCommand.Point(dvTarget.LengthSquared > 0 ? dvTarget.Normalized() : s.ThrustAxis);
        }

        if (!_burnStarted && !_pushFailed && Push(s, dvToGo, dvTarget, timeToNode) is { } push) return push;

        // until the engines light it aims at the burn as it was asked: the jets of the turn push the ship about, and aimed at what is left of a burn of 1.6 m/s it ran after
        // its own pushes (436; S93 02-01-2027 02:10: 28 deg/s, 165 s and 17 t of propellant)
        Vec3 dir = _burnStarted || dvTarget.LengthSquared < 1e-12 || timeToNode - BurnTimeEstimate * 0.5 <= 0 ? dvToGo.Normalized() : dvTarget.Normalized();
        double err = Vec3.Angle(s.ThrustAxis, dir) * MathUtil.Rad2Deg;
        double timeToIgnition = timeToNode - BurnTimeEstimate * 0.5;

        if (SaveRcs && !_burnStarted && timeToIgnition > 0)
        {
            // what is left of a small burn moves with every push of the jets: aimed at it, the ship chased it and never aligned
            Vec3 aim = dvTarget.LengthSquared > 0 ? dvTarget.Normalized() : dir;
            double off = Vec3.Angle(s.ThrustAxis, aim) * MathUtil.Rad2Deg;
            bool drift = timeToIgnition > TurnLeadSeconds;
            WarpFor = drift ? timeToIgnition - TurnLeadSeconds : timeToIgnition;
            State = drift || off <= Settings.AlignTolerance ? ManeuverState.Waiting : ManeuverState.Orienting;
            Status = string.Create(CultureInfo.InvariantCulture,
                $"{(drift ? "RCS resting, turns later" : "Orienting")}: ignition in {timeToIgnition:0} s, burn {BurnTimeEstimate:0.0} s, {dv:0.0} m/s");
            var wait = GuidanceCommand.Point(aim);
            wait.HoldAttitude = !drift;
            wait.Drift = drift;
            return wait;
        }

        if (!_burnStarted && timeToIgnition > 0)
        {
            WarpFor = timeToIgnition;
            State = err > Settings.AlignTolerance ? ManeuverState.Orienting : ManeuverState.Waiting;
            Status = string.Create(CultureInfo.InvariantCulture,
                $"{(State == ManeuverState.Orienting ? "Orienting" : "Waiting")}: ignition in {timeToIgnition:0} s, burn {BurnTimeEstimate:0.0} s, {dv:0.0} m/s");
            return GuidanceCommand.Point(dir);
        }

        if (aMax <= 0)
        {
            State = ManeuverState.Burning;
            Status = "No thrust available";
            return GuidanceCommand.Point(dir);
        }

        State = ManeuverState.Burning;
        double floor = System.Math.Max(Settings.EngineFloor, s.MinThrottle);
        // the tail: under RcsTailSeconds at the floor, the engines off and the RCS finishes it (vehicles without RCS
        // stop there: the residual is reported, the engines are not cycled)
        if (SaveRcs && _burnStarted && dv < aMax * floor * SaveRcsTailSeconds)
        {
            State = ManeuverState.Done;
            Status = string.Create(CultureInfo.InvariantCulture, $"Burn complete ({dv:0.00} m/s residual)");
            return GuidanceCommand.Point(dvTarget.LengthSquared > 0 ? dvTarget.Normalized() : s.ThrustAxis);
        }
        if (_burnStarted && dv < aMax * floor * Settings.RcsTailSeconds)
        {
            bool rcs = s.RcsAxialAccel > 0 || s.RcsLateralAccel > 0;
            if (double.IsNaN(_rcsSince)) _rcsSince = s.Time;
            if (!rcs || s.Time - _rcsSince > Settings.RcsTrimMaxSeconds)
            {
                State = ManeuverState.Done;
                Status = string.Create(CultureInfo.InvariantCulture, $"Burn complete ({dv:0.00} m/s residual{(rcs ? ", RCS trim timed out" : "")})");
                return GuidanceCommand.Point(dvTarget.LengthSquared > 0 ? dvTarget.Normalized() : s.ThrustAxis);
            }
            Status = string.Create(CultureInfo.InvariantCulture, $"RCS trim: {dv * 100:0} cm/s to go");
            var trim = GuidanceCommand.Point(s.ThrustAxis);
            trim.Translate = dir;
            return trim;
        }
        double thr = MathUtil.Clamp(dv / (aMax * Settings.TaperTime), floor, Settings.MaxThrottle);
        if (err > Settings.AlignTolerance * 3)
        {
            // Lost alignment (e.g. staging): stop thrusting until pointing again.
            Status = string.Create(CultureInfo.InvariantCulture, $"Re-aligning ({err:0.0} deg), {dv:0.0} m/s to go");
            return GuidanceCommand.Point(dir);
        }
        if (err > Settings.AlignTolerance) thr *= 0.3;
        _burnStarted = true;
        Status = string.Create(CultureInfo.InvariantCulture, $"Burning: {dv:0.0} m/s to go, {BurnTime(dv, s):0.0} s");
        return GuidanceCommand.Burn(dir, thr);
    }

    /// <summary>The whole burn with the RCS, the nose where it is. Null: it is for the engines (too big, no jets, or they do not move it).</summary>
    private GuidanceCommand? Push(in VehicleState s, Vec3 dvToGo, Vec3 dvTarget, double timeToNode)
    {
        double a = System.Math.Min(s.RcsAxialAccel, s.RcsLateralAccel), dv = dvToGo.Length; if (!(PushMost > 0) || dvTarget.Length > PushMost || !(a > 0)) return null;
        double take = dv / a; if (!_pushing && take > PushSeconds) return null; if (_pushHold.LengthSquared < 0.5) _pushHold = s.ThrustAxis;
        var hold = GuidanceCommand.Point(_pushHold); BurnTimeEstimate = take;
        if (!_pushing && timeToNode > take / 2)
        {
            WarpFor = timeToNode - take / 2; State = ManeuverState.Waiting; Status = string.Create(CultureInfo.InvariantCulture, $"Waiting: RCS push in {WarpFor:0} s, {dv:0.00} m/s, no turn"); return hold;
        }
        if (!_pushing) { _pushing = true; _pushLook = s.Time; _pushWas = dv; }
        else if (s.Time - _pushLook > PushLook)
        {
            // it must be getting less: the other way round once, and then the engines
            if (dv > _pushWas - 0.1 * a * PushLook) { if (_pushSign > 0 && dv > _pushWas + 0.1 * a * PushLook) _pushSign = -1; else { _pushFailed = true; _pushing = false; return null; } }
            _pushLook = s.Time; _pushWas = dv;
        }
        State = ManeuverState.Burning; Status = string.Create(CultureInfo.InvariantCulture, $"RCS push: {dv:0.00} m/s to go"); hold.Translate = dvToGo.Normalized() * _pushSign; return hold;
    }

    /// <summary>Burn duration from the rocket equation (accounts for mass loss).</summary>
    public static double BurnTime(double dv, in VehicleState s)
    {
        if (s.MaxThrust <= 0) return double.PositiveInfinity;
        double ve = s.ExhaustVelocity;
        if (ve <= 0 || s.MassFlowMax <= 0) return dv / s.MaxAccel;
        double mEnd = s.Mass * System.Math.Exp(-dv / ve);
        return (s.Mass - mEnd) / s.MassFlowMax;
    }
}

public sealed class RendezvousSettings
{
    /// <summary>Maximum closing speed during the approach (m/s).</summary>
    public double MaxApproachSpeed { get; set; } = 25;

    /// <summary>Stop this far from the target (m).</summary>
    public double HoldDistance { get; set; } = 60;

    /// <summary>Correct the relative velocity when its error exceeds this (m/s).</summary>
    public double BurnThreshold { get; set; } = 1.0;

    /// <summary>Stop correcting when the error falls below this (m/s).</summary>
    public double Tolerance { get; set; } = 0.15;

    public RendezvousSettings Clone() => (RendezvousSettings)MemberwiseClone();
}

public enum RendezvousMode
{
    Idle,
    KillRelativeVelocity,
    Approach,
    Holding,
}

/// <summary>
/// Close-range rendezvous with the main engine: closing speed follows a braking profile
/// v(d) = min(vmax, 0.5 sqrt(2 a d), d / 10) so the vehicle arrives stopped at the hold distance.
/// </summary>
public sealed class RendezvousLogic
{
    public RendezvousSettings Settings { get; set; } = new();
    public RendezvousMode Mode { get; set; } = RendezvousMode.Idle;
    public string Status { get; private set; } = "";
    private bool _burning;

    public GuidanceCommand Step(in VehicleState s, Vec3 targetPosition, Vec3 targetVelocity)
    {
        Vec3 rel = targetPosition - s.Position;
        Vec3 vRel = s.Velocity - targetVelocity; // our velocity w.r.t. the target
        double d = rel.Length;
        double aMax = System.Math.Max(s.MaxAccel, 1e-3);

        Vec3 vDes;
        if (Mode == RendezvousMode.KillRelativeVelocity || Mode == RendezvousMode.Holding)
        {
            vDes = Vec3.Zero;
        }
        else
        {
            double dist = System.Math.Max(d - Settings.HoldDistance, 0);
            double speed = System.Math.Min(Settings.MaxApproachSpeed, System.Math.Min(0.5 * System.Math.Sqrt(2 * aMax * dist), dist / 10));
            vDes = d > 1e-3 ? rel / d * speed : Vec3.Zero;
            if (dist < 1 && vRel.Length < Settings.Tolerance * 2)
            {
                Mode = RendezvousMode.Holding;
            }
        }

        Vec3 dv = vDes - vRel;
        double err = dv.Length;
        if (!_burning && err > Settings.BurnThreshold) _burning = true;
        if (_burning && err < Settings.Tolerance) _burning = false;

        Status = string.Create(CultureInfo.InvariantCulture,
            $"{Mode}: distance {d:0} m, rel. speed {vRel.Length:0.00} m/s, correction {err:0.00} m/s");

        if (!_burning)
        {
            // Pre-point along the next likely burn: against the closing velocity.
            Vec3 point = vRel.LengthSquared > 0.01 ? (-vRel).Normalized() : (rel.LengthSquared > 0 ? rel.Normalized() : s.ThrustAxis);
            return GuidanceCommand.Point(point);
        }

        Vec3 dir = dv.Normalized();
        double align = Vec3.Angle(s.ThrustAxis, dir) * MathUtil.Rad2Deg;
        double thr = MathUtil.Clamp(err / (aMax * 2), 0.01, 1);
        thr = System.Math.Max(thr, s.MinThrottle);
        if (align > 5) return GuidanceCommand.Point(dir);
        return GuidanceCommand.Burn(dir, thr);
    }
}

public sealed class DockingSettings
{
    public double ApproachSpeed { get; set; } = 0.4;
    public double StandoffDistance { get; set; } = 15;
    public double LateralTolerance { get; set; } = 0.15;
    public double MaxLateralSpeed { get; set; } = 0.5;
    public double Deadband { get; set; } = 0.03;
    public double SpeedLimit { get; set; } = 2.0;

    public DockingSettings Clone() => (DockingSettings)MemberwiseClone();
}

/// <summary>
/// Docking approach in the target port frame (x out of the target port, y/z lateral).
/// Returns the velocity change wanted; the host turns it into RCS translation commands.
/// </summary>
public sealed class DockingLogic
{
    public DockingSettings Settings { get; set; } = new();
    public string Status { get; private set; } = "";
    public string Stage { get; private set; } = "";

    /// <param name="p">Our port position relative to the target port, in the port frame.</param>
    /// <param name="v">Our velocity relative to the target port, in the port frame.</param>
    public Vec3 Step(Vec3 p, Vec3 v)
    {
        double lateral = System.Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
        Vec3 goal;
        if (p.X < Settings.StandoffDistance * 0.5 && lateral > Settings.LateralTolerance * 4)
        {
            goal = new Vec3(Settings.StandoffDistance, 0, 0);
            Stage = "Backing off to the standoff point";
        }
        else if (lateral > Settings.LateralTolerance)
        {
            goal = new Vec3(System.Math.Max(p.X, Settings.StandoffDistance * 0.5), 0, 0);
            Stage = "Aligning with the port axis";
        }
        else
        {
            goal = Vec3.Zero;
            Stage = "Final approach";
        }

        Vec3 err = goal - p;
        const double k = 0.12;
        double axialCap = System.Math.Min(Settings.ApproachSpeed, 0.05 + 0.08 * System.Math.Abs(p.X));
        double vx = MathUtil.Clamp(err.X * k, -axialCap, axialCap);
        double vy = MathUtil.Clamp(err.Y * k, -Settings.MaxLateralSpeed, Settings.MaxLateralSpeed);
        double vz = MathUtil.Clamp(err.Z * k, -Settings.MaxLateralSpeed, Settings.MaxLateralSpeed);
        Vec3 vDes = new(vx, vy, vz);
        Vec3 dv = vDes - v;
        Status = string.Create(CultureInfo.InvariantCulture,
            $"{Stage}: axial {p.X:0.00} m, lateral {lateral:0.00} m, closing {-v.X:0.00} m/s");
        return dv;
    }
}
