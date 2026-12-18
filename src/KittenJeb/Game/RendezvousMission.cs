using System;
using System.Linq;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Core.Orbital;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Orbital rendezvous of a ship with a target ship already in orbit, up to the docking (refuelling, step 2): from a
/// lower orbit in about the target's plane (where the launch planner puts it),
///   1. plane match at the relative node, if the planes differ by more than PlaneTolDeg;
///   2. wait (time warp) for the first Hohmann transfer that arrives LeadM behind the target;
///   3. burn 1 prograde until the apoapsis reaches the target's orbit;
///   4. coast to the apoapsis, burn 2 prograde until the orbit is circular there;
///   5. the DOCKING autopilot from there (it flies onto the target's port).
/// The burns are RCS pulses (DockJets, KSA's exact jet model): the nose turned along the burn, then the forward push,
/// closed on the orbit itself (apoapsis / periapsis / relative inclination), not on an integrated delta-v.
/// </summary>
internal static class RendezvousMission
{
    public enum Phase { Plane, Wait, Burn1, Coast, Burn2, CwBurn, CwCoast, CwBrake, Approach, Docking, Done, Failed, Engine, Mj }

    public sealed class Mission
    {
        public Vehicle Chaser = null!, Target = null!;
        public Phase Ph;
        public double T1 = double.NaN, LastLog, LastPlan, PlanAt = double.NegativeInfinity, BurnStart = double.NaN;
        public DockJets Jets = null!;
        public string Status = "";
        public double RelInclDeg;
        // Clohessy-Wiltshire leg: arrival time, aim point (target's orbital frame), the velocity to burn to (CCI)
        public double CwArrive = double.NaN, CwMid = double.NaN;
        public double3 CwAim;
        public bool CwMidDone;
        // burn monitor: velocity and time at the last sample, the accel measured along the burn, stall clock
        public double3 BurnV0, BurnR0;
        // the body axis the burns push along (the one with the strongest clean push), found once
        public double3 BurnAxisBody;
        public bool HasBurnAxis;
        // an engine burn (KSA maneuver node, the Maneuver autopilot): when, what follows, mass before (for the fuel log)
        public double NodeAt = double.NaN, MassAtStart;
        public Phase After;
        public string NodeLabel = "";
        public bool NodeEngaged;
        public bool EngRcs;
        public bool BrakeTurning, CwFresh, CloseKilled, CloseLeg, HasHoldL, HohmannLate;
        /// <summary>A phasing orbit flown to this time (game s; 0 = none), then velocities matched beside the target.</summary>
        public double PhasingUntil;
        public double3 HoldL;
        public int MjSteps;
        public (double Lox, double Ch4) PropAtBurn, PropAtTail, PropAtPrevEnd, PropAtDock;
        // the passive ship's one turn to face its port to the active's approach
        public DockJets? JetsB;
        public bool PassiveDone;
        public double PassiveSince = double.NaN, PassivePlan, PassiveA0, PassiveOff0;
        public double[] AxisAccel = new double[6];     // the jets' push along +X -X +Y -Y +Z -Z (BestAxis), m/s2                     // the engine burn's last part, on the RCS
        /// <summary>What ends an engine burn besides its node: the transfer's apoapsis at the target's orbit (1), the orbit
        /// circular there (2). 10-16: burn 1 ran on to an apoapsis of 379 km instead of 300 and the rest followed it.</summary>
        public int Cut;
        public double ApAtStart, EngPlanned, EngT = double.NaN;
        public double3 EngDv, EngV, EngR, EngVec;
        public double BurnT0 = double.NaN, BurnDiagAt, StallSince = double.NaN, MeasAccel;
    }

    /// <summary>The close range starts here: the docking autopilot from this distance (m).</summary>
    public const double HandOverM = 100;

    // plane: what is left (0.01 deg: out-of-plane swings of ~1 km) the docking autopilot takes out on the way in
    // LeadM < 0: the transfer arrives ~1 km AHEAD of the target and the approach runs backwards along the orbit. From
    // behind, Coriolis (2 n v, ~2.3 mm/s2 at 1 m/s) pushes the chaser up, away from the planet - with the noses radial
    // out, countering it needs a push towards the engines, the one way the ship's RCS cannot push (1.9 mm/s2): it
    // drifted along the hull with the jets at 100 % (10-17). From ahead Coriolis pushes it down: countered by +X (150).
    public const double PlaneTolDeg = 0.01, LeadM = -MjHoldM;
    private static readonly List<Mission> MissionList = new();

    public static IReadOnlyList<Mission> Missions() => MissionList;

    public static Mission? Get(Vehicle v) => MissionList.Find(m => m.Chaser == v && m.Ph != Phase.Done && m.Ph != Phase.Failed);

