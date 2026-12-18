using System;
using System.Globalization;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA breaks a part whose accumulated contact pressure reaches its CrashTolerance (PartFailure.Detect) and logs nothing:
/// the the old tower set tower split in 3 at the booster catch (10-11 flights) and the log could not say which part went or how hard it
/// was pressed. Each failure is logged here with every contact part's pressure against its tolerance.
/// </summary>
internal static class PartFailureLog
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(PartFailure), nameof(PartFailure.Detect));
            if (m == null) { Log.Warn("part failure log: PartFailure.Detect not found"); return; }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(PartFailureLog), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(PartFailureLog), nameof(Postfix)));
        }
        catch (Exception ex)
        {
            Log.Error("part failure log: hooking failed", ex);
        }
    }

    private static void Prefix(VehicleUpdateState vehicleState, out bool __state) => __state = vehicleState.PartFailureEvent != null;

    /// <summary>Highest contact pressure (Pa) on any part of each vehicle a tower holds, from KSA's last check.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, System.Runtime.CompilerServices.StrongBox<double>> Contact = new();

    public static double ContactPressure(Vehicle v) => Contact.TryGetValue(v, out var b) ? b.Value : 0;

    /// <summary>Vehicles whose contacts are logged (CONTACT lines, every part pressed, at most 5 a second): a ship coming
    /// down into the arms and its tower. The 10-15 ship stopped dead on something at the arms' height that no log named.</summary>
    private sealed class WatchState { public double LastLog = double.NegativeInfinity, Until; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, WatchState> Watched = new();

    /// <summary>Log this vehicle's contacts for the next 30 s (call again to extend).</summary>
    public static void Watch(Vehicle v)
    {
        try { Watched.GetValue(v, _ => new WatchState()).Until = KsaBridge.Now + 30; } catch { }
    }

    private static void Postfix(VehicleUpdateState vehicleState, bool __state)
    {
        try
        {
            Vehicle? hv = vehicleState.ReadOnlyVehicle;
            if (hv != null && Tower.IsHeld(hv))
            {
                var ca = vehicleState.BepuHandles.ContactAccumulators;
                double mx = 0;
                for (int i = 0; i < ca.Length; i++) mx = System.Math.Max(mx, PartStructuralLimits.AccumulatedPressure(ca[i]));
                Contact.GetValue(hv, _ => new System.Runtime.CompilerServices.StrongBox<double>()).Value = mx;
            }
            if (hv != null && Watched.TryGetValue(hv, out var wl) && KsaBridge.Now < wl.Until && KsaBridge.Now - wl.LastLog >= 0.2)
            {
                var wp = vehicleState.BepuHandles.ContactParts;
                var wa = vehicleState.BepuHandles.ContactAccumulators;
                var sb = new System.Text.StringBuilder();
                int n = 0;
                for (int i = 0; i < wp.Length && i < wa.Length; i++)
                {
                    double p = PartStructuralLimits.AccumulatedPressure(wa[i]);
                    // the anchored tower always presses its launch mount on the ground: not news
                    if (p <= 0 || wp[i].Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) continue;
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $" {wp[i].Template.Id} {p:0.##e0} Pa;"));
                    n++;
                }
                if (n > 0)
                {
                    wl.LastLog = KsaBridge.Now;
                    Log.Info($"CONTACT '{hv.Id}': {n} part(s) pressed:{sb}");
                }
            }
            var ev = vehicleState.PartFailureEvent;
            if (__state || ev == null) return;
            var inv = CultureInfo.InvariantCulture;
            string vid = vehicleState.ReadOnlyVehicle.Id;
            Log.Warn($"PARTFAIL '{vid}': {ev.FailedParts.Count} part(s) over their crash tolerance{(ev.DestroyWholeVehicle ? " - WHOLE VEHICLE destroyed" : "")}");
            ref BepuHandles h = ref vehicleState.BepuHandles;
            var parts = h.ContactParts;
            var acc = h.ContactAccumulators;
            for (int i = 0; i < parts.Length; i++)
            {
                double p = PartStructuralLimits.AccumulatedPressure(acc[i]);
                if (p <= 0) continue;
                double tol = parts[i].CrashTolerancePascals;
                bool failed = ev.FailedParts.Contains(parts[i]);
                Log.Warn(string.Create(inv, $"PARTFAIL '{vid}':   {(failed ? "FAILED" : "contact")} {parts[i].Template.Id}: {p:0.###e0} Pa vs tolerance {tol:0.###e0} Pa"));
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"part failure log: {ex.Message}");
        }
    }
}
