using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS standing on the Moon in time warp, as the tower on the pad (user 11-03: days in seconds). Measured 10:52 at x14400: 98 % of
/// the frame in KSA's full physics, 4 fps, with the ship alone. KSA's cheap path needs Landed on rails, nothing commanded and
/// one vehicle in the bubble; our legs and the flight computer keep it awake, and the cage and a kitten make it three.
/// While warping with nothing happening they are all parked: fixed to the ground analytically, one by one through the cheap
/// path. Back to physics at x1, or as soon as an engine fires, something animates, or anyone moves.
///
/// 11-03 11:22 the ship was destroyed: parked with the cage going down, full physics went on with the legs skipped (they are skipped
/// while parked), so it FELL: 3.3 m in 3 s, at the Moon's gravity, onto its hull. Now a watchdog: still in full physics a moment after
/// parking, or the ship losing height, ends the parking at once and the legs take it again; with company it stays off after that.
/// </summary>
internal static partial class HlsPark
{
    private sealed class Mark { public bool On, Unit; public double Radar; }   // Radar: a ship's own height when it was parked

    private const double SettleSeconds = 1.5, MaxDrop = 0.25;

    private static readonly ConditionalWeakTable<Vehicle, Mark> Marks = new();
    private static double _lastCheck, _parkedAtWall, _retryAt;
    private static volatile bool _anyOn;
    private static volatile string? _failure;
    private static volatile Vehicle? _failed;       // the ship _failure is about
    private static bool _companyBlocked, _stepLogged;
    private static int _companyTries;
    private const int MaxCompanyTries = 4;
    private static FieldInfo? _states;
    private static double _cheapAt = double.NegativeInfinity;
    /// <summary>Why the last step was full physics (StarAntRail's guard says it in the log).</summary>
    public static volatile string LastFullReason = "";

    /// <summary>The bubble was stepped the cheap way (everything parked, or one vehicle alone) within this many real seconds.</summary>
    public static bool CheapRecently(double seconds) => Environment.TickCount64 / 1000.0 - _cheapAt < seconds;

    private static bool Full(string why)
    {
        LastFullReason = why;
        return true;
    }
    private static MethodInfo? _single, _setStepTime;
    private static double _saidAwake = double.NegativeInfinity;

    public static bool IsParked(Vehicle v) => (_anyOn || _units > 0) && Marks.TryGetValue(v, out var m) && m.On;

    // ------------------------------------------------------------------ StarAnts: fixed at the height they stand at for as long as the warp lasts (user 11-05:
    // without their springs they fell onto the hull and stayed there). No ship needed, any number of them. With everything in the bubble parked, the cheap path: warp costs nothing.
    private static int _units;
    private static double _unitsAt, _unitCheck;
    // how long the full steps go on after a unit is parked: a StarAnt needs them. A robot or its crate does not: on rails already when marked (12-23: its 0.1 s
    // of full steps was one frame of 12 game hours at x2592000 - the game stood still for 87 s each time a robot came out of its crate)
    private static double _unitsFor = 0.4;
    // the present run of full physics with the ship parked: when it began, its last step
    private static double _fullSince, _fullLast = double.NegativeInfinity;

    /// <summary>A robot made on rails under warp (out of its crate): marked at the next look, not up to a quarter second later.</summary>
    public static void LookNow() => _unitCheck = 0;

    /// <summary>The robots go back to physics (warp at x10 or less): the ships with them, at once and in order, not failed by the watchdog.</summary>
    public static void ReleaseShips()
    {
        if (!_anyOn || Universe.CurrentSystem == null) return;
        foreach (Vehicle hls in Universe.CurrentSystem.All.OfType<Vehicle>())
            if (hls is not KittenEva && OnLegs(hls) && IsParked(hls)) SetAll(hls, false);
    }

    private static bool _warpUnits;

