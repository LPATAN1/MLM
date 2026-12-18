using System;
using HarmonyLib;
using KSA;
using KittenJeb.Util;

namespace KittenJeb.Game;

/// <summary>KSA puts a vehicle to sleep in the air: with air density above 0, no contact and no energy in its physics frame for 1 s,
/// PhysicsStates.TryToPutOnRails makes it Landed with zero velocity, fixed to the ground wherever it is. A ship drifting without a
/// jet in the top of the atmosphere meets all of that, and in its co-moving frame orbital speed does not count: on 11-04 a V3 ship
/// stopped dead at 165.9 km, 7 km/s gone, until the pilot's WASD woke it to fall straight down. Nothing moving fast over the ground
/// is motionless. TryToPutCoastingOnRails runs right before that call (TryToPutOnRails itself is inlined): the count is reset there.</summary>
internal static class NoAirSleep
{
    private const double FlyingMs = 20;
    private static bool _logged;

    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(PhysicsBubble), "TryToPutCoastingOnRails");
            if (m == null) { Log.Warn("air sleep guard: TryToPutCoastingOnRails not found"); return; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(NoAirSleep), nameof(Prefix)));
            Log.Info("air sleep guard: on");
        }
        catch (Exception ex) { Log.Error("air sleep guard: hook failed", ex); }
    }

    private static void Prefix(VehicleUpdateState vehicleState)
    {
        try
        {
            var st = vehicleState.GetNewStates();
            if (st.Props.MotionlessTime <= 0f || st.Props.Situation.HasAnyContact()) return;
            if (vehicleState.ReadOnlyVehicle is not Vehicle v || v.GetSurfaceVelocityCci().Length() < FlyingMs) return;
            st.Props.MotionlessTime = 0f;
            if (!_logged) { _logged = true; Log.Warn($"air sleep guard: '{v.Id}' kept flying (KSA would have stopped it in the air)"); }
        }
        catch { }
    }
}
