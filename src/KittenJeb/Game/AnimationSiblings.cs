using System;
using System.Reflection;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KeyframeAnimationModule.ApplyAnimationTransforms poses the subparts its clip animates and puts EVERY other subpart
/// of its parent back to its rest pose. With two clips on one parent (the old tower parts Mechazilla: left and right chopstick both
/// on the trolley) each one undid the other on every step: the arms jumped back and forth ("a trompicones"). Here a
/// subpart that another clip of the same parent animates is left alone. Parents with a single clip, and the solar
/// tracking case (supplemental rotation), run KSA's own code.
/// </summary>
internal static class AnimationSiblings
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? m = AccessTools.Method(typeof(KeyframeAnimationModule), nameof(KeyframeAnimationModule.ApplyAnimationTransforms));
            if (m == null) { Log.Warn("animation siblings: target not found"); return; }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(AnimationSiblings), nameof(Prefix)));
            Log.Info("animation siblings: several clips on one subpart no longer reset each other");
        }
        catch (Exception ex)
        {
            Log.Error("animation siblings: hooking failed", ex);
        }
    }

    private static bool Prefix(KeyframeAnimationModule __instance, float time, doubleQuat? supplementalRotation)
    {
        try
        {
            if (supplementalRotation.HasValue) return true;
            Part parent = __instance.Parent;
            var clips = parent.Modules.Get<KeyframeAnimationModule>();
            if (clips.Length < 2) return true;
            var lookup = __instance.Shared.PartLookup;
            foreach (Part part in parent.SubParts)
            {
                if (lookup.TryGetValue(part.Id, out var animated))
                {
                    float4x4 matrix = __instance.Shared.EvaluateWorldMatrix(animated, time);
                    float4x4.Decompose(matrix, out var scale, out var rotation, out var translation);
                    part.PositionParentAsmb = double3.Unpack(in translation);
                    part.Asmb2ParentAsmb = doubleQuat.Unpack(in rotation);
                    part.Scale = double3.Unpack(in scale);
                    continue;
                }
                bool other = false;
                foreach (KeyframeAnimationModule c in clips)
                    if (c != __instance && c.Shared.PartLookup.ContainsKey(part.Id)) { other = true; break; }
                if (other) continue;                          // the other clip owns it: keep its pose
                part.PositionParentAsmb = part.PositionParentAsmbSafe;
                part.Asmb2ParentAsmb = part.Asmb2ParentAsmbSafe;
            }
            parent.UpdateBounds();
            foreach (ColliderModule col in parent.FullPart.SubtreeModules.Get<ColliderModule>())
                col.NeedsColliderUpdate = true;
            return false;
        }
        catch
        {
            return true;
        }
    }
}