    /// <summary>A crate taken by a team: out of the parking at once.</summary>
    public static void Unpark(Vehicle v)
    {
        if (StarAntRail.Wanted) return;   // on rails it is moved there, parked
        if (Marks.TryGetValue(v, out var m) && m.On) Set(v, false);
    }

    /// <summary>This one has something to do: not parked for the warp any more.</summary>
    public static void ReleaseUnit(Vehicle v)
    {
        if (StarAntRail.Wanted) return;
        if (!Marks.TryGetValue(v, out var m) || !m.Unit) return;
        m.Unit = false;
        Set(v, false);
        _units = Math.Max(0, _units - 1);
    }

    private static void UpdateUnits(double speed, double wall)
    {
        NoteStanding(wall);
        if (speed > 1.5)
        {
            if (wall - _unitCheck < 0.25) return;
            _unitCheck = wall;
            _warpUnits = true;
            LookWhoRests(speed);
            bool rail = StarAntRail.Wanted;
            foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            {
                if (k.IsDisposed) continue;
                // a frozen Optimus's crate, once on rails: a unit too
                if (OptimusCrate.Is(k) && Optimus.Frozen)
                {
                    if (!k.Situation.IsOnRails()) continue;
                    var cm = Marks.GetOrCreateValue(k);
                    if (cm.On) continue;
                    cm.On = cm.Unit = true;
                    _units++;
                    continue;
                }
                if (k is KittenEva ke)
                {
                    if (!Optimus.Is(ke) || Program.ControlledVehicle == ke) { RestUnit(ke); continue; }
                    // a frozen Optimus (11-11): once KSA has it on rails, a unit like a parked StarAnt (everything parked: the cheap path)
                    if (!Optimus.Is(ke) || !Optimus.FrozenNow(ke) || !k.Situation.IsOnRails()) continue;
                    var om = Marks.GetOrCreateValue(k);
                    if (om.On) continue;
                    om.On = om.Unit = true;
                    _units++;
                    continue;
                }
                if (rail && (StarAnt.Is(k) || CargoLift.IsCrate(k)))
                {
                    // StarAntRail: every one parked, those with somewhere to be moved on rails by their own logic
                    if (!k.Situation.IsOnRails()) continue;            // NoCoastPrefix has KSA park it at the end of this step
                    var rm = Marks.GetOrCreateValue(k);
                    if (rm.On) continue;
                    rm.On = rm.Unit = true;
                    _units++;
                    _unitsAt = wall; _unitsFor = 0.4;
                    continue;
                }
                bool rover = Rover.RoverOps.Is(k);
                if (rover ? !Rover.RoverOps.Grounded(k) : !StarAnt.Is(k) || StarAntCarry.OfAnt(k) != null) continue;
                // on its way somewhere: it keeps driving under warp (StarAntRail.PhysicsCap holds the warp at x3, measured clean, 11-06); not parked
                if (rover ? Rover.RoverOps.Moving(k) : StarAnt.IsMoving(k))
                {
                    if (Marks.TryGetValue(k, out var bm) && bm.Unit) ReleaseUnit(k);
                    continue;
                }
                // parked by KSA first, where it stands on its springs: then nothing can drop it. With everything parked, the cheap path
                if (!k.Situation.IsOnRails()) { if (rover) Rover.RoverOps.ParkForWarp(k); else StarAnt.ParkForWarp(k); continue; }
                var m = Marks.GetOrCreateValue(k);
                if (m.On) continue;
                m.On = m.Unit = true;
                _units++;
                _unitsAt = wall; _unitsFor = 0.4;
            }
            return;
        }
        // who takes the controls gets off the rails, and everyone when the test asks them to drive
        if (Program.ControlledVehicle is Vehicle mine && mine.Situation.IsOnRails() && (StarAnt.Is(mine) || Rover.RoverOps.Is(mine) && Rover.RoverOps.Moving(mine))) mine.TakeOffRails();
        if (StarAnt.TestAhead != 0)
            foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
                if (k.Situation.IsOnRails() && StarAnt.Is(k)) k.TakeOffRails();
        if (!_warpUnits) return;
        _resting = NoOne;
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (Marks.TryGetValue(k, out var m) && m.Unit)
            {
                m.Unit = false;
                Set(k, false);
            }
        _units = 0;
        _warpUnits = false;
    }

