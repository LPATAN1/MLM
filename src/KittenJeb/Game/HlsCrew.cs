using System;
using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS V3 crew inside their ship (user 10-30): Y unbuckles the kitten from its seat (it stands beside it on the
/// deck, not out at the airlock) or sits a kitten standing by a free seat down in it; V looks through the kitten's eyes
/// (first person: the mouse looks about, HlsCrewView.cs). While a kitten is inside the nose (or in first person) the
/// interior is drawn in every view (HlsInterior), as KSA only draws it from a seat. Keys free in KSA's default map.
/// </summary>
internal static partial class HlsCrew
{
    /// <summary>The seat a kitten just got up from (nose frame Y, Z of its standing spot and the floor h) - picked up by
    /// HlsElevator.SpawnPostfix instead of the airlock.</summary>
    public static (double y, double z, double floorH)? PendingStand;

    public static bool FirstPerson { get; private set; }
    // the mouse wheel's zoom in first person and in a seat (user 10-31); back to the pilot's own field of view after
    private static double _zoom = 1;
    private static bool _zoomed;
    private static KittenEva? _fpKitten;
    /// <summary>The kitten (or Optimus) whose eyes the camera is in.</summary>
    public static KittenEva? FirstPersonKitten => FirstPerson ? _fpKitten : null;

    private const double SitReach = 0.9;          // m from a seat's point a kitten can sit down in it
    private const double FloorDeck2 = 39.05;      // the seats' gallery (tools/hls/iva.py DECK2)

    public static void Apply(Harmony harmony)
    {
        try
        {
            var fixedOn = AccessTools.Method(typeof(FixedController), "OnFrame", new[] { typeof(IViewport), typeof(double) });
            if (fixedOn != null) harmony.Patch(fixedOn, prefix: new HarmonyMethod(typeof(HlsCrew), nameof(FixedOnFramePrefix)));
            var crewDraw = AccessTools.Method(typeof(Vehicle), "UpdateSeatedCrewRenderData", new[] { typeof(IViewport), typeof(int) });
            if (crewDraw != null) harmony.Patch(crewDraw, postfix: new HarmonyMethod(typeof(HlsCrew), nameof(SeatedCrewPostfix)));
            // sitting down takes the standing kitten out of the game: at the point of the frame where KSA itself boards one (12-13 and 12-16: done in
            // our own update KSA still had it in that frame's drawing list and animated what was gone - the game closed on the Y key). And whatever
            // takes a kitten out: one that is gone is not drawn.
            var input = AccessTools.Method(typeof(InputEvents), "ApplyInputEvents");
            if (input != null) { harmony.Patch(input, postfix: new HarmonyMethod(typeof(HlsCrew), nameof(SitPostfix))); _sitHooked = true; }
            var kittenDraw = AccessTools.DeclaredMethod(typeof(KittenEva), "UpdateRenderData", new[] { typeof(IViewport), typeof(int) });
            var board = AccessTools.Method(typeof(KittenEva), nameof(KittenEva.BoardVehicle));
            if (board != null) harmony.Patch(board, prefix: new HarmonyMethod(typeof(HlsCrew), nameof(BoardPrefix)));
            if (kittenDraw != null) harmony.Patch(kittenDraw, prefix: new HarmonyMethod(typeof(HlsCrew), nameof(KittenDrawPrefix)));
            Log.Info($"HLS crew: sitting down with KSA's own boarding step {(input != null ? "on" : "MISSING")}, gone kittens not drawn {(kittenDraw != null ? "on" : "MISSING")}");
            ApplyView(harmony);
            Log.Info($"HLS crew: first-person camera hook {(fixedOn != null ? "on" : "MISSING")}, seated crew of a nearby HLS {(crewDraw != null ? "on" : "MISSING")}");
        }
        catch (Exception ex)
        {
            Log.Error("HLS crew: hooking failed", ex);
        }
    }

    private static bool IsHls(Vehicle v)
    {
        foreach (IVASeat s in v.Parts.Modules.Get<IVASeat>())
            if ((s.TemplateId ?? "").StartsWith("KJHLS_IVA", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Once a frame (Mod.Frame).</summary>
    public static void Update()
    {
        try
        {
            Vehicle? cv = Program.ControlledVehicle;
            bool keys = !ImGui.GetIO().WantTextInput;
            if (keys && ImGui.IsKeyPressed(ImGuiKey.Y, repeat: false))
            {
                if (cv is KittenEva k) { if (!Rover.RoverCrew.YKey(k) && !Base.HabScreens.YKey(k)) PickSeat(k); }
                else if (cv != null && IsHls(cv)) GetUp(cv);
                else if (cv != null && Rover.RoverOps.Is(cv)) { if (!Rover.RoverWalk.YKey(cv)) Rover.RoverCrew.GetOut(cv); }
            }
            if (keys && ImGui.IsKeyPressed(ImGuiKey.V, repeat: false))
            {
                if (cv is KittenEva kv) SetFirstPerson(!(FirstPerson && ViewportRegistry.MainViewport.Mode == CameraMode.Fixed), kv);     // from another view (C, the map): back into its eyes
                else if (cv != null && (IsHls(cv) || Rover.RoverOps.Is(cv))) ToggleSeatView(cv);
            }
            if (keys) SuitLamps.Key(cv);
            if (!_sitHooked) SitPostfix();
            if (FirstPerson && (cv is not KittenEva || cv != _fpKitten)) SetFirstPerson(false, null);
            KeepSeatView(cv);
            ViewUpdate();
            // the interior drawn whenever the camera is near an HLS (through the windows, walking inside, first person);
            // farther off only from a seat, as KSA - it then costs nothing (user 10-30: "otra vez sin interior")
            HlsInterior.SetDrawn(FirstPerson || CameraNearHls(cv, DrawRange));
            WheelZoom(cv);
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS crew: {ex.Message}");
        }
    }

    private const double DrawRange = 25.0;      // m from the camera to an HLS within which its interior is drawn (60 m: 15 fps on a landing, 10-30)

    private static bool CameraNearHls(Vehicle? cv, double range)
    {
        if (cv == null) return false;
        Vehicle? host = cv is KittenEva k ? HlsElevator.NearbyHls(k, range + 20) : IsHls(cv) ? cv : null;
        if (host == null) return false;
        try
        {
            double3 cam = ViewportRegistry.MainViewport.BaseCamera.PositionEcl;
            return (cam - host.GetPositionEcl()).Length() < range + host.BoundingSphereRadiusBody;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>KSA draws seated kittens only for the controlled vehicle (Program calls this on it alone): with a kitten
    /// out walking, the HLS's other crew vanished from their seats (user 10-30). Its crew drawn here too.</summary>
    private static void SeatedCrewPostfix(Vehicle __instance, IViewport viewport, int inFrameIndex)
    {
        try
        {
            if (__instance is not KittenEva k) return;
            if (Rover.RoverCrew.Seen(k) is { } rover) { double4x4 mr = rover.GetMatrixAsmb2Ego(viewport.GetCamera()); foreach (IVASeat seat in rover.Crew) seat.UpdateSeatedRenderable(viewport, inFrameIndex, Program.GetPlayerDeltaTime(), in mr, Program.ReceivesVesselReflectionProbe(viewport, rover)); }
            if (HlsElevator.NearbyHls(k, 80) is not Vehicle host || host == __instance) return;
            double4x4 m = host.GetMatrixAsmb2Ego(viewport.GetCamera());
            double dt = Program.GetPlayerDeltaTime();
            foreach (IVASeat seat in host.Crew)
                seat.UpdateSeatedRenderable(viewport, inFrameIndex, dt, in m, Program.ReceivesVesselReflectionProbe(viewport, host));
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS crew draw: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ seats

    private static void GetUp(Vehicle v)
    {
        IVASeat? seat = null;
        try
        {
            if (ViewportRegistry.MainViewport is IGameViewport gv && gv.Mode == CameraMode.IVA && gv.IvaController.Seat is IVASeat s
                && s.AssignedKittenHash != KeyHash.Zero) seat = s;
        }
        catch { }
        if (seat == null)
            foreach (IVASeat s in v.Parts.Modules.Get<IVASeat>())
                if (s.AssignedKittenHash != KeyHash.Zero) { seat = s; break; }
        if (seat == null) { Log.Info($"'{v.Id}': Y - nobody seated"); return; }
        // the standing spot: the first one clear of every wall, railing and seat round the seat (behind it toward the
        // deck's middle first; a fixed spot behind it was ON the gallery railing - the kitten shook between the two, 10-30)
        double3 p = seat.PositionAsmb, f = double3.Normalize(seat.ForwardAxisAsmb);
        double ty = -f.Z, tz = f.Y;
        (double y, double z) spot = (p.Y - f.Y * 0.65, p.Z - f.Z * 0.65);
        foreach (var (back, side) in new[] { (0.62, 0.0), (0.55, 0.45), (0.55, -0.45), (0.0, 0.62), (0.0, -0.62), (-0.55, 0.0), (0.45, 0.62), (0.45, -0.62) })
        {
            double y = p.Y - f.Y * back + ty * side, z = p.Z - f.Z * back + tz * side;
            if (HlsDecks.Free(FloorDeck2, y, z)) { spot = (y, z); break; }
        }
        PendingStand = (spot.y, spot.z, FloorDeck2);
        bool ok = (EVADoor.PerformEvaForSeat(v, seat) == EvaRequest.Queued);
        if (!ok) PendingStand = null;
        Log.Info($"'{v.Id}': Y - kitten up from {seat.TemplateId} -> {ok}");
    }

    private static (KittenEva k, Vehicle host, IVASeat seat)? _sitNext;
    private static bool _sitHooked;
    /// <summary>This kitten sits there in our next update (the rover's door).</summary>
    internal static void SitNext(KittenEva k, Vehicle host, IVASeat seat) => _sitNext = (k, host, seat);
    internal static bool Sitting => _sitNext != null;
    /// <summary>Through this kitten's eyes, or from behind it again.</summary>
    internal static void Eyes(KittenEva k, bool on) { if (on != FirstPerson || on && _fpKitten != k) SetFirstPerson(on, on ? k : null); }

    private static void SitPostfix()
    {
        if (_sitNext is not var (k, host, seat)) return;
        _sitNext = null;
        try { if (!k.IsDisposed && !host.IsDisposed) SitDown(k, host, seat); }
        catch (Exception ex) { Log.Error($"'{k.Id}': sitting down failed", ex); }
    }

    private static bool KittenDrawPrefix(KittenEva __instance) => !__instance.IsDisposed;

    /// <summary>The seat is chosen here, in our own update, where the kitten's and the ship's positions are of the same moment: in KSA's input step they
    /// are a frame apart, 85 m in a low orbit, and the kitten came out as not inside - Y did nothing, in silence (12-16).</summary>
    internal static bool BoardFreely;                 // the tests' own crew boarding
    private static double _boardAsked = double.NegativeInfinity;

    /// <summary>KittenEva.BoardVehicle prefix. KSA's own boarding (key B by the hatch, or "Enter" in the menu) puts the kitten straight in its seat:
    /// on the HLS not while the hatch is shut - the airlock was still closing its outer door (user 12-17). A second time within 6 s it does, so
    /// that nobody is ever left outside by a ship that cannot cycle.</summary>
    private static bool BoardPrefix(KittenEva __instance, Vehicle host, ref CrewSeatResult __result)
    {
        try
        {
            if (BoardFreely || host == null || !IsHls(host) || !HlsAirlock.Has(host) || HlsAirlock.HatchOpeningCached(host) > 0.9) return true;
            double wall = Environment.TickCount64 / 1000.0;
            if (wall - _boardAsked < 6)
            {
                _boardAsked = double.NegativeInfinity;
                Log.Info($"'{__instance.Id}': boards '{host.Id}' past the shut hatch (asked twice)");
                return true;
            }
            _boardAsked = wall;
            Log.Info($"'{__instance.Id}': KSA's boarding held, the hatch of '{host.Id}' is shut");
            UI.MainWindow.Notify("The airlock hatch is shut: cycle in and walk through, or board again now to go straight to the seat");
            __result = default(CrewSeatResult) == CrewSeatResult.Seated ? (CrewSeatResult)1 : default;
            return false;
        }
        catch { return true; }
    }

    private static void PickSeat(KittenEva k)
    {
        Vehicle? host = HlsElevator.NearbyHls(k, 60);
        if (host == null || HlsElevator.NosePart(host) is not Part nose || !HlsDecks.KittenInside(k, host, nose)) { Log.Info($"'{k.Id}': Y - not inside an HLS"); return; }
        // the kitten in the nose's frame (the seats' frame)
        double3 rel = (k.Orbit.StateVectors.PositionCci - host.Orbit.StateVectors.PositionCci).Transform(host.GetAsmb2Cci().Inverse());
        double3 l = (rel + host.CenterOfMassAsmb - nose.PositionVehicleAsmb).Transform(nose.Asmb2VehicleAsmb.Inverse());
        IVASeat? best = null;
        double bd = SitReach;
        foreach (IVASeat s in host.Parts.Modules.Get<IVASeat>())
        {
            if (s.AssignedKittenHash != KeyHash.Zero) continue;
            double3 d = s.PositionAsmb - l;
            double dist = Math.Sqrt(d.Y * d.Y + d.Z * d.Z + 0.25 * d.X * d.X);
            if (dist < bd) { bd = dist; best = s; }
        }
        if (best == null) { Log.Info($"'{k.Id}': Y - no free seat within {SitReach} m"); UI.MainWindow.Notify("No free seat close enough: move next to one and press Y"); return; }
        _sitNext = (k, host, best);
    }

    private static void SitDown(KittenEva k, Vehicle host, IVASeat best)
    {
        bool ok = host.AddCrew(KeyHash.Make(k.Id), best) == CrewSeatResult.Seated;   // KSA 6067: seat overload + result enum
        Log.Info($"'{k.Id}': Y - sits in {best.TemplateId} of '{host.Id}' -> {ok}");
        if (!ok) return;
        bool mine = Program.ControlledVehicle == k;                          // one of a rover's crew sitting down by itself does not take the view from who is played
        if (FirstPerson && _fpKitten == k) SetFirstPerson(false, null);
        // as KSA's own boarding (KittenEva.BoardVehicle, 6067): the suit's oxygen, water and meals back to the ship, the kitten
        // destroyed as Boarded, then the ship controlled. (k.Dispose by hand left KSA drawing the disposed kitten's animation
        // that frame: IndexOutOfRange in AnimationDirectionalBlendSampler and the game closed, 12-13 "le he dado a la Y ... crasheado")
        try
        {
            if (Universe.Rules.LifeSupport && EvaSuit.FindSuit(k.Parts) is Habitat suit
                && AccessTools.Method(typeof(KittenEva), "ReadSuitAndCargo")?.Invoke(k, new object[] { suit }) is SuitLoad load)
                host.TakeBackSuit(KeyHash.Make(k.Id), load);
        }
        catch (Exception ex) { Log.Debug($"'{k.Id}': suit back to the ship: {ex.Message}"); }
        Universe.DestroyVehicle(k, CrewDisposition.Boarded);
        if (!mine) { host.UpdateAfterPartTreeModification(); return; }
        try { Program.GetHoveredCamera().SetFollow(host, tidalLocking: true); } catch { }
        Program.ControlledVehicle = host;
        try { Program.MainViewport.OrbitController.DistancePower = host.OrbitView.DistancePower; } catch { }
        host.UpdateAfterPartTreeModification();
    }

    // ------------------------------------------------------------------ first person

    /// <summary>V from a seat: KSA's own IVA camera (Shift+C twice otherwise), in an occupied seat (user 10-30
    /// "cuando estoy sentado no puedo poner primera persona y tocar las pantallas"). Alt frees the cursor there.</summary>
    private static Vehicle? _ivaVehicle;
    private static KeyHash _ivaKitten;
    private static double _ivaAt = -1e9;

    /// <summary>KSA leaves the seat view when the vehicle it follows changes: at the staging the ship is a new vehicle, and the view
    /// jumped to third person (user 11-04). Back to the same kitten's seat. V on the same vehicle still leaves it.</summary>
    private static void KeepSeatView(Vehicle? cv)
    {
        IGameViewport vp = ViewportRegistry.MainViewport;
        double wall = Environment.TickCount64 / 1000.0;
        if (vp.Mode == CameraMode.IVA)
        {
            if (cv != null)
            {
                _ivaVehicle = cv;
                _ivaAt = wall;
                if (vp.IvaController.Seat is IVASeat now) _ivaKitten = now.AssignedKittenHash;
            }
            return;
        }
        if (cv == null || cv == _ivaVehicle || cv is KittenEva || wall - _ivaAt > 5 || !IsHls(cv)) return;
        vp.SetCameraMode(CameraMode.IVA);
        if (vp.Mode != CameraMode.IVA) return;
        IVASeat? same = null, first = null;
        foreach (IVASeat s in cv.Parts.Modules.Get<IVASeat>())
        {
            if (s.AssignedKittenHash == KeyHash.Zero) continue;
            first ??= s;
            if (s.AssignedKittenHash == _ivaKitten) same = s;
        }
        if ((same ?? first) is IVASeat seat) vp.IvaController.Seat = seat;
        _ivaVehicle = cv;
        _ivaAt = wall;
        Log.Info($"'{cv.Id}': seat view kept through the change of vehicle");
    }

    internal static void ToggleSeatView(Vehicle v)
    {
        try
        {
            IGameViewport vp = ViewportRegistry.MainViewport;
            if (vp.Mode == CameraMode.IVA) { vp.SetCameraMode(CameraMode.Orbit); return; }
            vp.SetCameraMode(CameraMode.IVA);
            if (vp.Mode != CameraMode.IVA) return;
            foreach (IVASeat s in v.Parts.Modules.Get<IVASeat>())
                if (s.AssignedKittenHash != KeyHash.Zero) { vp.IvaController.Seat = s; break; }
            Log.Info($"'{v.Id}': V - seat view (IVA)");
        }
        catch (Exception ex)
        {
            Log.Debug($"seat view: {ex.Message}");
        }
    }

    private static void SetFirstPerson(bool on, KittenEva? k)
    {
        try
        {
            IGameViewport vp = ViewportRegistry.MainViewport;
            if (on && k != null)
            {
                _fpKitten = k;
                Look.Start(new double3(1, 0, 0).Transform(k.Body2Cce), new double3(0, 0, -1).Transform(k.Body2Cce));
                _bodyWas = default;
                FirstPerson = true;
                if (vp.FixedController.CameraRotation.LengthSquared() < 1e-6) vp.FixedController.CameraRotation = new double3(1, 0, 0);
                vp.SetCameraMode(CameraMode.Fixed);
                try { vp.BaseCamera.SetFollow(k, vp.BaseCamera.TidalLocking, changeControl: false, alert: false); } catch { }
                HideHead(k, true);
            }
            else
            {
                if (_fpKitten != null && !_fpKitten.IsDisposed) HideHead(_fpKitten, false);
                FirstPerson = false;
                _fpKitten = null;
                vp.SetCameraMode(CameraMode.Orbit);
            }
            Log.Info($"first person {(FirstPerson ? "ON" : "OFF")}");
        }
        catch (Exception ex)
        {
            Log.Debug($"first person: {ex.Message}");
            FirstPerson = false;
        }
    }

    private static void HideHead(KittenEva k, bool hide)
    {
        try
        {
            object? r = typeof(KittenEva).GetField("_renderable", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(k);
            r?.GetType().GetProperty("HideHead")?.SetValue(r, hide);
            if (r != null && r.GetType().GetProperty("HideHead") == null)
                r.GetType().GetField("HideHead")?.SetValue(r, hide);
        }
        catch { }
    }

    /// <summary>Our first-person camera is posed here; KSA's own Fixed code is skipped while it is on.</summary>
    private static bool FixedOnFramePrefix(FixedController __instance)
    {
        if (!Looking || _fpKitten == null || !ReferenceEquals(__instance, ViewportRegistry.MainViewport.FixedController)) return true;
        try
        {
            KittenEva k = _fpKitten;
            Camera cam = __instance.Camera;
            double wall = Environment.TickCount64 / 1000.0, dt = Math.Clamp(wall - _lookAt, 0, 0.1);
            _lookAt = wall;
            var (frame, toWorld, want) = Stands(k);
            var (dx, dy) = MouseTurn();
            // a robot sent somewhere by an order walks by itself: the look goes round with its body, as a passenger's
            double3 body = new double3(1, 0, 0).Transform(k.Body2Cce);
            if (Sent(k) && want is double3 wu && _bodyWas.LengthSquared() > 0.5)
                dx -= Math.Atan2(double3.Dot(wu, double3.Cross(_bodyWas, body)), double3.Dot(_bodyWas, body) - double3.Dot(_bodyWas, wu) * double3.Dot(body, wu));
            _bodyWas = body;
            var (look, up) = Look.Step(frame, toWorld, want, dx, dy, dt);
            double3 fwd = Look.Heading;
            // the eyes: 0.76 m over the feet = 0.35 m over the body's centre, a little forward
            double3 eye = Optimus.Eyes(k) is (double eu, double ef) ? k.GetPositionEcl() + up * eu + fwd * ef : k.GetPositionEcl() + up * 0.35 + fwd * 0.08;
            cam.PositionEcl = eye;
            cam.LocalRotation = Camera.LookAtRotation(look, up);
            return false;
        }
        catch (Exception ex)
        {
            Log.Debug($"first person pose: {ex.Message}");
            return true;
        }
    }

    private static float NormalFov
    {
        get
        {
            try { int f = GameSettings.Current.FieldOfView; if (f > 1 && f < 170) return f; } catch { }
            return 50;
        }
    }

    /// <summary>The wheel zooms while looking through a kitten's eyes (first person, or a seat in IVA): x1 to x6.</summary>
    private static void WheelZoom(Vehicle? cv)
    {
        try
        {
            IGameViewport vp = ViewportRegistry.MainViewport;
            bool eyes = FirstPerson || (cv != null && (IsHls(cv) || Rover.RoverOps.Is(cv)) && vp.Mode == CameraMode.IVA);
            if (!eyes)
            {
                if (_zoomed) { vp.BaseCamera.SetFieldOfView(NormalFov); _zoomed = false; _zoom = 1; }
                return;
            }
            var io = ImGui.GetIO();
            if (!io.WantCaptureMouse && io.MouseWheel != 0 && !Sci.SciPlace.Active)
                _zoom = Math.Clamp(_zoom * Math.Pow(1.15, io.MouseWheel), 1, 6);
            if (_zoom > 1.001 || _zoomed)
            {
                vp.BaseCamera.SetFieldOfView((float)(NormalFov / _zoom));
                _zoomed = _zoom > 1.001;
                if (!_zoomed) vp.BaseCamera.SetFieldOfView(NormalFov);
            }
        }
        catch (Exception ex) { Log.Debug($"HLS zoom: {ex.Message}"); }
    }
}
