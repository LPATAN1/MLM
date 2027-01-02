using System;
using System.Globalization;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

public enum LandingPhase
{
    Idle,
    Deorbit,
    Boostback,
    Coast,
    Correction,
    EntryBurn,
    LandingBurn,
    Terminal,
    Hover,
    Touchdown,
    Landed,
    Aborted,
}

public struct LandingDiagnostics
{
    public string Status;
    public bool HasImpact;
    public Vec3 ImpactEpoch;
    public double ImpactTime;
    public double ImpactSpeed;
    public double Miss;
    public double MissAlongTrack;
    public double MissCrossTrack;
    public double BoostbackDv;
    public double RequiredAccel;
    public double AvailableAccel;
    public double TimeToGo;
    public double HeightAbovePad;
    public double HeightBottom;
    /// <summary>Estimated steady side push in the terminal phase (m/s^2), ship catch.</summary>
    public double LateralBias;
    public double HeightAboveGround;
    public double VerticalSpeed;
    public double LateralDistance;

    /// <summary>Powered phases: lateral thrust scale for the lean aerodynamics (1 = none, negative = lean away).</summary>
    public double LeanFactor;
    public double LateralSpeed;
    public double AirSpeed;
    public double Ballistic;
    public double DeltaVLeft;
    public double DeltaVReserve;
    public double CommandThrottle;
    public double CommandTiltDeg;
    public double StopDistance;

    /// <summary>Predicted height at which a braking burn started now would reach the gate speed.</summary>
    public double PredictedStopHeight;

    public bool HoverCapable;
    public double DynamicPressure;
    public bool Diverted;
    public bool Feasible;
    public bool DragMeasured;
    public double TailTau;

    /// <summary>Horizontal miss vector (impact - site) of the last prediction.</summary>
    public Vec3 MissVector;

    public double FinTiltDeg;
    public double FinAuthority;

    /// <summary>Commanded lateral aerodynamic acceleration during the glide (m/s^2).</summary>
    public double AeroCommand;

    /// <summary>Lift over drag measured (belly flop), given to the predictor.</summary>
    public double LiftRatio;

    /// <summary>Lateral aerodynamic acceleration measured along the command (m/s^2).</summary>
    public double AeroAchieved;

    /// <summary>Learned fraction of the modelled steering authority the vehicle really achieves (0..1.2).</summary>
    public double AeroEfficiency;

    /// <summary>Miss distance the glide can still remove before impact (m).</summary>
    public double GlideReach;

    /// <summary>Starship belly-first angle of attack commanded (deg).</summary>
    public double BellyAoA;
    /// <summary>Bank of the belly-first entry (deg; hull lift rolled about the air velocity).</summary>
    public double BankDeg;

    /// <summary>Along-track reach of the entry drag modulation (km between flattest and steepest AoA).</summary>
    public double DragModRange;

    /// <summary>Learned angular acceleration of the attitude control (deg/s^2).</summary>
    public double AgilityAccelDeg;

    /// <summary>Measured delay between an attitude command and the vehicle following it (s).</summary>
    public double TrackLag;
}

/// <summary>
/// Autonomous booster/lander landing guidance:
/// DEORBIT (if orbital) → BOOSTBACK → COAST (+corrections) → ENTRY BURN → LANDING BURN → TERMINAL/HOVER → TOUCHDOWN.
///
/// Pure logic: it consumes <see cref="VehicleState"/> snapshots and produces <see cref="GuidanceCommand"/>s.
/// The same class flies the offline simulator and the real game.
/// </summary>
public sealed class LandingGuidance
{
    private readonly TrajectoryPredictor _predictor = new();
    private readonly ImpactTargeting _targeting;

    public LandingSettings Settings { get; set; }
    public LandingPhase Phase { get; private set; } = LandingPhase.Idle;
    public EventLog Events { get; } = new();
    public LandingDiagnostics Diag;

    public bool IsActive => Phase is not (LandingPhase.Idle or LandingPhase.Landed or LandingPhase.Aborted);

    /// <summary>
    /// Set by the host when aerodynamic steering (grid fins) is working: the coast then relies on it
    /// instead of engine correction burns.
    /// </summary>
    public bool AeroSteeringActive { get; private set; }

    /// <summary>Set by the host: the vehicle has working aerodynamic steering (grid fins).</summary>
    public bool AeroSteeringAvailable { get; set; }

    /// <summary>Belly flop: below <see cref="FinalBellyHeadingHeight"/> (m above the pad) the nose turns to point along this
    /// horizontal direction (NaN = off). A tower catch points it out along the chopsticks (after the flip the quick
    /// disconnect faces the tower); the flip kicks the ship along its nose, out to the catch point.</summary>
    public Vec3 FinalBellyHeading { get; set; } = new(double.NaN, double.NaN, double.NaN);
    public double FinalBellyHeadingHeight { get; set; }
    /// <summary>Below this height the final heading is held whatever the miss; between it and FinalBellyHeadingHeight only
    /// once the miss across that heading is under FinalBellyCrossTolerance (the hull glides along its axis: locked early, a
    /// miss across the arms could no longer be steered out - 88 m left in the 10-03 drop test).</summary>
    public double FinalBellyLockHeight { get; set; }
    public double FinalBellyCrossTolerance { get; set; } = 20;
    /// <summary>Ship belly flop steered by convergence, not heights (user 10-13: "se tiene que empezar a centrar desde que
    /// empieza la caída en panza"). Measured on 20 drops: flat on its belly the ship is pushed only ALONG its nose (angle of
    /// attack; R2 0.6-0.99, gain ~1, lag 1.4 s free) and not at all across it (R2 0.01, gain 0.1). So it keeps turning its nose
    /// onto the miss from the start of the fall down to FinalBellyMinMiss, and the nose goes out along the chopsticks only
    /// once the miss across them is under FinalBellyCrossTolerance - or when the turn would no longer finish before the
    /// burn. The fixed 3000 / 1500 m lock left 20-40 m across the arms that nothing could steer out any more.</summary>
    public bool FinalBellyByConvergence { get; set; }
    public double FinalBellyMinMiss { get; set; } = 30;
    /// <summary>Height above the pad of the landing-burn ignition the turn must be finished by (m).</summary>
    public double FinalBellyTurnDoneHeight { get; set; } = 600;
    /// <summary>Measured belly-flop response (20 drops, 29 000 samples, sd 0.02-0.18): sideways acceleration along the nose
    /// = this x q (kPa) x (90 deg - angle of attack), linear from 58 to 110 deg; nothing across the nose at any sideslip.</summary>
    public double BellyAlongGainPerDegKpa { get; set; } = 0.05;
    private bool _finalLocked, _stopReserveLogged;
    private double _stepTime;

    /// <summary>Terminal descent between the closing chopsticks: no more steering to the centre (the arms centre it), only
    /// the sideways speed it still has is braked, gently.</summary>
    public bool FreezeLateral { get; set; }

    /// <summary>Tilt limit of the terminal descent (deg, 0 = the settings').</summary>
    public double TerminalMaxTiltDeg { get; set; }

    /// <summary>Scale on the terminal position gain (1 = as tuned). A Starship turns slowly: at full gain it swung 10 m
    /// past the centre of the arms and back while holding above them (10-03 17:22 drop).</summary>
    public double TerminalPosGainScale { get; set; } = 1.0;

    /// <summary>Scale on the terminal lead (prediction of the lateral velocity over the attitude lag). A Starship tilts
    /// slowly: it swung 0.7 -> 5.6 m past the centre and back above the arms (10-03 21:3x drop).</summary>
    public double TerminalLeadScale { get; set; } = 1.0;

    /// <summary>Set by the host: not lined up yet (e.g. a ship's catch pins not facing the arms) - hold at the catch
    /// entry gate as if off-centre.</summary>
    public bool CatchAlignHold { get; set; }

    /// <summary>Tower catch: the arms wait (the vehicle off their limits along them): hover where it is, the lateral law
    /// carries on centring.</summary>
    public bool HoldForArms { get; set; }

    /// <summary>Landing burn's sideways speed limit (m/s) and braking factor (share of the lateral authority), when set
    /// (0 = the terminal's ApproachSpeed and 0.3). A ship catch takes the belly flop's +-15 m error out in the burn, high
    /// up, instead of hovering it out next to the arms at the terminal's 2 m/s.</summary>
    public double BurnLateralSpeed { get; set; }

    /// <summary>Ship catch, while it flips: most lean across the arms (deg), 0 = no limit.</summary>
    public double FlipAcrossLeanMaxDeg { get; set; }

    /// <summary>Every term of the landing burn's sideways law this step (empty when it did not run): for the log.</summary>
    public string BurnLawDiag { get; private set; } = "";
    public double BurnBrakeFactor { get; set; }
    /// <summary>Ship catch burn: share of the attitude-lag braking kept while it still has to go out along the arms (1 = all).</summary>
    public double BurnOutwardLagScale { get; set; } = 1;
    /// <summary>Ship catch burn: sideways speed limit across the arms (m/s, 0 = none).</summary>
    public double BurnAcrossSpeed { get; set; }
    /// <summary>Ship catch burn: lean asked from the ship's measured sideways response (gimbals + air, learnt in flight)
    /// instead of thrust x sin(lean) alone. See <see cref="ShipLean"/>.</summary>
    public bool BurnResponseModel { get; set; }
    /// <summary>Ship catch burn: braking towards the target capped at this x the deceleration that stops on it (0 = off).</summary>
    public double BurnBrakeCapScale { get; set; }
    /// <summary>Ship catch burn: once the hard stop starts within the attitude time, the lean is sized for its thrust.</summary>
    public bool BurnLeanForStop { get; set; }
    /// <summary>Ship catch burn: in the hard stop, a zero-velocity intercept of the target over the time to the gate.</summary>
    public bool BurnStopIntercept { get; set; }
    /// <summary>Ship catch burn: lean limit (deg) after the flip and before the hard stop (0 = none).</summary>
    public double BurnFloorLeanMaxDeg { get; set; }
    /// <summary>Ship catch burn: sideways braking (m/s2) it really gets at the end of the burn and in the terminal descent
    /// (measured 1.8-2 m/s2, 10-13 drops); caps the speed towards the target so it stops on it (0 = off).</summary>
    public double BurnStopBrakeAccel { get; set; }

    private bool FinalHeadingActive(in Kin k)
    {
        // only near the site: HPad is the height over the site's level plane, and far away the curvature puts the ship
        // below it (1000+ km out at 120 km up, HPad < 0) - in the 10-04 13:59 flight the final heading and the RCS across
        // push ran through the whole entry, flipping every few seconds
        if (!(FinalBellyHeading.IsFinite && FinalBellyHeading.LengthSquared > 0.5) || !k.NearSite
            || k.HPad >= FinalBellyHeadingHeight) return false;
        if (FinalBellyByConvergence)
        {
            if (_finalLocked) return true;
            Vec3 axC = FinalBellyHeading.RejectFrom(k.LocalUp);
            if (axC.LengthSquared < 1e-6 || !_lastEval.Valid) return false;
            axC = axC.Normalized();
            double acrossC = _lastEval.Miss.RejectFrom(k.LocalUp).RejectFrom(axC).Length;
            // time left to the burn vs the time the turn still needs (at the yaw rate, plus 6 s to settle)
            Vec3 cur = _bellyHeading.IsFinite ? _bellyHeading.RejectFrom(k.LocalUp) : Vec3.Zero;
            double turn = cur.LengthSquared > 1e-6 ? Vec3.Angle(cur.Normalized(), axC) * MathUtil.Rad2Deg : 180;
            double rate = System.Math.Max(Settings.HullGlideYawRateDeg, 8);
            double tLeft = (k.HPad - FinalBellyTurnDoneHeight) / System.Math.Max(-k.VUp, 1);
            // not while it is still settling into the belly flop: turning during the 180 -> 88 deg pitch-over threw it
            // 1-1.6 m/s2 sideways and the miss grew 154 -> 378 m (10-13 07:48 drop)
            bool flat = double.IsFinite(_aoaFlown) && System.Math.Abs(_aoaFlown - Settings.BellyFlopAoADeg) < 12;
            if (flat && acrossC < FinalBellyCrossTolerance || tLeft < turn / rate + 6)
            {
                _finalLocked = true;
                Event(_stepTime, $"belly flop: nose out along the chopsticks from {k.HPad:0} m ({acrossC:0.0} m across them, {turn:0} deg to turn, {tLeft:0} s to the burn)");
            }
            return _finalLocked;
        }
        if (k.HPad < FinalBellyLockHeight || !_lastEval.Valid) return true;
        Vec3 ax = FinalBellyHeading.RejectFrom(k.LocalUp);
        if (ax.LengthSquared < 1e-6) return true;
        Vec3 m = _lastEval.Miss.RejectFrom(k.LocalUp);
        double across = m.RejectFrom(ax.Normalized()).Length;
        return across < FinalBellyCrossTolerance;
    }

    /// <summary>Powered and upright (flip, landing burn, terminal): the belly is rolled to face this horizontal direction
    /// (NaN = the roll is left as it is). A ship tower catch sets the chopsticks' outward axis: belly out, quick disconnect
    /// to the tower, flaps and catch pins facing the two arms.</summary>
    public Vec3 UprightBellyAxis { get; set; } = new(double.NaN, double.NaN, double.NaN);

    /// <summary>Set by the host: lateral acceleration the fins can produce right now (m/s^2).</summary>
    public double AeroAuthority { get; set; }

    /// <summary>Host: hull lift over KSA drag of the belly-first ship at (angle of attack deg, air speed m/s), at no bank;
    /// null = no hull lift (KSA bodies do not lift). Enables bank steering of the entry (Settings.BankSteering).</summary>
    public System.Func<double, double, double>? HullLiftOverDrag { get; set; }

    private bool Banking => Settings.BellyFlop && Settings.BankSteering && HullLiftOverDrag != null;

    /// <summary>Set to hold a hover at <see cref="LandingSettings.HoverHeight"/> until <see cref="RequestTouchdown"/>.</summary>
    public bool HoverHold { get; private set; }

    /// <summary>True when the guidance gave up on the requested site and lands at a reachable point instead.</summary>
    public bool Diverted { get; private set; }

    private Vec3 _divertEpoch;
    private double _divertTime;

    private double _ballistic = double.NaN;
    private double _lastPredictTime = double.NegativeInfinity;
    private ImpactTargeting.Result _lastEval;
    private Vec3 _boostDv;
    private double _bestMiss;
    private int _stall;
    private double _phaseStart;
    private double _hoverStart = double.NaN;
    private bool _hoverDone;
    private double _translateStart = double.NaN;
    private double _touchdownStart = double.NaN;
    private double _lastThrottle;
    private int _corrections;
    private double _corrWantSince = double.NaN;
    private double _glideWeakAt = double.NegativeInfinity;
    private double _prior, _priorMass = double.NaN;
    private double _betaWeight;
    private double _lastThrustTime = double.NegativeInfinity;
    private int _solveFailures;
    private bool _entryDone;
    private bool _boostBurning;
    private double _lastCorrectionEnd = double.NegativeInfinity;
    private double _boostCutAt = double.NegativeInfinity;
    private double _tailTau = 0.15;
    private int _tailSamples;
    private bool _tailLearning;
    private double _tailA0;
    private double _tailAccum;
    private double _tailEnd;
    private Vec3 _tailAxis;
    private bool _deorbitBurning;
    private double _deorbitTargetSpeed;
    private bool _forceIgnition;
    private double _lastTime = double.NaN;
    private double _lastStopCheck = double.NegativeInfinity;
    private double _lastFalseContact = double.NegativeInfinity;

    // Attitude agility learned from how fast the thrust axis really turns (big boosters rotate slowly; lateral
    // control must be slower than that or it oscillates). Priors are deliberately conservative.
    private Vec3 _prevAxis;
    private double _omegaF;
    private double _agilityAccel = 4 * MathUtil.Deg2Rad;
    private double _agilityRate = 8 * MathUtil.Deg2Rad;
    private double _agilityTime = double.NaN;
    private const double TuneKv = 1.6;      // terminal lateral velocity gain x attitude time
    private const double TuneKp = 0.45;     // position gain as a fraction of the velocity gain
    private const double TuneLead = 0.8;    // lead (x attitude time) on the predicted lateral velocity
    private const double TuneFinal = 8;     // hoverslam: below this height only sideways speed is taken out
    private Vec3 _lastCmdDir;
    private double _lastCmdTime;
    private Vec3 _prevCmdDir;
    private double _trackLag = 0.3;          // measured command -> attitude lag (s)
    private double _gainScale = 1.0;         // lowered when the lateral loop is caught orbiting the target
    private double _orbitSince = double.NaN;
    private double _holdSince = double.NaN;
    private bool _lowFuelAnnounced;
    private double _contactSince = double.NaN;
    private double _translateHeight = 15.0;
    private double _termInt, _termLastT = double.NaN;
    private double _translateHeight0 = double.NaN;
    private bool _aeroFlipAnnounced;
    private double _turnBestToGo = double.PositiveInfinity;   // correction: smallest angle to the burn so far
    private double _turnBestAt;
    private double _deorbitPrevAlong = double.NaN;
    private double _deorbitStart, _deorbitStartSpeed;
    private bool _deorbitVector;
    private Vec3 _deorbitTargetV, _deorbitGAcc, _deorbitDv;
    private double _deorbitLastT, _deorbitDvNormal;

    /// <summary>
    /// Deorbit burn as a full velocity change: the retrograde part that puts the periapsis at the ground plus the
    /// correction (ImpactTargeting.Solve, iterated) that nulls the along- and cross-track miss. A purely retrograde
    /// burn left the pilot's ship 77 km across the track and it came down 81 km from the target.
    /// </summary>
    /// <summary>Deorbit windows let go because the ship never turned to the burn.</summary>
    public int DeorbitWindowsMissed { get; private set; }
    private double _deorbitPlanOkAt;                  // the last time the plan still reached the site

    private bool PlanVectorDeorbit(PlanetModel planet, Vec3 site, in Kin k, out Vec3 dv, out double dvNormal)
    {
        dv = Vec3.Zero;
        dvNormal = 0;
        Vec3 vHoriz = k.V.RejectFrom(k.LocalUp);
        double rc = k.R.Length;
        double rp = planet.Radius + planet.AtmosphereHeight * (Settings.BellyFlop ? 0.0 : Settings.DeorbitPeriapsisFraction);
        double vTarget = System.Math.Sqrt(2 * planet.Mu * rp / (rc * (rc + rp)));
        Vec3 vCand = k.V - vHoriz.Normalized() * (vHoriz.Length - vTarget);
        // cross-track by the orbit-normal component, solved on its own (secant): a joint Gauss-Newton step is damped by
        // the along-track sensitivity, hundreds of times larger, and gave 15 m/s where ~100 were needed (77 km off)
        // ... and the along-track by the retrograde amount: turning the plane moves the impact along the track too
        // (+130 km for 95 m/s across), so the two are solved alternately
        Vec3 normal = Vec3.Cross(k.R, k.V).Normalized();
        Vec3 r0 = k.R, v0 = k.V, hDir = vHoriz.Normalized();
        double hSpeed = vHoriz.Length;
        // The plane is turned by ROTATING the horizontal velocity (angle th towards the orbit normal), its speed set by
        // the along-track solve. Adding a normal component instead also sped the ship up: at the 894 m/s bound the orbit
        // no longer reached the ground, the prediction failed and the plan fell back to 0 m/s across (the pilot's 18:47
        // flight: retrograde only, tower 276 km off the track, down 424 km away).
        Vec3 VelocityFor(double vEnd, double th) => v0 - hDir * hSpeed + (hDir * System.Math.Cos(th) + normal * System.Math.Sin(th)) * vEnd;
        (double along, double cross) Miss(double vEnd, double th)
        {
            var e = _targeting.Evaluate(planet, r0, VelocityFor(vEnd, th), BallisticCoefficient, site, 0);
            return e.Valid ? (e.MissAlongTrack, e.MissCrossTrack) : (double.NaN, double.NaN);
        }
        double thCap = System.Math.Min(_crossTrackBudget * 1.5 / System.Math.Max(vTarget, 1), 0.3);
        double vEndSol = vTarget, thSol = 0;
        for (int outer = 0; outer < 4; outer++)
        {
            // cross-track: secant on the turn angle
            double t0 = thSol, c0 = Miss(vEndSol, t0).cross, t1 = thSol + 10 / vEndSol, c1 = Miss(vEndSol, t1).cross;
            for (int it = 0; it < 8 && double.IsFinite(c0) && double.IsFinite(c1) && System.Math.Abs(c1 - c0) > 1; it++)
            {
                double t2 = System.Math.Clamp(t1 - c1 * (t1 - t0) / (c1 - c0), -thCap, thCap);
                t0 = t1; c0 = c1; t1 = t2; c1 = Miss(vEndSol, t1).cross;
                if (double.IsFinite(c1) && System.Math.Abs(c1) < 300) break;
            }
            if (double.IsFinite(c1)) thSol = t1;
            // along-track: secant on the end speed (bounded to +-40 % of the retrograde plan)
            double lo = vTarget - 0.4 * (hSpeed - vTarget), hi = System.Math.Min(hSpeed, vTarget + 0.4 * (hSpeed - vTarget));
            double e0 = vEndSol, a0 = Miss(e0, thSol).along, e1 = vEndSol - 3, a1 = Miss(e1, thSol).along;
            for (int it = 0; it < 6 && double.IsFinite(a0) && double.IsFinite(a1) && System.Math.Abs(a1 - a0) > 1; it++)
            {
                double e2 = System.Math.Clamp(e1 - a1 * (e1 - e0) / (a1 - a0), lo, hi);
                e0 = e1; a0 = a1; e1 = e2; a1 = Miss(e1, thSol).along;
                if (double.IsFinite(a1) && System.Math.Abs(a1) < 300) break;
            }
            if (double.IsFinite(a1)) vEndSol = e1;
            var m = Miss(vEndSol, thSol);
            if (double.IsFinite(m.along) && System.Math.Abs(m.along) < 500 && System.Math.Abs(m.cross) < 500) break;
        }
        dv = VelocityFor(vEndSol, thSol) - k.V;
        dvNormal = System.Math.Abs(Vec3.Dot(dv, normal));
        var fin = Miss(vEndSol, thSol);
        // a pass whose miss the burn cannot take out (plane turn beyond the budget) is not a window
        if (!double.IsFinite(fin.cross) || System.Math.Abs(fin.cross) > 20_000 || System.Math.Abs(fin.along) > 50_000) return false;
        return dv.IsFinite && dv.Length > 0.5;
    }

    private void SetVectorPlan(in VehicleState s, in Kin k, Vec3 dv)
    {
        _deorbitDv = dv;
        _deorbitTargetV = k.V + dv;
        _deorbitGAcc = Vec3.Zero;
        _deorbitLastT = s.Time;
        _deorbitDvNormal = System.Math.Abs(Vec3.Dot(dv, Vec3.Cross(k.R, k.V).Normalized()));
    }
    private double _deorbitWindowIn = double.PositiveInfinity;
    private double _nextPassAt = double.NaN;          // sim time of the next pass with the site within reach (NaN = none known)
    private double _nextPassCross = double.NaN;       // its cross-track distance (m)
    private double _passPredictTime = double.NegativeInfinity;
    private bool _noPassAnnounced;

    /// <summary>Seconds to the next deorbit window (the burn point of the next reachable pass); +inf when unknown.</summary>
    public double DeorbitWindowIn => _deorbitWindowIn;

    /// <summary>
    /// The next pass that brings the site within <paramref name="reach"/> metres of the ground track, searched over the next
    /// <paramref name="horizon"/> seconds: the orbit propagated (two-body) under the turning planet. Any inclination (polar,
    /// retrograde): the site's distance from the orbit plane at the moment the ship flies past it. Waiting 2 orbits left
    /// the site 1000 km off the track and the planner only looked at the coming pass (10-04 02:55: skipped, then idle).
    /// Of the passes within reach the CHEAPEST is taken (its cross-track m/s, each hour of waiting worth
    /// DeorbitWaitDvPerHour m/s), not the first: a ship back from a refuelling took the first one within its budget,
    /// 1042 km off the track, and burnt 1428 m/s across it - 87 t of its 92 t reserve, 5 t left for the landing (10-20).
    /// </summary>
    private (double t, double cross) NextReachablePass(PlanetModel planet, in Kin k, Vec3 site, double reach, double horizon)
    {
        Vec3 h = Vec3.Cross(k.R, k.V);
        if (h.LengthSquared < 1) return (double.NaN, double.NaN);
        h = h.Normalized();
        double a = 1 / (2 / k.R.Length - k.V.LengthSquared / planet.Mu);
        if (!(a > 0)) return (double.NaN, double.NaN);
        double period = 2 * System.Math.PI * System.Math.Sqrt(a * a * a / planet.Mu);
        double step = System.Math.Max(period / 240, 10);
        double prevAlong = double.NaN, bestT = double.NaN, bestCross = double.NaN, bestCost = double.PositiveInfinity;
        for (double t = 0; t <= horizon; t += step)
        {
            Vec3 r = t == 0 ? k.R : OrbitMath.Propagate(k.R, k.V, planet.Mu, t).r;
            Vec3 st = site.RotateZ(planet.RotationRate * t);
            Vec3 sp = st.RejectFrom(h);
            if (sp.LengthSquared < 1) continue;
            Vec3 rh = r.Normalized(), sh = sp.Normalized();
            // angle from the ship ahead to the site's point on the track (+ = still ahead)
            double along = System.Math.Atan2(Vec3.Dot(Vec3.Cross(rh, sh), h), Vec3.Dot(rh, sh));
            if (double.IsFinite(prevAlong) && prevAlong > 0 && along <= 0 && prevAlong < System.Math.PI / 2)
            {
                double cross = System.Math.Asin(MathUtil.Clamp(Vec3.Dot(st.Normalized(), h), -1, 1)) * planet.Radius;
                double cost = System.Math.Abs(cross) / Settings.DeorbitCrossTrackPerDv + t / 3600 * Settings.DeorbitWaitDvPerHour;
                if (System.Math.Abs(cross) <= reach && cost < bestCost) { bestCost = cost; bestT = t; bestCross = cross; }
            }
            prevAlong = along;
        }
        return (bestT, bestCross);
    }
    private double _crossTrackBudget = 150;

    /// <summary>Waiting for a far deorbit window with no attitude hold (the vehicle may stay on rails under warp).</summary>
    /// <summary>A belly-flop ship turning to / holding its entry attitude or trimming on the RCS above the air: actuators
    /// busy, KSA keeps it off rails (time warp must stay moderate).</summary>
    /// <summary>The vacuum entry trim is pushing the ship on the RCS (pulses at ~100 km per m/s: needs x1).</summary>
    public bool EntryTrimActive => _vtActive;
    public bool EntryAttitudeBusy => Settings.BellyFlop && Phase == LandingPhase.Coast && (_eaState is 1 or 2 || _vtActive);

    /// <summary>The engines burn for the deorbit.</summary>
    public bool DeorbitBurning => Phase == LandingPhase.Deorbit && _deorbitBurning;
    public bool DeorbitDrifting => Phase == LandingPhase.Deorbit && !_deorbitBurning && _deorbitWindowIn > Settings.DeorbitTurnLead;
    private double _deorbitPlanTarget;

    /// <summary>
    /// Horizontal end speed of the running deorbit burn that puts the impact on the site (secant on the along-track
    /// miss), or null when no reachable end speed does (too late: the impact stays long even burning 3x the plan).
    /// </summary>
    private double? ReaimDeorbit(PlanetModel planet, Vec3 site, in Kin k, Vec3 vHoriz, double vEnd)
    {
        Vec3 dir = vHoriz.Normalized(), r = k.R, v0 = k.V;
        double Miss(double ve)
        {
            Vec3 vCand = v0 - dir * (vHoriz.Length - ve);
            var e = _targeting.Evaluate(planet, r, vCand, BallisticCoefficient, site, 0);
            return e.Valid ? e.MissAlongTrack : double.NaN;
        }
        double m0 = Miss(vEnd);
        if (!double.IsFinite(m0)) return null;
        if (System.Math.Abs(m0) < 5_000) return vEnd;
        double lowest = System.Math.Max(vHoriz.Length - 3 * System.Math.Max(_deorbitStartSpeed - vEnd, 30), vEnd * 0.8);
        double v1 = vEnd - 10, m1 = Miss(v1);
        for (int i = 0; i < 6 && double.IsFinite(m1) && System.Math.Abs(m1 - m0) > 1; i++)
        {
            double v2 = System.Math.Clamp(v1 - m1 * (v1 - vEnd) / (m1 - m0), lowest, vHoriz.Length);
            vEnd = v1; m0 = m1; v1 = v2; m1 = Miss(v1);
            if (double.IsFinite(m1) && System.Math.Abs(m1) < 5_000) return v1;
        }
        return double.IsFinite(m1) && System.Math.Abs(m1) < 50_000 ? v1 : null;
    }
    private double _aeroEff = 1.0;   // learned signed response of the vehicle to a commanded aero acceleration
    private int _aeroSamples;
    private Vec3 _aeroCmdPrev;
    private double _aeroCmdTime = double.NegativeInfinity;
    private double _aeroAchievedF;

    public LandingGuidance(LandingSettings? settings = null)
    {
        Settings = settings ?? new LandingSettings();
        _targeting = new ImpactTargeting(_predictor);
    }

    public TrajectoryPredictor Predictor => _predictor;

    public double BallisticCoefficient =>
        double.IsFinite(_ballistic) && _betaWeight > 0.5 ? _ballistic : (_prior > 0 ? _prior : Settings.DefaultBallisticCoefficient);

    /// <summary>True once drag has been measured in flight (rather than guessed from the geometry).</summary>
    public bool DragMeasured => _betaWeight > 0.5;

    /// <summary>The site actually being flown to (the requested one unless diverted).</summary>
    public Vec3 EffectiveSite(PlanetModel planet, Vec3 requested, double time) =>
        Diverted ? planet.FromEpoch(_divertEpoch, time - _divertTime) : requested;

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    public void Start(in VehicleState s, PlanetModel planet, Vec3 site)
    {
        Phase = LandingPhase.Idle;
        Event(s.Time, $"LAND engaged. Mass {s.Mass / 1000:0.0} t, max accel {s.MaxAccel:0.0} m/s2, dv left {s.DeltaVLeft:0} m/s");
        _ballistic = double.NaN;
        _betaWeight = 0;
        _liftRatio = 0;
        _liftWeight = 0;
        _eaState = 0;
        _walkAbandoned = false;
        _softNot = false; _softStill = double.NaN;
        _eaSettledSince = double.NaN;
        _eaTrimQuietSince = double.NaN;
        _vtActive = false;
        _vtFlips = 0;
        _vtSign = 1;
        _vtPulseEnd = double.NaN;
        _vtPulseDv = _vtPulseFired = _vtNotFiring = 0;
        _vtLastTick = double.NaN;
        _vtNotFiringLogged = _vtGaveUp = false;
        _vtWaitUntil = double.NegativeInfinity;
        _vtDvUsed = 0;
        _predictor.LiftRatio = 0;
        _liftUp = double.NaN; _liftSide = 0; _liftAoA = double.NaN; _bankTime = double.NegativeInfinity; _bankCmd = double.NaN;
        _hullLiftScale = 1; _hullLiftWeight = 0;
        System.Array.Clear(_liftBin);
        System.Array.Clear(_liftBinW);
        _bellyHeading = new Vec3(double.NaN, double.NaN, double.NaN);
        _aeroSentF = new Vec3(double.NaN, double.NaN, double.NaN);
        _aoaCmd = double.NaN;
        _divertCheckTime = double.NegativeInfinity;
        _enteredArms = _hoverInArms = false;
        _latInt = Vec3.Zero;
        _latIntTime = double.NaN;
        _walk = false;
        _deorbitWindowIn = double.PositiveInfinity;
        _nextPassAt = double.NaN;
        _passPredictTime = double.NegativeInfinity;
        _deorbitVector = false;
        _prior = s.BallisticPrior; _priorMass = s.Mass;
        _lastThrustTime = s.EngineThrusting ? s.Time : double.NegativeInfinity;
        _solveFailures = 0;
        _entryDone = false;
        _lastPredictTime = double.NegativeInfinity;
        _lastStopCheck = double.NegativeInfinity;
        _corrections = 0;
        _forceIgnition = false;
        _aeroEff = 1.0;
        _aeroFlipAnnounced = false;
        _prevAxis = s.ThrustAxis;
        _omegaF = 0;
        _agilityAccel = s.AttitudeAccel > 0 ? MathUtil.Clamp(s.AttitudeAccel, 0.5 * MathUtil.Deg2Rad, 90 * MathUtil.Deg2Rad) : 4 * MathUtil.Deg2Rad;
        _agilityRate = 8 * MathUtil.Deg2Rad;
        _agilityTime = s.Time;
        _lastCmdDir = Vec3.Zero;
        _prevCmdDir = Vec3.Zero;
        _trackLag = 0.3;
        _gainScale = 1.0;
        _orbitSince = double.NaN;
        _holdSince = double.NaN;
        _lowFuelAnnounced = false;
        _contactSince = double.NaN;
        _aeroSamples = 0;
        _aeroCmdPrev = Vec3.Zero;
        _aeroCmdTime = double.NegativeInfinity;
        _aeroAchievedF = 0;
        HoverHold = false;
        _steer.Reset();
        _aboveArmsSince = _steerT = double.NaN;
        Diverted = false;
        _hoverStart = double.NaN;
        _hoverDone = false;
        _translateStart = double.NaN;
        _translateHeight0 = double.NaN;
        _termInt = 0;
        _termLastT = double.NaN;
        _touchdownStart = double.NaN;
        _deorbitBurning = false;
        _lastThrottle = 0;
        _lastTime = s.Time;
        ResetSideResponse();
        Diag = default;

        Vec3 vRel = s.Velocity - planet.SurfaceVelocity(s.Position);
        if (s.Contact && vRel.Length < 1)
        {
            SetPhase(LandingPhase.Landed, s.Time, "already on the ground");
            return;
        }

        _predictor.ProbeAltitude = Settings.AutoEntryBurn && planet.HasAtmosphere ? Settings.EntryBurnAltitude : double.NaN;
        ConfigureEntryModel(s, planet);
        var eval = _targeting.Evaluate(planet, s.Position, s.Velocity, BallisticCoefficient, site, 0);
        _lastEval = eval;
        _lastPredictTime = s.Time;
        double hGround = HeightAboveGround(s, planet);

        if (!eval.Valid)
        {
            SetPhase(LandingPhase.Deorbit, s.Time, "no surface impact predicted: planning deorbit");
            return;
        }

        FillImpactDiag(eval);
        double reserve = LandingReserve(planet, eval, s);
        bool budget = s.DeltaVLeft > reserve + 50;
        // a belly-flopping ship already in the air cannot burn sideways: it glides belly-first to the flip
        bool bellyInAir = Settings.BellyFlop && planet.HasAtmosphere && s.Position.Length - planet.Radius < planet.AtmosphereHeight
            && 0.5 * planet.DensityAt(s.Position.Length - planet.Radius) * (s.Velocity - planet.SurfaceVelocity(s.Position)).LengthSquared > 200;
        if (Settings.AutoBoostback && !bellyInAir && eval.MissDistance > Settings.BoostbackThreshold && eval.Impact.Time > 40
            && hGround > 3000 && budget)
        {
            SetPhase(LandingPhase.Boostback, s.Time, Inv($"predicted miss {eval.MissDistance / 1000:0.00} km: boostback"));
        }
        else
        {
            string why = budget ? "" : Inv($" (no dv for boostback: {s.DeltaVLeft:0} left, reserve {reserve:0})");
            SetPhase(LandingPhase.Coast, s.Time, Inv($"predicted miss {eval.MissDistance:0} m: coasting to landing burn{why}"));
        }
    }

