using System;
using System.Collections;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>What a ship or a booster is made of, as the ground crew sees it.</summary>
internal sealed class Body : Shape
{
    public Part Ref = null!;

    public static Body? Of(Vehicle v) { foreach (Part p in v.Parts.Parts) if (From(p) is { } b) return b; return null; }
    /// <summary>The ship or the booster of a whole stack.</summary>
    public static Body? Of(Vehicle v, bool booster) { foreach (Part p in v.Parts.Parts) if (From(p) is { } b && b.Booster == booster) return b; return null; }

    public static Body? From(Part p) => p.Template.Id switch
    {
        "KJV3_BOOSTER_CORE" => new Body { Ref = p, Booster = true, Base = 33.5, Pin = 26.84, OnMount = Turn - Math.PI / 2 },
        "KJV3_SHIP_CORE" => new Body { Ref = p, Base = 19.77, Pin = 17.93, OnMount = Turn - Math.PI / 2 },
        "KJHLS_TANK" => new Body { Ref = p, Base = 19.77, Pin = 16.25, OnMount = Turn + Math.PI / 2 },
        string s when s.StartsWith("KJ_DEPOT_TANK", StringComparison.Ordinal) => new Body { Ref = p, Base = 19.77, Pin = 16.25, OnMount = Turn + Math.PI / 2 },
        _ => null
    };
}

/// <summary>
/// Ships and boosters held by the ground crew: on a stand, in the arms, on the launch mount. The real vehicle is put where its carrier is, before every step, on rails
/// (Landed: KSA moves it with the planet, warp costs nothing); in a step with contacts it is pinned as a caught one is (Tower.Held). It touches nothing but kittens.
/// </summary>
internal static class GroundHold
{
    private sealed class Entry { public Body B = null!; public GPose At; public int Parts; public Func<double, GPose>? Soon; public readonly GPose[] Sent = new GPose[8]; public int N; }
    private static volatile Dictionary<Vehicle, Entry> _held = new(ReferenceEqualityComparer.Instance as IEqualityComparer<Vehicle>);

    public static bool Any => _held.Count > 0;
    public static bool Is(Vehicle? v) => v != null && _held.Count > 0 && _held.ContainsKey(v);
    public static IEnumerable<Vehicle> All => _held.Keys;
    public static Body? BodyOf(Vehicle v) => _held.TryGetValue(v, out Entry? e) ? e.B : Body.Of(v);

    /// <summary>Main thread: where it is to be. Held from now on. `soon`: where after a step of so many seconds, for what the arms move.</summary>
    public static void Set(Vehicle v, GPose at, Func<double, GPose>? soon = null)
    {
        if (_held.TryGetValue(v, out Entry? e))
        {
            e.At = at; e.Soon = soon;
            if (e.Parts != v.Parts.Count && Body.Of(v) is { } nb) { e.B = nb; e.Parts = v.Parts.Count; }
            return;
        }
        if (Body.Of(v) is not { } b) return;
        _held = new Dictionary<Vehicle, Entry>(_held, ReferenceEqualityComparer.Instance as IEqualityComparer<Vehicle>) { [v] = new Entry { B = b, At = at, Soon = soon, Parts = v.Parts.Count } };
        try { if (KsaBridge.EngineThrusting(v)) Modules.Autopilots.For(v).Control.SetEngine(false, 0); if (Modules.Autopilots.TryGet(v, out var ap)) ap?.Disengage("on the ground crew's hands"); } catch { }
        Log.Info(FormattableString.Invariant($"ground: '{v.Id}' held at E {at.E:0.00} N {at.N:0.00} height {at.Z:0.00}, heading {at.H * 180 / Math.PI:0.0}"));
    }

    public static void Free(Vehicle v)
    {
        if (!_held.ContainsKey(v)) return;
        var d = new Dictionary<Vehicle, Entry>(_held, ReferenceEqualityComparer.Instance as IEqualityComparer<Vehicle>);
        d.Remove(v);
        _held = d;
        Tower.LetGo(v);
        Log.Info($"ground: '{v.Id}' let go");
    }

    /// <summary>Only these stay held.</summary>
    public static void Keep(HashSet<Vehicle> live) { foreach (Vehicle v in _held.Keys) if (!live.Contains(v)) Free(v); }
    public static void Clear() { foreach (Vehicle v in _held.Keys) Free(v); }

