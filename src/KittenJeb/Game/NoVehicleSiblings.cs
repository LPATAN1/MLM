using System.Threading;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Every trajectory of every vehicle walks all the children of its body looking for encounters, and PatchedConic.IsEncounterCandidate throws out each vehicle on its first line:
/// with N vehicles on the Moon, N x N calls for nothing, every step, on rails too (KPROF 11-05: 700 parked StarAnts, 5.8 million calls a second, 12 fps). Those two loops get the
/// list without the vehicles. Same result for everyone, as a vehicle could never be an encounter.
/// </summary>
internal static class NoVehicleSiblings
{
    private sealed class Entry { public int Count = -1; public CopyOnWriteList<IOrbiter> List = new(); }   // KSA 6067: Children is a CopyOnWriteList

    private static readonly ConcurrentDictionary<IParentBody, Entry> Cache = new();

    public static void Apply(Harmony h)
    {
        var transpiler = new HarmonyMethod(typeof(NoVehicleSiblings), nameof(Transpiler));
        foreach (var (type, name) in new[] { (typeof(FlightPlan), "CalculateConicPatch"), (typeof(PatchedConic), nameof(PatchedConic.ScanForEncounters)) })
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(type))
            {
                if (m.Name != name) continue;
                try { h.Patch(m, transpiler: transpiler); }
                catch (Exception ex) { Log.Error($"siblings: could not patch {name}", ex); }
            }
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
    {
        MethodInfo getter = AccessTools.PropertyGetter(typeof(IParentBody), nameof(IParentBody.Children));
        MethodInfo mine = AccessTools.Method(typeof(NoVehicleSiblings), nameof(Filtered));
        int n = 0;
        foreach (CodeInstruction i in code)
        {
            if (i.Calls(getter))
            {
                n++;
                yield return new CodeInstruction(OpCodes.Call, mine) { labels = i.labels, blocks = i.blocks };
            }
            else yield return i;
        }
        Log.Info($"siblings: {original.Name}, {n} loop(s) without vehicles");
    }

    /// <summary>Called from worker threads. A new list only when the number of children changes; the bodies among them do not change.</summary>
    public static CopyOnWriteList<IOrbiter> Filtered(IParentBody body)
    {
        CopyOnWriteList<IOrbiter> all = body.Children;
        Entry e = Cache.GetOrAdd(body, _ => new Entry());
        if (Volatile.Read(ref e.Count) == all.Count) return e.List;
        try
        {
            var list = new CopyOnWriteList<IOrbiter>();
            ReadOnlySpan<IOrbiter> snap = all.AsSpan();   // one snapshot: Count and items agree
            int count = snap.Length;
            for (int i = 0; i < count; i++)
                if (snap[i] is not Vehicle) list.Add(snap[i]);
            e.List = list;
            Volatile.Write(ref e.Count, count);
            return list;
        }
        catch
        {
            return all;
        }
    }
}
