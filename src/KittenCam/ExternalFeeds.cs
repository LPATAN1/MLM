using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KittenCam;

/// <summary>
/// Live rendered views for other mods, through reflection (no reference between the DLLs): KittenJeb's HLS touch
/// screens show the landing site from above and the Moon from afar (user 10-30: "el mapa lunar y la zona de aterrizaje
/// renderizados en tiempo real"). A caller asks for a view by key every frame it shows it, with a delegate that poses
/// the camera (position, forward, up in ECL, field of view); KittenCam renders it with its feed pipeline (real terrain,
/// sky, lighting), in turns with its own feeds, and closes it 5 s after the last request.
/// </summary>
public static class ExternalFeeds
{
    /// <summary>Wants the view this frame (opens it the first time). False if no secondary view is free.</summary>
    public static bool Want(string key, Vehicle follow, Func<(double3 posEcl, double3 fwdEcl, double3 upEcl, double fovDeg)?> pose)
    {
        try
        {
            Feed? f = Feeds.Open.Find(x => x.External != null && x.Key == key);
            if (f == null)
            {
                if (_failedAt.TryGetValue(key, out double t) && Environment.TickCount64 / 1000.0 - t < 10) return false;
                f = Feeds.AddExternal(key, follow, pose);
                // no free view: one nobody shows now (a camera switched away from) makes room
                if (f == null && Feeds.FreeIdleExternal(0.3)) f = Feeds.AddExternal(key, follow, pose);
                if (f == null) { _failedAt[key] = Environment.TickCount64 / 1000.0; Log.Info($"external feed {key}: no free view"); return false; }
            }
            f.External = pose;
            f.WantedAt = Environment.TickCount64 / 1000.0;
            if (!ReferenceEquals(f.Vehicle, follow))
            {
                f.Vehicle = follow;
                try { f.Viewport?.BaseCamera.SetFollow(follow, false, changeControl: false, alert: false); } catch { }
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"external feed {key}: {ex.Message}");
            return false;
        }
    }

    private static readonly System.Collections.Generic.Dictionary<string, double> _failedAt = new();

    // ---- the cameras built into a ship's parts (cameras.json), for the cabin's screens: their list, and where one is now
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, ShipCams> _ship = new();

    private sealed class ShipCams
    {
        public long At = -100000;
        public System.Collections.Generic.List<(string id, string name, string host)> List = new(), Placed = new();
        public System.Collections.Generic.Dictionary<string, (Part part, CameraDef def)> Of = new();
    }

    private static ShipCams Read(Vehicle v)
    {
        ShipCams s = _ship.GetOrCreateValue(v);
        if (Environment.TickCount64 - s.At < 1000) return s;       // (a stage or a docking changes it: once a second is enough)
        s.At = Environment.TickCount64;
        s.List = new(); s.Placed = new(); s.Of = new();
        foreach (var (part, def) in Cameras.BuiltinsOf(v))
        {
            string id = $"{def.PartId}/{def.PartOrdinal}/{def.CamIndex}";
            s.List.Add((id, def.Name, def.PartId));
            s.Of[id] = (part, def);
        }
        foreach (var (part, def) in Cameras.PlacedOn(v))
        {
            string id = $"p/{def.PartId}/{def.PartOrdinal}";
            s.Placed.Add((id, def.Name, def.PartId));
            s.Of[id] = (part, def);
        }
        return s;
    }

    /// <summary>The built-in cameras of a vehicle: key, name, the part type that carries it.</summary>
    public static System.Collections.Generic.List<(string, string, string)> ShipCameras(Vehicle vehicle)
    {
        try { return Read(vehicle).List; } catch (Exception ex) { Log.Debug($"ship cameras: {ex.Message}"); return new(); }
    }

    /// <summary>The camera parts the player has put on it, and the satellites' own.</summary>
    public static System.Collections.Generic.List<(string, string, string)> PlacedCameras(Vehicle vehicle)
    {
        try { return Read(vehicle).Placed; } catch (Exception ex) { Log.Debug($"placed cameras: {ex.Message}"); return new(); }
    }

    /// <summary>Where that camera is and looks now (ECL) and its field of view; null if the ship no longer has it.</summary>
    public static (double3, double3, double3, double)? ShipCameraPose(Vehicle vehicle, string id) =>
        Read(vehicle).Of.TryGetValue(id, out var c) ? id.StartsWith("p/", StringComparison.Ordinal) ? Cameras.PlacedPose(vehicle, c.part, c.def) : Cameras.BuiltinPose(vehicle, c.part, c.def) : null;

    /// <summary>At most one picture of the view every 'seconds' (a touchdown camera at 15 Hz costs a third of a view
    /// drawn every frame at 45 fps).</summary>
    public static void Every(string key, double seconds)
    {
        Feed? f = Feeds.Open.Find(x => x.External != null && x.Key == key);
        if (f != null) f.Interval = Math.Max(0, seconds);
    }

    /// <summary>The size of a view's picture instead of the setting's; before the first Want, or KSA builds the view again.</summary>
    public static void Shape(string key, int w, int h)
    {
        _shape[key] = (w, h);
        Feed? f = Feeds.Open.Find(x => x.External != null && x.Key == key);
        if (f != null && f.Shape != (w, h)) { f.Shape = (w, h); Feeds.ApplyResolution(f); }
    }
    internal static readonly System.Collections.Generic.Dictionary<string, (int w, int h)> _shape = new();

    /// <summary>The view's picture once it has been rendered at least once (boxed ImTextureRef), else null.</summary>
    public static object? Texture(string key)
    {
        Feed? f = Feeds.Open.Find(x => x.External != null && x.Key == key);
        if (f?.Viewport == null || !f.Drawn || !Feeds.AtRequestedSize(f)) return null;
        return f.Viewport.ImGuiTexture;
    }

    /// <summary>Where a point (ECL) falls in the view's picture, 0..1 across and down; null if behind the camera. The
    /// caller draws its marks over the picture with it, through the very camera that took it.</summary>
    public static (float u, float v)? ProjectUv(string key, double3 posEcl)
    {
        Feed? f = Feeds.Open.Find(x => x.External != null && x.Key == key);
        if (f?.Viewport == null || f.Viewport.Size.X <= 0) return null;
        Camera cam = f.Viewport.BaseCamera;
        float2 s = cam.EgoToScreen(cam.EclToEgo(posEcl));
        if (float.IsNaN(s.X) || float.IsNaN(s.Y)) return null;
        return (s.X / f.Viewport.Size.X, s.Y / f.Viewport.Size.Y);
    }

    /// <summary>The picture's size in pixels (width, height), (0, 0) if none.</summary>
    public static (int w, int h) Size(string key)
    {
        Feed? f = Feeds.Open.Find(x => x.External != null && x.Key == key);
        return f?.Viewport == null ? (0, 0) : (f.Viewport.Size.X, f.Viewport.Size.Y);
    }
}
