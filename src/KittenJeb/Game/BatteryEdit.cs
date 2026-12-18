using System;
using System.Collections.Generic;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Changing a vehicle's battery charge from our code (KSA 6067). A flown vehicle's modules are stepped in a task that copies
/// the states at its start and writes its copy back over them in PartTree.UpdateFromTaskResults (StateList.UpdateBulkStates):
/// a charge written straight into the states between the two was thrown away (12-14: "batteryset=0.5" logged, the HLS stayed
/// at 0 %; the same for battery=1, the HLS power draws and the StarAnt's charging). The changes wait here and are written right
/// after the task's results are taken in, before the next step copies the states. A vehicle not stepped (no results for 1 s)
/// gets them written straight.
/// </summary>
internal static class BatteryEdit
{
    private sealed class Pending
    {
        public Vehicle V = null!;
        public double Set = -1;      // a fraction of the capacity to set, or -1
        public double Delta;         // joules to add (+) or take (-), after the set
        public double Since;         // wall clock of the oldest change waiting
    }

    private static readonly Dictionary<PartTree, Pending> Waiting = new();
    private static readonly object Gate = new();
    private static double Now => Environment.TickCount64 / 1000.0;

    public static void Apply(Harmony h)
    {
        var m = AccessTools.Method(typeof(PartTree), "UpdateFromTaskResults");
        if (m == null) { Log.Warn("battery edit: PartTree.UpdateFromTaskResults not found - charge changes written straight"); return; }
        h.Patch(m, postfix: new HarmonyMethod(typeof(BatteryEdit), nameof(AfterResults)));
        Log.Info("battery edit: charge changes written after the vehicle step's results");
    }

    private static ModuleStateful<Battery, BatteryState, EmptyStruct, EmptyStruct>.StateList? Bats(PartTree tree) =>
        tree.States.TryGetTypeList(out ModuleStateful<Battery, BatteryState, EmptyStruct, EmptyStruct>.StateList b) ? b : null;

    /// <summary>The charge now and the capacity (J), counting the changes still waiting.</summary>
    public static (double charge, double cap) Of(Vehicle v)
    {
        double ch = 0, cap = 0;
        if (Bats(v.Parts) is not { } bats) return (0, 0);
        foreach (Battery b in v.Parts.Modules.Get<Battery>())
        {
            cap += b.MaximumCapacity.Value();
            ch += bats.GetState(b).Charge.Value();
        }
        lock (Gate)
            if (Waiting.TryGetValue(v.Parts, out var p))
            {
                if (p.Set >= 0) ch = cap * p.Set;
                ch = Math.Clamp(ch + p.Delta, 0, cap);
            }
        return (ch, cap);
    }

    /// <summary>Sets the batteries to a fraction of their capacity.</summary>
    public static void Set(Vehicle v, double fraction)
    {
        Write(v.Parts, Math.Clamp(fraction, 0, 1), 0);           // (kept if the vehicle is not stepped)
        lock (Gate)
        {
            var p = Get(v);
            p.Set = Math.Clamp(fraction, 0, 1);
            p.Delta = 0;
        }
    }

    /// <summary>Adds (+) or takes (-) energy; returns what the batteries could give or take (J, as signed).</summary>
    public static double Add(Vehicle v, double joules)
    {
        var (ch, cap) = Of(v);
        double d = Math.Clamp(joules, -ch, cap - ch);
        if (d == 0) return 0;
        lock (Gate) Get(v).Delta += d;
        Flush(v);
        return d;
    }

    private static Pending Get(Vehicle v)
    {
        if (!Waiting.TryGetValue(v.Parts, out var p)) Waiting[v.Parts] = p = new Pending { V = v, Since = Now };
        return p;
    }

    /// <summary>A vehicle whose step results have not come for a second (not stepped): written straight.</summary>
    private static void Flush(Vehicle v)
    {
        Pending? p;
        lock (Gate)
        {
            if (!Waiting.TryGetValue(v.Parts, out p) || Now - p.Since < 1.0) return;
            Waiting.Remove(v.Parts);
        }
        Write(v.Parts, p.Set, p.Delta);
    }

    private static void AfterResults(PartTree __instance)
    {
        Pending? p;
        lock (Gate)
        {
            if (Waiting.Count == 0 || !Waiting.TryGetValue(__instance, out p)) return;
            Waiting.Remove(__instance);
        }
        try { Write(__instance, p.Set, p.Delta); }
        catch (Exception ex) { Log.Debug($"battery edit: {ex.Message}"); }
    }

    private static void Write(PartTree tree, double set, double delta)
    {
        if (Bats(tree) is not { } bats) return;
        foreach (Battery b in tree.Modules.Get<Battery>())
        {
            ref BatteryState st = ref bats.GetModuleAndAllMutableStatesForInitialization(b).State;
            double cap = b.MaximumCapacity.Value();
            double c = set >= 0 ? cap * set : st.Charge.Value();
            if (delta > 0) { double put = Math.Min(cap - c, delta); c += put; delta -= put; }
            else if (delta < 0) { double take = Math.Min(c, -delta); c -= take; delta += take; }
            st.Charge = new Joules((float)c);
        }
    }
}
