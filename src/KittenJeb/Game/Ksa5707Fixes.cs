using System;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA 2026.10.25.5707 falls over on two settings this install has always had, even with no mods at all (measured 11-03). The user's
/// settings stay as they were (user: "todo igual"), so the two faults are stopped here:
/// groundClutter = false: PlanetRenderer.RenderClutterDepthNormalPrePass uses the clutter renderer that was then never built.
/// startGameType = "Sandbox": the first frames ask the height of terrain whose height map is not loaded yet: divide by zero.
/// </summary>
internal static class Ksa5707Fixes
{
    public static void Apply(Harmony h)
    {
        try
        {
            h.Patch(AccessTools.Method(typeof(PlanetRenderer), "RenderClutterDepthNormalPrePass"), prefix: new HarmonyMethod(typeof(Ksa5707Fixes), nameof(ClutterPrefix)));
            h.Patch(AccessTools.Method(typeof(Camera), nameof(Camera.TryGetSurfaceClampPositionEcl)), finalizer: new HarmonyMethod(typeof(Ksa5707Fixes), nameof(ClampFinalizer)));
            // the same divide, inlined into OnFrameCelestials: there the camera clamp's finalizer never sees it
            h.Patch(AccessTools.Method(typeof(Program), "OnFrameCelestials"), finalizer: new HarmonyMethod(typeof(Ksa5707Fixes), nameof(CelestialsFinalizer)));
            h.Patch(AccessTools.Method(typeof(GroundClutterPlacementData), "PopulateLaunchPadExclusionZones"), prefix: new HarmonyMethod(typeof(Ksa5707Fixes), nameof(PadZonesPrefix)));
            Log.Info("KSA 5707 fixes: clutter pre-pass, camera clamp, celestials frame and clutter pad zones on");
        }
        catch (Exception ex) { Log.Error("KSA 5707 fixes: hooking failed", ex); }
    }

    private static bool ClutterPrefix(PlanetRenderer __instance) => __instance.GroundClutterRenderer != null;

    private static bool _padZonesLogged;

    /// <summary>KSA 6067 GroundClutterPlacementData.PopulateLaunchPadExclusionZones throws "More launch sites than allocated for" as soon
    /// as 6 pads are counted and ANY location follows them - Earth has exactly 6 stock pads and our 16 comms ground stations come after
    /// them, so every player with ground clutter on crashed at start-up (player report 12-20; this install has clutter off). Same zones,
    /// only real pads counted, extra pads beyond 6 skipped instead of thrown.</summary>
    private static bool PadZonesPrefix(Celestial ____celestial, ref GroundClutterGpuResources.ExclusionZoneArray zones)
    {
        try
        {
            int i = 0, skipped = 0;
            CelestialTemplate? body = ____celestial?.BodyTemplate;
            if (body != null && ____celestial != null)
                foreach (LocationReference location in body.Locations)
                {
                    if (location is not LandmarkReference { IsLaunchPad: not false } pad) continue;
                    StaticObject? so = pad.GetStaticObject();
                    if (so == null || so.FootprintRadius <= 0.0) continue;
                    if (i >= 6) { skipped++; continue; }
                    zones[i] = new float4(float3.Pack(pad.ForwardCcf), (float)((so.FootprintRadius + 50.0) / ____celestial.MeanRadius));
                    i++;
                }
            for (; i < 6; i++) zones[i] = float4.Zero;
            if (!_padZonesLogged || skipped > 0) { _padZonesLogged = true; Log.Info($"KSA fixes: clutter pad zones on {____celestial?.Id}{(skipped > 0 ? $", {skipped} pad(s) past the 6 KSA allows left without a clear circle" : "")}"); }
            return false;
        }
        catch (Exception ex) { Log.Error("KSA fixes: clutter pad zones failed, KSA's own runs", ex); return true; }
    }

    private static int _celestialDivides;

    /// <summary>Skips what was left of that frame's celestials. Counted in the log: a count that keeps climbing means it is not only the first frames.</summary>
    private static Exception? CelestialsFinalizer(Exception? __exception)
    {
        if (__exception is not DivideByZeroException) return __exception;
        _celestialDivides++;
        if (_celestialDivides is 1 or 10 or 100 or 1000 or 10000) Log.Warn($"KSA 5707 fixes: OnFrameCelestials divide by zero, {_celestialDivides} so far");
        return null;
    }

    private static Exception? ClampFinalizer(Exception? __exception, ref bool __result)
    {
        if (__exception is DivideByZeroException) { __result = false; return null; }
        return __exception;
    }
}
