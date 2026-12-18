using System;
using System.Collections.Generic;
using System.Reflection;
using KSA;

namespace KittenCam;

/// <summary>
/// KittenJeb's virtual Starlinks (docs/STARLINK_CONSTELLATION.md): far from the camera a satellite is data, not a KSA
/// vehicle, so its cameras are not in the list and an open feed on it would close when it turns virtual. Through
/// reflection (KittenCam works without KittenJeb): a satellite looked through is kept real, and a far one with cameras
/// can be opened from here (made real first, then its first camera opened).
/// </summary>
internal static class Virtuals
{
    private static bool _looked;
    private static MethodInfo? _cameraSats, _keep;

    private static void Find()
    {
        if (_looked) return;
        _looked = true;
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = a.GetType("KittenJeb.Game.VirtualConstellation");
            if (t == null) continue;
            _cameraSats = t.GetMethod("CameraSatellites", BindingFlags.Public | BindingFlags.Static);
            _keep = t.GetMethod("Keep", BindingFlags.Public | BindingFlags.Static);
            Log.Info($"KittenJeb virtual satellites: {(_cameraSats != null && _keep != null ? "found" : "not usable")}");
            return;
        }
    }

    public static bool Available { get { Find(); return _cameraSats != null && _keep != null; } }

    /// <summary>Names of the virtual satellites that carry cameras.</summary>
    public static List<string> CameraSatellites()
    {
        if (!Available) return new List<string>();
        try { return (List<string>)_cameraSats!.Invoke(null, null)!; } catch { return new List<string>(); }
    }

    /// <summary>Keep it real (or make it real) for that long.</summary>
    public static void Keep(string id, double seconds)
    {
        if (!Available) return;
        try { _keep!.Invoke(null, new object[] { id, seconds }); } catch { }
    }

    // ---- open a camera of a far satellite: once KSA has made it real

    private static string? _pendingId;
    private static bool _pendingMain;
    private static double _pendingUntil;

    public static void Open(string id, bool mainView)
    {
        Keep(id, 30);
        _pendingId = id; _pendingMain = mainView; _pendingUntil = Environment.TickCount64 / 1000.0 + 15;
    }

    public static string? Pending => _pendingId;

    private static double _keptAt;

    /// <summary>Every frame: satellites looked through stay real; a pending far camera opens once its satellite exists.</summary>
    public static string? Update()
    {
        if (!Available) return null;
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _keptAt > 1)
        {
            _keptAt = wall;
            foreach (var f in Feeds.Open) if (f.Vehicle != null) Keep(f.Vehicle.Id, 10);
            if (MainView.Def != null && MainView.Vehicle != null) Keep(MainView.Vehicle.Id, 10);
        }
        if (_pendingId == null) return null;
        if (wall > _pendingUntil) { string gone = _pendingId; _pendingId = null; return $"{gone}: not made real in time"; }
        foreach (var (v, cams) in Window.AllCameras())
        {
            if (v.Id != _pendingId || cams.Count == 0) continue;
            string id = _pendingId;
            _pendingId = null;
            if (_pendingMain) { MainView.Enter(cams[0]); return ""; }
            return Feeds.Add(cams[0]) ?? "";
        }
        return null;
    }
}
