using System;
using System.Collections.Generic;
using System.Threading;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA decides every frame whether any two physics bubbles must merge (VehicleUpdateTask.MergeBubbles): a loop over every
/// pair of bubbles, and inside it PhysicsBubble.FindRailsCoastingOrbit() is called again for the second bubble of each
/// pair - with 500 satellites ~125,000 pairs, ~250,000 calls a frame (KPROF 10-14: 730,000 a second at 6 fps). The
/// answer does not change during that loop, so it is computed once per bubble per MergeBubbles and reused. Only on the
/// thread running MergeBubbles and only while it runs; nothing else in KSA's merge logic changes.
/// </summary>
internal static class BubbleMergeCache
{
    private static readonly Dictionary<PhysicsBubble, Orbit?> Cache = new(ReferenceEqualityComparer.Instance);
    private static int _thread = -1;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var merge = AccessTools.Method(typeof(VehicleUpdateTask), "MergeBubbles");
            var find = AccessTools.Method(typeof(PhysicsBubble), nameof(PhysicsBubble.FindRailsCoastingOrbit), Type.EmptyTypes);
            if (merge == null || find == null) { Log.Warn("bubble merge cache: KSA methods not found"); return; }
            harmony.Patch(merge, prefix: new HarmonyMethod(typeof(BubbleMergeCache), nameof(MergePrefix)),
                finalizer: new HarmonyMethod(typeof(BubbleMergeCache), nameof(MergeFinalizer)));
            harmony.Patch(find, prefix: new HarmonyMethod(typeof(BubbleMergeCache), nameof(FindPrefix)),
                postfix: new HarmonyMethod(typeof(BubbleMergeCache), nameof(FindPostfix)));
            Log.Info("bubble merge cache: on");
        }
        catch (Exception ex)
        {
            Log.Error("bubble merge cache: hooking failed", ex);
        }
    }

    private static void MergePrefix()
    {
        Cache.Clear();
        _thread = Environment.CurrentManagedThreadId;
    }

    private static Exception? MergeFinalizer(Exception? __exception)
    {
        _thread = -1;
        Cache.Clear();
        return __exception;
    }

    private static bool FindPrefix(PhysicsBubble __instance, ref Orbit? __result)
    {
        if (_thread != Environment.CurrentManagedThreadId) return true;
        if (!Cache.TryGetValue(__instance, out var o)) return true;
        __result = o;
        return false;
    }

    private static void FindPostfix(PhysicsBubble __instance, Orbit? __result)
    {
        if (_thread != Environment.CurrentManagedThreadId) return;
        Cache[__instance] = __result;
    }
}