    public static void Apply(Harmony h)
    {
        try
        {
            _states = AccessTools.Field(typeof(PhysicsBubble), "_vehicleStates");
            _setStepTime = AccessTools.PropertySetter(typeof(PhysicsBubble), nameof(PhysicsBubble.StepTime));
            _single = AccessTools.Method(typeof(PhysicsBubble), "ApplySingleVehicleMotion");
            var meet = AccessTools.Method(typeof(PhysicsBubble), "ComputeBubbleUnconstrainedTime");
            if (meet != null && AccessTools.Field(typeof(PhysicsBubble), "_vehicleStates") is { } mf) { _members = AccessTools.FieldRefAccess<PhysicsBubble, List<VehicleUpdateState>>(mf); h.Patch(meet, prefix: new HarmonyMethod(typeof(HlsPark), nameof(NoMeetPrefix))); }
            else Log.Warn("warp: two craft near each other will stop the game for a while (KSA's own names changed)");
            var step = AccessTools.Method(typeof(PhysicsBubble), nameof(PhysicsBubble.StepFrameTo));
            h.Patch(step, prefix: new HarmonyMethod(typeof(HlsPark), nameof(StepFramePrefix)));
            var pick = AccessTools.Method(typeof(Universe), nameof(Universe.GetJobSimStep));
            _worker = AccessTools.Field(typeof(Vehicle), "_threadWorkerUpdateState");
            _lastStep = AccessTools.Field(typeof(Universe), "_lastSimStep");
            if (pick != null && _worker != null && _lastStep != null) h.Patch(pick, prefix: new HarmonyMethod(typeof(HlsPark), nameof(PickStepPrefix)));
            else Log.Warn("HLS park: no guard on the length of a full step (Universe.GetJobSimStep or its fields not found)");
            var created = AccessTools.Method(typeof(SolarPanel), nameof(SolarPanel.OnFullPartCreated));
            h.Patch(created, postfix: new HarmonyMethod(typeof(HlsPark), nameof(SolarCreatedPostfix)));
            Log.Info($"HLS park: hooks on (states {_states != null}, single {_single != null}, step time {_setStepTime != null})");
        }
        catch (Exception ex) { Log.Error("HLS park: hooking failed", ex); }
    }

    /// <summary>
    /// KSA takes a panel as deployed by the FIRST animation of its part. On the HLS nose that is not the arrays': SUN 99 % and NO OUTPUT
    /// on the POWER page (user 11-03 10:51). The arrays' own clip.
    /// </summary>
    private static void SolarCreatedPostfix(SolarPanel __instance)
    {
        try
        {
            foreach (KeyframeAnimationModule a in __instance.Parent.FullPart.SubtreeModules.Get<KeyframeAnimationModule>())
                if ((a.TemplateId ?? "").EndsWith(HlsSolar.ModuleSuffix, StringComparison.Ordinal)) { __instance.KeyframeAnimationModule = a; return; }
        }
        catch (Exception ex) { Log.Debug($"HLS solar: {ex.Message}"); }
    }