    private static bool _told;
    /// <summary>Where it is drawn against where it is being sent: a step behind, metres under warp. Its carrier is drawn with it. None while it is not where it was sent lately.
    /// As the camera draws it: read from its state, which is a step ahead of the picture, a stand went 2-3 m out from under its ship at x120 (user 12-27).</summary>
    public static GPose Shift(Vehicle v, Camera cam)
    {
        if (!_held.TryGetValue(v, out Entry? e) || v.Parent is not Celestial c) return default;
        GPose now = GroundSite.Drawn(v, e.B.Ref, cam, c);
        if (!_told && GroundSite.Of(v, e.B.Ref) is var st && Math.Abs(now.E - st.E) + Math.Abs(now.N - st.N) is > 1 and < 200)
        {
            _told = true;
            Log.Info(FormattableString.Invariant($"ground: under warp '{v.Id}' is drawn {Math.Sqrt((now.E - st.E) * (now.E - st.E) + (now.N - st.N) * (now.N - st.N)):0.0} m from its state: what carries it is drawn under the picture of it"));
        }
        for (int i = 0; i < Math.Min(e.N, e.Sent.Length); i++)
        {
            GPose s = e.Sent[i];
            if (Math.Abs(now.E - s.E) + Math.Abs(now.N - s.N) + Math.Abs(now.Z - s.Z) < 1.5) return new GPose(now.E - e.At.E, now.N - e.At.N, now.Z - e.At.Z, GroundYard.Wrap(now.H - e.At.H));
        }
        return default;
    }

    /// <summary>
    /// Where a held vehicle is in the picture, before BeforeStep sends it on. KSA's camera places every vehicle near the one it follows by the difference of their states (Camera.GetPositionEgo), so with the
    /// followed one already at its next place the launch mount, the booster on it and the towers were drawn off by what the transporter runs in a step: metres under warp, the grass to be seen
    /// beside the mount (user 12-30, S83 on SPMT 2 at x600). KSA takes its copy in PrepareWorker; after that the vehicle's own state goes back (Back) until the step is done.
    /// </summary>
    public static KinematicStates? Shown(Vehicle v) => Is(v) ? v.KinematicStates : null;
    public static void Back(Vehicle v, KinematicStates? was) { if (was is { } k) { PhysicsStates ps = v.GetPhysicsStatesMutable(); ps.Kinematic = k; } }

    /// <summary>Before KSA copies the vehicle for its next step.</summary>
    public static void BeforeStep(Vehicle v, double dt)
    {
        if (_held.Count == 0 || !_held.TryGetValue(v, out Entry? e) || v.Parent is not Celestial c || c.Id != "Earth") return;
        if (e.Soon != null) e.At = e.Soon(dt);
        e.Sent[e.N++ % e.Sent.Length] = e.At;
        GroundSite.StateFor(v, e.B.Ref, e.At, out double3 pos, out doubleQuat q);
        Tower.HoldFresh(v);
        v.GetPhysicsStatesMutable().UpdateFromSurface(Universe.GetElapsedTime(), c, pos, q, Situation.Landed);
    }

    // ------------------------------------------------------------------ hooks
    private static AccessTools.FieldRef<PhysicsBubble, List<VehicleUpdateState>>? _states;

    public static void Apply(Harmony h)
    {
        try
        {
            _states = AccessTools.FieldRefAccess<PhysicsBubble, List<VehicleUpdateState>>("_vehicleStates");
            h.Patch(AccessTools.Method(typeof(PhysicsBubble), nameof(PhysicsBubble.Prepare)), prefix: new HarmonyMethod(typeof(GroundHold), nameof(PreparePrefix)));
            h.Patch(AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer"), prefix: new HarmonyMethod(typeof(GroundHold), nameof(ComputerPrefix)), finalizer: new HarmonyMethod(typeof(GroundHold), nameof(ComputerFinalizer)));
            h.Patch(AccessTools.Method(typeof(Decoupler), nameof(Decoupler.Decouple)), prefix: new HarmonyMethod(typeof(GroundOps), nameof(GroundOps.DecouplePrefix)));
            Log.Info("ground: hooks on");
        }
        catch (Exception ex) { Log.Error("ground: hooking failed", ex); }
    }

    /// <summary>No contacts between what is held (and a ship the arms caught) and anything but a kitten: the arms, the mount and the stands carry it by our hand.</summary>
    private static void PreparePrefix(PhysicsBubble __instance)
    {
        var held = _held;
        try
        {
            var list = _states!(__instance);
            foreach (VehicleUpdateState a in list)
            {
                if (a.ReadOnlyVehicle is not Vehicle v || !held.ContainsKey(v) && !Tower.Seated(v)) continue;
                foreach (VehicleUpdateState b in list)
                {
                    if (ReferenceEquals(a, b) || b.ReadOnlyVehicle is null or KittenEva) continue;
                    CollisionAvoidancePair? pair = null;
                    foreach (CollisionAvoidancePair p in a.CollisionAvoidancePairs) if (p.Other(a) == b && !p.Exonerated) { pair = p; break; }
                    pair ??= CollisionAvoidancePair.Link(a, b);
                    pair.SuppressAllContacts = pair.OverlapThisStep = true;
                }
            }
        }
        catch { }
    }

    /// <summary>Its flight computer commands nothing while it is held: it would take it off its rails.</summary>
    private static void ComputerPrefix(object[] __args, out bool __state)
    {
        __state = Tower.ParkedNow;
        if (_held.Count > 0 && __args.Length > 0 && __args[0] is VehicleUpdateState s && s.ReadOnlyVehicle is Vehicle v && _held.ContainsKey(v)) Tower.ParkedNow = true;
    }

    private static Exception? ComputerFinalizer(Exception? __exception, bool __state) { Tower.ParkedNow = __state; return __exception; }
}
