using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>
/// Drives KSA's main camera while one of our cameras is on: the main view is put in Fixed mode and its pose is set by
/// us every frame (FixedController.OnFrame is skipped for it - KSA's own Fixed code would fight us). Nothing is
/// rendered extra: the main camera just moves.
/// </summary>
internal static class Director
{
    public static bool Active { get; private set; }
    public static ToolMode Mode { get; private set; }
    public static Vehicle? Vehicle { get; private set; }
    public static string Status { get; private set; } = "";

    private static Camera? _camera;
    private static CameraMode _prevMode = CameraMode.Orbit;
    private static float _fov = 50;

    // stationary anchor (one of these, by frame)
    private static StationaryFrame _frame;
    private static IParentBody? _body;
    private static double3 _anchorCcf, _anchorCce, _anchorEcl0, _velocity0;
    private static double _t0;

    // free look / free move
    private static double _lookYaw, _lookPitch;

    // chase
    private static double3 _chaseRel;
    private static bool _chaseInit;
    private static double3 _chaseUp;

    // path
    private static CameraPath? _path;
    private static double _pathStart;
    private static readonly System.Diagnostics.Stopwatch RealClock = System.Diagnostics.Stopwatch.StartNew();

    // shake
    private static readonly Random Rng = new();

    // random mode
    private static double _randomNextAt = double.NaN;

    // scripted shot (Film.cs): the pose comes from a function of the vehicle and the real seconds since it started
    public delegate (double3 pos, double3 fwd, double3 up, float fov) ScriptPose(Vehicle v, double t);
    private static ScriptPose? _script;
    private static double _scriptStart;

    private static double GameTime => Universe.GetElapsedSeconds();
    private static double RealTime => RealClock.Elapsed.TotalSeconds;

    private static Settings S => Settings.Current;

    // ------------------------------------------------------------------ start / stop

    public static void Start(ToolMode mode)
    {
        Vehicle? v = Program.ControlledVehicle;
        if (v == null) { Status = "no vehicle"; return; }
        IGameViewport vp;
        try { vp = ViewportRegistry.MainViewport; } catch { return; }
        if (!Active)
        {
            _prevMode = (vp as ViewportBase)?.Mode ?? CameraMode.Orbit;
            if (_prevMode == CameraMode.Fixed) _prevMode = CameraMode.Orbit;
        }
        Camera cam = vp.BaseCamera;
        double3 fromPos = cam.PositionEcl, fromFwd = cam.GetForwardEcl(), fromUp = cam.GetUpEcl();
        _camera = cam;
        Vehicle = v;
        Mode = mode;
        _script = null;
        _lookYaw = _lookPitch = 0;
        _fov = S.Fov;
        bool ok = mode switch
        {
            ToolMode.Stationary => StartStationary(v, fromPos),
            ToolMode.Chase => StartChase(v),
            _ => StartPath(),
        };
        if (!ok) return;
        Active = true;
        Owner.Claim();
        try
        {
            if (vp.FixedController.CameraRotation.LengthSquared() < 1e-6) vp.FixedController.CameraRotation = new double3(1, 0, 0);
        }
        catch { }
        vp.SetCameraMode(CameraMode.Fixed);
        Follow(cam, mode == ToolMode.Stationary && _body != null ? _body : v);
        Log.Info($"{mode} camera on '{v.Id}' ({Status})");
    }

    /// <summary>A scripted shot (Film.cs): the camera follows the planet (a point fixed to the ground) or the vehicle.</summary>
    public static void StartScript(string name, ScriptPose pose, bool followBody, IFollowable? follow = null, double resumeAt = 0)
    {
        Vehicle? v = Program.ControlledVehicle;
        if (v == null) return;
        IGameViewport vp;
        try { vp = ViewportRegistry.MainViewport; } catch { return; }
        if (!Active)
        {
            _prevMode = (vp as ViewportBase)?.Mode ?? CameraMode.Orbit;
            if (_prevMode == CameraMode.Fixed) _prevMode = CameraMode.Orbit;
        }
        Camera cam = vp.BaseCamera;
        _camera = cam;
        Vehicle = v;
        _script = pose;
        _scriptStart = RealTime - resumeAt;
        _lookYaw = _lookPitch = 0;
        _body = Frames.Body(v);
        Active = true;
        Owner.Claim();
        try
        {
            if (vp.FixedController.CameraRotation.LengthSquared() < 1e-6) vp.FixedController.CameraRotation = new double3(1, 0, 0);
        }
        catch { }
        vp.SetCameraMode(CameraMode.Fixed);
        Follow(cam, follow ?? (followBody && _body != null ? _body : v));
        Status = $"shot '{name}'";
        Log.Info($"shot '{name}' on '{v.Id}'");
    }

