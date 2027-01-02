using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KittenJeb.Core.Physics;
using KittenJeb.Modules;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>Engine sets of a Super Heavy cluster (controllers &lt;part&gt;_Center / _Middle / _Outer).</summary>
public enum ClusterSet
{
    Center3,
    Inner13,
    All33,
    /// <summary>The five healthiest of the 13 that gimbal: the centre 3 and an opposed pair of the inner ring, or what makes up for the ones that are out.</summary>
    Best5,
}

/// <summary>
/// Super Heavy's engine sets, as the real V3 flies them (user 12-27): all 33 for the ascent, the centre 3 through hot staging, 5 for the flip, 33 for the boostback and 3
/// for the end of it, 13 for the start of the landing burn, then 5, then 3 to the catch. Converted clusters without an inner ring (Falcon &amp; co) only have
/// centre / outer: Inner13 and All33 both light their outer ring there.
/// A controller drives a list of rockets (EngineController.Rockets): the single engines are chosen by giving it a shorter list, never an empty one.
/// </summary>
internal static class EngineModes
{
    /// <summary>Center, Middle, Outer: how many there are; Lit: how many are in the lists of the controllers that are on; Good: how many of the centre and inner ones work.</summary>
    public readonly record struct Groups(int Center, int Middle, int Outer, bool MiddleOn, bool OuterOn, int Lit, int Good);

    private static readonly ConditionalWeakTable<EngineController, Rocket[]> Whole = new();
    /// <summary>Engines that are out (0) or as good as this (0..1); not in it: new.</summary>
    private static readonly ConditionalWeakTable<Rocket, StrongBox<double>> Health = new();
    /// <summary>Not burning though its controller is on (0), or trimmed to this share of the throttle. Read by the physics threads.</summary>
    private static readonly ConditionalWeakTable<Rocket, StrongBox<float>> Share = new();
    private static volatile bool _any;
    private static readonly ConditionalWeakTable<Vehicle, StrongBox<double>> Parted = new();

