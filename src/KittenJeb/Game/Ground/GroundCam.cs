using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>Starbase from above, and the wheel of a transporter (user 12-26: "me molaria que fueran de verdad vehiculos y ponerme a jugar con los SPMT y los stand").
/// Opened and closed only by the pilot. The camera goes back as it was.</summary>
internal static class GroundCam
{
    public static bool On { get; private set; }
    /// <summary>The transporter being driven, null: only looking.</summary>
    public static Rig? Driven { get; private set; }
    public static string Say = "";
    /// <summary>Someone the view goes along with, until the keys take it elsewhere.</summary>
    public static Func<Pt?>? With;
    /// <summary>Mission control (Control/ControlRoom.cs): the eye itself on the planet, the way it looks and its field of view, instead of the view from above.</summary>
    public static Func<(double3 at, double3 look, double3 up, double fov)>? Inside { get; private set; }
    private static float _fovWas;
    private static bool _failed;
    private static double _e, _n, _z = 4, _dist = 130, _head = 1.2, _pitch = 0.75, _last, _opened;
    private static CameraMode _was;

    public static void Apply(Harmony h)
    {
        try { h.Patch(AccessTools.Method(typeof(FixedController), "OnFrame", new[] { typeof(IViewport), typeof(double) }), prefix: new HarmonyMethod(typeof(GroundCam), nameof(CameraPrefix))); }
        catch (Exception ex) { _failed = true; Log.Error("ground view: camera hook failed", ex); }
        // the names KSA writes over the world stood on the room's walls and screens
        try
        {
            h.Patch(AccessTools.Method(typeof(Celestial), "DrawLocationsUi"), prefix: new HarmonyMethod(typeof(GroundCam), nameof(NamesPrefix)));
            h.Patch(AccessTools.Method(typeof(IOrbiter), "OnDrawUi", new[] { typeof(IOrbiter), typeof(IGameViewport), typeof(string), typeof(ImGuiWindowFlags) }), prefix: new HarmonyMethod(typeof(GroundCam), nameof(NamesPrefix)));
            // the orbits, with their Ap and Pe: KSA draws them once what the camera goes with is 500 km away, a ship on its way up (user 12-29, over the room's windows)
            foreach (string m in new[] { "ShouldDrawUiOrLines", "ShouldDrawLines" })
                h.Patch(AccessTools.Method(typeof(Astronomical), m, new[] { typeof(Astronomical), typeof(IViewport), typeof(Orbit) }), prefix: new HarmonyMethod(typeof(GroundCam), nameof(OrbitsPrefix)));
        }
        catch (Exception ex) { Log.Error("ground view: the names stay over the room", ex); }
    }

    private static bool NamesPrefix() => !(On && Inside != null);
    private static bool OrbitsPrefix(IViewport inViewport, ref bool __result)
    {
        if (!On || Inside == null || inViewport.Mode == CameraMode.Map) return true;
        return __result = false;
    }

    /// <summary>Why it cannot be opened, "" when it can.</summary>
    public static string WhyNot => _failed ? "the camera cannot be moved" : !GroundOps.On ? "Starbase is not there" : StarAntRts.On ? "leave the base view first"
        : Program.ControlledVehicle is not { } v || v.Orbit?.Parent is Celestial { Id: "Earth" } ? "" : "only from a vehicle at the Earth";

    public static void Open(double e, double n)
    {
        Outside();
        if (!On)
        {
            if (WhyNot.Length > 0) return;
            IGameViewport vp = Program.MainViewport;
            _was = (vp as ViewportBase)?.Mode ?? CameraMode.Orbit;
            if (_was == CameraMode.Fixed) _was = CameraMode.Orbit;
            // a game with no vehicle in it yet: the Earth is what the camera goes with
            if (Program.ControlledVehicle == null && GroundSite.Ready(out Celestial earth) && vp.GetCamera() is { } cam && !ReferenceEquals(cam.Following, earth)) cam.SetFollow(earth, false, false, false);
            On = true;
            try { if (vp.FixedController.CameraRotation.LengthSquared() < 1e-6) vp.FixedController.CameraRotation = new double3(1, 0, 0); } catch { }
            vp.SetCameraMode(CameraMode.Fixed);
            _last = _opened = Environment.TickCount64 / 1000.0;
            Log.Info("ground view on");
        }
        With = null;
        _e = e; _n = n; _z = 4;
        if (_dist < 12) _dist = 40;
        _pitch = Math.Max(_pitch, 0.1);
    }