    public static void Stop()
    {
        if (!Active) return;
        Active = false;
        _script = null;
        _randomNextAt = double.NaN;
        try
        {
            IGameViewport vp = ViewportRegistry.MainViewport;
            vp.SetCameraMode(_prevMode);
            vp.BaseCamera.SetFieldOfView(NormalFov);
            if (Program.ControlledVehicle is Vehicle cv) Follow(vp.BaseCamera, cv);
        }
        catch { }
        Owner.Release();
        Sound.Clear();
        Status = "";
        Log.Info("back to the normal view");
    }

    /// <summary>
    /// What the camera's position is kept relative to. KSA stores a camera's position as an offset from what it follows
    /// and adds that object's position again when it draws: following the vehicle (chase, path) the camera stays rigid
    /// with it; following the planet (stationary) the fixed point does not drift with the vehicle. Followed by the wrong
    /// object the camera lagged one step behind the vehicle - the chase view shook at 470 m/s (user 10-15).
    /// </summary>
    private static void Follow(Camera cam, IFollowable target)
    {
        try
        {
            if (!ReferenceEquals(cam.Following, target)) cam.SetFollow(target, cam.TidalLocking, changeControl: false, alert: false);
        }
        catch (Exception ex) { Log.Debug($"follow: {ex.Message}"); }
    }

    private static float NormalFov
    {
        get
        {
            try { int f = GameSettings.Current.FieldOfView; if (f > 1 && f < 170) return f; } catch { }
            return 50;
        }
    }

    // ------------------------------------------------------------------ stationary

    private static bool StartStationary(Vehicle v, double3 currentView)
    {
        var b = Frames.Body(v);
        if (b == null) { Status = "no body"; return false; }
        double3 p = v.GetPositionEcl();
        double3 vs = Frames.SurfaceVelocity(v);
        double speed = vs.Length();
        var (e, n, u) = Frames.Enu(b, p);
        double3 fwd = speed > 1 ? vs / speed : Frames.PerpendicularTo(Frames.BodyAxes(v).x, u);
        double3 right = Frames.Normalize(double3.Cross(fwd, u));
        double3 pos;
        switch (S.Placement)
        {
            case StationaryPlacement.Manual:
                pos = p + fwd * S.ManualForward + right * S.ManualRight + u * S.ManualUp;
                Status = $"manual {S.ManualForward:0}/{S.ManualRight:0}/{S.ManualUp:0} m";
                break;
            case StationaryPlacement.CurrentView:
                pos = currentView;
                Status = "where the view was";
                break;
            case StationaryPlacement.AutoLanding:
            {
                bool kj = Compat.KittenJebLandingSite(v, b, out double3 hit);
                if (!kj) hit = LandingPoint(v, b);
                double3 side = Frames.Normalize(double3.Cross(Frames.Up(b, hit), fwd));
                pos = hit + side * S.LandingSide;
                pos = Frames.KeepAboveGround(b, pos, S.LandingHeight);
                pos = pos + Frames.Up(b, pos) * (S.LandingHeight - Math.Max(Frames.HeightAboveGround(b, pos), 0));
                Status = $"near the {(kj ? "KittenJeb LAND site" : "predicted landing point")}, {(hit - p).Length() / 1000:0.0} km away";
                break;
            }
            default:
            {
                double lead = Math.Clamp(speed * S.FlybyLeadSeconds, S.FlybyMinDistance, S.FlybyMaxDistance);
                double3 sideDir = Rng.Next(2) == 0 ? right : -right;
                pos = p + fwd * lead + sideDir * lead * S.FlybySide + u * lead * S.FlybyUp;
                Status = $"fly-by {lead:0} m ahead";
                break;
            }
        }
        pos = Frames.KeepAboveGround(b, pos, 2);
        _body = b;
        _frame = S.StationaryFrame;
        _t0 = GameTime;
        _anchorCcf = Frames.EclToCcf(b, pos);
        _anchorCce = pos - b.GetPositionEcl();
        _anchorEcl0 = pos;
        _velocity0 = v.GetVelocityEcl();
        return true;
    }

