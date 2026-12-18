using System;
using System.Reflection;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Mach diamonds on every engine of a tight cluster. KSA merges touching plumes into one group plume and, from the
/// point where two plumes meet (at least 4 nozzle radii out), fades each engine's own plume and its Mach diamonds out
/// (ExhaustHierarchy.UpdateContactStations). On a Super Heavy the Raptors sit so close that they meet right at the
/// nozzles: one big plume, no diamonds per engine. Here each engine keeps its own plume and diamonds for at least
/// Config.PlumeDiamondRadii nozzle radii before handing over to the merged plume - like the launch photos, a row of
/// diamonds under every Raptor. 0 = KSA's behaviour.
/// </summary>
internal static class ExhaustDiamonds
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? m = AccessTools.Method(typeof(ExhaustHierarchy), "UpdateContactStations");
            if (m == null) { Log.Warn("exhaust diamonds: ExhaustHierarchy.UpdateContactStations not found"); return; }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(ExhaustDiamonds), nameof(Prefix)));
            Log.Info("exhaust diamonds: clustered engines keep their own Mach diamonds");

            MethodInfo? core = AccessTools.Method(typeof(VolumetricExhaustRenderer), "AddInstanceCore");
            MethodInfo? add = AccessTools.Method(typeof(VolumetricExhaustRenderer), "AddInstance", new[] { typeof(ExhaustInstance), typeof(int) });
            if (core == null || add == null) { Log.Warn("exhaust diamonds: VolumetricExhaustRenderer.AddInstance(Core) not found"); return; }
            harmony.Patch(core, prefix: new HarmonyMethod(typeof(ExhaustDiamonds), nameof(CorePrefix)),
                postfix: new HarmonyMethod(typeof(ExhaustDiamonds), nameof(CorePostfix)));
            harmony.Patch(add, prefix: new HarmonyMethod(typeof(ExhaustDiamonds), nameof(AddPrefix)));
            Log.Info("exhaust diamonds: sea-level Raptors show their shock cells");
        }
        catch (Exception ex)
        {
            Log.Error("exhaust diamonds: hooking failed", ex);
        }
    }

    private static bool Prefix(ref ExhaustNode engine, float contactStation, float mergeWeight)
    {
        try
        {
            double radii = Config.Current.PlumeDiamondRadii;
            if (!(radii > 0)) return true;
            float r = engine.Plume.NozzleExitRadius;
            float keep = MathF.Max(contactStation, (float)radii * r);
            engine.ContactStation = MathF.Min(engine.ContactStation, ExhaustInteraction.ComputeMergedContactStation(engine.Length, keep, r, mergeWeight));
            float w = Smoothstep(0f, 0.15f, mergeWeight);
            engine.DiamondFade.Window.Start = MathF.Min(engine.DiamondFade.Window.Start, ExhaustInteraction.ComputeMergedContactStation(engine.Length, keep, r, w));
            return false;
        }
        catch
        {
            return true;
        }
    }

    // KSA draws the diamonds only as strongly as the nozzle is off its design pressure
    // (ExhaustGasDynamics.ComputeShockCellVisibility); the MachDiamonds Brightness/Color of a template are not used by
    // the shader. A sea-level Raptor (300 bar, area ratio ~38) comes out almost ideally expanded at 1 bar, so
    // visibility 0.2-0.4 and barely any diamonds, while the real engine shows a bright Mach disk and a row of diamonds.
    // Each engine's own (not merged) KJ_Raptor_Med plume gets at least Config.PlumeShockVisibility.
    [ThreadStatic] private static bool _raptor;

    private static void CorePrefix(VolumetricExhaustInstance volumetricExhaustInstance, bool isMerged)
    {
        try
        {
            _raptor = !isMerged && volumetricExhaustInstance.Template?.Id == "KJ_Raptor_Med";
        }
        catch
        {
            _raptor = false;
        }
    }

    private static void CorePostfix() => _raptor = false;

    private static void AddPrefix(ref ExhaustInstance inInstance)
    {
        if (!_raptor) return;
        float floor = (float)Config.Current.PlumeShockVisibility;
        if (floor > inInstance.shockCellVisibility && inInstance.shockCellAtmosphereVisibility > 0.5f)
            inInstance.shockCellVisibility = Math.Min(floor, 1f);
    }

    private static float Smoothstep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