    /// <summary>Looking at a point so high over the ground, from so far off and from there: also under a roof.</summary>
    public static void OpenAt(double e, double n, double z, double dist, double head, double pitch)
    {
        Leave();
        Open(e, n);
        if (!On) return;
        _z = z; _dist = dist; _head = head; _pitch = pitch; Say = "";
    }

    /// <summary>KSA gives the field of view in radians and takes it in degrees: until 374 the room's zoom stayed on the camera after leaving it.</summary>
    internal static float Degrees(float rad) => (float)(rad * 180 / Math.PI);

    public static void OpenInside(Func<(double3 at, double3 look, double3 up, double fov)> eye)
    {
        Leave();
        Open(0, 0);
        if (!On) return;
        _fovWas = Degrees(Program.MainViewport.GetCamera().GetFieldOfView());
        Inside = eye;
    }

    /// <summary>Out of the room: the camera has its own field of view back.</summary>
    private static void Outside()
    {
        if (Inside == null) return;
        Inside = null;
        try { if (_fovWas > 1) Program.MainViewport.GetCamera().SetFieldOfView(_fovWas); } catch (Exception ex) { Log.Debug($"ground view: {ex.Message}"); }
        KittenJeb.Game.Control.ControlRoom.Left();
    }

    public static void Close()
    {
        if (!On) return;
        Outside();
        Leave();
        With = null;
        On = false;
        try { Program.MainViewport.SetCameraMode(_was); } catch (Exception ex) { Log.Debug($"ground view: {ex.Message}"); }
        Log.Info("ground view off");
    }

    public static void Drive(Rig r)
    {
        if (r.Job != null) { Say = $"{r.Name} is at work: stop it first"; return; }
        Leave();
        Open(r.E, r.N);
        if (!On) return;
        Driven = r;
        r.Manual = true;
        _head = r.H; _pitch = 0.45; _dist = Math.Min(_dist, 70);
        Say = "";
    }

    /// <summary>Hands off the wheel: it stands where it is.</summary>
    public static void Leave()
    {
        if (Driven is not { } r) return;
        r.Manual = false; r.V = r.Side = r.Yaw = 0; r.Say = "";
        Driven = null;
    }

    private static bool CameraPrefix(FixedController __instance)
    {
        // only the player's own view: the live pictures have a fixed camera too, and all three showed the room itself (user 12-28: "no va ninguna pantalla de las de video")
        if (!On || !ReferenceEquals(__instance, ViewportRegistry.MainViewport.FixedController) || !GroundSite.Ready(out Celestial c)) return true;
        try
        {
            if (Inside is { } eye)
            {
                var (p0, l0, u0, fov) = eye();
                doubleQuat q0 = c.GetCcf2Cce();
                __instance.Camera.PositionEcl = c.GetPositionEcl() + p0.Transform(q0);
                double3 r0 = double3.Cross(l0, u0).Normalized();
                __instance.Camera.LocalRotation = Camera.LookAtRotation(l0.Transform(q0), double3.Cross(r0, l0).Transform(q0));
                __instance.Camera.SetFieldOfView((float)fov);
                return false;
            }
            if (With?.Invoke() is { } him) { _e = him.E; _n = him.N; }
            GroundSite.Axes(_e, _n, _head, out double3 up, out double3 ahead, out _);
            double3 at = GroundSite.Point(_e, _n, _z), pos = at + up * (_dist * Math.Sin(_pitch)) - ahead * (_dist * Math.Cos(_pitch));
            double3 look = (at - pos).Normalized(), right = double3.Cross(look, up).Normalized();
            doubleQuat q = c.GetCcf2Cce();
            __instance.Camera.PositionEcl = c.GetPositionEcl() + pos.Transform(q);
            __instance.Camera.LocalRotation = Camera.LookAtRotation(look.Transform(q), double3.Cross(right, look).Transform(q));
            return false;
        }
        catch (Exception ex) { Log.Debug($"ground view: {ex.Message}"); return true; }
    }

