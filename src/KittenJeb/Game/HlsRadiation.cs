using System;
using System.Collections.Generic;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA 5707 gives kittens a radiation dose. A kitten out of its seat (KittenEva) is always counted as unshielded, also one walking
/// inside the HLS, which here is its own vehicle. So: indoors it gets the ship's shielding (the nose's RadiationShield, tools/hls/lights.py), anywhere
/// else its suit, a little (user 11-03: a suit cannot be fully shielded, the ship nearly can).
/// </summary>
internal static class HlsRadiation
{
    private const double SuitKgPerM2 = 15;      // 1.5 g/cm2 of aluminium equivalent
    private static readonly RadiationTransmission Suit = RadiationShield.ComputeTransmission(SuitKgPerM2);
    private static Dictionary<Vehicle, RadiationTransmission> _indoors = new();
    private static bool _loggedSeat, _loggedSuit, _loggedIndoors;

    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(Vehicle), "CreditCrewStats", new[]
            {
                typeof(KittenRosterEntryData), typeof(double), typeof(double), typeof(double), typeof(UniverseTime), typeof(bool),
                typeof(RadiationTransmission).MakeByRefType(), typeof(DoseRates?).MakeByRefType(),
            });
            if (m == null) { Log.Warn("HLS radiation: Vehicle.CreditCrewStats not found - suits and indoors stay unshielded"); return; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(HlsRadiation), nameof(Prefix)));
            Log.Info("HLS radiation: suits and indoors hook on");
        }
        catch (Exception ex) { Log.Error("HLS radiation: hooking failed", ex); }
    }

    /// <summary>Once a frame, from HlsDecks.FrameUpdate: the crediting may not run on the main thread, so it only reads this.</summary>
    public static void SetIndoors(Dictionary<Vehicle, RadiationTransmission> now) => _indoors = now;

    // Written through "in": KSA passes a temporary here (RadiationTransmission.Unshielded is a property), or the seat's computed value.
    private static void Prefix(Vehicle __instance, ref RadiationTransmission transmission, double doseSeconds)
    {
        if (doseSeconds <= 0) return;
        if (__instance is KittenEva)
        {
            if (_indoors.TryGetValue(__instance, out RadiationTransmission ship))
            {
                transmission = ship;
                if (!_loggedIndoors) { _loggedIndoors = true; Log.Info($"HLS radiation: walking indoors, star x{ship.Star:0.000000} cosmic x{ship.Cosmic:0.000}"); }
            }
            else
            {
                transmission = Suit;
                if (!_loggedSuit) { _loggedSuit = true; Log.Info($"HLS radiation: in the suit, star x{Suit.Star:0.000} cosmic x{Suit.Cosmic:0.000} belt e x{Suit.BeltElectrons:0.000}"); }
            }
        }
        else if (!_loggedSeat && __instance.Id.StartsWith("HLS_V3", StringComparison.Ordinal))
        {
            _loggedSeat = true;
            Log.Info($"HLS radiation: seated, star x{transmission.Star:0.000000} cosmic x{transmission.Cosmic:0.000}");
        }
    }
}
