using System;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Modules;

/// <summary>Close-range rendezvous autopilot: kill relative velocity, approach, hold near the target.</summary>
internal sealed class RendezvousModule : AutopilotModule
{
    public RendezvousModule(VehicleAutopilot owner) : base(owner)
    {
    }

    public override DriverKind Kind => DriverKind.Rendezvous;

    public RendezvousLogic Logic { get; } = new();

    public RendezvousMode RequestedMode { get; set; } = RendezvousMode.Approach;

    public override bool OnEngage(in VehicleState s)
    {
        Logic.Settings = Config.Current.Rendezvous;
        if (!OrbitalTools.TryTarget(Vehicle, out _, out _, out var err))
        {
            Status = err;
            return false;
        }
        Logic.Mode = RequestedMode;
        return true;
    }

    public override bool Tick(in VehicleState s, double dt)
    {
        if (!OrbitalTools.TryTarget(Vehicle, out var tr, out var tv, out var err))
        {
            Status = err;
            return false;
        }
        var cmd = Logic.Step(s, tr, tv);
        Control.Apply(cmd);
        Status = Logic.Status;
        return true;
    }
}

/// <summary>
/// Docking autopilot. With KSA docking ports on both vehicles (e.g. the Starship ship-to-ship hardware, the old ship parts
/// an old ship part = active, _F = passive) it flies our port onto the target's one with KSA's own
/// mating rule (our connector frame = theirs turned 180 deg about Z, Part.Connector.ConnectAndMerge), the active
/// hardware's animation out (drogues), and the KSA dock (InputEvents.VehicleDockingInputBuffer, the context menu's
/// "Dock") once the ports are within capture range.
/// Port mode flies our jets itself (DockJets: pulse milliseconds per thruster group from KSA's exact RCS model; KSA's
/// flight computer was no use on the Starship): we turn to the mating attitude and fly onto the target's port; the
/// target is the receiver of the propellant and fires nothing (its RCS burns the main tanks), except in an emergency
/// (turning > 0.05 deg/s or > 2 deg off): then it stops the turn without pushing (user 10-15: the passive one stays
/// still, stable, RCS only in an emergency). A the old ship parts ship has next to no backward push (0.5 % of
/// its forward one): braking always uses the strong side, the weak side only starts slow motions. Slow: 10 cm/s, 3 cm/s inside 5 m, 2 cm/s for
/// the last 0.6 m; captured within 5 cm, 0.3 deg and 3 cm/s.
/// Without ports on both sides: the old assistant (target part + "control from here" frame).
/// </summary>
internal sealed class DockingModule : AutopilotModule
{
    public DockingModule(VehicleAutopilot owner) : base(owner)
    {
    }

    public override DriverKind Kind => DriverKind.Docking;
    public override bool CutEngineOnRelease => false;
    public override bool RestoreAttitudeOnRelease => !PortMode;

    public DockingLogic Logic { get; } = new();

    /// <summary>Only align, no translation.</summary>
    public bool AlignOnly { get; set; }

    public double Distance { get; private set; } = double.NaN;
    public double Lateral { get; private set; } = double.NaN;
    public double ClosingSpeed { get; private set; } = double.NaN;
    /// <summary>Attitude error to the mating attitude (deg), port mode only.</summary>
    public double AttitudeError { get; private set; } = double.NaN;
    /// <summary>Port-to-port mode (KSA DockingPort on both vehicles).</summary>
    public bool PortMode { get; private set; }
    /// <summary>The dock was handed to KSA (the vehicles merge on its next input pass).</summary>
    public bool DockSent { get; private set; }

    // capture well inside KSA's own contact tolerance (0.5 m / 10 deg, DockingPort.WithinPositionTolerance/AngleTolerance)
    private const double CaptureAxial = 0.05, CaptureLateral = 0.05, CaptureAttDeg = 0.3, CaptureSpeed = 0.03, FinalLateral = 0.05;

    private DockingPort? _ours, _theirs;
    private Vehicle? _target;
    private DockJets? _jA, _jB;
    private doubleQuat _holdB;
    // the passive's turn at the start: its port onto us (its turn is nearly free, our way round it is the propellant)
    private bool _aimDone;
    private double _aimSince = double.NaN;
    private doubleQuat _aimWant;
    /// <summary>A port more than this (deg) off the line to us is turned onto it first; the turn gives up after AimMaxS.</summary>
    private const double AimFromDeg = 10, AimMaxS = 300;
    private double _lastLog = double.NegativeInfinity;
    private double _jetDiagAt = double.NegativeInfinity;
    private string _stage = "Aligning";
    private double3 _ngVA, _ngVB;
    private double _planAt = double.NegativeInfinity;
    private double _hz = DockJets.Period;
    private bool _pollAsked, _pollDone;
    /// <summary>The HLS stops this far from the port, the docking under way, for its GO / NO-GO (user 11-06: "a unos 100 m ...
    /// por si hay que abortar"). ACCEPT: on in; ABORT: it backs off (HlsDockFlow.Retreat).</summary>
    public const double PollM = 100;
    /// <summary>x1 within this of the port (user 11-06); the most while the jets fire (RCS full push up to x10, 10-16).</summary>
    public const double CloseWarpM = 10, MaxJetWarp = 10;
    private bool _targetEmergency, _lined, _attOk, _coast;
    private const double TargetEmergencyRateDeg = 0.05, TargetEmergencyAttDeg = 2.0;
    /// <summary>Beyond this (m) the approach follows the target's held attitude and coasts inside FarDeadV (m/s).</summary>
    private const double FarM = 30, FarDeadV = 0.05;
    private double _ngT = double.NaN, _warpWarnAt = double.NegativeInfinity;

    /// <summary>The glide's gate (m out of the port) and where the controller takes over (m): room to brake from ~1.5 m/s.</summary>
    private const double GateM = 10, GlideEndM = 30;

    // ---- the classic autopilot2's docking autopilot (the classic autopilotModuleDockingAutopilot.Drive / OnFixedUpdate), on our jets -------------
    // Its frame: zSep = how far in front of the target port we are (m, our port X out of theirs), lateralSep = our offset
    // from the docking axis. Its speeds: sqrt(2 a d) on each axis (a: what our jets give that way), capped at the speed
    // limit. targetSize / safeDistance: the bounding boxes as the classic autopilot sizes them. Its RCS controller holds the target's
    // velocity + the adjustment; here the same velocity in the target's turning frame (Coriolis included) goes to
    // DockJets.Solve.
    private enum MjStep { Init, WrongSideBackingUp, WrongSideLateral, WrongSideSwitchSide, BackingUp, MovingToStart, Docking }
    private MjStep _mj = MjStep.Init;
    private double _targetSize = 10, _safeDistance = 20;
    // half the jets' push (the classic autopilot's rcsAccelFactor): its bare sqrt(2 a d) brought a full ship (1690 t) in at 1.7 m/s to the
    // 10 m hand-over and it touched the passive at 0.5 m/s (10-20 test 5)
    private const double MjCorridor = 1.0, MjFineM = 15, MjAccelFactor = 0.5;
    /// <summary>Docking step: the speed onto the axis at most this x the distance off it (1/s).</summary>
    private const double MjLatRate = 0.05;   // the pilot: our precise way for the last 10-20 m