    public void Abort(double time)
    {
        if (Phase != LandingPhase.Aborted) Event(time, $"ABORT: guidance released, engines off");
        Phase = LandingPhase.Aborted;
    }

    public void RequestHover(double time)
    {
        HoverHold = true;
        Event(time, $"HOVER requested");
    }

    public void RequestTouchdown(double time)
    {
        HoverHold = false;
        _hoverDone = true;
        _translateStart = double.NegativeInfinity;
        Event(time, $"TOUCHDOWN requested");
    }

    public void RequestLandingBurnNow(double time)
    {
        _forceIgnition = true;
        Event(time, $"landing burn forced by pilot");
    }

    public void SkipBoostback(double time)
    {
        if (Phase is LandingPhase.Boostback or LandingPhase.Correction or LandingPhase.Deorbit)
        {
            SetPhase(LandingPhase.Coast, time, "boostback skipped by pilot");
        }
    }

    public GuidanceCommand Step(in VehicleState s, PlanetModel planet, Vec3 requestedSite)
    {
        _stepTime = s.Time;
        double dt = double.IsFinite(_lastTime) ? System.Math.Max(s.Time - _lastTime, 0) : 0;
        _lastTime = s.Time;
        Vec3 site = EffectiveSite(planet, requestedSite, s.Time);
        _predictor.ProbeAltitude = Settings.AutoEntryBurn && planet.HasAtmosphere ? Settings.EntryBurnAltitude : double.NaN;
        ConfigureEntryModel(s, planet);
        ApplyPlanningSchedule(planet);
        if (Settings.BurnAhead) site = SiteAhead(s, planet, site);

        // ---- Common kinematics in the rotating (ground) frame ------------------------------------------
        var k = new Kin(s, planet, site, Settings, BallisticCoefficient);
        // a Super Heavy's body pushes sideways AGAINST its lean: the powered phases must count it (see ThrustVector)
        // only where it was measured in a burn (~90 m/s, 4 kPa); a 100 kPa burn is not a Super Heavy regime
        _leanAero = Settings.FinGlideMinEfficiency <= 0 && Settings.LeanCompensation && k.Q > 500 && k.Q < 15_000 && AeroSteeringAvailable ? TiltSlope(k, out double lsg) * lsg : 0;
        UpdateBallistic(s, k, dt);
        if (!Banking) LearnLift(s, k, dt);
        else LearnHullLift(s, k, dt);
        k = new Kin(s, planet, site, Settings, BallisticCoefficient);

        Diag.HeightAbovePad = k.HPad;
        Diag.HeightBottom = k.HBottom;
        Diag.HeightAboveGround = k.HGround;
        Diag.VerticalSpeed = k.VUpLocal;
        Diag.LateralDistance = k.RLat.Length;
        Diag.LateralSpeed = k.VLat.Length;
        Diag.AirSpeed = k.AirSpeed;
        Diag.Ballistic = BallisticCoefficient;
        Diag.DragMeasured = DragMeasured;
        Diag.TailTau = _tailTau;
        Diag.DeltaVLeft = s.DeltaVLeft;
        Diag.AvailableAccel = k.AMax;
        Diag.HoverCapable = k.AMin < k.GUp * 0.95;
        Diag.DynamicPressure = k.Q;
        UpdateAgility(s);
        Diag.Diverted = Diverted;
        Diag.StopDistance = k.AMax > k.GUp && k.VUpLocal < 0 ? k.VUpLocal * k.VUpLocal / (2 * (k.AMax - k.GUp)) : 0;

        bool nearGround = System.Math.Min(k.HBottom, k.HGround) < 15.0;
        // Standing on something the height estimate does not know about (legs longer than thought, uneven
        // ground): contact held for a second while hardly moving up or down is a touchdown whatever the height.
        if (s.Contact && System.Math.Abs(k.VUp) < 1.5 && System.Math.Min(k.HBottom, k.HGround) < 2.5)
        {
            if (double.IsNaN(_contactSince)) _contactSince = s.Time;
            if (s.Time - _contactSince > 1.0) nearGround = true;
        }
        else
        {
            _contactSince = double.NaN;
        }
        if (s.Contact && !nearGround && Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover)
        {
            if (s.Time - _lastFalseContact > 5)
                Event(s.Time, $"ignoring surface contact reported {System.Math.Min(k.HBottom, k.HGround):0.0} m above the ground");
            _lastFalseContact = s.Time;
        }
        if (s.Contact && nearGround && Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover or LandingPhase.Coast
                or LandingPhase.EntryBurn or LandingPhase.Correction or LandingPhase.Boostback)
        {
            SetPhase(LandingPhase.Touchdown, s.Time,
                Inv($"contact: {k.RLat.Length:0.0} m from target"));
        }

        GuidanceCommand cmd;
        switch (Phase)
        {
            case LandingPhase.Deorbit:
                cmd = StepDeorbit(s, planet, DeorbitAim(s, site, k), k);
                break;
            case LandingPhase.Boostback:
            case LandingPhase.Correction:
                cmd = StepBoostback(s, planet, requestedSite, site, k, dt);
                break;
            case LandingPhase.Coast:
                cmd = StepCoast(s, planet, requestedSite, site, k);
                // translate only once the attitude has settled: turning on the jets of a long booster pushes it
                // sideways by itself, and a translation mapped through a moving frame goes anywhere
                // (a Starship ship holds its belly attitude through its own control, a few degrees looser: 10)
                double gateDeg = Settings.BellyFlop ? 10 : 5;
                double attErr = cmd.HoldAttitude ? Vec3.Angle(s.ThrustAxis, cmd.Direction) * MathUtil.Rad2Deg : 0;
                _rcsFired = !cmd.Drift && !cmd.EngineOn && _rcsTranslate.LengthSquared > 0 && attErr < gateDeg;
                _rcsBlockReason = _rcsTranslate.LengthSquared == 0 ? "" : cmd.Drift ? "attitude released (drift)"
                    : cmd.EngineOn ? "engine on" : attErr >= gateDeg ? Inv($"attitude {attErr:0.0} deg off (limit {gateDeg:0})") : "";
                if (_rcsFired) cmd.Translate = _rcsTranslate * _rcsSign;
                break;
            case LandingPhase.EntryBurn:
                cmd = StepEntry(s, planet, requestedSite, site, k);
                break;
            case LandingPhase.LandingBurn:
                cmd = StepLandingBurn(s, planet, k);
                break;
            case LandingPhase.Terminal:
            case LandingPhase.Hover:
                cmd = StepTerminal(s, planet, k);
                break;
            case LandingPhase.Touchdown:
                cmd = StepTouchdown(s, k);
                break;
            case LandingPhase.Landed:
                cmd = GuidanceCommand.Settle;
                Diag.Status = "Landed";
                break;
            default:
                cmd = GuidanceCommand.Idle;
                break;
        }

        cmd.Throttle = cmd.EngineOn ? MathUtil.Clamp(cmd.Throttle, 0, 1) : 0;
        UpdateTailLearning(s, k, cmd, dt);
        _lastThrottle = cmd.Throttle;
        Diag.CommandThrottle = cmd.Throttle;
        Diag.CommandTiltDeg = cmd.HoldAttitude ? Vec3.Angle(cmd.Direction, k.LocalUp) * MathUtil.Rad2Deg : double.NaN;
        return cmd;
    }

