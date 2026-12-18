using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA's structural failure (PhysicsBubble.DetectStructuralFailure) breaks a whole vehicle when its filtered g load passes
/// VehicleStructuralLimits.EffectiveMaxGLoad(bounding radius): 50 g for a 5 m vehicle, falling with size to a floor of
/// 5 g, so a 70 m Super Heavy may not pass 5 g. A real booster's empty steel tanks take more than that, and 6067's thinner
/// atmosphere at 20-30 km made the re-entry peak 6.8 g (12-12, booster destroyed at 18.4 km; October peaked under 5 g).
/// Vehicles with our flaps or grid fins (Starships, boosters, HLS, depot) get Config.Starship.StarshipMaxGLoad as a floor;
/// every other vehicle keeps KSA's rule. The same limit feeds KSA's "close to its maximum g-force load" alert.
/// </summary>
internal static class StructuralLimits
{
    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(PhysicsBubble), "DetectStructuralFailure");
            if (m == null) { Log.Info("structure: PhysicsBubble.DetectStructuralFailure not found - KSA's g limit stays"); return; }
            h.Patch(m, transpiler: new HarmonyMethod(typeof(StructuralLimits), nameof(Transpiler)));
            Log.Info($"structure: Starship vehicles hold at least {Config.Current.Starship.StarshipMaxGLoad:0.#} g before KSA breaks them");
        }
        catch (Exception ex) { Log.Error("structure: hook failed", ex); }
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
    {
        var limit = AccessTools.Method(typeof(VehicleStructuralLimits), nameof(VehicleStructuralLimits.EffectiveMaxGLoad));
        var ours = AccessTools.Method(typeof(StructuralLimits), nameof(MaxGLoad));
        int n = 0;
        foreach (var c in code)
        {
            yield return c;
            if (c.Calls(limit))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);   // static method: arg 0 = VehicleUpdateState
                yield return new CodeInstruction(OpCodes.Call, ours);
                n++;
            }
        }
        if (n != 1) Log.Warn($"structure: expected 1 g-limit call, patched {n}");
    }

    private static double MaxGLoad(double ksaLimit, VehicleUpdateState state)
    {
        try
        {
            Vehicle? v = state.ReadOnlyVehicle;
            // a tower we hold fixed to the ground feels only its contacts with the terrain mesh, not loads of its own: KSA blew it
            // up under a booster 60 m from the arms (12-17, "GroundImpact")
            if (v != null && Tower.IsAnchored(v)) return double.MaxValue;
            if (v != null && (Flaps.Get(v) != null || GridFins.Get(v)?.HasFins == true))
                return Math.Max(ksaLimit, Config.Current.Starship.StarshipMaxGLoad);
        }
        catch { }
        return ksaLimit;
    }
}