    /// <summary>Where the vehicle meets the ground on a ballistic arc over the turning planet (no drag), else below it.</summary>
    private static double3 LandingPoint(Vehicle v, IParentBody b)
    {
        double3 r = v.GetPositionEcl() - b.GetPositionEcl();
        double3 vel = Frames.SurfaceVelocity(v);
        double mu = 0;
        try { mu = b.Mu; } catch { }
        double dt = 0.5;
        for (int i = 0; i < 4000; i++)
        {
            double rl = r.Length();
            double3 g = mu > 0 ? -r * (mu / (rl * rl * rl)) : -r / rl * 9.81;
            vel += g * dt;
            r += vel * dt;
            double3 ecl = b.GetPositionEcl() + r;
            if (Frames.HeightAboveGround(b, ecl) <= 0) return ecl;
        }
        double3 here = v.GetPositionEcl();
        return here - Frames.Up(b, here) * Math.Max(Frames.HeightAboveGround(b, here), 0);
    }

    private static double3 StationaryPosition()
    {
        var b = _body!;
        return _frame switch
        {
            StationaryFrame.Orbital => b.GetPositionEcl() + _anchorCce,
            StationaryFrame.InitialVelocity => _anchorEcl0 + _velocity0 * (GameTime - _t0),
            _ => Frames.CcfToEcl(b, _anchorCcf),
        };
    }

    /// <summary>Moves the stationary anchor by an Ecl displacement, whatever frame it is kept in.</summary>
    private static void MoveAnchor(double3 deltaEcl)
    {
        if (_body == null) return;
        _anchorCcf += Frames.DirEclToCcf(_body, deltaEcl);
        _anchorCce += deltaEcl;
        _anchorEcl0 += deltaEcl;
    }

    // ------------------------------------------------------------------ chase

    private static bool StartChase(Vehicle v)
    {
        _chaseInit = false;
        Status = $"{S.ChaseDistance:0} m behind";
        return true;
    }

    private static (double3 pos, double3 look, double3 up) ChasePose(Vehicle v, double dt)
    {
        var b = Frames.Body(v);
        double3 p = Frames.LookPoint(v, S.TargetCoM);
        double3 radial = b != null ? Frames.Up(b, p) : new double3(0, 0, 1);
        var (bx, _, bz) = Frames.BodyAxes(v);
        double3 back;
        IPosition? target = null;
        try { target = v.Target as IPosition; } catch { }
        if (S.ChaseLookAtTarget && target != null)
        {
            back = Frames.Normalize(p - target.GetPositionEcl());
            Status = "behind, on the line to the target";
        }
        else
        {
            double3 vel = b != null && Frames.HeightAboveGround(b, p) < 100_000 ? Frames.SurfaceVelocity(v) : Frames.OrbitalVelocity(v);
            back = S.ChaseAlongNose || vel.Length() < 5 ? -bx : -Frames.Normalize(vel);
            Status = S.ChaseAlongNose ? "behind the nose" : "behind, along the motion";
        }
        // up: between the local vertical and the vehicle's own "up", by the roll setting
        double3 vehUp = Frames.PerpendicularTo(bz, -back);
        double3 worldUp = Frames.PerpendicularTo(radial, -back);
        double3 upWanted = Frames.Normalize(worldUp * (1 - S.ChaseRoll) + vehUp * S.ChaseRoll);
        double3 right = Frames.Normalize(double3.Cross(-back, upWanted));
        double3 relWanted = back * S.ChaseDistance + upWanted * S.ChaseUp + right * S.ChaseRight;
        double k = 1 - Math.Pow(1 - Math.Clamp(S.ChaseLerp, 0.01, 1), Math.Max(dt, 0) * 60);
        if (!_chaseInit) { _chaseRel = relWanted; _chaseUp = upWanted; _chaseInit = true; }
        else
        {
            _chaseRel += (relWanted - _chaseRel) * k;
            _chaseUp = Frames.Normalize(_chaseUp + (upWanted - _chaseUp) * k);
        }
        double3 pos = p + _chaseRel;
        if (b != null) pos = Frames.KeepAboveGround(b, pos, 2);
        double3 look = target != null && S.ChaseLookAtTarget ? Frames.Normalize(p - pos) : Frames.Normalize(p - pos);
        return (pos, look, _chaseUp);
    }

