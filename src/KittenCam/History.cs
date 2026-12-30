using System;
using System.Collections.Generic;
using System.Reflection;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KittenCam;

/// <summary>
/// KSA builds the clouds of a view over several pictures: each one draws a part of the pixels, the rest comes from the pictures before, moved to where they
/// belong now. It throws those away when the view was not drawn in the frame just before (ViewportEx.MaxFramesBetweenRenders is 1), and the aurora does the same.
/// The room's small cameras are drawn 12 times a second, every third or fourth frame: every picture had its clouds made from nothing, coarse and shifted by some
/// pixels, another way each time (user 12-30: "es como si vibrara... especialmente las de tamaño más pequeño"; the big one, drawn every frame, did not).
/// Here a feed's last picture counts as the one before, whatever frames went by, and the part to draw goes on by one with each picture, not with each frame.
/// Nothing is kept over a cut to another camera.
/// </summary>
internal static class History
{
    private const ulong MaxGap = 60;      // frames: later than this it is as new
    private sealed class View { public ulong At, Gap; public int Pictures; public double3 Fwd; public double Fov; public Vehicle? With; public bool Keep; }
    private static readonly Dictionary<IViewport, View> Views = new(ReferenceEqualityComparer.Instance);
    private static View? _now;            // of the feed being drawn
    private static FieldInfo? _clouds, _aurora;
    private static int _kept, _cuts, _cloudsKept, _aurorasKept;

    public static void Install(Harmony h)
    {
        try
        {
            Type clouds = typeof(KSA.Atmosphere.Rendering.CloudRenderer), aurora = AccessTools.TypeByName("KSA.Atmosphere.Rendering.AuroraRenderer");
            MethodInfo a = AccessTools.Method(clouds, "GetPreviousFrameViewProjection") ?? throw new MissingMethodException("GetPreviousFrameViewProjection");
            MethodInfo b = AccessTools.Method(aurora, "UpdateHistory") ?? throw new MissingMethodException("UpdateHistory");
            _clouds = AccessTools.Field(a.GetParameters()[0].ParameterType, "HistoryFrameNumber") ?? throw new MissingFieldException("HistoryFrameNumber");
            _aurora = AccessTools.Field(b.GetParameters()[1].ParameterType, "HistoryFrame") ?? throw new MissingFieldException("HistoryFrame");
            if (_clouds.FieldType != typeof(ulong) || _aurora.FieldType != typeof(ulong?)) throw new MissingFieldException("history frame of another type");
            h.Patch(a, prefix: new HarmonyMethod(typeof(History), nameof(CloudsPrefix)));
            h.Patch(b, prefix: new HarmonyMethod(typeof(History), nameof(AuroraPrefix)));
            h.Patch(AccessTools.Method(typeof(PlanetTransparenciesRenderer), "RenderTransparencies"), prefix: new HarmonyMethod(typeof(History), nameof(CountPrefix)));
            Log.Info("feeds: their clouds go on from picture to picture");
        }
        catch (Exception ex) { Log.Error("feeds: the clouds of the slow ones start again with each picture", ex); }
    }

    /// <summary>Just before a feed is drawn.</summary>
    public static void Begin(Feed f)
    {
        IGameViewport vp = f.Viewport!;
        if (!Views.TryGetValue(vp, out View? v)) Views[vp] = v = new View { At = ulong.MaxValue };
        Camera cam = vp.GetCamera();
        double3 fwd = cam.GetForwardEcl();
        double fov = cam.GetFieldOfView();
        ulong now = Program.FrameNumber;
        bool cut = !ReferenceEquals(v.With, f.Vehicle) || double3.Dot(fwd, v.Fwd) < 0.9945 || fov > v.Fov * 1.3 || v.Fov > fov * 1.3;      // 6 degrees
        v.Keep = v.At != ulong.MaxValue && now > v.At && now - v.At <= MaxGap && !cut;
        if (v.Keep) _kept++; else _cuts++;
        v.Gap = now - v.At;
        (v.At, v.Fwd, v.Fov, v.With) = (now, fwd, fov, f.Vehicle);
        v.Pictures++;
        GlobalShaderBindings.CameraData(vp.ShaderSlot).Frame = v.Pictures;
        _now = v;
    }

    public static void End() => _now = null;

    /// <summary>The views that are no more.</summary>
    public static void Forget(IViewport vp) => Views.Remove(vp);

    private static ulong Before(View v) => v.Keep ? Program.FrameNumber - 1 : Program.FrameNumber - Math.Min(Program.FrameNumber, MaxGap * 10);

    private static void CloudsPrefix(object __0) { if (_now is { } v) { _clouds!.SetValue(__0, Before(v)); if (v.Keep) _cloudsKept++; } }
    private static void AuroraPrefix(object __1) { if (_now is { } v) { _aurora!.SetValue(__1, Before(v)); if (v.Keep) _aurorasKept++; } }
    private static void CountPrefix(ref int frameNumber) { if (_now is { } v) frameNumber = v.Pictures; }

    public static string TakeStats()
    {
        string s = $"; clouds kept from the picture before in {_cloudsKept} (aurora {_aurorasKept}) of {_kept + _cuts} pictures, {_cuts} cuts";
        _kept = _cuts = _cloudsKept = _aurorasKept = 0;
        return s;
    }
}
