using System;
using System.IO;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KittenToolCam;

/// <summary>
/// Development test: with a file "toolcamtest" next to the DLL, once a vehicle is controlled the three cameras are run
/// in turn on it (stationary fly-by, chase, a 4-key orbit path), each logged twice a second (TOOLCAM lines: distance,
/// field of view, camera speed, height) and photographed with KSA's own screenshot. Ends with the normal view.
/// </summary>
internal static class SelfTest
{
    private static bool _checked, _on;
    private static int _step = -1;
    private static double _stepAt, _lastLog, _seenAt = double.NaN;
    private static readonly double[] Durations = { 12, 10, 14 };
    private static StationaryPlacement _savedPlacement;

    private static double Now => Environment.TickCount64 / 1000.0;

    public static void Update()
    {
        if (!_checked)
        {
            _checked = true;
            _on = File.Exists(Path.Combine(Log.Folder, "toolcamtest"));
            if (_on)
            {
                Log.Info("TOOLCAMTEST: armed");
                foreach (string size in new[] { "small", "medium", "large" }) SonicBoom.Play(null, 800, 1.5, size);
            }
        }
        if (!_on || _step >= 3) return;
        Vehicle? v = Program.ControlledVehicle;
        if (v == null || (Frames.Body(v) is IParentBody b && Frames.HeightAboveGround(b, v.GetPositionEcl()) < 50)) { _seenAt = double.NaN; return; }
        if (double.IsNaN(_seenAt)) { _seenAt = Now; return; }
        if (_step < 0 && Now - _seenAt < 8) return;
        if (_step < 0 || Now - _stepAt > Durations[_step])
        {
            if (_step >= 0) Shot($"end of {(ToolMode)_step}");
            _step++;
            _stepAt = Now;
            if (_step >= 3)
            {
                Director.Stop();
                Log.Info("TOOLCAMTEST: done");
                return;
            }
            var s = Settings.Current;
            if (_step == 2)
            {
                var path = new CameraPath { Name = "TOOLCAMTEST orbit", Frame = PathFrame.Surface, RealTime = true };
                double r = Math.Max(v.BoundingSphereRadiusBody * 4, 60);
                for (int i = 0; i < 4; i++)
                {
                    double a = i * Math.PI / 2;
                    double3 p = new(Math.Cos(a) * r, Math.Sin(a) * r, r * 0.25);
                    double3 f = Frames.Normalize(-p);
                    path.Keys.Add(new Keyframe { X = p.X, Y = p.Y, Z = p.Z, FX = f.X, FY = f.Y, FZ = f.Z, UX = 0, UY = 0, UZ = 1, Fov = 45, Time = i * 4 });
                }
                s.Paths.RemoveAll(x => x.Name == path.Name);
                s.Paths.Add(path);
                s.SelectedPath = s.Paths.Count - 1;
            }
            if (_step == 0) { _savedPlacement = s.Placement; s.Placement = StationaryPlacement.AutoFlyby; }
            if (_step == 1) s.Placement = _savedPlacement;
            Director.Start((ToolMode)_step);
            Log.Info($"TOOLCAMTEST: {(ToolMode)_step} started on '{v.Id}': active {Director.Active}, {Director.Status}");
            return;
        }
        if (Now - _lastLog >= 0.5)
        {
            _lastLog = Now;
            try
            {
                Camera cam = ViewportRegistry.MainViewport.BaseCamera;
                double3 rel = cam.PositionEcl - v.GetPositionEcl();
                var body = Frames.Body(v);
                double hCam = body != null ? Frames.HeightAboveGround(body, cam.PositionEcl) : double.NaN;
                double look = Math.Acos(Math.Clamp(double3.Dot(cam.GetForwardEcl(), Frames.Normalize(-rel)), -1, 1)) * 180 / Math.PI;
                Log.Info(FormattableString.Invariant(
                    $"TOOLCAM {(ToolMode)_step} t {Now - _stepAt:0.0}: dist {rel.Length():0.0} m, fov {cam.GetFieldOfView() * 180 / Math.PI:0.0}, off-axis {look:0.0} deg, camera {hCam:0} m above ground, vehicle {Frames.SurfaceVelocity(v).Length():0} m/s, mode {(ViewportRegistry.MainViewport as ViewportBase)?.Mode}, follows {(cam.Following as IObjectId)?.Id ?? cam.Following?.GetType().Name ?? "nothing"}, active {Director.Active}"));
            }
            catch (Exception ex) { Log.Info($"TOOLCAM log failed: {ex.Message}"); }
            if (Math.Abs(Now - _stepAt - Durations[_step] / 2) < 0.26) Shot($"middle of {(ToolMode)_step}");
        }
    }

    private static void Shot(string what)
    {
        try
        {
            AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" });
            Log.Info($"TOOLCAMTEST: screenshot ({what})");
        }
        catch (Exception ex) { Log.Info($"TOOLCAMTEST: screenshot failed {ex.Message}"); }
    }
}