    // ------------------------------------------------------------------ path

    private static bool StartPath()
    {
        if (S.SelectedPath < 0 || S.SelectedPath >= S.Paths.Count) { Status = "no path selected"; return false; }
        _path = S.Paths[S.SelectedPath];
        if (_path.Keys.Count == 0) { Status = "the path has no keyframes"; return false; }
        _path.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        _pathStart = _path.RealTime ? RealTime : GameTime;
        Status = $"path '{_path.Name}' ({_path.Keys.Count} keyframes, {_path.Keys[^1].Time:0.0} s)";
        return true;
    }

    /// <summary>The path frame's origin and axes at this moment.</summary>
    public static (double3 o, double3 x, double3 y, double3 z) PathBasis(Vehicle v, PathFrame f)
    {
        double3 o = Frames.LookPoint(v, S.TargetCoM);
        if (f == PathFrame.Vehicle)
        {
            var (x, y, z) = Frames.BodyAxes(v);
            return (o, x, y, z);
        }
        var b = Frames.Body(v);
        if (b == null) return (o, new double3(1, 0, 0), new double3(0, 1, 0), new double3(0, 0, 1));
        var (e, n, u) = Frames.Enu(b, o);
        return (o, e, n, u);
    }

    private static double3 ToFrame(double3 d, double3 x, double3 y, double3 z) => new(double3.Dot(d, x), double3.Dot(d, y), double3.Dot(d, z));
    private static double3 FromFrame(double3 l, double3 x, double3 y, double3 z) => x * l.X + y * l.Y + z * l.Z;

    /// <summary>A keyframe from where the main camera is now (in the path's frame, relative to the vehicle).</summary>
    public static Keyframe? CaptureKeyframe(CameraPath path, double time)
    {
        Vehicle? v = Vehicle ?? Program.ControlledVehicle;
        if (v == null) return null;
        Camera cam;
        try { cam = ViewportRegistry.MainViewport.BaseCamera; } catch { return null; }
        var (o, x, y, z) = PathBasis(v, path.Frame);
        double3 lp = ToFrame(cam.PositionEcl - o, x, y, z);
        double3 lf = ToFrame(cam.GetForwardEcl(), x, y, z), lu = ToFrame(cam.GetUpEcl(), x, y, z);
        float fov = (float)(cam.GetFieldOfView() * 180 / Math.PI);
        return new Keyframe { X = lp.X, Y = lp.Y, Z = lp.Z, FX = lf.X, FY = lf.Y, FZ = lf.Z, UX = lu.X, UY = lu.Y, UZ = lu.Z, Fov = fov, Time = time };
    }

