using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA's flight mouse-over highlight (Vehicle.UpdateHighlight) casts the cursor ray against every subpart's full render
/// mesh, triangle by triangle, every frame. the old tower set tower and launch mount: ~370 ms of each second (KPROF 10-09). For
/// ground equipment the answer is reused for 0.2 s (highlight a few frames late on the tower). Only inside the flight
/// highlight: the editor's own ray casts are untouched.
/// </summary>
internal static class GroundPick
{
    private sealed class Hit
    {
        public long At;
        public bool Result;
        public double Min, Max;
        public double3 NearPos, NearN, FarPos, FarN;
        public Part? Closest, Farthest;
    }

    private static readonly ConditionalWeakTable<Part, Hit> Cache = new();
    private static readonly long Ttl = Stopwatch.Frequency / 5;
    [ThreadStatic] private static bool _inHighlight;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var hl = AccessTools.Method(typeof(Vehicle), "UpdateHighlight");
            var rc = AccessTools.Method(typeof(Part), nameof(Part.RayCastEgo));
            if (hl == null || rc == null) { Log.Warn("ground pick: target not found"); return; }
            harmony.Patch(hl, prefix: new HarmonyMethod(typeof(GroundPick), nameof(HighlightPrefix)),
                finalizer: new HarmonyMethod(typeof(GroundPick), nameof(HighlightFinalizer)));
            harmony.Patch(rc, prefix: new HarmonyMethod(typeof(GroundPick), nameof(RayPrefix)),
                postfix: new HarmonyMethod(typeof(GroundPick), nameof(RayPostfix)));
            Log.Info("ground pick: tower / launch mount mouse-over ray casts reused for 0.2 s");
        }
        catch (Exception ex)
        {
            Log.Error("ground pick: hooking failed", ex);
        }
    }

    private static void HighlightPrefix() => _inHighlight = true;

    private static Exception? HighlightFinalizer(Exception? __exception)
    {
        _inHighlight = false;
        return __exception;
    }

    private static bool Ground(Part p)
    {
        string id = p.Template?.Id ?? "";
        return id.StartsWith("KJGSE_", StringComparison.Ordinal);
    }

    private static bool RayPrefix(Part __instance, ref bool __result, out double minDistance, out double maxDistance,
        out double3 nearIntersectionPositionAsmb, out double3 nearIntersectionNormalAsmb, out double3 farIntersectionPositionAsmb,
        out double3 farIntersectionNormalAsmb, out Part? closestSubPart, out Part? farthestSubPart, out bool __state)
    {
        minDistance = double.MaxValue;
        maxDistance = double.MinValue;
        nearIntersectionPositionAsmb = nearIntersectionNormalAsmb = farIntersectionPositionAsmb = farIntersectionNormalAsmb = double3.Zero;
        closestSubPart = farthestSubPart = null;
        __state = false;
        if (!_inHighlight || !Ground(__instance)) return true;
        __state = true;
        if (Cache.TryGetValue(__instance, out var h) && Stopwatch.GetTimestamp() - h.At < Ttl)
        {
            __result = h.Result;
            minDistance = h.Min;
            maxDistance = h.Max;
            nearIntersectionPositionAsmb = h.NearPos;
            nearIntersectionNormalAsmb = h.NearN;
            farIntersectionPositionAsmb = h.FarPos;
            farIntersectionNormalAsmb = h.FarN;
            closestSubPart = h.Closest;
            farthestSubPart = h.Farthest;
            return false;
        }
        return true;
    }

    private static void RayPostfix(Part __instance, bool __result, double minDistance, double maxDistance,
        double3 nearIntersectionPositionAsmb, double3 nearIntersectionNormalAsmb, double3 farIntersectionPositionAsmb,
        double3 farIntersectionNormalAsmb, Part? closestSubPart, Part? farthestSubPart, bool __state, bool __runOriginal)
    {
        if (!__state || !__runOriginal) return;
        var h = Cache.GetOrCreateValue(__instance);
        h.At = Stopwatch.GetTimestamp();
        h.Result = __result;
        h.Min = minDistance;
        h.Max = maxDistance;
        h.NearPos = nearIntersectionPositionAsmb;
        h.NearN = nearIntersectionNormalAsmb;
        h.FarPos = farIntersectionPositionAsmb;
        h.FarN = farIntersectionNormalAsmb;
        h.Closest = closestSubPart;
        h.Farthest = farthestSubPart;
    }
}
