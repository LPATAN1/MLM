using System;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;

namespace KittenJeb.Game;

/// <summary>
/// KSA gives every part light and every engine exhaust light a soft shadow (hard-coded), and each shadowed point light
/// renders the scene around it into a cube map. the launch tower set brings 66 point lights (tower work lights, mount, chopsticks,
/// ship QD) and a Super Heavy 33 exhaust lights a few metres apart, all next to the tower and launch mount geometry:
/// light-system shadows cost ~10 fps at the pad (10-09: 21 -> 33 fps with them all off). Here:
/// - ground equipment lights keep lighting exactly as before, without a shadow (small work lights, 32 m range);
/// - with more than ExhaustAllUpTo engines lit only every 9th exhaust light casts a shadow (4 of 33, spread over the cluster): 33 soft
///   shadows from almost the same point look like one. With fewer, all of them: the shadow is what keeps the light inside its bell. KSA's
///   light sits 10 cm past the exit, 2 m of range; without a shadow it lit the bell's outside white through the wall (user 12-16, photos: two of
///   the HLS's three RVacs glowing outside, "a veces bien a veces mal": the one good one was the 1 in 9).
/// - a big bell (the vacuum Raptors, over BigBellM of exit radius) gets no exhaust light at all (Config.Starship.BigBellLight, 0 = none): the
///   glow outside came back in the lunar braking (12-16 18:49, the ship's outside lights on). KSA has 25 shadows for every light in the scene,
///   given by intensity x range2 / distance2, and these lights reach only 2 m; whether that is all of it is not proven (with its normals right
///   the outside should not be lit from the exit at all). The fire inside the bell is the plume's own volume and stays.
/// </summary>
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
