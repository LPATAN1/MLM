using System;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>
/// Doppler for our cameras. KSA's listener is the main camera (GameAudio.GetAudioCamera) and every 3D sound gets its
/// velocity relative to it from Camera.GetVelocityEgo, which takes the camera's velocity to be that of the vehicle it
/// follows - so a rocket roaring past a stationary camera had zero relative velocity. While one of our cameras is on,
/// the camera's velocity is the real one of its point (FMOD's own Doppler, KSA's DOPPLER_SCALE 1, does the rest).
/// </summary>
internal static class Sound
{
    private static Camera? _camera;
    private static double3 _velocityEcl;

    public static void Set(Camera camera, double3 velocityEcl)
    {
        _camera = camera;
        _velocityEcl = velocityEcl;
    }

    public static void Clear() => _camera = null;

    /// <summary>Prefix of Camera.GetVelocityEgo.</summary>
    public static bool VelocityEgoPrefix(Camera __instance, IVelocity astronomical, ref double3 __result)
    {
        if (_camera == null || !ReferenceEquals(__instance, _camera) || !Director.Active || !Settings.Current.Doppler) return true;
        try
        {
            __result = (astronomical.GetVelocityEcl() - _velocityEcl) * Settings.Current.DopplerScale;
            return false;
        }
        catch
        {
            return true;
        }
    }
}
