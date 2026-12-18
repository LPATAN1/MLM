using System;
using System.Collections.Generic;
using System.IO;
using Brutal.FmodApi;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>
/// Sonic booms heard from our cameras. A supersonic vehicle drags a Mach cone (half angle asin(1/M)) behind it; the
/// pressure jump is heard when that cone sweeps over the listener - after the vehicle has passed, once per pass. The
/// sounds are our own procedural N-waves (tools/kittentoolcam/make_sonic_boom.py: small / medium / large, the gap
/// between the two cracks grows with the vehicle's length), played 2D on KSA's SFX channel group (its volume setting
/// applies) through KSA's own FMOD system.
/// </summary>
internal static class SonicBoom
{
    private static readonly Dictionary<string, Brutal.FmodApi.Sound> Sounds = new();
    private static bool _loadTried;
    private static bool _inside, _known;
    private static Vehicle? _vehicle;
    private static double _lastBoom = double.NegativeInfinity;
    private static readonly Random Rng = new();
    public static string LastInfo { get; private set; } = "";

    private static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>Speed of sound (m/s) at a height, from the standard atmosphere's temperature.</summary>
    public static double SpeedOfSound(double heightM)
    {
        double h = heightM / 1000;
        double t = h < 11 ? 288.15 - 6.5 * h : h < 20 ? 216.65 : h < 32 ? 216.65 + (h - 20) : h < 47 ? 228.65 + 2.8 * (h - 32) : 270.65;
        return 20.05 * Math.Sqrt(t);
    }

    /// <summary>Every pose: has the vehicle's Mach cone just swept over the camera?</summary>
    public static void Update(Vehicle v, double3 cameraEcl)
    {
        if (!Settings.Current.SonicBoom) return;
        try
        {
            if (!ReferenceEquals(v, _vehicle)) { _vehicle = v; _known = false; }
            var b = Frames.Body(v);
            if (b == null) { _known = false; return; }
            double3 p = v.GetPositionEcl();
            double h = Frames.HeightAboveGround(b, p);
            double pressure = 0;
            try { pressure = v.PhysicsEnvironment.AtmosphericPressure; } catch { }
            double3 vel = Frames.SurfaceVelocity(v);
            double speed = vel.Length();
            double mach = speed / SpeedOfSound(Math.Max(h, 0));
            if (pressure < 50 || mach < 1.05) { _known = false; return; }
            double3 rel = cameraEcl - p;
            double dist = rel.Length();
            double cosAngle = double3.Dot(rel / Math.Max(dist, 1e-6), -vel / speed);
            double cone = Math.Asin(1 / mach);
            bool inside = cosAngle > Math.Cos(cone);
            if (_known && inside && !_inside && dist < 40_000 && Now - _lastBoom > 2) Play(v, dist, mach);
            _inside = inside;
            _known = true;
        }
        catch (Exception ex) { Log.Debug($"sonic boom: {ex.Message}"); }
    }

    public static void Play(Vehicle? v, double dist, double mach, string? forceSize = null)
    {
        double length = v != null ? 2 * v.BoundingSphereRadiusBody : forceSize == "small" ? 10 : forceSize == "large" ? 60 : 30;
        string size = forceSize ?? (length < 15 ? "small" : length < 40 ? "medium" : "large");
        // louder for bigger and closer vehicles (shock strength ~ distance^-3/4)
        double vol = Math.Sqrt(Math.Clamp(length / 50, 0.1, 2)) * Math.Pow(1000 / Math.Max(dist, 150), 0.75);
        vol = Math.Clamp(vol, 0.15, 1.5) * Settings.Current.SonicBoomVolume;
        _lastBoom = Now;
        LastInfo = FormattableString.Invariant($"{size} boom, Mach {mach:0.00}, {dist / 1000:0.0} km, volume {vol:0.00}");
        Log.Info("sonic boom: " + LastInfo);
        if (!TryGet(size, out Brutal.FmodApi.Sound s)) return;
        try
        {
            ChannelGroup group = default;
            try { group = ModLibrary.Get<ChannelGroupReference>("Sfx").ChannelGroup; } catch { }
            if (GameAudio.System.TryPlaySound(s, group, true, out Channel ch) != Result.Ok) return;
            ch.TrySetVolume((float)vol);
            ch.TrySetPitch((float)(0.92 + 0.16 * Rng.NextDouble()));
            ch.TrySetPaused(false);
            Log.Info($"sonic boom: playing sonicboom_{size}.wav (FMOD ok)");
        }
        catch (Exception ex) { Log.Warn($"sonic boom play: {ex.Message}"); }
    }

    private static bool TryGet(string size, out Brutal.FmodApi.Sound sound)
    {
        if (Sounds.TryGetValue(size, out sound)) return true;
        if (_loadTried && Sounds.Count == 0) return false;
        _loadTried = true;
        string path = Path.Combine(Log.Folder, "Sounds", $"sonicboom_{size}.wav");
        try
        {
            byte[] data = File.ReadAllBytes(path);
            var info = new CreateSoundExInfo { Length = (uint)data.Length };
            var r = GameAudio.System.TryCreateSound(new ReadOnlySpan<byte>(data), Mode.OpenMemory | Mode._2d | Mode.CreateSample | Mode.LoopOff, in info, out sound);
            if (r != Result.Ok) { Log.Warn($"sonic boom: FMOD could not load {path} ({r})"); return false; }
            Sounds[size] = sound;
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"sonic boom: {path}: {ex.Message}");
            return false;
        }
    }
}
