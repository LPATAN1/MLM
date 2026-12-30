using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;

namespace KittenCam;

/// <summary>
/// Puts a KSA camera on a vehicle part. Every camera we drive runs in KSA's Fixed mode; after its FixedController has
/// placed it, our postfix moves it onto the part (position, look direction and roll from the part's frame), as KSA
/// itself does for its docking-port camera.
/// </summary>
internal static class Cameras
{
    private sealed class Binding
    {
        public CameraDef Def = null!;
    }

    private static readonly Dictionary<Camera, Binding> Bound = new(ReferenceEqualityComparer.Instance);

    // A camera follows its PART, not a vehicle: at staging KSA moves the part into a new vehicle (the booster's camera
    // was "lost" at separation, 10-04). The part keeps its CameraDef (name, adjustments) wherever it goes.
    private static readonly Dictionary<Part, CameraDef> PartDefs = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<CameraDef, Part> DefParts = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<Part, Vehicle> OwnerCache = new(ReferenceEqualityComparer.Instance);

    public static Part? PartOf(CameraDef def) => DefParts.TryGetValue(def, out var p) ? p : null;

    private static bool Contains(Vehicle v, Part part)
    {
        foreach (Part p in v.Parts.Parts)
            if (p == part || ContainsSub(p, part)) return true;
        return false;
    }

    private static bool ContainsSub(Part p, Part part)
    {
        foreach (Part sp in p.SubParts)
            if (sp == part || ContainsSub(sp, part)) return true;
        return false;
    }

    /// <summary>The vehicle the part belongs to now (null = destroyed or out of range).</summary>
    public static Vehicle? OwnerOf(Part part)
    {
        try
        {
            if (OwnerCache.TryGetValue(part, out var v) && Contains(v, part)) return v;
            Vehicle? c = Program.ControlledVehicle;
            if (c != null && Contains(c, part)) { OwnerCache[part] = c; return c; }
            foreach (Vehicle w in Program.VehiclesInFrame)
                if (Contains(w, part)) { OwnerCache[part] = w; return w; }
        }
        catch { }
        OwnerCache.Remove(part);
        return null;
    }

    /// <summary>The camera's part and its vehicle now, or false when the part is gone.</summary>
    public static bool Locate(CameraDef def, out Part part, out Vehicle vehicle)
    {
        part = null!; vehicle = null!;
        Part? p = PartOf(def);
        if (p == null) return false;
        Vehicle? v = OwnerOf(p);
        if (v == null) return false;
        part = p; vehicle = v;
        return true;
    }

    public static void Bind(Camera camera, CameraDef def) => Bound[camera] = new Binding { Def = def };
    public static void Unbind(Camera camera) => Bound.Remove(camera);
    public static bool IsBound(Camera camera) => Bound.ContainsKey(camera);

    /// <summary>A valid look direction for KSA's FixedController, in case its own code ever runs on this view (its default
    /// zero vector divides by zero).</summary>
    public static void SafeFixed(IGameViewport vp)
    {
        try
        {
            if (vp.FixedController.CameraRotation.LengthSquared() < 1e-6) vp.FixedController.CameraRotation = new double3(1, 0, 0);
        }
        catch (Exception ex) { Log.Debug($"fixed: {ex.Message}"); }
    }

    /// <summary>Called after FixedController.OnFrame.</summary>
    public static void Apply(Camera camera)
    {
        if (!Bound.TryGetValue(camera, out var b)) return;
        if (!Locate(b.Def, out Part part, out Vehicle vehicle)) return;
        if (!TryPose(vehicle, part, b.Def, out double3 pos, out doubleQuat rot)) return;
        camera.PositionEcl = pos;
        camera.LocalRotation = rot;
    }

