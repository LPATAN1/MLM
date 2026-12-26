using System;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;

namespace KittenJeb.Game;

internal static class LightShadows
{
    [ThreadStatic] private static bool _noShadow;
    [ThreadStatic] private static int _exhaustIndex;
    private const int ExhaustShadowEvery = 9, ExhaustAllUpTo = 13;      // 13: the booster's boostback and landing burns, the ships' six

    private const float BigBellM = 0.9f;
    [ThreadStatic] private static System.Collections.Generic.List<float>? _radii;     // the exit radii, in the order UpdateExhaustLights goes through them
    [ThreadStatic] private static bool _bigBell;

    private sealed class Lit { public int Now, Last; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, Lit> LitOf = new();

    public static void Apply(Harmony harmony)
    {
        try
        {
            var create = AccessTools.Method(typeof(ClusteredLightSystem), nameof(ClusteredLightSystem.CreateLightInstance));
            var partLights = AccessTools.Method(typeof(LightModule), nameof(LightModule.UpdateRenderData));
            var exhaustAll = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.UpdateExhaustLights));
            var exhaustOne = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.UpdateExhaustLight));
            if (create == null || partLights == null || exhaustAll == null || exhaustOne == null) { Log.Warn("light shadows: target not found"); return; }
            harmony.Patch(create, prefix: new HarmonyMethod(typeof(LightShadows), nameof(CreatePrefix)));
            harmony.Patch(partLights, prefix: new HarmonyMethod(typeof(LightShadows), nameof(PartLightPrefix)),
                finalizer: new HarmonyMethod(typeof(LightShadows), nameof(Clear)));
            harmony.Patch(exhaustAll, prefix: new HarmonyMethod(typeof(LightShadows), nameof(ExhaustAllPrefix)));
            harmony.Patch(exhaustOne, prefix: new HarmonyMethod(typeof(LightShadows), nameof(ExhaustOnePrefix)),
                finalizer: new HarmonyMethod(typeof(LightShadows), nameof(Clear)));
            Log.Info($"light shadows: ground equipment lights unshadowed, 1 in {ExhaustShadowEvery} exhaust lights shadowed over {ExhaustAllUpTo} engines, all of them up to that");
        }
        catch (Exception ex)
        {
            Log.Error("light shadows: hooking failed", ex);
        }
    }

    private static bool CreatePrefix(ref Light inLight)
    {
        if (_bigBell)
        {
            float k = (float)Config.Current.Starship.BigBellLight;
            if (k <= 0) return false;
            inLight.Intensity *= k;
        }
        if (_noShadow) inLight.Flags &= ~(ELightFlags.CastsShadows | ELightFlags.SoftShadows);
        return true;
    }

    private static void PartLightPrefix(LightModule __instance)
    {
        string id = __instance.Parent?.FullPart?.Template?.Id ?? __instance.Parent?.Template?.Id ?? "";
        _noShadow = id.StartsWith("KJGSE_", StringComparison.Ordinal);
    }

    private static void ExhaustAllPrefix(Vehicle __instance)
    {
        _exhaustIndex = 0;
        Lit l = LitOf.GetOrCreateValue(__instance);
        l.Last = l.Now;
        l.Now = 0;
        var radii = _radii ??= new();
        radii.Clear();
        try
        {
            var e = __instance.Parts.RocketNozzles.ModulesAndAllStates.GetEnumerator();
            while (e.MoveNext())
            {
                var n = e.Current;
                if (n.FxState.ExhaustLight && n.FxState.VolumetricExhaust != null) radii.Add(n.FxState.VolumetricExhaust.LastPlumeData.NozzleExitRadius);
            }
        }
        catch { radii.Clear(); }
    }

    private static void ExhaustOnePrefix(Vehicle __instance, bool inIsActive)
    {
        Lit l = LitOf.GetOrCreateValue(__instance);
        if (inIsActive) l.Now++;
        _bigBell = _radii != null && _exhaustIndex < _radii.Count && _radii[_exhaustIndex] > BigBellM;
        _noShadow = _exhaustIndex++ % ExhaustShadowEvery != 0 && System.Math.Max(l.Last, l.Now) > ExhaustAllUpTo;
    }

    private static Exception? Clear(Exception? __exception)
    {
        _noShadow = false;
        _bigBell = false;
        return __exception;
    }
}