    private static (double3 pos, double3 fwd, double3 up, float fov, bool done) EvaluatePath(Vehicle v, CameraPath path)
    {
        var keys = path.Keys;
        double now = (path.RealTime ? RealTime : GameTime) - _pathStart;
        double end = keys[^1].Time;
        if (path.Loop && end > 0) now %= end;
        bool done = !path.Loop && now >= end;
        now = Math.Clamp(now, keys[0].Time, end);
        int i = 0;
        while (i < keys.Count - 2 && keys[i + 1].Time < now) i++;
        Keyframe k1 = keys[i], k2 = keys[Math.Min(i + 1, keys.Count - 1)];
        Keyframe k0 = keys[Math.Max(i - 1, 0)], k3 = keys[Math.Min(i + 2, keys.Count - 1)];
        double span = k2.Time - k1.Time;
        double t = span > 1e-6 ? Math.Clamp((now - k1.Time) / span, 0, 1) : 0;
        double3 P(Keyframe k) => new(k.X, k.Y, k.Z);
        double3 F(Keyframe k) => new(k.FX, k.FY, k.FZ);
        double3 U(Keyframe k) => new(k.UX, k.UY, k.UZ);
        double3 lp = path.Smooth ? CatmullRom(P(k0), P(k1), P(k2), P(k3), t) : P(k1) + (P(k2) - P(k1)) * t;
        double ts = path.Smooth ? t * t * (3 - 2 * t) : t;   // eased turning
        double3 lf = Frames.Normalize(F(k1) + (F(k2) - F(k1)) * ts);
        double3 lu = Frames.Normalize(U(k1) + (U(k2) - U(k1)) * ts);
        float fov = (float)(k1.Fov + (k2.Fov - k1.Fov) * ts);
        var (o, x, y, z) = PathBasis(v, path.Frame);
        return (o + FromFrame(lp, x, y, z), FromFrame(lf, x, y, z), FromFrame(lu, x, y, z), fov, done);
    }

    private static double3 CatmullRom(double3 p0, double3 p1, double3 p2, double3 p3, double t)
    {
        double t2 = t * t, t3 = t2 * t;
        return 0.5 * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
    }

    // ------------------------------------------------------------------ every frame

    private static double _lastFrame = double.NaN;

    /// <summary>Main thread, once per frame (StarMap's AfterGui): input, random mode, vehicle checks.</summary>
    public static void Update()
    {
        double now = RealTime;
        double dt = double.IsNaN(_lastFrame) ? 0 : Math.Min(now - _lastFrame, 0.2);
        _lastFrame = now;
        if (!Active) return;
        // the pilot took the camera back with KSA's own key, or another mod (KittenCam) took the main view
        IGameViewport vp;
        try { vp = ViewportRegistry.MainViewport; } catch { return; }
        if ((vp as ViewportBase)?.Mode != CameraMode.Fixed || !Owner.IsMine)
        {
            Active = false;
            Owner.Release();
            Sound.Clear();
            Log.Info("main view taken back (KSA camera key or another camera mod)");
            return;
        }
        if (Vehicle == null || Vehicle.IsDisposed) { Stop(); return; }
        if (!ReferenceEquals(Program.ControlledVehicle, Vehicle) && Program.ControlledVehicle != null)
        {
            if (_script != null) Stop(); else Start(Mode);
            return;
        }
        Input(dt);
        RandomMode();
    }