    /// <summary>All parts of a vehicle, sub-parts included, in a stable order.</summary>
    public static List<Part> PartsOf(Vehicle vehicle)
    {
        var list = new List<Part>();
        void Add(Part p)
        {
            list.Add(p);
            foreach (Part sp in p.SubParts) Add(sp);
        }
        foreach (Part p in vehicle.Parts.Parts) Add(p);
        return list;
    }

    public static string TemplateId(Part p) => p.Template?.Id ?? p.Id ?? "?";

    public static Part? Find(Vehicle vehicle, CameraDef def)
    {
        int n = 0;
        foreach (Part p in PartsOf(vehicle))
        {
            if (TemplateId(p) != def.PartId) continue;
            if (n++ == def.PartOrdinal) return p;
        }
        return null;
    }

    public static int OrdinalOf(Vehicle vehicle, Part part)
    {
        int n = 0;
        string id = TemplateId(part);
        foreach (Part p in PartsOf(vehicle))
        {
            if (p == part) return n;
            if (TemplateId(p) == id) n++;
        }
        return 0;
    }

    public static readonly string[] DirectionNames = { "+X", "-X", "+Y", "-Y", "+Z", "-Z", "lens", "pod", "built-in" };

    /// <summary>Our camera part (tools/kittencam/generate_camera.py): lens along +X, part out of the surface along +Y.</summary>
    public const string CameraPartId = "KittenCam_Camera_Radial";
    public const int LensDirection = 6;
    public static readonly double3 LensOffset = new(-0.135, 0.07, 0);

    /// <summary>Built-in camera pods of other parts (KittenJeb's Starlink V3 with cameras): lens along +X, image up
    /// +Z, at the pod's origin.</summary>
    public const string StarlinkCamId = "KJ_STARLINK_V3_Cam";
    public const int PodDirection = 7;

    internal sealed class Builtin
    {
        public string Name = "";
        public double3 Pos, Fwd, Up;
        public float Fov = 60;
    }

    private static Dictionary<string, List<Builtin>>? _builtin;
    public const int BuiltinDirection = 8;

