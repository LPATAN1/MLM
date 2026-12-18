using System;
using System.Collections.Concurrent;
using System.Reflection;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA recomputes a part's bounding box (Part.UpdateBounds) on every physics step one of its keyframe animations moves,
/// by transforming EVERY vertex of EVERY subpart mesh. the old tower set launch mount is hundreds of thousands of vertices: while
/// its hold-downs retracted, that alone took ~900 ms of each second (KPROF 10-09: 8 fps). For ground equipment the box
/// is computed exactly the first time (KSA rests vehicles on it at spawn); afterwards each mesh's own box (computed
/// once) is transformed by its 8 corners - the same or slightly larger box, a few hundred operations.
/// </summary>
internal static class FastBounds
{
    private static readonly ConcurrentDictionary<MeshReference, (double3 min, double3 max)> MeshBoxes = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Part, object> Exact = new();
    private static MethodInfo? _accumulate;
    private static readonly object Marker = new();
    private static int _diag;

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? m = AccessTools.Method(typeof(Part), nameof(Part.UpdateBounds));
            _accumulate = AccessTools.Method(typeof(Part), "AccumulateMeshBounds");
            if (m == null || _accumulate == null) { Log.Warn("fast bounds: target not found"); return; }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(FastBounds), nameof(Prefix)));
            Log.Info("fast bounds: ground equipment bounding boxes from cached mesh boxes while animating");
        }
        catch (Exception ex)
        {
            Log.Error("fast bounds: hooking failed", ex);
        }
    }

    private static bool IsGroundEquipment(Part p)
    {
        string id = p.Template?.Id ?? "";
        return id.StartsWith("KJGSE_", StringComparison.Ordinal);
    }

    private static bool Prefix(Part __instance)
    {
        try
        {
            if (!IsGroundEquipment(__instance)) return true;
            // first time: KSA's exact box (spawn placement rests on it)
            if (Exact.TryAdd(__instance, Marker)) return true;
            var partBox = Box(__instance, inVehicleAsmb: false);
            if (partBox.min.X > partBox.max.X) return true;
            if (_diag < 12)
            {
                _diag++;
                var ex = __instance.BoundingBoxPartAsmb;
                Log.Info($"fast bounds {__instance.Template?.Id}: exact {ex.Min} .. {ex.Max} | fast {partBox.min} .. {partBox.max} | radius {__instance.Radius:0.0}");
            }
            __instance.BoundingBoxPartAsmb = partBox;
            double a = partBox.min.LengthSquared(), b = partBox.max.LengthSquared();
            __instance.RadiusSquared = Math.Max(a, b);
            __instance.Radius = Math.Sqrt(__instance.RadiusSquared);
            __instance.BoundingBoxVehicleAsmb = Box(__instance, inVehicleAsmb: true);
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static (double3 min, double3 max) Box(Part part, bool inVehicleAsmb)
    {
        var min = new double3(double.MaxValue);
        var max = new double3(double.MinValue);
        ReadOnlySpan<Part> subs = part.SubParts;
        for (int i = 0; i < subs.Length; i++)
        {
            Part sp = subs[i];
            Span<MeshViewModule> views = sp.Modules.Get<MeshViewModule>();
            if (views.IsEmpty) continue;
            double4x4 t = inVehicleAsmb ? sp.MatrixAsmb2VehicleAsmb : sp.MatrixAsmb2ParentAsmb;
            foreach (MeshViewModule mv in views)
            {
                if (mv.MeshView == null) continue;
                var (lo, hi) = MeshBoxes.GetOrAdd(mv.MeshView, MeshBox);
                if (lo.X > hi.X) continue;
                for (int c = 0; c < 8; c++)
                {
                    double3 corner = new((c & 1) != 0 ? hi.X : lo.X, (c & 2) != 0 ? hi.Y : lo.Y, (c & 4) != 0 ? hi.Z : lo.Z);
                    double3 w = corner.Transform(t);
                    min = new double3(Math.Min(min.X, w.X), Math.Min(min.Y, w.Y), Math.Min(min.Z, w.Z));
                    max = new double3(Math.Max(max.X, w.X), Math.Max(max.Y, w.Y), Math.Max(max.Z, w.Z));
                }
            }
        }
        return (min, max);
    }

    /// <summary>The mesh's own box, once, through KSA's vertex loop with an identity transform.</summary>
    private static (double3 min, double3 max) MeshBox(MeshReference mesh)
    {
        var bounds = (Min: new double3(double.MaxValue), Max: new double3(double.MinValue));
        object[] args = { mesh, float4x4.Identity, bounds };
        _accumulate!.Invoke(null, args);
        var r = ((double3 Min, double3 Max))args[2];
        return (r.Min, r.Max);
    }
}