    private double MjMaxSpeed(double distance, double3 axisCci, double now)
    {
        double a = _jA!.CleanAccel(axisCci, now) * MjAccelFactor;
        double v = System.Math.Sqrt(2.0 * System.Math.Abs(distance) * a);
        double lim = Logic.Settings.SpeedLimit;
        return lim > 0 ? System.Math.Min(v, lim) : v;
    }

    private static double BoxSize(Vehicle v)
    {
        try { var h = KsaBridge.V(v.BoundingBoxHalfExtentsAsmb); return 2 * h.Length; } catch { return 10; }
    }

    private double3 MjDrive(double now, Vec3 p, double3 relV, double3 x, double3 y, double3 z)
    {
        double zSep = p.X;
        double3 lat = y * p.Y + z * p.Z;                   // from the docking axis to us
        double latM = lat.Length();
        double3 latHat = latM > 1e-6 ? lat / latM : double3.Zero;
        if (_mj == MjStep.Init)
        {
            _targetSize = BoxSize(_target!);
            _safeDistance = BoxSize(Vehicle) + _targetSize + 0.5;
            // behind the port's plane but already further off its axis than the safe distance: nothing to back away
            // from - straight to the classic autopilot's switch-side step (test 6: 506 m off the axis, it backed away 80 m first)
            if (zSep < 0 && latM > _safeDistance) _mj = MjStep.WrongSideSwitchSide;
            else if (zSep < 0) _mj = System.Math.Abs(zSep) > BoxSize(Vehicle) * 0.5 ? MjStep.WrongSideBackingUp : MjStep.BackingUp;
            else if (latM > MjCorridor) _mj = zSep < _targetSize ? MjStep.BackingUp : MjStep.MovingToStart;
            else _mj = MjStep.Docking;
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': DOCK step: {_mj}, {zSep:0} m in front of the port, {latM:0} m off its axis (target size {_targetSize:0} m, safe distance {_safeDistance:0} m, limit {Logic.Settings.SpeedLimit:0.0} m/s)"));
        }
        // OnFixedUpdate's steps
        var before = _mj;
        switch (_mj)
        {
            case MjStep.WrongSideBackingUp: if (-zSep > _safeDistance) _mj = MjStep.WrongSideLateral; break;
            case MjStep.WrongSideLateral: if (latM > _safeDistance) _mj = MjStep.WrongSideSwitchSide; break;
            case MjStep.WrongSideSwitchSide: if (zSep > 0) _mj = MjStep.BackingUp; break;
            case MjStep.BackingUp: if (zSep > _targetSize) _mj = MjStep.MovingToStart; break;
            case MjStep.MovingToStart:
                // behind the port's plane (the passive turned under it): round it as the classic autopilot's wrong-side steps do - it held
                // still 300 m behind the port with nothing to do (10-22)
                if (zSep < 0) _mj = latM > _safeDistance ? MjStep.WrongSideSwitchSide : -zSep > _safeDistance ? MjStep.WrongSideLateral : MjStep.WrongSideBackingUp;
                else if (latM < MjCorridor && zSep >= _targetSize) _mj = MjStep.Docking;
                break;
            case MjStep.Docking:
                if (latM > MjCorridor)
                {
                    if (zSep < 0) _mj = MjStep.WrongSideBackingUp;
                    else if (zSep < 1) _mj = MjStep.MovingToStart;
                }
                break;
        }
        if (_mj != before) Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"'{Vehicle.Id}': DOCK step: {before} -> {_mj} ({zSep:0} m in front, {latM:0.0} m off the axis)"));
        // Drive's speeds (z > 0: towards the port; lateral > 0: towards the axis); braking axes: out of the port / off the axis
        // to the precise controller's hand-over MjFineM out (the classic autopilot: to its acquire range) - it starts there nearly still
        double zSpeed = MjMaxSpeed(System.Math.Max(zSep - MjFineM, 0), x, now);
        double latSpeed = MjMaxSpeed(latM, latHat, now);
        switch (_mj)
        {
            case MjStep.WrongSideBackingUp:
                zSpeed = MjMaxSpeed(_safeDistance + zSep + 2.0, x, now);
                if (latM < _safeDistance) latSpeed *= -1; else if (latM < _safeDistance * 2) latSpeed = 0;
                break;
            case MjStep.WrongSideLateral:
                zSpeed = 0;
                latSpeed = -MjMaxSpeed(_safeDistance - latM + 2.0, latHat, now);
                break;
            case MjStep.WrongSideSwitchSide:
                zSpeed = -MjMaxSpeed(-zSep + _targetSize, x, now);
                if (latM < _safeDistance) latSpeed *= -1; else if (latM < _safeDistance * 2) latSpeed = 0;
                break;
            case MjStep.BackingUp:
                if (latM < _safeDistance) latSpeed *= -1; else if (latM < _safeDistance * 2) latSpeed = 0;
                zSpeed = -MjMaxSpeed(1 + _targetSize - zSep, x, now);
                break;
            case MjStep.MovingToStart:
                zSpeed = zSep < _safeDistance ? -zSpeed : 0;
                break;
            case MjStep.Docking:
            {
                double timeToAxis = System.Math.Abs(latM / latSpeed), timeToTarget = System.Math.Abs(zSep / zSpeed);
                if ((zSep <= latM * 10 || timeToTarget <= timeToAxis * 10) && timeToAxis > 0 && timeToTarget > 0 && double.IsFinite(timeToAxis))
                {
                    zSpeed *= System.Math.Min(timeToTarget / timeToAxis, 1);
                    double lim = Logic.Settings.SpeedLimit;
                    latSpeed = lim > 0 ? System.Math.Clamp(latSpeed * 2, -lim, lim) : latSpeed * 2;
                }
                // near the axis the braking curve (sqrt of the distance, doubled) asks far more than a 340 t ship's jets
                // give in a plan: it crossed the axis and back every ~1.5 s, asking -0.30 / +0.34 m/s, 16 groups at full
                // each time - 7.8 t from 300 m, 10.8 t in the pilot's flight (10-20). Here at most MjLatRate x the
                // distance (a 20 s glide onto the axis): no overshoot
                latSpeed = System.Math.Sign(latSpeed) * System.Math.Min(System.Math.Abs(latSpeed), MjLatRate * latM);
                break;
            }
        }
        double3 adjustment = -latHat * latSpeed - x * zSpeed;
        return adjustment - relV;
    }
    private double _glideAt = double.NaN;      // game s of the planned arrival at the gate
    private bool _gliding;                     // pushing onto the glide's velocity
    private double _gateOut = double.NaN, _pushStart, _pushPlanned;      // the gate of this glide (m out of the port): 150 m from afar, then 10 m
    /// <summary>From beyond this (m) the glide goes first to a gate StageGateM out of the port (up to 2-3 m/s), then a
    /// second one at <= 1 m/s to the GateM gate: never fast into the last 30 m (user 10-20: the classic autopilot-style RCS approach).</summary>
    private const double StageFromM = 300, StageGateM = 150;

    /// <summary>The velocity change (CCI) of the glide this plan: zero while coasting on course.</summary>
    private double3 Glide(double now, double3 portA, double3 portB, double3 xOut, double3 relV, double dist)
    {
        double leftNow = _glideAt - now;
        // a push that runs over twice its plan cannot be given (10-20 test: planned 15 s, pushed 2 min at full jets and
        // slid 40 m along the hull): plan again from here
        if (_gliding && now - _pushStart > 2 * _pushPlanned + 10)
        {
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"'{Vehicle.Id}': DOCK glide: push over {now - _pushStart:0} s (planned {_pushPlanned:0.0} s) - planned again"));
            _gliding = false;
            _glideAt = double.NaN;
            leftNow = double.NaN;
        }
        bool replan = !_gliding || double.IsNaN(_glideAt) || leftNow < 5 || double.IsNaN(_gateOut);
        if (replan && !_gliding) _gateOut = dist > StageFromM ? StageGateM : GateM;
        // the gate a little towards the passive's engines (its nose and ours point the same way): the last corrections
        // are then pushes towards our nose, the strong way - towards our engines we have no jet at all
        double3 noseB = double3.Normalize(double3.UnitX.Transform(_target!.GetBody2Cci()));
        double3 gateCci = portB + xOut * _gateOut - noseB * System.Math.Clamp(0.15 * _gateOut, 1.5, 20);
        double3 rt = _target!.GetPositionCci(), vt = _target.GetVelocityCci();
        double3 ex = double3.Normalize(rt), ez = double3.Normalize(double3.Cross(rt, vt)), ey = double3.Cross(ez, ex);
        double n = System.Math.Sqrt(_target.Orbit.Parent.Mu / System.Math.Pow(rt.Length(), 3));
        double3 d = portA - gateCci;
        double3 r0 = new(double3.Dot(d, ex), double3.Dot(d, ey), double3.Dot(d, ez));
        double3 v0 = new(double3.Dot(relV, ex), double3.Dot(relV, ey), double3.Dot(relV, ez));
        double left = _glideAt - now;
        if (!_gliding && !double.IsNaN(_glideAt) && left > 5)
        {
            // coasting: where will we pass the gate? (Clohessy-Wiltshire, Coriolis included)
            double3 miss = CwPos(r0, v0, n, left);
            if (miss.Length() < System.Math.Max(1.0, 0.05 * dist)) return double3.Zero;
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"'{Vehicle.Id}': DOCK glide: would miss the gate by {miss.Length():0.0} m - re-aimed"));
        }
        if (!_gliding || double.IsNaN(_glideAt) || left < 5)
        {
            _glideAt = now + GlideTime(r0, v0, n, dist, ex, ey, ez, _gateOut, out _pushPlanned);
            _gliding = true;
            _pushStart = now;
        }
        double3 vNeed = CwVelTo(r0, n, System.Math.Max(_glideAt - now, 5));
        double3 dvL = vNeed - v0;
        if (dvL.Length() < 0.02) { _gliding = false; return double3.Zero; }
        return ex * dvL.X + ey * dvL.Y + ez * dvL.Z;
    }

    /// <summary>The glide's time to the gate (s): of the transfers that average at most 1-1.5 m/s, the one whose push now
    /// and brake at the gate the jets give fastest - a the old ship parts ship has no push towards its engines (body -X), so a glide that
    /// needs one never ends (the 10-18 flight drifted 80 m along the hull at 0.27 m/s it could not take off), plus a
    /// small price on the time.</summary>
    private double GlideTime(double3 r0, double3 v0, double n, double dist, double3 ex, double3 ey, double3 ez, double gate, out double pushS)
    {
        double3 noseA = double3.Normalize(double3.UnitX.Transform(Vehicle.GetBody2Cci()));
        double vMax = dist > 1000 ? 3.0 : dist > StageFromM ? 2.0 : 1.0;
        double tMin = System.Math.Max(20, (dist - gate) / vMax);
        double3 L2C(double3 l) => ex * l.X + ey * l.Y + ez * l.Z;
        double best = double.NaN, bestCost = double.PositiveInfinity, bestPush = 0, bestBrake = 0;
        for (double t = tMin; t <= System.Math.Max(tMin, 900); t += 10)
        {
            double3 vNeed = CwVelTo(r0, n, t);
            double3 dv = vNeed - v0, vArr = CwVel(r0, vNeed, n, t);
            double aPush = dv.Length() > 1e-6 ? _jA!.AccelAlong(L2C(dv)) : 1, aBrake = vArr.Length() > 1e-6 ? _jA!.AccelAlong(L2C(-vArr)) : 1;
            double push = dv.Length() / System.Math.Max(aPush, 0.002), brake = vArr.Length() / System.Math.Max(aBrake, 0.002);
            // what the jets cannot give at all: a push towards our engines (AccelAlong counts every jet with any share
            // that way and rated those directions fine)
            double aft = System.Math.Max(0, -double3.Dot(L2C(dv), noseA)) + System.Math.Max(0, double3.Dot(L2C(vArr), noseA));
            double cost = push + brake + 0.02 * t + 1000 * aft;
            if (cost < bestCost) { bestCost = cost; best = t; bestPush = push; bestBrake = brake; }
        }
        if (double.IsNaN(best)) best = System.Math.Clamp((dist - gate) / vMax, 20, 600);
        pushS = bestPush;
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"'{Vehicle.Id}': DOCK glide from {dist:0} m: {best:0} s to the gate {gate:0} m out of the port, push ~{bestPush:0.0} s, brake there ~{bestBrake:0.0} s of full jets"));
        return best;
    }

    /// <summary>Clohessy-Wiltshire: velocity after t s.</summary>
    private static double3 CwVel(double3 r0, double3 v0, double n, double t)
    {
        double nt = n * t, s = System.Math.Sin(nt), c = System.Math.Cos(nt);
        return new double3(
            3 * n * s * r0.X + c * v0.X + 2 * s * v0.Y,
            -6 * n * (1 - c) * r0.X - 2 * s * v0.X + (4 * c - 3) * v0.Y,
            -n * s * r0.Z + c * v0.Z);
    }

    /// <summary>Clohessy-Wiltshire (x radial, y along the track, z normal): position after t s.</summary>
    private static double3 CwPos(double3 r0, double3 v0, double n, double t)
    {
        double nt = n * t, s = System.Math.Sin(nt), c = System.Math.Cos(nt);
        return new double3(
            (4 - 3 * c) * r0.X + s / n * v0.X + 2 * (1 - c) / n * v0.Y,
            6 * (s - nt) * r0.X + r0.Y + 2 * (c - 1) / n * v0.X + (4 * s - 3 * nt) / n * v0.Y,
            c * r0.Z + s / n * v0.Z);
    }

    /// <summary>Clohessy-Wiltshire: the velocity now that reaches the origin (the gate) in t s.</summary>
    private static double3 CwVelTo(double3 r0, double n, double t)
    {
        double nt = n * t, s = System.Math.Sin(nt), c = System.Math.Cos(nt);
        double bx = -(4 - 3 * c) * r0.X, by = -(6 * (s - nt) * r0.X + r0.Y);
        double a11 = s / n, a12 = 2 * (1 - c) / n, a21 = 2 * (c - 1) / n, a22 = (4 * s - 3 * nt) / n;
        double det = a11 * a22 - a12 * a21;
        return new double3((bx * a22 - a12 * by) / det, (a11 * by - a21 * bx) / det, System.Math.Abs(s) > 1e-9 ? -c * r0.Z * n / s : 0);
    }


    public override bool OnEngage(in VehicleState s)
    {
        Logic.Settings = Config.Current.Docking;
        DockSent = false;
        _ngT = double.NaN;
        PortMode = TryPorts(out _ours, out _theirs, out _target, out string perr);
        if (PortMode)
        {
            _jA = new DockJets(Vehicle);
            _jB = new DockJets(_target!);                               // the passive ship: attitude hold only
            // the target holds its attitude in the local orbital frame (radial out turns once per orbit)
            _holdB = _target!.GetBody2Cci().Concatenate(DockJets.Lvlh(_target).Inverse());
            _planAt = double.NegativeInfinity;
            _targetEmergency = false;
            _lined = false;
            _attOk = false;
            _coast = false;
            _pollAsked = false; _pollDone = false;
            _glideAt = double.NaN; _gliding = false; _gateOut = double.NaN;
            _mj = MjStep.Init;
            _aimDone = false;
            _aimSince = double.NaN;
            _stage = "Aligning";
            DeployHardware(_ours!.Parent.FullPart, true);
            Log.Info($"'{Vehicle.Id}': DOCK port mode: our '{_ours.Parent.FullPart.Template?.Id}' -> '{_target.Id}' / '{_theirs!.Parent.FullPart.Template?.Id}'");
            return true;
        }
        if (_hwWaitArrays && HlsSolar.Stowed(Vehicle) && (Vehicle.Target is not Vehicle wt || HlsSolar.Stowed(wt)))
        {
            _hwWaitArrays = false;
            DeployHardware(_ours!.Parent.FullPart, true);
        }
        if (!TryPortGeometry(out _, out _, out _, out _, out _, out var err))
        {
            Status = perr.Length > 0 && Vehicle.Target is Vehicle ? perr : err;
            return false;
        }
        return true;
    }

    public override void OnDisengage()
    {
        Control.TranslationFlags = ThrusterMapFlags.None;
        try { JetPulses.Stop(Vehicle); } catch { }
        ReleaseTarget();
    }

    private void ReleaseTarget()
    {
        try { if (_jB != null && !_jB.V.IsDisposed) _jB.Release(); } catch { }
        _jB = null;
    }

    public override bool Tick(in VehicleState s, double dt)
    {
        if (PortMode) return PortTick();
        if (!TryPortGeometry(out Vec3 ourPort, out Vec3 targetPort, out Vec3 outward, out Vec3 portY, out Vec3 relVel, out var err))
        {
            Status = err;
            Control.TranslationFlags = ThrusterMapFlags.None;
            return false;
        }

        // Attitude: our forward axis into the target port.
        Control.PointAt(-outward, portY);
        Control.SetEngine(false, 0);

        Vec3 portZ = Vec3.Cross(outward, portY).Normalized();
        Vec3 rel = ourPort - targetPort;
        Vec3 p = new(Vec3.Dot(rel, outward), Vec3.Dot(rel, portY), Vec3.Dot(rel, portZ));
        Vec3 v = new(Vec3.Dot(relVel, outward), Vec3.Dot(relVel, portY), Vec3.Dot(relVel, portZ));
        Distance = rel.Length;
        Lateral = System.Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
        ClosingSpeed = -v.X;

        if (AlignOnly)
        {
            Control.TranslationFlags = ThrusterMapFlags.None;
            Status = $"Aligning only: distance {Distance:0.00} m, lateral {Lateral:0.00} m";
            return true;
        }

        Vec3 dvPort = Logic.Step(p, v);
        Vec3 dvCci = outward * dvPort.X + portY * dvPort.Y + portZ * dvPort.Z;

        // Hold translation until pointing reasonably well, otherwise RCS fights the rotation.
        double alignErr = Vec3.Angle(KsaBridge.ThrustAxis(Vehicle), -outward) * MathUtil.Rad2Deg;
        Control.TranslationFlags = alignErr < 5 ? KsaBridge.TranslationFor(Vehicle, dvCci, Logic.Settings.Deadband) : ThrusterMapFlags.None;
        Status = alignErr < 5 ? Logic.Status : $"Aligning ({alignErr:0.0}°)";
        return true;
    }

    private static double Comp(Vec3 a, int i) => i == 0 ? a.X : i == 1 ? a.Y : a.Z;

    private bool PortTick()
    {
        if (DockSent)
        {
            // KSA merges us into the target on its input pass; until then hold still
            Control.TranslationFlags = ThrusterMapFlags.None;
            Status = "Docking...";
            return !_ours!.Docked;
        }
        if (_ours == null || _theirs == null || _target == null || _target.IsDisposed || _ours.Docked || _theirs.Docked || _jA == null)
        {
            Status = _ours?.Docked == true ? "Docked" : "Target port lost";
            Control.TranslationFlags = ThrusterMapFlags.None;
            try { JetPulses.Stop(Vehicle); } catch { }
            ReleaseTarget();
            return false;
        }
        double now = KsaBridge.Now;
        // time warp only while coasting (nothing to fire, last plan): under warp the jets' pulses no longer do what was
        // planned (x25-30 at 500 m with the jets on: it ran away to 100 m/s and was destroyed, 10-16)
        // (the pilot, 10-20: x30 on the coast towards the passive - KSA's most before things break - and x2 at most close
        // in; with nothing firing the path is pure orbit, so the warp costs no precision)
        // (user 11-06: the depot's turn at x2 took ages): with the jets firing up to x10 - the RCS gives its full push up to x10
        // (BURN lines 10-16) once each plan spans the frame (DockJets.Horizon); x1 only within 10 m of the port
        double warpOk = Distance <= CloseWarpM ? 1 : _coast && Distance > 300 ? 30 : MaxJetWarp;
        double warpAuto = Distance <= CloseWarpM ? 1 : _coast || !_aimDone || Distance > 40 ? warpOk : 1;
        if (Universe.GetSimulationSpeed() > warpOk + 0.01)
        {
            Game.WarpPilot.Set(warpOk);
            if (now - _warpWarnAt > 30 && warpOk <= 1) { _warpWarnAt = now; Log.Info($"'{Vehicle.Id}': DOCK time warp back to x1 (within {CloseWarpM:0} m of the port)"); }
        }
        else Game.WarpPilot.Apply(warpAuto, warpOk);
        if (now - _planAt < DockJets.Period) return true;            // the last plan's pulses are still running
        _hz = DockJets.Horizon(now - _planAt);
        _planAt = now;
        _jA.TakeControl(now);
        if (_jB != null && !_jB.V.IsDisposed) _jB.TakeControl(now);
        doubleQuat bA = Vehicle.GetBody2Cci(), bB = _target.GetBody2Cci();
        double3 wA = Vehicle.BodyRates.Transform(bA), wB = _target.BodyRates.Transform(bB);      // CCI, rad/s
        double3 hB = double3.Normalize(double3.Cross(_target.GetPositionCci(), _target.GetVelocityCci()));
        double3 wOrbit = hB * System.Math.Sqrt(_target.Orbit.Parent.Mu / System.Math.Pow(_target.GetPositionCci().Length(), 3));
        doubleQuat holdNow = _holdB.Concatenate(DockJets.Lvlh(_target));

        double3 portA = Vehicle.GetPositionCci() + (_ours.Connector.PositionVehicleAsmb - Vehicle.CenterOfMassAsmb).Transform(bA);
        double3 comB = _target.GetPositionCci();
        double3 portB = comB + (_theirs.Connector.PositionVehicleAsmb - _target.CenterOfMassAsmb).Transform(bB);
        // far off, the target's held attitude (its orbital frame), not its body: it wobbles 0-2 deg on its emergency
        // hold and we turned the whole ship after it from 850 m (~117 t of RCS on the approach, 10-16)
        double farDist = (portA - (_target.GetPositionCci() + (_theirs.Connector.PositionVehicleAsmb - _target.CenterOfMassAsmb).Transform(bB))).Length();
        doubleQuat bRef = farDist > FarM ? holdNow : bB;
        doubleQuat rB = _theirs.Connector.Asmb2VehicleAsmb.Concatenate(bRef);
        // where our body must stand: our connector frame = theirs turned 180 deg about its Z (KSA's mating rule)
        doubleQuat rDes = doubleQuat.CreateFromAxisAngle(double3.UnitZ, System.Math.PI).Concatenate(rB);
        doubleQuat bDes = _ours.Connector.Asmb2VehicleAsmb.Inverse().Concatenate(rDes);
        double3 eA = DockJets.RotationVector(bA, bDes), eB = DockJets.RotationVector(bB, holdNow);
        AttitudeError = eA.Length() * 180 / System.Math.PI;
        double attB = eB.Length() * 180 / System.Math.PI;

        // the target port frame: x out of the target's port
        double3 x = double3.UnitX.Transform(rB), y = double3.UnitY.Transform(rB);
        if (double3.Dot(x, portB - comB) < 0) { x = -x; y = -y; }
        double3 z = double3.Cross(x, y);
        double3 rel = portA - portB;
        // the ports' relative velocity as seen in the target's turning frame (radial out: 0.064 deg/s, 3 cm/s at 30 m)
        // the frame turns with the orbit (the target holds radial out), not with the target's body rate: that jitters
        // (0.05 -> 0.28 deg/s on its emergency pulses) and times kilometres gave +-4 m/s of velocity that was not there
        // - the autopilot chased it and drifted off (10-16, handed over at 900 m)
        double3 relV = Vehicle.GetVelocityCci() + double3.Cross(wA, portA - Vehicle.GetPositionCci())
                     - _target.GetVelocityCci() - double3.Cross(wB, portB - comB) - double3.Cross(wOrbit, rel);
        Vec3 p = new(double3.Dot(rel, x), double3.Dot(rel, y), double3.Dot(rel, z));
        Vec3 v = new(double3.Dot(relV, x), double3.Dot(relV, y), double3.Dot(relV, z));
        Distance = rel.Length();
        Lateral = System.Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
        ClosingSpeed = -v.X;

        if (!_aimDone && AimPassive(now, bB, wOrbit, comB, portB, portA)) return true;

        if (p.X < CaptureAxial && p.X > -0.05 && Lateral < CaptureLateral && AttitudeError < CaptureAttDeg && v.Length < CaptureSpeed)
        {
            DockSent = true;
            Control.TranslationFlags = ThrusterMapFlags.None;
            JetPulses.Stop(Vehicle);
            ReleaseTarget();
            InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData
            {
                Vehicle = Vehicle, DockingPort = _ours, NearbyVehicle = _target, NearbyDockingPort = _theirs, Undock = false,
            });
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': DOCK capture: axial {p.X * 1000:0} mm, lateral {Lateral * 1000:0} mm, att {AttitudeError:0.000} deg (target {attB:0.000}), rel speed {v.Length * 1000:0.0} mm/s -> dock with '{_target.Id}'"));
            Status = "Docking...";
            return true;
        }

        // 1. rotation: we turn onto the mating attitude (the target's, wherever it points)
        // the gentle turn: at 2 deg/s the turning jets pushed it 0.36 m/s along the hull, the way its RCS cannot push
        // back (1.9 mm/s2) - it drifted for minutes (10-16)
        // (1 deg/s beyond 30 m: the 2 deg/s drift came with the approach from behind, now it comes from ahead)
        double3 dwA = _jA.RateChange(eA, wOrbit.Transform(bA.Inverse()), Distance > 1000 ? 2.0 : Distance > 30 ? 1.0 : 0.5);   // 2 deg/s far off: the glide takes out any push the turn gives (10-20)     // the orbit's turn fed forward (not the target's jitter)

        // 2. relative velocity wanted. Close in only lined up: 2 m out of the port while the lateral error is over
        // FinalLateral, then onto it. Parallel hulls only touch when our port passes theirs (x < 0)
        // with a margin: on a bare 5 deg line it flipped between moving and turning-only for minutes, 150 m out (10-16)
        // far off it moves while it finishes its turn (the pilot, 10-20: 3 min turning on the spot at 400 m); the jet
        // solver plans the push and the turn together
        double attOk = Distance < 5 ? 1.0 : Distance < 100 ? 5.0 : 30.0;
        _attOk = _attOk ? AttitudeError < 2 * attOk : AttitudeError < attOk;
        bool translate = !AlignOnly && _attOk;
        double3 dvRel = double3.Zero;
        if (translate)
        {
            // lined up below FinalLateral, no longer above twice that (it hung at 6 cm on the 5 cm line, 10-15 test)
            _lined = _lined ? Lateral < 2 * FinalLateral : Lateral < FinalLateral;
            bool lined = _lined;
            // an approach cone: no closer out of the port than twice the lateral offset (it closed to 2 m of the port's
            // plane 150 m to the side, then slid along the hull for 5 min, 10-16)
            // ...but never back out for it (a lateral drift grew the cone and it backed off at 0.5 m/s, 10-16)
            Vec3 goal = lined ? Vec3.Zero : new Vec3(System.Math.Max(2.0, System.Math.Min(p.X, 2 * Lateral)), 0, 0);
            // slow close in, faster from afar (handed over by the rendezvous kilometres away): the braking law below
            // keeps every speed one the jets can take off in time
            // 30 -> 5 m at 0.2 m/s (0.1 made the last 30 m 5 min); the braking law still caps it to what the jets can stop
            // brisk far off, gentle only in the last metres (the pilot: "slow motion"; conservative at 5-10 m, 10-17)
            // the last 15 m (the precise controller): 0.2 m/s to 5 m, 0.1 to 1 m, 5 cm/s to 0.6 m, 2 cm/s at the end - 3 min
            // -> ~1.5 min with the same 5 cm capture (the pilot, 10-20)
            double vCap = Distance < 0.6 ? 0.02 : Distance < 1 ? 0.05 : Distance < 5 ? 0.10 : Distance < 15 ? 0.20 : Distance < 30 ? 0.30 : Distance < 200 ? 1.0 : 1.5;
            double3[] axes = { x, y, z };
            double3 vDes = double3.Zero;
            for (int i = 0; i < 3; i++)
            {
                double ei = Comp(goal, i) - Comp(p, i);
                if (System.Math.Abs(ei) < 1e-6) continue;                     // on the goal (the cone can make it exact)
                // braking towards the goal along this axis: what our clean mixes really give that way (half of it)
                double3 brake = axes[i] * -System.Math.Sign(ei);
                double aBrake = (Distance > 10 ? 0.7 : 0.5) * _jA.CleanAccel(brake, now);
                double vi = System.Math.Min(vCap, System.Math.Min(0.1 * System.Math.Abs(ei), System.Math.Sqrt(aBrake * System.Math.Abs(ei))));
                vDes += axes[i] * (System.Math.Sign(ei) * vi);
            }
            dvRel = vDes - relV;
            // far off: coast while the velocity is near the wanted one (it fired near 100 % all the way in)
            if (Distance > FarM && dvRel.Length() < FarDeadV) dvRel = double3.Zero;
            _stage = lined ? "Final approach" : "Lining up beside the port";
            // beyond the gate: the glide (the classic autopilot's closing burn, small): one push to the gate point GateM out of the port,
            // coast with nothing firing (time warp), re-aimed only when the prediction misses; the controller above from
            // GlideEndM in (the pilot, 10-17: "warp fast until it has to be precise, ~10 m")
            // the classic autopilot2's docking autopilot (the classic autopilotModuleDockingAutopilot) everywhere but the last MjFineM metres of its
            // DOCKING step, where the precise controller above captures (user 10-20: "como en the classic autopilot2", the ship now has
            // jets in all six directions)
            if (_mj != MjStep.Docking || Distance > MjFineM + 3)        // the classic autopilot brakes to MjFineM: handed over just before
            {
                dvRel = MjDrive(now, p, relV, x, y, z);
                // coast through small drifts far off (the pilot, 10-20: "fires, stops, fires" - each touch dropped x30 to
                // x1); precise only close in
                double dead = Distance > 300 ? 0.20 : Distance > 100 ? 0.10 : FarDeadV;
                if (Distance > FarM && dvRel.Length() < dead) dvRel = double3.Zero;
                _stage = _mj.ToString();
            }
        }
        else
        {
            dvRel = -relV;                                              // hold station while turning
            _stage = "Aligning";
        }

        // the GO / NO-GO hold (HLS): station kept at PollM until the pilot answers
        if (!_pollDone && translate && StarshipControl.IsHls(Vehicle))
        {
            if (!_pollAsked && Distance <= PollM)
            {
                if (!HlsPoll.Open)
                {
                    HlsSolar.Retract(Vehicle, "docking poll");
                    HlsSolar.Retract(_target!, "docking poll");
                    HlsPoll.Ask($"DOCK WITH {_target!.Id}", "Holding here. Every line green, then ACCEPT: on to the port. ABORT: it backs off", now + 900);
                    _pollAsked = true;
                    Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"'{Vehicle.Id}': DOCK hold for GO / NO-GO, {Distance:0} m from the port"));
                }
            }
            if (_pollAsked)
            {
                if (HlsPoll.Open)
                {
                    HlsDockFlow.Checks(Vehicle, _target, HlsPoll.Items, rendezvous: true);
                    if (now > HlsPoll.Deadline) HlsPoll.Reply(false);
                    dvRel = relV.Length() > 0.01 ? -relV : double3.Zero;       // keep station
                    _stage = "Holding for GO / NO-GO";
                }
                else if (HlsPoll.Result == HlsPoll.Answer.Accepted) { _pollDone = true; Log.Info($"'{Vehicle.Id}': DOCK GO: on to the port"); }
                else
                {
                    Log.Info($"'{Vehicle.Id}': DOCK NO-GO at {Distance:0} m: backing off");
                    Control.TranslationFlags = ThrusterMapFlags.None;
                    try { JetPulses.Stop(Vehicle); } catch { }
                    var from = _target!;
                    ReleaseTarget();
                    HlsDockFlow.RetreatWhenFree(Vehicle, from);
                    Status = "Docking aborted (NO-GO): backing off";
                    return false;
                }
            }
        }

        // coasting far off: on the wanted velocity, lined up and still - nothing fires (and time warp is allowed above)
        _coast = translate && Distance > FarM && dvRel.Length() < 1e-9 && AttitudeError < 0.5 && dwA.Length() < 0.0005;
        // 3. one plan for both: pulse milliseconds per thruster group
        if (_coast) _jA.Pulse = new double[_jA.Jets.Count];
        else DockJets.Solve(_jA, null, dvRel, translate ? 1.0 : 0.5, dwA, double3.Zero, _hz);
        // many groups at once far off: what was asked and what the mix gives (10-20 23:26: ~14 groups at 100 % every few
        // seconds at a steady 2 m/s, ~8 t in 150 s, the net push ~0)
        if (!_coast && Distance > FarM && now - _jetDiagAt >= 1.0)
        {
            int on = 0; double sum = 0;
            foreach (double pl in _jA.Pulse) if (pl > 0) { on++; sum += pl; }
            if (on >= 6)
            {
                _jetDiagAt = now;
                var eff = _jA.Effect(_jA.Pulse);
                Log.Debug(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"'{Vehicle.Id}': DOCK JETDIAG {_stage} {Distance:0} m: {on} groups, {sum / DockJets.Period:0.0} group-periods; asked dv {double3.Dot(dvRel, x):0.000} {double3.Dot(dvRel, y):0.000} {double3.Dot(dvRel, z):0.000} m/s, dw {dwA.Length() * 180 / System.Math.PI:0.0000} deg/s; mix gives dv {double3.Dot(eff.Dv, x):0.0000} {double3.Dot(eff.Dv, y):0.0000} {double3.Dot(eff.Dv, z):0.0000}, dw {eff.Dw.Length() * 180 / System.Math.PI:0.0000} deg/s"));
            }
        }
        _jA.Fire(_hz);
        // the target (the receiver, low on propellant: its RCS burns the main tanks' methalox) fires nothing; only in an
        // emergency - turning faster than 0.05 deg/s or 2 deg off the attitude it had - it stops the turn, no push
        if (_jB != null)
        {
            double rateB = (wB - wOrbit).Length() * 180 / System.Math.PI;              // against the orbital frame
            // in: turning or off; out only back near the held attitude and still (it sat on the 2 deg line, pulsing
            // every ~50 s, 10-16)
            bool emergency = _targetEmergency ? attB > 0.5 || rateB > 0.01 : rateB > TargetEmergencyRateDeg || attB > TargetEmergencyAttDeg;
            if (emergency)
            {
                if (!_targetEmergency) Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"'{Vehicle.Id}': DOCK target EMERGENCY hold: turning {rateB:0.000} deg/s, {attB:0.00} deg off"));
                DockJets.Solve(_jB, null, double3.Zero, 4.0, _jB.RateChange(eB, wOrbit.Transform(bB.Inverse())), double3.Zero, _hz);
                _jB.Fire(_hz);
            }
            else if (_targetEmergency)
            {
                _jB.Pulse = new double[_jB.Jets.Count];
                _jB.Fire();
                Log.Info($"'{Vehicle.Id}': DOCK target steady again, jets off");
            }
            _targetEmergency = emergency;
        }
        Status = $"{_stage}: out {p.X:0.000} m, lateral {Lateral:0.000} m, closing {-v.X:0.000} m/s, att {AttitudeError:0.00}° (target {attB:0.00}°)";
        if (now - _lastLog >= 2) LogState(now, p, v, attB, x, y, z);
        return true;
    }

    /// <summary>Docking start: the passive turns its port straight onto us (the least turn from where it points) while we
    /// hold still; it then holds that attitude in its orbital frame. Going round it on our jets was the costly way - after a
    /// load it sat 300 m behind the port with nothing to do (10-22). True while it turns.</summary>
    private bool AimPassive(double now, doubleQuat bB, double3 wOrbit, double3 comB, double3 portB, double3 portA)
    {
        var t = _target!;
        double3 n = double3.UnitX.Transform(_theirs!.Connector.Asmb2VehicleAsmb.Concatenate(bB));
        if (double3.Dot(n, portB - comB) < 0) n = -n;
        double3 toUs = portA - comB;
        double dist = toUs.Length();
        double off = System.Math.Acos(System.Math.Clamp(double3.Dot(n, toUs / dist), -1, 1)) * 180 / System.Math.PI;
        // close in a turn would swing its hull into us: there the the classic autopilot steps go round instead
        double room = BoxSize(Vehicle) + BoxSize(t) + 20;
        if (double.IsNaN(_aimSince))
        {
            if (off < AimFromDeg || dist < room || _jB == null) { _aimDone = true; return false; }
            double3 axis = double3.Cross(n, toUs / dist);
            double ang = off * System.Math.PI / 180;
            axis = axis.Length() > 1e-9 ? double3.Normalize(axis) : double3.Normalize(double3.Cross(n, double3.UnitX.Transform(bB)));
            // held in its orbital frame: the line to us stays put there while we hold station
            // the sense that really brings the port onto the line to us (not trusting the quaternion convention)
            doubleQuat qa = doubleQuat.CreateFromAxisAngle(axis, ang), qb = doubleQuat.CreateFromAxisAngle(axis, -ang);
            doubleQuat q = double3.Dot(n.Transform(qa), toUs) >= double3.Dot(n.Transform(qb), toUs) ? qa : qb;
            _aimWant = bB.Concatenate(q).Concatenate(DockJets.Lvlh(t).Inverse());
            _aimSince = now;
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': DOCK the passive turns its port onto us first: {off:0} deg off, {dist:0} m away"));
        }
        double3 e = DockJets.RotationVector(bB, _aimWant.Concatenate(DockJets.Lvlh(t)));
        double err = e.Length() * 180 / System.Math.PI;
        double rate = (t.BodyRates.Transform(bB) - wOrbit).Length() * 180 / System.Math.PI;
        if (err < 0.5 && rate < 0.01 || now - _aimSince > AimMaxS)
        {
            _jB!.Pulse = new double[_jB.Jets.Count]; _jB.Fire();
            // it holds this attitude in its orbital frame from here
            _holdB = bB.Concatenate(DockJets.Lvlh(t).Inverse());
            _aimDone = true;
            _mj = MjStep.Init;
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': DOCK passive {(err < 0.5 ? "faces us" : "turn timed out")}: port {off:0.0} deg off the line to us, {now - _aimSince:0} s"));
            return false;
        }
        DockJets.Solve(_jB!, null, double3.Zero, 4.0, _jB!.RateChange(e, wOrbit.Transform(bB.Inverse()), 1.0), double3.Zero, _hz);
        _jB.Fire(_hz);
        // we stay where we are meanwhile (only a real drift is stopped): centre to centre in the orbital frame - its port
        // swings with the turn
        double3 relC = Vehicle.GetVelocityCci() - t.GetVelocityCci() - double3.Cross(wOrbit, Vehicle.GetPositionCci() - comB);
        double3 dv = relC.Length() > FarDeadV ? -relC : double3.Zero;
        DockJets.Solve(_jA!, null, dv, 1.0, double3.Zero, double3.Zero, _hz);
        _jA!.Fire(_hz);
        _stage = "Passive turning";
        Status = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Passive turning its port onto us: {err:0.0} deg to go");
        return true;
    }

    /// <summary>The target's turn rate against the local orbital frame (deg/s).</summary>
    private double TargetRateRelDeg()
    {
        var t = _target!;
        double3 h = double3.Normalize(double3.Cross(t.GetPositionCci(), t.GetVelocityCci()));
        double3 wOrbit = h * System.Math.Sqrt(t.Orbit.Parent.Mu / System.Math.Pow(t.GetPositionCci().Length(), 3));
        return (t.BodyRates.Transform(t.GetBody2Cci()) - wOrbit).Length() * 180 / System.Math.PI;
    }

    private static string Groups(DockJets j)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < j.Pulse.Length; i++) if (j.Pulse[i] > 0) sb.Append(System.FormattableString.Invariant($"{i}:{j.Pulse[i] * 1000:0} "));
        return sb.Length == 0 ? "-" : sb.ToString().TrimEnd();
    }

    private void LogState(double now, Vec3 p, Vec3 v, double attB, double3 x, double3 y, double3 z)
    {
        string ng = "";
        if (double.IsFinite(_ngT))
        {
            double dtn = now - _ngT, mu = Vehicle.Orbit.Parent.Mu;
            double3 rA = Vehicle.GetPositionCci(), rB2 = _target!.GetPositionCci();
            double3 gA = -rA * (mu / System.Math.Pow(rA.Length(), 3)), gB = -rB2 * (mu / System.Math.Pow(rB2.Length(), 3));
            double3 aA = (Vehicle.GetVelocityCci() - _ngVA) / dtn - gA, aB = (_target.GetVelocityCci() - _ngVB) / dtn - gB;
            ng = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $", nongrav A {double3.Dot(aA, x):0.000} {double3.Dot(aA, y):0.000} {double3.Dot(aA, z):0.000} B {double3.Dot(aB, x):0.000} {double3.Dot(aB, y):0.000} {double3.Dot(aB, z):0.000} m/s2");
        }
        _ngT = now; _ngVA = Vehicle.GetVelocityCci(); _ngVB = _target!.GetVelocityCci();
        _lastLog = now;
        {
            doubleQuat bA = Vehicle.GetBody2Cci(), bB = _target.GetBody2Cci();
            double3 ya = double3.UnitY.Transform(bA), yb = double3.UnitY.Transform(bB), xa = double3.UnitX.Transform(bA);
            double3 outA = double3.UnitX.Transform(_ours!.Connector.Asmb2VehicleAsmb.Concatenate(bA));
            ng += string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $", axes A +Y {double3.Dot(ya, x):0.00} {double3.Dot(ya, y):0.00} {double3.Dot(ya, z):0.00} +X {double3.Dot(xa, x):0.00} {double3.Dot(xa, y):0.00} {double3.Dot(xa, z):0.00} B +Y {double3.Dot(yb, x):0.00} {double3.Dot(yb, y):0.00} {double3.Dot(yb, z):0.00}, A port X {double3.Dot(outA, x):0.00} {double3.Dot(outA, y):0.00} {double3.Dot(outA, z):0.00}");
        }
        Log.Debug(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"'{Vehicle.Id}': DOCK {_stage}: p {p.X:0.00} {p.Y:0.00} {p.Z:0.00} m, v {v.X:0.000} {v.Y:0.000} {v.Z:0.000} m/s, att {AttitudeError:0.00} deg (target {attB:0.000} deg, rate vs orbit frame {TargetRateRelDeg():0.0000} deg/s), jets {Groups(_jA!)} target {(_jB != null ? Groups(_jB) : "-")}{ng}"));
    }

    /// <summary>Our docking port and the target's: the active (animated) hardware on our side if there is one, on
    /// theirs the targeted part's port, else a free one of the other gender (name _M/_F), else any free one.</summary>
    private bool TryPorts(out DockingPort? ours, out DockingPort? theirs, out Vehicle? target, out string error)
    {
        ours = theirs = null;
        target = Vehicle.Target as Vehicle;
        error = "";
        if (target == null) { error = "Select a target vessel with a docking port"; return false; }
        if (target.Orbit.Parent != Vehicle.Orbit.Parent) { error = "Target orbits a different body"; return false; }
        foreach (DockingPort d in Vehicle.Parts.DockingPorts.Modules)
        {
            if (d.Docked) continue;
            // the active refuelling hardware first (the HLS tank, the old ship parts _M), then any other animated port (the HLS nose-tip
            // port has a cover clip and would otherwise win when listed first, 10-30)
            if (ours == null || PortRank(d.Parent.FullPart) > PortRank(ours.Parent.FullPart)) ours = d;
        }
        if (ours == null) { error = "No free docking port on this vehicle"; return false; }
        if (Vehicle.TargetPart != null)
        {
            var span = Vehicle.TargetPart.SubtreeModules.Get<DockingPort>();
            if (span.Length > 0 && !span[0].Docked) theirs = span[0];
        }
        if (theirs == null)
        {
            bool wantF = Gender(ours.Parent.FullPart) == 'M';
            foreach (DockingPort d in target.Parts.DockingPorts.Modules)
            {
                if (d.Docked) continue;
                char g = Gender(d.Parent.FullPart);
                if (theirs == null || (wantF && g == 'F' && Gender(theirs.Parent.FullPart) != 'F')) theirs = d;
            }
        }
        if (theirs == null) { error = "No free docking port on the target"; return false; }
        return true;
    }

    private bool IsActive(Part part)
    {
        if (Gender(part) == 'M') return true;
        foreach (KeyframeAnimationModule a in Vehicle.Parts.Modules.Get<KeyframeAnimationModule>())
            if (a.Parent.FullPart == part) return true;
        return false;
    }

    private int PortRank(Part part) => Gender(part) == 'M' ? 2 : IsActive(part) ? 1 : 0;

    private static char Gender(Part part)
    {
        string id = part.Template?.Id ?? "";
        return IsActiveHardware(id) ? 'M' : id.EndsWith("_F", StringComparison.Ordinal) ? 'F' : '?';
    }

    /// <summary>A part carrying ACTIVE docking hardware (the arms that reach out): the old ship parts's _M part, or the HLS V3 tank,
    /// which has the same hardware built in (tools/hls/build_hls.py).</summary>
    internal static bool IsActiveHardware(string id) =>
        id.EndsWith("_M", StringComparison.Ordinal) || id == "KJHLS_TANK";

    /// <summary>The active hardware's animation (the old ship parts "Docking": the two drogues swing out, then their nubs extend).</summary>
    private bool _hwWaitArrays;

    private void DeployHardware(Part part, bool open)
    {
        // the HLS's two back solar arrays hang over this hardware: its arms swing out to r 6.2 through them (10-26)
        if (open && !HlsSolar.Stowed(Vehicle))
        {
            HlsSolar.Retract(Vehicle, "docking hardware needs them in");
            _hwWaitArrays = true;
            Log.Warn($"'{Vehicle.Id}': DOCK hardware kept in - the HLS solar arrays are out (retracting, 120 s)");
            return;
        }
        // the passive's too (the depot): the arms reach across its docking side
        if (open && Vehicle.Target is Vehicle passive && !HlsSolar.Stowed(passive))
        {
            HlsSolar.Retract(passive, "the active ship is docking");
            _hwWaitArrays = true;
            Log.Warn($"'{Vehicle.Id}': DOCK hardware kept in - the target's solar arrays are out (retracting)");
            return;
        }
        foreach (KeyframeAnimationModule a in Vehicle.Parts.Modules.Get<KeyframeAnimationModule>())
        {
            if (a.Parent.FullPart != part) continue;
            // the HLS tank also animates its QD hatch: only its docking hardware here
            if (part.Template?.Id == "KJHLS_TANK" && !(a.TemplateId ?? "").EndsWith("_Dock", StringComparison.Ordinal)) continue;
            a.TimeGoal = open ? a.Shared.Duration : 0;
            Log.Info($"'{Vehicle.Id}': DOCK hardware {(open ? "out" : "in")} ({a.Shared.Duration:0.0} s)");
        }
    }

    private bool TryPortGeometry(out Vec3 ourPort, out Vec3 targetPort, out Vec3 outward, out Vec3 portY, out Vec3 relVel, out string error)
    {
        ourPort = targetPort = outward = portY = relVel = Vec3.Zero;
        if (Vehicle.Target is not Vehicle tv)
        {
            error = "Select a target vessel (and one of its docking ports)";
            return false;
        }
        if (tv.Orbit.Parent != Vehicle.Orbit.Parent)
        {
            error = "Target orbits a different body";
            return false;
        }
        Part? tp = Vehicle.TargetPart;
        Vec3 targetCom = KsaBridge.V(tv.GetPositionCci());
        doubleQuat tBody2Cci = tv.GetBody2Cci();
        if (tp != null)
        {
            Vec3 offset = KsaBridge.V((tp.PositionVehicleAsmb - tv.CenterOfMassAsmb).Transform(tBody2Cci));
            targetPort = targetCom + offset;
            doubleQuat dock2Cci = VehicleReferenceFrameEx.GetDock2Cci(tBody2Cci, tp.Asmb2VehicleAsmb);
            Vec3 x = KsaBridge.V(double3.UnitX.Transform(dock2Cci)).Normalized();
            portY = KsaBridge.V(double3.UnitY.Transform(dock2Cci)).Normalized();
            // The port faces away from its own vehicle.
            outward = Vec3.Dot(x, offset) >= 0 ? x : -x;
        }
        else
        {
            targetPort = targetCom;
            Vec3 toUs = KsaBridge.V(Vehicle.GetPositionCci()) - targetCom;
            outward = toUs.Normalized();
            portY = outward.AnyPerpendicular();
        }
        Vec3 ourCom = KsaBridge.V(Vehicle.GetPositionCci());
        ourPort = ourCom + KsaBridge.V(Vehicle.HelmOriginBody.Transform(Vehicle.GetBody2Cci()));
        relVel = KsaBridge.V(Vehicle.GetVelocityCci()) - KsaBridge.V(tv.GetVelocityCci());
        error = "";
        return true;
    }
}
