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
        double3 v = spatial.VelocityEgo, w = GroundCrew.GroundCam.On ? Far(spatial.PositionEgo, v + GroundEar()) : Limit(spatial.PositionEgo, v);
        if (w.X != v.X || w.Y != v.Y || w.Z != v.Z) spatial = new SpatialAudio(spatial.PositionEgo, w, spatial.AtmosphericPressure);
    }

    private static int _told;
    /// <summary>
    /// KSA takes the listener's speed to be that of what the camera follows. Our view of the ground follows the Earth when no vehicle is flown, or one that may be anywhere: a booster fired on its
    /// stand then went away at the 410 m/s of the Earth's turn, and FMOD played it at a hundredth of its speed (user 12-28: "de lejos no se oye el sf con la camara libre"). There the listener
    /// stands on the ground: what is to be added to every sound's speed.
    /// </summary>
    private static double3 GroundEar()
    {
        if (!GroundCrew.GroundCam.On) return double3.Zero;
        try
        {
            Camera cam = GameAudio.GetAudioCamera();
            if (!GroundCrew.GroundSite.Ready(out Celestial c)) return double3.Zero;
            double3 followed = cam.Following is IVelocity f ? f.GetVelocityEcl() : double3.Zero;
            double3 add = followed - c.GetVelocityEcl() - Turning(((IParentBody)c).GetAngularVelocityCce(), cam.PositionEcl - c.GetPositionEcl());
            if (_told++ == 0) Log.Info(FormattableString.Invariant($"sound: from the ground view the listener stands on the ground, {add.Length():0} m/s from what the camera follows ({cam.Following?.Id})"));
            return add;
        }
        catch { return double3.Zero; }
    }

    /// <summary>
    /// FMOD plays what goes away at v at (340 - v) / 340 of its speed: nothing is left at 340, and a rocket climbs faster than that in a minute (user 12-28: "en la sala de control no se escucha
    /// el lanzamiento"). Truly it is 340 / (340 + v): deeper and deeper, never silent. The speed to give FMOD for that.
    /// </summary>
    internal static double3 Far(double3 pos, double3 vel)
    {
        double d = pos.Length();
        if (d < 1e-3) return Limit(pos, vel);
        double3 dir = pos / d;
        double away = double3.Dot(dir, vel);
        return Limit(pos, away <= 0 ? vel : vel - dir * (away - 340 * away / (340 + away)));
    }

    /// <summary>How fast a point of a turning planet goes.</summary>
    internal static double3 Turning(double3 spin, double3 from) => double3.Cross(spin, from);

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