    /// <summary>A booster its ship has just left: its engines are nobody else's business for a few seconds, until LAND takes it.</summary>
    public static void HoldAfterParting(Vehicle v) => Parted.AddOrUpdate(v, new StrongBox<double>(KsaBridge.Now + Math.Max(3, Config.Current.Starship.BoosterLandDelay + 2)));

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(Rocket), "ApplyCommand", new[] { typeof(double), typeof(RocketState).MakeByRefType(), typeof(RocketCommand) });
            if (m == null) Log.Warn("engine sets: Rocket.ApplyCommand not found");
            else harmony.Patch(m, prefix: new HarmonyMethod(typeof(EngineModes), nameof(CommandPrefix)));
            var g = AccessTools.Method(typeof(GimbalController), nameof(GimbalController.HasActiveEngine));
            if (g == null) Log.Warn("engine sets: GimbalController.HasActiveEngine not found");
            else harmony.Patch(g, postfix: new HarmonyMethod(typeof(EngineModes), nameof(GimbalPostfix)));
        }
        catch (Exception ex) { Log.Error("engine sets: hooks failed", ex); }
    }

    /// <summary>KSA gives a rocket of no controller an old, empty command, which leaves it burning: stopped here. The trimmed ones get their share.</summary>
    private static void CommandPrefix(Rocket __instance, ref RocketState state, ref RocketCommand command)
    {
        if (!_any || !Share.TryGetValue(__instance, out var s) || s.Value >= 1) return;
        if (s.Value <= 0) { state.ThrustTimeRemaining = 0; state.MinThrustTimeRemaining = 0; command.Throttle = 0; command.BurnTime = 0; }
        else command.Throttle *= s.Value;
    }

    /// <summary>An engine that does not burn steers nothing: KSA would count on its gimbal.</summary>
    private static void GimbalPostfix(GimbalController __instance, ref bool __result)
    {
        if (!__result || !_any) return;
        foreach (RocketNozzle n in __instance.Data.Nozzles)
            if (n.Rocket is { Controller.IsActive: true } r && ShareOf(r) > 0) return;
        __result = false;
    }

    /// <summary>What this engine burns at, of its controller's throttle: 0 = not lit.</summary>
    public static double ShareOf(Rocket r) => _any && Share.TryGetValue(r, out var s) ? s.Value : 1;
    public static double HealthOf(Rocket r) => Health.TryGetValue(r, out var h) ? h.Value : 1;

    /// <summary>Single engines trimmed for a while, and when that was last asked for: whole again once they are off, or when nobody asks any more (LAND let go half-way).</summary>
    private static readonly List<(EngineController e, double at)> Trimmed = new();
    public static void Trim(EngineController e, double share)
    {
        foreach (Rocket r in e.Rockets) Share.AddOrUpdate(r, new StrongBox<float>(HealthOf(r) > 0 ? (float)Math.Clamp(share, 0, 1) : 0));
        _any = true;
        lock (Trimmed) { Trimmed.RemoveAll(t => ReferenceEquals(t.e, e)); Trimmed.Add((e, KsaBridge.Now)); }
    }
    internal static void Untrim(double now)
    {
        if (Trimmed.Count == 0) return;
        lock (Trimmed)
            Trimmed.RemoveAll(t =>
            {
                if (t.e.IsActive && now >= t.at && now < t.at + 2) return false;
                foreach (Rocket r in t.e.Rockets) Share.AddOrUpdate(r, new StrongBox<float>(HealthOf(r) > 0 ? 1 : 0));
                return true;
            });
    }
    /// <summary>The set each cluster was last given (OrderMemo: a load gives every controller all its engines back).</summary>
    private static readonly ConditionalWeakTable<Vehicle, StrongBox<int>> LastSet = new();
    internal static Rocket[] AllOf(EngineController e) => All(e);
    /// <summary>The same engines of the cluster as when the game was saved.</summary>
    internal static void SetAgain(Vehicle v)
    {
        if (!LastSet.TryGetValue(v, out var s) || (ClusterSet)s.Value == ClusterSet.All33) return;
        foreach (EngineController e in v.Parts.Own<EngineController>()) if (e.IsActive && Ring(e) >= 0) { Set(v, (ClusterSet)s.Value); return; }
    }

    private static Rocket[] All(EngineController e) => Whole.GetValue(e, static x => x.Rockets);

    private static int Ring(EngineController e)
    {
        string id = e.TemplateId ?? "";
        return id.EndsWith("_Center", StringComparison.Ordinal) ? 0 : id.EndsWith("_Middle", StringComparison.Ordinal) ? 1 : id.EndsWith("_Outer", StringComparison.Ordinal) ? 2 : -1;
    }

    /// <summary>A controller of a Super Heavy cluster.</summary>
    internal static bool IsCluster(EngineController e) => Ring(e) >= 0;

    /// <summary>One of them is on, and single engines have been chosen since the game started.</summary>
    private static bool Chosen(Vehicle v)
    {
        if (!_any) return false;
        foreach (EngineController e in v.Parts.Own<EngineController>()) if (e.IsActive && Ring(e) >= 0) return true;
        return false;
    }

    public static Groups Read(Vehicle v)
    {
        int c = 0, m = 0, o = 0, lit = 0, good = 0;
        bool mOn = false, oOn = false;
        try
        {
            var span = v.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController e = span[i];
                int ring = Ring(e);
                if (ring < 0) continue;
                Rocket[] all = All(e);
                int cores = KsaBridge.CoreCount(all);
                if (ring == 0) c += cores; else if (ring == 1) { m += cores; mOn |= e.IsActive; } else { o += cores; oOn |= e.IsActive; }
                if (ring < 2) foreach (Rocket r in all) if (HealthOf(r) > 0) good += r.Cores.Length;
                if (e.IsActive) lit += KsaBridge.CoreCount(e.Rockets);
            }
        }
        catch { }
        return new Groups(c, m, o, mOn, oOn, lit, good);
    }

    /// <summary>An engine's place in the cluster, for the pictures of it: across the hull, its ring (3: the ship's sea-level ones, 4: its vacuum ones), and what it does (0 out, 1 off, 2 burning).</summary>
    public readonly record struct Dot(float Y, float Z, int Ring, int State, bool Doubt = false);          // Doubt: the checks found something on it and it still works

    /// <summary>Every engine of the booster's cluster, or of the ship once it flies alone; empty for anything else.</summary>
    public static void Dots(Vehicle v, bool burning, List<Dot> into)
    {
        into.Clear();
        var odd = Poll.Flaws.Doubted(v);
        try
        {
            var span = v.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController e = span[i];
                int ring = Ring(e);
                if (ring < 0) continue;
                foreach (Rocket r in All(e))
                {
                    var p = r.Parent.PositionVehicleAsmb;
                    into.Add(new Dot((float)p.Y, (float)p.Z, ring, HealthOf(r) <= 0 ? 0 : burning && e.IsActive && Array.IndexOf(e.Rockets, r) >= 0 ? 2 : 1, odd.Contains(r)));
                }
            }
        }
        catch { into.Clear(); }
        if (!into.Exists(d => d.Ring == 1)) ShipDots(v, burning, into);
    }

    /// <summary>The ship's own engines, also with the booster still under it.</summary>
    public static void ShipDots(Vehicle v, bool burning, List<Dot> into, bool passive = false)
    {
        into.Clear();
        var hers = PropTransfer.Hers(v, passive, out _);          // docked: one ship's only
        var odd = Poll.Flaws.Doubted(v);
        try
        {
            var span = v.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController e = span[i];
                if (!ShipRaptor(e) || hers != null && !hers(e.Parent!.FullPart!)) continue;
                bool vac = e.Parent!.FullPart!.Template.Id.Contains("_VAC", StringComparison.Ordinal);
                foreach (Rocket r in All(e))
                {
                    var p = r.Parent.PositionVehicleAsmb;
                    into.Add(new Dot((float)p.Y, (float)p.Z, vac ? 4 : 3, HealthOf(r) <= 0 ? 0 : burning && e.IsActive && ShareOf(r) > 0 ? 2 : 1, odd.Contains(r)));
                }
            }
        }
        catch { into.Clear(); }
    }

    /// <summary>Lights exactly the engines of `set` on every cluster. The centre controller is left on or off as it is, unless `light`. Returns controllers changed.</summary>
    public static int Set(Vehicle v, ClusterSet set, bool light = false)
    {
        int n = 0;
        try
        {
            var span = v.Parts.Own<EngineController>();
            bool hasMiddle = false;
            for (int i = 0; i < span.Length; i++) hasMiddle |= Ring(span[i]) == 1;
            if (!hasMiddle)
            {
                for (int i = 0; i < span.Length; i++)
                {
                    EngineController e = span[i];
                    bool on = set != ClusterSet.Center3;
                    if (Ring(e) != 2 || e.IsActive == on) continue;
                    e.SetIsActive(v, on);
                    n++;
                }
                return n;
            }
            foreach (var (e, on, changed) in Plan(span.ToArray(), set, light, static r => { var p = r.Parent.PositionVehicleAsmb; return (p.Y, p.Z); }, static e =>
                RocketControllerData.ComputeFromRockets(e.Rockets.AsSpan(), 0f, 101325f, 1f, out e.VacuumData, out e.SeaLevelData)))
            {
                e.SetIsActive(v, on);
                if (changed) n++;
            }
            LastSet.GetOrCreateValue(v).Value = (int)set;
        }
        catch (Exception ex) { Log.Warn($"engine sets: {ex.Message}"); }
        return n;
    }

    /// <summary>
    /// Gives every controller its engines and says which to switch on or off. SetIsActive only takes effect at the end of the frame: a controller staged a moment ago still
    /// reads as off here. So the centre one is never told "off", nor "on" unless it reads on or is wanted lit (347 told it off at the start-up: 30 engines flew, no boostback),
    /// and the others are always told, also when they already read right.
    /// </summary>
    internal static List<(EngineController e, bool on, bool changed)> Plan(EngineController[] span, ClusterSet set, bool light, Func<Rocket, (double y, double z)> place, Action<EngineController> recompute)
    {
        var tell = new List<(EngineController, bool, bool)>();
        var rockets = new List<Rocket>();
        var places = new List<EngineChoice.Engine>();
        double my = 0, mz = 0;
        foreach (EngineController e in span)
        {
            int ring = Ring(e);
            if (ring < 0) continue;
            foreach (Rocket r in All(e))
            {
                var (y, z) = place(r);
                rockets.Add(r); my += y; mz += z;
                places.Add(new EngineChoice.Engine(y, z, ring, HealthOf(r)));
            }
        }
        my /= Math.Max(rockets.Count, 1); mz /= Math.Max(rockets.Count, 1);
        for (int i = 0; i < places.Count; i++) places[i] = places[i] with { Y = places[i].Y - my, Z = places[i].Z - mz };
        var burn = new Dictionary<Rocket, double>(ReferenceEqualityComparer.Instance);
        if (set is ClusterSet.Center3 or ClusterSet.Best5)
        {
            int[] pick = EngineChoice.Pick(places, set == ClusterSet.Center3 ? 3 : 5);
            double[] power = EngineChoice.Powers(places, pick);
            for (int k = 0; k < pick.Length; k++) burn[rockets[pick[k]]] = power[k];
        }
        else
            for (int i = 0; i < places.Count; i++)
                if (places[i].Health > 0 && (places[i].Ring < 2 || set == ClusterSet.All33)) burn[rockets[i]] = 1;
        foreach (EngineController e in span)
        {
            int ring = Ring(e);
            if (ring < 0) continue;
            Rocket[] all = All(e), now = Array.FindAll(all, burn.ContainsKey);
            // going out: its list stays as it is until it has (whole again, all ten would light for a step)
            if (now.Length == 0) { tell.Add((e, false, e.IsActive)); continue; }
            bool changed = false;
            foreach (Rocket r in all)
            {
                float s = burn.TryGetValue(r, out double p) ? (float)p : 0;
                if (Math.Abs(ShareOf(r) - s) < 1e-3) continue;
                if (s < 1) _any = true;
                Share.AddOrUpdate(r, new StrongBox<float>(s));
                changed = true;
            }
            if (!System.Linq.Enumerable.SequenceEqual(now, e.Rockets)) { e.Rockets = now; recompute(e); changed = true; }
            // told also when it is on already and its engines changed: KSA works out its gimbals again
            if (ring == 0 && !light) { if (changed && e.IsActive) tell.Add((e, true, true)); }
            else tell.Add((e, true, changed || !e.IsActive));
        }
        return tell;
    }

    /// <summary>The Raptors of the booster in this vehicle, or of the ship on it, and where each stands across the hull.</summary>
    public static List<(Rocket r, double y, double z)> Raptors(Vehicle v, bool booster)
    {
        var l = new List<(Rocket, double, double)>();
        var span = v.Parts.Own<EngineController>();
        for (int i = 0; i < span.Length; i++)
        {
            bool cluster = Ring(span[i]) >= 0;
            if (cluster != booster) continue;
            foreach (Rocket r in All(span[i]))
            {
                if (!booster && r.Parent?.FullPart?.Template.Id.StartsWith("KJV3_R3", StringComparison.Ordinal) != true) continue;
                var p = r.Parent!.PositionVehicleAsmb;
                l.Add((r, p.Y, p.Z));
            }
        }
        return l;
    }

    /// <summary>An engine is out (0), or a new one stands in its place (1).</summary>
    public static void Mend(Rocket r, double health)
    {
        Health.AddOrUpdate(r, new StrongBox<double>(health));
        Share.AddOrUpdate(r, new StrongBox<float>(health > 0 ? 1 : 0));
        _any = true;
    }

    /// <summary>None of this controller's engines works: it is not to be switched on.</summary>
    public static bool Dead(EngineController e)
    {
        if (!_any || e.Rockets.Length == 0) return false;
        foreach (Rocket r in e.Rockets) if (HealthOf(r) > 0) return false;
        return true;
    }

    /// <summary>
    /// This engine goes out now: no push, no flame, no propellant (user 12-27, B33: "sale plume y supongo que funciona igual" - it was only written down, and burned on until the
    /// next change of engines, on the way up for the whole burn). Its controller goes on with the others, or is switched off when there are none.
    /// </summary>
    internal static void Out(EngineController e, Rocket r, Action<EngineController, bool> tell, Action<EngineController> recompute)
    {
        Mend(r, 0);
        _ = All(e);                                             // the whole list is kept before it gets shorter
        Rocket[] left = Array.FindAll(e.Rockets, q => !ReferenceEquals(q, r));
        if (left.Length == e.Rockets.Length) return;
        if (left.Length == 0) { if (e.IsActive) tell(e, false); return; }
        e.Rockets = left;
        recompute(e);
        if (e.IsActive) tell(e, true);                          // KSA works out its gimbals again
    }
    public static void Out(Vehicle v, Rocket r)
    {
        var span = v.Parts.Own<EngineController>();
        for (int i = 0; i < span.Length; i++)
            if (Array.IndexOf(All(span[i]), r) >= 0)
            {
                Out(span[i], r, (e, on) => e.SetIsActive(v, on), static e => RocketControllerData.ComputeFromRockets(e.Rockets.AsSpan(), 0f, 101325f, 1f, out e.VacuumData, out e.SeaLevelData));
                return;
            }
        Mend(r, 0);
    }

    /// <summary>A Raptor of the ship: one engine, one part.</summary>
    internal static bool ShipRaptor(EngineController e) => Ring(e) < 0 && e.Parent?.FullPart?.Template.Id.StartsWith("KJV3_R3", StringComparison.Ordinal) == true;

    /// <summary>One that burns goes out for good, of the booster or of the ship. Its number from 1, 0 = none to take.</summary>
    public static int Fail(Vehicle v, Random rnd, Func<Rocket, double>? chance = null)
    {
        int number = 0, first = 0;
        var lit = new List<(Rocket r, int n)>();
        try
        {
            var span = v.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
                if (Ring(span[i]) >= 0 || ShipRaptor(span[i]))
                    foreach (Rocket r in All(span[i])) { number++; if (span[i].IsActive && HealthOf(r) > 0 && Array.IndexOf(span[i].Rockets, r) >= 0) lit.Add((r, number)); }
            if (lit.Count == 0) return 0;
            if (chance == null) { var one = lit[rnd.Next(lit.Count)]; Out(v, one.r); RaptorFx.Burst(one.r); return one.n; }
            foreach (var (r, n) in lit) if (rnd.NextDouble() < chance(r)) { Out(v, r); RaptorFx.Burst(r); first = first == 0 ? n : first; }
        }
        catch (Exception ex) { Log.Debug($"engine out: {ex.Message}"); }
        return first;
    }

    /// <summary>This one breaks, if it is on this vehicle and burns.</summary>
    public static bool Fail(Vehicle v, Rocket r)
    {
        try
        {
            if (HealthOf(r) <= 0) return false;
            var span = v.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
                if (span[i].IsActive && Array.IndexOf(span[i].Rockets, r) >= 0) { Out(v, r); RaptorFx.Burst(r); Util.Log.Warn($"'{v.Id}': a Raptor broke"); return true; }
        }
        catch (Exception ex) { Log.Debug($"engine out: {ex.Message}"); }
        return false;
    }

    /// <summary>The set that stays lit while the ship leaves, and the throttle that makes it push as the centre 3 at `three` (no harder: the ship is a few metres off).</summary>
    public static (ClusterSet set, double throttle) Parting(double three)
    {
        var c = Config.Current.Starship;
        return c.RealEngineSequence && c.FlipEngines == ClusterSet.Best5 ? (ClusterSet.Best5, three * 3 / 5) : (ClusterSet.Center3, three);
    }

    public static string Name(ClusterSet s) => s switch
    {
        ClusterSet.Center3 => "3 centre",
        ClusterSet.Inner13 => "13 (centre + inner ring)",
        ClusterSet.Best5 => "5 (the healthiest)",
        _ => "all 33",
    };

    /// <summary>A controller that is off, with the short list an autopilot left it: whole again, or the pilot would light two of the ten.</summary>
    private static void Mend(Vehicle v)
    {
        var span = v.Parts.Own<EngineController>();
        for (int i = 0; i < span.Length; i++)
        {
            EngineController e = span[i];
            if (Ring(e) < 0 || e.IsActive) continue;
            Rocket[] good = Array.FindAll(All(e), r => HealthOf(r) > 0);
            if (good.Length == 0 || good.Length == e.Rockets.Length) continue;
            LastSet.Remove(v);
            foreach (Rocket r in good) Share.AddOrUpdate(r, new StrongBox<float>(1));
            e.Rockets = good;
            RocketControllerData.ComputeFromRockets(good.AsSpan(), 0f, 101325f, 1f, out e.VacuumData, out e.SeaLevelData);
        }
    }

    /// <summary>
    /// Every frame, every vehicle: without a KittenJeb autopilot flying it, a cluster's inner ring follows its outer
    /// ring (vehicles saved before the ring existed have no staging for it; a pilot staging by hand gets all 33).
    /// </summary>
    public static void Update(Vehicle v)
    {
        try
        {
            Untrim(KsaBridge.Now);
            try { EngineVoices.Update(v, Chosen(v)); } catch (Exception ex) { Log.Debug($"engine sound: {ex.Message}"); }
            if (Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind is DriverKind.Ascent or DriverKind.Landing) return;
            // just let go by its ship, LAND comes in a moment: the 5 stay lit (this put the two inner ones out for half a second, user 12-27)
            if (Parted.TryGetValue(v, out var till) && KsaBridge.Now < till.Value) return;
            var g = Read(v);
            if (_any && g.Middle > 0) Mend(v);
            if (g.Middle == 0 || g.Outer == 0 || g.MiddleOn == g.OuterOn) return;
            Set(v, g.OuterOn ? ClusterSet.All33 : ClusterSet.Center3);
        }
        catch { }
    }
}