    private static Dictionary<string, List<Builtin>> BuiltinCams()
    {
        if (_builtin != null) return _builtin;
        _builtin = new Dictionary<string, List<Builtin>>();
        try
        {
            string dllDir = System.IO.Path.GetDirectoryName(typeof(Cameras).Assembly.Location) ?? ".";
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dllDir) ?? ".", "KittenJebParts", "cameras.json");
            if (!System.IO.File.Exists(path)) return _builtin;
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
            foreach (var part in doc.RootElement.EnumerateObject())
                foreach (var c in part.Value.EnumerateArray())
                {
                    static double3 V(System.Text.Json.JsonElement a) => new(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble());
                    string host = c.GetProperty("host").GetString() ?? part.Name;
                    if (!_builtin.TryGetValue(host, out var list)) _builtin[host] = list = new List<Builtin>();
                    list.Add(new Builtin
                    {
                        Name = c.GetProperty("name").GetString() ?? "Camera",
                        Pos = V(c.GetProperty("pos")), Fwd = V(c.GetProperty("fwd")), Up = V(c.GetProperty("up")),
                        Fov = c.TryGetProperty("fov", out var f) ? (float)f.GetDouble() : 60,
                    });
                }
        }
        catch
        {
        }
        return _builtin;
    }

    public static bool IsCamera(Part p)
    {
        string id = TemplateId(p);
        return id == CameraPartId || id == StarlinkCamId || BuiltinCams().ContainsKey(id);
    }

    private static readonly Dictionary<Part, CameraDef[]> BuiltinDefs = new(ReferenceEqualityComparer.Instance);

    /// <summary>The vehicle's camera parts, each with its saved settings (created with defaults the first time).</summary>
    public static List<CameraDef> CameraParts(Vehicle vehicle, List<CameraDef> saved)
    {
        var list = new List<CameraDef>();
        int i = 0;
        foreach (Part p in PartsOf(vehicle))
        {
            if (!IsCamera(p)) continue;
            string pid = TemplateId(p);
            if (BuiltinCams().TryGetValue(pid, out var bl))
            {
                if (!BuiltinDefs.TryGetValue(p, out var defs))
                {
                    int ordB = OrdinalOf(vehicle, p);
                    defs = new CameraDef[bl.Count];
                    for (int k = 0; k < bl.Count; k++)
                    {
                        var dk = saved.Find(c => c.PartId == pid && c.PartOrdinal == ordB && c.CamIndex == k && !DefParts.ContainsKey(c));
                        if (dk == null)
                        {
                            dk = new CameraDef { Name = bl[k].Name, PartId = pid, PartOrdinal = ordB, Direction = BuiltinDirection, CamIndex = k, FovDeg = bl[k].Fov };
                            saved.Add(dk);
                        }
                        defs[k] = dk;
                        DefParts[dk] = p;
                    }
                    BuiltinDefs[p] = defs;
                }
                list.AddRange(defs);
                i += defs.Length;
                continue;
            }
            if (!PartDefs.TryGetValue(p, out CameraDef? d))
            {
                int ord = OrdinalOf(vehicle, p);
                d = saved.Find(c => c.PartId == pid && c.PartOrdinal == ord && !DefParts.ContainsKey(c));
                if (d == null)
                {
                    bool pod = pid == StarlinkCamId;
                    d = new CameraDef { Name = pod ? $"Starlink cam {ord + 1}" : $"Camera {i + 1}", PartId = pid, PartOrdinal = ord, Direction = pod ? PodDirection : LensDirection };
                    saved.Add(d);
                }
                PartDefs[p] = d;
                DefParts[d] = p;
            }
            list.Add(d);
            i++;
        }
        return list;
    }

    private static (double3 fwd, double3 up) Axes(int dir) => dir switch
    {
        1 => (new double3(-1, 0, 0), new double3(0, 0, -1)),
        2 => (new double3(0, 1, 0), new double3(1, 0, 0)),
        3 => (new double3(0, -1, 0), new double3(1, 0, 0)),
        4 => (new double3(0, 0, 1), new double3(1, 0, 0)),
        5 => (new double3(0, 0, -1), new double3(1, 0, 0)),
        // camera part: lens forward; image up = -Y in the part frame (with +Y the picture came out upside down, 10-04)
        // (in game the view looked opposite to the visible lens: the lens is on the part's -X, 10-04)
        6 => (new double3(-1, 0, 0), new double3(0, -1, 0)),
        7 => (new double3(1, 0, 0), new double3(0, 0, 1)),
        _ => (new double3(1, 0, 0), new double3(0, 0, -1)),   // as KSA's docking camera
    };

    private static double3 Rotate(double3 v, double3 axis, double deg)
    {
        double a = deg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return v * c + double3.Cross(axis, v) * s + axis * (double3.Dot(axis, v) * (1 - c));
    }

    /// <summary>The built-in cameras of a vehicle with their parts, as they come (not the user's saved trims).</summary>
    internal static IEnumerable<(Part part, CameraDef def)> BuiltinsOf(Vehicle vehicle)
    {
        var seen = new Dictionary<string, int>();
        foreach (Part p in PartsOf(vehicle))
        {
            string pid = TemplateId(p);
            if (!BuiltinCams().TryGetValue(pid, out var bl)) continue;
            int ord = seen.GetValueOrDefault(pid);
            seen[pid] = ord + 1;
            for (int k = 0; k < bl.Count; k++)
                yield return (p, new CameraDef { Name = bl[k].Name, PartId = pid, PartOrdinal = ord, Direction = BuiltinDirection, CamIndex = k, FovDeg = bl[k].Fov });
        }
    }

    internal static (double3, double3, double3, double)? BuiltinPose(Vehicle vehicle, Part part, CameraDef def)
    {
        if (!BuiltinCams().TryGetValue(def.PartId, out var bl) || def.CamIndex >= bl.Count) return null;
        Builtin b = bl[def.CamIndex];
        doubleQuat part2Cce = part.Asmb2VehicleAsmb.Concatenate(vehicle.Asmb2Cce);
        double3 at = vehicle.GetPositionEcl() + vehicle.PosAsmbToBody(part.PositionVehicleAsmb + b.Pos.Transform(part.Asmb2VehicleAsmb)).Transform(vehicle.Body2Cce);
        return (at, b.Fwd.Transform(part2Cce), b.Up.Transform(part2Cce), b.Fov);
    }

    /// <summary>The camera parts put on a vehicle by hand (not the built-in ones), with the settings KittenCam's window gave them.</summary>
    internal static IEnumerable<(Part part, CameraDef def)> PlacedOn(Vehicle vehicle)
    {
        var seen = new Dictionary<string, int>();
        Settings.Current.Vehicles.TryGetValue(vehicle.Id, out var saved);
        foreach (Part p in PartsOf(vehicle))
        {
            string pid = TemplateId(p);
            if (pid != CameraPartId && pid != StarlinkCamId) continue;
            int ord = seen.GetValueOrDefault(pid);
            seen[pid] = ord + 1;
            CameraDef? d = PartDefs.TryGetValue(p, out var known) ? known : saved?.Find(c => c.PartId == pid && c.PartOrdinal == ord);
            // its ordinal here, whatever it had on the craft it came from
            yield return (p, new CameraDef { Name = d?.Name ?? (pid == StarlinkCamId ? $"Starlink cam {ord + 1}" : $"Camera {ord + 1}"), PartId = pid, PartOrdinal = ord, Direction = d?.Direction ?? (pid == StarlinkCamId ? PodDirection : LensDirection), CamIndex = d?.CamIndex ?? -1,
                FovDeg = d?.FovDeg ?? new CameraDef().FovDeg, YawDeg = d?.YawDeg ?? 0, PitchDeg = d?.PitchDeg ?? 0, RollDeg = d?.RollDeg ?? 0, OffsetX = d?.OffsetX ?? 0, OffsetY = d?.OffsetY ?? 0, OffsetZ = d?.OffsetZ ?? 0 });
        }
    }

    internal static (double3, double3, double3, double)? PlacedPose(Vehicle vehicle, Part part, CameraDef def) => TryLook(vehicle, part, def, out double3 at, out double3 fwd, out double3 up) ? (at, fwd, up, def.FovDeg) : null;

    public static bool TryPose(Vehicle vehicle, Part part, CameraDef def, out double3 positionEcl, out doubleQuat rotation)
    {
        bool ok = TryLook(vehicle, part, def, out positionEcl, out double3 fwd, out double3 up);
        rotation = ok ? Camera.LookAtRotation(fwd, up) : doubleQuat.Identity;
        return ok;
    }

    private static bool TryLook(Vehicle vehicle, Part part, CameraDef def, out double3 positionEcl, out double3 fwdEcl, out double3 upEcl)
    {
        positionEcl = fwdEcl = upEcl = default;
        try
        {
            var (fwd, up) = Axes(def.Direction);
            Builtin? bc = null;
            if (def.Direction == BuiltinDirection && def.CamIndex >= 0 && BuiltinCams().TryGetValue(TemplateId(part), out var bl) && def.CamIndex < bl.Count)
            {
                bc = bl[def.CamIndex];
                fwd = bc.Fwd;
                up = bc.Up;
            }
            double3 right = double3.Cross(fwd, up).Normalized();
            if (def.YawDeg != 0) { fwd = Rotate(fwd, up, def.YawDeg); right = Rotate(right, up, def.YawDeg); }
            if (def.PitchDeg != 0) { fwd = Rotate(fwd, right, def.PitchDeg); up = Rotate(up, right, def.PitchDeg); }
            if (def.RollDeg != 0) up = Rotate(up, fwd, def.RollDeg);

            doubleQuat part2Cce = part.Asmb2VehicleAsmb.Concatenate(vehicle.Asmb2Cce);
            double3 off = new(def.OffsetX, def.OffsetY, def.OffsetZ);
            if (def.Direction == LensDirection) off += LensOffset;
            if (bc != null) off += bc.Pos;
            double3 offsetAsmb = off.Transform(part.Asmb2VehicleAsmb);
            positionEcl = vehicle.GetPositionEcl() + vehicle.PosAsmbToBody(part.PositionVehicleAsmb + offsetAsmb).Transform(vehicle.Body2Cce);
            (fwdEcl, upEcl) = (fwd.Transform(part2Cce), up.Transform(part2Cce));
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Which camera mod drives the main view (KittenCam, KittenToolCam): a shared slot in the AppDomain, no reference to
/// each other. Taking the view writes your name; a mod that finds another name there lets go.
/// </summary>
internal static class Owner
{
    private const string Key = "Kitten.MainViewOwner";
    private const string Me = "KittenCam";

    public static void Claim() => AppDomain.CurrentDomain.SetData(Key, Me);
    public static void Release() { if (IsMine) AppDomain.CurrentDomain.SetData(Key, null); }
    public static bool IsMine => AppDomain.CurrentDomain.GetData(Key) as string is null or Me;
}

/// <summary>The main screen looking through a vehicle camera (costs nothing: the main camera just moves).</summary>
internal static class MainView
{
    public static CameraDef? Def { get; private set; }
    public static Vehicle? Vehicle { get; private set; }
    private static CameraMode _prevMode = CameraMode.Orbit;

    /// <summary>The pilot's own field of view (KSA settings, display.fieldOfView): what the normal camera uses.</summary>
    private static float NormalFov
    {
        get
        {
            try { int f = GameSettings.Current.FieldOfView; if (f > 1 && f < 170) return f; } catch { }
            return 50;
        }
    }

    /// <summary>
    /// The camera as after a launch, whatever state it is in: our binding off, Orbit mode, following the controlled
    /// vehicle, the game's own field of view.
    /// </summary>
    public static void ResetToNormal()
    {
        IGameViewport vp;
        try { vp = ViewportRegistry.MainViewport; } catch { return; }
        Cameras.Unbind(vp.BaseCamera);
        Def = null;
        Vehicle = null;
        try
        {
            vp.SetCameraMode(CameraMode.Orbit);
            vp.BaseCamera.SetFieldOfView(NormalFov);
            // follow the controlled vehicle again only if needed, KEEPING its "follow terrain" (tidal locking) state:
            // forcing it off left the third-person camera odd after a reset (10-05)
            Vehicle? v = Program.ControlledVehicle;
            Camera cam = vp.BaseCamera;
            if (v != null && !ReferenceEquals(cam.Following, v)) cam.SetFollow(v, cam.TidalLocking, changeControl: false, alert: false);
            Log.Info("main camera reset to the normal view");
        }
        catch (Exception ex) { Log.Warn($"camera reset: {ex.Message}"); }
    }

    public static void Enter(CameraDef def)
    {
        if (!Cameras.Locate(def, out _, out Vehicle vehicle)) return;
        IGameViewport vp = ViewportRegistry.MainViewport;
        if (Def == null)
        {
            _prevMode = (vp as ViewportBase)?.Mode ?? CameraMode.Orbit;
            if (_prevMode == CameraMode.Fixed) _prevMode = CameraMode.Orbit;
        }
        Owner.Claim();                         // KittenToolCam (if installed) lets go of the main view
        Cameras.Bind(vp.BaseCamera, def);      // bound BEFORE Fixed mode: KSA's own Fixed code must never run
        Cameras.SafeFixed(vp);
        vp.SetCameraMode(CameraMode.Fixed);
        vp.BaseCamera.SetFieldOfView(def.FovDeg);
        Def = def;
        Vehicle = vehicle;
    }

    public static void Exit()
    {
        if (Def == null) return;
        Owner.Release();
        IGameViewport vp;
        try { vp = ViewportRegistry.MainViewport; } catch { Def = null; Vehicle = null; return; }   // game shutting down
        Cameras.Unbind(vp.BaseCamera);
        vp.SetCameraMode(_prevMode);
        vp.BaseCamera.SetFieldOfView(NormalFov);
        Def = null;
        Vehicle = null;
    }

    /// <summary>- / = keys: previous / next camera part on the main screen; past either end, the normal view.</summary>
    public static void Keys(List<CameraDef>? cams)
    {
        if (cams == null || cams.Count == 0) return;
        if (Brutal.ImGuiApi.ImGui.GetIO().WantTextInput) return;
        int step = Brutal.ImGuiApi.ImGui.IsKeyPressed(Brutal.ImGuiApi.ImGuiKey.Equal, false) ? 1
                 : Brutal.ImGuiApi.ImGui.IsKeyPressed(Brutal.ImGuiApi.ImGuiKey.Minus, false) ? -1 : 0;
        if (step == 0) return;
        int cur = Def == null ? -1 : cams.IndexOf(Def);
        int next = cur < 0 ? (step > 0 ? 0 : cams.Count - 1) : cur + step;
        if (next < 0 || next >= cams.Count) Exit();
        else Enter(cams[next]);
    }

    public static void Update()
    {
        if (Def == null) return;
        // the pilot changed the camera mode with KSA's own key: let go of it (we'd keep posing a camera KSA now drives)
        // another camera mod (KittenToolCam) took the main view: let go, it drives the camera now
        if (!Owner.IsMine)
        {
            Cameras.Unbind(ViewportRegistry.MainViewport.BaseCamera);
            Def = null;
            Vehicle = null;
            Log.Info("main view handed over to another camera mod");
            return;
        }
        if ((ViewportRegistry.MainViewport as ViewportBase)?.Mode != CameraMode.Fixed)
        {
            Owner.Release();
            Cameras.Unbind(ViewportRegistry.MainViewport.BaseCamera);
            ViewportRegistry.MainViewport.BaseCamera.SetFieldOfView(NormalFov);
            Def = null;
            Vehicle = null;
            return;
        }
        if (!Cameras.Locate(Def, out _, out Vehicle v)) { Log.Info("main view: the camera's part is gone, back to the normal view"); Exit(); return; }
        Vehicle = v;
        ViewportRegistry.MainViewport.BaseCamera.SetFieldOfView(Def.FovDeg);
    }
}

/// <summary>A camera feed: one of KSA's 4 secondary viewports, drawn in our window.</summary>
internal sealed class Feed : IViewportOwner
{
    public CameraDef Def = null!;
    public Vehicle Vehicle = null!;
    public IGameViewport? Viewport;
    public bool Maximized;
    public bool Detached;
    /// <summary>A feed another mod asked for (ExternalFeeds): posed by its delegate, not by a camera part, never shown
    /// in our window; closed when nobody has wanted it for a while.</summary>
    public Func<(double3 posEcl, double3 fwdEcl, double3 upEcl, double fovDeg)?>? External;
    public string Key = "";
    public double WantedAt;
    public bool Drawn;
    /// <summary>External feeds: at most one picture every Interval seconds (0: as often as its turn comes).</summary>
    public double Interval, DrawnAt;
    /// <summary>The size of its picture, (0, 0): the setting's.</summary>
    public (int w, int h) Shape;
}

internal static class Feeds
{
    public static readonly List<Feed> Open = new();
    /// <summary>Our own feeds (camera parts), the ones our window shows: not another mod's.</summary>
    public static List<Feed> Own => Open.FindAll(f => f.External == null);
    private static int _frame, _cursor;

    public static bool Owns(object viewport)
    {
        foreach (var f in Open) if (ReferenceEquals(f.Viewport, viewport)) return true;
        return false;
    }

    public static string? Add(CameraDef def)
    {
        if (!Cameras.Locate(def, out _, out Vehicle vehicle)) return "this camera's part is not here";
        foreach (var f in Open) if (f.Def == def) return null;
        var feed = new Feed { Def = def, Vehicle = vehicle };
        if (!ViewportRegistry.TryClaimSecondaryViewport(feed, out IGameViewport? vp))
            return "no free view left (KSA has 4 secondary views; close a feed or KSA's own extra cameras)";
        feed.Viewport = vp;
        vp.SetName("KittenCam " + def.Name);
        Cameras.Bind(vp.BaseCamera, def);
        Cameras.SafeFixed(vp);
        vp.SetCameraMode(CameraMode.Fixed);
        vp.BaseCamera.SetFollow(vehicle, false, changeControl: false, alert: false);
        vp.BaseCamera.SetFieldOfView(def.FovDeg);
        ApplyResolution(feed);
        vp.SetVisible(false);
        Open.Add(feed);
        Log.Info($"feed opened: {def.Name} on {vehicle.Id}");
        return null;
    }

    /// <summary>KSA creates its views at 500x500 and resizes them a frame later: renderer copies wait for the real size
    /// (building at 500x500 first and again at the real size used up KSA's bindless samplers, 10-05).</summary>
    public static bool AtRequestedSize(Feed f)
    {
        if (f.Viewport == null) return false;
        var (w, h) = f.Shape.w > 0 ? f.Shape : Settings.Resolutions[Math.Clamp(Settings.Current.Resolution, 0, Settings.Resolutions.Length - 1)];
        return f.Viewport.Size.X == w && f.Viewport.Size.Y == h;
    }

    public static void ApplyResolution(Feed f)
    {
        var (w, h) = f.Shape.w > 0 ? f.Shape : Settings.Resolutions[Math.Clamp(Settings.Current.Resolution, 0, Settings.Resolutions.Length - 1)];
        (f.Viewport as ViewportBase)?.RequestResize(new int2(w, h));
    }

    public static void Remove(Feed f)
    {
        Open.Remove(f);
        if (f.Viewport != null)
        {
            History.Forget(f.Viewport);
            // back to Orbit before letting it go: KSA updates hidden views too, and its Fixed code crashes unposed
            try { f.Viewport.SetCameraMode(CameraMode.Orbit); } catch (Exception ex) { Log.Debug($"mode: {ex.Message}"); }
            Cameras.Unbind(f.Viewport.BaseCamera);
            f.Viewport.SetVisible(false);
            try { ViewportRegistry.ReleaseSecondaryViewport(f); } catch (Exception ex) { Log.Debug($"release: {ex.Message}"); }
        }
    }

    public static void CloseAll()
    {
        for (int i = Open.Count - 1; i >= 0; i--) Remove(Open[i]);
    }

    /// <summary>
    /// Once per frame: which feeds KSA draws this frame. In turns, one feed every FramesPerFeed frames, so the cost is
    /// that of ONE small extra view whatever the number of feeds; the others keep showing their last picture.
    /// </summary>
    public static void Update(bool windowShown)
    {
        double now = Environment.TickCount64 / 1000.0;
        for (int i = Open.Count - 1; i >= 0; i--)
        {
            var f = Open[i];
            if (f.External != null)
            {
                // kept 20 s unwanted, not drawn (reopening one rebuilds its renderers: a hitch each time the pilot looked
                // away, 10-31); a view another camera needs frees sooner (ExternalFeeds.Want)
                if (now - f.WantedAt > 20) { Log.Info($"external feed {f.Key}: no longer wanted, closed"); Remove(f); }
                continue;
            }
            if (!Cameras.Locate(f.Def, out _, out Vehicle v)) { Log.Info($"feed {f.Def.Name}: part gone, closed"); Remove(f); continue; }
            if (v != f.Vehicle)
            {
                // staged: the camera now rides another vehicle; follow that one
                Log.Info($"feed {f.Def.Name}: now on {v.Id}");
                f.Vehicle = v;
                try { f.Viewport?.BaseCamera.SetFollow(v, false, changeControl: false, alert: false); } catch { }
            }
            f.Viewport?.BaseCamera.SetFieldOfView(f.Def.FovDeg);
        }
        _frame++;
        if (Open.Count == 0) return;
        var s = Settings.Current;
        // the feeds that want pictures now: ours while the window is shown, another mod's while it asks for them
        Active.Clear();
        foreach (var f in Open)
        {
            bool on = f.External != null ? now - f.WantedAt < 0.5 && now - f.DrawnAt >= f.Interval : windowShown;
            if (on) Active.Add(f); else f.Viewport?.SetVisible(false);
        }
        int n = Active.Count;
        if (n == 0) return;
        if (s.AllFeedsEveryFrame)
        {
            foreach (var f in Active) { f.Viewport?.SetVisible(true); f.Drawn = true; f.DrawnAt = now; }
            return;
        }
        int every = Math.Max(1, s.FramesPerFeed);
        int pick = -1;
        if (_frame % every == 0) pick = _cursor++ % n;
        for (int i = 0; i < n; i++)
        {
            Active[i].Viewport?.SetVisible(i == pick);
            if (i == pick) { Active[i].Drawn = true; Active[i].DrawnAt = now; }
        }
    }

    private static readonly List<Feed> Active = new();

    /// <summary>Closes the external view wanted longest ago (unwanted for at least 'idle' s); false if none.</summary>
    public static bool FreeIdleExternal(double idle)
    {
        double now = Environment.TickCount64 / 1000.0;
        Feed? old = null;
        foreach (var f in Open)
            if (f.External != null && now - f.WantedAt >= idle && (old == null || f.WantedAt < old.WantedAt)) old = f;
        if (old == null) return false;
        Log.Info($"external feed {old.Key}: closed for another view");
        Remove(old);
        return true;
    }

    /// <summary>Opens a feed for another mod (ExternalFeeds), posed by its delegate.</summary>
    public static Feed? AddExternal(string key, Vehicle follow, Func<(double3, double3, double3, double)?> pose)
    {
        var feed = new Feed { Key = key, Vehicle = follow, External = pose, WantedAt = Environment.TickCount64 / 1000.0, Shape = ExternalFeeds._shape.GetValueOrDefault(key) };
        if (!ViewportRegistry.TryClaimSecondaryViewport(feed, out IGameViewport? vp)) return null;
        feed.Viewport = vp;
        vp.SetName("KittenCam " + key);
        Cameras.SafeFixed(vp);
        vp.SetCameraMode(CameraMode.Fixed);
        vp.BaseCamera.SetFollow(follow, false, changeControl: false, alert: false);
        ApplyResolution(feed);
        vp.SetVisible(false);
        Open.Add(feed);
        Log.Info($"external feed opened: {key} on {follow.Id}");
        return feed;
    }

    /// <summary>Poses an external feed's camera (FixedController.OnFrame); false if the camera is not one.</summary>
    public static bool PoseExternal(Camera camera)
    {
        foreach (var f in Open)
        {
            if (f.External == null || f.Viewport == null || !ReferenceEquals(f.Viewport.BaseCamera, camera)) continue;
            try
            {
                if (f.External() is var (pos, fwd, up, fov))
                {
                    camera.PositionEcl = pos;
                    camera.LocalRotation = Camera.LookAtRotation(fwd, up);
                    camera.SetFieldOfView((float)fov);
                }
            }
            catch (Exception ex) { Log.Debug($"external pose {f.Key}: {ex.Message}"); }
            return true;
        }
        return false;
    }
}
