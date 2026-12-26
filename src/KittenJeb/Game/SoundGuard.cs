using System;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The game froze for good some seconds after hot-staging. FMOD 2.3.8 plays a 3D sound whose source moves away at more
/// than 340 m/s at a millionth of its speed; the count of samples left to the loop's end then overflows 64 bits, and if
/// it happens to come out as 0 the mixer thread loops for ever and the game waits for it. Any looped sound of a booster
/// falling behind can do it. Limiting how fast the source moves away (Doppler never under 1 %) keeps the count in range;
/// sideways and closing speeds are not touched.
/// </summary>
internal static class SoundGuard
{
    /// <summary>m/s; FMOD's speed of sound is 340.</summary>
    internal const double MaxAway = 336;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(ChannelWrapper), nameof(ChannelWrapper.SetSpatialAudio));
            if (m == null) { Log.Warn("sound guard: target not found"); return; }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(SoundGuard), nameof(Prefix)));
            Log.Info($"sound guard: sounds move away at {MaxAway:0} m/s at most (FMOD freezes over 340)");
        }
        catch (Exception ex)
        {
            Log.Error("sound guard: hooking failed", ex);
        }
    }

    private static void Prefix(ref SpatialAudio spatial)
    {
        double3 v = spatial.VelocityEgo, w = Limit(spatial.PositionEgo, v);
        if (w.X != v.X || w.Y != v.Y || w.Z != v.Z) spatial = new SpatialAudio(spatial.PositionEgo, w, spatial.AtmosphericPressure);
    }

    internal static double3 Limit(double3 pos, double3 vel)
    {
        double speed = vel.Length();
        if (speed <= MaxAway) return vel;
        double d = pos.Length();
        if (d < 1e-3) return vel * (MaxAway / speed);   // on top of the camera: no direction to speak of
        double3 dir = pos / d;
        double away = dir.X * vel.X + dir.Y * vel.Y + dir.Z * vel.Z;
        return away <= MaxAway ? vel : vel - dir * (away - MaxAway);
    }
}