    /// <summary>The legs' prefix while parked: this step IS full physics. Fine for a moment; the legs are off, so not for long.</summary>
    public static void NoteFullPhysics(Vehicle v)
    {
        if (Marks.TryGetValue(v, out var u) && u.Unit) return;   // kept still by the caller, full physics or not: nothing to give up
        // 12-23: counted from the start of THIS run of full steps. It was counted from the parking: once parked for 1.5 s, a single full step - a robot
        // coming out of its crate - gave the parking up, and the whole colony ran in full physics (some x600, whatever was asked) for 30 s
        double now = Environment.TickCount64 / 1000.0;
        if (now - _fullLast > 0.5) _fullSince = now;
        _fullLast = now;
        if (now - Math.Max(_fullSince, _parkedAtWall) > SettleSeconds) Fail(v, $"'{v.Id}' still in full physics after parking ({LastFullReason})");
    }

    private static void Fail(Vehicle v, string why)
    {
        if (Marks.TryGetValue(v, out var m)) m.On = false;
        if (_failure != null) return;
        _failed = v;
        _failure = why;
    }

    // the first steps in full physics: they are what makes a StarAnt Landed and asleep
    private static bool JustParked => _units > 0 && Environment.TickCount64 / 1000.0 - _unitsAt < _unitsFor && !StarAntRail.Engaged;

    /// <summary>The first vehicle of a bubble that keeps it from the cheap step, or null. A colony robot (or its crate) made on rails a moment ago is
    /// as good as parked: its mark comes at the next look.</summary>
    private static string? NotParked(IList list)
    {
        foreach (object o in list)
        {
            if (o is VehicleUpdateState vs && vs.ReadOnlyVehicle is Vehicle v
                && (IsParked(v) || vs.GetReadOnlyProps().Situation.IsOnRails() && (Tower.IsParked(v) || GroundCrew.GroundHold.Is(v) || Rests(v) || Optimus.Frozen && (v is KittenEva k ? Optimus.FrozenNow(k) && Optimus.Is(k) : OptimusCrate.Is(v))))) continue;
            return (o as VehicleUpdateState)?.ReadOnlyVehicle?.Id ?? "?";
        }
        return null;
    }

    // ------------------------------------------------------------------ the length of a full step (12-23, user: "creo que me ha crasheado ... a full el warp")
    // KSA picks a frame's game time from what the LAST step cost: after cheap ones that is hours, and if this one turns out to be full physics (somebody
    // not parked) it is computed in 1/60 s pieces: 87 s of a frozen screen. The first full step after cheap ones: FirstFullS at most; KSA measures it and goes on
    public const double FirstFullS = 20;
    private static FieldInfo? _worker, _lastStep;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<PhysicsBubble, bool> _fullRan = new();      // the bubbles stepped in full this frame (workers write it)
    private static readonly System.Collections.Generic.HashSet<PhysicsBubble> _looked = new(), _measured = new();

