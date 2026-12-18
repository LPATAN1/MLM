using System;
using System.Collections;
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
internal static class HlsPark
{
    private sealed class Mark { public bool On, Unit; }

    private const double SettleSeconds = 1.5, MaxDrop = 0.25;

    private static readonly ConditionalWeakTable<Vehicle, Mark> Marks = new();
    private static double _lastCheck, _parkedAtWall, _radarAtPark, _retryAt;
    private static volatile bool _anyOn;
    private static volatile string? _failure;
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

    public static bool IsParked(Vehicle v) => (_anyOn || _units > 0) && Marks.TryGetValue(v, out var m) && m.On;

    // ------------------------------------------------------------------ StarAnts: fixed at the height they stand at for as long as the warp lasts (user 11-05:
    // without their springs they fell onto the hull and stayed there). No ship needed, any number of them. With everything in the bubble parked, the cheap path: warp costs nothing.
    private static int _units;
    private static double _unitsAt, _unitCheck;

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
        if (speed > 1.5)
        {
            if (wall - _unitCheck < 0.25) return;
            _unitCheck = wall;
            _warpUnits = true;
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
                    _unitsAt = wall;
                    continue;
                }
                if (k is KittenEva ke)
                {
                    // a frozen Optimus (11-11): once KSA has it on rails, a unit like a parked StarAnt (everything parked: the cheap path)
                    if (!Optimus.Is(ke) || !Optimus.FrozenNow(ke) || !k.Situation.IsOnRails()) continue;
                    var om = Marks.GetOrCreateValue(k);
                    if (om.On) continue;
                    om.On = om.Unit = true;
                    _units++;
                    _unitsAt = wall;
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
                    _unitsAt = wall;
                    continue;
                }
                if (!StarAnt.Is(k) || StarAntCarry.OfAnt(k) != null) continue;
                // on its way somewhere: it keeps driving under warp (StarAntRail.PhysicsCap holds the warp at x3, measured clean, 11-06); not parked
                if (StarAnt.IsMoving(k))
                {
                    if (Marks.TryGetValue(k, out var bm) && bm.Unit) ReleaseUnit(k);
                    continue;
                }
                // parked by KSA first, where it stands on its springs: then nothing can drop it. With everything parked, the cheap path
                if (!k.Situation.IsOnRails()) { StarAnt.ParkForWarp(k); continue; }
                var m = Marks.GetOrCreateValue(k);
                if (m.On) continue;
                m.On = m.Unit = true;
                _units++;
                _unitsAt = wall;
            }
            return;
        }
        // who takes the controls gets off the rails, and everyone when the test asks them to drive
        if (Program.ControlledVehicle is Vehicle mine && mine.Situation.IsOnRails() && StarAnt.Is(mine)) mine.TakeOffRails();
        if (StarAnt.TestAhead != 0)
            foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
                if (k.Situation.IsOnRails() && StarAnt.Is(k)) k.TakeOffRails();
        if (!_warpUnits) return;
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
            var step = AccessTools.Method(typeof(PhysicsBubble), nameof(PhysicsBubble.StepFrameTo));
            h.Patch(step, prefix: new HarmonyMethod(typeof(HlsPark), nameof(StepFramePrefix)));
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
        if (Environment.TickCount64 / 1000.0 - _parkedAtWall > SettleSeconds) Fail(v, "still in full physics after parking");
    }

    private static void Fail(Vehicle v, string why)
    {
        if (Marks.TryGetValue(v, out var m)) m.On = false;
        _failure ??= why;
    }

    /// <summary>With more than one vehicle KSA runs full physics whatever they do: all parked, each through the cheap path.</summary>
    private static bool StepFramePrefix(PhysicsBubble __instance, UniverseTime targetTime)
    {
        if ((!_anyOn && _units == 0) || _states == null || _single == null || _setStepTime == null) return Full("nothing parked");
        // the first steps in full physics: they are what makes a StarAnt Landed and asleep
        if (_units > 0 && Environment.TickCount64 / 1000.0 - _unitsAt < 0.4 && !StarAntRail.Engaged) return Full("units just parked");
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
            foreach (object o in list)
                if (o is not VehicleUpdateState vs || vs.ReadOnlyVehicle is not Vehicle v || !IsParked(v))
                {
                    if (!_stepLogged) { _stepLogged = true; Log.Warn($"HLS park: another vehicle in the bubble is not parked ({(o as VehicleUpdateState)?.ReadOnlyVehicle?.Id})"); }
                    return Full($"'{(o as VehicleUpdateState)?.ReadOnlyVehicle?.Id}' not parked");
                }
            UniverseTime from = __instance.StepTime;
            if (targetTime <= from) return false;
            object window = new SimStep { PreviousTime = from, NextTime = targetTime, DeltaTime = (targetTime - from).Seconds() };
            foreach (object o in list) _single.Invoke(__instance, new[] { o, window });
            _setStepTime.Invoke(__instance, new object[] { targetTime });
            _cheapAt = Environment.TickCount64 / 1000.0;
            return false;
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS park step: {ex.Message}");
            return true;
        }
    }

    /// <summary>Called once per frame.</summary>
    public static void Update()
    {
        if (Universe.CurrentSystem == null) return;
        WarpPilot.Tick();
        StarbaseTowers.Tick();
        MissionMenu.Tick();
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
            if (hls is KittenEva || !StarshipControl.IsHls(hls)) continue;
            string? failed = _failure;
            if (failed == null && _anyOn && IsParked(hls) && hls.GetRadarAltitude() < _radarAtPark - MaxDrop) failed = $"the ship lost height ({_radarAtPark:0.00} -> {hls.GetRadarAltitude():0.00} m)";
            if (failed != null)
            {
                _failure = null;
                SetAll(hls, false);
                _retryAt = wall + 30;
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
        bool rail = forRail || StarAntRail.Engaged;
        // a team at work: nothing of it may be parked, least of all its crate (as company it was held still while they carried it, 11-05)
        // (on rails - StarAntRail - the team and its crate are moved by their logic, parked: 11-06; asked BEFORE the rails are on, or it never parked)
        if (StarAntCarry.Jobs.Count > 0 && !rail) return false;
        if (!KsaBridge.OnGround(hls) || KsaBridge.EngineThrusting(hls)) return false;
        if (Autopilots.TryGet(hls, out var ap) && ap != null && ap.DriverKind != DriverKind.None) return false;
        if (HlsSolar.Has(hls) && HlsSolar.State(hls).moving) return false;
        if (HlsElevator.Moving(hls)) return false;
        if (CargoLift.Has(hls) && (CargoLift.Moving(hls) || CargoLift.Fetching)) return false;   // a moving clip keeps it in physics: parking then fails for good
        if (!Still(hls)) return false;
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
            if (hls is KittenEva || hls.IsDisposed || !StarshipControl.IsHls(hls)) continue;
            if (!KsaBridge.OnGround(hls)) continue;
            if (wall < _retryAt || _companyBlocked) return $"'{hls.Id}' gave up parking a moment ago";
            if (!CanPark(hls, forRail: true)) return $"'{hls.Id}' cannot be parked now (engines, autopilot, solar arrays, elevator or lift moving)";
            ships.Add(hls);
        }
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (k is KittenEva || k.IsDisposed || !(StarAnt.Is(k) || CargoLift.IsCrate(k))) continue;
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
            if ((k is KittenEva || CargoLift.IsCrate(k)) && Near(k, hls)) changed |= Set(k, on);
        if (!changed) return;
        if (on)
        {
            _parkedAtWall = Environment.TickCount64 / 1000.0;
            _radarAtPark = hls.GetRadarAltitude();
            _stepLogged = false;
        }
        _anyOn = on;
        Log.Info($"HLS park: {(on ? "parked on the ground for time warp" : "back to physics")}{(on && HasCompany(hls) ? ", with company" : "")}");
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