    /// <summary>Kinematic quantities shared by all phases, computed once per tick.</summary>
    private readonly struct Kin
    {
        public readonly Vec3 R, V, VRel, Up, LocalUp, RRel, RLat, VLat, GTot, ADrag, Site;
        public readonly double HPad, HBottom, HGround, Bottom, Alt, Rho, AirSpeed, Q, GUp, AMax, AMin, VUp, VUpLocal;
        public readonly bool NearSite;

        public Kin(in VehicleState s, PlanetModel planet, Vec3 site, LandingSettings set, double beta)
        {
            R = s.Position;
            V = s.Velocity;
            Site = site;
            VRel = V - planet.SurfaceVelocity(R);
            Up = site.Normalized();
            LocalUp = R.Normalized();
            RRel = R - site;
            Bottom = s.BottomOffset + set.ExtraBottomOffset;
            HPad = Vec3.Dot(RRel, Up);
            Alt = R.Length - planet.Radius;
            double radar = double.IsFinite(s.RadarAltitude) ? s.RadarAltitude : Alt;
            HGround = radar - Bottom;
            RLat = RRel.RejectFrom(Up);
            NearSite = RLat.Length < 20_000;
            // Near the pad trust whichever surface is closer (pad plane or terrain below); far away only the terrain.
            HBottom = NearSite ? System.Math.Min(HPad - Bottom, HGround) : HGround;
            Rho = planet.DensityAt(Alt);
            AirSpeed = VRel.Length;
            Q = 0.5 * Rho * AirSpeed * AirSpeed;
            GTot = planet.EffectiveGravity(R) - Vec3.Cross(planet.Omega, VRel) * 2.0;
            GUp = -Vec3.Dot(GTot, LocalUp);
            AMax = s.MaxAccel;
            AMin = AMax * s.MinThrottle;
            VUp = Vec3.Dot(VRel, Up);
            VUpLocal = Vec3.Dot(VRel, LocalUp);
            VLat = VRel.RejectFrom(Up);
            ADrag = AirSpeed > 0.1 ? VRel * (-Q * beta / AirSpeed) : Vec3.Zero;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Phases
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Belly-flop ship: the deorbit burn aims DeorbitAimShort up-range of the target. In its entry attitude the ship's RCS
    /// can only push it forward along its path (6 trims in the game: every SHORT error was trimmed - 23:55 -406 km to
    /// 1.5 km, 21:37 -90 to 2.3 km - and every LONG one fired nothing: 18:16 +189 km, 22:12 +128 km, 0 kg burnt). Aimed short,
    /// the turn's kick (+-150 km) leaves the ship short, on the side the RCS can take out without another turn.
    /// </summary>
    private Vec3 DeorbitAim(in VehicleState s, Vec3 site, in Kin k)
    {
        // (only with jets to take the distance back: without, aimed short meant four engine corrections, 3.3 km, sim)
        if (!Settings.BellyFlop || Settings.DeorbitAimShort <= 0 || !RcsUsable(s)) return site;
        Vec3 h = Vec3.Cross(k.R, k.V);
        if (h.LengthSquared < 1) return site;
        double ang = Settings.DeorbitAimShort / System.Math.Max(site.Length, 1);
        return site.RotateAbout(h.Normalized(), -ang);
    }

    private GuidanceCommand StepDeorbit(in VehicleState s, PlanetModel planet, Vec3 site, in Kin k)
    {
        Vec3 radial = k.LocalUp;
        Vec3 vHoriz = k.V.RejectFrom(radial);
        {
            double rpB = planet.Radius + planet.AtmosphereHeight * (Settings.BellyFlop ? 0.0 : Settings.DeorbitPeriapsisFraction);
            double rcB = k.R.Length;
            double retroB = System.Math.Max(vHoriz.Length - System.Math.Sqrt(2 * planet.Mu * rpB / (rcB * (rcB + rpB))), 0);
            double spare = Settings.DeorbitLandingKeepDv > 0 && double.IsFinite(s.DeltaVLeft)
                ? System.Math.Min(s.DeltaVLeft - retroB - Settings.DeorbitLandingKeepDv, Settings.DeorbitMaxCrossTrackDvSpare)
                : 0;
            _crossTrackBudget = System.Math.Max(Settings.DeorbitMaxCrossTrackDv, spare);
        }
        Vec3 retro = -vHoriz.Normalized();

        if (_deorbitBurning && _deorbitVector)
        {
            // velocity change still to give (gravity integrated since the plan: the target is a free-fall state)
            double dtg = _deorbitLastT > 0 ? System.Math.Clamp(s.Time - _deorbitLastT, 0, 1) : 0;
            _deorbitLastT = s.Time;
            _deorbitGAcc += planet.Gravity(k.R) * dtg;
            Vec3 remaining = _deorbitTargetV + _deorbitGAcc - k.V;
            double rem = remaining.Length;
            bool started = rem < 0.9 * _deorbitDv.Length;
            // not yet pushing (turning): keep the plan current, a late start must not throw the entry off
            // (12-16: planning less often or from the last solution stutters less but lands worse: median miss 96 -> 175-316 m in the simulator)
            double offDeg = Vec3.Angle(s.ThrustAxis, remaining) * MathUtil.Rad2Deg;
            if (!started && s.Time - _lastPredictTime >= 2.0)
            {
                _lastPredictTime = s.Time;
                if (PlanVectorDeorbit(planet, site, k, out Vec3 dvNew, out _)) { SetVectorPlan(s, k, dvNew); _deorbitPlanOkAt = s.Time; }
                remaining = _deorbitTargetV + _deorbitGAcc - k.V;
                rem = remaining.Length;
            }
            // never came round (12-16: the thrusters off, 28 min on a plan for a pass long gone; a burn then would have come down
            // thousands of km away): this window is over, the next pass is looked for
            if (!started && (s.Time - _deorbitPlanOkAt > 20 || s.Time - _deorbitStart > 300))
            {
                Event(s.Time, $"deorbit window missed: the ship did not turn to the burn in {s.Time - _deorbitStart:0} s ({offDeg:0} deg off): waiting for the next pass");
                DeorbitWindowsMissed++;
                _deorbitBurning = false;
                _deorbitVector = false;
                _deorbitPrevAlong = double.NaN;
                _nextPassAt = double.NaN;
                _passPredictTime = double.NegativeInfinity;
                return GuidanceCommand.Point(retro);
            }
            // cut early by the engine's cut-off tail (thrust at the cut x the learned time constant): the tail was 0.2-0.7
            // m/s in the game (2.6 in the sim), 15-100 km of entry at ~40-90 km per m/s
            double tailDv = _lastThrottle * s.MaxAccel * _tailTau;
            if (rem < 0.3 + tailDv || Vec3.Dot(remaining, _deorbitDv) <= 0)
            {
                _deorbitBurning = false;
                _deorbitVector = false;
                SetPhase(LandingPhase.Coast, s.Time, Inv($"deorbit burn complete ({_deorbitDv.Length:0} m/s, {_deorbitDvNormal:0} m/s of it across the track): entry, range by drag modulation"));
                return GuidanceCommand.Point(retro);
            }
            Diag.Status = Inv($"Deorbit burn: {rem:0.0} m/s to go");
            double thr = ThrottleForDv(rem, s.MaxAccel, 2.0, Settings.MaxThrottle, s.MinThrottle);
            return AlignedBurn(s, remaining / rem, thr);
        }

        if (_deorbitBurning)
        {
            double speed = vHoriz.Length;
            if (speed <= _deorbitTargetSpeed)
            {
                _deorbitBurning = false;
                if (planet.HasAtmosphere && Settings.BellyFlop)
                    SetPhase(LandingPhase.Coast, s.Time, Inv($"deorbit burn complete (horizontal {speed:0} m/s): entry, range by drag modulation"));
                else if (planet.HasAtmosphere)
                    SetPhase(LandingPhase.Correction, s.Time, Inv($"deorbit burn complete (horizontal {speed:0} m/s), refining impact point"));
                else
                    SetPhase(LandingPhase.Coast, s.Time, Inv($"deorbit burn complete (horizontal {speed:0} m/s), coasting to powered descent"));
                return GuidanceCommand.Point(retro);
            }
            // The burn was planned for the window; a heavy ship can take minutes to turn retrograde and every minute
            // late moves the impact ~440 km long (the pilot's 1000 t Starship: 8 min late, 2769 km long). Re-aim while
            // it burns: the end speed that puts the impact on the site, else give up and wait for the next window.
            // re-aim only a burn that started late (the ship still turning): an on-time burn keeps its plan. Bounded
            // to +-30 % of the planned delta-v: an unbounded re-aim chasing a 165 km cross-track miss (which no
            // retrograde burn can fix) burnt about 3x the plan and threw the entry 4400 km off
            bool late = speed > _deorbitTargetSpeed + 0.95 * (_deorbitStartSpeed - _deorbitTargetSpeed) && s.Time - _deorbitStart > 10;
            if (planet.HasAtmosphere && late && s.Time - _lastPredictTime >= 2.0)
            {
                _lastPredictTime = s.Time;
                double planned = _deorbitStartSpeed - _deorbitPlanTarget;
                double? v = ReaimDeorbit(planet, site, k, vHoriz, _deorbitTargetSpeed);
                if (v is double nv)
                    _deorbitTargetSpeed = System.Math.Clamp(nv, _deorbitPlanTarget - 0.3 * planned, _deorbitPlanTarget + 0.3 * planned);
                else if (s.Time - _deorbitStart > 20 && speed > _deorbitTargetSpeed + 0.8 * (_deorbitStartSpeed - _deorbitTargetSpeed))
                {
                    _deorbitBurning = false;
                    _deorbitPrevAlong = double.NaN;
                    Event(s.Time, $"deorbit window missed (still turning): waiting for the next one");
                    return GuidanceCommand.Point(retro);
                }
            }
            Diag.Status = Inv($"Deorbit burn: {speed - _deorbitTargetSpeed:0} m/s to go");
            double thr = ThrottleForDv(speed - _deorbitTargetSpeed, s.MaxAccel, 2.0, Settings.MaxThrottle, s.MinThrottle);
            return AlignedBurn(s, retro, thr);
        }

        if (!planet.HasAtmosphere)
        {
            return StepDeorbitAirless(s, planet, site, k, vHoriz, retro);
        }

        // Evaluate a candidate deorbit burn at the current point, at most every 2 s.
        if (s.Time - _lastPredictTime >= 2.0)
        {
            _lastPredictTime = s.Time;
            double rc = k.R.Length;
            // a Starship (no lift in KSA) aims its periapsis at the ground: a steeper, predictable entry instead of a
            // grazing pass whose impact point moves hundreds of km per m/s
            double rp = planet.HasAtmosphere
                ? planet.Radius + planet.AtmosphereHeight * (Settings.BellyFlop ? 0.0 : Settings.DeorbitPeriapsisFraction)
                : planet.Radius * 0.9;
            double vTarget = System.Math.Sqrt(2 * planet.Mu * rp / (rc * (rc + rp)));
            Vec3 vCand = k.V - vHoriz.Normalized() * (vHoriz.Length - vTarget);
            var eval = _targeting.Evaluate(planet, k.R, vCand, BallisticCoefficient, site, 0);
            _lastEval = eval;
            if (eval.Valid)
            {
                FillImpactDiag(eval);
                // The candidate impact point sweeps along the ground track as we wait: burn when its along-track error
                // crosses zero (or is within a few km). Accepting anything up to half a planet radius burnt thousands of
                // km long and the coast corrections (limited to MaxCorrectionMiss) could never bring it back.
                double at = eval.MissAlongTrack;
                // (the along-track miss also passes zero with the site on the far side of the planet: a pass counts
                // only with the site near the ground track)
                bool crossed = double.IsFinite(_deorbitPrevAlong) && System.Math.Sign(at) != System.Math.Sign(_deorbitPrevAlong)
                    && System.Math.Abs(at - _deorbitPrevAlong) < planet.Radius * 0.3
                    && System.Math.Abs(eval.MissCrossTrack) < planet.Radius * 0.25;
                _deorbitPrevAlong = at;
                // a cheaper pass is coming (the search below): this one is let go
                bool letGo = false;
                {
                    double aw = 1 / (2 / k.R.Length - k.V.LengthSquared / planet.Mu);
                    double pw = aw > 0 ? 2 * System.Math.PI * System.Math.Sqrt(aw * aw * aw / planet.Mu) : 5400;
                    if (double.IsFinite(_nextPassAt) && _nextPassAt - s.Time > 0.75 * pw)
                    {
                        if (crossed) Event(s.Time, $"deorbit window let go: a cheaper pass in {(int)((_nextPassAt - s.Time) / 3600)}h {(int)((_nextPassAt - s.Time) % 3600 / 60):00}m ({_nextPassCross / 1000:0} km off the track)");
                        letGo = true;
                    }
                }
                if (!letGo && (crossed || System.Math.Abs(at) < System.Math.Max(Settings.BoostbackThreshold, 5_000))
                    && PlanVectorDeorbit(planet, site, k, out Vec3 dvPlan, out double dvNormal))
                {
                    if (dvPlan.Length - (vHoriz.Length - vTarget) > _crossTrackBudget)
                    {
                        // this pass is too far off the plane: the next ones come closer (the Earth turns under the orbit)
                        Event(s.Time, $"deorbit window skipped: {eval.MissCrossTrack / 1000:0} km across the track would cost {dvNormal:0} m/s");
                    }
                    else
                    {
                        _deorbitBurning = true;
                        _deorbitVector = true;
                        _deorbitStart = _deorbitPlanOkAt = s.Time;
                        SetVectorPlan(s, k, dvPlan);
                        Event(s.Time, $"deorbit window: burning {dvPlan.Length:0} m/s ({vHoriz.Length - vTarget:0} retrograde, {dvNormal:0} across the track for {eval.MissCrossTrack / 1000:0.0} km)");
                    }
                }
                else if (!letGo && (crossed || System.Math.Abs(at) < System.Math.Max(Settings.BoostbackThreshold, 5_000))
                         && System.Math.Abs(eval.MissCrossTrack) > 20_000)
                {
                    Event(s.Time, $"deorbit window skipped: {eval.MissCrossTrack / 1000:0} km across the track, not reachable within {_crossTrackBudget:0} m/s");
                }
                else if (!letGo && (crossed || System.Math.Abs(at) < System.Math.Max(Settings.BoostbackThreshold, 5_000)))
                {
                    _deorbitBurning = true;
                    _deorbitTargetSpeed = vTarget;
                    _deorbitPlanTarget = vTarget;
                    _deorbitStart = s.Time;
                    _deorbitStartSpeed = vHoriz.Length;
                    Event(s.Time, $"deorbit window: burning {vHoriz.Length - vTarget:0} m/s retrograde (cross-track {eval.MissCrossTrack / 1000:0.0} km)");
                }
                Diag.Status = Inv($"Waiting for deorbit window, along-track {eval.MissAlongTrack / 1000:0.0} km");
                // the candidate impact sweeps along the ground at about the orbital ground speed: time to the window
                _deorbitWindowIn = System.Math.Abs(eval.MissAlongTrack) / System.Math.Max(vHoriz.Length, 100);
                // ... of the coming pass; if that one is out of reach, the next pass that is not (any orbit: the planet turns
                // under it), up to DeorbitPassHorizon ahead
                if (s.Time - _passPredictTime >= 60)
                {
                    _passPredictTime = s.Time;
                    double reach = _crossTrackBudget * Settings.DeorbitCrossTrackPerDv;
                    var (tp, cr) = NextReachablePass(planet, k, site, reach, Settings.DeorbitPassHorizon);
                    double prev = _nextPassAt;
                    // the pass chosen is never put off for a later one (the 48 h search horizon moves on: each new pass at
                    // its end could look a little cheaper, for ever) - only an earlier, cheaper one replaces it
                    if (double.IsFinite(tp) && double.IsFinite(prev) && prev > s.Time + 600 && s.Time + tp > prev + 600) tp = double.NaN;
                    // a search that finds nothing keeps a pass already found that is still ahead (it flip-flopped the warp)
                    _nextPassAt = double.IsFinite(tp) ? s.Time + tp : double.IsFinite(prev) && prev > s.Time ? prev : double.NaN;
                    if (double.IsFinite(tp)) _nextPassCross = cr;
                    if (double.IsFinite(tp) && (!double.IsFinite(prev) || System.Math.Abs(prev - _nextPassAt) > 600))
                        Event(s.Time, $"next deorbit pass in {(int)(tp / 3600)}h {(int)(tp % 3600 / 60):00}m, {cr / 1000:0} km from the site's track (reach {reach / 1000:0} km)");
                    else if (!double.IsFinite(_nextPassAt) && double.IsFinite(prev) || !double.IsFinite(_nextPassAt) && _passPredictTime == s.Time && !_noPassAnnounced)
                    {
                        _noPassAnnounced = true;
                        Event(s.Time, $"no pass within {reach / 1000:0} km of the site in the next {Settings.DeorbitPassHorizon / 3600:0} h: raise the cross-track budget or change the orbit");
                    }
                }
                // the search returns the FIRST reachable pass: if it is not the coming one, the coming one is out of reach
                if (double.IsFinite(_nextPassAt))
                {
                    // the burn comes about a third of an orbit before the ship flies over the site
                    double a2 = 1 / (2 / k.R.Length - k.V.LengthSquared / planet.Mu);
                    double period2 = a2 > 0 ? 2 * System.Math.PI * System.Math.Sqrt(a2 * a2 * a2 / planet.Mu) : 5400;
                    double win = _nextPassAt - s.Time - 0.35 * period2;
                    if (win > _deorbitWindowIn + 300) _deorbitWindowIn = win;
                    if (win > 300) Diag.Status = Inv($"Waiting for the deorbit pass in {(int)((_nextPassAt - s.Time) / 3600)}h {(int)((_nextPassAt - s.Time) % 3600 / 60):00}m ({_nextPassCross / 1000:0} km off the track)");
                }
            }
            else
            {
                Diag.Status = "Waiting for deorbit window";
            }
        }
        // far from the window: drift (holding retrograde for an hour with the RCS burnt tens of tonnes)
        // (turning to retrograde 7 min before every pass, the skipped ones too, held it for ~3000 km of track: the jets'
        // kicks lowered the orbit 180 -> 167 km and the attitude hold kept the time warp at x4; 22:21 flight)
        if (!_deorbitBurning && _deorbitWindowIn > Settings.DeorbitTurnLead)
        {
            Diag.Status = double.IsFinite(_deorbitWindowIn)
                ? Inv($"Waiting for deorbit window (drifting, ~{_deorbitWindowIn / 60:0} min)")
                : "Waiting for deorbit window (drifting)";
            return GuidanceCommand.Free;
        }
        return GuidanceCommand.Point(retro);
    }

    /// <summary>
    /// Airless deorbit, Apollo style: lower the periapsis to a low pass half an orbit ahead, timed so that
    /// the braking burn that starts near periapsis ends over the target.
    /// </summary>
    private GuidanceCommand StepDeorbitAirless(in VehicleState s, PlanetModel planet, Vec3 site, in Kin k, Vec3 vHoriz, Vec3 retro)
    {
        double rc = k.R.Length;
        double rp = planet.Radius + planet.MaxTerrainHeight + Settings.DeorbitPeriapsisAirless;
        if (rp >= rc)
        {
            // Already low: just start braking when the landing logic says so.
            SetPhase(LandingPhase.Coast, s.Time, "already low: coasting to powered descent");
            return GuidanceCommand.Point(retro);
        }
        double vTarget = System.Math.Sqrt(2 * planet.Mu * rp / (rc * (rc + rp)));
        double aT = 0.5 * (rc + rp);
        double halfPeriod = System.Math.PI * System.Math.Sqrt(aT * aT * aT / planet.Mu);
        double vp = System.Math.Sqrt(planet.Mu * (2 / rp - 1 / aT));
        double aBrake = System.Math.Max(s.MaxAccel * (1 - Settings.BurnMargin), 0.1);
        double brakeTime = vp / aBrake;
        double brakeArc = 0.5 * vp * brakeTime / rp;

        Vec3 n = Vec3.Cross(k.R, k.V).Normalized();
        Vec3 siteFuture = planet.FromEpoch(site, halfPeriod + brakeTime);
        Vec3 sitePlane = siteFuture.RejectFrom(n);
        double phi = MathUtil.Wrap2Pi(System.Math.Atan2(Vec3.Dot(Vec3.Cross(k.R, sitePlane), n), Vec3.Dot(k.R, sitePlane)));
        double target = MathUtil.Wrap2Pi(System.Math.PI + brakeArc);
        double crossTrack = Vec3.Angle(siteFuture, sitePlane) * planet.Radius;
        double rate = k.V.Length / rc;
        double wait = MathUtil.Wrap2Pi(phi - target) / System.Math.Max(rate, 1e-6);

        if (wait < 1.0 || wait > 2 * System.Math.PI / rate - 2.0)
        {
            _deorbitBurning = true;
            _deorbitTargetSpeed = vTarget;
            Event(s.Time, $"deorbit window: burning {vHoriz.Length - vTarget:0} m/s retrograde, periapsis {(rp - planet.Radius) / 1000:0.0} km, cross-track {crossTrack / 1000:0.0} km");
            return GuidanceCommand.Point(retro);
        }
        Diag.Status = Inv($"Deorbit in {wait:0} s (cross-track {crossTrack / 1000:0.0} km)");
        return GuidanceCommand.Point(retro);
    }

    private GuidanceCommand StepBoostback(in VehicleState s, PlanetModel planet, Vec3 requestedSite, Vec3 site, in Kin k, double dt)
    {
        bool correction = Phase == LandingPhase.Correction;
        string name = correction ? "Correction" : "Boostback";
        double tol = correction ? Settings.CorrectionThreshold / 3 : Settings.BoostbackTolerance;
        double maxThr = System.Math.Min(correction ? Settings.CorrectionMaxThrottle : Settings.BoostbackMaxThrottle, Settings.MaxThrottle);

        // The ground always wins: if the landing burn is due, go.
        if (CheckIgnition(s, planet, k))
        {
            return BeginLandingBurn(s, planet, requestedSite, k, $"LANDING BURN ignition during {name.ToLowerInvariant()}");
        }

        // Account for delta-v delivered since the last solve: measured (accelerometer minus drag) when
        // available, so ignition ramp-up and throttle lag are counted exactly; commanded otherwise.
        if (dt > 0 && _boostDv.LengthSquared > 0 && (_lastThrottle > 0 || s.EngineThrusting))
        {
            Vec3 dir0 = _boostDv.Normalized();
            // Trust the accelerometer only where drag is small enough not to spoil it.
            double delivered = s.MeasuredAccel.IsFinite && k.Q < 3000
                ? Vec3.Dot(s.MeasuredAccel - k.ADrag, dir0) * dt
                : Vec3.Dot(s.ThrustAxis, dir0) * _lastThrottle * k.AMax * dt;
            double left = _boostDv.Length - System.Math.Max(delivered, 0);
            _boostDv = left > 0 ? dir0 * left : Vec3.Zero;
        }

        // Anticipate the cut-off: the engine keeps pushing for a moment after it is told to stop
        // (spool-down, measurement lag). Stop early by the learned tail so the burn ends on target.
        if (_boostBurning && _lastThrottle > 0 && _boostDv.LengthSquared > 0)
        {
            double aNow = _lastThrottle * k.AMax;
            if (_boostDv.Length <= aNow * _tailTau)
            {
                _boostDv = Vec3.Zero;
                _boostCutAt = s.Time;
            }
        }

        // Re-solve faster near the end of the burn, where a stale solution costs precision.
        double interval = _boostDv.LengthSquared > 0 && _boostDv.Length < 60 ? Settings.PredictionInterval * 0.3 : Settings.PredictionInterval;
        if (s.Time - _lastPredictTime >= interval)
        {
            _lastPredictTime = s.Time;
            Vec3 aim = AimPoint(planet, site, k.R, k.V);
            var res = _targeting.Solve(planet, k.R, k.V, BallisticCoefficient, aim, 0);
            _lastEval = res;
            if (!res.Valid)
            {
                // One bad prediction is not a reason to stop: keep the last solution for a moment.
                _solveFailures++;
                if (_solveFailures < 6)
                {
                    Diag.Status = Inv($"{name}: prediction {(res.Incomplete ? "incomplete" : "without impact")}, holding last solution");
                    return _boostDv.LengthSquared > 1e-6
                        ? AlignedBurn(s, _boostDv.Normalized(), ThrottleForDv(_boostDv.Length, k.AMax, 1.5, maxThr, s.MinThrottle))
                        : GuidanceCommand.Point(k.AirSpeed > 3 ? -k.VRel.Normalized() : k.LocalUp);
                }
                return FinishBoostback(s, k, "no impact predicted, ending burn");
            }
            _solveFailures = 0;

            FillImpactDiag(res);
            Diag.Miss = ImpactTargeting.HorizontalMiss(res.Impact.PositionEpoch, site).Length;
            // Right after a cut: let the thrust tail die out before judging, and don't re-light the engine for
            // a correction smaller than the smallest impulse it can deliver.
            bool settling = s.Time - _boostCutAt < 1.0;
            double minImpulse = k.AMin * (_tailTau + 0.04) + 0.2;
            // (not a belly-flop ship: in KSA its jets push elsewhere, and 1 m/s is ~90 km of entry)
            if (res.JacobianValid && _boostBurning && !settling && RcsUsable(s) && !Settings.BellyFlop && res.DeltaV.Length < Settings.RcsHandoffDv)
            {
                FillImpactDiag(res);
                return FinishBoostback(s, k, Inv($"{name.ToLowerInvariant()} complete: miss {res.MissDistance:0} m, the RCS trims the last {res.DeltaV.Length:0.0} m/s"));
            }
            if (res.JacobianValid && _boostBurning && !settling && res.DeltaV.Length < minImpulse)
            {
                FillImpactDiag(res);
                return FinishBoostback(s, k, Inv($"{name.ToLowerInvariant()} complete: miss {res.MissDistance:0} m (residual {res.DeltaV.Length:0.0} m/s below the engine's minimum impulse)"));
            }
            if (res.JacobianValid && settling) { /* keep coasting until the tail is over */ }
            else if (res.JacobianValid)
            {
                // A small correction pointing behind us means we overshot a little: never flip the
                // vehicle for that, the coast corrections / landing burn divert will absorb it.
                bool behind = _boostBurning && res.DeltaV.Length < (Settings.BellyFlop ? 0.3 : 25) && Vec3.Angle(res.DeltaV, s.ThrustAxis) > 100 * MathUtil.Deg2Rad;
                if (behind)
                {
                    FillImpactDiag(res);
                    return FinishBoostback(s, k, Inv($"{name.ToLowerInvariant()} complete (slight overshoot): miss {res.MissDistance:0} m"));
                }
                _boostDv = res.DeltaV;
            }

            if (res.MissDistance < _bestMiss * 0.97)
            {
                _bestMiss = res.MissDistance;
                _stall = 0;
            }
            else if (_boostBurning)
            {
                _stall++; // only count while actually burning (turning towards the burn is not stalling)
            }

            double reserve = LandingReserve(planet, res, s);
            Diag.DeltaVReserve = reserve;
            Diag.BoostbackDv = _boostDv.Length;

            if (res.MissDistance <= tol)
                return FinishBoostback(s, k, Inv($"{name.ToLowerInvariant()} complete: miss {Diag.Miss:0} m"));
            // (a belly-flop ship above the air: 5 m/s is ~450 km of entry, and at 1 % throttle it closes slowly)
            if (_stall >= 8 && _boostDv.Length < (Settings.BellyFlop ? 0.3 : 5))
                return FinishBoostback(s, k, Inv($"{name.ToLowerInvariant()} converged: miss {Diag.Miss:0} m"));
            if (s.DeltaVLeft <= reserve)
                return FinishBoostback(s, k, Inv($"propellant reserve reached (dv {s.DeltaVLeft:0}, reserve {reserve:0}): miss {Diag.Miss:0} m"));
        }

        if (correction && k.HGround < Settings.CorrectionMinHeight * 0.5)
        {
            return FinishBoostback(s, k, "correction ended: too low");
        }
        // still turning towards the burn: a big turn in thick air (or one taking too long) is abandoned - a long
        // booster cannot swing sideways against the airflow and flying broadside drifts it away from the target
        if (correction && !_boostBurning && _boostDv.LengthSquared > 1e-6)
        {
            double toGo = Vec3.Angle(s.ThrustAxis, _boostDv.Normalized()) * MathUtil.Rad2Deg;
            if (toGo < _turnBestToGo - 3)
            {
                _turnBestToGo = toGo;
                _turnBestAt = s.Time;
            }
            // only in the air: in vacuum a heavy ship just turns slowly (and abandoning left it thousands of km off)
            bool stuck = k.Q > Settings.CorrectionMaxQ && s.Time - _turnBestAt > 6;
            if (stuck || k.Q > 0.2 * Settings.CorrectionMaxQ && s.Time - _phaseStart > Settings.CorrectionTurnTimeout)
                return FinishBoostback(s, k, Inv($"correction abandoned: cannot turn the last {toGo:0} deg to the burn (q {k.Q / 1000:0.0} kPa, {s.Time - _phaseStart:0} s)"));
        }

        if (_boostDv.LengthSquared < 1e-6)
        {
            Diag.Status = name + ": solving";
            return GuidanceCommand.Point(k.AirSpeed > 3 ? -k.VRel.Normalized() : k.LocalUp);
        }

        Vec3 dir = _boostDv.Normalized();
        double thr = ThrottleForDv(_boostDv.Length, k.AMax, 1.5, maxThr, s.MinThrottle);
        var cmd = AlignedBurn(s, dir, thr);
        if (cmd.EngineOn) _boostBurning = true;
        Diag.Status = cmd.EngineOn
            ? Inv($"{name}: {_boostDv.Length:0} m/s to go, miss {Diag.Miss / 1000:0.00} km")
            : Inv($"{name}: turning ({Vec3.Angle(s.ThrustAxis, dir) * MathUtil.Rad2Deg:0} deg to go)");
        return cmd;
    }

    private GuidanceCommand FinishBoostback(in VehicleState s, in Kin k, string message)
    {
        if (Phase == LandingPhase.Correction) _corrections++;
        _lastCorrectionEnd = s.Time;
        _boostDv = Vec3.Zero;
        SetPhase(LandingPhase.Coast, s.Time, message);
        return GuidanceCommand.Point(k.AirSpeed > 3 ? -k.VRel.Normalized() : k.LocalUp);
    }

    private GuidanceCommand StepCoast(in VehicleState s, PlanetModel planet, Vec3 requestedSite, Vec3 site, in Kin k)
    {
        // angle of attack actually flown (nose to the air velocity): the measured drag belongs to it
        if (k.AirSpeed > 5 && s.ThrustAxis.LengthSquared > 0.5)
            _aoaFlown = System.Math.Clamp(Vec3.Angle(s.ThrustAxis, k.VRel) * MathUtil.Rad2Deg, 0, 90);
        Vec3 retro = k.AirSpeed > 3 ? -k.VRel.Normalized() : k.LocalUp;

        if (s.Time - _lastPredictTime >= Settings.PredictionInterval)
        {
            _lastPredictTime = s.Time;
            // a belly-flopping ship: predict with the angle-of-attack schedule it will actually fly
            bool bellyAir = Settings.BellyFlop && planet.HasAtmosphere && double.IsFinite(_aoaCmd);
            if (bellyAir)
            {
                double entryAoA = double.IsFinite(_dragModAoA) ? _dragModAoA : EntryPlanAoA;
                _predictor.BallisticScale = BellySchedule(entryAoA, DragReferenceAoA); _predictor.LiftScale = BellyLift(entryAoA);
                if (Banking) ApplyBankModel(EntryPlanAoA, LiftUpNow, _liftSide);
            }
            var eval = _targeting.Evaluate(planet, k.R, k.V, BallisticCoefficient, site, 0);
            _predictor.BallisticScale = null; _predictor.LiftScale = null; _predictor.LiftSideScale = null;
            ApplyPlanningSchedule(planet);
            _lastEval = eval;
            if (eval.Valid) FillImpactDiag(eval);
            else Diag.HasImpact = false;
        }

        if (CheckIgnition(s, planet, k))
        {
            return BeginLandingBurn(s, planet, requestedSite, k, "LANDING BURN ignition");
        }

        if (Settings.AutoEntryBurn && !Settings.BellyFlop && planet.HasAtmosphere && k.Alt < Settings.EntryBurnAltitude
            && k.AirSpeed > Settings.EntryBurnSpeedLimit && k.VUpLocal < 0
            && s.DeltaVLeft > 1.1 * LandingNeed(planet, _lastEval, s) + 60)
        {
            SetPhase(LandingPhase.EntryBurn, s.Time, Inv($"ENTRY BURN: airspeed {k.AirSpeed:0} m/s at {k.Alt / 1000:0.0} km"));
            return StepEntry(s, planet, requestedSite, site, k);
        }

        // ---- aerodynamic glide: how well does it really work? Compare the lateral aerodynamic acceleration
        // measured (thrust off) with what was commanded; the learned efficiency scales the authority used for
        // planning. It catches a vehicle that cannot hold the tilt (weak RCS against the weathercock moment),
        // missing fins, or a model that is simply off, and hands the job back to correction burns.
        LearnAeroEfficiency(s, k);
        LearnTiltResponse(s, k);
        // a belly-flopping Starship steers through its flap MODEL (the host solves the tilt from the real flap
        // geometry): the learned efficiency, made for boosters on grid fins, only switched its glide off
        double effK = Settings.BellyFlop ? 1.0 : MathUtil.Clamp(System.Math.Abs(_aeroEff), 0, 1.2);
        bool glideUsable = Settings.BellyFlop || _aeroSamples < 20 || System.Math.Abs(_aeroEff) >= Settings.FinGlideMinEfficiency;
        double effAuthority = AeroSteeringAvailable && glideUsable ? AeroAuthority * effK : 0;
        double tImpact = _lastEval.Valid ? _lastEval.Impact.Time : 0;
        // constant-acceleration reach over the remaining time, derated: the authority grows as the air thickens
        // but the last seconds are spent on the landing burn
        double glideReach = effAuthority > 0 && k.Q > 300 ? 0.5 * effAuthority * System.Math.Pow(System.Math.Max(tImpact - 8, 0), 2) * 0.7 : 0;
        Diag.GlideReach = glideReach;
        Diag.AeroEfficiency = _aeroEff;

        // What the landing burn itself can still walk sideways: unlimited for a vehicle that can hover (it
        // translates while hovering), only a few metres for one that cannot (a hoverslam lasts seconds).
        // Anything beyond that must be corrected now, with a small burn, even if it is a small miss.
        double burnReach = LandingBurnLateralReach(s, k);
        double corrThreshold = System.Math.Min(Settings.CorrectionThreshold, System.Math.Max(4.0, 0.5 * burnReach));
        // a vehicle that can hover walks the last hundreds of metres in the landing burn / terminal translation:
        // don't spend correction burns on what the predictor cannot resolve anyway
        if (IsHoverCapable(s, k)) corrThreshold = System.Math.Max(corrThreshold, System.Math.Max(Settings.CorrectionThreshold, 300.0));
        bool rcsHandles = RcsTrim(s, planet, site, k);
        bool wantCorr = !rcsHandles && _lastEval.Valid && _lastEval.MissDistance > corrThreshold && _lastEval.MissDistance > glideReach;
        if (!wantCorr) _corrWantSince = double.NaN;
        else if (double.IsNaN(_corrWantSince)) _corrWantSince = s.Time;
        bool persistent = wantCorr && s.Time - _corrWantSince >= 3.0;
        double corrMinHeight = _lastEval.MissDistance > Settings.CorrectionThreshold ? Settings.CorrectionMinHeight : 800.0;
        // Belly-flop ship above the air: an engine correction whenever the miss is more than the entry's drag modulation
        // should be asked to take (the turn to the entry attitude, a low orbit... anything after the deorbit burn), with
        // time left to turn back to the entry attitude (slowly). The old gate asked for a miss both > 400 km and < 25 km:
        // never (23:12 flight: 7.8 km after the burn, 150-300 km after the turn, nothing done about it).
        double tAir = k.VUpLocal < -1 ? (k.Alt - EntryInterface(planet)) / -k.VUpLocal : double.PositiveInfinity;
        // (only once the RCS can no longer do it: an engine burn means a turn away and back, and each turn kicks)
        // (... and only if the jets can do it: 732 km was beyond them and nothing was done at all)
        double rcsBudget = Settings.EntryTrimMaxDv - _vtDvUsed;
        double rcsNeed = double.IsFinite(_vtSens) && System.Math.Abs(_vtSens) > 100 && _lastEval.Valid
            ? System.Math.Abs(_lastEval.MissAlongTrack / _vtSens)
              + (double.IsFinite(_vtSensCross) && System.Math.Abs(_vtSensCross) > 50 ? System.Math.Abs(_lastEval.MissCrossTrack / _vtSensCross) : 0)
            : double.PositiveInfinity;
        bool rcsLeft = Settings.EntryRcsFirst && RcsUsable(s) && rcsBudget > 2 && _vtFlips <= 2 && (_eaState != 3 || rcsNeed < System.Math.Min(rcsBudget, 25));
        bool bellyVacuumCorr = Settings.BellyFlop && planet.HasAtmosphere && k.Alt > EntryInterface(planet) && k.Q < 5
                               && _eaState != 1 && tAir > Settings.BellyVacuumCorrectionLead && !rcsLeft
                               // not once trimmed: a burn means two turns and every vacuum turn kicks the ship tens of km
                               // (21:37 flight: 2.4 km after the trim; at 167 km the switch to the entry prediction read a
                               // false -48 km / 4.6 km across, the burn + 111 deg turn back left it 150 km long)
                               && !(Settings.NoCorrectionAfterTrim && _eaState == 3)
                               && (_lastEval.MissDistance > Settings.BellyVacuumCorrectionMiss
                                   // across the track the entry has little authority (the flaps took 3.7 km to 2.7 in the
                                   // sim) but an engine is precise there (~1 km per m/s, not ~90 as along the track)
                                   // (with hull lift the bank takes the cross-track: no burn - the 23:11 flight burnt three times
                                   // for 15 km across left by the RCS trim)
                                   || !Banking && System.Math.Abs(_lastEval.MissCrossTrack) > Settings.BellyVacuumCorrectionCross);
        if (Settings.CoastCorrections && persistent && _corrections < 4 && _lastEval.MissDistance > corrThreshold
            && (_lastEval.MissDistance < Settings.MaxCorrectionMiss || bellyVacuumCorr)
            && k.HGround > corrMinHeight && _lastEval.Impact.Time > 12
            && s.DeltaVLeft > LandingReserve(planet, _lastEval, s) + 100 && !Diverted
            && s.Time - _lastCorrectionEnd > 20 && s.Time - _phaseStart > 1.5   // let the host publish fin authority
            && (!Settings.BellyFlop || bellyVacuumCorr)   // in the air the entry drag modulation and the flaps steer it
            && _lastEval.MissDistance > glideReach)
        {
            if (Settings.BellyFlop) _eaState = 0;          // turn back to the entry attitude (slowly) after the burn
            SetPhase(LandingPhase.Correction, s.Time, Inv($"coast correction: predicted miss {_lastEval.MissDistance:0} m, glide can only remove ~{glideReach:0} m (efficiency {_aeroEff:0.00})"));
            return GuidanceCommand.Point(retro);
        }

        // a booster above the air: engines-down (the entry attitude) at once and held, one turn only
        if (Settings.HoldEntryAttitudeInVacuum && !Settings.BellyFlop && planet.HasAtmosphere && k.Q < 50)
            retro = k.LocalUp;
        var coast = GuidanceCommand.Point(retro);
        AeroSteeringActive = false;
        // keep steering (and learning) even while the response looks weak: the correction-burn decision above
        // already accounts for it through glideReach
        // Glide only while it demonstrably works: in KSA a tilted booster mostly gains DRAG (its bounding box shows
        // its long side to the flow) and little lift, so a weak or reversed glide just makes it fall short. Once
        // measured below ~0.4 of the model, fly straight (predictable drag) and let correction burns do the job.
        bool glideWorks = Settings.BellyFlop || _aeroSamples < 20 || System.Math.Abs(_aeroEff) >= Settings.FinGlideMinEfficiency;
        bool fullFins = Settings.FinGlideMinEfficiency <= 0;   // steer with the full modelled authority
        // a miss far beyond what gliding can take out: fly neutral (saturated tilt commands only upset the ship; the
        // pilot's V3, 80 km off, tumbled at the transonic)
        bool hopeless = Settings.BellyFlop && glideReach > 0 && _lastEval.Valid && _lastEval.MissDistance > 4 * glideReach + 2000;
        if (AeroSteeringAvailable && glideWorks && !hopeless && k.Q > 300 && _lastEval.Valid && _lastEval.Impact.Time > 3 && k.AirSpeed > 20)
        {
            // Walk the impact point onto the target with body lift: constant lateral acceleration that
            // cancels the predicted miss over the remaining time (with some extra gain), within authority.
            // The command is divided by the learned efficiency so the vehicle tilts more when it under-delivers.
            double T = _lastEval.Impact.Time;
            // A belly-flopping ship (KSA: no body lift) only drifts at ~ (a_lat / g) x airspeed: the drag of the fall
            // eats a gentle constant-acceleration glide (the sim: 1 km miss, 0.2 m/s drift, never closing). Push hard
            // while it is still fast; the landing burn and the hover translation take the last metres.
            double gainG = Settings.BellyFlop ? Settings.BellyGlideGain : Settings.FinSteeringGain;
            Vec3 a = _lastEval.Miss * (-gainG / (T * T));
            // Belly-flop ship: the flaps only move it while it still flies horizontally. Below ~20 km it falls flat and
            // the air eats any sideways drift (0.5 m/s in the game with 0.06 m/s2 of flap force), so the miss must be
            // gone by then: spread it over the time left to that height, not to the ground (the time to impact asked
            // 0.02-0.04 m/s2 at 50 km with 0.2-0.4 available, and 250 m were left for the landing burn).
            // (only while it still flies fast: a fall that starts at 25 km / 500 m/s asked it at once and the belly
            // swung 33 deg off)
            if (Settings.BellyFlop && Settings.BellyGlideEndAltitude > 0 && k.Alt > Settings.BellyGlideEndAltitude && k.AirSpeed > 800)
            {
                double tg = System.Math.Max((k.Alt - Settings.BellyGlideEndAltitude) / System.Math.Max(-k.VUpLocal, 30), 15);
                double kg = Settings.BellyGlideEndGain / (tg * tg);
                if (kg > gainG / (T * T)) a = _lastEval.Miss * -kg;
            }
            a = a.RejectFrom(k.VRel.Normalized());
            // command within the modelled authority (at least a third of it, so the response keeps being measured
            // even when it looks weak or reversed)
            double cmdAuthority = Settings.BellyFlop || fullFins ? AeroAuthority : AeroAuthority * System.Math.Max(System.Math.Abs(_aeroEff), 0.35);
            if (cmdAuthority > 0 && a.Length > cmdAuthority) a = a.Normalized() * cmdAuthority;
            // steer with the sign the vehicle really responds with (the in-game response has been seen to be
            // opposite to the model), and harder when it under-delivers
            // Confident response: compensate a weak one. Uncertain one (|eff| small, possibly changing sign):
            // steer gently until it has been measured, a wrong-way glide at full tilt drifts kilometres.
            double gain = Settings.BellyFlop ? 1.0 : System.Math.Abs(_aeroEff);
            double scale = gain >= 0.5 ? 1.0 / System.Math.Min(gain, 1.0) : fullFins ? 1.0 : 0.5;
            Vec3 sent = a * ((Settings.BellyFlop || _aeroEff >= 0 ? 1.0 : -1.0) * scale);
            if (Settings.BellyFlop)
            {
                // a Starship tilts its whole body to glide: a command that flips side every second or two sets the
                // flaps see-sawing. Low-pass it (2 s); the impact point moves slowly anyway
                double dtA = s.Time - _aeroCmdTime;
                if (_aeroSentF.IsFinite && dtA > 0 && dtA < 1)
                    sent = _aeroSentF + (sent - _aeroSentF) * (dtA / (2.0 + dtA));
                _aeroSentF = sent;
            }
            if (fullFins)
            {
                // Super Heavy (the pilot's kOS booster does the same): lean the body off the airflow by an angle that
                // gives the wanted side force, with the response measured in flight (sign and size), never flipping on
                // noise. The fins then hold that attitude.
                double slope = TiltSlope(k, out double sign);          // m/s^2 of side force per rad of lean
                double maxTilt = Settings.FinMaxTiltDeg * MathUtil.Deg2Rad;
                Vec3 want = _lastEval.Miss * (-gainG / (T * T));
                // in dense air the drag eats the sideways speed a lean builds: what moves the impact is the glide slope
                // (a_lat / g metres sideways per metre of fall). Ask for the slope that removes the miss in the height
                // left, with margin: the time law alone asked for 0.5-0.9 m/s2 of 3+ available until 10 km.
                if (Settings.FinGlideSlopeGain > 0 && _lastEval.MissDistance > 1)
                {
                    double hLeft = System.Math.Max(k.HGround, 1500);
                    double aSlope = Settings.FinGlideSlopeGain * k.GUp * _lastEval.MissDistance / hLeft;
                    if (aSlope > want.Length) want = _lastEval.Miss * (-aSlope / _lastEval.MissDistance);
                }
                // Last kilometres: arrive at the ignition height OVER the target and with no sideways speed (zero-effort
                // miss/velocity law). Aiming the ballistic impact let it arrive 50 m beside the tower still gliding at
                // 9 m/s: the landing burn braked that speed away in 2 s, stopped 40 m short and the booster hit the
                // tower on 3 engines.
                if (Settings.FinTerminalHeight > 0 && k.HBottom < 1.5 * Settings.FinTerminalHeight)
                {
                    double vDown = System.Math.Max(-k.VUpLocal, 5);
                    double aNet = System.Math.Max(PlanAccel(k) - k.GUp, 1);
                    double hIgn = vDown * vDown / (2 * aNet) + Settings.GateHeight;
                    // + the time the lean takes to change (a slow-turning booster overshot a bare ZEM/ZEV law at 4 m/s)
                    double tIgn = System.Math.Max((k.HBottom - hIgn) / vDown, 0) + 6;
                    Vec3 zem = k.RLat * (-6 / (tIgn * tIgn)) + k.VLat * (-4 / tIgn);
                    double w = MathUtil.Clamp((1.5 * Settings.FinTerminalHeight - k.HBottom) / (0.5 * Settings.FinTerminalHeight), 0, 1);
                    want = want * (1 - w) + zem * w;
                }
                // Upright for the ignition: the glide leans the nose AWAY from the target (the air pushes against the
                // lean); lit like that, the thrust along the nose drove the booster 6 m/s2 away for 2.5 s (12:27: 14 m ->
                // 36 m). Fade the lean out over the last seconds before the landing burn.
                // only really close to it: from the fall speed high up the "ignition height" came out at ~80 km and this
                // switched the fins off for the whole fast descent (12:46: no steering from 70 km down to 9 km)
                if (Settings.FinUprightLead > 0 && k.HBottom < 3000 && k.AirSpeed < 200)
                {
                    double vDn = System.Math.Max(-k.VUpLocal, 5);
                    double aN = System.Math.Max(PlanAccel(k) - k.GUp, 1);
                    double hI = vDn * vDn / (2 * aN) + Settings.GateHeight;
                    double tI = (k.HBottom - hI) / vDn;
                    if (tI < Settings.FinUprightLead) want *= MathUtil.Clamp(tI / Settings.FinUprightLead, 0, 1);
                }
                want = want.RejectFrom(k.VRel.Normalized());
                if (slope > 1e-6 && want.Length > slope * maxTilt) want = want.Normalized() * (slope * maxTilt);
                double tilt = slope > 1e-6 ? MathUtil.Clamp(want.Length / slope, 0, maxTilt) : 0;
                Vec3 retroAxis = -k.VRel.Normalized();
                Vec3 lean = want.LengthSquared > 1e-12 ? want.Normalized() * sign : Vec3.Zero;
                coast.Direction = tilt > 1e-4 ? (retroAxis * System.Math.Cos(tilt) + lean * System.Math.Sin(tilt)).Normalized() : retroAxis;
                coast.HoldAttitude = true;
                Diag.FinTiltDeg = tilt * MathUtil.Rad2Deg;
                _aeroCmdPrev = want;
                _aeroCmdTime = s.Time;
                Diag.AeroCommand = want.Length;
                AeroSteeringActive = true;
            }
            else
            {
            // ship catch, heading locked along the chopsticks: the flaps steer only ALONG them (a pitch of the nose). Across
            // they banked the ship 10-28 deg, rocking with a ~20 s period (weak, sign-flipping aero response that slow), and
            // the flip pitched it up in that tilted plane: the nose swung 27 deg sideways and the kick went 16-21 deg off
            // the arms, 3 m/s to one side or the other (10-10 drops, flight recorder). Across is the jets' job
            // (FinalAcrossTrim), the belly stays level for the flip.
            if (LevelBellyForFlip && FinalBellyHeading.IsFinite && FinalHeadingActive(k) && k.HPad < FinalBellyLockHeight)
            {
                Vec3 axL = FinalBellyHeading.RejectFrom(k.LocalUp);
                if (axL.LengthSquared > 1e-6)
                {
                    axL = axL.Normalized();
                    sent = axL * Vec3.Dot(sent, axL);
                }
            }
            _aeroCmdPrev = sent;
            _aeroCmdTime = s.Time;
            Diag.AeroCommand = a.Length;
            coast.AeroAccel = sent;
            AeroSteeringActive = true;
            }
        }
        else
        {
            _aeroCmdPrev = Vec3.Zero;
            Diag.AeroCommand = 0;
        }
        // a Starship sets its entry attitude in vacuum, right after the deorbit burn (turning 140 deg from
        // retrograde at the edge of the air left it tumbling into the entry)
        // in vacuum, far from the entry interface: drift (the belly attitude held for 20 min cost 16 t of methalox)
        if (Settings.BellyFlop && planet.HasAtmosphere && k.Alt > EntryInterface(planet))
        {
            double tEntry = k.VUpLocal < -1 ? (k.Alt - EntryInterface(planet)) / -k.VUpLocal : double.PositiveInfinity;
            // trimmed: drift on to the entry interface itself - the attitude was set for the air velocity THERE, and taking
            // over DriftLeadTime earlier (~167 km) meant a ~30 deg turn on the RCS (400-800 kg / 20 s and a kick of tens of km)
            // in air that does nothing yet (q < 10 Pa)
            if (tEntry > Settings.DriftLeadTime || Settings.NoCorrectionAfterTrim && Settings.EarlyEntryAttitude && _eaState == 3)
            {
                var early = EarlyEntryAttitude(s, planet, k);
                if (early.HasValue) return early.Value;
                Diag.Status = Inv($"Coasting to the entry, drifting (atmosphere in ~{(double.IsFinite(tEntry) ? tEntry / 60 : 99):0} min)");
                return GuidanceCommand.Free;
            }
        }
        if (Settings.BellyFlop && planet.HasAtmosphere && (k.Alt < planet.AtmosphereHeight || k.VUpLocal < 0))
        {
            coast = BellyCommand(coast, site, k, planet, s.Time);
            Diag.Status = _lastEval.Valid
                ? Inv($"Belly flop (AoA {Diag.BellyAoA:0} deg): impact in {_lastEval.Impact.Time:0} s, miss {Diag.Miss:0} m, flip + burn would stop at {Diag.PredictedStopHeight:0} m")
                : Inv($"Belly-first (AoA {Diag.BellyAoA:0} deg): no impact predicted");
            return coast;
        }
        string rcs = RcsTrimming ? Inv($" + RCS trim ({_rcsDv.Length:0.0} m/s)") : "";
        Diag.Status = _lastEval.Valid
            ? Inv($"{(AeroSteeringActive ? "Gliding on fins" : "Coasting")}{rcs}: impact in {_lastEval.Impact.Time:0} s, miss {Diag.Miss:0} m, braking burn would stop at {Diag.PredictedStopHeight:0} m")
            : "Coasting: no impact predicted";
        return coast;
    }

    // ---- RCS trims: a small predicted miss is taken out by translating on the RCS jets (no engine relight, almost no
    // propellant, no cut-off tail); only what the jets cannot do in time is left to an engine correction burn.
    private Vec3 _rcsDv;
    private Vec3 _rcsTranslate;
    private double _rcsLastTime = double.NaN;
    private double _rcsSolveTime = double.NegativeInfinity;
    private bool _rcsCanHandle;
    private bool _rcsFired, _rcsDisabled;
    private string _rcsBlockReason = "";
    private double _rcsSign = 1, _rcsCheckDv = double.NaN, _rcsFiredTime;

    /// <summary>True while the RCS is translating to trim the trajectory.</summary>
    public bool RcsTrimming => _rcsTranslate.LengthSquared > 0;

    private bool RcsUsable(in VehicleState s) => Settings.RcsCorrections && s.RcsLateralAccel > 0.02;

    private void RcsStop()
    {
        _rcsCheckDv = double.NaN;
        _rcsFiredTime = 0;
        _rcsDv = Vec3.Zero;
        _rcsTranslate = Vec3.Zero;
        _rcsCanHandle = false;
    }

    /// <summary>Ship catch: below the heading lock the flaps steer along the chopsticks only (belly level for the flip).</summary>
    public bool LevelBellyForFlip { get; set; }

    /// <summary>Tower catch: push a miss across the chopsticks out on the jets in the last part of the belly flop.</summary>
    public bool FinalAcrossTrim { get; set; }
    /// <summary>... down to this height (m; below it the flip and the burn take over).</summary>
    public double FinalAcrossTrimMinHeight { get; set; } = 600;

    private bool _acrossTrimOn;
    private double _acrossTrimSign = 1, _acrossTrimStart = double.NaN, _acrossTrimStartMiss;

    private bool FinalAcrossTrimStep(in VehicleState s, in Kin k)
    {
        _rcsTranslate = Vec3.Zero;
        Vec3 ax = FinalBellyHeading.RejectFrom(k.LocalUp);
        if (ax.LengthSquared < 1e-6) return false;
        ax = ax.Normalized();
        Vec3 m = _lastEval.Miss.RejectFrom(k.LocalUp);            // site -> predicted impact
        Vec3 mAcr = m - ax * Vec3.Dot(m, ax);
        double a = mAcr.Length;
        // hysteresis: start at 3 m across, stop at 1 m
        bool on = _acrossTrimOn ? a > 1.0 : a > 3.0;
        if (on && !_acrossTrimOn)
        {
            _acrossTrimStart = s.Time;
            _acrossTrimStartMiss = a;
            Event(s.Time, $"final glide: {a:0.0} m across the chopsticks, pushing it out on the RCS");
        }
        else if (!on && _acrossTrimOn) Event(s.Time, $"final glide: RCS across trim done ({a:0.0} m across)");
        _acrossTrimOn = on;
        if (!on) return true;
        // pushing the wrong way (the jets' sign on this vehicle): the miss grew over 8 s -> once the other way round
        if (s.Time - _acrossTrimStart > 8 && a > _acrossTrimStartMiss + 2)
        {
            _acrossTrimSign = -_acrossTrimSign;
            _acrossTrimStart = s.Time;
            _acrossTrimStartMiss = a;
            Event(s.Time, $"final glide: the across miss grew ({a:0.0} m): RCS push flipped");
        }
        else if (s.Time - _acrossTrimStart > 8) { _acrossTrimStart = s.Time; _acrossTrimStartMiss = a; }
        _rcsTranslate = -mAcr / a * _acrossTrimSign;
        return true;
    }

    /// <summary>Runs the RCS trim during the coast; true when the RCS is looking after the predicted miss.</summary>
    private bool RcsTrim(in VehicleState s, PlanetModel planet, Vec3 site, in Kin k)
    {
        double dt = double.IsNaN(_rcsLastTime) ? 0 : System.Math.Clamp(s.Time - _rcsLastTime, 0, 1);
        _rcsLastTime = s.Time;
        // what the jets delivered since the last step (commanded; the re-solve below corrects any error)
        if (dt > 0 && _rcsFired && _rcsDv.LengthSquared > 0)
        {
            double left = _rcsDv.Length - s.RcsLateralAccel * dt;
            _rcsDv = left > 0 ? _rcsDv.Normalized() * left : Vec3.Zero;
            _rcsFiredTime += dt;
        }
        if (_rcsDisabled) { RcsStop(); return false; }
        _rcsTranslate = Vec3.Zero;
        if (Settings.BellyFlop && planet.HasAtmosphere && k.Alt > EntryInterface(planet))
            return BellyVacuumTrim(s, planet, site, k);
        // tower catch, last part of the fall with the nose locked along the arms: the hull can only steer along its axis, a
        // miss ACROSS the arms stays (10-04 03:24 flight: 19-20 m across for the last 2 km, the burn swung it 20 m the other
        // way into a chopstick). The jets push it sideways, which the flaps cannot
        if (Settings.BellyFlop && FinalAcrossTrim && RcsUsable(s) && _lastEval.Valid && FinalHeadingActive(k)
            && k.HBottom > FinalAcrossTrimMinHeight && !Diverted)
            return FinalAcrossTrimStep(s, k);
        if (_acrossTrimOn) { _acrossTrimOn = false; Event(s.Time, $"final glide: RCS across trim stopped"); }
        if (!RcsUsable(s) || !_lastEval.Valid || Diverted || k.HGround < Settings.RcsCorrectionMinHeight || _lastEval.Impact.Time < 8
            // a belly-flopping ship in the air steers with its flaps and its drag
            || Settings.BellyFlop && (k.Q > 200 || planet.HasAtmosphere && k.Alt < planet.AtmosphereHeight))
        {
            RcsStop();
            return false;
        }

        bool active = _rcsDv.LengthSquared > 0;
        double interval = active ? 1.0 : Settings.PredictionInterval;
        if (s.Time - _rcsSolveTime >= interval)
        {
            _rcsSolveTime = s.Time;
            // hysteresis: start above the threshold, keep going down to half of it
            if (_lastEval.MissDistance > Settings.RcsTrimMiss * (active ? 0.5 : 1.0))
            {
                // jets without a push along the vehicle axis: solve across it
                bool axial = s.RcsAxialAccel >= 0.5 * s.RcsLateralAccel;
                Vec3 across = axial || s.ThrustAxis.LengthSquared < 0.5 ? Vec3.Zero : s.ThrustAxis;
                var res = _targeting.Solve(planet, k.R, k.V, BallisticCoefficient, AimPoint(planet, site, k.R, k.V), 0, 200, across);
                if (res.Valid && res.JacobianValid)
                {
                    double dv = res.DeltaV.Length;
                    // does translating help? After a few seconds on the jets the correction wanted must have shrunk;
                    // growing means the jets push the other way (or the pushes of the attitude control win)
                    if (active && _rcsFiredTime > 3 && double.IsFinite(_rcsCheckDv))
                    {
                        if (dv > _rcsCheckDv + 0.5 * s.RcsLateralAccel * _rcsFiredTime + 0.3)
                        {
                            if (_rcsSign > 0)
                            {
                                _rcsSign = -1;
                                Event(s.Time, $"RCS translation makes the miss grow ({_rcsCheckDv:0.0} -> {dv:0.0} m/s): direction flipped");
                            }
                            else
                            {
                                _rcsDisabled = true;
                                Event(s.Time, $"RCS translation does not move the impact point: RCS trims off, fins only");
                                RcsStop();
                                return false;
                            }
                        }
                        _rcsCheckDv = dv;
                        _rcsFiredTime = 0;
                    }
                    else if (!active || !double.IsFinite(_rcsCheckDv))
                    {
                        _rcsCheckDv = dv;
                        _rcsFiredTime = 0;
                    }
                    double tNeed = dv / s.RcsLateralAccel;
                    _rcsCanHandle = dv <= Settings.RcsCorrectionMaxDv && tNeed < 0.5 * _lastEval.Impact.Time;
                    if (_rcsCanHandle && !active)
                        Event(s.Time, $"RCS trim: miss {_lastEval.MissDistance:0} m, {dv:0.0} m/s on the jets (~{tNeed:0} s)");
                    _rcsDv = _rcsCanHandle ? res.DeltaV : Vec3.Zero;
                }
            }
            else
            {
                if (active) Event(s.Time, $"RCS trim complete: miss {_lastEval.MissDistance:0} m");
                _rcsDv = Vec3.Zero;
                _rcsCanHandle = false;
            }
        }
        if (_rcsDv.LengthSquared > 1e-6) _rcsTranslate = _rcsDv.Normalized();
        return _rcsCanHandle;
    }

    // ---- Belly-flop ship after the deorbit burn: ONE turn, at once, to the attitude it must have at the entry interface
    // (from the orbit), then drift. In KSA a turn on the jets kicks the ship (unbalanced jets: 18:47 +4.7 m/s, 21:48 +8
    // m/s radial and 6.4 t); done right after the burn, with ~25 min left, the kick is measured and trimmed away in
    // calm pulses, and the ship reaches the air already in attitude (no second turn).
    private int _eaState;                       // 0 not yet, 1 turning, 2 trimming, 3 drifting in attitude
    private Vec3 _eaNose, _eaBelly;
    private double _eaSettledSince = double.NaN, _eaTrimQuietSince = double.NaN;
    private bool _walkAbandoned;

    /// <summary>Where a belly-flop ship's entry really begins: KSA's atmosphere top (167 km on Earth, 1e-9 of the sea-level
    /// density) holds nothing that matters, and an orbit with its perigee just under it (22:10 flight: 178 x 158 km) skipped
    /// the one-turn-and-drift and was steered as if already in the air.</summary>
    private double EntryInterface(PlanetModel planet) => System.Math.Min(planet.AtmosphereHeight, Settings.EntryInterfaceAltitude);

    /// <summary>
    /// A belly-flop ship not yet flying its entry (deorbit, corrections, the coast above the air) is planned with the
    /// drag of the MIDDLE of the entry's drag-modulation range, not the flat belly: planned at full drag, the entry could
    /// only ever shed drag, so arriving long (a kick after the burn, an engine's minimum impulse: ~1 m/s = ~100 km) was
    /// beyond repair; the modulation's authority to add drag stops at 80 deg.
    /// </summary>
    private void ApplyPlanningSchedule(PlanetModel planet)
    {
        if (!Settings.BellyFlop || !planet.HasAtmosphere || double.IsFinite(_aoaCmd) || !Settings.PlanAtNominalEntryAoA)
            return;
        _predictor.BallisticScale = BellySchedule(NominalEntryAoA(), DragReferenceAoA);
        _predictor.LiftScale = BellyLift(NominalEntryAoA());          // the flaps' lift (prior until measured)
        if (Banking) ApplyPlanLift(NominalEntryAoA(), BankCosNominal);
    }

    /// <summary>Angle of attack in the middle of the entry's drag range (between EntryMinAoADeg and EntryMaxAoADeg).</summary>
    /// <summary>The entry angle everything is planned with (deorbit, corrections, the attitude it drifts in, the first
    /// entry predictions): the middle of the drag range when planning there, else EntryAoADeg. Planning at ~50 deg and
    /// then predicting the first entry seconds at 65 made a 0.5 km entry look 49 km off and fired a needless burn.</summary>
    private double EntryPlanAoA => Settings.BellyFlop && Settings.PlanAtNominalEntryAoA ? NominalEntryAoA() : Settings.EntryAoADeg;

    private double NominalEntryAoA()
    {
        if (Settings.NominalEntryAoADeg > 0) return Settings.NominalEntryAoADeg;
        double lo = Settings.EntryMinAoADeg, hi = StarshipAero.MaxDragAoA(lo, Settings.EntryMaxAoADeg);
        double target = 0.5 * (BellyDragFactor(lo) + BellyDragFactor(hi));
        for (int i = 0; i < 30; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (BellyDragFactor(mid) < target) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    private GuidanceCommand? EarlyEntryAttitude(in VehicleState s, PlanetModel planet, in Kin k)
    {
        if (!Settings.EarlyEntryAttitude) return null;
        if (_eaState == 3)
        {
            Diag.Status = "Coasting to the entry in entry attitude (drifting)";
            return GuidanceCommand.Free;
        }
        if (_eaState == 0)
        {
            if (!EntryInterfaceAttitude(planet, k, out _eaNose, out _eaBelly)) return null;
            _eaState = 1;
            Event(s.Time, $"turning to the entry attitude now, once (nose {Vec3.Angle(s.ThrustAxis, _eaNose) * MathUtil.Rad2Deg:0} deg away), then drifting to the air");
        }
        var hold = GuidanceCommand.Point(_eaNose);
        hold.Belly = _eaBelly;
        hold.HoldAttitude = true;
        double err = Vec3.Angle(s.ThrustAxis, _eaNose) * MathUtil.Rad2Deg;
        if (_eaState == 1)
        {
            if (err < 3) { if (double.IsNaN(_eaSettledSince)) _eaSettledSince = s.Time; }
            else _eaSettledSince = double.NaN;
            Diag.Status = Inv($"Turning to the entry attitude ({err:0} deg to go)");
            if (!double.IsNaN(_eaSettledSince) && s.Time - _eaSettledSince > 15)
            {
                _eaState = 2;
                _eaTrimQuietSince = double.NaN;
                _lastPredictTime = double.NegativeInfinity;
                Event(s.Time, $"in entry attitude: trimming the turn's kick on the RCS, then drifting");
            }
            return hold;
        }
        // trimming: BellyVacuumTrim fires calm pulses while this holds the attitude; quiet for 30 s -> drift
        if (!_vtActive) { if (double.IsNaN(_eaTrimQuietSince)) _eaTrimQuietSince = s.Time; }
        else _eaTrimQuietSince = double.NaN;
        if (_eaState == 2 && !double.IsNaN(_eaTrimQuietSince) && s.Time - _eaTrimQuietSince > 30)
        {
            _eaState = 3;
            Event(s.Time, $"entry trimmed (along-track {(_lastEval.Valid ? _lastEval.MissAlongTrack / 1000 : double.NaN):0.0} km): drifting to the air in attitude");
            return GuidanceCommand.Free;
        }
        Diag.Status = Inv($"In entry attitude, trimming: along-track {(_lastEval.Valid ? _lastEval.MissAlongTrack / 1000 : double.NaN):0.0} km");
        return hold;
    }

    /// <summary>Belly attitude (entry angle of attack) for the air velocity the ship will have at the entry interface, from
    /// the Keplerian orbit (an inertially fixed attitude it can drift in).</summary>
    private bool EntryInterfaceAttitude(PlanetModel planet, in Kin k, out Vec3 nose, out Vec3 belly)
    {
        nose = belly = Vec3.Zero;
        Vec3 r = k.R, v = k.V;
        Vec3 h = Vec3.Cross(r, v);
        double mu = planet.Mu, rl = r.Length;
        Vec3 eVec = Vec3.Cross(v, h) / mu - r / rl;
        double e = eVec.Length, p = h.LengthSquared / mu, re = planet.Radius + EntryInterface(planet);
        if (e < 1e-6) return false;
        double c = (p / re - 1) / e;
        if (c < -1 || c > 1) return false;
        Vec3 hn = h.Normalized();
        double Theta(Vec3 pos, bool ascending)
        {
            double th = System.Math.Acos(System.Math.Clamp(Vec3.Dot(eVec, pos) / (e * pos.Length), -1, 1));
            return ascending ? th : 2 * System.Math.PI - th;
        }
        double thNow = Theta(r, Vec3.Dot(r, v) >= 0);
        double thE = 2 * System.Math.PI - System.Math.Acos(c);               // descending through the interface
        double dth = thE - thNow;
        while (dth < 0) dth += 2 * System.Math.PI;
        Vec3 upE = (Mat3.AxisAngle(hn, dth) * (r / rl)).Normalized();
        double vr = mu / h.Length * e * System.Math.Sin(thE), vt = mu / h.Length * (1 + e * System.Math.Cos(thE));
        Vec3 vE = upE * vr + Vec3.Cross(hn, upE) * vt;
        Vec3 rE = upE * re;
        Vec3 vRelE = vE - planet.SurfaceVelocity(rE);
        (nose, belly) = FlapControl.BellyAttitude(vRelE, upE, vRelE.RejectFrom(upE), EntryPlanAoA);
        return nose.IsFinite && belly.IsFinite;
    }

    // ---- Belly-flop ship above the air: along-track trim on the RCS once the entry attitude is held. The turn to that
    // attitude kicks the ship (unbalanced jets: +4.7 m/s radial, 1.8 t, pilot's 18:47 flight) and a shallow entry moves
    // its impact ~60 km per m/s: 22 km predicted before the turn, ~390 km after, beyond what the drag modulation can
    // take back. Only the along-track part (the plane was set by the deorbit burn; the jets cannot turn it).
    private double _vtSensCross = double.NaN;
    private double _vtSens = double.NaN, _vtSensTime = double.NegativeInfinity, _vtLastAlong = double.NaN, _vtFireStart;
    private int _vtSign = 1, _vtFlips;
    private double _vtPulseEnd = double.NaN, _vtWaitUntil = double.NegativeInfinity, _vtDvUsed;
    // the trim books only what the jets really fired (18:16 and 22:12 flights: 90 s of "trim", 0 kg burnt, the budget spent on
    // paper and the trim declared complete with the error untouched)
    private double _vtPulseDv, _vtPulseFired, _vtLastTick = double.NaN, _vtNotFiring;
    private bool _vtNotFiringLogged, _vtGaveUp;
    private bool _vtActive;

    private bool BellyVacuumTrim(in VehicleState s, PlanetModel planet, Vec3 site, in Kin k)
    {
        double tEntry = k.VUpLocal < -1 ? (k.Alt - EntryInterface(planet)) / -k.VUpLocal : double.PositiveInfinity;
        // drifting (no attitude held, the jets would not be fired) or too close to the air; with the early entry attitude
        // only while trimming after the turn (never during the turn: the kick makes the error swing +-25 km a second)
        bool inWindow = Settings.EarlyEntryAttitude ? _eaState == 2 || (_eaState != 3 && tEntry <= Settings.DriftLeadTime && _eaState != 1)
                                                    : tEntry <= Settings.DriftLeadTime;
        if (!inWindow || tEntry < 20 || !_lastEval.Valid || !RcsUsable(s) || _vtFlips > 2 || _vtGaveUp)
        {
            _vtActive = false;
            return false;
        }
        // calm pulses: fire what the last prediction asks, then let the predictions settle before looking again (a
        // bang-bang on a noisy error fired ~6 m/s along the track, 88 km per m/s: 21:48 flight)
        if (s.Time < _vtWaitUntil)
        {
            _rcsTranslate = Vec3.Zero;
            return true;
        }
        // along AND across the track: the turn's kick also has a sideways part (21:48: -2.5 m/s, ~2 km off the track
        // left for the flaps in the sim)
        double along = _lastEval.MissAlongTrack, cross = _lastEval.MissCrossTrack;
        Vec3 vHat = k.V.Normalized();
        Vec3 nHat = Vec3.Cross(k.R, k.V).Normalized();
        if (s.Time - _vtSensTime > 15 || !double.IsFinite(_vtSens))
        {
            _vtSensTime = s.Time;
            double entryAoA = double.IsFinite(_dragModAoA) ? _dragModAoA : EntryPlanAoA;
            _predictor.BallisticScale = double.IsFinite(_aoaCmd) ? BellySchedule(entryAoA, DragReferenceAoA) : null;
            _predictor.LiftScale = double.IsFinite(_aoaCmd) ? BellyLift(entryAoA) : null;
            if (Banking)
            {
                if (double.IsFinite(_aoaCmd)) ApplyBankModel(EntryPlanAoA, LiftUpNow, _liftSide);
                else ApplyPlanLift(NominalEntryAoA(), BankCosNominal);
            }
            var e0 = _targeting.Evaluate(planet, k.R, k.V, BallisticCoefficient, site, 0);
            var e1 = _targeting.Evaluate(planet, k.R, k.V + vHat, BallisticCoefficient, site, 0);
            var e2 = _targeting.Evaluate(planet, k.R, k.V + nHat, BallisticCoefficient, site, 0);
            _predictor.BallisticScale = null; _predictor.LiftScale = null; _predictor.LiftSideScale = null;
            _vtSens = e0.Valid && e1.Valid ? e1.MissAlongTrack - e0.MissAlongTrack : double.NaN;   // m per m/s along
            _vtSensCross = e0.Valid && e2.Valid ? e2.MissCrossTrack - e0.MissCrossTrack : double.NaN;   // m per m/s across
        }
        if (!double.IsFinite(_vtSens) || System.Math.Abs(_vtSens) < 100) { _vtActive = false; return false; }
        // Along the track only, and only what the drag modulation could not take (it has +-100 km and more at the
        // entry). In the game the jets never push cleanly: 5 m/s asked across (4.4 km) came with ~2 m/s along and 2.7 m/s
        // up, and at ~88 km per m/s the impact went from -37 to +372 km (22:37 flight). Across: the deorbit burn + flaps.
        // along and across: in pulses measured one by one the jets' dirty push is corrected by the next look (the 23:55
        // and 00:35 flights: -406 -> 1.5 km, -245 -> -3 km, -74 -> 2.7 km), and they need no turn - an engine
        // correction does, and every turn kicked the ship 100-250 km again (00:35: the last kick was never taken out)
        double needA = -along / _vtSens;
        double needC = Settings.EntryTrimCrossTrack && double.IsFinite(_vtSensCross) && System.Math.Abs(_vtSensCross) > 50 ? -cross / _vtSensCross : 0;
        Vec3 need = vHat * needA + nHat * needC;
        bool want = (System.Math.Abs(along) > (_vtActive ? Settings.EntryTrimMinMiss * 0.3 : Settings.EntryTrimMinMiss)
                     || needC != 0 && System.Math.Abs(cross) > (_vtActive ? 0.3 : 1.0) * Settings.EntryTrimMinCross)
                    && (_vtDvUsed < Settings.EntryTrimMaxDv - 0.05 || !double.IsNaN(_vtPulseEnd)) && need.Length < 30;
        if (!want)
        {
            if (_vtActive) Event(s.Time, $"entry trim complete: along-track {along / 1000:0.0} km, across {cross / 1000:0.0} km");
            _vtActive = false;
            return false;
        }
        double err = _lastEval.MissDistance;
        if (!_vtActive)
        {
            _vtActive = true;
            _vtFireStart = s.Time;
            _vtLastAlong = err;
            Event(s.Time, $"entry trim on the RCS: along-track {along / 1000:0.0} km, across {cross / 1000:0.0} km, {need.Length:0.0} m/s");
        }
        // the jets must make the error shrink; 30 s of firing that clearly made it grow (> 2 km, above the prediction
        // noise) means they push the other way round: flip (twice at most)
        if (s.Time - _vtFireStart > 30)
        {
            if (err > _vtLastAlong + 2_000)
            {
                _vtSign = -_vtSign;
                _vtFlips++;
                Event(s.Time, $"entry trim makes the error grow ({_vtLastAlong / 1000:0.0} -> {err / 1000:0.0} km): direction flipped");
            }
            _vtLastAlong = err;
            _vtFireStart = s.Time;
        }
        _rcsSign = 1;
        double accR = System.Math.Max(s.RcsLateralAccel, 1e-3);
        double dtT = double.IsFinite(_vtLastTick) ? System.Math.Clamp(s.Time - _vtLastTick, 0, 1) : 0;
        _vtLastTick = s.Time;
        if (!double.IsNaN(_vtPulseEnd) && dtT > 0)
        {
            if (_rcsFired) { _vtPulseFired += accR * dtT; _vtDvUsed += accR * dtT; _vtNotFiring = 0; }
            else _vtNotFiring += dtT;
        }
        if (_vtNotFiring > 8 && !_vtNotFiringLogged)
        {
            _vtNotFiringLogged = true;
            Event(s.Time, $"entry trim commanded but the jets are NOT firing: {(_rcsBlockReason.Length > 0 ? _rcsBlockReason : "translation blocked")}");
        }
        if (_vtNotFiring > 45)
        {
            _vtGaveUp = true;
            _vtActive = false;
            _vtPulseEnd = double.NaN;
            _rcsTranslate = Vec3.Zero;
            Event(s.Time, $"entry trim given up: the jets never fired ({_rcsBlockReason})");
            return false;
        }
        if (double.IsNaN(_vtPulseEnd))
        {
            // small pulses (<= 1 m/s), measured in between: the jets push dirty, the next look corrects it
            _vtPulseDv = System.Math.Min(System.Math.Min(need.Length, Settings.EntryTrimMaxDv - _vtDvUsed), System.Math.Min(1.0, accR * 20));
            _vtPulseFired = 0;
            _vtNotFiring = 0;
            _vtPulseEnd = double.PositiveInfinity;          // ends when fired, not when timed
        }
        if (_vtPulseFired >= _vtPulseDv)
        {
            _vtPulseEnd = double.NaN;
            _vtWaitUntil = s.Time + 10;                 // predictions settle (and the next one sees the result)
            _rcsTranslate = Vec3.Zero;
            _lastPredictTime = double.NegativeInfinity;
            return true;
        }
        _rcsTranslate = need.Normalized() * _vtSign;
        Diag.Status = Inv($"Entry trim on the RCS: along-track {along / 1000:0.0} km, across {cross / 1000:0.0} km");
        return true;
    }

    /// <summary>
    /// Starship belly-first attitude: nose `AoA` above the velocity in the vertical plane, belly into the flow; the
    /// AoA goes from the entry value (hypersonic) to the belly-flop value (subsonic). When falling straight down the
    /// nose points towards the site. The glide command (AeroAccel) is kept for the host (flap trim).
    /// </summary>
    /// <summary>Drag of the belly-first body at angle of attack a relative to flat (90 deg): KSA's box drag goes from
    /// the nose face (~NoseDragRatio of the belly) to the whole belly.</summary>
    private double BellyDragFactor(double aoaDeg) => StarshipAero.BellyDrag(aoaDeg);

    /// <summary>
    /// Entry range control by drag modulation (what a real Starship does with its lift; KSA has none, only the drag
    /// of the box it shows to the flow): predict the impact at the flattest and at the steepest allowed angle of
    /// attack and fly the one that puts it on the target. Correction burns cannot do it (the smallest Raptor impulse
    /// moves an entry's impact by ~100 km).
    /// </summary>
    private double DragModulatedAoA(PlanetModel planet, Vec3 site, in Kin k, double scheduled, double now)
    {
        if (k.Alt < Settings.DragModulationMinAltitude || k.AirSpeed < Settings.DragModulationMinSpeed) return scheduled;
        if (now - _dragModTime < 2.0 && double.IsFinite(_dragModAoA)) return _dragModAoA;
        _dragModTime = now;
        double cur = double.IsFinite(_dragModAoA) ? _dragModAoA : scheduled;
        double beta = BallisticCoefficient;
        if (!(beta > 0)) return scheduled;
        // most drag the hypersonic entry may use: 90 deg with the velocity still horizontal stands the ship vertical,
        // broadside (the pilot's V2/V3 flights: tumbling, 66 kPa, broke up). Real Starship enters at ~60-70 deg.
        double capF = System.Math.Clamp((k.AirSpeed - Settings.BellyAoAHighSpeed) / 2500.0, 0, 1);
        double lo = Settings.EntryMinAoADeg;
        // the most drag the allowed angles give (KSA: ~67 deg, not flat on the belly)
        double hi = StarshipAero.MaxDragAoA(lo, 90.0 + (Settings.EntryMaxAoADeg - 90.0) * capF);
        _predictor.BallisticScale = BellySchedule(hi, DragReferenceAoA); _predictor.LiftScale = BellyLift(hi);
        var eHi = _targeting.Evaluate(planet, k.R, k.V, beta, site, 0);
        _predictor.BallisticScale = BellySchedule(lo, DragReferenceAoA); _predictor.LiftScale = BellyLift(lo);
        var eLo = _targeting.Evaluate(planet, k.R, k.V, beta, site, 0);
        _predictor.BallisticScale = null; _predictor.LiftScale = null;
        if (!eHi.Valid || !eLo.Valid) return _dragModAoA = scheduled;
        double aHi = eHi.MissAlongTrack, aLo = eLo.MissAlongTrack;      // > 0: long
        double aoa;
        if (aHi >= 0) aoa = hi;                    // long even at full drag
        else if (aLo <= 0) aoa = lo;               // short even at the least drag
        else
        {
            // The range is far from linear in the angle (flat near 80-90 deg): a straight line between the two ends
            // settled 2-4 km short all the way down (sim, 120-60 km) and the authority ran out before the flip. The
            // angle flown now, with its predicted miss, splits the bracket: interpolate on the side holding the zero
            // (regula falsi, converging as the flown angle closes in).
            double aoa0 = double.IsFinite(_dragModAoA) ? _dragModAoA : double.NaN;
            double a0 = _lastEval.Valid ? _lastEval.MissAlongTrack : double.NaN;
            // only in the last part (below DragModulationRefineSpeed): high up, flying a low angle early let the learned drag lag
            // the angle and the prediction drift ~9 km long (sim from orbit); the plain line keeps it near full drag
            if (k.AirSpeed < Settings.DragModulationRefineSpeed
                && double.IsFinite(aoa0) && double.IsFinite(a0) && aoa0 > lo + 0.5 && aoa0 < hi - 0.5)
            {
                if (a0 > 0) aoa = aoa0 + (hi - aoa0) * a0 / (a0 - aHi);       // still long: between now and full drag
                else aoa = lo + (aoa0 - lo) * aLo / (aLo - a0);                // short: between least drag and now
            }
            else aoa = lo + (hi - lo) * aLo / (aLo - aHi);
        }
        Diag.DragModRange = (aLo - aHi) / 1000;
        return _dragModAoA = System.Math.Clamp(aoa, System.Math.Min(lo, hi), System.Math.Max(lo, hi));
    }

    private double _dragModAoA = double.NaN, _dragModTime = double.NegativeInfinity;

    // ---- lift steering (hull lift): bank + angle of attack ---------------------------------------------------------------
    // the lift the entry flies, as shares of the full lift at the plan's angle of attack: up (range) and side (cross-track)
    private double _liftUp = double.NaN, _liftSide, _liftAoA = double.NaN, _bankTime = double.NegativeInfinity;
    private double _bankCmd = double.NaN, _bankCmdTime;
    private double _hullLiftScale = 1, _hullLiftWeight;

    /// <summary>
    /// The hull lift really flown against the model: lift (the measured acceleration across the air velocity) over drag
    /// (along it), divided by the model's lift over drag at the angle flown. KSA's drag varies 15-20 % between flights and
    /// the flaps add a little lift: with the lift believed 30 % low the sim's entries skipped out of the air (thousands of km).
    /// </summary>
    private void LearnHullLift(in VehicleState s, in Kin k, double dt)
    {
        // off by default: in the game the hull lift IS this model (we apply it); the first sample below 80 deg (flaps' lift
        // included) replaced the model at once and the 00:47 flight's prediction jumped 1.5 -> 51 km at 62 km: 22 km short
        if (!Settings.LearnHullLift) return;
        var model = HullLiftOverDrag;
        if (model == null || dt <= 0 || !s.MeasuredAccel.IsFinite || s.EngineThrusting || s.CurrentThrottle > 0) return;
        if (s.Time - _lastThrustTime < 2.0 || k.Q < 100 || k.AirSpeed < Settings.BellyAoAHighSpeed || !double.IsFinite(_aoaFlown)) return;
        Vec3 flow = k.VRel.Normalized();
        double drag = -Vec3.Dot(s.MeasuredAccel, flow);
        if (drag < 0.3) return;
        double ldModel = model(_aoaFlown, k.AirSpeed);
        if (ldModel < 0.08 || _aoaFlown > 80) return;   // nearly flat on the belly: the ratio is all noise
        double ldMeas = s.MeasuredAccel.RejectFrom(flow).Length / drag;
        double sample = System.Math.Clamp(ldMeas / ldModel, 0.3, 3.0);
        _hullLiftScale = _hullLiftWeight < 2 ? sample : MathUtil.LowPass(_hullLiftScale, sample, dt, Settings.LiftLearnTau);
        _hullLiftWeight += dt;
        Diag.LiftRatio = ldMeas;
    }

    private double BankCosNominal => Settings.BankCosPlan != 0 ? Settings.BankCosPlan : 0.5 * (Settings.BankCosMin + Settings.BankCosMax);
    private double LiftUpNow => double.IsFinite(_liftUp) ? _liftUp : BankCosNominal;
    private double LiftAoA => double.IsFinite(_liftAoA) ? _liftAoA : EntryPlanAoA;

    /// <summary>The predictor flies the entry at `entryAoA` with the lift split into `up` and `side` shares of the full
    /// lift there (bank = atan2(side, up)), fading out along the angle-of-attack ramp to the belly flop as
    /// <see cref="BellyCommand"/> flies it.</summary>
    private void SetBankLift(double entryAoA, double up, double side)
    {
        var model = HullLiftOverDrag;
        if (model == null) return;
        double scale = _hullLiftScale;
        System.Func<double, double, double> ld = (a, sp) => scale * model(a, sp);
        if (!double.IsFinite(up)) up = BankCosNominal;
        // (up, side): shares of the whole lift at entryAoA (the angle actually flown); a magnitude below 1 is a bank
        // see-saw on average (the plan: so much up, the rest sideways both ways)
        double m = System.Math.Sqrt(up * up + side * side);
        double bank0 = m > 1e-9 ? System.Math.Atan2(side, up) : 0;
        double lo = Settings.BellyAoALowSpeed, span = System.Math.Max(Settings.BellyAoAHighSpeed - lo, 1), flat = Settings.BellyFlopAoADeg;
        double aoaE = entryAoA;
        _predictor.LiftScale = speed =>
        {
            double f = System.Math.Clamp((speed - lo) / span, 0, 1);
            return f <= 0 ? 0 : ld(flat + (aoaE - flat) * f, speed) * m * System.Math.Cos(bank0 * f);
        };
        _predictor.LiftSideScale = speed =>
        {
            double f = System.Math.Clamp((speed - lo) / span, 0, 1);
            return f <= 0 ? 0 : ld(flat + (aoaE - flat) * f, speed) * m * System.Math.Sin(bank0 * f);
        };
    }

    /// <summary>Angle of attack (from `baseAoA` up to LiftSteerMaxAoADeg) whose hull lift over drag is `share` of the one at
    /// `baseAoA` (hypersonic): less lift by turning the belly flatter into the flow.</summary>
    private double AoAForLiftShare(double baseAoA, double share)
    {
        var ld = HullLiftOverDrag;
        if (ld == null || share >= 0.999) return baseAoA;
        double l0 = ld(baseAoA, 5000);
        if (l0 <= 1e-9) return baseAoA;
        double lo = baseAoA, hi = System.Math.Max(Settings.LiftSteerMaxAoADeg, baseAoA);
        if (ld(hi, 5000) / l0 >= share) return hi;
        for (int i = 0; i < 25; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (ld(mid, 5000) / l0 > share) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>The predictor flies the lift steering's entry: (up, side) shares of the lift at `baseAoA`, the angle of
    /// attack raised to shed what is not used - its drag AND its lift. Every prediction of a banking entry goes through
    /// here (a coast prediction that took the raised angle for the base shed the lift twice: 1800 km "short" in the sim).</summary>
    private void ApplyBankModel(double baseAoA, double up, double side)
    {
        // in flight the lift not wanted is shed by the angle of attack: whole lift (unit shares) at the raised angle
        double m = System.Math.Sqrt(up * up + side * side);
        double aoa = AoAForLiftShare(baseAoA, System.Math.Min(m, 1));
        _predictor.BallisticScale = BellySchedule(aoa, DragReferenceAoA);
        double l = HullLiftOverDrag != null ? HullLiftOverDrag(baseAoA, 5000) : 0, la = HullLiftOverDrag != null ? HullLiftOverDrag(aoa, 5000) : 0;
        double k = la > 1e-9 ? l / la : 1;                 // shares of the lift at the base angle -> at the angle flown
        SetBankLift(aoa, up * k, side * k);
    }

    /// <summary>The plan's entry: the plan's angle, the whole lift, `up` of it up and the rest sideways both ways.</summary>
    private void ApplyPlanLift(double baseAoA, double up)
    {
        _predictor.BallisticScale = BellySchedule(baseAoA, DragReferenceAoA);
        SetBankLift(baseAoA, up, 0);
    }

    private ImpactTargeting.Result EvalBank(PlanetModel planet, Vec3 site, in Kin k, double baseAoA, double up, double side)
    {
        ApplyBankModel(baseAoA, up, side);
        var e = _targeting.Evaluate(planet, k.R, k.V, BallisticCoefficient, site, 0);
        _predictor.BallisticScale = null; _predictor.LiftScale = null; _predictor.LiftSideScale = null;
        return e;
    }

    /// <summary>
    /// Entry steering with the hull's lift (the real Starship / Shuttle way, with the angle of attack as a second knob):
    /// the up share of the lift that puts the predicted impact on the target along the track (regula falsi between the
    /// most and the least lift up), the side share that cancels the cross-track miss (linear between the two sides), and
    /// the bank = atan2(side, up). When the two need less than the whole lift the angle of attack rises (flatter belly,
    /// less lift) instead of the bank-reversal see-saw: reversals at +-65 km every 30 s and late rolls through "all lift
    /// up" (4 km long) in the sim.
    /// </summary>
    private void BankControl(PlanetModel planet, Vec3 site, in Kin k, double baseAoA, double now)
    {
        if (!double.IsFinite(_liftUp)) _liftUp = BankCosNominal;
        if (now - _bankTime < System.Math.Max(Settings.PredictionInterval, 1.0)) return;
        _bankTime = now;
        double cLo = Settings.BankCosMin, cHi = Settings.BankCosMax;
        // range: up share, with the side share flown now (it shortens the range a little too)
        double sideNow = System.Math.Clamp(_liftSide, -1, 1);
        var eHi = EvalBank(planet, site, k, baseAoA, cHi, sideNow * System.Math.Sqrt(System.Math.Max(1 - cHi * cHi, 0)));
        var eLo = EvalBank(planet, site, k, baseAoA, cLo, sideNow * System.Math.Sqrt(System.Math.Max(1 - cLo * cLo, 0)));
        if (!eLo.Valid) return;
        // all the lift up from high in the air glides beyond the predictor's horizon (or skips out): "no impact" there is
        // "very long", not "unknown" - giving up kept a stale lift share for 400 s and the sim's ship landed 2400 km short.
        // Bisect down from the top for the most lift up that still comes down.
        for (int i = 0; i < 6 && !eHi.Valid; i++)
        {
            cHi = 0.5 * (cLo + cHi);
            eHi = EvalBank(planet, site, k, baseAoA, cHi, sideNow * System.Math.Sqrt(System.Math.Max(1 - cHi * cHi, 0)));
        }
        if (!eHi.Valid) { _liftUp = cLo; return; }
        double aHi = eHi.MissAlongTrack, aLo = eLo.MissAlongTrack;      // > 0: long; more lift up = longer
        double up;
        if (aLo >= 0) up = cLo;                 // long even with the least lift up
        else if (aHi <= 0) up = cHi;            // short even with all of it up
        else
        {
            // The bracket is thousands of km wide from high up (all the lift up glides 10 000 km in the sim) and far from
            // linear: a straight line across it stayed 900 km short for 400 s. Regula falsi: the share flown now, with its
            // miss, splits the bracket, then two more steps on the half holding the zero.
            double lo = cLo, hi = cHi, mLo = aLo, mHi = aHi;
            double c0 = LiftUpNow, a0 = _lastEval.Valid ? _lastEval.MissAlongTrack : double.NaN;
            if (double.IsFinite(a0) && c0 > lo + 0.01 && c0 < hi - 0.01)
            {
                if (a0 > 0) { hi = c0; mHi = a0; } else { lo = c0; mLo = a0; }
            }
            up = lo + (hi - lo) * (0 - mLo) / (mHi - mLo);
            for (int it = 0; it < 2; it++)
            {
                var eMid = EvalBank(planet, site, k, baseAoA, up, sideNow * System.Math.Sqrt(System.Math.Max(1 - up * up, 0)));
                if (!eMid.Valid) break;
                double aM = eMid.MissAlongTrack;
                if (System.Math.Abs(aM) < 200) break;
                if (aM > 0) { hi = up; mHi = aM; } else { lo = up; mLo = aM; }
                up = lo + (hi - lo) * (0 - mLo) / (mHi - mLo);
            }
        }
        _liftUp = System.Math.Clamp(up, cLo, cHi);
        Diag.DragModRange = (aHi - aLo) / 1000;

        // cross-track: the side share, linear between all the side lift left one way and the other
        double sMax = System.Math.Sqrt(System.Math.Max(1 - _liftUp * _liftUp, 0));
        if (sMax > 0.05)
        {
            var eP = EvalBank(planet, site, k, baseAoA, _liftUp, sMax);
            var eM = EvalBank(planet, site, k, baseAoA, _liftUp, -sMax);
            if (eP.Valid && eM.Valid)
            {
                double cP = eP.MissCrossTrack, cM = eM.MissCrossTrack;
                double slope = (cP - cM) / (2 * sMax), c0 = 0.5 * (cP + cM);
                if (System.Math.Abs(slope) > 1e-6) _liftSide = System.Math.Clamp(-c0 / slope, -sMax, sMax);
            }
        }
        else _liftSide = 0;
        _liftAoA = AoAForLiftShare(baseAoA, System.Math.Min(System.Math.Sqrt(_liftUp * _liftUp + _liftSide * _liftSide), 1));
    }

    /// <summary>
    /// Belly-flop drag schedule for the predictor: the measured/prior coefficient belongs to the angle of attack
    /// flown now; ahead the ship flies `entryAoA` while fast and ramps to the belly-flop angle below
    /// BellyAoAHighSpeed. Predicting with today's drag missed that ramp by 1-1.4 km at the flip.
    /// </summary>
    private System.Func<double, double> BellySchedule(double entryAoA, double currentAoA)
    {
        double now = System.Math.Max(BellyDragFactor(currentAoA), 0.05);
        return speed =>
        {
            double f = System.Math.Clamp((speed - Settings.BellyAoALowSpeed) / System.Math.Max(Settings.BellyAoAHighSpeed - Settings.BellyAoALowSpeed, 1), 0, 1);
            double aoa = Settings.BellyFlopAoADeg + (entryAoA - Settings.BellyFlopAoADeg) * f;
            return BellyDragFactor(aoa) / now;
        };
    }

    /// <summary>Angle of attack the drag coefficient in use belongs to: the one flown once measured, the flat belly
    /// (90 deg) while it is still the prior. Taking the flown angle for the prior (at 150 km, 40 deg) predicted the
    /// whole-belly drag at 40 deg: "13 km short even at the least drag", stuck at 40 deg until the air was thick
    /// enough to measure (sim, inclined orbit: 3 km long at 60 km with no authority left).</summary>
    private double DragReferenceAoA => Settings.BellyFlop ? 90.0 : double.IsFinite(_ballistic) && _betaWeight > 0.5 ? CurrentBellyAoA : 90.0;

    private double CurrentBellyAoA => double.IsFinite(_aoaFlown) ? _aoaFlown : double.IsFinite(_aoaCmd) ? _aoaCmd : EntryPlanAoA;
    private double _aoaFlown = double.NaN;
    private Vec3 _bellyHeading = new(double.NaN, double.NaN, double.NaN);
    private Vec3 _aeroSentF = new(double.NaN, double.NaN, double.NaN);
    private double _aoaCmd = double.NaN, _aoaCmdTime, _aoaCmdTimePrev;

    private GuidanceCommand BellyCommand(GuidanceCommand coast, Vec3 site, in Kin k, PlanetModel planet, double now)
    {
        double f = System.Math.Clamp((k.AirSpeed - Settings.BellyAoALowSpeed) / System.Math.Max(Settings.BellyAoAHighSpeed - Settings.BellyAoALowSpeed, 1), 0, 1);
        // with hull lift the range and the cross-track are the lift's (bank + angle); without, the drag's
        if (Banking && f > 0) BankControl(planet, site, k, EntryPlanAoA, now);
        double entry = Banking ? LiftAoA : DragModulatedAoA(planet, site, k, EntryPlanAoA, now);
        double aoa = Settings.BellyFlopAoADeg + (entry - Settings.BellyFlopAoADeg) * f;
        // the body turns slowly: a drag-modulation step 40 -> 80 deg in one go left the ship chasing it
        if (double.IsFinite(_aoaCmd) && now > _aoaCmdTime)
        {
            double maxStep = Settings.BellyAoARate * (now - _aoaCmdTime);
            aoa = _aoaCmd + System.Math.Clamp(aoa - _aoaCmd, -maxStep, maxStep);
        }
        _aoaCmd = aoa;
        _aoaCmdTime = now;
        Diag.BellyAoA = aoa;
        // heading of the belly flop: the direction of travel while the path is shallow, then held (the real ship
        // does not turn its nose around above the pad)
        Vec3 vhz = k.VRel.RejectFrom(k.LocalUp);
        if (vhz.Length > 0.5 * k.VRel.Length && vhz.Length > 5) _bellyHeading = vhz.Normalized();
        else if (!_bellyHeading.IsFinite || _bellyHeading.LengthSquared < 0.5)
        {
            Vec3 toSite0 = (site - k.R).RejectFrom(k.LocalUp);
            _bellyHeading = toSite0.LengthSquared > 1 ? toSite0.Normalized() : k.LocalUp.AnyPerpendicular();
        }
        else if ((Settings.BellyFallYawRateDeg > 0 || Banking) && _lastEval.Valid && _lastEval.MissDistance > (FinalBellyByConvergence ? FinalBellyMinMiss : 30)
                 && !FinalHeadingActive(k))
        {
            // Falling flat: the flaps push the ship sideways (roll) far better than fore and aft (the pitch trims the
            // angle of attack): in the sim a 1.35 km cross-track miss went in 100 s, the along-track one never moved.
            // Turn the nose slowly so that the miss lies across the ship.
            Vec3 m = _lastEval.Miss.RejectFrom(k.LocalUp);
            // with hull lift the other way round: the hull lifts when it PITCHES (along its axis), not when it rolls, so
            // the nose (or tail) points along the miss and the glide pitches towards the target, as the real ship does
            Vec3 want = Banking ? m : Vec3.Cross(k.LocalUp, m);
            if (want.LengthSquared > 1e-6)
            {
                want = want.Normalized();
                Vec3 cur = _bellyHeading.RejectFrom(k.LocalUp).Normalized();
                // either way along the miss steers it (angle of attack up or down); a tower catch takes the one nearer
                // to "nose out along the chopsticks", so the final turn is short
                Vec3 pref = FinalBellyByConvergence && FinalBellyHeading.IsFinite ? FinalBellyHeading.RejectFrom(k.LocalUp) : cur;
                if (Vec3.Dot(want, pref.LengthSquared > 1e-6 ? pref : cur) < 0) want = -want;
                double ang = Vec3.Angle(cur, want);
                double yawRate = Banking ? System.Math.Max(Settings.BellyFallYawRateDeg, Settings.HullGlideYawRateDeg) : Settings.BellyFallYawRateDeg;
                double step = yawRate * MathUtil.Deg2Rad * System.Math.Max(now - _aoaCmdTimePrev, 0);
                if (ang > 1e-4)
                {
                    double t = System.Math.Min(step / ang, 1.0);
                    _bellyHeading = (cur * (1 - t) + want * t).Normalized();
                }
            }
        }
        // tower catch: the nose into the chopsticks for the last part of the fall (the flip pushes it along the nose)
        if (FinalHeadingActive(k) && _bellyHeading.IsFinite && _bellyHeading.LengthSquared > 0.5)
        {
            Vec3 want = FinalBellyHeading.RejectFrom(k.LocalUp);
            Vec3 cur = _bellyHeading.RejectFrom(k.LocalUp);
            if (want.LengthSquared > 1e-6 && cur.LengthSquared > 1e-6)
            {
                want = want.Normalized(); cur = cur.Normalized();
                double ang = Vec3.Angle(cur, want);
                double step = System.Math.Max(Settings.HullGlideYawRateDeg, 8) * MathUtil.Deg2Rad * System.Math.Max(now - _aoaCmdTimePrev, 0);
                if (ang > 1e-4)
                {
                    // a true rotation about the vertical, the short way round, at the yaw rate: blending two nearly opposite
                    // headings hardly turns at all (07:43 flight: 47 deg in 54 s of a 175 deg turn, nose still outwards at
                    // the flip, which then threw the ship 60 m further out)
                    double sign = Vec3.Dot(Vec3.Cross(cur, want), k.LocalUp) >= 0 ? 1 : -1;
                    _bellyHeading = cur.RotateAbout(k.LocalUp.Normalized(), sign * System.Math.Min(step, ang)).Normalized();
                }
            }
        }
        _aoaCmdTimePrev = now;
        Vec3 heading = _bellyHeading.RejectFrom(k.LocalUp);
        var (nose, belly) = FlapControl.BellyAttitude(k.VRel, k.LocalUp, heading, aoa);
        // ship tower catch, flat on its belly: the sideways push asked is made with the angle of attack by the MEASURED law
        // (along the nose only), not by the host's flap model - asked for -2.9 m/s2 it pitched to 58 deg, the wrong way
        // (+2 m/s2), and the miss went 80 -> 223 m (10-13 07:48 drop)
        if (FinalBellyByConvergence && f <= 0 && k.AirSpeed > 5 && coast.AeroAccel.LengthSquared > 1e-8 && BellyAlongGainPerDegKpa > 0)
        {
            Vec3 flowN = k.VRel.Normalized();
            Vec3 nl = nose.RejectFrom(flowN);
            double qk = k.Q / 1000;
            if (nl.LengthSquared > 1e-6 && qk > 0.05)
            {
                nl = nl.Normalized();
                double along = Vec3.Dot(coast.AeroAccel, nl);
                double dAoA = MathUtil.Clamp(-along / (BellyAlongGainPerDegKpa * qk), -25, 25);
                double aoaW = MathUtil.Clamp(aoa + dAoA, 62, 118);
                (nose, belly) = FlapControl.BellyAttitude(k.VRel, k.LocalUp, heading, aoaW);
                Diag.BellyAoA = aoaW;
                coast.AeroAccel = Vec3.Zero;          // done here: the host must not steer on top of it
            }
        }
        if (Banking && f > 0 && k.AirSpeed > 1)
        {
            // roll the lift about the air velocity (fading out with the angle-of-attack ramp to the belly flop); the host
            // must not re-bank for the glide on top of it
            // the bank turns at a limited rate the short way round, and holds while hardly any lift is asked (the angle of
            // attack sheds it: the bank then means nothing, and atan2 of two near-zero shares swung it 140 deg in the sim)
            double m = System.Math.Sqrt(LiftUpNow * LiftUpNow + _liftSide * _liftSide);
            double want = m > 0.15 ? System.Math.Atan2(_liftSide, LiftUpNow) : double.IsFinite(_bankCmd) ? _bankCmd : 0;
            if (!double.IsFinite(_bankCmd) || now <= _bankCmdTime) _bankCmd = want;
            else
            {
                double d = System.Math.IEEERemainder(want - _bankCmd, 2 * System.Math.PI);
                double step = Settings.BankRateDeg * MathUtil.Deg2Rad * (now - _bankCmdTime);
                _bankCmd = System.Math.IEEERemainder(_bankCmd + System.Math.Clamp(d, -step, step), 2 * System.Math.PI);
            }
            _bankCmdTime = now;
            double bank = _bankCmd * f;
            Vec3 flow = k.VRel.Normalized();
            nose = nose.RotateAbout(flow, bank).Normalized();
            belly = belly.RotateAbout(flow, bank).Normalized();
            if (k.AirSpeed > Settings.BellyAoAHighSpeed) coast.AeroAccel = Vec3.Zero;
            Diag.BankDeg = bank * MathUtil.Rad2Deg;
        }
        coast.Direction = nose;
        coast.Belly = belly;
        coast.HoldAttitude = true;
        coast.EngineOn = false;
        coast.Throttle = 0;
        return coast;
    }

    // ---- side force of the leaning body, measured: regression of the lateral acceleration on q x lean (forgetting ~30 s).
    // In KSA the booster's side force points AWAY from the side its nose leans to; the efficiency learner above,
    // fed with tiny commands against +-2 m/s^2 of attitude noise, kept flipping its sign and steered it the wrong way.
    private double _tiltXY, _tiltXX, _tiltYY, _tiltTime = double.NaN;
    private int _tiltN;

    private void LearnTiltResponse(in VehicleState s, in Kin k)
    {
        if (s.EngineThrusting || !s.MeasuredAccel.IsFinite || k.Q < 500 || k.AirSpeed < 30 || s.ThrustAxis.LengthSquared < 0.5) return;
        Vec3 flow = k.VRel.Normalized();
        if (Vec3.Dot(s.ThrustAxis, -flow) < 0.7) return;            // engines-first, within ~45 deg
        double dt = double.IsNaN(_tiltTime) ? 0.05 : MathUtil.Clamp(s.Time - _tiltTime, 0, 1);
        _tiltTime = s.Time;
        double f = System.Math.Exp(-dt / 30.0);
        Vec3 lean = s.ThrustAxis.RejectFrom(flow);                   // ~ lean angle (rad), direction of the nose
        Vec3 lat = s.MeasuredAccel.RejectFrom(flow);
        _tiltXY = _tiltXY * f + k.Q * Vec3.Dot(lat, lean);
        _tiltXX = _tiltXX * f + k.Q * k.Q * lean.LengthSquared;
        _tiltYY = _tiltYY * f + lat.LengthSquared;
        if (lean.Length > 0.005) _tiltN++;
    }

    /// <summary>Side force per radian of lean now (m/s^2) and its direction relative to the lean (+1 / -1).</summary>
    private double TiltSlope(in Kin k, out double sign)
    {
        double maxTilt = System.Math.Max(Settings.FinMaxTiltDeg * MathUtil.Deg2Rad, 0.05);
        double prior = AeroAuthority / maxTilt;                      // host model, before anything is measured
        sign = Settings.FinTiltPriorSign >= 0 ? 1 : -1;
        double corr = _tiltXX > 0 && _tiltYY > 0 ? _tiltXY / System.Math.Sqrt(_tiltXX * _tiltYY) : 0;
        Diag.AeroEfficiency = corr;
        if (_tiltN < 40 || System.Math.Abs(corr) < 0.3) return prior;
        sign = corr > 0 ? 1 : -1;
        double measured = System.Math.Abs(_tiltXY / _tiltXX) * k.Q;
        Diag.AeroAchieved = measured;
        // trust the measurement, within reason (the lean is small most of the time: don't let it run away)
        return MathUtil.Clamp(measured, 0.3 * prior, 3 * prior + 1e-6);
    }

    private void LearnAeroEfficiency(in VehicleState s, in Kin k)
    {
        if (s.EngineThrusting || !s.MeasuredAccel.IsFinite || k.AirSpeed < 30 || k.Q < 500) return;
        double cmd = _aeroCmdPrev.Length;
        if (cmd < 0.05 || s.Time - _aeroCmdTime > 1.0) return;
        Vec3 flow = k.VRel.Normalized();
        Vec3 lateral = s.MeasuredAccel.RejectFrom(flow);
        double achieved = Vec3.Dot(lateral, _aeroCmdPrev / cmd);
        _aeroAchievedF += (achieved - _aeroAchievedF) * 0.1;
        Diag.AeroAchieved = _aeroAchievedF;
        // attitude needs a few seconds to follow a new command: start learning after ~3 s of steering
        _aeroSamples++;
        if (_aeroSamples < 20) return;
        double ratio = MathUtil.Clamp(achieved / cmd, -1.5, 1.5);   // response to what was actually sent
        double prev = _aeroEff;
        _aeroEff = MathUtil.Clamp(_aeroEff + (ratio - _aeroEff) * 0.08, -1.2, 1.2);
        if (!_aeroFlipAnnounced && _aeroEff < -0.3)
        {
            _aeroFlipAnnounced = true;
            Event(s.Time, $"aerodynamic response has the opposite sign ({_aeroEff:0.00}): steering flipped");
        }
        else if (System.Math.Abs(prev) > 0.15 && System.Math.Abs(_aeroEff) <= 0.15 && s.Time - _glideWeakAt > 30 && (_glideWeakAt = s.Time) > 0)
            Event(s.Time, $"aerodynamic glide weak (achieves {_aeroAchievedF:0.00} of {cmd:0.00} m/s2): correction burns take over");
    }

    private GuidanceCommand StepEntry(in VehicleState s, PlanetModel planet, Vec3 requestedSite, Vec3 site, in Kin k)
    {
        if (CheckIgnition(s, planet, k))
        {
            return BeginLandingBurn(s, planet, requestedSite, k, "LANDING BURN ignition from entry burn");
        }
        double landingNeed = 1.1 * LandingNeed(planet, _lastEval, s) + 30;
        if (s.DeltaVLeft <= landingNeed)
        {
            _entryDone = true;
            SetPhase(LandingPhase.Coast, s.Time, Inv($"entry burn cut short to keep {landingNeed:0} m/s for landing (airspeed {k.AirSpeed:0} m/s)"));
            _lastPredictTime = double.NegativeInfinity;
            return GuidanceCommand.Point(-k.VRel.Normalized());
        }
        if (k.AirSpeed <= Settings.EntryBurnTargetSpeed)
        {
            _entryDone = true;
            SetPhase(LandingPhase.Coast, s.Time, Inv($"entry burn complete: airspeed {k.AirSpeed:0} m/s"));
            _lastPredictTime = double.NegativeInfinity;
            return GuidanceCommand.Point(-k.VRel.Normalized());
        }
        double thr = System.Math.Min(Settings.EntryBurnThrottle, Settings.MaxThrottle);
        var cmd = AlignedBurn(s, -k.VRel.Normalized(), thr);
        Diag.Status = Inv($"Entry burn: {k.AirSpeed:0} -> {Settings.EntryBurnTargetSpeed:0} m/s");
        return cmd;
    }

    /// <summary>
    /// Decides whether the landing burn must start now: simulate a retrograde braking burn at
    /// (1 - margin) of the available thrust from a short lead time ahead and light when it would only just
    /// stop above the gate.
    /// </summary>
    private bool CheckIgnition(in VehicleState s, PlanetModel planet, in Kin k)
    {
        if (k.AMax <= 0) return false;
        if (k.VUpLocal > 0 && k.HGround > 50 && !_forceIgnition) return false; // still climbing
        // a belly-flopping ship lights its engines only once the air has slowed it (flip + landing burn at the end of
        // the belly flop): a heavy one that "cannot stop" otherwise fired at 7 km/s in the upper atmosphere and broke up
        if (Settings.BellyFlop && !_forceIgnition && (k.AirSpeed > Settings.BellyIgnitionMaxSpeed || k.Q > 25_000)) return false;
        if (!_forceIgnition && Settings.IgnitionMaxDragG > 0 && k.ADrag.Length > Settings.IgnitionMaxDragG * k.GUp) return false;

        // Divert-aware ignition (Starship): the vertical stop below says "light at the last moment", which leaves no
        // time to walk sideways and the burn gave up on the target (diverted 0.4-1 km). Light as soon as waiting would
        // make the powered descent to the exact target impossible; the hover translation then takes it to the pad.
        if ((Settings.BellyFlop && Settings.AllowRetarget || Settings.WalkToTarget) && !Diverted && !_forceIgnition && k.Q > 100 && k.HGround > 300
            && s.Time - _divertCheckTime >= 0.5)
        {
            _divertCheckTime = s.Time;
            double lateral = _lastEval.Valid ? _lastEval.MissDistance : k.RLat.Length;
            double vDownNow = -k.VUpLocal;
            if (lateral > Settings.BellyDivertMinMiss && vDownNow > 1 && k.AMax > k.GUp)
            {
                // time to walk `lateral` metres at the burn's tilt limit (accelerate half way, brake half way) plus
                // the flip and the vertical stop; light when the fall has only that much time left
                double tilt = System.Math.Min(Settings.BurnMaxTiltDeg, Settings.WalkMaxTiltDeg) * MathUtil.Deg2Rad;
                double aLat = k.GUp * System.Math.Tan(tilt);
                double tWalk = WalkTime(lateral, aLat * Settings.WalkBrakeFraction, planet.DensityAt(k.Site.Length - planet.Radius));
                double aStop = System.Math.Max(k.AMax * Settings.MaxThrottle * 0.8 - k.GUp, 0.5);
                double tStop = vDownNow / aStop;
                double tNeeded = Settings.FlipLeadTime + tWalk + tStop + Settings.BellyDivertCheckAhead;
                double tFall = k.HGround / vDownNow;
                // propellant: hovering while walking, then the stop
                double hoverFrac = System.Math.Clamp(k.GUp / k.AMax, 0, 1);
                // the engines run for the walk or the descent, whichever is longer (the walk slows the fall)
                double tBurn = System.Math.Max(1.5 * tWalk, k.HGround / 25.0);
                double fuel = 1.5 * s.MassFlowMax * (hoverFrac * tBurn + 0.8 * tStop);
                if (tFall <= tNeeded && fuel < 0.7 * s.PropellantMass)
                {
                    Event(s.Time, $"landing burn early: {lateral:0} m to walk to the target ({tWalk:0} s, ~{fuel / 1000:0.0} t)");
                    _walk = true;
                    return true;
                }
            }
        }

        // thin air: as soon as the burn that follows the flip needs the braking it is planned with
        if (Settings.BurnAhead && !_forceIgnition)
        {
            if (!Settings.AutoLandingBurn || k.HGround > 60_000) return false;
            double ld = Settings.IgnitionLeadTime + Settings.FlipLeadTime;
            Vec3 a0 = k.GTot + k.ADrag, v1 = k.VRel + a0 * ld, r1 = k.RRel + k.VRel * ld + a0 * (0.5 * ld * ld);
            double h1 = System.Math.Min(Vec3.Dot(r1, k.Up) - k.Bottom, k.HGround + (k.VUpLocal + Vec3.Dot(v1, k.LocalUp)) / 2 * ld) - Settings.GateHeight, vg = GateSpeedFor(s, k);
            double vd = -Vec3.Dot(v1, k.Up); Vec3 vh = v1.RejectFrom(k.Up);
            double need = ThinAir.Needed(h1, vd, vg, vh, _trueLat.IsFinite ? _trueLat + k.VLat * ld : k.RLat, k.Up, k.GUp).Length;
            Diag.RequiredAccel = need; Diag.PredictedStopHeight = h1;
            return h1 < 50 || need >= PlanAccel(k);
        }

        // Rate limit the (cheap but not free) burn simulation high up; always run it close to the ground.
        bool close = k.HGround < 15_000 || _forceIgnition;
        if (!close && s.Time - _lastStopCheck < 0.5) return false;
        _lastStopCheck = s.Time;

        // Reference plane: the ground under the vehicle (radar) — works far away from the site too.
        Vec3 groundRef = k.LocalUp * (k.R.Length - (k.HGround + k.Bottom));
        Vec3 rRel = k.R - groundRef;
        double lead = Settings.IgnitionLeadTime + (Settings.BellyFlop && k.Q > 100 ? Settings.FlipLeadTime : 0);
        Vec3 aCoast = k.GTot + k.ADrag;
        Vec3 rL = rRel + k.VRel * lead + aCoast * (0.5 * lead * lead);
        Vec3 vL = k.VRel + aCoast * lead;
        double frac = k.AMax > 0 ? PlanAccel(k) / k.AMax : 0;
        var sim = StoppingBurn.Simulate(planet, groundRef, rL, vL, s.Mass, s.MaxThrust * frac, s.MassFlowMax * frac,
            IgnitionBallistic, GateSpeedFor(s, k), k.Bottom);
        Diag.PredictedStopHeight = sim.StopHeight;

        if (_forceIgnition) return true;
        if (!Settings.AutoLandingBurn) return false;
        if (sim.StopHeight > Settings.GateHeight + Settings.IgnitionSafetyHeight) return false;

        // A straight retrograde burn says "now". For fast, shallow (orbital) approaches that is pessimistic:
        // the powered descent can pitch up to hold altitude. Ask the ZEM/ZEV solver whether the target could
        // still be reached with margin if we waited; never wait inside the hard vertical stopping distance.
        double vDown = -k.VUpLocal;
        double hardStop = vDown > 0 && k.AMax > k.GUp ? vDown * vDown / (2 * (k.AMax * Settings.MaxThrottle - k.GUp)) : 0;
        if (k.HGround < 1.3 * hardStop + Settings.GateHeight * 2) return true;
        double vHorizLocal = k.VRel.RejectFrom(k.LocalUp).Length;
        if (vHorizLocal < 0.5 * k.AirSpeed) return true; // steep descent: the stop simulation is accurate

        // Still farther from the site than the braking distance: keep coasting towards it.
        double aBrake = System.Math.Max(k.AMax * Settings.MaxThrottle * (1 - Settings.BurnMargin), 0.05);
        double brakeDistance = vHorizLocal * vHorizLocal / (2 * aBrake);
        double siteDistance = Geo.SurfaceDistance(k.R, k.Site, planet.Radius);
        if (siteDistance > 1.3 * brakeDistance + 2000) return false;

        var p = BuildProblem(planet, k, double.PositiveInfinity, s);
        double minPeak = PoweredDescent.MinimumPeak(p, out _);
        Diag.RequiredAccel = minPeak;
        return !(minPeak < (1 - Settings.BurnMargin) * k.AMax * Settings.MaxThrottle * 0.85);
    }

    private double _divertCheckTime = double.NegativeInfinity;

    /// <summary>Time to walk `dist` metres sideways with `aLat` of lateral thrust, the speed capped by the broadside
    /// drag of an upright ship (its belly-on drag area): accelerate, cruise at the cap, brake.</summary>
    private double WalkTime(double dist, double aLat, double rho)
    {
        aLat = System.Math.Max(aLat, 0.1);
        double beta = System.Math.Max(BallisticCoefficient, 1e-5);
        double vCap = System.Math.Sqrt(aLat / (0.5 * System.Math.Max(rho, 1e-6) * beta));
        double vPeak = System.Math.Min(System.Math.Min(vCap, System.Math.Sqrt(dist * aLat)), Settings.WalkMaxSpeed);
        return dist / System.Math.Max(vPeak, 0.5) + vPeak / aLat;
    }
    private bool _walk;
    private double _entryHoldLogged = double.NegativeInfinity;
    private bool _enteredArms, _hoverInArms;
    private Vec3 _latInt;
    private double _latIntTime = double.NaN;

    /// <summary>The landing burn is walking sideways to the target.</summary>
    public bool Walking => _walk;

    /// <summary>
    /// Starship landing burn with a lateral walk: after the flip, brake to a controlled descent and translate to the
    /// target at the tilt limit (speed that can still be braked in the distance left), descending so that the gate is
    /// reached once over the target; then the terminal phase (vertical, hover-capable) sets it down on the spot.
    /// The generic powered-descent solver judged such walks infeasible (its tilt limits) or flew them wastefully.
    /// </summary>
    private GuidanceCommand StepWalk(in VehicleState s, PlanetModel planet, in Kin k)
    {
        double tilt = System.Math.Min(Settings.BurnMaxTiltDeg, Settings.WalkMaxTiltDeg) * MathUtil.Deg2Rad;
        double aLatMax = k.GUp * System.Math.Tan(tilt);
        double dist = k.RLat.Length;
        double h = k.HBottom - Settings.GateHeight;
        // never walk into an empty tank: keep what the stop and the touchdown need, else set down where it is
        double vDn = System.Math.Max(-k.VUp, 0);
        double stopFuel = s.MassFlowMax * (0.8 * vDn / System.Math.Max(k.AMax * 0.8 - k.GUp, 0.5)
                          + System.Math.Clamp(k.GUp / System.Math.Max(k.AMax, 1e-6), 0, 1) * 25);
        if (s.PropellantMass < stopFuel + 2000 && dist < 150)
        {
            // close: the terminal phase walks the rest on what is left
            _walk = false;
            SetPhase(LandingPhase.Terminal, s.Time, Inv($"terminal descent (propellant low): h {k.HBottom:0.0} m, {dist:0.0} m from target"));
            return StepTerminal(s, planet, k);
        }
        if (s.PropellantMass < stopFuel + 2000)
        {
            _walk = false;
            Event(s.Time, $"walk abandoned {dist:0} m from the target: propellant kept for the touchdown");
            _walkAbandoned = true;
            Diverted = true;
            // the point below, in the frame EffectiveSite expects (inertial at the divert time, turned with the planet
            // from then on). Converted to the epoch frame it lay 2190 km away: the ship went up at full thrust until its
            // tanks were empty (00:11 flight)
            // where it comes to rest with the sideways speed it has (no fuel for walking back to the point below)
            double vDnA = System.Math.Max(-k.VUpLocal, 1);
            double tStopA = vDnA / System.Math.Max(0.8 * k.AMax - k.GUp, 1);
            Vec3 below = (k.R + k.VLat * (0.5 * tStopA)).Normalized();
            _divertEpoch = below * (planet.Radius + planet.TerrainAt(planet.ToEpoch(below, s.Time)));
            _divertTime = s.Time;
            var k2 = new Kin(s, planet, EffectiveSite(planet, _divertEpoch, s.Time), Settings, BallisticCoefficient);
            return StepLandingBurn(s, planet, k2);
        }
        if ((dist < 3 && k.VLat.Length < 1.5 && h < Settings.GateHeight) || h <= 0)
        {
            _walk = false;
            SetPhase(LandingPhase.Terminal, s.Time, Inv($"terminal descent: h {k.HBottom:0.0} m, v_up {k.VUp:0.0} m/s, {dist:0.0} m from target"));
            return StepTerminal(s, planet, k);
        }
        // lateral: approach at the speed that can still be braked (60 % of the tilt limit), velocity loop
        // every second of the walk burns ~0.5 t hovering: walk in minimum time (braking profile at 85 % of the
        // tilt limit, stiff velocity loop), descending so that the gate comes with the end of the braking
        // Braking needs the vehicle turned the other way first: a 35 deg lean one side to 35 deg the other took a
        // Super Heavy seconds, and planned at 85 % of the tilt limit it went through the target at 39 m/s, 200 m past
        // it and back into the tower. Stopping distance = v * turn time + v^2 / (2 a), with a margin on a.
        double aBrake = Settings.WalkBrakeFraction * aLatMax;
        double alpha = s.AttitudeAccel > 1e-4 ? s.AttitudeAccel : 0.05;
        double tTurn = 2 * System.Math.Sqrt(2 * tilt / alpha) + 1.0;
        double vMax = aBrake * (-tTurn + System.Math.Sqrt(tTurn * tTurn + 2 * dist / aBrake));
        vMax = System.Math.Min(vMax, Settings.WalkMaxSpeed);
        Vec3 vDes = dist > 0.05 ? k.RLat * (-vMax / dist) : Vec3.Zero;
        // the lean it has now keeps pushing while it turns to a new one: steer on the velocity it will have by then
        // (without this a slow-turning booster overshot its speed by half and swung past the tower and back)
        double tLag = System.Math.Sqrt(2 * tilt / alpha);
        Vec3 aLatNow = s.ThrustAxis.RejectFrom(k.Up) * (s.CurrentThrottle * k.AMax);
        Vec3 vAhead = k.VLat + aLatNow * (0.5 * tLag);
        Vec3 aLat = (vDes - vAhead) * (1.2 / (1 + 0.5 * tLag));
        if (aLat.Length > aLatMax) aLat = aLat.Normalized() * aLatMax;
        // vertical: arrive at the gate when the walk is done (time to brake down the profile), never faster than can
        // be stopped
        double tWalk = WalkTime(dist, aBrake, planet.DensityAt(k.Alt)) * 0.7 + 3;
        double aStop = System.Math.Max(k.AMax * Settings.MaxThrottle * 0.7 - k.GUp, 0.5);
        double vStop = System.Math.Sqrt(2 * aStop * System.Math.Max(h, 0));
        double vDown = System.Math.Clamp(h / tWalk, 1.0, System.Math.Max(System.Math.Min(vStop, 60), 1.0));
        double aUp = (-vDown - k.VUp) * 0.8;
        Vec3 aWanted = k.Up * aUp + aLat;
        Vec3 aThrust = aWanted - k.GTot - k.ADrag;
        Diag.Status = Inv($"Landing burn, walking: {dist:0} m to go at {k.VLat.Length:0.0} m/s, h {k.HBottom:0} m, descending {vDown:0.0} m/s");
        return ThrustVector(s, aThrust, k.Up, tilt, k.AMax, saturate: false);
    }

    /// <summary>
    /// Could a powered descent starting `dt` seconds from now (after the flip, coasting meanwhile) still end exactly
    /// on the target within the thrust and tilt limits?
    /// </summary>
    private bool DivertFeasible(in VehicleState s, PlanetModel planet, in Kin k, double dt)
    {
        Vec3 a = k.GTot + k.ADrag;
        var s2 = s;
        s2.Time = s.Time + dt;
        s2.Position = s.Position + s.Velocity * dt + a * (0.5 * dt * dt);
        s2.Velocity = s.Velocity + a * dt;
        double alt0 = s.Position.Length - planet.Radius, alt1 = s2.Position.Length - planet.Radius;
        if (double.IsFinite(s.RadarAltitude)) s2.RadarAltitude = s.RadarAltitude + (alt1 - alt0);
        if (s2.RadarAltitude < k.Bottom + Settings.GateHeight) return false;
        var k2 = new Kin(s2, planet, k.Site, Settings, BallisticCoefficient);
        var p = BuildProblem(planet, k2, k2.AMax * Settings.MaxThrottle * 0.9, s2);
        return PoweredDescent.Solve(p).Feasible;
    }

    private Vec3 _ahead, _trueLat = new(double.NaN, double.NaN, double.NaN);
    private double _aheadTime = double.NegativeInfinity;
    /// <summary>Thin air: how far (m) beyond the landing place the glide aims, because the landing burn stops the ship short of where it would have fallen.</summary>
    public double BurnAheadDistance => _ahead.Length;

    /// <summary>
    /// Thin air (Mars): the landing burn starts at hundreds of m/s, mostly sideways, and stops the ship kilometres short of where it would
    /// have fallen. Fly the fall on from here to where the burn has to start, then the burn; what lies between its end and the fall's end is
    /// how far beyond the landing place the glide has to aim.
    /// </summary>
    private Vec3 SiteAhead(in VehicleState s, PlanetModel planet, Vec3 site)
    {
        if (Phase != LandingPhase.Coast || Diverted) { _ahead = Vec3.Zero; return site; }
        var k = new Kin(s, planet, site, Settings, BallisticCoefficient);
        _trueLat = k.RLat;
        if (k.Q < 30 || k.VUpLocal >= 0 || k.AMax <= 0) return Shifted(planet, site, _ahead);
        if (s.Time - _aheadTime >= 1)
        {
            double since = System.Math.Min(s.Time - _aheadTime, 5); _aheadTime = s.Time;
            if (ThinAir.BurnShort(planet, k.R, k.VRel, PlanAccel(k), IgnitionBallistic, site.Length, k.Bottom,
                    Settings.IgnitionLeadTime + Settings.FlipLeadTime, Settings.GateHeight, GateSpeedFor(s, k)) is { } d)
                _ahead = _ahead.LengthSquared < 1 ? d : _ahead + (d - _ahead) * (since / (since + 2));
        }
        return Shifted(planet, site, _ahead);
    }

    /// <summary>Thin air: the sideways speed dies first (70 % of the time the fall takes to stop), then it comes down upright to the gate.
    /// Every moment the same sum as at the ignition, so what the flip, the air or the engines did otherwise is taken in at once.</summary>
    private GuidanceCommand StepThinBurn(in VehicleState s, PlanetModel planet, in Kin k)
    {
        if (SoftEnd && k.HBottom < 3000 && !SoftPaid(s, k)) SoftNot(s);
        double gs = GateSpeedFor(s, k), h = k.HBottom - Settings.GateHeight, vd = -k.VUp, top = k.AMax * Settings.MaxThrottle;
        if (h <= 2 || k.HBottom < Settings.GateHeight * 3 && vd < gs * 1.1 && k.VLat.Length < 3)
        {
            SetPhase(LandingPhase.Terminal, s.Time, Inv($"terminal descent: h {k.HBottom:0.0} m, v_up {k.VUp:0.0} m/s, {k.RLat.Length:0.0} m from target"));
            return StepTerminal(s, planet, k);
        }
        // low down, from where it will be once it has leaned as asked - place, speed and time left, all three: taken as it is now, a ship slow to turn is still leaning
        // 28 degrees when its sideways speed reaches nothing, and coming upright pushes it 10 m/s the other way
        // (never from the start of the burn: there it has no thrust to spare, and asked for more it gave the place up with 145 m/s still on it)
        if (!(s.Time - _thinAt < 2)) _thinH0 = h;
        _thinAt = s.Time;
        double low = Settings.CatchEntryHeight > 0 ? 0 : System.Math.Min(MathUtil.Clamp01((4000 - h) / 1500), MathUtil.Clamp01((0.75 - h / System.Math.Max(_thinH0, 1)) / 0.3)), ahead = low * Settings.ThinAhead * EffectiveAttitudeTime(5 * MathUtil.Deg2Rad);
        Vec3 push = s.ThrustAxis.RejectFrom(k.Up) * (k.AMax * _lastThrottle) + k.ADrag.RejectFrom(k.Up), side1 = k.VLat + push * ahead, lat1 = k.RLat + k.VLat * ahead + push * (ahead * ahead / 2);
        Vec3 a = ThinAir.Needed(h, vd, gs, side1, lat1, k.Up, k.GUp, low, ahead) - k.ADrag;
        if (NearEnough(k)) a = k.Up * Vec3.Dot(a, k.Up) - PredictedLateralVelocity(s, k, Settings.ThinLead * EffectiveAttitudeTime(5 * MathUtil.Deg2Rad)) * StillGain;
        // the fall goes first: what is left of the thrust is for the sideways part
        double up = System.Math.Clamp(Vec3.Dot(a, k.Up), 0.2 * k.GUp, 0.97 * top); Vec3 side = a.RejectFrom(k.Up);
        double room = System.Math.Sqrt(System.Math.Max(top * top * 0.98 - up * up, 0));
        // more than the engines have, for seconds on end: the place is out of reach. It comes down upright at the nearest place it can stop at, instead of arriving sideways at the right one
        if (side.Length <= 1.15 * room || Diverted || Vec3.Angle(s.ThrustAxis, a) > 20 * MathUtil.Deg2Rad) _thinShort = s.Time;
        else if (s.Time - _thinShort > 1.5)
        {
            double lo = 0, hi = 1; for (int i = 0; i < 20; i++) { double m = (lo + hi) / 2; if ((ThinAir.Needed(h, vd, gs, k.VLat, k.RLat * m, k.Up, k.GUp) - k.ADrag).RejectFrom(k.Up).Length > 0.9 * room) hi = m; else lo = m; }
            Vec3 there = k.Site + k.RLat * (1 - lo); _divertEpoch = there.Normalized() * k.Site.Length; _divertTime = s.Time; Diverted = true;
            Event(s.Time, $"the landing burn cannot reach the place: it comes down {k.RLat.Length * (1 - lo):0} m from it");
        }
        if (side.Length > room) side = side.Normalized() * room;
        a = k.Up * up + side;
        Diag.RequiredAccel = a.Length; Diag.Feasible = a.Length < 0.95 * top; Diag.TimeToGo = 2 * h / System.Math.Max(vd + gs, 1);
        TimeToTouch = Diag.TimeToGo + (SoftEnd ? 2 * SoftRoom / System.Math.Max(gs + Settings.SoftSpeed, 1) + SoftTime(Settings.SoftHeight) : 2 * Settings.GateHeight / System.Math.Max(gs + Settings.TouchdownSpeed, 1));
        Diag.Status = Inv($"Landing burn (thin air): {Diag.TimeToGo:0.0} s, h {k.HBottom:0} m, {k.RLat.Length:0} m to go at {k.VLat.Length:0} m/s, {100 * a.Length / System.Math.Max(top, 1):0} % of the thrust");
        var cmd = ThrustVector(s, a, k.Up, 85 * MathUtil.Deg2Rad, k.AMax, saturate: false);
        // the flip fights the air: at 3-4 kPa the gimbals of engines at their least could not turn the ship over for 20 s (the burn then missed by kilometres). More air, more thrust to turn with
        double off = Vec3.Angle(s.ThrustAxis, a) * MathUtil.Rad2Deg;
        if (off > 20 && Settings.ThinFlipThrottle > 0) cmd.Throttle = System.Math.Max(cmd.Throttle, System.Math.Min(Settings.ThinFlipThrottle, k.Q / 1000 * ThinFlipPerKpa));
        return cmd;
    }
    private const double ThinFlipPerKpa = 0.17;
    private double StillGain => Settings.ThinStillGain;
    private bool _nearEnough;
    private bool NearEnough(in Kin k)
    {
        if (!Settings.BurnAhead || Settings.CatchEntryHeight > 0 || Settings.ThinStillWithin <= 0 || k.HBottom > 350) return _nearEnough = false;
        // the last hundred metres: wherever it is, standing still matters more than some metres
        return _nearEnough = k.RLat.Length < Settings.ThinStillWithin * (k.HBottom < 100 ? 4 : _nearEnough ? 1.6 : 1);
    }
    private double _thinShort, _thinAt = double.NaN, _thinH0;
    /// <summary>Thin air: seconds to the ground, down to the gate and from there; NaN before the landing burn.</summary>
    public double TimeToTouch { get; private set; } = double.NaN;

    private static Vec3 Shifted(PlanetModel planet, Vec3 site, Vec3 by) => by.LengthSquared < 1 ? site : (site + by.RejectFrom(site.Normalized())).Normalized() * site.Length;

    private GuidanceCommand BeginLandingBurn(in VehicleState s, PlanetModel planet, Vec3 requestedSite, in Kin aimed, string reason)
    {
        // the glide's aim lay beyond the landing place: from here on the burn flies to the place itself
        Kin k = Settings.BurnAhead ? new Kin(s, planet, EffectiveSite(planet, requestedSite, s.Time), Settings, BallisticCoefficient) : aimed;
        _forceIgnition = false;
        _flipUpright = false;
        if (_walk)
        {
            SetPhase(LandingPhase.LandingBurn, s.Time, Inv($"{reason}: h {k.HBottom:0} m, v {k.AirSpeed:0} m/s, walking {k.RLat.Length:0} m to the target"));
            return StepWalk(s, planet, k);
        }
        // Can the burn still reach the target? If not, land where we can actually stop.
        if (Settings.AllowRetarget && !Diverted)
        {
            var p = BuildProblem(planet, k, k.AMax * Settings.MaxThrottle * 0.97, s);
            var sol = PoweredDescent.Solve(p);
            if (!sol.Feasible)
            {
                double frac = k.AMax > 0 ? BurnCapAccel(k) / k.AMax : 0;
                Vec3 groundRef = k.LocalUp * (k.R.Length - (k.HGround + k.Bottom));
                var sim = StoppingBurn.Simulate(planet, groundRef, k.R - groundRef, k.VRel, s.Mass, s.MaxThrust * frac,
                    s.MassFlowMax * frac, IgnitionBallistic, GateSpeedFor(s, k), k.Bottom);
                if (!sim.Stopped)
                {
                    // Cannot even stop on a straight retrograde burn: keep the target and fly best effort.
                    SetPhase(LandingPhase.LandingBurn, s.Time, Inv($"{reason} (best effort): h {k.HBottom:0} m, v {k.AirSpeed:0} m/s"));
                    return StepLandingBurn(s, planet, k);
                }
                Vec3 stopDir = (groundRef + sim.EndPosition).Normalized();
                double offset = Geo.SurfaceDistance(stopDir, requestedSite, planet.Radius);
                if (Settings.WalkToTarget)
                {
                    // tower catch: there is no "somewhere else" - walk over to it on the engines
                    _walk = true;
                    SetPhase(LandingPhase.LandingBurn, s.Time, Inv($"{reason}: h {k.HBottom:0} m, v {k.AirSpeed:0} m/s, walking {offset:0} m to the tower"));
                    return StepWalk(s, planet, k);
                }
                if (offset < System.Math.Max(150, 0.25 * k.HGround))
                {
                    // Close enough for the burn and the terminal phase to walk over: keep the real target.
                    SetPhase(LandingPhase.LandingBurn, s.Time, Inv($"{reason}: h {k.HBottom:0} m, v {k.AirSpeed:0} m/s, {offset:0} m to walk"));
                    return StepLandingBurn(s, planet, k);
                }
                double radius = planet.Radius + planet.TerrainAt(stopDir);
                _divertEpoch = stopDir * radius;
                _divertTime = s.Time;
                Diverted = true;
                double dist = Geo.SurfaceDistance(stopDir, requestedSite, planet.Radius);
                Event(s.Time, $"target unreachable by the landing burn: diverting to the reachable point {dist:0} m from it");
                // Recompute kinematics against the new site.
                var k2 = new Kin(s, planet, EffectiveSite(planet, requestedSite, s.Time), Settings, BallisticCoefficient);
                SetPhase(LandingPhase.LandingBurn, s.Time, Inv($"{reason}: h {k2.HBottom:0} m, v {k2.AirSpeed:0} m/s"));
                return StepLandingBurn(s, planet, k2);
            }
        }
        SetPhase(LandingPhase.LandingBurn, s.Time, Inv($"{reason}: h {k.HBottom:0} m, v {k.AirSpeed:0} m/s, stop at {Diag.PredictedStopHeight:0} m"));
        return StepLandingBurn(s, planet, k);
    }

    private PoweredDescent.Problem BuildProblem(PlanetModel planet, in Kin k, double cap, in VehicleState s)
    {
        double gateSpeed = GateSpeedFor(s, k);
        Vec3 rf = k.Up * (k.Bottom + Settings.GateHeight);
        Vec3 vf = k.Up * -gateSpeed;
        // Slow-rotating boosters: plan from the lateral velocity the present tilt is about to produce, or the
        // burn keeps steering after the target is reached and overshoots.
        Vec3 v0 = k.VRel;
        double tAtt = EffectiveAttitudeTime(5 * MathUtil.Deg2Rad);
        if (tAtt > 1.2 && _lastThrottle > 0)
            v0 += PredictedLateralVelocity(s, k, 0.8 * tAtt) - k.VLat;
        var p = PoweredDescent.Problem.Create(k.RRel, v0, rf, vf, k.GTot, k.Up, cap, BurnTiltLimit(k.VRel, k.Up));
        // Near-vertical descent: steering tilts beyond the terminal limit only make a slow-rotating booster
        // chase its own lag. Big diverts happen high and fast, where the velocity itself is tilted.
        // (speed-based on purpose: a booster drifting sideways must not regain big tilts and run away)
        if (k.AirSpeed < 120 && AttitudeTime(5 * MathUtil.Deg2Rad) > 1.2)
        {
            p.MaxTiltStart = System.Math.Min(p.MaxTiltStart, Settings.MaxTiltDeg * MathUtil.Deg2Rad);
            p.MaxTiltEnd = Settings.MaxTiltDeg * MathUtil.Deg2Rad;
        }
        p.MaxTiltEnd = System.Math.Max(Settings.BurnMaxTiltDeg, Settings.MaxTiltDeg) * MathUtil.Deg2Rad;
        p.DragStart = k.ADrag;
        double rhoSite = planet.DensityAt(k.Site.Length - planet.Radius);
        p.DragEnd = k.Up * (0.5 * rhoSite * gateSpeed * gateSpeed * BallisticCoefficient);
        // The gate is not the ground: the profile may pass below the gate plane as long as it stays well
        // clear of the surface. Being too strict here leaves no feasible time-to-go near the gate.
        p.GroundClearance = System.Math.Max(Settings.GateHeight * 0.5, 1.0);
        p.TMin = 0.3;
        p.TMax = 900;
        return p;
    }

    private static bool IsHoverCapable(in VehicleState s, in Kin k) => k.AMin < k.GUp * 0.95;

    /// <summary>Sideways speed limit while walking over to the target above the last metres.</summary>
    private double ApproachSpeed => System.Math.Max(Settings.ApproachLateralSpeed, Settings.MaxLateralSpeed);

    /// <summary>
    /// Thrust acceleration the landing burn is planned with: (1 - margin) of the available thrust, but never
    /// more than the configured comfortable braking (very powerful stages would otherwise wait until the last
    /// second and brake at 10 g), and never below what the engine's minimum or gravity require.
    /// </summary>
    private double PlanAccel(in Kin k)
    {
        double avail = k.AMax * Settings.MaxThrottle;
        double plan = System.Math.Min(avail * (1 - Settings.BurnMargin), Settings.MaxBrakingG * MathUtil.G0);
        plan = System.Math.Max(plan, System.Math.Max(k.AMin * 1.15, k.GUp * 1.5));
        return System.Math.Min(plan, avail);
    }

    /// <summary>Acceleration cap for the landing-burn solver: the plan plus some headroom.</summary>
    private double BurnCapAccel(in Kin k) =>
        System.Math.Min(k.AMax * Settings.MaxThrottle * (1 - Settings.BurnMargin * 0.5), PlanAccel(k) * 1.25);

    /// <summary>
    /// Speed through the terminal gate. A vehicle that can hover uses the configured gate speed. One that
    /// cannot (minimum thrust above its weight, like a Falcon 9 core) must arrive faster, so that the final
    /// constant-deceleration hoverslam needs a thrust between its minimum and maximum.
    /// </summary>
    private double GateSpeedFor(in VehicleState s, in Kin k)
    {
        if (k.AMax <= 0 || IsHoverCapable(s, k) && !SoftEnd) return Settings.GateSpeed;
        double cap = BurnCapAccel(k);
        double aTarget = 0.5 * (System.Math.Max(k.AMin, k.GUp) + cap);
        if (Settings.BurnAhead) aTarget = System.Math.Min(aTarget, (_softNot ? 1.6 : 1.25) * System.Math.Max(k.AMin, k.GUp));     // thin air: nothing hurries it, the last stop can be a soft one (but for want of propellant)
        double v2 = SoftEnd ? 2 * SoftRoom * (aTarget - k.GUp) + Settings.SoftSpeed * Settings.SoftSpeed : 2 * Settings.GateHeight * (aTarget - k.GUp) + Settings.TouchdownSpeed * Settings.TouchdownSpeed;
        return System.Math.Max(Settings.GateSpeed, System.Math.Sqrt(System.Math.Max(v2, 0)));
    }

    /// <summary>Landing burn: at least this much thrust upwards (m/s2), 0 = as planned.</summary>
    public double FirstBrakeAccel { get; set; }

    private GuidanceCommand StepLandingBurn(in VehicleState s, PlanetModel planet, in Kin k)
    {
        if (k.AMax <= 0)
        {
            Diag.Status = "Landing burn: NO THRUST AVAILABLE";
            return GuidanceCommand.Point(k.Up);
        }
        if (_walk) return StepWalk(s, planet, k);
        if (Settings.BurnAhead) return StepThinBurn(s, planet, k);

        // Vehicles that cannot hover (minimum thrust above their weight), falling nearly vertically and low:
        // the ZEM profile can stop them high up where minimum throttle then pushes them back up. Fly the
        // constant-deceleration hoverslam instead, which waits and times the burn to end at the ground.
        double vHorizLocal = k.VRel.RejectFrom(k.LocalUp).Length;
        if (!IsHoverCapable(s, k) && vHorizLocal < 0.35 * k.AirSpeed && k.HBottom < 3000 && k.RLat.Length < 30 + 0.03 * k.HBottom)
        {
            SetPhase(LandingPhase.Terminal, s.Time,
                Inv($"hoverslam descent: h {k.HBottom:0} m, v {k.AirSpeed:0} m/s, {k.RLat.Length:0} m from target"));
            return StepTerminal(s, planet, k);
        }

        double cap = BurnCapAccel(k);
        var p = BuildProblem(planet, k, cap, s);
        var sol = PoweredDescent.Solve(p);
        Diag.TimeToGo = sol.TimeToGo;
        Diag.RequiredAccel = sol.PeakAccel;
        Diag.Feasible = sol.Feasible;

        double gateSpeed = GateSpeedFor(s, k);
        bool atGate = (k.HBottom <= Settings.GateHeight * 1.05 && k.AirSpeed <= gateSpeed * 1.6)
                      || k.HBottom <= Settings.GateHeight * 0.5
                      || (sol.Feasible && sol.TimeToGo < 0.35)
                      || (k.AirSpeed < gateSpeed * 1.2 && k.HBottom < Settings.GateHeight * 3);
        if (atGate)
        {
            SetPhase(LandingPhase.Terminal, s.Time,
                Inv($"terminal descent: h {k.HBottom:0.0} m, v_up {k.VUp:0.0} m/s, {k.RLat.Length:0.0} m from target"));
            return StepTerminal(s, planet, k);
        }

        Vec3 aThrust = sol.AccelStart - k.ADrag;
        // never let the stop get out of reach: once the constant deceleration that stops the fall at the gate needs more
        // than StopReserveFraction of the thrust, brake now (the sideways law gets what is left). Waiting at minimum
        // throttle for the solver's late hard stop, a 199 t ship from orbit needed 37 of its 42 m/s2 at 84 m and hit the
        // tower at 40 m/s (10-13 flight; the drops at 186 t needed 55 %)
        {
            double vDnS = System.Math.Max(-k.VUpLocal, 0);
            double hS = System.Math.Max(k.HBottom - Settings.GateHeight, 1);
            double aTopS = k.AMax * Settings.MaxThrottle;
            double aStop = k.GUp + System.Math.Max(vDnS * vDnS - gateSpeed * gateSpeed, 0) / (2 * hS);
            double aV0 = Vec3.Dot(aThrust, k.Up);
            if (Settings.StopReserveFraction > 0 && aTopS > 0 && aStop > Settings.StopReserveFraction * aTopS && aStop * 1.1 > aV0)
            {
                aThrust += k.Up * (System.Math.Min(aStop * 1.1, 0.95 * aTopS) - aV0);
                if (!_stopReserveLogged)
                {
                    _stopReserveLogged = true;
                    Event(s.Time, $"landing burn: braking now - the stop needs {aStop:0.0} of {aTopS:0.0} m/s2 (h {k.HBottom:0} m, {vDnS:0} m/s down)");
                }
            }
        }
        // Super Heavy on its 13: brakes hard at once, so that 5 engines can do the rest (BoosterBurn)
        if (FirstBrakeAccel > 0)
        {
            double aV1 = Vec3.Dot(aThrust, k.Up), want1 = System.Math.Min(FirstBrakeAccel, 0.9 * k.AMax * Settings.MaxThrottle);
            if (want1 > aV1) aThrust += k.Up * (want1 - aV1);
        }
        // Slow or laggy vehicles, low and slow: the optimal-control lateral profile overshoots when the attitude
        // lags. Steer sideways with a braking profile instead (approach only as fast as can still be stopped,
        // acting on the predicted lateral velocity); the vertical part stays the solver's.
        double tEff = EffectiveAttitudeTime(5 * MathUtil.Deg2Rad);
        if (Settings.SteerAhead && k.AirSpeed < 120 && IsHoverCapable(s, k))
        {
            double aV = Vec3.Dot(aThrust, k.Up);
            aThrust = k.Up * aV + SteerAhead(s, k, System.Math.Max(aV, k.GUp), Settings.MaxTiltDeg * MathUtil.Deg2Rad);
            BurnLawDiag = Inv($"steering ahead: {_steer.Ahead.Length:0.0} m off then");
        }
        else if (tEff > 1.2 && k.AirSpeed < 120 && IsHoverCapable(s, k))
        {
            double aVert = Vec3.Dot(aThrust, k.Up);
            double maxLat = System.Math.Max(aVert, k.GUp) * System.Math.Tan(Settings.MaxTiltDeg * MathUtil.Deg2Rad);
            // what the engines can really give sideways on top of holding the vertical (a heavy vehicle near its hover
            // throttle has little left over, a light one plenty)
            double aTop = k.AMax * Settings.MaxThrottle;
            if (aTop > aVert) maxLat = System.Math.Min(maxLat, System.Math.Sqrt(aTop * aTop - aVert * aVert));
            double aBrake = (BurnBrakeFactor > 0 ? BurnBrakeFactor : 0.3) * maxLat;
            // ship catch: the sideways braking happens in the hoverslam's hard stop, with ~2 g on the engines, not at the
            // minimum throttle it falls with now. Judged from the minimum throttle, the walk was given a third of its real
            // braking and was stopped early (10-06 03:34, 03:59). The stop's thrust: gravity + the deceleration that
            // stops the fall in the height left.
            if (BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite)
            {
                double vDn = System.Math.Max(-k.VUpLocal, 0);
                double hStop = System.Math.Max(k.HBottom - Settings.GateHeight, 1);
                double aVertStop = System.Math.Min(k.GUp + vDn * vDn / (2 * hStop), aTop * 0.9);
                if (aVertStop > aVert)
                {
                    double latStop = aVertStop * System.Math.Tan(Settings.MaxTiltDeg * MathUtil.Deg2Rad);
                    if (aTop > aVertStop) latStop = System.Math.Min(latStop, System.Math.Sqrt(aTop * aTop - aVertStop * aVertStop));
                    aBrake = System.Math.Max(aBrake, (BurnBrakeFactor > 0 ? BurnBrakeFactor : 0.3) * latStop);
                }
            }
            double dist = k.RLat.Length;
            // burn time left to the gate, from the vertical motion (the solver's t_go said 23 s with 10 left, 10-04 13:59).
            // The burn falls on at about the same speed and brakes hard at the end, like a hoverslam: counted as an even
            // slow-down the time came out ~50 % long (15 s with 10 left at ignition), the walk out along the arms was planned
            // too slow, and the ship stayed 13 m short on the tower side and hit it (10-06 03:34)
            double vDownB = System.Math.Max(-k.VUpLocal, 0);
            double hLeft = System.Math.Max(k.HBottom - Settings.GateHeight, 0);
            double vGate = GateSpeedFor(s, k);
            double tLeft = 2 * hLeft / System.Math.Max(vDownB + vGate, 1);
            double aNetV = System.Math.Max(PlanAccel(k) - k.GUp, 1);
            double dBrakeV = (vDownB * vDownB - vGate * vGate) / (2 * aNetV);
            if (vDownB > vGate && hLeft > dBrakeV)
                tLeft = System.Math.Min(tLeft, (hLeft - dBrakeV) / vDownB + (vDownB - vGate) / aNetV);
            double tUse = System.Math.Max(tLeft - tEff, 0.5);
            // ship catch: where it still has to go OUT along the arms (open air, away from the tower), it gets there in the
            // burn time left instead of braking for the attitude lag on the whole speed - that stopped a heavier ship 16-18 m
            // short on the tower side and let it crawl into the top of the tower (10-04 02:18 real flight; the flip's kick
            // depends on the mass). Towards the tower it keeps the cautious braking.
            double lagScale = 1, vFloor = 0;
            if (BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite && dist > 1
                && Vec3.Dot(-k.RLat, FinalBellyHeading.RejectFrom(k.Up)) > 0)
            {
                // (BurnOutwardLagScale is no longer used: braking late for the attitude lag carried it 4.4 m/s through
                // the centre at 60 m and out past the entry gate, 10-04 14:34; the time-left speed below covers "short")
                // the speed it NEEDS to get there in the burn time left, braking at the end - whatever the flip left it
                // with (any mass, any glide): the fixed 6 m/s cap braked it from 8 m/s with 35 m to go and it ran out of
                // time 24 m short, into a chopstick (10-04 13:59)
                vFloor = SpeedNeeded(dist, tUse, aBrake);
            }
            double dEff = System.Math.Max(dist - k.VLat.Length * tEff * lagScale, 0);   // late braking (attitude lag)
            double vCap = BurnLateralSpeed > 0 ? BurnLateralSpeed : ApproachSpeed;
            // never faster than it can still brake to a stop by the target: the floor alone kept 6 m/s up to the end of the
            // burn and it went 7 m past the catch, then hovered above the arms until centred (10-04 02:43)
            vFloor = System.Math.Min(vFloor, 0.8 * System.Math.Sqrt(2 * aBrake * dEff));
            // ship catch, the last phase into the arms: never faster than it can turn round (tEff) AND brake to a stop by
            // the target at the sideways braking it really gets there. Judged with the hard stop's thrust (4-9 m/s2) and the
            // lag on the speed it had (~0), it went 6 m/s at 12 m to go, braked at ~2 m/s2 behind 2 s of turning and
            // ended 9 m past the catch point on the tower side (10-13 07:55 drop; user: "corregir la inercia de la
            // última fase para que no choque con la torre")
            if (BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite && BurnStopBrakeAccel > 0)
            {
                double aB = System.Math.Min(aBrake, BurnStopBrakeAccel);
                double vStop = aB * (-tEff + System.Math.Sqrt(tEff * tEff + 2 * dist / aB));
                vFloor = System.Math.Min(vFloor, vStop);
                vCap = System.Math.Min(vCap, vStop);
            }
            double vMax = System.Math.Max(System.Math.Min(vCap, System.Math.Sqrt(2 * aBrake * dEff)), vFloor);
            Vec3 vDes = dist > 0.5 ? k.RLat.Normalized() * -vMax : Vec3.Zero;
            // ship catch: across the arms (towards a chopstick) never fast - 6.9 m/s across at the end of the burn could not
            // be stopped before the arms and it hit one (10-04 03:24); along them the speed above
            if (BurnAcrossSpeed > 0 && FinalBellyHeading.IsFinite)
            {
                Vec3 axO = FinalBellyHeading.RejectFrom(k.Up);
                if (axO.LengthSquared > 1e-6)
                {
                    axO = axO.Normalized();
                    Vec3 vO = axO * Vec3.Dot(vDes, axO), vA = vDes - vO;
                    double acrossDist = (k.RLat - axO * Vec3.Dot(k.RLat, axO)).Length;
                    // slow unless the time left needs more; never faster than it stops by the centre line
                    double vANeed = SpeedNeeded(System.Math.Max(acrossDist - 0.5, 0), tUse, aBrake);
                    double vAMax = System.Math.Min(System.Math.Max(BurnAcrossSpeed, vANeed),
                        0.8 * System.Math.Sqrt(2 * aBrake * System.Math.Max(acrossDist - 0.5, 0)));
                    if (vA.Length > vAMax) vA = vA.Normalized() * vAMax;
                    vDes = vO + vA;
                }
            }
            double kVel = System.Math.Min(0.9, TuneKv / tEff);
            // only once the ship is upright after the flip: during the flip the old law steers it (the drag term turned the
            // flip sideways, 10-08 17:25 drop test)
            bool shipResp = BurnResponseModel && BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite
                            && s.ThrustAxis.LengthSquared > 0.5
                            && Vec3.Dot(s.ThrustAxis.Normalized(), k.Up) > System.Math.Cos(20 * MathUtil.Deg2Rad);
            if (shipResp) UpdateSideResponse(s, k);
            // ship: predicted from the MEASURED sideways acceleration - the lean's thrust share is 1/4..1/2 of it in the hard
            // stop and ~nothing at minimum throttle (10-08)
            Vec3 vPred = shipResp && _sideAccel.IsFinite ? k.VLat + _sideAccel * (TuneLead * tEff)
                                                          : PredictedLateralVelocity(s, k, TuneLead * tEff);
            Vec3 aLat = (vDes - vPred) * kVel;
            if (aLat.Length > maxLat) aLat = aLat.Normalized() * maxLat;
            // ship catch: braking a walk TOWARDS the target never harder than stopping right on it needs (x BurnBrakeCapScale):
            // the lag-shortened distance asked for a full stop 8-13 m short, the hoverslam's thrust rise multiplied that lean
            // and the ship turned back into the tower (10-08 14:46 flight, 19:15 drop)
            string capDiag = "";
            if (BurnBrakeCapScale > 0 && BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite && dist > 0.5)
            {
                Vec3 toTc = -k.RLat / dist;
                double vIn = Vec3.Dot(k.VLat, toTc);
                double aIn = Vec3.Dot(aLat, toTc);
                if (vIn > 0.5 && aIn < 0)
                {
                    double need = vIn * vIn / (2 * dist);
                    double capB = System.Math.Max(BurnBrakeCapScale * need, 0.5);
                    if (-aIn > capB) { aLat += toTc * (-aIn - capB); capDiag = Inv($" | brake capped {-aIn:0.0} -> {capB:0.0}"); }
                }
            }
            string leanDiag = capDiag;
            // ship catch, the hoverslam's hard stop (the only part of the burn where the lean really moves it: at minimum
            // throttle the air cancels it): arrive at the gate ON the target and STOPPED - the clean catches entered the
            // terminal phase at -0.5..+0.2 m/s, the others still sliding 1.4-5.4 m/s and swung past (10-08 drops). Zero-velocity
            // intercept for a double integrator over the time left: a = -6 r / T^2 - 4 v / T (r from the target).
            if (BurnStopIntercept && BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite)
            {
                double tCoastI = vDownB > vGate && hLeft > dBrakeV ? (hLeft - dBrakeV) / vDownB : 0;
                if (tCoastI < tEff)
                {
                    double T = System.Math.Max(tLeft, 2.0);   // 1 s: once the time ran out (burn ending late) the gains
                                                              // (6/T^2, 4/T) swung it -2.7 -> +7 m across (10-08 21:13 drop)
                    aLat = k.RLat * (-6 / (T * T)) - vPred * (4 / T);   // predicted velocity: the attitude lag
                    if (aLat.Length > maxLat) aLat = aLat.Normalized() * maxLat;
                    leanDiag = Inv($" | stop intercept T {T:0.0} s");
                }
            }
            if (shipResp)
            {
                // the hard stop starts within the attitude time: lean for ITS thrust - a lean set for minimum throttle
                // gave 3x the braking when the throttle rose 0.16 -> 0.61 under it, and the ship swung into the tower (10-08)
                double tCoast = vDownB > vGate && hLeft > dBrakeV ? (hLeft - dBrakeV) / vDownB : 0;
                double aVertStopL = System.Math.Min(k.GUp + vDownB * vDownB / (2 * System.Math.Max(hLeft, 1)), aTop * 0.9);
                aThrust = ShipLean(s, k, aVert, aLat, tCoast < tEff ? aVertStopL : 0, out leanDiag);
            }
            else
            {
                // ship catch: the hard stop starts before the attitude can follow (within tEff): lean for ITS thrust, not the
                // minimum's - an 11 deg lean set at minimum throttle braked 3-4x harder once the throttle rose under it and
                // turned the ship back towards the tower (10-08 flight 14:46, drops 19:15/19:28). At minimum throttle the
                // lean does next to nothing anyway (the air on the hull cancels it, flight recorder fits 10-08).
                if (BurnLeanForStop && BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite && aVert > 0.05)
                {
                    double tCoastS = vDownB > vGate && hLeft > dBrakeV ? (hLeft - dBrakeV) / vDownB : 0;
                    double aVertStopS = System.Math.Min(k.GUp + vDownB * vDownB / (2 * System.Math.Max(hLeft, 1)), aTop * 0.9);
                    if (tCoastS < tEff && aVertStopS > aVert)
                    {
                        aLat *= aVert / aVertStopS;
                        leanDiag += Inv($" | lean for the stop ({aVertStopS:0.0} m/s2, in {tCoastS:0.0} s)");
                    }
                    // after the flip, before the hard stop: at minimum throttle a lean does nothing (the air cancels it) but it
                    // is still there when the throttle rises - a 10 deg lean held there threw the ship 8 m across into an arm
                    // (10-08 19:57 drop). Nearly upright until the stop, which then builds its lean from there.
                    bool uprightS = s.ThrustAxis.LengthSquared > 0.5 && Vec3.Dot(s.ThrustAxis.Normalized(), k.Up) > System.Math.Cos(20 * MathUtil.Deg2Rad);
                    double floorLean = BurnFloorLeanMaxDeg * MathUtil.Deg2Rad;
                    // ACROSS the arms only: the lean along them is what it always had - capping it too kept the ship upright,
                    // it fell faster and the burn ended at 24 m instead of 33-38 (4 of 4 drops, 10-08 21:1x)
                    Vec3 axF = FinalBellyHeading.RejectFrom(k.Up);
                    if (uprightS && tCoastS >= tEff && floorLean > 0 && axF.LengthSquared > 1e-6)
                    {
                        axF = axF.Normalized();
                        Vec3 aAlong = axF * Vec3.Dot(aLat, axF), aAcross = aLat - aAlong;
                        double capA = aVert * System.Math.Tan(floorLean);
                        if (aAcross.Length > capA)
                        {
                            aLat = aAlong + aAcross.Normalized() * capA;
                            leanDiag += Inv($" | across lean {BurnFloorLeanMaxDeg:0} deg");
                        }
                    }
                }
                // ship catch, still flipping (nose more than 20 deg off the vertical): the flip goes up the arms' plane. The law asked
                // 11-17 deg across for a 2 m error while the ship still lay flat; it takes 2-3 s to follow, so the lean came when
                // it was no longer wanted, went 27 deg round and left 3 m/s and 4-6 m across at the arms (12-17, four catches).
                // What is left across is taken out once it stands up, as before.
                if (FlipAcrossLeanMaxDeg > 0 && BurnLateralSpeed > 0 && FinalBellyHeading.IsFinite && s.ThrustAxis.LengthSquared > 0.5
                    && Vec3.Dot(s.ThrustAxis.Normalized(), k.Up) < System.Math.Cos(20 * MathUtil.Deg2Rad))
                {
                    Vec3 axP = FinalBellyHeading.RejectFrom(k.Up);
                    if (axP.LengthSquared > 1e-6)
                    {
                        axP = axP.Normalized();
                        Vec3 along = axP * Vec3.Dot(aLat, axP), across = aLat - along;
                        double capF = System.Math.Max(aVert, 0.1) * System.Math.Tan(FlipAcrossLeanMaxDeg * MathUtil.Deg2Rad);
                        if (across.Length > capF)
                        {
                            aLat = along + across.Normalized() * capF;
                            leanDiag += Inv($" | flip: across {FlipAcrossLeanMaxDeg:0} deg");
                        }
                    }
                }
                aThrust = k.Up * aVert + aLat;
            }
            Vec3 toT = dist > 0.5 ? -k.RLat / dist : Vec3.Zero;
            BurnLawDiag = Inv($"dist {dist:0.0} vLat {k.VLat.Length:0.0} (to target {Vec3.Dot(k.VLat, toT):+0.0;-0.0}) vPred {Vec3.Dot(vPred, toT):+0.0;-0.0} | tLeft {tLeft:0.0} tEff {tEff:0.00} (att {AttitudeTime(5 * MathUtil.Deg2Rad):0.00} lag {_trackLag:0.00} gain {_gainScale:0.00}) tUse {tUse:0.0} | aVert {aVert:0.0} maxLat {maxLat:0.0} aBrake {aBrake:0.0} dEff {dEff:0.0} vFloor {vFloor:0.0} vMax {vMax:0.0} vDes {Vec3.Dot(vDes, toT):+0.0;-0.0} | aLat {Vec3.Dot(aLat, toT):+0.0;-0.0} kVel {kVel:0.00}{leanDiag}");
        }
        else BurnLawDiag = Inv($"sideways law off: tEff {tEff:0.00} airspeed {k.AirSpeed:0} hover {IsHoverCapable(s, k)}");
        GuidanceCommand cmd;
        if (sol.Feasible)
        {
            cmd = ThrustVector(s, aThrust, k.Up, p.MaxTiltStart, k.AMax, saturate: false);
            Diag.Status = Inv($"Landing burn: t_go {sol.TimeToGo:0.0} s, h {k.HBottom:0} m, v {k.AirSpeed:0} m/s, {k.RLat.Length:0} m off");
        }
        else if (!IsHoverCapable(s, k) && k.VUpLocal > -2)
        {
            // Never keep pushing a vehicle that cannot throttle below hover once it has stopped falling.
            cmd = GuidanceCommand.Point(k.LocalUp);
            Diag.Status = Inv($"Landing burn: stopped high at {k.HBottom:0} m, falling again");
        }
        else
        {
            cmd = ThrustVector(s, aThrust, k.Up, p.MaxTiltStart, k.AMax, saturate: true);
            Diag.Status = Inv($"Landing burn (max thrust): h {k.HBottom:0} m, v {k.AirSpeed:0} m/s, {k.RLat.Length:0} m off");
        }
        return cmd;
    }

    // Ship's sideways response in the landing burn, measured on 5 real flights (flight recorder, 10-04..10-08, R2 0.71-0.97):
    //   side accel = C0 x thrust x sin(lean) + C1 x q x lean / m[t] + C2 x q x v_side / m[t] / 50
    // C0 2.7-5.4: the gimbals holding the lean against the air push the same way as the lean; C1 -1.7..-5.5: the air
    // pushes against the lean; C2 -0.7..-2.1: the air on the side speed. At minimum throttle the first two nearly cancel
    // (leaning does almost nothing); in the hoverslam's hard stop the lean gives 2-4x its thrust share. The lean uses the
    // fleet mean; the in-flight fit (recursive least squares, ~3 s memory, along the arms) is only logged - used for the
    // lean it ran away in the hard stop's transients (1.0/0.0 -> 19 deg, 10-08 17:25 drop test).
    private static readonly double[] SideResponsePrior = { 4.1, -3.7, -1.3 };
    private readonly double[] _sideC = new double[3];
    private readonly double[,] _sideP = new double[3, 3];
    private double _sideTime = double.NaN;
    private Vec3 _sideAccel = new(double.NaN, double.NaN, double.NaN);

    private void ResetSideResponse()
    {
        for (int i = 0; i < 3; i++)
        {
            _sideC[i] = SideResponsePrior[i];
            for (int j = 0; j < 3; j++) _sideP[i, j] = 0;
        }
        _sideP[0, 0] = 0.5; _sideP[1, 1] = 2; _sideP[2, 2] = 0.5;
        _sideTime = double.NaN;
        _sideAccel = new Vec3(double.NaN, double.NaN, double.NaN);
    }

    private void UpdateSideResponse(in VehicleState s, in Kin k)
    {
        double dt = double.IsNaN(_sideTime) ? 0 : MathUtil.Clamp(s.Time - _sideTime, 0, 0.5);
        _sideTime = s.Time;
        if (!s.MeasuredAccel.IsFinite) return;
        Vec3 aMeas = s.MeasuredAccel.RejectFrom(k.Up);
        _sideAccel = aMeas;
        Vec3 axO = FinalBellyHeading.RejectFrom(k.Up);
        if (dt <= 0 || _lastThrottle < 0.02 || s.ThrustAxis.LengthSquared < 0.5 || axO.LengthSquared < 1e-6 || s.Mass <= 0) return;
        axO = axO.Normalized();
        double m = s.Mass / 1000, q = k.Q, aT = k.AMax * _lastThrottle;
        double sl = MathUtil.Clamp(Vec3.Dot(s.ThrustAxis.Normalized(), axO), -1, 1);
        if (System.Math.Abs(sl) > System.Math.Sin(20 * MathUtil.Deg2Rad)) return;   // still flipping: not this model
        Span<double> phi = stackalloc double[] { aT * sl, q * System.Math.Asin(sl) / m, q * Vec3.Dot(k.VLat, axO) / m / 50 };
        double y = Vec3.Dot(aMeas, axO);
        double lam = System.Math.Exp(-dt / 3.0);
        Span<double> pphi = stackalloc double[3];
        double den = lam;
        for (int i = 0; i < 3; i++)
        {
            pphi[i] = 0;
            for (int j = 0; j < 3; j++) pphi[i] += _sideP[i, j] * phi[j];
            den += phi[i] * pphi[i];
        }
        double err = y;
        for (int i = 0; i < 3; i++) err -= _sideC[i] * phi[i];
        for (int i = 0; i < 3; i++) _sideC[i] += pphi[i] / den * err;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++) _sideP[i, j] = (_sideP[i, j] - pphi[i] / den * pphi[j]) / lam;
        _sideC[0] = MathUtil.Clamp(_sideC[0], 1, 8);
        _sideC[1] = MathUtil.Clamp(_sideC[1], -10, 0);
        _sideC[2] = MathUtil.Clamp(_sideC[2], -4, 0);
    }

    /// <summary>Thrust command whose lean gives <paramref name="aLat"/> sideways with the ship's response model, at the
    /// thrust it flies with (or the hard stop's, <paramref name="aStop"/> &gt; 0, when that starts within the attitude
    /// time). Where leaning does nothing (minimum throttle, the air cancels it) it leans fully towards the ask.</summary>
    private Vec3 ShipLean(in VehicleState s, in Kin k, double aVert, Vec3 aLat, double aStop, out string diag)
    {
        double m = System.Math.Max(s.Mass, 1) / 1000, q = k.Q;
        double minThr = System.Math.Max(Settings.MinThrottle, s.MinThrottle);
        double aT = System.Math.Max(k.AMax * System.Math.Max(_lastThrottle, minThr), 0.1);
        double aTk = System.Math.Max(aT, aStop);
        double[] c = SideResponsePrior;
        double kTh = c[0] * aTk + c[1] * q / m;   // side accel per radian of lean
        Vec3 need = aLat - k.VLat * (c[2] * q / m / 50);
        double tiltMax = Settings.MaxTiltDeg * MathUtil.Deg2Rad;
        double lean = kTh > 0.5 ? System.Math.Min(need.Length / kTh, tiltMax) : tiltMax;
        diag = Inv($" | learnt {_sideC[0]:0.0}/{_sideC[1]:0.0}/{_sideC[2]:0.0} kTh {kTh:0} thrust {aTk:0.0}{(aStop > 0 ? " (stop)" : "")} lean {lean * MathUtil.Rad2Deg:0.0}");
        // the solver wants to fall faster: idle upright at minimum throttle, as before
        if (aVert <= 0.05 || need.Length < 1e-6) return k.Up * aVert + aLat;
        return k.Up * aVert + need.Normalized() * (aVert * System.Math.Tan(lean));
    }

    /// <summary>Steady speed that covers <paramref name="d"/> in <paramref name="t"/> seconds, braking to a stop at the
    /// end at <paramref name="aBrake"/> (d = v t - v^2 / 2a); short of time, the fastest it can still stop from.</summary>
    private static double SpeedNeeded(double d, double t, double aBrake)
    {
        if (d <= 0 || aBrake <= 0) return 0;
        double disc = t * t - 2 * d / aBrake;
        return disc > 0 ? aBrake * (t - System.Math.Sqrt(disc)) : aBrake * t;
    }

    private GuidanceCommand StepTerminal(in VehicleState s, PlanetModel planet, in Kin k)
    {
        if (k.AMax <= 0)
        {
            Diag.Status = "Terminal: NO THRUST AVAILABLE";
            return GuidanceCommand.Point(k.Up);
        }

        double hB = k.HBottom;
        // Come upright for the last metres: the tilt allowance shrinks linearly below 10 m (min 25 %).
        double tiltMax = Settings.MaxTiltDeg * MathUtil.Deg2Rad * MathUtil.Clamp(hB / 10.0, 0.25, 1.0);
        double gUp = -Vec3.Dot(k.GTot, k.Up);
        bool hoverCapable = k.AMin < gUp * 0.95;
        if (SoftEnd && !SoftAfford(s, k, gUp)) SoftNot(s);
        if (SoftEnd) return StepHoverslam(s, k, tiltMax, gUp, true);

        if (!hoverCapable)
        {
            return StepHoverslam(s, k, tiltMax, gUp);
        }

        // Horizontal: position loop feeding a velocity loop, speed limited, with bandwidth matched to how
        // fast the vehicle can tilt, acting on the predicted (not the present) lateral velocity.
        double tAtt = EffectiveAttitudeTime(5 * MathUtil.Deg2Rad);
        double kVel = System.Math.Min(0.9, TuneKv / tAtt);
        // between the chopsticks the "ground" is the arms: the touchdown taper and the hover time-out below would leave it
        // with no pull back to the centre (10-04 14:34: 60 s hovering at 7 m, sliding from 7 to 14 m off into the tower)
        bool inArms = Settings.CatchEntryHeight > 0 && _enteredArms;
        double kPos = System.Math.Min(0.35, kVel * TuneKp) * MathUtil.Clamp((hB - 2.0) / 8.0, inArms ? 0.5 : 0.0, 1.0) * TerminalPosGainScale;
        if (tAtt > 1.2) tiltMax = System.Math.Min(tiltMax, 12 * MathUtil.Deg2Rad);
        if (TerminalMaxTiltDeg > 0) tiltMax = System.Math.Min(tiltMax, TerminalMaxTiltDeg * MathUtil.Deg2Rad);
        // Translation time used up: stop chasing the target, just null the drift and set down.
        // Hovering costs propellant: never plan to hover longer than the tanks allow (keep ~8 s to set down).
        double hoverFlow = s.MassFlowMax * MathUtil.Clamp(s.Mass * gUp / System.Math.Max(s.MaxThrust, 1), 0, 1);
        double hoverSeconds = hoverFlow > 0 ? s.PropellantMass / hoverFlow : double.PositiveInfinity;
        bool lowFuel = hoverSeconds < 8.0;
        if (lowFuel && !_lowFuelAnnounced)
        {
            _lowFuelAnnounced = true;
            Event(s.Time, $"propellant for only {hoverSeconds:0} s of hover: setting down now");
        }
        bool translateTimedOut = !inArms && (!double.IsNaN(_translateStart) && s.Time - _translateStart >= Settings.HoverMaxTime)
                                 || !inArms && (!double.IsNaN(_holdSince) && s.Time - _holdSince >= Settings.HoverMaxTime)
                                 || lowFuel
                                 || _walkAbandoned;      // no fuel to spare: set down where it is
        bool still = NearEnough(k);
        if (translateTimedOut || still) kPos = 0;
        if (still) kVel = System.Math.Min(kVel, StillGain);
        // Far off target when the terminal descent starts: walk over at a safe height (the gate, at least
        // 15 m: legs and engine clear of the ground, the plume not digging in), then come straight down.
        // Bounded by the hover time and the propellant; after that it lands where it is.
        bool farOff = k.RLat.Length > System.Math.Max(Settings.PositionTolerance * 3, 15.0);
        bool translating = farOff && !translateTimedOut && hB > 3;
        if (translating && double.IsNaN(_translateHeight0)) _translateHeight0 = MathUtil.Clamp(hB, 15.0, System.Math.Max(Settings.GateHeight, 15.0));
        if (translating && double.IsNaN(_translateStart)) _translateHeight = _translateHeight0;
        // the translation clock starts once any overspeed left by the landing burn has been braked
        if (translating && double.IsNaN(_translateStart) && k.VLat.Length <= ApproachSpeed * 1.2)
        {
            _translateStart = s.Time;
            _translateHeight = MathUtil.Clamp(System.Math.Min(hB, _translateHeight0), 15.0, System.Math.Max(Settings.GateHeight, 15.0));
            Event(s.Time, $"{k.RLat.Length:0} m from target: translating at {_translateHeight:0} m");
        }
        // lateral speed limit: the approach speed up high, the (usually cautious) touchdown limit near the ground
        double vLatLimit = hB > 12 || translating ? ApproachSpeed : Settings.MaxLateralSpeed;
        // last metres: arrive with (almost) no sideways motion, a tall vehicle sliding at contact tips over
        if (!translating) vLatLimit = System.Math.Min(vLatLimit, 0.3 + 0.2 * System.Math.Max(hB, 0));
        Vec3 vLatDes = k.RLat * -kPos;
        // Far off (landing burn arrived wide): walk over at the speed it can still stop from, rather than the
        // position gain's crawl (a slow booster would otherwise creep for the whole hover time).
        {
            double dist = k.RLat.Length;
            double aBrake = 0.3 * gUp * System.Math.Tan(tiltMax);
            // braking starts one attitude-response time late: that distance is gone before it bites
            double dEff = System.Math.Max(dist - 1.0 - k.VLat.Length * tAtt, 0);
            double vProfile = System.Math.Min(vLatLimit, System.Math.Sqrt(2 * aBrake * dEff));
            if (!translateTimedOut && !still && dist > 3 && vProfile > vLatDes.Length) vLatDes = k.RLat.Normalized() * -vProfile;
        }
        if (vLatDes.Length > vLatLimit) vLatDes = vLatDes.Normalized() * vLatLimit;
        // tower catch: integral action on the position - a small steady side force (fins holding the roll, the
        // attitude loop) left the booster 2 m off-centre for a minute with no lateral speed to act on
        if (!Settings.SteerAhead && Settings.CatchEntryHeight > 0 && hB < Settings.CatchEntryHeight + 25 && hB > 1)
        {
            double dtI = double.IsNaN(_latIntTime) ? 0 : MathUtil.Clamp(s.Time - _latIntTime, 0, 0.5);
            _latInt += k.RLat * dtI;
            if (_latInt.Length > 40) _latInt = _latInt.Normalized() * 40;
            vLatDes += _latInt * -0.06;
        }
        _latIntTime = s.Time;
        if (vLatDes.Length > vLatLimit) vLatDes = vLatDes.Normalized() * vLatLimit;
        Vec3 aLat = (vLatDes - PredictedLateralVelocity(s, k, TuneLead * TerminalLeadScale * tAtt)) * kVel;
        // ... and lean against that steady push as well (feed-forward)
        if (LateralBiasObserver && Phase is LandingPhase.Terminal or LandingPhase.Hover) aLat -= _latBias;

        // Orbit detector: close to the target but still sliding sideways for a while = the loop is too lively
        // for this vehicle (lag we could not measure). Calm it down step by step.
        if (k.RLat.Length < 12 && k.VLat.Length > 1.0 && hB < 40)
        {
            if (double.IsNaN(_orbitSince)) _orbitSince = s.Time;
            if (s.Time - _orbitSince > 5 && _gainScale > 0.25)
            {
                _gainScale *= 0.7;
                _orbitSince = s.Time;
                Event(s.Time, $"lateral control too lively for this vehicle (sliding {k.VLat.Length:0.0} m/s near the target): gains x{_gainScale:0.00}");
            }
        }
        else
        {
            _orbitSince = double.NaN;
        }
        bool lateralOk = k.RLat.Length < Settings.PositionTolerance && k.VLat.Length < 0.6;
        bool hovering = HoverHold || (Settings.HoverEnabled && !_hoverDone);
        if (hovering && !HoverHold)
        {
            if (double.IsNaN(_hoverStart) && hB < Settings.HoverHeight + 5) _hoverStart = s.Time;
            bool hoverDone = !double.IsNaN(_hoverStart) &&
                             (s.Time - _hoverStart > Settings.HoverMaxTime || (lateralOk && s.Time - _hoverStart > 2.0));
            if (hoverDone)
            {
                _hoverDone = true;
                hovering = false;
                Event(s.Time, $"hover complete: {k.RLat.Length:0.0} m from target, descending");
            }
        }

        double vUpDes;
        if (hovering)
        {
            if (Phase != LandingPhase.Hover) SetPhase(LandingPhase.Hover, s.Time, Inv($"hovering at {Settings.HoverHeight:0} m"));
            vUpDes = MathUtil.Clamp((Settings.HoverHeight - hB) * 0.6, -Settings.GateSpeed, 3.0);
            Diag.Status = Inv($"Hover: h {hB:0.0} m, {k.RLat.Length:0.0} m from target");
        }
        else
        {
            if (Phase == LandingPhase.Hover) SetPhase(LandingPhase.Terminal, s.Time, "final descent");
            vUpDes = -(Settings.TouchdownSpeed + Settings.TerminalDescentSlope * System.Math.Max(hB - 3.0, 0));
            vUpDes = System.Math.Max(vUpDes, -Settings.GateSpeed * 1.2);
            // tower catch: never go down between the arms off-centre (5 m off, a booster hit a chopstick and wrecked
            // the tower) - hold just above the arms and centre first
            // once it is between the arms it never climbs back out (it went back up 40 m, "catching higher" than the arms):
            // off-centre by more than 1.5x the tolerance it hovers where it is until centred, then carries on down
            if (Settings.CatchEntryHeight > 0 && hB < Settings.CatchEntryHeight) _enteredArms = true;
            double tolNow = _enteredArms ? 1.5 * Settings.CatchLateralTolerance : Settings.CatchLateralTolerance;
            // a booster kept waiting above the arms for more than 10 s is let through a little wider (0.1 m a second, 1.5 m at the most): propellant is not for ever
            if (Settings.SteerAhead && !_enteredArms && _aboveArmsSince > 0) tolNow += MathUtil.Clamp((s.Time - _aboveArmsSince - 10) * 0.1, 0, 1.5);
            if (_enteredArms && _hoverInArms && k.RLat.Length < Settings.CatchLateralTolerance) _hoverInArms = false;
            if (Settings.CatchEntryHeight > 0 && hB < Settings.CatchEntryHeight + 15 && hB > 2 && !(Settings.SteerAhead && lowFuel)
                && (k.RLat.Length > tolNow || Settings.SteerAhead && !_enteredArms && _steer.Ahead.Length > tolNow || _hoverInArms || CatchAlignHold && !_enteredArms))
            {
                if (_enteredArms) _hoverInArms = true;
                else if (!(_aboveArmsSince > 0)) _aboveArmsSince = s.Time;
                double hold = Settings.CatchEntryHeight + 3;
                vUpDes = _enteredArms
                    ? System.Math.Max(vUpDes, 0.0)                                   // hover in place
                    : System.Math.Max(vUpDes, MathUtil.Clamp((hold - hB) * 0.5, -2.0, 1.0));
                if (s.Time - _entryHoldLogged > 5)
                {
                    _entryHoldLogged = s.Time;
                    Event(s.Time, $"holding above the arms ({hB:0} m) until centred: {k.RLat.Length:0.0} m off");
                }
            }
            if (HoldForArms) vUpDes = System.Math.Max(vUpDes, 0.0);
            if (translating)
            {
                // hold the translation height (never climb back more than a little)
                double hHold = System.Math.Min(_translateHeight, hB + 5);
                vUpDes = System.Math.Max(vUpDes, MathUtil.Clamp((hHold - hB) * 0.5, -2.0, 1.5));
                Diag.Status = Inv($"Translating: {k.RLat.Length:0.0} m to target at h {hB:0.0} m, {k.VLat.Length:0.0} m/s");
            }
            else
            {
                // Never set down while sliding sideways: slow the descent while the sideways motion is killed,
                // for a bounded time (then sink slowly anyway).
                double slideLimit = System.Math.Max(2.0, System.Math.Min(Settings.MaxLateralSpeed * 1.5, 3.0));
                if (k.VLat.Length > slideLimit)
                {
                    if (hB < 15)
                    {
                        // hold ~10 m while the sideways speed is killed, at most 8 s in the whole landing (a steady
                        // ~1 m/s drift made it hover for minutes)
                        if (double.IsNaN(_holdSince)) _holdSince = s.Time;
                        if (s.Time - _holdSince < System.Math.Min(Settings.HoverMaxTime, 8.0) && !lowFuel)
                            vUpDes = System.Math.Max(vUpDes, MathUtil.Clamp((10.0 - hB) * 0.5, -0.5, 1.5));
                        else
                            vUpDes = System.Math.Max(vUpDes, -0.6);
                    }
                    else
                    {
                        vUpDes = System.Math.Max(vUpDes, -2.5);   // come down gently while braking
                    }
                }
                Diag.Status = Inv($"Terminal descent: h {hB:0.0} m, v_up {k.VUp:0.0} m/s, {k.RLat.Length:0.0} m from target");
            }
        }

        // velocity loop with integral action: a thrust model a few % off at low throttle otherwise balanced the
        // commanded descent and the vehicle hovered (seen with Raptor clusters at ~8 % throttle)
        double dtT = double.IsNaN(_termLastT) ? 0 : MathUtil.Clamp(s.Time - _termLastT, 0, 0.5);
        _termLastT = s.Time;
        double ev = vUpDes - k.VUp;
        _termInt = MathUtil.Clamp(_termInt + ev * dtT, -6.0, 6.0);
        double aUp = gUp + ev * 1.6 + 0.5 * _termInt - Vec3.Dot(k.ADrag, k.Up);
        if (FreezeLateral)
        {
            aLat = -k.VLat * 1.0;
            if (aLat.Length > 0.5) aLat = aLat.Normalized() * 0.5;
        }
        if (ShipCentring && !FreezeLateral && FinalBellyHeading.IsFinite && Settings.CatchEntryHeight > 0)
            aLat = ShipCentringAccel(s, k, gUp, tiltMax);
        if (Settings.SteerAhead && !FreezeLateral) aLat = lowFuel || _walkAbandoned ? k.VLat * -0.4 : SteerAhead(s, k, gUp, tiltMax);
        Vec3 aCmd = k.Up * aUp + aLat;
        return ThrustVector(s, aCmd, k.Up, tiltMax, k.AMax, saturate: false);
    }

    /// <summary>Ship catch: centre over the chopsticks and come straight down (user 10-10: "tiene que ir recta").</summary>
    public bool ShipCentring { get; set; }

    private Vec3 _centreCmd = Vec3.Zero, _centreBias = Vec3.Zero;
    private double _centreT = double.NaN;

    private Vec3 ShipCentringAccel(in VehicleState s, in Kin k, double gUp, double tiltMax)
    {
        const double wn = 0.25, zeta = 1.0, leanGain = 2.0, slewDeg = 4.0, biasTau = 5.0;
        Vec3 thrustLat = s.ThrustAxis.RejectFrom(k.Up) * (k.AMax * _lastThrottle);
        double dt = double.IsNaN(_centreT) ? 0 : s.Time - _centreT;
        if (double.IsNaN(_centreT) || dt > 1.0 || dt < 0)
        {
            // (re)starting: carry on from the lean it has
            _centreCmd = thrustLat;
            _centreBias = Vec3.Zero;
            dt = 0;
        }
        _centreT = s.Time;
        if (dt > 0 && s.MeasuredAccel.IsFinite && _lastThrottle > 0)
        {
            Vec3 err = s.MeasuredAccel.RejectFrom(k.Up) - thrustLat * leanGain;
            _centreBias += (err - _centreBias) * (dt / (biasTau + dt));
            if (_centreBias.Length > 1.5) _centreBias = _centreBias.Normalized() * 1.5;
        }
        Vec3 want = -(k.RLat * (wn * wn) + k.VLat * (2 * zeta * wn)) - _centreBias;
        double wantMax = 0.9 * gUp * System.Math.Tan(tiltMax) * leanGain;
        if (want.Length > wantMax) want = want.Normalized() * wantMax;
        Vec3 d = want / leanGain - _centreCmd;
        double dMax = gUp * System.Math.Tan(slewDeg * MathUtil.Deg2Rad) * dt;
        if (d.Length > dMax) d = d.Normalized() * dMax;
        _centreCmd += d;
        return _centreCmd;
    }

    /// <summary>
    /// Final descent for vehicles that cannot hover: one continuous constant-deceleration burn that reaches
    /// touchdown speed exactly at the ground (v^2 = v_td^2 + 2 (a - g) h, re-solved every tick so it is
    /// self-correcting), with zero-effort-miss lateral steering sharing the same time-to-go.
    /// </summary>
    private GuidanceCommand StepHoverslam(in VehicleState s, in Kin k, double tiltMax, double gUp, bool soft = false)
    {
        // slow-rotating vehicles: small tilts only (a big one cannot be taken back before the ground)
        double tAttH = EffectiveAttitudeTime(5 * MathUtil.Deg2Rad);
        // slow rotators: full tilt only while high (time to take it back), small tilts near the ground
        if (tAttH > 1.2)
            tiltMax = System.Math.Min(tiltMax, MathUtil.Lerp(12, Settings.MaxTiltDeg, MathUtil.Clamp01((k.HBottom - 20) / 60)) * MathUtil.Deg2Rad);
        double vtd = Settings.TouchdownSpeed;
        double vDown = -k.VUp;
        // Engine response lag: act on where we will be when the throttle change takes effect.
        double lag = MathUtil.Clamp(_tailTau, 0.05, 0.6);
        double h = System.Math.Max(k.HBottom - System.Math.Max(vDown, 0) * lag, 0.05);
        double dragUp = Vec3.Dot(k.ADrag, k.Up);
        double aReq = vDown > vtd ? (vDown * vDown - vtd * vtd) / (2 * h) + gUp - dragUp : 0;

        double tgo = MathUtil.Clamp(2 * h / System.Math.Max(vDown + vtd, 0.5), 0.3, 30);
        if (soft) (aReq, tgo) = Soft(k, h, vDown, gUp, dragUp);
        // Lateral: walk to the target with a speed that shrinks with height, so the vehicle arrives at the
        // ground with (almost) no sideways motion whatever the error it started with.
        double maxLat = System.Math.Max(aReq, gUp) * System.Math.Tan(System.Math.Max(tiltMax, Settings.MaxTiltDeg * MathUtil.Deg2Rad * 0.5));
        // Never build up more sideways speed than can be taken out again before touchdown.
        // Braking profile: approach the target only as fast as can still be stopped both within the remaining
        // distance and before the final metres (where only the sideways speed is taken out).
        double aBrake = 0.5 * maxLat;
        double tLeft = System.Math.Max(tgo - 1.0, 0.0);
        double vLatMax = System.Math.Min(k.HBottom > 12 ? ApproachSpeed : System.Math.Max(Settings.MaxLateralSpeed, 1.0),
            System.Math.Min(System.Math.Sqrt(2 * aBrake * k.RLat.Length) + 0.1, aBrake * tLeft + 0.1));
        double tAtt = tAttH;
        double kVel = System.Math.Min(1.5, 1.6 / tAtt);
        bool down = NearEnough(k);          // thin air, on its own legs: straight down, whatever metres are left to the place
        if (down) { tiltMax = System.Math.Min(tiltMax, (MathUtil.Lerp(2.5, 7, MathUtil.Clamp01((k.HBottom - 10) / 50)) + MathUtil.Clamp((k.VLat.Length - 1.5) * 2, 0, 7) * MathUtil.Clamp01((k.HBottom - 6) / 15)) * MathUtil.Deg2Rad); kVel = System.Math.Min(kVel, StillGain * 1.4); maxLat = System.Math.Max(aReq, gUp) * System.Math.Tan(tiltMax); }
        double kPos = k.HBottom > 3 ? MathUtil.Clamp(System.Math.Max(2.0 / tgo, kVel * 0.7), 0.15, 2.0) : 0;
        Vec3 vLatDes = k.RLat * -kPos;
        if (vLatDes.Length > vLatMax) vLatDes = vLatDes.Normalized() * vLatMax;
        // last 15 m: forget the last metres of position, arrive with no sideways motion (tall vehicles tip over)
        bool final15 = k.HBottom < TuneFinal;
        if (final15 || down) vLatDes = Vec3.Zero;
        Vec3 aLat = (vLatDes - PredictedLateralVelocity(s, k, (down ? Settings.ThinLead : 0.8) * tAtt)) * (final15 && !down ? System.Math.Max(kVel, 2.0) : kVel);
        if (aLat.Length > maxLat)
        {
            // Saturated: killing the sideways speed matters more than the last metres of position.
            aLat = k.VLat.Length > 3.0 && Vec3.Dot(k.VLat, k.RLat) > 0
                ? k.VLat.Normalized() * -maxLat   // drifting away fast: stop that first
                : aLat.Normalized() * maxLat;
        }

        bool lit = _lastThrottle > 0;
        double aMin = k.AMin;
        bool wantOff = !soft && (lit ? aReq < aMin * 0.8 : aReq < aMin);
        Diag.TimeToGo = tgo; if (Settings.BurnAhead) TimeToTouch = tgo;
        Diag.RequiredAccel = aReq;
        if (wantOff && h > 0.7)
        {
            // Burning now would stop us above the ground: fall a bit longer first (hoverslam timing).
            Diag.Status = Inv($"Hoverslam: waiting, h {h:0.0} m, v_down {vDown:0.0} m/s");
            return GuidanceCommand.Point(k.Up);
        }
        if (soft && vDown < 0.15 && k.HBottom < 0.4) { if (double.IsNaN(_softStill)) _softStill = s.Time; } else if (soft) _softStill = double.NaN;
        if (soft ? s.Time - _softStill > 2 : h <= 0.7 && vDown < vtd * 1.5)          // softly: until a foot feels the ground (or it has stood still for 2 s and nothing said so)
        {
            Diag.Status = Inv($"Hoverslam: cut-off at {h:0.0} m");
            return GuidanceCommand.Point(k.Up);
        }

        if (soft)
        {
            Diag.Status = Inv($"Last metres: {k.HBottom:0.0} m, {vDown:0.0} m/s down, {k.VLat.Length:0.0} m/s across, {tgo:0} s");
            _soft = true;
            var c = ThrustVector(s, k.Up * aReq + aLat, k.Up, tiltMax, k.AMax, saturate: aReq > k.AMax * Settings.MaxThrottle);
            _soft = false;
            return c;
        }
        Vec3 aCmd = k.Up * aReq + aLat;
        Diag.Status = Inv($"Hoverslam: h {h:0.0} m, v_down {vDown:0.0} m/s, decel {aReq - gUp:0.0} m/s2, {k.RLat.Length:0.0} m off");
        return ThrustVector(s, aCmd, k.Up, tiltMax, k.AMax, saturate: aReq > k.AMax * Settings.MaxThrottle);
    }

    // ------------------------------------------------------------------ thin air, on its own legs: the last metres slowly
    private bool _soft;
    private double _softStill = double.NaN;
    private const double SoftLow = 1.5;          // m: at SoftTouch from here down
    private bool _softNot;
    private bool SoftEnd => !_softNot && Settings.BurnAhead && Settings.CatchEntryHeight <= 0 && Settings.SoftHeight > 0;
    private double SoftRoom => System.Math.Max(Settings.GateHeight - Settings.SoftHeight, 5);

    /// <summary>Seconds from this height to the ground, slowly.</summary>
    private double SoftTime(double h)
    {
        double slope = (Settings.SoftSpeed - Settings.SoftTouch) / (Settings.SoftHeight - SoftLow), v = Settings.SoftTouch + slope * System.Math.Max(h - SoftLow, 0);
        return System.Math.Log(v / Settings.SoftTouch) / slope + System.Math.Clamp(h, 0, SoftLow) / Settings.SoftTouch;
    }

    private void SoftNot(in VehicleState s)
    {
        _softNot = true;          // for good: changing its mind half way costs more than either
        Event(s.Time, $"{s.PropellantMass / 1000:0.0} t left: not enough to come down slowly at the end, a short stop instead");
    }

    /// <summary>In the landing burn: what it still has to take away, the weight it holds meanwhile and the slow end, with a tonne to spare. Known that early the whole stop is planned for what there is:
    /// a ship with 1 t too little ran dry 3 m up (dry=220e3 mass=365e3, bench STRAIGHT).</summary>
    private bool SoftPaid(in VehicleState s, in Kin k)
    {
        double ve = s.MaxThrust / System.Math.Max(s.MassFlowMax, 1e-3), vd = System.Math.Max(-k.VUp, 0), h = System.Math.Max(k.HBottom - Settings.SoftHeight, 0);
        double t = 2 * h / System.Math.Max(vd + Settings.SoftSpeed, 5) + SoftTime(Settings.SoftHeight), dv = k.VRel.Length + k.GUp * t;
        return s.PropellantMass > s.Mass * (1 - System.Math.Exp(-dv / ve)) + 1000;
    }

    /// <summary>Propellant enough to hang on the engines all that time, and a fifth over; else the short stop.</summary>
    private bool SoftAfford(in VehicleState s, in Kin k, double gUp)
    {
        double flow = s.MassFlowMax * MathUtil.Clamp01(s.Mass * gUp / System.Math.Max(s.MaxThrust, 1)), h = System.Math.Max(k.HBottom, 0);
        double t = h > Settings.SoftHeight ? 2 * (h - Settings.SoftHeight) / System.Math.Max(-k.VUp + Settings.SoftSpeed, 2) + SoftTime(Settings.SoftHeight) : SoftTime(h);
        return s.PropellantMass > 1.2 * flow * t;
    }

    /// <summary>The push upwards (m/s2) and the time left: one even stop to SoftSpeed at SoftHeight (a while of falling first if it is early), then slower and slower.</summary>
    private (double a, double t) Soft(in Kin k, double h, double vDown, double gUp, double dragUp)
    {
        double vs = Settings.SoftSpeed, hs = Settings.SoftHeight, left = k.HBottom - hs, slope = (vs - Settings.SoftTouch) / (hs - SoftLow);
        if (left > 1 && vDown > vs)
        {
            double brake = (vDown * vDown - vs * vs) / (2 * System.Math.Max(h - hs, 0.5)), plan = 0.25 * System.Math.Max(k.AMin, gUp) + System.Math.Max(k.AMin - gUp, 0);
            double a = MathUtil.Lerp(0.3 * gUp, gUp + brake, MathUtil.Clamp01((brake / plan - 0.6) / 0.25));
            return (a - dragUp, 2 * left / (vDown + vs) + SoftTime(hs));
        }
        double want = System.Math.Min(Settings.SoftTouch + slope * System.Math.Max(h - SoftLow, 0), vs);
        double ease = h > SoftLow && h < hs ? slope * want : 0;
        return (gUp + ease + 1.5 * (vDown - want) - dragUp, SoftTime(System.Math.Min(k.HBottom, hs)) + System.Math.Max(left, 0) / vs);
    }

    private GuidanceCommand StepTouchdown(in VehicleState s, in Kin k)
    {
        if (double.IsNaN(_touchdownStart)) _touchdownStart = s.Time;
        if (!s.Contact && k.HBottom > 1.0 && s.Time - _touchdownStart > 0.5)
        {
            _touchdownStart = double.NaN;
            SetPhase(LandingPhase.Terminal, s.Time, "lost contact, resuming terminal descent");
            return GuidanceCommand.Point(k.Up);
        }
        double since = s.Time - _touchdownStart;
        // "contact" but still dropping fast and not low: it was not the ground - keep flying the descent
        if (since < 1.5 && k.VUp < -(Settings.TouchdownSpeed + 1.5) && k.HBottom > 0.3 && !s.Contact)
        {
            _touchdownStart = double.NaN;
            SetPhase(LandingPhase.Terminal, s.Time, "falling after contact: resuming terminal descent");
            return GuidanceCommand.Point(k.Up);
        }
        if (since > System.Math.Max(2.0, Settings.TouchdownCushionTime + 0.5) && k.AirSpeed < 1.0)
        {
            SetPhase(LandingPhase.Landed, s.Time, Inv($"LANDED {k.RLat.Length:0.0} m from target"));
        }
        // Cushion: keep part of the weight on the engines for a moment after contact and let it go gradually,
        // so the legs take the load progressively instead of all at once (TWR 0.5 -> 0 over the cushion time).
        double gUp = -Vec3.Dot(k.GTot, k.Up);
        double T = Settings.TouchdownCushionTime;
        if (Phase == LandingPhase.Touchdown && T > 0 && since < T && k.AMax > 0)
        {
            double a = Settings.TouchdownCushionTwr * gUp * (1 - since / T);
            if (a > k.AMin * 1.02 && a < gUp * 0.95)
            {
                Diag.Status = Inv($"Touchdown: cushioning, TWR {a / System.Math.Max(gUp, 1e-6):0.00}");
                // standing on the legs: no pointing any more (turning to the local vertical fought the legs and
                // swung the vehicle round), just kill the rotation while the thrust fades
                var c = GuidanceCommand.Settle;
                c.EngineOn = true;
                c.Throttle = MathUtil.Clamp(a / k.AMax, 0, 1);
                return c;
            }
        }
        Diag.Status = "Touchdown: engines off, settling";
        return GuidanceCommand.Settle;
    }

    // ------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Drag area / mass from the measured non-gravitational acceleration. Only while the engine has been
    /// quiet for a while (the pilot's own thrust, the accelerometer filter lag and engine spool-down would
    /// otherwise be read as enormous drag), only with enough dynamic pressure to beat the noise, and bounded
    /// around the geometric prior.
    /// </summary>
    private double _freezeLogTime = double.NegativeInfinity;

    private void UpdateBallistic(in VehicleState s, in Kin k, double dt)
    {
        // A belly-flop ship out of the air keeps the drag it was planned with: KSA re-measures its drag box whenever the
        // flaps move (14:05 flight: released to drift, the box went 283 -> 258 m2, beta -15.6 %, and the same path was
        // predicted 14 -> 102 km off; the needless burn + turn back put it 33 km short). The flaps are set again in the air.
        bool freeze = Settings.BellyFlop && Settings.FreezeVacuumDrag && _prior > 0 && k.Q < 1;
        // ...but not the weight it was planned with. Straight into Mars it starts at 710 t and lets 411 t out on the way: held at the old weight the
        // fall came out 3900 km long and the jets pushed it after that (S93, 01-01-2027). The flaps alone move the box some 15 %
        if (freeze && Settings.BurnAhead && s.BallisticPrior > 0 && s.Mass > 0)
        {
            if (double.IsFinite(_priorMass)) _prior *= _priorMass / s.Mass;
            if (System.Math.Abs(s.BallisticPrior / _prior - 1) > 0.25) { Event(s.Time, $"drag for its weight put right out of the air: {_prior:0.000000} -> {s.BallisticPrior:0.000000}"); _prior = s.BallisticPrior; }
        }
        _priorMass = s.Mass;
        if (s.BallisticPrior > 0 && !freeze) _prior = s.BallisticPrior;
        else if (freeze && s.BallisticPrior > 0 && System.Math.Abs(s.BallisticPrior / _prior - 1) > 0.05 && s.Time - _freezeLogTime > 60)
        {
            _freezeLogTime = s.Time;
            Event(s.Time, $"drag box changed out of the air ({_prior:0.000000} -> {s.BallisticPrior:0.000000}): kept the planned drag");
        }
        bool thrusting = s.EngineThrusting || _lastThrottle > 0 || s.CurrentThrottle > 0;
        if (thrusting) _lastThrustTime = s.Time;
        if (dt <= 0 || !s.MeasuredAccel.IsFinite || thrusting) return;
        if (s.Time - _lastThrustTime < 2.0) return;
        // (a belly-flop ship from DragLearnMinQ: the 18:52 flight measured a clean drag from 125 km (q 5 Pa) while the
        // guidance waited for 150 Pa (98 km) to learn it; the real drag was 10-15 % below the prior and, found that late,
        // the entry was 62 km long already at the most drag)
        if (k.Q < (Settings.BellyFlop ? Settings.DragLearnMinQ : 150)) return;
        double along = -Vec3.Dot(s.MeasuredAccel, k.VRel.Normalized());
        if (along <= 0) return;
        double sample = along / k.Q;
        // A belly-flop ship: store the drag referred to the flat belly (90 deg), sample by sample, with the angle flown
        // at that instant. Referred to "the angle flown now" through a 3 s filter, the estimate lagged every change of
        // angle, the predicted range swung +-25 km, the drag modulation chased it 60 <-> 80 deg every ~30 s (sim).
        if (Settings.BellyFlop && double.IsFinite(_aoaFlown))
            sample /= System.Math.Max(BellyDragFactor(_aoaFlown) / BellyDragFactor(90), 0.2);
        // The prior comes from the game's own drag model, so measurements should agree closely with it.
        double lo = _prior > 0 ? _prior * 0.4 : 2e-5;
        double hi = _prior > 0 ? _prior * 4.0 : 0.05;
        if (sample < lo || sample > hi) return; // implausible: something else is pushing
        _betaWeight += dt;
        double tau = _betaWeight < 3 ? 0.5 : 3.0;
        _ballistic = double.IsFinite(_ballistic) ? MathUtil.LowPass(_ballistic, sample, dt, tau) : sample;
    }

    // ---- Lift of a belly-flopping ship: its flaps push it up across the flow by a few % of the drag (sim: up to
    // 0.77 m/s2 at 60 km). Predicting drag only, the entry flew ~2 % longer than planned: from 76 km, full drag
    // "on target" came down 8.8 km long. Measured here as lift over drag in the vertical plane, given to the predictor.
    private double _liftRatio, _liftWeight;
    // lift over drag learned per 5 deg of angle of attack (0 ... 90): the flaps' lift changes a lot with the angle, and a
    // ratio measured at 58 deg applied to the 80 deg prediction moved the impact 30 km at once (sim)
    private readonly double[] _liftBin = new double[19], _liftBinW = new double[19];

    /// <summary>Lift over drag along the belly-flop schedule (same ramp as <see cref="BellySchedule"/>), from the bins
    /// measured within 10 deg of the scheduled angle; 0 where nothing close has been flown yet.</summary>
    private System.Func<double, double>? BellyLift(double entryAoA)
    {
        if (!Settings.BellyFlop || !Settings.LearnFlapLift) return null;
        return speed =>
        {
            double f = System.Math.Clamp((speed - Settings.BellyAoALowSpeed) / System.Math.Max(Settings.BellyAoAHighSpeed - Settings.BellyAoALowSpeed, 1), 0, 1);
            return LiftRatioAt(Settings.BellyFlopAoADeg + (entryAoA - Settings.BellyFlopAoADeg) * f);
        };
    }

    private double LiftRatioAt(double aoaDeg)
    {
        int c = (int)System.Math.Round(System.Math.Clamp(aoaDeg, 0, 90) / 5.0);
        for (int d = 0; d <= 2; d++)
        {
            double sum = 0, w = 0;
            foreach (int i in new[] { c - d, c + d })
            {
                if (i < 0 || i >= _liftBin.Length || _liftBinW[i] < 3) continue;
                sum += _liftBin[i];
                w++;
                if (d == 0) break;
            }
            if (w > 0) return sum / w;
        }
        return FlapLiftPrior(aoaDeg);
    }

    /// <summary>Flap lift over drag before any is measured (game: +0.02-0.05 at 45-70 deg, ~0 flat on the belly). Taken as
    /// 0 it was found at q 300 Pa (~91 km) and the 18:52 entry "grew" 25 -> 63 km long with the most drag already flown.</summary>
    private double FlapLiftPrior(double aoaDeg) =>
        Settings.FlapLiftPrior * System.Math.Clamp((85.0 - aoaDeg) / 15.0, 0, 1) * System.Math.Clamp((aoaDeg - 20.0) / 15.0, 0, 1);

    private void LearnLift(in VehicleState s, in Kin k, double dt)
    {
        if (!Settings.BellyFlop || dt <= 0 || !s.MeasuredAccel.IsFinite || s.EngineThrusting || s.CurrentThrottle > 0) return;
        // from LiftLearnMinQ: the 18:52 flight showed a clean lift from q ~36 Pa (110 km); waiting for 300 Pa (91 km) the
        // entry "grew" 25 -> 63 km long with the most drag already flown
        if (s.Time - _lastThrustTime < 2.0 || k.Q < Settings.LiftLearnMinQ || k.AirSpeed < 300) return;
        Vec3 flow = k.VRel.Normalized();
        Vec3 upPerp = k.LocalUp.RejectFrom(flow);
        if (upPerp.LengthSquared < 0.09) return;
        double drag = -Vec3.Dot(s.MeasuredAccel, flow);
        if (drag < 0.5) return;
        double sample = MathUtil.Clamp(Vec3.Dot(s.MeasuredAccel, upPerp.Normalized()) / drag, -0.3, 0.3);
        _liftWeight += dt;
        _liftRatio = _liftWeight < 3 ? sample : MathUtil.LowPass(_liftRatio, sample, dt, Settings.LiftLearnTau);
        int bin = (int)System.Math.Round(System.Math.Clamp(CurrentBellyAoA, 0, 90) / 5.0);
        _liftBin[bin] = _liftBinW[bin] < 1 ? sample : MathUtil.LowPass(_liftBin[bin], sample, dt, Settings.LiftLearnTau);
        _liftBinW[bin] += dt;
        Diag.LiftRatio = _liftRatio;
    }

    /// <summary>
    /// Tell the predictor about the entry burn the guidance will fly, so impact predictions (and therefore
    /// the boostback aim) account for it. Disabled once the entry burn is over or when it will not happen.
    /// </summary>
    private void ConfigureEntryModel(in VehicleState s, PlanetModel planet)
    {
        bool enabled = Settings.AutoEntryBurn && planet.HasAtmosphere && s.Mass > 0 && s.MaxThrust > 0
                       && Phase is LandingPhase.Idle or LandingPhase.Boostback or LandingPhase.Coast or LandingPhase.Correction or LandingPhase.Deorbit
                       && !_entryDone;
        _predictor.EntryBurn = new EntryBurnModel
        {
            Enabled = enabled,
            Altitude = Settings.EntryBurnAltitude,
            SpeedLimit = Settings.EntryBurnSpeedLimit,
            TargetSpeed = Settings.EntryBurnTargetSpeed,
            Accel = s.MaxThrust * System.Math.Min(Settings.EntryBurnThrottle, Settings.MaxThrottle) / s.Mass,
        };
    }

    /// <summary>
    /// Learns how much delta-v the engine still delivers after a cut-off command (spool-down plus sensor lag),
    /// expressed as a time constant: tail dv = thrust acceleration at cut x tau.
    /// </summary>
    private void UpdateTailLearning(in VehicleState s, in Kin k, in GuidanceCommand cmd, double dt)
    {
        if (_tailLearning)
        {
            if (cmd.EngineOn)
            {
                _tailLearning = false; // relit before we could observe the whole tail
            }
            else
            {
                if (s.MeasuredAccel.IsFinite && dt > 0) _tailAccum += Vec3.Dot(s.MeasuredAccel - k.ADrag, _tailAxis) * dt;
                if (s.Time >= _tailEnd)
                {
                    _tailLearning = false;
                    if (_tailA0 > 0.5)
                    {
                        double tau = MathUtil.Clamp(_tailAccum / _tailA0, 0, 1.5);
                        _tailTau = _tailSamples == 0 ? tau : 0.5 * (_tailTau + tau);
                        _tailSamples++;
                        Event(s.Time, $"engine cut-off tail measured: {_tailAccum:0.00} m/s after cut, tau {_tailTau:0.000} s");
                    }
                }
            }
        }
        else if (_lastThrottle > 0 && !cmd.EngineOn && s.MeasuredAccel.IsFinite && k.Q < 2000)
        {
            _tailLearning = true;
            _tailA0 = _lastThrottle * k.AMax;
            _tailAxis = s.ThrustAxis;
            _tailAccum = 0;
            _tailEnd = s.Time + 2.0;
        }
    }

    /// <summary>
    /// Drag used when deciding the ignition: drag helps braking, so under-estimating it is the safe side.
    /// </summary>
    private double IgnitionBallistic => BallisticCoefficient * (_betaWeight > 3 ? 0.8 : 0.5);

    private Vec3 AimPoint(PlanetModel planet, Vec3 site, Vec3 r, Vec3 v)
    {
        if (System.Math.Abs(Settings.BoostbackAimBias) < 1e-3) return site;
        Vec3 up = site.Normalized();
        Vec3 track = (v - planet.SurfaceVelocity(r)).RejectFrom(up);
        if (track.LengthSquared < 1e-6) return site;
        Vec3 shifted = site + track.Normalized() * Settings.BoostbackAimBias;
        return shifted.Normalized() * site.Length;
    }

    /// <summary>Delta-v to keep for entry + landing, estimated from the predicted impact and the drag model.</summary>
    /// <summary>
    /// Speed at which the landing burn will start and the entry-burn delta-v, for the trajectory the booster
    /// will actually fly. Before/while boosting back, the current trajectory (far downrange, fast and shallow)
    /// is the wrong one to look at: after the boostback the booster falls nearly vertically from its apogee,
    /// so speeds come from that fall, capped by the entry burn.
    /// </summary>
    private (double landingSpeed, double entryDv) DescentSpeeds(PlanetModel planet, in ImpactTargeting.Result eval, in VehicleState s)
    {
        Vec3 r = s.Position;
        Vec3 vRel = s.Velocity - planet.SurfaceVelocity(r);
        double g = planet.Mu / (r.LengthSquared);
        double alt = r.Length - planet.Radius;
        double vUp = Vec3.Dot(vRel, r.Normalized());
        bool preBoostback = Phase is LandingPhase.Idle or LandingPhase.Boostback or LandingPhase.Deorbit;
        double impact = eval.Valid ? eval.Impact.SurfaceVelocity.Length : vRel.Length;

        if (!planet.HasAtmosphere) return (impact * 1.1, 0);

        double apogee = alt + System.Math.Max(vUp, 0) * System.Math.Max(vUp, 0) / (2 * g);
        double fallAtEntry = System.Math.Sqrt(2 * g * System.Math.Max(apogee - Settings.EntryBurnAltitude, 0));
        double atEntry = preBoostback ? fallAtEntry : (double.IsFinite(eval.Impact.SpeedAtProbe) ? eval.Impact.SpeedAtProbe : fallAtEntry);

        double entryDv = 0;
        double landing = preBoostback ? System.Math.Min(impact * 1.15, System.Math.Max(fallAtEntry, 300)) : impact * 1.15;
        if (Settings.AutoEntryBurn && atEntry > Settings.EntryBurnSpeedLimit)
        {
            entryDv = atEntry - Settings.EntryBurnTargetSpeed;
            landing = System.Math.Min(landing, Settings.EntryBurnTargetSpeed);
        }
        return (landing, entryDv);
    }

    /// <summary>
    /// Delta-v the landing burn itself will need: the speed to cancel plus the gravity loss of a burn at
    /// (1 - margin) of the available thrust, plus hover time.
    /// </summary>
    public double LandingNeed(PlanetModel planet, in ImpactTargeting.Result eval, in VehicleState s)
    {
        double g = planet.Mu / (planet.Radius * planet.Radius);
        double vi = DescentSpeeds(planet, eval, s).landingSpeed;
        double aMax = s.Mass > 0 ? System.Math.Max(s.MaxThrust, s.LandingThrust) / s.Mass : 0;
        double a = System.Math.Max(aMax * Settings.MaxThrottle * (1 - Settings.BurnMargin), g * 1.05);
        double burnTime = vi / (a - g);
        double need = vi + g * burnTime + 40;
        if (Settings.HoverEnabled) need += g * System.Math.Min(Settings.HoverMaxTime, 10);
        return need;
    }

    /// <summary>Delta-v to keep for entry + landing.</summary>
    public double LandingReserve(PlanetModel planet, in ImpactTargeting.Result eval, in VehicleState s)
    {
        double entry = DescentSpeeds(planet, eval, s).entryDv;
        double reserve = System.Math.Max(Settings.MinLandingReserveDv, 1.1 * LandingNeed(planet, eval, s) + entry);
        Diag.DeltaVReserve = reserve;
        return reserve;
    }

    private double BurnTiltLimit(Vec3 vRel, Vec3 up)
    {
        // Allow at least the retrograde direction (plus some room to steer) while fast; near the ground the
        // velocity turns vertical and the limit shrinks back to the terminal tilt.
        double baseTilt = Settings.MaxTiltDeg * MathUtil.Deg2Rad;
        if (vRel.LengthSquared < 1) return baseTilt;
        double retroTilt = Vec3.Angle(-vRel, up) + 12 * MathUtil.Deg2Rad;
        return MathUtil.Clamp(retroTilt, baseTilt, 100 * MathUtil.Deg2Rad);
    }

    /// <summary>
    /// Sideways distance the final burn can remove by itself (m): large for vehicles that can hover, and for one
    /// that cannot, what a braking-profile walk at the terminal tilt achieves during its short stopping burn.
    /// </summary>
    private double LandingBurnLateralReach(in VehicleState s, in Kin k)
    {
        if (k.AMax <= 0) return 0;
        if (IsHoverCapable(s, k)) return double.PositiveInfinity;
        double aPlan = PlanAccel(k);
        double vDown = System.Math.Max(-k.VUpLocal, 20);
        double tBurn = vDown / System.Math.Max(aPlan - k.GUp, 1.0);
        double aLat = 0.5 * aPlan * System.Math.Tan(Settings.MaxTiltDeg * MathUtil.Deg2Rad);
        double tWalk = System.Math.Max(tBurn - 1.0, 0.0);
        return aLat * tWalk * tWalk / 4;   // accelerate half the time, brake the other half
    }

    private readonly LagSteering _steer = new();
    /// <summary>Steering ahead: seconds it takes to answer, as seen.</summary>
    public double SeenLate => _steer.Late;
    public Vec3 SeenPush => _steer.Bias;
    /// <summary>An engine was lost, or others took over: the push they give is another from now on.</summary>
    public void EnginesChanged() => _steer.Anew();
    private double _aboveArmsSince = double.NaN, _steerT = double.NaN;
    private Vec3 _steerN = Vec3.Zero, _steerTurn = Vec3.Zero;
    /// <summary>Booster into the arms: the sideways acceleration to ask for, `aUp` being what the engines give upwards.</summary>
    private Vec3 SteerAhead(in VehicleState s, in Kin k, double aUp, double tiltMax)
    {
        // learnt only once slow: before, the air pushes the hull about more than any engine out does
        Vec3 moving = s.MeasuredAccel.IsFinite && _lastThrottle > 0 && k.AirSpeed < 25 ? s.MeasuredAccel.RejectFrom(k.Up) : new Vec3(double.NaN, double.NaN, double.NaN);
        double late = MathUtil.Clamp(_trackLag, 1.3, 2.4);
        // to lean one way the engines first push its foot, and all of it, the other way: up to 2 m/s2 that is not going anywhere. Taken for real movement it was steered against, and it swung. The point
        // that far up the hull is not thrown about: that one is steered.
        Vec3 n = s.ThrustAxis.RejectFrom(k.Up);
        double dtN = s.Time - _steerT;
        if (dtN > 0 && dtN < 0.5) _steerTurn += ((n - _steerN) / dtN - _steerTurn) * (dtN / (0.15 + dtN)); else if (!(dtN == 0)) _steerTurn = Vec3.Zero;
        _steerN = n; _steerT = s.Time;
        double most = System.Math.Min(aUp * System.Math.Tan(tiltMax), 1.6);
        return _steer.Step(s.Time, k.RLat + n * Settings.SwingArm, k.VLat + _steerTurn * Settings.SwingArm, n * (k.AMax * _lastThrottle), moving, late, most, System.Math.Min(ApproachSpeed, 5), 0.5);
    }

    /// <summary>Learns the vehicle's rotation rate and angular acceleration from its thrust axis.</summary>
    private void UpdateAgility(in VehicleState s)
    {
        double dt = s.Time - _agilityTime;
        if (!(dt > 1e-4) || _prevAxis.LengthSquared < 0.5)
        {
            _prevAxis = s.ThrustAxis;
            _agilityTime = s.Time;
            return;
        }
        double w = Vec3.Angle(_prevAxis, s.ThrustAxis) / dt;
        double prevW = _omegaF;
        _omegaF += (w - _omegaF) * System.Math.Min(dt / 0.15, 1.0);
        double alpha = (_omegaF - prevW) / dt;
        // peak-hold with slow decay: the vehicle proves what it can do when it is asked to turn
        if (double.IsFinite(alpha) && alpha > _agilityAccel && alpha < 3.0) _agilityAccel += (alpha - _agilityAccel) * 0.2;
        if (double.IsFinite(_omegaF) && _omegaF > _agilityRate && _omegaF < 3.0) _agilityRate += (_omegaF - _agilityRate) * 0.2;
        if (s.AttitudeAccel > 0) _agilityAccel = System.Math.Max(_agilityAccel * 0.999, System.Math.Min(s.AttitudeAccel, 90 * MathUtil.Deg2Rad));
        // Tracking lag: while the vehicle is turning, how far behind the command it is, in seconds of turning.
        // Catches delays of the host's attitude control that the angular-acceleration model does not know.
        // A Starship's flip is a 90 deg turn asked for at once: error / rate there is the time the flip still needs, not a
        // delay (the turn itself is AttitudeTime's). Sampled, it read 2.4-2.6 s of lag for the whole landing burn (0.36
        // before it): the walk to the arms braked for ~4 s of reaction it did not have and stopped 13-16 m short on the
        // tower side (10-06 03:34, 03:59)
        if (_prevCmdDir.LengthSquared > 0.5 && _lastThrottle > 0 && _omegaF > 1.0 * MathUtil.Deg2Rad
            && !(Settings.BellyFlop && Vec3.Angle(s.ThrustAxis, _prevCmdDir) > 15 * MathUtil.Deg2Rad))
        {
            double err = Vec3.Angle(s.ThrustAxis, _prevCmdDir);
            double sample = MathUtil.Clamp(err / _omegaF, 0.0, 3.0);
            _trackLag += (sample - _trackLag) * System.Math.Min(dt / 2.0, 1.0);
            Diag.TrackLag = _trackLag;
        }
        _prevCmdDir = _lastCmdDir;
        _prevAxis = s.ThrustAxis;
        _agilityTime = s.Time;
        Diag.AgilityAccelDeg = _agilityAccel * MathUtil.Rad2Deg;
    }

    /// <summary>
    /// Time until a new attitude command has taken effect: the rotation itself plus the measured tracking lag,
    /// stretched when the lateral loop was caught orbiting.
    /// </summary>
    private double EffectiveAttitudeTime(double angle) => (AttitudeTime(angle) + _trackLag) / _gainScale;

    /// <summary>Time the vehicle needs to change its attitude by <paramref name="angle"/> (bang-bang, rate limited).</summary>
    private double AttitudeTime(double angle)
    {
        double a = System.Math.Max(_agilityAccel, 0.5 * MathUtil.Deg2Rad);
        double w = System.Math.Max(_agilityRate, 1 * MathUtil.Deg2Rad);
        double tBang = 2 * System.Math.Sqrt(angle / a);
        return w * tBang / 2 < angle ? angle / w + w / a : tBang;
    }

    /// <summary>
    /// Lateral velocity the vehicle will have once its current tilt has had its effect: the thrust already
    /// pointing sideways keeps accelerating it while it rotates back. Feeding this (instead of the present
    /// velocity) to the lateral loops is what keeps a slow-rotating booster from wobbling.
    /// </summary>
    private Vec3 PredictedLateralVelocity(in VehicleState s, in Kin k, double lead)
    {
        double thrustAcc = k.AMax * _lastThrottle;
        Vec3 aLatNow = s.ThrustAxis.RejectFrom(k.Up) * thrustAcc;
        if (LateralBiasObserver && Phase is LandingPhase.Terminal or LandingPhase.Hover) aLatNow += LateralBias(s, k, aLatNow);
        return k.VLat + aLatNow * lead;
    }

    /// <summary>Terminal phase: estimate the steady side force the thrust-axis model misses (measured minus modelled
    /// lateral acceleration, filtered). Set for a ship catch.</summary>
    public bool LateralBiasObserver { get; set; }

    private Vec3 _latBias = Vec3.Zero;
    private double _latBiasTime = double.NaN;

    /// <summary>The ship drifted 3-6 m outwards through the whole terminal descent while leaning 1-3 deg towards the tower
    /// (10-04 drops, CATCHDIAG): a steady push the lean model does not see (thrust gimballed off the nose to hold the
    /// attitude). Measured minus modelled lateral acceleration, low-passed over ~1.5 s, at most 1.5 m/s^2.</summary>
    private Vec3 LateralBias(in VehicleState s, in Kin k, Vec3 aLatModel)
    {
        double dt = double.IsNaN(_latBiasTime) ? 0 : MathUtil.Clamp(s.Time - _latBiasTime, 0, 0.5);
        _latBiasTime = s.Time;
        if (dt > 0 && s.MeasuredAccel.IsFinite && _lastThrottle > 0)
        {
            Vec3 err = s.MeasuredAccel.RejectFrom(k.Up) - aLatModel;
            _latBias += (err - _latBias) * (dt / (1.5 + dt));
            if (_latBias.Length > 1.5) _latBias = _latBias.Normalized() * 1.5;
        }
        Diag.LateralBias = _latBias.Length;
        return _latBias;
    }

    private double _leanAero;   // side force per radian of lean, signed (+ = towards the lean), m/s^2/rad; 0 = none

    private GuidanceCommand ThrustVector(in VehicleState s, Vec3 aThrust, Vec3 up, double tiltMax, double aMax, bool saturate)
    {
        // Lean aerodynamics in a powered phase: leaning the thrust by theta also gives _leanAero x theta sideways. A
        // Super Heavy in KSA gets it AGAINST the lean: in the 04:56 flight the landing burn leaned 20 deg towards the
        // tower at ~90 m/s and was pushed away from it, 15 m -> 37 m, into the tower. The lateral thrust is scaled so
        // thrust + air give what guidance asked for (and leans the other way when the air wins).
        if (_leanAero != 0 && aThrust.LengthSquared > 1e-6)
        {
            double aUp0 = Vec3.Dot(aThrust, up);
            Vec3 lat = aThrust - up * aUp0;
            double a = System.Math.Max(aThrust.Length, 1);
            double factor = 1 + _leanAero / a;
            if (System.Math.Abs(factor) < 0.25) factor = factor < 0 ? -0.25 : 0.25;
            aThrust = up * aUp0 + lat / factor;
            Diag.LeanFactor = factor;
        }
        double aUp = Vec3.Dot(aThrust, up);
        double minThr = _soft ? Settings.SoftFloor : System.Math.Max(Settings.MinThrottle, s.MinThrottle);
        if (aUp <= 0.05 && !saturate)
        {
            // Guidance wants to accelerate downwards: idle upright at minimum throttle.
            return GuidanceCommand.Burn(up, minThr);
        }
        Vec3 dir = aThrust.LengthSquared > 1e-9 ? aThrust.Normalized() : up;
        dir = MathUtil.LimitAngle(dir, up, tiltMax);
        // never ask for a faster rotation than the vehicle can make (a command it cannot follow only adds lag)
        if (_lastCmdDir.LengthSquared > 0.5 && double.IsFinite(_lastThrottle))
        {
            double dtc = System.Math.Max(s.Time - _lastCmdTime, 0);
            double maxTurn = System.Math.Max(_agilityRate, 2 * MathUtil.Deg2Rad) * 1.2 * dtc + 1e-4;
            dir = MathUtil.LimitAngle(dir, _lastCmdDir, maxTurn);
        }
        _lastCmdDir = dir;
        _lastCmdTime = s.Time;
        // a leaning Super Heavy lit before it has turned to the command pushes the wrong way: minimum thrust until the
        // nose is within 15 deg of it (it arrives upright, so this only covers the first second or so)
        bool misaligned = Settings.FinGlideMinEfficiency <= 0 && s.ThrustAxis.LengthSquared > 0.5
                          && Vec3.Angle(s.ThrustAxis, dir) > 15 * MathUtil.Deg2Rad;
        double throttle;
        if (saturate)
        {
            throttle = Settings.MaxThrottle;
        }
        else
        {
            // Keep the vertical component when the tilt had to be limited.
            double mag = aUp / System.Math.Max(Vec3.Dot(dir, up), 0.2);
            mag = System.Math.Min(mag, aThrust.Length * 1.5 + 0.1);
            throttle = MathUtil.Clamp(mag / aMax, minThr, Settings.MaxThrottle);
        }
        // a Starship still flipping points its engines sideways: push only with the useful part (full thrust at 95 deg
        // off threw the V2 54 m/s sideways and it never caught up), enough stays on for the gimbals to turn it
        if (Settings.BellyFlop && s.ThrustAxis.LengthSquared > 0.5)
        {
            double c = Vec3.Dot(s.ThrustAxis.Normalized(), dir);
            if (c > 0.966) _flipUpright = true;   // within 15 deg: the flip is over
            if (c < 0.95)
            {
                throttle = System.Math.Max(minThr, throttle * System.Math.Clamp(c, 0.15, 1));
                // and never more side push than FlipSideAccelMax: a light ship (high thrust/weight) turns faster and
                // the cos(c) share above let 44-91 % through 54-11 deg off - 60 m/s sideways at 130 t (sim, 2026-10-08).
                // Only the flip itself, until the ship is first upright: later tilts are the burn steering, and capping
                // them starved the V1's braking (13.8 m/s touchdown).
                double sinE = System.Math.Sqrt(System.Math.Max(1 - c * c, 0));
                if (!_flipUpright && Settings.FlipSideAccelMax > 0 && aMax > 0 && sinE > 1e-3)
                    throttle = System.Math.Max(minThr, System.Math.Min(throttle, Settings.FlipSideAccelMax / (aMax * sinE)));
            }
        }
        if (misaligned) throttle = System.Math.Max(minThr, throttle * 0.3);
        return GuidanceCommand.Burn(dir, throttle);
    }

    /// <summary>Burn along <paramref name="dir"/> only once the vehicle points there.</summary>
    /// <summary>The boostback turn is being flown on the engines (only the centre ones should burn).</summary>
    public bool EngineFlipping { get; private set; }

    /// <summary>Landing burn of a belly-flop ship: it has been upright once since ignition (the flip is over).</summary>
    private bool _flipUpright;

    private GuidanceCommand AlignedBurn(in VehicleState s, Vec3 dir, double throttle)
    {
        var cmd = GuidanceCommand.Burn(dir, throttle);
        double err = Vec3.Angle(s.ThrustAxis, dir) * MathUtil.Rad2Deg;
        EngineFlipping = false;
        if (err > Settings.AlignToleranceDeg && Settings.EngineFlip && Phase == LandingPhase.Boostback)
        {
            // Super Heavy after hot staging: the centre engines stay lit and their gimbals swing it round
            cmd.Throttle = System.Math.Max(Settings.EngineFlipThrottle, s.MinThrottle);
            EngineFlipping = true;
            Diag.Status = Inv($"Boostback flip on the engines: {err:0} deg to go");
        }
        else if (err > Settings.AlignToleranceDeg)
        {
            cmd.EngineOn = false;
            cmd.Throttle = 0;
        }
        else if (err > Settings.AlignToleranceDeg * 0.5)
        {
            cmd.Throttle = System.Math.Max(cmd.Throttle * 0.5, s.MinThrottle);
        }
        return cmd;
    }

    private static double ThrottleForDv(double dv, double aMax, double taperSeconds, double maxThrottle, double minThrottle)
    {
        if (aMax <= 0) return 0;
        double t = dv / (aMax * taperSeconds);
        return MathUtil.Clamp(t, System.Math.Max(0.05, minThrottle), maxThrottle);
    }

    private static double HeightAboveGround(in VehicleState s, PlanetModel planet)
    {
        double alt = s.Position.Length - planet.Radius;
        return (double.IsFinite(s.RadarAltitude) ? s.RadarAltitude : alt) - s.BottomOffset;
    }

    private void FillImpactDiag(in ImpactTargeting.Result eval)
    {
        Diag.HasImpact = eval.Valid;
        Diag.ImpactEpoch = eval.Impact.PositionEpoch;
        Diag.ImpactTime = eval.Impact.Time;
        Diag.ImpactSpeed = eval.Impact.SurfaceVelocity.Length;
        Diag.Miss = eval.MissDistance;
        Diag.MissVector = eval.Miss;
        Diag.MissAlongTrack = eval.MissAlongTrack;
        Diag.MissCrossTrack = eval.MissCrossTrack;
    }

    private void Event(double time, FormattableString message) => Events.Add(time, message.ToString(CultureInfo.InvariantCulture));

    private void SetPhase(LandingPhase phase, double time, string message)
    {
        RcsStop();
        if (phase == LandingPhase.Boostback || phase == LandingPhase.Correction)
        {
            _boostBurning = false;
            _turnBestToGo = double.PositiveInfinity;
            _turnBestAt = time;
            _solveFailures = 0;
            _boostCutAt = double.NegativeInfinity;
            _bestMiss = double.PositiveInfinity;
            _stall = 0;
            _boostDv = Vec3.Zero;
            _lastPredictTime = double.NegativeInfinity;
        }
        Phase = phase;
        _phaseStart = time;
        Events.Add(time, phase.ToString().ToUpperInvariant() + ": " + message);
        Diag.Status = message;
    }
}