    /// <summary>Keypad: 8/5 forward/back, 4/6 left/right, 7/1 up/down, 9/3 zoom; right mouse drag looks around; middle
    /// click re-centres the look; mouse wheel zooms (when not over a window).</summary>
    private static void Input(double dt)
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput || _camera == null) return;
        double move = S.FreeMoveSpeed * dt * (ImGui.IsKeyDown(ImGuiKey.KeypadEnter) ? 10 : 1);
        double3 f = _camera.GetForwardEcl(), u = _camera.GetUpEcl();
        double3 r = Frames.Normalize(double3.Cross(f, u));
        double3 d = default;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad8)) d += f;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad5)) d -= f;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad6)) d += r;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad4)) d -= r;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad7)) d += u;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad1)) d -= u;
        if (d.LengthSquared() > 0)
        {
            d *= move;
            if (Mode == ToolMode.Stationary) MoveAnchor(d);
            else if (Mode == ToolMode.Chase) { S.ChaseDistance = (float)Math.Max(S.ChaseDistance - double3.Dot(d, f), 1); S.ChaseUp += (float)double3.Dot(d, u); S.ChaseRight += (float)double3.Dot(d, r); }
        }
        double zoom = 0;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad9)) zoom -= 1;
        if (ImGui.IsKeyDown(ImGuiKey.Keypad3)) zoom += 1;
        if (!io.WantCaptureMouse && io.MouseWheel != 0) zoom -= io.MouseWheel * 4;
        if (zoom != 0)
        {
            _fov = (float)Math.Clamp(_fov * Math.Exp(zoom * dt * S.KeyZoomSpeed * (io.MouseWheel != 0 ? 4 : 1)), S.MinFov, S.MaxFov);
            if (Mode == ToolMode.Stationary) S.AutoZoomStationary = false;
            if (Mode == ToolMode.Chase) S.AutoZoomChase = false;
        }
        if (!io.WantCaptureMouse && ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            _lookYaw -= io.MouseDelta.X * 0.15 * (_fov / 50);
            _lookPitch = Math.Clamp(_lookPitch - io.MouseDelta.Y * 0.15 * (_fov / 50), -85, 85);
        }
        if (!io.WantCaptureMouse && ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) _lookYaw = _lookPitch = 0;
    }

    private static void RandomMode()
    {
        if (!S.RandomMode) { _randomNextAt = double.NaN; return; }
        double now = RealTime;
        if (double.IsNaN(_randomNextAt)) { _randomNextAt = now + Next(); return; }
        if (now < _randomNextAt) return;
        _randomNextAt = now + Next();
        double a = Math.Max(S.RandomStationaryChance, 0), b = Math.Max(S.RandomChaseChance, 0);
        double c = S.Paths.Count > 0 && S.SelectedPath >= 0 ? Math.Max(S.RandomPathChance, 0) : 0;
        double x = Rng.NextDouble() * (a + b + c);
        ToolMode m = x < a ? ToolMode.Stationary : x < a + b ? ToolMode.Chase : ToolMode.Path;
        Start(m);
    }

    private static double Next() => S.RandomMinSeconds + Rng.NextDouble() * Math.Max(S.RandomMaxSeconds - S.RandomMinSeconds, 0);

    /// <summary>FixedController.OnFrame replaced for our camera: the pose for this frame.</summary>
    public static bool Pose(Camera camera)
    {
        if (!Active || !ReferenceEquals(camera, _camera) || Vehicle == null) return false;
        try
        {
            Vehicle v = Vehicle;
            double nowR = RealTime;
            double dt = double.IsNaN(_lastPose) ? 1.0 / 60 : Math.Clamp(nowR - _lastPose, 0, 0.2);
            _lastPose = nowR;
            double3 pos, fwd, up;
            double3 target = Frames.LookPoint(v, S.TargetCoM);
            bool autoZoom = false;
            if (_script != null)
            {
                var sp = _script(v, nowR - _scriptStart);
                pos = sp.pos; fwd = sp.fwd; up = sp.up; _fov = sp.fov;
            }
            else switch (Mode)
            {
                case ToolMode.Stationary:
                    pos = StationaryPosition();
                    fwd = Frames.Normalize(target - pos);
                    up = _body != null ? Frames.Up(_body, pos) : camera.GetUpEcl();
                    autoZoom = S.AutoZoomStationary;
                    break;
                case ToolMode.Chase:
                    (pos, fwd, up) = ChasePose(v, dt);
                    autoZoom = S.AutoZoomChase;
                    break;
                default:
                {
                    var (p, f, u, fov, done) = EvaluatePath(v, _path!);
                    pos = p; fwd = f; up = u; _fov = fov;
                    if (done) Status = $"path '{_path!.Name}' finished";
                    break;
                }
            }
            up = Frames.PerpendicularTo(up, fwd);
            if (_lookYaw != 0 || _lookPitch != 0)
            {
                fwd = Frames.Rotate(fwd, up, _lookYaw);
                double3 right = Frames.Normalize(double3.Cross(fwd, up));
                fwd = Frames.Rotate(fwd, right, _lookPitch);
                up = Frames.PerpendicularTo(up, fwd);
            }
            double dist = Math.Max((target - pos).Length(), 0.1);
            if (autoZoom)
            {
                double radius = Math.Max(v.BoundingSphereRadiusBody, 1);
                double fill = Math.Clamp(S.AutoZoomFill / 100.0, 0.02, 1);
                double want = 2 * Math.Atan(radius / (dist * fill)) * 180 / Math.PI;
                _fov += (float)((Math.Clamp(want, S.MinFov, S.MaxFov) - _fov) * 0.1);
            }
            pos += Shake(v, dist);
            camera.PositionEcl = pos;
            camera.LocalRotation = Camera.LookAtRotation(fwd, up);
            camera.SetFieldOfView(Math.Clamp(_fov, S.MinFov, S.MaxFov));
            Sound.Set(camera, CameraVelocity(v, pos));
            // booms only for a camera standing still: one riding along with the vehicle (chase, path) is not swept by the
            // cone (a path circling the ship at 100 m boomed, 10-15 test)
            if (Mode == ToolMode.Stationary) SonicBoom.Update(v, pos);
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"pose: {ex.Message}");
            return false;
        }
    }

    private static double _lastPose = double.NaN;

    /// <summary>The camera's own velocity (Ecl): the ground point / space / initial velocity it is fixed to, or the vehicle's.</summary>
    private static double3 CameraVelocity(Vehicle v, double3 pos)
    {
        if (Mode != ToolMode.Stationary || _body == null) return v.GetVelocityEcl();
        return _frame switch
        {
            StationaryFrame.Orbital => _body.GetVelocityEcl(),
            StationaryFrame.InitialVelocity => _velocity0,
            _ => _body.GetVelocityEcl() + double3.Cross(_body.GetAngularVelocityCce(), pos - _body.GetPositionEcl()),
        };
    }

    private static readonly HarmonyLib.AccessTools.FieldRef<Vehicle, ManualControlInputs>? Inputs = MakeInputs();
    private static HarmonyLib.AccessTools.FieldRef<Vehicle, ManualControlInputs>? MakeInputs()
    {
        try { return HarmonyLib.AccessTools.FieldRefAccess<Vehicle, ManualControlInputs>("_manualControlInputs"); } catch { return null; }
    }

    private static double _shakePhase;

    /// <summary>
    /// Camera shake while the MAIN engines burn (engine on and throttle up: not the RCS - counting every nozzle, the RCS
    /// of a belly-flopping ship shook the chase view, user 10-15): stronger close to the vehicle, scaled by the throttle,
    /// a smooth rumble (two sine waves) rather than a new random jump every frame. Off by default, as in classic camera mods.
    /// </summary>
    private static double3 Shake(Vehicle v, double dist)
    {
        if (S.ShakeMultiplier <= 0 || _camera == null || Inputs == null) return default;
        double throttle = 0;
        try { var inp = Inputs(v); if (inp.EngineOn) throttle = Math.Clamp(inp.EngineThrottle, 0, 1); } catch { }
        if (throttle <= 0) return default;
        _shakePhase += 1.0 / 60;
        double amp = S.ShakeMultiplier * 0.15 * throttle * Math.Clamp(150 / dist, 0, 4);
        double3 f = _camera.GetForwardEcl(), u = _camera.GetUpEcl(), r = Frames.Normalize(double3.Cross(f, u));
        double a = Math.Sin(_shakePhase * 2 * Math.PI * 7.3) + 0.5 * Math.Sin(_shakePhase * 2 * Math.PI * 13.1);
        double c = Math.Sin(_shakePhase * 2 * Math.PI * 5.9 + 1.3) + 0.5 * Math.Sin(_shakePhase * 2 * Math.PI * 11.7 + 0.4);
        return (r * a + u * c) * amp;
    }
}

/// <summary>
/// Which camera mod drives the main view (KittenToolCam, KittenCam): a shared slot in the AppDomain, no reference to
/// each other. Taking the view writes your name; a mod that finds another name there lets go.
/// </summary>
internal static class Owner
{
    private const string Key = "Kitten.MainViewOwner";
    private const string Me = "KittenToolCam";

    public static void Claim() => AppDomain.CurrentDomain.SetData(Key, Me);
    public static void Release() { if (IsMine) AppDomain.CurrentDomain.SetData(Key, null); }
    public static bool IsMine => AppDomain.CurrentDomain.GetData(Key) as string is null or Me;
}