    private static void PickStepPrefix()
    {
        try
        {
            _measured.Clear();
            foreach (PhysicsBubble b in _fullRan.Keys) _measured.Add(b);
            _fullRan.Clear();
            if (_states == null || Universe.CurrentSystem == null || Universe.GetSimulationSpeed() < 600) return;
            _looked.Clear();
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (v.IsDisposed || !v.HasPhysicsBubble || (_worker!.GetValue(v) as VehicleUpdateState)?.Bubble is not PhysicsBubble bub || !_looked.Add(bub)) continue;
                if (_measured.Contains(bub)) continue;                                   // full last frame too: KSA has its cost
                if (bub.NumVehicles < 2 || !v.Situation.HasAnyContact() || _states.GetValue(bub) is not IList list) continue;     // on the ground, in company
                if (!JustParked && (_anyOn || _units > 0 || Tower.AnyParked || GroundCrew.GroundHold.Any) && NotParked(list) == null) continue;
                Universe.LimitNextStep(((SimStep)_lastStep!.GetValue(null)!).NextTime + FirstFullS);
                return;
            }
        }
        catch (Exception ex) { Log.Debug($"HLS park guard: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ two craft in orbit near each other under warp (01-01-2027)
    // KSA keeps them in one bubble and looks, step by step of 1/60 s, whether they are about to touch. S93 waiting for the window to Mars some hundred metres from the depot that filled it, x1000000: a
    // frame is 11 hours, and the screen stood still for 56, 59 and 245 s. Under such a warp nobody meets anybody: without that look each goes on as it does alone, its burns and its plans at their moment.
    internal const double NoMeetWarp = 50;
    private static AccessTools.FieldRef<PhysicsBubble, List<VehicleUpdateState>>? _members;
    private static double _apartSaid = double.NegativeInfinity;

    private static bool NoMeetPrefix(PhysicsBubble __instance, ref bool anyPairNearContact, ref double __result)
    {
        if (_members == null || Universe.GetSimulationSpeed() < NoMeetWarp || !__instance.Origin.BubFrame.IsCci()) return true;
        var list = _members(__instance); foreach (var o in list) if (o.GetReadOnlyProps().Situation is not (Situation.Freefall or Situation.Maneuvering)) return true;
        anyPairNearContact = false; __result = double.PositiveInfinity;
        double wall = Environment.TickCount64 / 1000.0; if (wall - _apartSaid > 60) { _apartSaid = wall; Log.Info($"warp: {string.Join(" and ", list.Select(x => $"'{x.ReadOnlyVehicle?.Id}'"))} fly near each other: no look for a touch at x{Universe.GetSimulationSpeed():0}"); }
        return false;
    }

    /// <summary>With more than one vehicle KSA runs full physics whatever they do: all parked, each through the cheap path.</summary>
    private static bool StepFramePrefix(PhysicsBubble __instance, UniverseTime targetTime)
    {
        bool full = StepFrame(__instance, targetTime);
        if (full && __instance.NumVehicles > 1) _fullRan[__instance] = true;
        return full;
    }

    private static bool StepFrame(PhysicsBubble __instance, UniverseTime targetTime)
    {
        if ((!_anyOn && _units == 0 && !Tower.AnyParked && !GroundCrew.GroundHold.Any) || _states == null || _single == null || _setStepTime == null) return Full("nothing parked");
        if (JustParked) return Full("units just parked");
        if (!_anyOn && Universe.GetSimulationSpeed() <= 1.5 && !StarAntRail.Wanted) return true;   // asleep at x1: the others still run in full
        try
        {
            if (_states.GetValue(__instance) is not IList list) return true;
            if (list.Count < 2)
            {
                _cheapAt = Environment.TickCount64 / 1000.0;   // one vehicle: KSA's own path
                // parked with company, but this bubble holds one vehicle: KSA's own path, full physics for it? (11-04, kitten in the airlock)
                if (!_stepLogged && list.Count == 1 && list[0] is VehicleUpdateState one) { _stepLogged = true; Log.Warn($"HLS park: bubble of one, '{one.ReadOnlyVehicle?.Id}', situation {one.ReadOnlyVehicle?.Situation}, parked {(one.ReadOnlyVehicle is Vehicle ov && IsParked(ov))}"); }
                return true;
            }
            if (NotParked(list) is string who)
            {
                double sayAt = Environment.TickCount64 / 1000.0;
                if (sayAt - _saidAwake > 20 && Universe.GetSimulationSpeed() > 50)
                {
                    _saidAwake = sayAt;
                    Log.Info($"warp held back by: {string.Join(", ", list.OfType<VehicleUpdateState>().Where(x => NotParked(new[] { x }) != null).Select(x => $"'{x.ReadOnlyVehicle?.Id}' ({x.ReadOnlyVehicle?.Situation})"))}");
                }
                if (!_stepLogged) { _stepLogged = true; Log.Warn($"HLS park: another vehicle in the bubble is not parked ({who})"); }
                return Full($"'{who}' not parked");
            }
            UniverseTime from = __instance.StepTime;
            if (targetTime <= from) return false;
            object window = new SimStep { PreviousTime = from, NextTime = targetTime, DeltaTime = (targetTime - from).Seconds() };
            foreach (object o in list) _single.Invoke(__instance, new[] { o, window });
            _setStepTime.Invoke(__instance, new object[] { targetTime });
            _cheapAt = Environment.TickCount64 / 1000.0;
            if (_anyOn) foreach (object o in list) if (o is VehicleUpdateState cs && cs.ReadOnlyVehicle is Vehicle cv && OnLegs(cv)) { _fullLast = double.NegativeInfinity; break; }
            return false;
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS park step: {ex.Message}");
            return true;
        }
    }

    /// <summary>A ship whose own legs carry it: the lunar one, and a Martian one standing on hers (its springs keep it awake the same way, 422).</summary>
    private static bool OnLegs(Vehicle v) => StarshipControl.IsHls(v) || MarsBase.MarsLegs.Standing(v);

    /// <summary>Called once per frame.</summary>
    public static void Update()
    {
        if (Universe.CurrentSystem == null) return;
        WarpPilot.Tick();
        Notices.Tick();
        Radio.RadioOps.Tick();
        StarbaseTowers.Tick();
        try { GroundCrew.GroundOps.Tick(); } catch (Exception ex) { Log.Error("ground", ex); }
        Starfactory.PlantOps.Tick();
        GroundCrew.TestOps.Tick();
        MissionMenu.Tick();
        try { Econ.Money.Tick(); } catch (Exception ex) { Log.Debug($"money: {ex.Message}"); }
        PadQuality.Tick();
        StarAntRail.Tick();
        double wall = Environment.TickCount64 / 1000.0;
        double speed = Universe.GetSimulationSpeed();
        UpdateUnits(speed > 1.5 || StarAntRail.Wanted ? Math.Max(speed, 2) : speed, wall);
        VirtualAnts.Tick();
        // quick to wake: x1 at once; to park, a look every quarter second
        bool warp = speed > 1.5 || StarAntRail.Wanted;
        if (_failure == null && warp && wall - _lastCheck < 0.25) return;
        if (_failure == null && !warp && !_anyOn) return;
        _lastCheck = wall;
        foreach (Vehicle hls in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (hls is KittenEva || !OnLegs(hls)) continue;
            // each ship against its own height: with two on the ground the second one's was kept for both, the lower one "lost" 0.57 m the moment they
            // were parked, and the colony ran in full physics (x143 of x7776000 asked) for good (12-24, user: "porque no puedo hacer warp tocho?")
            string? failed = _failure != null && _failed == hls ? _failure : null;
            if (failed != null) { _failure = null; _failed = null; }
            else if (_anyOn && IsParked(hls) && Marks.TryGetValue(hls, out var hm) && hls.GetRadarAltitude() < hm.Radar - MaxDrop) failed = $"'{hls.Id}' lost height ({hm.Radar:0.00} -> {hls.GetRadarAltitude():0.00} m)";
            if (failed != null)
            {
                SetAll(hls, false);
                _retryAt = wall + (failed.Contains("lost height") ? 30 : 5);
                if (HasCompany(hls)) { _companyBlocked = true; _companyTries++; }
                Log.Warn($"HLS park: given up: {failed}{(_companyBlocked ? "; with the cage or a kitten out it stays in full physics now" : "")}");
                continue;
            }
            // blocked for good after one failure, the warp stayed in full physics (some x3600, whatever the screen said) with the kitten
            // out for the rest of the flight (user 11-04). With a kitten walking in the airlock it failed once; at rest it works (x2592000
            // measured). The watchdog ends a bad parking at 0.25 m: a few more tries, spaced out; the ship alone again starts over
            if (!HasCompany(hls)) _companyTries = 0;
            if (_companyBlocked && wall >= _retryAt && _companyTries < MaxCompanyTries) _companyBlocked = false;
            SetAll(hls, warp && wall >= _retryAt && CanPark(hls));
        }
        if (_failed is { IsDisposed: true }) { _failure = null; _failed = null; }
    }

    private static bool Still(Vehicle v)
    {
        var sv = v.Orbit.StateVectors;
        double3 omega = v.Orbit.Parent.GetAngularVelocityCci();
        return (sv.VelocityCci - double3.Cross(omega, sv.PositionCci)).Length() < 0.3;
    }

    private static bool Near(Vehicle k, Vehicle hls) =>
        k.Orbit.Parent == hls.Orbit.Parent && (k.Orbit.StateVectors.PositionCci - hls.Orbit.StateVectors.PositionCci).Length() < 2000;

    private static bool HasCompany(Vehicle hls)
    {
        if (HlsRope.Active(hls) || HlsRope.IsPending(hls)) return true;
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!ColonyOnRails(k) && (k is KittenEva || CargoLift.IsCrate(k)) && Near(k, hls)) return true;
        return false;
    }

    /// <summary>11-20 (user: "una vez aparcada en tierra la HLS ... el warp ... como con un limite"): the colony's Optimus and their crates are
    /// KSA character bodies and crates too, within 2 km of a ship on the base's pad: walking on rails under warp they were never "still", so the
    /// ship was never parked and the whole bubble ran in full physics - the warp key went up, the clock did not. On rails they are units
    /// Optimus moves and parks itself (cheap step yes without a ship): no company for the ship then.</summary>
    private static bool ColonyOnRails(Vehicle k) => Optimus.Frozen && (Optimus.Is(k) || OptimusCrate.Is(k));

    private static bool CanPark(Vehicle hls, bool forRail = false)
    {
        // on a stand, in the arms, or a stack whose arms work: the ground crew says where it is (12-27: both had it)
        if (GroundCrew.GroundHold.Is(hls) || GroundCrew.GroundOps.ArmsBusy(hls)) return false;
        bool rail = forRail || StarAntRail.Engaged;
        // a team at work: nothing of it may be parked, least of all its crate (as company it was held still while they carried it, 11-05)
        // (on rails - StarAntRail - the team and its crate are moved by their logic, parked: 11-06; asked BEFORE the rails are on, or it never parked)
        if (StarAntCarry.Jobs.Count > 0 && !rail) return false;
        if (!KsaBridge.OnGround(hls) || KsaBridge.EngineThrusting(hls)) return false;
        if (Autopilots.TryGet(hls, out var ap) && ap != null && ap.DriverKind != DriverKind.None) return false;
        if (HlsSolar.Has(hls) && HlsSolar.State(hls).moving) return false;
        if (HlsElevator.Moving(hls)) return false;
        if (CargoLift.Has(hls) && (CargoLift.Moving(hls) || CargoLift.Fetching(hls))) return false;   // a moving clip keeps it in physics: parking then fails for good
        if (!Still(hls)) return false;
        // the colony's robots: in physics (x10 or less) the bubble is in full physics whatever the ship does: it stays on its legs. Under warp it is
        // parked once they are all on rails, not before (parked before, it was given up 1.5 s later)
        if (!IsParked(hls))
            foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
                if (!k.IsDisposed && Optimus.Is(k) && Near(k, hls) && (!Optimus.Frozen || !k.Situation.IsOnRails())) return false;
        if (!HasCompany(hls)) return true;
        if (_companyBlocked || HlsRope.IsPending(hls)) return false;
        // the cage at rest: on its way it needs its ropes' physics (HlsElevator.Moving above)
        // (at rest is enough: at the bottom of its travel it hangs some 30 cm over the ground, "Grounded" comes and goes, 11-03 11:59)
        if (HlsRope.Pod(hls) is Vehicle pod && !Still(pod)) return false;
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!ColonyOnRails(k) && (k is KittenEva || (CargoLift.IsCrate(k) && !rail)) && Near(k, hls) && !Still(k)) return false;
        return true;
    }