    public static string Start(Vehicle chaser, Vehicle target)
    {
        if (chaser.Orbit.Parent != target.Orbit.Parent) return "the target orbits another body";
        MissionList.RemoveAll(m => m.Chaser == chaser);
        WarpPilot.Reset();
        var m = new Mission { Chaser = chaser, Target = target, Jets = new DockJets(chaser) };
        m.RelInclDeg = RelInclDeg(chaser, target);
        // next to it already (a direct launch): the the classic autopilot steps match the velocity, plane included - no plane burn at
        // the node first (up to an orbit away)
        double startDist = (chaser.GetPositionCci() - target.GetPositionCci()).Length();
        m.Ph = m.RelInclDeg > PlaneTolDeg && startDist > 20_000 ? Phase.Plane : Phase.Mj;
        MissionList.Add(m);
        InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = chaser, Target = target, TargetPart = null });
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"RDV '{chaser.Id}' -> '{target.Id}': start, planes {m.RelInclDeg:0.000} deg apart, orbits {Alt(chaser):0.0} / {Alt(target):0.0} km"));
        return "rendezvous started";
    }

    public static void Stop(Vehicle v, string why)
    {
        var m = Get(v);
        if (m == null) return;
        Finish(m, Phase.Failed, why);
    }

    private static void Finish(Mission m, Phase ph, string why)
    {
        m.Ph = ph;
        m.Status = why;
        try { m.Jets.Release(); } catch { }
        try { if (m.JetsB != null && !m.PassiveDone) m.JetsB.Release(); } catch { }
        if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
        Log.Info($"RDV '{m.Chaser.Id}': {why}");
    }

    /// <summary>Periapsis and apoapsis radii from the live state (KSA's Orbit lags while the engines push: the burn-1 cut on
    /// it let the apoapsis run on to 371 km, 10-16).</summary>
    private static (double Pe, double Ap) Apsides(Vehicle v)
    {
        var el = OrbitMath.Elements(KsaBridge.V(v.GetPositionCci()), KsaBridge.V(v.GetVelocityCci()), v.Orbit.Parent.Mu);
        return (el.PeriapsisRadius, el.IsBound ? el.ApoapsisRadius : double.PositiveInfinity);
    }

    private static double Alt(Vehicle v) => (v.GetPositionCci().Length() - v.Orbit.Parent.MeanRadius) / 1000;

    private static double3 H(Vehicle v) => double3.Normalize(double3.Cross(v.GetPositionCci(), v.GetVelocityCci()));

    public static double RelInclDeg(Vehicle a, Vehicle b) =>
        Math.Acos(Math.Clamp(double3.Dot(H(a), H(b)), -1, 1)) * 180 / Math.PI;

    /// <summary>Angle (rad, -pi..pi) from a to b about the normal n.</summary>
    private static double Ang(double3 a, double3 b, double3 n) =>
        Math.Atan2(double3.Dot(double3.Cross(a, b), n), double3.Dot(a, b));

    /// <summary>Burn 1 time: the first moment from 'from' (s from now) at which a Hohmann transfer from the chaser's
    /// orbit up to the target's arrives LeadM behind it (circular approximation, both orbits propagated by KSA).</summary>
    public static double PlanBurn1(Vehicle c, Vehicle t, double from = 60, double horizon = 5 * 86400)
    {
        var now = Universe.GetElapsedTime();
        double mu = c.Orbit.Parent.Mu;
        double r1 = c.Orbit.SemiMajorAxis, rt = t.Orbit.SemiMajorAxis;
        double th = Math.PI * Math.Sqrt(Math.Pow((r1 + rt) / 2, 3) / mu);
        double nt = Math.Sqrt(mu / Math.Pow(rt, 3));
        double lead = LeadM / rt;
        double3 n = H(c);
        double F(double s)
        {
            var sc = c.Orbit.GetStateVectorsAt(now + s);
            var st = t.Orbit.GetStateVectorsAt(now + s);
            // arrival point: opposite the burn; where the target will be then
            double u = Ang(sc.PositionCci, st.PositionCci, n);              // target ahead of us at the burn
            return Math.IEEERemainder(u + nt * th - Math.PI - lead, 2 * Math.PI);
        }
        double s0 = from, f0 = F(s0);
        for (double s = from + 30; s <= horizon; s += 30)
        {
            double f1 = F(s);
            // the chaser lower (faster) closes the angle: a crossing from + to - (not the wrap from -pi to +pi); higher
            // (slower, the rendezvous launch inserts above the target when its phase is behind) from - to +
            bool below = r1 <= rt;
            if (below ? f0 > 0 && f1 <= 0 && f0 - f1 < Math.PI : f0 < 0 && f1 >= 0 && f1 - f0 < Math.PI)
            {
                double a = s0, b = s;
                for (int k = 0; k < 40; k++)
                {
                    double mid = 0.5 * (a + b), fm = F(mid);
                    if (below ? fm > 0 : fm < 0) a = mid; else b = mid;
                }
                return 0.5 * (a + b);
            }
            s0 = s; f0 = f1;
        }
        return double.NaN;
    }

    /// <summary>Every frame (main thread).</summary>
    public static void Update()
    {
        for (int i = MissionList.Count - 1; i >= 0; i--)
        {
            var m = MissionList[i];
            if (m.Ph == Phase.Done || m.Ph == Phase.Failed) continue;
            if (m.Chaser.IsDisposed || m.Target.IsDisposed)
            {
                if (m.Ph == Phase.Docking && m.Chaser.IsDisposed) { m.Ph = Phase.Done; m.Status = "docked"; Log.Info("RDV: docked (the chaser merged into the target)"); }
                else Finish(m, Phase.Failed, "a vehicle is gone");
                continue;
            }
            try { Step(m); }
            catch (Exception ex) { Log.Error($"RDV '{m.Chaser.Id}'", ex); Finish(m, Phase.Failed, "stopped after an error"); }
        }
    }

    /// <summary>Time warp so that what is left takes about 5 s of real time (x1 only for the last 30 s before a burn:
    /// the RCS fires only in physics). The first version went x1 two minutes early and x10 for five: far too slow.</summary>
    private static bool _passiveBusy;

    /// <summary>Set by the mission step: the chaser's periapsis is near the air (no rails warp then: drag at x100 broke a
    /// ship up at 160 km, KSA's air reaching 167 km, 10-20).</summary>
    private static bool _lowPe;
    private static object? _atmBody;
    private static double _atmTop;

    /// <summary>The passive's turn: with the ships kilometres apart nothing is at stake and the RCS works up to BurnWarp (measured on burns,
    /// 10-16). A full depot takes ~7 min at x1 with the pilot unable to do anything (user 11-04). Close in, x1.</summary>
    private static double _lastWarpIn = double.PositiveInfinity;

    private static void PassiveTurnWarp(double dist)
    {
        double w = dist > 10 ? BurnWarp : 1;      // user 11-06: x2 made the depot's turn take ages; x10 down to 10 m
        WarpPilot.Apply(w, w);
    }

    private static void Warp(double inSeconds)
    {
        double want = _passiveBusy ? BurnWarp : inSeconds <= 30 ? BurnWarp : inSeconds / 5;      // passive's turn: x10 (11-06, its jets span the frame)
        if (_lowPe) want = Math.Min(want, 4);
        double[] levels = { 1, 2, 5, 10, 25, 50, 100, 250, 1000, 10000 };
        double pick = 1, top = 1;
        // the pilot may go up to what still stops on time: 2 s of screen before the event, and not over the air or a busy passive
        double limit = _passiveBusy ? BurnWarp : inSeconds <= 30 ? BurnWarp : inSeconds / 2;
        if (_lowPe) limit = Math.Min(limit, 4);
        foreach (double l in levels) { if (l <= want) pick = l; if (l <= limit) top = l; }
        if (inSeconds <= 30 && _lastWarpIn > 30) WarpPilot.Reset();            // once, as the event comes: every frame he could never lower it
        _lastWarpIn = inSeconds;
        WarpPilot.Apply(pick, top);
    }

    private static void Step(Mission m)
    {
        Vehicle c = m.Chaser, t = m.Target;
        double now = KsaBridge.Now;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double mu = c.Orbit.Parent.Mu;
        double rt = t.Orbit.SemiMajorAxis;
        double dist = (t.GetPositionCci() - c.GetPositionCci()).Length();
        // the passive ship's one turn first, at x1 (its jets work only in physics), while any push it gets is still taken
        // up by the transfer's planning: turned 90 deg in 10 s at 4.5 km, the close range then asked 19 m/s (10-16)
        // (when the active one is close: after the long time warps - on rails KSA drops the turn with the orbit, and a
        // passive turned at the start no longer faced the approach 45 min later: the hold point came out 90 deg round
        // its port, 10-17)
        // (10-20, the pilot: "always show the docking face"): it turns while the active one coasts in to its match burn,
        // the last 5 min before it - not after it, with the active one waiting at 600 m. Nothing warps meanwhile (its
        // jets work only in physics) and the active one carries on (its own turn onto the burn).
        _passiveBusy = false;
        try
        {
            if (!ReferenceEquals(_atmBody, c.Orbit.Parent)) { _atmBody = c.Orbit.Parent; _atmTop = KsaBridge.Planet(c.Orbit.Parent).AtmosphereHeight; }
            _lowPe = _atmTop > 0 && c.Orbit.Periapsis - c.Orbit.Parent.MeanRadius < _atmTop + 20_000;
        }
        catch { _lowPe = false; }
        if (!m.PassiveDone && m.Ph == Phase.Engine && !m.NodeEngaged && dist < 30_000 && m.NodeAt - now < 180)   // with the active's own turn (x1 anyway)
        {
            PassiveSmart(m, dist);
            _passiveBusy = !m.PassiveDone;
            if (_passiveBusy) PassiveTurnWarp(dist);
        }
        if (!m.PassiveDone && m.Ph == Phase.Mj && dist < PassiveTurnM)
        {
            PassiveTurnWarp(dist);
            PassiveSmart(m, dist);
            // the active one waits only when it is nearly still against it: drifting off at 20 m/s it waited 2.5 min
            // for a 169 deg turn and was out of the close range (a direct launch, 10-20)
            if (!m.PassiveDone && RelVelLvlh(c, t).Length() < 1.0) { m.Status = "the passive ship turns its port to the approach"; return; }
        }

        switch (m.Ph)
        {
            case Phase.Plane:
            {
                // burn along the normal at the line where the planes cross (the relative node): +h_target there
                m.RelInclDeg = RelInclDeg(c, t);
                if (m.RelInclDeg < PlaneTolDeg) { m.Ph = Phase.Mj; m.PlanAt = double.NegativeInfinity; Log.Info(string.Create(inv, $"RDV '{c.Id}': planes matched ({m.RelInclDeg:0.0000} deg)")); break; }
                double3 hc = H(c), ht = H(t);
                double3 node = double3.Normalize(double3.Cross(hc, ht));
                double3 r = double3.Normalize(c.GetPositionCci());
                double toNode = Ang(r, node, hc), toNode2 = Ang(r, -node, hc);
                double ahead = Math.Min(toNode < 0 ? toNode + 2 * Math.PI : toNode, toNode2 < 0 ? toNode2 + 2 * Math.PI : toNode2);
                double nC = Math.Sqrt(mu / Math.Pow(c.Orbit.SemiMajorAxis, 3));
                double inS = ahead / nC;
                // the burn is long with RCS: centred on the node
                double needDv = c.GetVelocityCci().Length() * m.RelInclDeg * Math.PI / 180;
                double acc = Accel(m, double3.Normalize(double3.Cross(ht - hc, double3.Normalize(c.GetPositionCci())) + double3.UnitX * 1e-9));
                double half = 0.5 * needDv / acc;
                // a big plane change: the engines at the relative node (the the classic autopilot way); small ones on the RCS
                if (needDv > EngineDv && double.IsNaN(m.BurnStart))
                {
                    var (r1p, v1p) = OrbitMath.Propagate(KsaBridge.V(c.GetPositionCci()), KsaBridge.V(c.GetVelocityCci()), mu, inS);
                    EngineBurn(m, now + inS, OrbitMath.PlaneChangeDv(r1p, v1p, KsaBridge.V(ht)), Phase.Plane, "plane match");
                    break;
                }
                if (double.IsNaN(m.BurnStart) && inS > half + 5) { if (Lead(m, inS - half, double3.Normalize(double3.Cross(ht - hc, double3.Normalize(c.GetPositionCci()))))) break; m.Status = string.Create(inv, $"plane match in {KittenJeb.Util.Dur.Of((inS - half))} ({m.RelInclDeg:0.000} deg, {needDv:0.0} m/s)"); break; }
                if (double.IsNaN(m.BurnStart)) m.BurnStart = now;
                // the push that turns our orbit normal onto theirs: dh = r x dv, so dv along (dh x r) (exact at the node)
                double3 dh = ht - hc;
                double3 dir = double3.Cross(dh, double3.Normalize(c.GetPositionCci()));
                if (double3.Dot(dir, dir) < 1e-14) break;
                dir = double3.Normalize(dir);
                // done only past the node by half the burn: else wait for the next one
                if (now - m.BurnStart > 3 * half + 60) { m.BurnStart = double.NaN; break; }
                Burn(m, dir, Math.Clamp(m.RelInclDeg * Math.PI / 180 * c.GetVelocityCci().Length(), 0.002, 1));
                m.Status = string.Create(inv, $"plane match: {m.RelInclDeg:0.0000} deg left");
                break;
            }
            case Phase.Wait:
            {
                if (now - m.PlanAt > 600 || double.IsNaN(m.T1))
                {
                    double s = PlanBurn1(c, t);
                    m.T1 = now + s;
                    m.PlanAt = now;
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': burn 1 in {KittenJeb.Util.Dur.Of(s)} (target {Alt(t):0.0} km, we {Alt(c):0.0} km)"));
                    if (double.IsNaN(s)) { Finish(m, Phase.Failed, "no transfer within 5 days"); break; }
                }
                double left = m.T1 - now;
                double dv1 = Math.Sqrt(mu / c.Orbit.SemiMajorAxis) * (Math.Sqrt(2 * rt / (c.Orbit.SemiMajorAxis + rt)) - 1);
                m.Status = string.Create(inv, $"waiting for burn 1: {KittenJeb.Util.Dur.Of(left)} ({dv1:0.0} m/s, engines)");
                if (left > 300) { Warp(left - 240); break; }
                // burn 1 with the engines at the computed time: up to the target's orbit (the transfer's apoapsis)
                var (r1, v1) = OrbitMath.Propagate(KsaBridge.V(c.GetPositionCci()), KsaBridge.V(c.GetVelocityCci()), mu, left);
                EngineBurn(m, m.T1, OrbitMath.SetOppositeApsisDv(r1, v1, mu, rt), Phase.Coast, "burn 1 (Hohmann)", 1);
                break;
            }
            case Phase.Burn1:
            {
                double ap = c.Orbit.Apoapsis;                  // radius
                // apoapsis per m/s of prograde push: about 4 r / v (3.4 km per m/s in low orbit)
                double toGo = (rt - ap) / (4 * c.GetPositionCci().Length() / c.GetVelocityCci().Length());
                double3 pro = double3.Normalize(c.GetVelocityCci());
                if (ap >= rt - 50) { m.Ph = Phase.Coast; m.Jets.Pulse = new double[m.Jets.Jets.Count]; m.Jets.Fire(); Log.Info(string.Create(inv, $"RDV '{c.Id}': burn 1 done, apoapsis {(ap - c.Orbit.Parent.MeanRadius) / 1000:0.000} km")); break; }
                Burn(m, pro, Math.Clamp(toGo, 0.005, 1));
                m.Status = string.Create(inv, $"burn 1: apoapsis {(ap - c.Orbit.Parent.MeanRadius) / 1000:0.00} km of {(rt - c.Orbit.Parent.MeanRadius) / 1000:0.00}");
                break;
            }
            case Phase.Coast:
            {
                double toAp = TimeToApoapsis(c);
                m.Status = string.Create(inv, $"coasting to the apoapsis: {KittenJeb.Util.Dur.Of(toAp)}; target {dist / 1000:0.0} km");
                if (toAp > 300) { Warp(toAp - 240); break; }
                var (r2, v2) = OrbitMath.Propagate(KsaBridge.V(c.GetPositionCci()), KsaBridge.V(c.GetVelocityCci()), mu, toAp);
                EngineBurn(m, now + toAp, OrbitMath.CircularizeDv(r2, v2, mu), Phase.CwBurn, "burn 2 (match the orbit)", 2);
                m.CwArrive = double.NaN;
                break;
            }
            case Phase.Burn2:
            {
                double pe = c.Orbit.Periapsis;
                double3 pro = double3.Normalize(c.GetVelocityCci());
                if (pe >= rt - 100 || c.Orbit.Eccentricity < 2e-5 || c.Orbit.Apoapsis > rt + 200)
                {
                    m.Ph = dist > HandOverM * 1.5 ? Phase.CwBurn : Phase.Approach;
                    m.CwArrive = double.NaN;
                    m.Jets.Pulse = new double[m.Jets.Jets.Count]; m.Jets.Fire();
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': burn 2 done, orbit {(c.Orbit.Periapsis - c.Orbit.Parent.MeanRadius) / 1000:0.000} x {(c.Orbit.Apoapsis - c.Orbit.Parent.MeanRadius) / 1000:0.000} km, target {dist:0} m away"));
                    break;
                }
                Burn(m, pro, Math.Clamp((rt - pe) / (4 * c.GetPositionCci().Length() / c.GetVelocityCci().Length()), 0.005, 1));
                m.Status = string.Create(inv, $"burn 2: periapsis {(pe - c.Orbit.Parent.MeanRadius) / 1000:0.00} km, target {dist / 1000:0.00} km");
                break;
            }
            case Phase.CwBurn:
            {
                // a transfer to HandOverM behind the target in 0.4 orbit (Clohessy-Wiltshire), then coast (time warp)
                // close (the Hohmann arrives ~1 km behind): ONE leg to a point in front of the passive's port, stopped
                // there - engine departure, coast with nothing firing (time warp), engine/RCS brake at the arrival - then
                // the docking autopilot from ~30 m. Flying the docking autopilot from 900 m took 15+ min with the jets at
                // 100 % fighting a drift along the hull, where the RCS cannot push back (10-16)
                // (one engine leg to the port's front was tried 10-16: its partial burns missed by 180 m and the turns
                // pushed it along the hull - the docking autopilot straight from here did better)
                if (dist < CloseM)
                {
                    double3 vRelC = RelVelLvlh(c, t);
                    if (vRelC.Length() > CloseKillDv && !m.CloseKilled)
                    {
                        m.CloseKilled = true;
                        EngineBurn(m, now + 60, KsaBridge.V((-vRelC).Transform(DockJets.Lvlh(t))), Phase.CwBurn, "kill the relative velocity");
                        break;
                    }
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': {dist:0} m from the target, {vRelC.Length() * 100:0} cm/s: the docking autopilot from here"));
                    m.Ph = Phase.Approach;
                    break;
                }
                if (double.IsNaN(m.CwArrive))
                {
                    // as long as the distance needs at ~1.5 m/s, 5 min to 0.4 orbit (0.4 orbit, 36 min, looked shy: user 10-16)
                    double nT = Math.Sqrt(mu / Math.Pow(rt, 3));
                    double tof = Math.Clamp(dist / 1.5, 300, 0.4 * 2 * Math.PI / nT);
                    m.CwArrive = now + tof;
                    m.CwMid = now + 0.5 * tof;
                    m.CwMidDone = false;
                    m.CwAim = new double3(0, Math.Sign(-LeadM) * HandOverM, 0);      // the side we come from (ahead)
                    m.CwFresh = true;
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': CW transfer from {dist:0} m to {HandOverM:0} m behind the target in {KittenJeb.Util.Dur.Of((m.CwArrive - now))}"));
                }
                // close already: stop first, then the docking (handed over at 150 m and 1.6 m/s, it drifted off to km, 10-16)
                if (dist < HandOverM * 1.5 && !m.CwMidDone) { m.Ph = Phase.CwBrake; break; }
                // the close-range model only holds near the target: far off, another Hohmann (from below) or stop
                if (dist > CwMaxM)
                {
                    if (c.Orbit.SemiMajorAxis < rt - 2000) { m.Ph = Phase.Wait; m.T1 = double.NaN; Log.Info(string.Create(inv, $"RDV '{c.Id}': {dist / 1000:0.0} km off after the transfer: planning another Hohmann")); break; }
                    Finish(m, Phase.Failed, string.Create(inv, $"{dist / 1000:0.0} km from the target after the transfer, not below it: stopped (no close-range burn from that far)"));
                    break;
                }
                double3 vWant = CwDepartVelocity(c, t, m.CwAim, m.CwArrive - now);
                double3 dv = vWant - c.GetVelocityCci();
                if (dv.Length() > CwMaxDv && !m.CwFresh)
                {
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': CW leg asks {dv.Length():0.0} m/s (late or off): a new leg from {dist:0} m"));
                    m.CwArrive = double.NaN;
                    break;
                }
                m.CwFresh = false;
                if (dv.Length() > CwMaxDv) { Finish(m, Phase.Failed, string.Create(inv, $"CW burn of {dv.Length():0.0} m/s asked (over {CwMaxDv:0} m/s): stopped")); break; }
                if (dv.Length() > (m.CloseLeg ? CloseKillDv : EngineDv))
                {
                    // a big change: engines, 60 s from now - aimed from where we will be then (the first version aimed from
                    // now and burnt 60 s later: a 4 m/s mid-course after a 5 m/s departure, 10-16)
                    EngineBurn(m, now + 60, KsaBridge.V(CwDepartureDvAt(c, t, m.CwAim, m.CwArrive - now, 60)), Phase.CwCoast, m.CwMidDone ? "CW mid-course" : "CW departure");
                    break;
                }
                if (dv.Length() < TrimDoneDv)
                {
                    m.Ph = Phase.CwCoast;
                    m.Jets.Pulse = new double[m.Jets.Jets.Count]; m.Jets.Fire();
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': CW burn done ({(m.CwMidDone ? "mid-course" : "departure")}), arrival in {KittenJeb.Util.Dur.Of((m.CwArrive - now))}"));
                    break;
                }
                Burn(m, double3.Normalize(dv), Math.Min(dv.Length(), 1), 1);      // x1: see CloseWarp
                m.Status = string.Create(inv, $"CW burn: {dv.Length() * 100:0.0} cm/s to go, target {dist:0} m");
                break;
            }
            case Phase.CwCoast:
            {
                double left = (m.CwMidDone ? m.CwArrive : m.CwMid) - now;
                m.Status = string.Create(inv, $"CW coast: {(m.CwMidDone ? "arrival" : "mid-course")} in {KittenJeb.Util.Dur.Of(left)}, target {dist:0} m");
                if (!m.CwMidDone)
                {
                    if (left > 5) { Warp(left); break; }
                    m.CwMidDone = true; m.Ph = Phase.CwBurn;                      // re-aim from where we are
                    break;
                }
                // the brake at the arrival itself: the relative velocity there (carried by the same equations), stopped by
                // the engines at that moment (braking "now" from 3 km was no equilibrium: brake after brake, 10-16)
                double3 dvArr = CwArrivalBrakeDv(c, t, left);
                if (dvArr.Length() > (m.CloseLeg ? CloseKillDv : EngineDv))
                {
                    if (left > 120) { Warp(left - 90); break; }
                    EngineBurn(m, m.CwArrive, KsaBridge.V(dvArr), Phase.CwBrake, "CW brake at the arrival");
                    break;
                }
                // an RCS brake: the push axis turned onto it on the way in
                if (left > 2 && dvArr.Length() > 1e-6) { Lead(m, left, double3.Normalize(dvArr)); break; }
                m.Ph = Phase.CwBrake;
                break;
            }
            case Phase.CwBrake:
            {
                // stop against the target's orbital frame (its own turning taken out), then the docking autopilot
                double3 vRel = RelVelLvlh(c, t);
                // the close leg's brake done (engines; under 30 cm/s left): the docking autopilot from wherever it ended -
                // it flies straight in from ~900 m; a new leg after a 180 m miss never got to docking (10-16)
                if (m.CloseLeg && dist < CloseM && vRel.Length() < 0.3)
                {
                    m.Jets.Pulse = new double[m.Jets.Jets.Count]; m.Jets.Fire();
                    m.Ph = Phase.Approach;
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': close leg over {dist:0} m from the target, {vRel.Length() * 100:0.0} cm/s: docking"));
                    break;
                }
                if (vRel.Length() < TrimDoneDv || vRel.Length() < 0.3 && dist > HandOverM * 1.5)
                {
                    m.Jets.Pulse = new double[m.Jets.Jets.Count]; m.Jets.Fire();
                    if (dist <= HandOverM * 1.5)
                    {
                        m.Ph = Phase.Approach;
                        Log.Info(string.Create(inv, $"RDV '{c.Id}': arrived {dist:0} m from the target, relative speed {vRel.Length() * 100:0.0} cm/s"));
                    }
                    else
                    {
                        // still far: a new close-range leg (not brake after brake)
                        m.Ph = Phase.CwBurn; m.CwArrive = double.NaN;
                        Log.Info(string.Create(inv, $"RDV '{c.Id}': {dist:0} m off after the brake: a new close-range leg"));
                    }
                    break;
                }
                doubleQuat l = DockJets.Lvlh(t);
                double3 dvCci = (-vRel).Transform(l);
                if (vRel.Length() > (m.CloseLeg ? CloseKillDv : EngineDv)) { EngineBurn(m, now + 30, KsaBridge.V(dvCci), Phase.CwBrake, "CW brake"); break; }
                // at x1: at x10 the brake 100 m from the target overshot and ran away (72 -> 208 cm/s in 50 s of game
                // time, BURN STALLED, 10-16); here precision matters more than time, and it lasts seconds
                Burn(m, double3.Normalize(dvCci), Math.Min(vRel.Length(), 1), 1);
                m.Status = string.Create(inv, $"CW brake: {vRel.Length() * 100:0.0} cm/s, target {dist:0} m");
                break;
            }
            case Phase.Engine:
            {
                // our own engine burn (KSA's node + the Maneuver autopilot overran it 3 times in 6: apoapsis 371-400 km):
                // turn onto the remaining velocity change, burn centred on the node at a thrust that makes it ~10 s,
                // cut in the frame the live orbit (or the delivered delta-v) reaches the goal
                var ctl = Autopilots.For(c).Control;
                double3 rr = c.GetPositionCci();
                if (!double.IsNaN(m.EngT))
                {
                    double dtE = now - m.EngT;
                    double3 g = 0.5 * (-rr * (mu / Math.Pow(rr.Length(), 3)) - m.EngR * (mu / Math.Pow(m.EngR.Length(), 3)));
                    if (m.NodeEngaged) m.EngDv += (c.GetVelocityCci() - m.EngV) - g * dtE;
                }
                m.EngT = now; m.EngV = c.GetVelocityCci(); m.EngR = rr;
                double3 toGo = m.EngVec - m.EngDv;
                var (pe, apR) = Apsides(c);
                bool reached = m.EngDv.Length() >= m.EngPlanned - 0.03 || double3.Dot(toGo, m.EngVec) <= 0
                            || m.Cut == 1 && apR >= rt - 20
                            || m.Cut == 2 && (pe >= rt - 100 || apR > m.ApAtStart + 300);
                if (m.NodeEngaged && reached)
                {
                    ctl.SetEngine(false, 0);
                    m.Jets.Pulse = new double[m.Jets.Jets.Count]; m.Jets.Fire();
                    double used = m.MassAtStart - c.TotalMass;
                    var pNow = PropTransfer.LoxCh4(c);
                    Log.Info($"RDV '{c.Id}': {m.NodeLabel} propellant: engines {(m.PropAtTail.Lox > 0 ? PropTransfer.Burnt(m.PropAtBurn, m.PropAtTail) : "-")}; RCS tail {(m.PropAtTail.Lox > 0 ? PropTransfer.Burnt(m.PropAtTail, pNow) : "-")}; since the last burn (coast + turn) {(m.PropAtPrevEnd.Lox > 0 ? PropTransfer.Burnt(m.PropAtPrevEnd, m.PropAtBurn) : "-")}");
                    m.PropAtPrevEnd = pNow; m.PropAtTail = default;
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': {m.NodeLabel} done: {m.EngDv.Length():0.00} m/s for {m.EngPlanned:0.00} planned, {used / 1000:0.00} t of propellant, orbit {(pe - c.Orbit.Parent.MeanRadius) / 1000:0.000} x {(apR - c.Orbit.Parent.MeanRadius) / 1000:0.000} km, target {dist:0} m"));
                    m.Ph = m.After;
                    m.NodeEngaged = false;
                    m.EngRcs = false;
                    m.Jets.Release();
                    break;
                }
                var st = KsaBridge.Capture(c);
                double mass = Math.Max(c.TotalMass, 1);
                double maxT = st.MaxThrust;
                double burnS = maxT > 0 ? mass * toGo.Length() / Math.Max(maxT * 0.5, 1) : 30;      // at half thrust
                double left = m.NodeAt - now - Math.Max(burnS, 10) * 0.5;
                // the warp ends early enough for the turn (a 174 deg turn made burn 2 light 6 min late, past the apoapsis,
                // and the apoapsis guard cut it at 10 of 14 m/s, 10-16)
                double offNow = Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(KsaBridge.D(KsaBridge.ThrustAxis(c))), double3.Normalize(toGo)), -1, 1)) * 180 / Math.PI;
                double turnS = offNow / BurnTurnRateDeg * 2 + 90;          // + the slow last degrees (71 deg took 150 s)
                // already on the burn (the pilot, 10-20: two minutes at x1 with the nose 0.0 deg off): warp to 10 s before it
                // a small change (the closing legs' 0.3-2 m/s trims) goes on the jets as the ship lies: turning the ship
                // onto it cost 0.3-0.4 t of RCS each, the push itself 0.1 t (six of them at 6 km, 10-20 22:28)
                // the HLS pushes 0.9 m/s2 on its jets: 3-6 m/s turning the whole ship onto the burn cost 11-15 t, on the jets ~2 t (11-04)
                bool small = m.EngPlanned < (StarshipControl.IsHls(c) ? 8.0 : RcsOnlyMs);
                bool onIt = offNow < 1 || small;
                if (!m.NodeEngaged && left > (onIt ? 15 : Math.Max(90, turnS + 30))) { Warp(left - (onIt ? 10 : Math.Max(60, turnS))); m.Status = string.Create(inv, $"{m.NodeLabel} in {KittenJeb.Util.Dur.Of(left)}"); break; }
                if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
                if (small && !m.EngRcs)
                {
                    m.Status = string.Create(inv, $"{m.NodeLabel}: on the RCS (no turn) in {Math.Max(left, 0):0} s");
                    if (left > 0) break;
                    m.NodeEngaged = true;
                    m.EngRcs = true;
                    ctl.SetEngine(false, 0);
                    m.PropAtTail = PropTransfer.LoxCh4(c);
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': {m.NodeLabel}: {m.EngPlanned:0.00} m/s on the RCS as the ship lies (no turn)"));
                }
                if (!small && KsaBridge.EngineStatus(c).active == 0) VehicleControl.ActivateNextStage(c);
                // the turn on our own jets (KSA's attitude control does nothing on this ship with the engines off: it sat
                // 174 deg off, 10-16): the engines' thrust axis onto the remaining change, held there during the burn
                // not during the RCS tail: its plan took the jets every frame and the tail never pushed (the brake's
                // last 65 cm/s crept 4 cm/s a minute, 10-16; burns 1-2 hid it, cut on the orbit)
                double off = m.EngRcs ? 0 : PointThrust(m, toGo);
                if (!m.NodeEngaged)
                {
                    m.Status = string.Create(inv, $"{m.NodeLabel}: turning ({off:0.0} deg), ignition in {Math.Max(left, 0):0} s");
                    if (left > 0 || off > 2) { ctl.SetEngine(false, 0); break; }
                    m.NodeEngaged = true;
                    Log.Info(string.Create(inv, $"RDV '{c.Id}': {m.NodeLabel}: ignition, {m.EngPlanned:0.00} m/s, max thrust {maxT / 1000:0} kN, mass {mass / 1000:0} t"));
                }
                // the engines never below their floor (ShipMinThrottle, one Raptor): the tail of 10-16 sat 75 s at 0-1 %,
                // the engines flickering on and off. What is left under 1 s at the floor goes to the RCS (a trim)
                double floor = Math.Max(Config.Current.Starship.ShipMinThrottle, st.MinThrottle);
                double floorS = maxT > 0 ? mass * toGo.Length() / (floor * maxT) : 0;   // s at the floor for the rest
                if (m.EngRcs || floorS < EngineTailS)
                {
                    if (!m.EngRcs)
                    {
                        m.EngRcs = true;
                        ctl.SetEngine(false, 0);
                        m.PropAtTail = PropTransfer.LoxCh4(c);
                        Log.Info(string.Create(inv, $"RDV '{c.Id}': {m.NodeLabel}: engines off at {m.EngDv.Length():0.00} of {m.EngPlanned:0.00} m/s, the last {toGo.Length():0.00} m/s with the RCS"));
                    }
                    // at x1 and in the burn's own attitude (x10 and the weak-side turn held it at 22 cm/s for 30 s:
                    // ~65 m off at the arrival, 10-16)
                    Burn(m, double3.Normalize(toGo), toGo.Length(), 1, allowTurn: false);
                    m.Status = string.Create(inv, $"{m.NodeLabel}: RCS trim, {toGo.Length() * 100:0} cm/s to go");
                    break;
                }
                // thrust for ~10 s of what is left, at least the floor; an attitude lost cuts it until back
                double frac = maxT > 0 ? Math.Clamp(mass * toGo.Length() / 10 / maxT, floor, 1.0) : 1;
                if (off > 10) frac = 0;
                ctl.SetEngine(frac > 0, frac > 0 ? KsaBridge.ThrottleForThrustFraction(c, frac) : 0);
                m.Status = string.Create(inv, $"{m.NodeLabel}: {m.EngDv.Length():0.00} of {m.EngPlanned:0.00} m/s, thrust {frac * 100:0} %");
                break;
            }
            case Phase.Mj:
                MjStep(m, dist);
                break;
            case Phase.Approach:
            {
                m.Jets.Release();
                if (m.JetsB != null && !m.PassiveDone) { try { m.JetsB.Release(); } catch { } m.PassiveDone = true; }   // the docking holds it now
                var ap = Autopilots.For(c);
                m.PropAtDock = PropTransfer.LoxCh4(c);
                if (m.PropAtPrevEnd.Lox > 0) Log.Info($"RDV '{c.Id}': propellant since the last burn (to the docking): {PropTransfer.Burnt(m.PropAtPrevEnd, m.PropAtDock)}");
                bool ok = ap.Engage(DriverKind.Docking);
                Log.Info(string.Create(inv, $"RDV '{c.Id}': {dist:0} m from the target, DOCKING {(ok ? "engaged" : "refused: " + ap.Docking.Status)}"));
                if (!ok) { Finish(m, Phase.Failed, "docking refused: " + ap.Docking.Status); break; }
                m.Ph = Phase.Docking;
                break;
            }
            case Phase.Docking:
            {
                var ap = Autopilots.For(c);
                m.Status = "docking: " + ap.Docking.Status;
                if (ap.DriverKind != DriverKind.Docking && !ap.Docking.DockSent) Finish(m, Phase.Failed, "docking stopped: " + ap.Docking.Status);
                break;
            }
        }
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - m.LastLog > 5)
        {
            m.LastLog = wall;
            Log.Info($"RDV '{c.Id}': {m.Ph}: {m.Status}");
        }
    }

    private static double TimeToApoapsis(Vehicle c)
    {
        // mean anomaly to go to pi
        var o = c.Orbit;
        double3 r = c.GetPositionCci(), v = c.GetVelocityCci();
        double mu = o.Parent.Mu, a = o.SemiMajorAxis, e = Math.Max(o.Eccentricity, 1e-9);
        double cosE = (1 - r.Length() / a) / e;
        double E = Math.Acos(Math.Clamp(cosE, -1, 1));
        if (double3.Dot(r, v) < 0) E = 2 * Math.PI - E;                // past the apoapsis: on the way down
        double M = E - e * Math.Sin(E);
        double n = Math.Sqrt(mu / (a * a * a));
        double dM = Math.PI - M;
        if (dM < 0) dM += 2 * Math.PI;
        return dM / n;
    }

    /// <summary>Our position and velocity in the target's orbital frame (x radial, y along the track, z normal), the
    /// velocity as seen in that turning frame.</summary>
    private static (double3 R, double3 V, double N) Rel(Vehicle c, Vehicle t)
    {
        doubleQuat l = DockJets.Lvlh(t);
        doubleQuat li = l.Inverse();
        double3 rt = t.GetPositionCci();
        double n = Math.Sqrt(t.Orbit.Parent.Mu / Math.Pow(rt.Length(), 3));
        double3 rho = (c.GetPositionCci() - rt).Transform(li);
        double3 vIn = (c.GetVelocityCci() - t.GetVelocityCci()).Transform(li);
        double3 w = new double3(0, 0, n);
        return (rho, vIn - double3.Cross(w, rho), n);
    }

    private static double3 RelVelLvlh(Vehicle c, Vehicle t) => Rel(c, t).V;

    /// <summary>Clohessy-Wiltshire: the velocity change (CCI) that stops us against the target's orbital frame 'lead' s
    /// from now (our relative velocity then, carried by the equations, reversed).</summary>
    private static double3 CwArrivalBrakeDv(Vehicle c, Vehicle t, double lead)
    {
        var (r0, v0, n) = Rel(c, t);
        double nl = n * Math.Max(lead, 0), sl = Math.Sin(nl), cl = Math.Cos(nl);
        double3 vl = new double3(
            3 * n * sl * r0.X + cl * v0.X + 2 * sl * v0.Y,
            6 * n * (cl - 1) * r0.X - 2 * sl * v0.X + (4 * cl - 3) * v0.Y,
            -n * sl * r0.Z + cl * v0.Z);
        doubleQuat turn = doubleQuat.CreateFromAxisAngle(double3.UnitZ, nl);
        return (-vl).Transform(turn).Transform(DockJets.Lvlh(t));
    }

    /// <summary>Clohessy-Wiltshire: the velocity change (CCI) to make 'lead' s from now so as to be at 'aim' 'tof' s from
    /// now: our relative state is carried to the burn by the same equations, the frame turned with the orbit.</summary>
    private static double3 CwDepartureDvAt(Vehicle c, Vehicle t, double3 aim, double tof, double lead)
    {
        var (r0, v0, n) = Rel(c, t);
        double nl = n * lead, sl = Math.Sin(nl), cl = Math.Cos(nl);
        double3 rl = new double3(
            (4 - 3 * cl) * r0.X + sl / n * v0.X + 2 * (1 - cl) / n * v0.Y,
            6 * (sl - nl) * r0.X + r0.Y + 2 * (cl - 1) / n * v0.X + (4 * sl - 3 * nl) / n * v0.Y,
            cl * r0.Z + sl / n * v0.Z);
        double3 vl = new double3(
            3 * n * sl * r0.X + cl * v0.X + 2 * sl * v0.Y,
            6 * n * (cl - 1) * r0.X - 2 * sl * v0.X + (4 * cl - 3) * v0.Y,
            -n * sl * r0.Z + cl * v0.Z);
        double tt = Math.Max(tof - lead, 60), nt = n * tt, sn = Math.Sin(nt), cs = Math.Cos(nt);
        double3 rr = new double3((4 - 3 * cs) * rl.X, 6 * (sn - nt) * rl.X + rl.Y, cs * rl.Z);
        double3 b = aim - rr;
        double a11 = sn / n, a12 = 2 * (1 - cs) / n, a21 = 2 * (cs - 1) / n, a22 = (4 * sn - 3 * nt) / n;
        double det = a11 * a22 - a12 * a21;
        // out of the plane: near half an orbit (or a whole one) the node cannot be moved there - b.Z n / sin blew up to
        // 45 and 86 m/s at 8 km for a 0.8 km plane offset (10-18 flight, ~20 t): no plane change in such a burn (short
        // transfers, nt < 90 deg, keep it: there sin is small but so is the time - skipping it looped closing burns, 10-20)
        double3 vNeed = new double3((b.X * a22 - a12 * b.Y) / det, (a11 * b.Y - a21 * b.X) / det, Math.Abs(sn) > 0.3 || (nt < 0.5 * Math.PI && Math.Abs(sn) > 1e-6) ? b.Z * n / sn : vl.Z);
        double3 dvL = vNeed - vl;                                        // in the orbital frame as it will be then
        doubleQuat turn = doubleQuat.CreateFromAxisAngle(double3.UnitZ, nl);
        return dvL.Transform(turn).Transform(DockJets.Lvlh(t));
    }

    /// <summary>Clohessy-Wiltshire: the velocity (CCI) we need now to be at 'aim' (target's orbital frame) in 'tof' s.</summary>
    private static double3 CwDepartVelocity(Vehicle c, Vehicle t, double3 aim, double tof)
    {
        var (r0, _, n) = Rel(c, t);
        tof = Math.Max(tof, 60);
        double nt = n * tof, sn = Math.Sin(nt), cs = Math.Cos(nt);
        // r(t) = Phi_rr r0 + Phi_rv v0
        double3 rr = new double3((4 - 3 * cs) * r0.X, 6 * (sn - nt) * r0.X + r0.Y, cs * r0.Z);
        double3 b = aim - rr;
        // Phi_rv in x-y (z separate): [[s/n, 2(1-c)/n], [2(c-1)/n, (4s-3nt)/n]]
        double a11 = sn / n, a12 = 2 * (1 - cs) / n, a21 = 2 * (cs - 1) / n, a22 = (4 * sn - 3 * nt) / n;
        double det = a11 * a22 - a12 * a21;
        double vx = (b.X * a22 - a12 * b.Y) / det, vy = (a11 * b.Y - a21 * b.X) / det;
        double vz = Math.Abs(sn) > 1e-6 ? b.Z * n / sn : 0;
        double3 v0 = new double3(vx, vy, vz);
        // back to inertial: turning-frame velocity + w x r, into CCI, plus the target's velocity
        doubleQuat l = DockJets.Lvlh(t);
        double3 vIn = v0 + double3.Cross(new double3(0, 0, n), r0);
        return t.GetVelocityCci() + vIn.Transform(l);
    }

    /// <summary>Nose along 'dirCci', still (between burns).</summary>
    private static void Hold(Mission m, double3 dirCci)
    {
        if (Universe.GetSimulationSpeed() > 1.5) return;                  // on rails under warp: nothing fires
        Burn(m, dirCci, 0);
    }

    /// <summary>One control period of a burn: the velocity change asked ('dv' m/s along 'dirCci') from whatever mix of
    /// jets gives it best, the attitude only held still. Turning the nose along the burn first took ~3 min per burn
    /// (0.5 deg/s), the node went by, and the plane match crept 0.020 -> 0.013 deg in ten passes (10-15 test); the
    /// the old ship parts ship's side jets are its strongest anyway.</summary>
    /// <summary>Changes above this (m/s) go to the engines; the RCS only trims (it burns far more for the same push).</summary>
    public const double EngineDv = 3.0;

    /// <summary>Close range (Clohessy-Wiltshire) only within this distance (m) and below this change (m/s): 10-16, after a
    /// bad transfer it ran from 206 km and asked 151 m/s (74 t of propellant).</summary>
    public const double CwMaxM = 20_000, CwMaxDv = 10;

    /// <summary>Under this distance (m) the docking autopilot takes over (after the relative velocity is killed with the
    /// engines when over CloseKillDv m/s - the engines' floor gives ~0.7 m/s in a second).</summary>
    public const double CloseM = 3000, CloseKillDv = 1.0;

    /// <summary>An RCS trim is done under this (m/s): a few cm/s are below the jets' 5 ms minimum pulse (the mid-course
    /// hung 8 min "3.1 cm/s to go", 10-16), a few metres at the arrival that the docking takes out.</summary>
    public const double TrimDoneDv = 0.05;

    /// <summary>An engine burn: a KSA maneuver node at 'atSeconds' (game seconds) with this velocity change, flown by the
    /// Maneuver autopilot (turn, burn centred on the node, feathered end), then 'after'.</summary>
    private static void EngineBurn(Mission m, double atSeconds, KittenJeb.Core.Math.Vec3 dvCci, Phase after, string label, int cut = 0)
    {
        m.Cut = cut;
        m.ApAtStart = Apsides(m.Chaser).Ap;
        m.EngPlanned = dvCci.Length;
        m.EngVec = KsaBridge.D(dvCci);
        m.EngDv = double3.Zero;
        m.EngT = double.NaN;
        try { m.Jets.Release(); } catch { }
        try { m.Chaser.GetPhysicsStatesMutable().Props.RecomputeMassProperties(m.Chaser.Parts.SubstanceStores, m.Chaser.Parts.Moles.States); } catch { }
        m.NodeAt = atSeconds;
        m.After = after;
        m.NodeLabel = label;
        m.NodeEngaged = false;
        m.MassAtStart = m.Chaser.TotalMass;
        m.PropAtBurn = PropTransfer.LoxCh4(m.Chaser);
        m.EngRcs = false;
        m.Ph = Phase.Engine;
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"RDV '{m.Chaser.Id}': {label}: {dvCci.Length:0.00} m/s with the engines in {KittenJeb.Util.Dur.Of((atSeconds - KsaBridge.Now))}"));
    }

    /// <summary>The passive ship makes it easy (user 10-16: it showed its heat shield to the active one, which then had
    /// to fly round it on RCS): nose radial out as before, rolled about it so its free port faces back along the
    /// orbit - where the active one comes in from (100 m behind). The active one then flies straight in. One turn on its
    /// own jets, then the jets off: the docking autopilot holds it from there (only in an emergency).</summary>
    private static void PassiveSmart(Mission m, double dist)
    {
        if (m.PassiveDone) return;
        Vehicle t = m.Target;
        double now = KsaBridge.Now;
        if (double.IsNaN(m.PassiveSince)) m.PassiveSince = now;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        DockingPort? port = null;
        try { foreach (DockingPort d in t.Parts.DockingPorts.Modules) if (!d.Docked && (d.Parent.FullPart.Template?.Id ?? "").EndsWith("_F", StringComparison.Ordinal)) port = d; } catch { }
        if (port == null) { m.PassiveDone = true; return; }
        // the port's outward normal in the body frame (the connector's X, away from the centre of mass)
        double3 nB = double3.UnitX.Transform(port.Connector.Asmb2VehicleAsmb);
        if (double3.Dot(nB, port.Connector.PositionVehicleAsmb - t.CenterOfMassAsmb) < 0) nB = -nB;
        nB = nB - double3.UnitX * double3.Dot(nB, double3.UnitX);
        if (nB.Length() < 0.3) { m.PassiveDone = true; Log.Info($"RDV '{t.Id}': passive port along the nose: no roll to choose"); return; }
        nB = double3.Normalize(nB);
        doubleQuat l = DockJets.Lvlh(t);
        double3 r = double3.UnitX.Transform(l), along = double3.UnitY.Transform(l);
        doubleQuat bodyF = DockJets.FromAxes(double3.UnitX, nB, double3.Cross(double3.UnitX, nB));
        // the port straight at the active ship, wherever it is: the passive's turn costs next to nothing, the active one's
        // path is the propellant - a straight line in is the cheapest (a fixed "behind along the orbit" turned it away from
        // an active one that came in ahead, 310 m behind its port, 10-22). The nose as near radial out as that allows.
        double3 toC = m.Chaser.GetPositionCci() - t.GetPositionCci();
        double3 face = toC.Length() > 1 ? double3.Normalize(toC) : LeadM < 0 ? along : -along;
        double3 nose = r - face * double3.Dot(r, face);
        if (nose.Length() < 0.2) nose = along - face * double3.Dot(along, face);
        nose = double3.Normalize(nose);
        doubleQuat cciF = DockJets.FromAxes(nose, face, double3.Cross(nose, face));
        doubleQuat want = bodyF.Inverse().Concatenate(cciF);
        doubleQuat bq = t.GetBody2Cci();
        double3 e = DockJets.RotationVector(bq, want);
        double3 hB = double3.Normalize(double3.Cross(t.GetPositionCci(), t.GetVelocityCci()));
        double3 wOrbit = hB * Math.Sqrt(t.Orbit.Parent.Mu / Math.Pow(t.GetPositionCci().Length(), 3));
        double offDeg = e.Length() * 180 / Math.PI;
        double rateRel = (t.BodyRates.Transform(bq) - wOrbit).Length() * 180 / Math.PI;
        if (m.JetsB == null)
        {
            if (offDeg < 3) { m.PassiveDone = true; Log.Info(string.Create(inv, $"RDV '{t.Id}': passive already faces the approach ({offDeg:0.0} deg)")); return; }
            m.JetsB = new DockJets(t);
            var (pe0, ap0) = Apsides(t);
            m.PassiveA0 = 0.5 * (pe0 + ap0);
            m.PassiveOff0 = offDeg;
            Log.Info(string.Create(inv, $"RDV '{t.Id}': passive turns its port to the approach: {offDeg:0} deg, active {dist:0} m away; its orbit {(pe0 - t.Orbit.Parent.MeanRadius) / 1000:0.000} x {(ap0 - t.Orbit.Parent.MeanRadius) / 1000:0.000} km"));
        }
        // far off it may not be in physics (its jets then do nothing): 30 s without a degree of progress ends it
        bool noEffect = now - m.PassiveSince > 30 && offDeg > m.PassiveOff0 - 1;
        if (offDeg < 0.5 && rateRel < 0.005 || now - m.PassiveSince > 300 || noEffect)
        {
            if (noEffect) Log.Info(string.Create(inv, $"RDV '{t.Id}': passive did not turn in 30 s ({offDeg:0.0} deg, {dist / 1000:0} km away: not in physics?) - left as it is"));
            var (pe1, ap1) = Apsides(t);
            double dA = 0.5 * (pe1 + ap1) - m.PassiveA0;
            Log.Info(string.Create(inv, $"RDV '{t.Id}': passive orbit after the turn {(pe1 - t.Orbit.Parent.MeanRadius) / 1000:0.000} x {(ap1 - t.Orbit.Parent.MeanRadius) / 1000:0.000} km (semi-major axis {dA:+0.0;-0.0} m: ~{Math.Abs(dA) * Math.Sqrt(t.Orbit.Parent.Mu / Math.Pow(m.PassiveA0, 3)) / 2 * 100:0} cm/s along the track)"));
            m.JetsB.Pulse = new double[m.JetsB.Jets.Count]; m.JetsB.Fire();
            m.JetsB.Release();
            m.PassiveDone = true;
            Log.Info(string.Create(inv, $"RDV '{t.Id}': passive {(offDeg < 0.5 ? "faces the approach" : "turn timed out")}: {offDeg:0.00} deg, {rateRel:0.0000} deg/s against its orbital frame; jets off"));
            return;
        }
        if (now - m.PassivePlan < DockJets.Period) return;
        double hz = DockJets.Horizon(now - m.PassivePlan);                 // under warp one plan spans the frame (as Burn)
        m.PassivePlan = now;
        m.JetsB.TakeControl(now);
        DockJets.Solve(m.JetsB, null, double3.Zero, 4.0, m.JetsB.RateChange(e, wOrbit.Transform(bq.Inverse()), 2.0), double3.Zero, hz);   // 2 deg/s: clean with the aft-pushing jets (10-20)
        m.JetsB.Fire(hz);
    }

    /// <summary>Where the close leg stops (LVLH, from the target's centre of mass): 30 m out of the passive's free port
    /// plus our own port's lever, and 2 m towards the tails (noses radial out): the last correction along the hull is
    /// then towards the nose - the way the ship's RCS can push (none pushes towards the engines).</summary>
    private static double3 PortAimLvlh(Mission m, double outM = 30, double tailM = 2, bool log = false)
    {
        Vehicle c = m.Chaser, t = m.Target;
        doubleQuat bq = t.GetBody2Cci();
        double3 aim = double3.Zero, n = double3.Zero;
        try
        {
            foreach (DockingPort d in t.Parts.DockingPorts.Modules)
            {
                if (d.Docked || !(d.Parent.FullPart.Template?.Id ?? "").EndsWith("_F", StringComparison.Ordinal)) continue;
                double3 off = d.Connector.PositionVehicleAsmb - t.CenterOfMassAsmb;
                double3 nb = double3.UnitX.Transform(d.Connector.Asmb2VehicleAsmb);
                if (double3.Dot(nb, off) < 0) nb = -nb;
                aim = off.Transform(bq);
                n = double3.Normalize(nb.Transform(bq));
            }
        }
        catch { }
        if (n.Length() < 0.5) n = -double3.UnitY.Transform(DockJets.Lvlh(t));        // no port found: behind it
        double lever = 5;
        try
        {
            foreach (DockingPort d in c.Parts.DockingPorts.Modules)
                if (!d.Docked && Modules.DockingModule.IsActiveHardware(d.Parent.FullPart.Template?.Id ?? ""))
                    lever = (d.Connector.PositionVehicleAsmb - c.CenterOfMassAsmb).Length();
        }
        catch { }
        double3 tail = -double3.UnitX.Transform(bq);
        aim += n * (outM + lever) + tail * tailM;
        // LVLH components by explicit dot products on the same axes HoldAt uses (the quaternion inverse put the hold
        // point 166 m to the side of the port instead of in front of it, 10-17)
        double3 rt = t.GetPositionCci(), vt = t.GetVelocityCci();
        double3 ex = double3.Normalize(rt), ez = double3.Normalize(double3.Cross(rt, vt)), ey = double3.Cross(ez, ex);
        double3 l = new double3(double3.Dot(aim, ex), double3.Dot(aim, ey), double3.Dot(aim, ez));
        if (log) Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RDV '{c.Id}': hold point {outM:0} m out of the passive's port: LVLH {l.X:0.0} {l.Y:0.0} {l.Z:0.0} (radial, along, normal)"));
        return l;
    }

    // ---- the classic autopilot2's rendezvous autopilot (the classic autopilotModuleRendezvousAutopilot.Drive), on our engine executor --------------
    // Every decision is one engine burn (our EngineBurn: turn, burn, the last ~0.7 m/s on the RCS), coasting with time
    // warp in between; in the classic autopilot's order: done / match velocities now / close: match at the closest approach if it comes
    // soon and close, else a closing burn (intercept in distance / closing speed) / intercept course: match at the
    // closest approach / far: Hohmann. Distances are to the hold point MjHoldM in front of the passive's port (the classic autopilot:
    // the target, its "desired distance" 100 m); the classic autopilot's Radius/25 and SMA/25 are Kerbin-sized - here fixed km.

    /// <summary>The hold point (m out of the passive's port) the rendezvous ends at; the docking autopilot from there.</summary>
    public const double MjHoldM = 150;
    /// <summary>Within this of the hold point it is there (m); slower than MjDoneV (m/s) it is done.</summary>
    public const double MjNearM = 60, MjDoneV = 0.3, MjDockFromM = 400;
    /// <summary>Close range (m), the closing speed (m/s): the classic autopilot's distance/100 s, capped (fuel: a full ship).</summary>
    // close range up to 50 km (a direct launch reaches orbit a few km off, at the target's altitude, where a Hohmann
    // has nothing to do); the passive turns within PassiveTurnM
    public const double MjCloseM = 50_000, MjMinClose = 0.5, MjMaxClose = 3.0, PassiveTurnM = 10_000;
    /// <summary>A closest approach under this (m) is an intercept course; "soon" for the close-range match (s).</summary>
    public const double MjInterceptM = 10_000, MjSoonS = 150;
    /// <summary>Within this (m) of the target and slower than MjRcsMaxV (m/s, its orbital frame) the docking autopilot's
    /// RCS approach takes over.</summary>
    public const double MjRcsFromM = 1000, MjRcsMaxV = 5.0;   // over the 3 m/s of a closing burn (2 never handed over, 10-20)
    /// <summary>Lead for a burn planned now (s): the turn onto it (the classic autopilot places the node 15 s out; our ship turns).</summary>
    public const double MjLeadS = 60;

    private static (double3 R, double3 V) Prop(double3 r, double3 v, double mu, double dt)
    {
        var (a, b) = OrbitMath.Propagate(KsaBridge.V(r), KsaBridge.V(v), mu, dt);
        return (KsaBridge.D(a), KsaBridge.D(b));
    }

    /// <summary>The hold point for a target state (its LVLH offset: the passive holds that frame).</summary>
    private static double3 HoldAt(double3 rt, double3 vt, double3 holdL)
    {
        double3 x = double3.Normalize(rt), z = double3.Normalize(double3.Cross(rt, vt)), y = double3.Cross(z, x);
        return rt + x * holdL.X + y * holdL.Y + z * holdL.Z;
    }

    /// <summary>The chaser's closest approach to the hold point within 'horizon' s (scan + refine): (s from now, m).</summary>
    private static (double T, double D) MjClosest(double3 rc, double3 vc, double3 rt, double3 vt, double mu, double3 holdL, double horizon)
    {
        double Dist(double sec) { var a = Prop(rc, vc, mu, sec); var b = Prop(rt, vt, mu, sec); return (a.R - HoldAt(b.R, b.V, holdL)).Length(); }
        int n = 300;
        double dt = horizon / n, bestT = 0, bestD = Dist(0);
        for (int i = 1; i <= n; i++) { double dd = Dist(i * dt); if (dd < bestD) { bestD = dd; bestT = i * dt; } }
        double lo = Math.Max(bestT - dt, 0), hi = Math.Min(bestT + dt, horizon);
        for (int k = 0; k < 40; k++)
        {
            double x1 = hi - 0.618034 * (hi - lo), x2 = lo + 0.618034 * (hi - lo);
            if (Dist(x1) < Dist(x2)) hi = x2; else lo = x1;
        }
        double tb = 0.5 * (lo + hi), db = Dist(tb);
        return db < bestD ? (tb, db) : (bestT, bestD);
    }

    private static void MjStep(Mission m, double distTarget)
    {
        Vehicle c = m.Chaser, t = m.Target;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double now = KsaBridge.Now, mu = c.Orbit.Parent.Mu;
        // on a phasing orbit (12-13): coast round it, then match velocities where it ends, beside the target
        if (m.PhasingUntil > 0)
        {
            double left = m.PhasingUntil - now;
            if (left > MjLeadS + 5)
            {
                m.Status = string.Create(inv, $"phasing orbit: beside the target in {KittenJeb.Util.Dur.Of(left)} ({distTarget / 1000:0} km now)");
                Warp(left - MjLeadS);
                return;
            }
            double at = m.PhasingUntil;
            m.PhasingUntil = 0;
            Log.Info(string.Create(inv, $"RDV '{c.Id}': end of the phasing orbit, {distTarget / 1000:0.0} km from the target: matching velocities"));
            MjMatchAt(m, Math.Max(at, now + MjLeadS), "end of the phasing orbit: match velocities");
            return;
        }
        // the hold point from the passive's attitude now (it holds its orbital frame from its turn on)
        m.HoldL = PortAimLvlh(m, MjHoldM, 0, log: !m.HasHoldL); m.HasHoldL = true;
        double3 rc = c.GetPositionCci(), vc = c.GetVelocityCci(), rt = t.GetPositionCci(), vt = t.GetVelocityCci();
        double d = (rc - HoldAt(rt, vt, m.HoldL)).Length();
        double rv = (vc - vt).Length();
        if (++m.MjSteps > 20) { Finish(m, Phase.Failed, "rendezvous: 20 burns and not there: stopped"); return; }
        double period = 2 * Math.PI * Math.Sqrt(Math.Pow(t.Orbit.SemiMajorAxis, 3) / mu);

        // 1-2. there: done (the docking autopilot) / there but moving: match velocities now
        // (or close to the target and still: the docking autopilot flies straight in from there - one more closing pair
        // of burns for the last 130 m only costs fuel and time)
        if (d < MjNearM && rv < MjDoneV || distTarget < MjDockFromM && rv < MjDoneV)
        {
            Log.Info(string.Create(inv, $"RDV '{c.Id}': rendezvous done: {d:0} m from the hold point ({distTarget:0} m from the target), {rv * 100:0} cm/s; docking"));
            m.Ph = Phase.Approach;
            return;
        }
        if (d < MjNearM) { MjMatchAt(m, now + MjLeadS, "match velocities"); return; }
        // close and nearly still against the target's orbital frame: the docking autopilot's RCS glide from here (user
        // 10-20, the classic autopilot's docking: no more engine burns near it - each one turned the whole ship for 1-3 m/s, ~2.5 t,
        // and minutes; the RCS approach costs ~1 t)
        double rvL = RelVelLvlh(c, t).Length();
        if (distTarget < MjRcsFromM && rvL < MjRcsMaxV)
        {
            Log.Info(string.Create(inv, $"RDV '{c.Id}': rendezvous done: {distTarget:0} m from the target, {rvL * 100:0} cm/s in its orbital frame; RCS approach and docking"));
            m.Ph = Phase.Approach;
            return;
        }

        var (ct, cd) = MjClosest(rc, vc, rt, vt, mu, m.HoldL, period);
        // 3. close: the closest approach soon and close - match there; else a closing burn
        bool sameOrbit = Math.Abs(c.Orbit.SemiMajorAxis - t.Orbit.SemiMajorAxis) < 15_000;
        // the Hohmann transfer's moment already gone: 27 km below, 70 km behind, it had passed seconds before and the
        // next one was 8 days away - "no Hohmann transfer found", the rendezvous failed (10-20 22:57). Within 200 km the
        // closing burns get there instead
        double t1 = double.NaN;
        bool closePath = distTarget < MjCloseM || sameOrbit && distTarget < 200_000;
        if (!closePath && cd >= MjInterceptM)
        {
            t1 = PlanBurn1(c, t);
            if (distTarget < 200_000 && (double.IsNaN(t1) || t1 > 2 * period))
            {
                if (!m.HohmannLate) Log.Info(string.Create(inv, $"RDV '{c.Id}': the Hohmann transfer is {(double.IsNaN(t1) ? "days" : $"{KittenJeb.Util.Dur.Of(t1)}")} away: closing burns from {distTarget / 1000:0} km instead"));
                m.HohmannLate = true;
                closePath = true;
            }
        }
        if (closePath)
        {
            // on course for the hold point (the classic autopilot: within 150 s - its closing burns take distance/100 = 100 s; ours are
            // capped at MjMaxClose for the fuel, so the coast is longer): coast to it and match there
            if (cd < Math.Max(MjNearM, 0.02 * d) && ct < Math.Max(MjSoonS, d / MjMinClose))   // 2 % of the way: from 8 km it re-burned every minute for a 60 m miss (10-20)
            { MjMatchAt(m, now + Math.Max(ct, MjLeadS), "match velocities at the closest approach"); return; }
            double speed = Math.Clamp(d / 100, MjMinClose, MjMaxClose);
            // at most 0.3 orbit: the 10-18 flight's 45 min from 8 km was half an orbit, where the plane term is singular
            double closeT = Math.Min(d / speed, 0.3 * period);
            speed = d / closeT;
            // the intercept in closeT (the classic autopilot's DeltaVToInterceptAtTime): close in, the relative-motion (Clohessy-
            // Wiltshire) form - Lambert has no solution for a few hundred metres along the orbit (10-17)
            double3 dv = CwDepartureDvAt(c, t, m.HoldL, MjLeadS + closeT, MjLeadS);
            Log.Info(string.Create(inv, $"RDV '{c.Id}': {d:0} m from the hold point: closing at {speed:0.0} m/s ({KittenJeb.Util.Dur.Of(closeT)}), {dv.Length():0.00} m/s"));
            EngineBurn(m, now + MjLeadS, KsaBridge.V(dv), Phase.Mj, "closing burn");
            return;
        }
        // 4. intercept course: match velocities at the closest approach
        if (cd < MjInterceptM) { MjMatchAt(m, now + Math.Max(ct, MjLeadS), string.Create(inv, $"match velocities at the closest approach ({cd:0} m)")); return; }
        // 5. coplanar (the plane phase made it): the Hohmann transfer to the hold point
        if (double.IsNaN(t1)) t1 = PlanBurn1(c, t);
        if (double.IsNaN(t1) && sameOrbit && PhasingOrbit(m, rc, vc, rt, vt, mu)) return;
        if (double.IsNaN(t1)) { Finish(m, Phase.Failed, "no Hohmann transfer found"); return; }
        var (r1, v1h) = OrbitMath.Propagate(KsaBridge.V(rc), KsaBridge.V(vc), mu, t1);
        EngineBurn(m, now + t1, OrbitMath.SetOppositeApsisDv(r1, v1h, mu, t.Orbit.SemiMajorAxis), Phase.Mj, "Hohmann transfer", 1);
    }

    /// <summary>The phasing orbit stays within this (km) of the target's orbit, and above this altitude (km).</summary>
    public const double PhasingMaxKm = 60, PhasingFloorKm = 180;

    /// <summary>Same orbit as the target but far along it (12-13: the HLS reached orbit 1193 km from the depot, "no Hohmann
    /// transfer found", the rendezvous gave up): what real ships do - a phasing orbit. A burn along the velocity to an orbit
    /// whose period makes the chaser, after N turns, end where the target then is (lower to catch up a target ahead, higher
    /// to let one behind come); the fewest turns that keep the orbit within PhasingMaxKm and above PhasingFloorKm. At its
    /// end (back at the burn's height, beside the target) velocities are matched, and the closing burns take over.</summary>
    private static bool PhasingOrbit(Mission m, double3 rc, double3 vc, double3 rt, double3 vt, double mu)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double now = KsaBridge.Now;
        double at = now + MjLeadS;
        var (r0, v0) = Prop(rc, vc, mu, MjLeadS);
        var (r1, v1) = Prop(rt, vt, mu, MjLeadS);
        double3 h = double3.Normalize(double3.Cross(r1, v1));
        double theta = Math.Atan2(double3.Dot(double3.Cross(r0, r1), h), double3.Dot(r0, r1));   // target ahead (rad)
        // the hold point, not the target itself: it ends MjHoldM short of it
        double at_ = t_SemiMajor(m.Target);
        double nt = Math.Sqrt(mu / Math.Pow(at_, 3));
        double R0 = r0.Length(), body = m.Chaser.Orbit.Parent.MeanRadius;
        for (int n = 1; n <= 40; n++)
        {
            double T = (2 * Math.PI * n - theta) / nt;              // the target ends where the chaser does after n turns
            double p1 = T / n;
            double a1 = Math.Pow(mu * Math.Pow(p1 / (2 * Math.PI), 2), 1.0 / 3);
            double other = 2 * a1 - R0;                              // the phasing orbit's other apsis
            if (Math.Abs(other - R0) > PhasingMaxKm * 1000 || other - body < PhasingFloorKm * 1000) continue;
            double vWant = Math.Sqrt(mu * (2 / R0 - 1 / a1));
            double3 dv = double3.Normalize(v0) * (vWant - v0.Length());
            m.PhasingUntil = at + T;
            Log.Info(string.Create(inv, $"RDV '{m.Chaser.Id}': same orbit, target {theta * 180 / Math.PI:+0.00;-0.00} deg ({theta * R0 / 1000:+0;-0} km) along it: phasing orbit {n} turn(s) with the other apsis at {(other - body) / 1000:0.0} km, {dv.Length():0.0} m/s now, beside it in {KittenJeb.Util.Dur.Of(T)}"));
            EngineBurn(m, at, KsaBridge.V(dv), Phase.Mj, "phasing orbit");
            return true;
        }
        Log.Warn(string.Create(inv, $"RDV '{m.Chaser.Id}': same orbit, target {theta * R0 / 1000:+0;-0} km along it: no phasing orbit within {PhasingMaxKm:0} km in 40 turns"));
        return false;
    }

    private static double t_SemiMajor(Vehicle t) => t.Orbit.SemiMajorAxis;

    /// <summary>A burn at 'at' (game s) to the target's velocity there (the classic autopilot's DeltaVToMatchVelocities).</summary>
    private static void MjMatchAt(Mission m, double at, string label)
    {
        Vehicle c = m.Chaser, t = m.Target;
        double now = KsaBridge.Now, mu = c.Orbit.Parent.Mu;
        var (_, vcT) = Prop(c.GetPositionCci(), c.GetVelocityCci(), mu, at - now);
        var (_, vtT) = Prop(t.GetPositionCci(), t.GetVelocityCci(), mu, at - now);
        EngineBurn(m, at, KsaBridge.V(vtT - vcT), Phase.Mj, label);
    }

    /// <summary>Game seconds before a burn to turn the push axis onto it (at most 180 deg at MaxRate + settling).</summary>
    public const double TurnLeadS = 300;

    /// <summary>Waiting for a burn 'inS' s away along 'dirCci': time warp until TurnLeadS before it, then turn the push
    /// axis onto the burn at the burn warp. True while still warping (nothing else to do this frame).</summary>
    private static bool Lead(Mission m, double inS, double3 dirCci)
    {
        // the turn's time from the angle (a flat 300 s held x1 for 5 min before a 7 s brake, 10-16)
        double3 axCci = BestAxis(m).Transform(m.Chaser.GetBody2Cci());
        double offDeg = Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(axCci), double3.Normalize(dirCci)), -1, 1)) * 180 / Math.PI;
        double lead = Math.Clamp(offDeg / BurnTurnRateDeg * 2 + 60, 60, TurnLeadS);
        // already on it (the pilot, 10-20: 60 s at x1-x2 with the nose 0.0 deg off): warp on to 10 s before the burn
        if (offDeg < 1 && inS > 15) lead = 10;
        if (inS > lead + 5) { Warp(inS - lead); return true; }
        Orient(m, dirCci);
        m.Status += string.Create(System.Globalization.CultureInfo.InvariantCulture, $" (turning onto the burn, {inS:0} s)");
        return false;
    }

    public const double BurnTurnRateDeg = 2.0;

    /// <summary>An engine burn hands over to the RCS when what is left takes less than this at the engines' floor (s).</summary>
    public const double EngineTailS = 1.0;
    /// <summary>A burn smaller than this (m/s) is pushed on the jets in whatever attitude the ship has: no turn.</summary>
    public const double RcsOnlyMs = 2.0;

    /// <summary>Turn the main engines' thrust axis (the control X axis) onto 'dirCci' with our jets, no push; returns the
    /// angle still off (deg).</summary>
    private static double PointThrust(Mission m, double3 dirCci)
    {
        Vehicle c = m.Chaser;
        double3 thrustCci = KsaBridge.D(KsaBridge.ThrustAxis(c));
        double off = Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(thrustCci), double3.Normalize(dirCci)), -1, 1));
        double now = KsaBridge.Now;
        if (now - m.LastPlan >= DockJets.Period)
        {
            m.LastPlan = now;
            m.Jets.TakeControl(now, engineOff: false);          // the main engines are ours here, not off
            doubleQuat bq = c.GetBody2Cci();
            double3 axB = double3.Normalize(thrustCci.Transform(bq.Inverse()));
            double3 wantB = double3.Normalize(dirCci.Transform(bq.Inverse()));
            double3 rotAx = double3.Cross(axB, wantB);
            double3 e = rotAx.Length() > 1e-9 ? double3.Normalize(rotAx) * off : (off > 1 ? double3.Cross(axB, double3.UnitY).Length() > 0.1 ? double3.Normalize(double3.Cross(axB, double3.UnitY)) * off : double3.UnitZ * off : double3.Zero);
            // the engine burn's turn at up to 2 deg/s (the docking's 0.5 made a 174 deg turn 6 min at x1, 10-16), still
            // limited by the braking law on the weakest group
            DockJets.Solve(m.Jets, null, double3.Zero, 0.3, m.Jets.RateChange(e, default, BurnTurnRateDeg, axisAlpha: true), double3.Zero);
            m.Jets.Fire();
        }
        return off * 180 / Math.PI;
    }

    /// <summary>Turn the push axis (BestAxis) onto 'dirCci', no push: before an RCS burn, during the coast to it (a brake
    /// that fell on the ship's weak side stalled at 0.3 mm/s2, 10-16).</summary>
    private static void Orient(Mission m, double3 dirCci)
    {
        // user 11-06: "no me dejaba subir y bajar el warp": it set x1 every frame for up to 5 min of turn. Now the pilot's, up to x10
        WarpPilot.Apply(BurnWarp, BurnWarp);
        double now = KsaBridge.Now;
        if (now - m.LastPlan < DockJets.Period) return;
        double hz = DockJets.Horizon(now - m.LastPlan);
        m.LastPlan = now;
        Vehicle c = m.Chaser;
        m.Jets.TakeControl(now);
        double3 axB = BestAxis(m);
        doubleQuat bq = c.GetBody2Cci();
        double3 wantB = double3.Normalize(dirCci.Transform(bq.Inverse()));
        double3 rotAx = double3.Cross(axB, wantB);
        double off = Math.Acos(Math.Clamp(double3.Dot(axB, wantB), -1, 1));
        double3 e = rotAx.Length() > 1e-9 ? double3.Normalize(rotAx) * off : (off > 1 ? double3.UnitY * off : double3.Zero);
        DockJets.Solve(m.Jets, null, double3.Zero, 0.3, m.Jets.RateChange(e, default, BurnTurnRateDeg, axisAlpha: true), double3.Zero, hz);
        m.Jets.Fire(hz);
    }

    /// <summary>The body axis (of the six) along which the jets push hardest without turning the ship (KSA's exact
    /// model, the solver with the turn rows weighted). A full the old ship parts ship pushes ~3x more sideways (Up/Down) than forward.</summary>
    private static double3 BestAxis(Mission m)
    {
        if (m.HasBurnAxis) return m.BurnAxisBody;
        m.Jets.TakeControl(KsaBridge.Now);
        doubleQuat b = m.Chaser.GetBody2Cci();
        double3[] axes = { double3.UnitX, -double3.UnitX, double3.UnitY, -double3.UnitY, double3.UnitZ, -double3.UnitZ };
        double best = -1;
        foreach (double3 ax in axes)
        {
            double3 d = ax.Transform(b);
            var saved = m.Jets.Pulse;
            DockJets.Solve(m.Jets, null, d * 10, 1.0, double3.Zero, double3.Zero, DockJets.Period, 36);
            double a = double3.Dot(m.Jets.Effect(m.Jets.Pulse).Dv, d) / DockJets.Period;
            m.Jets.Pulse = saved;
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RDV '{m.Chaser.Id}': push axis body {ax.X:0} {ax.Y:0} {ax.Z:0}: {a * 1000:0.0} mm/s2"));
            m.AxisAccel[Array.IndexOf(axes, ax)] = Math.Max(a, 1e-4);
            if (a > best) { best = a; m.BurnAxisBody = ax; }
        }
        m.HasBurnAxis = true;
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RDV '{m.Chaser.Id}': burns along body {m.BurnAxisBody.X:0} {m.BurnAxisBody.Y:0} {m.BurnAxisBody.Z:0} ({best * 1000:0.0} mm/s2)"));
        return m.BurnAxisBody;
    }

    /// <summary>Time warp while the RCS burns: x10. Measured 10-16 (BURN lines): x4-x10 gave the full 60 mm/s2 of the
    /// clean mix, x30 26, x120 15 (KSA's long steps cut the pulses) - more is taken back down to x10.</summary>
    public static double BurnWarp => Math.Clamp(Math.Round(Config.Current.Starship.RdvRcsWarp), 1, 10);

    /// <summary>What the jets give along a CCI direction (m/s2), from the six axis pushes: each body component needs its
    /// own axis, so a weak one (-X, ~2 mm/s2: no jet pushes towards the engines) drags the whole push down.</summary>
    private static double PushAlong(Mission m, double3 dirCci)
    {
        BestAxis(m);
        double3 d = double3.Normalize(dirCci.Transform(m.Chaser.GetBody2Cci().Inverse()));
        double t = Math.Abs(d.X) / m.AxisAccel[d.X >= 0 ? 0 : 1] + Math.Abs(d.Y) / m.AxisAccel[d.Y >= 0 ? 2 : 3] + Math.Abs(d.Z) / m.AxisAccel[d.Z >= 0 ? 4 : 5];
        return t > 0 ? 1 / t : 0;
    }

    private static void Burn(Mission m, double3 dirCci, double dv, double warp = double.NaN, bool allowTurn = true)
    {
        if (double.IsNaN(warp)) warp = BurnWarp;
        // a push on the weak side: the strong axis turned onto it first (10-16: a brake stalled at 32 cm/s on 5 mm/s2,
        // a departure at x10 pushed the wrong way); pushes worth over 5 cm/s only, then on to within 5 deg
        double best = m.AxisAccel.Max();
        double push = PushAlong(m, dirCci);
        double3 strong = BestAxis(m).Transform(m.Chaser.GetBody2Cci());
        double offS = Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(strong), double3.Normalize(dirCci)), -1, 1)) * 180 / Math.PI;
        // (both: a 1 deg sliver on -X alone read "weak" and it turned forever without pushing, 10-16)
        if (allowTurn && dv > 0.05 && (push < 0.5 * best && offS > 20 || m.BrakeTurning && offS > 5))
        {
            if (!m.BrakeTurning) Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"RDV '{m.Chaser.Id}': {m.Ph}: {dv * 100:0} cm/s on the weak side ({push * 1000:0} of {best * 1000:0} mm/s2): turning the strong axis onto it ({offS:0} deg)"));
            m.BrakeTurning = true;
            Orient(m, dirCci);
            m.BurnT0 = double.NaN; m.StallSince = double.NaN;
            m.Status += string.Create(System.Globalization.CultureInfo.InvariantCulture, $" (turning onto the push, {offS:0} deg)");
            return;
        }
        m.BrakeTurning = false;
        WarpPilot.Apply(warp, warp);                 // the pilot may go lower (11-06); the plans span whatever frame it is
        double now = KsaBridge.Now;
        if (now - m.LastPlan < DockJets.Period) return;
        // under time warp one plan per frame covers a longer game time than DockJets.Period (x10: ~0.16 s): the plan's
        // pulses span that interval (with 0.1 s plans fired every 0.16 s the ship got a tenth of the asked push)
        double gap = now - m.LastPlan;
        double horizon = m.LastPlan > 0 && gap <= 1.0 ? Math.Max(gap, DockJets.Period) : DockJets.Period;     // a new burn: one period
        m.LastPlan = now;
        Vehicle c = m.Chaser;
        m.Jets.TakeControl(now);
        // RCS trims push straight away with whatever jets give it, the attitude held still - as the docking does (turning a
        // push axis onto the trim first held a 0.5 m/s trim to ~1 cm/s per 5 s, 10-16)
        double3 dw = m.Jets.RateChange(double3.Zero);
        bool lined = true;
        double ask = lined ? Math.Min(dv, 1.5 * Accel(m, dirCci) * horizon) : 0;
        DockJets.Solve(m.Jets, null, dirCci * ask, 1.0, dw, double3.Zero, horizon);
        m.Jets.Fire(horizon);
        if (lined && dv > 0) Monitor(m, dirCci, dv); else m.BurnT0 = double.NaN;
    }

    /// <summary>What the burn really gives (velocity change minus gravity, along the burn), logged every 5 s with what
    /// was asked, the pulse time, the groups with propellant and the turn rate. A burn that stops working (10-16: burn 1
    /// stalled at an apoapsis of 282 of 300 km with no message) stops the mission and says so.</summary>
    private static void Monitor(Mission m, double3 dirCci, double dv)
    {
        Vehicle c = m.Chaser;
        double now = KsaBridge.Now;
        if (double.IsNaN(m.BurnT0) || now - m.BurnT0 > 5) { m.BurnT0 = now; m.BurnV0 = c.GetVelocityCci(); m.BurnR0 = c.GetPositionCci(); m.StallSince = double.NaN; return; }
        double dt = now - m.BurnT0;
        if (dt < 2) return;
        double mu = c.Orbit.Parent.Mu;
        // gravity averaged over the window: at its end alone it was off by g n dt / 2 along the track (up to 26 mm/s2
        // against the burn, as big as the push: the "stalls" of 10-16)
        double3 r = c.GetPositionCci();
        double3 g = 0.5 * (-r * (mu / Math.Pow(r.Length(), 3)) - m.BurnR0 * (mu / Math.Pow(m.BurnR0.Length(), 3)));
        double a = double3.Dot((c.GetVelocityCci() - m.BurnV0) / dt - g, dirCci);
        m.BurnT0 = now; m.BurnV0 = c.GetVelocityCci(); m.BurnR0 = r;
        double clean = Accel(m, dirCci);
        if (a > 0.001) m.MeasAccel = a;
        double pulse = 0; foreach (double p in m.Jets.Pulse) pulse += p;
        int fed = 0, groups = 0;
        try
        {
            // KSA 6067: propellant availability is per Rocket (RocketState), not per core
            ModuleStateful<Rocket, RocketState, EmptyStruct, EmptyStruct>.TryGetFrom(c.Parts.States, out var rs);
            var cs = rs.States;
            foreach (var j in m.Jets.Jets)
            {
                groups++;
                bool ok = true;
                foreach (Rocket rk in j.Module.Rockets) if (rk.StatesIdx < 0 || rk.StatesIdx >= cs.Length || !cs[rk.StatesIdx].IsPropellantAvailable) ok = false;
                if (ok) fed++;
            }
        }
        catch { }
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - m.BurnDiagAt > 5)
        {
            m.BurnDiagAt = wall;
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"RDV '{c.Id}': BURN {m.Ph}: asked {dv:0.000} m/s, measured {a * 1000:0.0} mm/s2 along it (clean mix {clean * 1000:0.0}), pulses {pulse:0.000} s/plan, groups fed {fed}/{groups}, turning {c.BodyRates.Length() * 57.2958:0.000} deg/s, warp x{Universe.GetSimulationSpeed():0}, mass {c.TotalMass / 1000:0} t"));
        }
        // asked for at least 5 cm/s but getting under 2 mm/s2 for 60 s of game time: stalled
        bool stalled = dv > 0.05 && a < 0.002;
        if (!stalled) m.StallSince = double.NaN;
        else if (double.IsNaN(m.StallSince)) m.StallSince = now;
        else if (now - m.StallSince > 60) Finish(m, Phase.Failed, string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"BURN STALLED in {m.Ph}: {a * 1000:0.0} mm/s2 measured, {fed}/{groups} groups fed, pulses {pulse:0.000} s"));
    }

    /// <summary>The acceleration (m/s2) the chaser really gets along a direction without turning (for burn timing).</summary>
    /// <summary>What the chaser gets along a burn (m/s2): the last measured burn (Monitor), else a third of all its groups
    /// pushing that way together. The solver's own "clean mix" estimate was far too low for a heavy ship (10 for 60 mm/s2
    /// measured): asking that little stalled the burn. Each plan asks 1.5x it, so it climbs to what the jets really give.</summary>
    private static double Accel(Mission m, double3 dirCci)
    {
        if (m.Jets.Jets.Count == 0) m.Jets.TakeControl(KsaBridge.Now);
        // never under a third of all groups together: a low reading made the next ask lower and it spiralled down
        double guess = 0.33 * m.Jets.AccelAlong(dirCci);
        return Math.Max(Math.Max(m.MeasAccel, guess), 0.005);
    }
}
