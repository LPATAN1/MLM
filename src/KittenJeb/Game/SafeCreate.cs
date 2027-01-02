using System;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A craft made while KSA's physics runs on its own thread kills the game (01-01-2027 03:45: "The shapes registry cannot be mutated while the vehicle update is stepping": the craft stays half made in the list and the
/// next frame dies). The mission menu, the Starfactory and the second tower make theirs from the windows' turn, when it may still be running. KSA waits for it before its own; so does every craft now, whoever asks.
/// </summary>
internal static class SafeCreate
{
    internal static bool On;
    public static void Apply(Harmony h)
    {
        int n = 0;
        foreach (var m in AccessTools.GetDeclaredMethods(typeof(Vehicle)))
            if (m.Name is nameof(Vehicle.CreateVehicle)) { h.Patch(m, prefix: new HarmonyMethod(typeof(SafeCreate), nameof(WaitPrefix)) { priority = Priority.First }); n++; }
        On = n > 0;
        if (!On) Log.Warn("safe create: Vehicle.CreateVehicle not found");
    }
    internal static void WaitPrefix()
    {
        try { JobSystems.WaitAll(); } catch (Exception ex) { Log.Debug($"safe create: {ex.Message}"); }
    }
}