    /// <summary>How far the view may be taken: the pads, the factory, the road and Massey's (it stopped at the factory: asked for Massey's, it showed a meadow, 12-28).</summary>
    internal static Pt Keep(Pt p) => new(Math.Clamp(p.E, MasseyAt.E0 - 500, 700), Math.Clamp(p.N, MasseyAt.N0 - 500, 500));

    /// <summary>Once a frame, from the drawing: the hands on the keys and the mouse. overUi: the mouse is on a panel.</summary>
    public static void Hands(bool overUi)
    {
        if (!On) return;
        if (!GroundOps.On || Program.IsEditorOpen || (Program.MainViewport as ViewportBase)?.Mode is { } m && m != CameraMode.Fixed && Environment.TickCount64 / 1000.0 - _opened > 1) { Leave(); Outside(); On = false; return; }     // the map, a cabin: KSA has the camera
        double wall = Environment.TickCount64 / 1000.0, dt = Math.Clamp(wall - _last, 0, 0.1);
        _last = wall;
        if (Inside != null) { KittenJeb.Game.Control.ControlRoom.Hands(overUi); return; }
        ImGuiIOPtr io = ImGui.GetIO();
        bool keys = !io.WantCaptureKeyboard;
        double K(ImGuiKey plus, ImGuiKey minus) => !keys ? 0 : (ImGui.IsKeyDown(plus) ? 1 : 0) - (ImGui.IsKeyDown(minus) ? 1 : 0);
        double w = K(ImGuiKey.W, ImGuiKey.S), a = K(ImGuiKey.A, ImGuiKey.D), q = K(ImGuiKey.Q, ImGuiKey.E);
        if (!overUi && io.MouseWheel != 0) _dist = Math.Clamp(_dist * Math.Pow(0.87, io.MouseWheel), With != null ? 1.6 : _z > 4 ? 3 : 12, 900);
        if (!overUi && ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            _head -= io.MouseDelta.X * 0.005;
            _pitch = Math.Clamp(_pitch + io.MouseDelta.Y * 0.004, Math.Max(-0.9, -Math.Asin(Math.Clamp((_z - (With != null ? 0.4 : 1.2)) / _dist, 0.02, 0.9))), 1.5);
        }
        if (Driven is { } r && GroundOps.Yard is { } y)
        {
            if (!y.Rigs.Contains(r)) { Driven = null; return; }
            // the game stopped: it does not move either
            double run = Universe.GetSimulationSpeed() > 0 ? dt : 0, h0 = r.H;
            if (keys && ImGui.IsKeyPressed(ImGuiKey.F)) { string no = y.TakeOrSet(r); Say = no; }
            if (r.Job == null) { y.Drive(r, w * y.Pace, q * y.Pace, a, run); if (r.Say.Length > 0) Say = r.Say; else if (w != 0 || a != 0 || q != 0) Say = ""; }
            _head += GroundYard.Wrap(r.H - h0);
            double k = Math.Min(1, dt * 6);
            _e += (r.E - _e) * k; _n += (r.N - _n) * k;
            return;
        }
        if (With != null)
        {
            if (w == 0 && a == 0 && K(ImGuiKey.R, ImGuiKey.F) == 0) { _head += q * 1.2 * dt; return; }
            With = null; _z = Math.Max(_z, 2);
        }
        Pt f = Pt.Dir(_head), go = f * w + new Pt(-f.N, f.E) * a;
        double v = 0.8 * Math.Clamp(_dist, 14, 300) * dt;
        _z = Math.Clamp(_z + K(ImGuiKey.R, ImGuiKey.F) * v * 0.6, 2, 90);
        Pt to = Keep(new Pt(_e + go.E * v, _n + go.N * v)); _e = to.E; _n = to.N;
        _head += q * 1.2 * dt;
    }
}