    // ------------------------------------------------------------------ StarAntRail: everything parked in one frame, and let go again
    /// <summary>Every StarAnt and crate on rails now, where it stands, speeds zero (as KSA's TryToPutOnRails does) and marked; the ship parked. "" or why it cannot be.</summary>
    public static string RailParkAll()
    {
        double wall = Environment.TickCount64 / 1000.0;
        var ships = new System.Collections.Generic.List<Vehicle>();
        foreach (Vehicle hls in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (hls is KittenEva || hls.IsDisposed || !OnLegs(hls)) continue;
            if (!KsaBridge.OnGround(hls)) continue;
            if (wall < _retryAt || _companyBlocked) return $"'{hls.Id}' gave up parking a moment ago";
            if (!CanPark(hls, forRail: true)) return $"'{hls.Id}' cannot be parked now (engines, autopilot, solar arrays, elevator or lift moving)";
            ships.Add(hls);
        }
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (k is KittenEva || k.IsDisposed || !(StarAnt.Is(k) || CargoLift.IsCrate(k) || Rover.RoverOps.Is(k) && Rover.RoverOps.Grounded(k))) continue;
            PhysicsStates st = k.GetPhysicsStatesMutable();
            st.Props.Situation = st.Props.Situation.HasAnyContact() ? st.Props.Situation.WithOnRails(isOnRails: true) : Situation.Landed;
            st.Kinematic.VelocityPhys = double3.Zero;
            st.Kinematic.AngularVelocityPhys = double3.Zero;
            var m = Marks.GetOrCreateValue(k);
            if (!m.On) { m.On = m.Unit = true; _units++; _unitsAt = wall; }
        }
        foreach (Vehicle hls in ships) SetAll(hls, true);
        return "";
    }

    /// <summary>Out of the rail mode: units and crates back to physics where they are; the ship's parking follows the warp as usual.</summary>
    public static void RailRelease()
    {
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (Marks.TryGetValue(k, out var m) && m.Unit)
            {
                m.Unit = false;
                Set(k, false);
            }
        _units = 0;
        _warpUnits = false;
    }

    private static void SetAll(Vehicle hls, bool on)
    {
        bool changed = Set(hls, on);
        if (HlsRope.Pod(hls) is Vehicle pod) changed |= Set(pod, on);
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            // (a unit - a frozen Optimus or its crate, a StarAnt - is parked and let go by UpdateUnits, not with the ship: 12-23, the
            // Colony Cargo's Optimus crate was taken off the rails here every quarter second, put back by UpdateUnits, and the bubble never
            // left full physics - 'units just parked' for ever, the warp key up and the clock at some x90, the Optimus stopped)
            if (Marks.TryGetValue(k, out var um) && um.Unit) continue;
            if ((k is KittenEva || CargoLift.IsCrate(k)) && Near(k, hls)) changed |= Set(k, on);
        }
        if (!changed) return;
        if (on)
        {
            _parkedAtWall = Environment.TickCount64 / 1000.0;
            Marks.GetOrCreateValue(hls).Radar = hls.GetRadarAltitude();
            _stepLogged = false;
        }
        // one ship let go: the others may still be parked (they were forgotten then, and never let go)
        bool any = on;
        if (!any)
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (k is not KittenEva && !k.IsDisposed && Marks.TryGetValue(k, out var am) && am.On && !am.Unit && OnLegs(k)) { any = true; break; }
        _anyOn = any;
        Log.Info($"HLS park: '{hls.Id}' {(on ? "parked on the ground for time warp" : "back to physics")}{(on && HasCompany(hls) ? ", with company" : "")}");
    }

    private static bool Set(Vehicle v, bool on)
    {
        var m = Marks.GetOrCreateValue(v);
        if (m.On == on) return false;
        m.On = on;
        if (!on)
        {
            try { v.GetPhysicsStatesMutable().Props.SetOnRails(isOnRails: false); } catch { }
        }
        return true;
    }
}
