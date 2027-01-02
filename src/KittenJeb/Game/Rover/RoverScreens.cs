using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;
using Sample = KittenJeb.Game.Sci.Sample;

namespace KittenJeb.Game.Rover;

/// <summary>
/// The rover's five screens, to be touched: on the dashboard GROUND (what its eye sees of the land), DRIVE, POWER and CABIN, and SCIENCE over the bench. The same pages are in the panel at the
/// foot of the picture when it is driven from outside: one drawing for both.
/// </summary>
internal static partial class RoverScreens
{
    public const float VW = 648, VH = 400;
    private static readonly TouchPane T = new();
    public static readonly (string key, string name)[] Tabs = { ("drive", "DRIVE"), ("power", "POWER"), ("cabin", "CABIN"), ("cam", "GROUND"), ("science", "SCIENCE") };
    private static string _tab = "drive"; private static bool _open = true;
    private static string? _moving;                     // CABIN: the kitten being moved (its seat)

    /// <summary>What a page shows, read from the game once a frame (the bench makes one up).</summary>
    internal sealed class Facts
    {
        public string Name = "NOMAD"; public double Speed, Safe, Pitch, Roll, RangeM, OdoM, Battery, Cells, SunW, UseW, MotorW, CellsW, BaseW, El, Lat, Lon, Heading, Warp = 1, AirS, WaterS, FoodS, AirKg, WaterKg, ScrubS, GroundPts; public int Meals, Cells150, Kittens;
        public int Beam, Turn; public bool Work, Hazard, Brake, Reverse, Blink, HatchOut, Mars, Seated, Standing, InLock; public double Lock = RoverLock.CabinKPa, Out, Hatch, LampW, LifeW, Curve, Wall; public int Flow; public bool LockFull = true, LockMoving, HatchSafe = true, DoorSafe; public string Wait = ""; public List<(string key, double y, double z)> Walking = new(); public List<(string who, double y, double z)> Afoot = new();
        public bool Crab, Busy, Lamps, Lights, SunUp, LifeOn = true; public double Wings, Mast, Door, Steps; public bool WingsOut, MastOut, DoorOut; public double[] Steer = new double[6], Load = new double[6]; public double Share = 1;
        public List<(string key, string who)> Seats = new(); public List<(string name, bool on, bool running, double w)> Systems = new(); public List<float> Chart = new();
        public List<(int no, string type, double kg, double worth, bool looked)> Samples = new(); public int Looking = -1; public double Looked; public bool AtBench; public List<(string where, string what)> Stowed = new();
    }
    /// <summary>What the pages can ask for.</summary>
    internal sealed class Orders { public Action<string> Do = _ => { }; public Action<string, string> Move = (_, _) => { }; }

    // ------------------------------------------------------------------ every frame
    public static void Update()
    {
        try
        {
            IGameViewport vp = Program.MainViewport; Camera cam = vp.GetCamera(); ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
            Vehicle? cv = Program.ControlledVehicle; float2 mouse = RoverWalk.Pointer; bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().WantCaptureMouse;
            bool font = false; ImFontPtr f = default; ImTextureRef tex = default;
            void Font() { if (font) return; f = HlsScreens.UiFont(); tex = f.ContainerAtlas.TexRef; font = true; }
            foreach (Vehicle v in Program.VehiclesInFrame)
            {
                if (v.IsDisposed || v is KittenEva || !RoverOps.Is(v)) continue;
                double3 ego = cam.GetPositionEgo(v), com = v.CenterOfMassAsmb; doubleQuat a2e = v.Asmb2Ego;
                if (ego.Length() > 12) continue;
                double3 eye = (-ego).Transform(a2e.Inverse()) + com;                                     // the camera in its own frame
                bool inside = Inside(eye);                                                              // (from outside only the door's own panel: the others would show through the walls)
                Facts? facts = null;
                foreach (RoverGeo.Screen s in RoverGeo.Screens)
                {
                    if ((s.Key == "door_out") == inside || !Sees(v, s, eye, ego, com, a2e)) continue;
                    double3 n = double3.Cross(s.R, s.U); if (double3.Dot(eye - s.C, n) < 0.03) continue;
                    Span<float2> c = stackalloc float2[4]; bool ok = true; int i = 0;
                    foreach (var (a, b) in new[] { (-0.5, 0.5), (0.5, 0.5), (0.5, -0.5), (-0.5, -0.5) })
                    {
                        float2 p = cam.EgoToScreen(ego + (s.C + s.R * (a * s.W) + s.U * (b * s.H) - com).Transform(a2e));
                        if (float.IsNaN(p.X)) { ok = false; break; }
                        c[i++] = p + vp.Position;
                    }
                    if (!ok) continue;
                    Font(); facts ??= Read(v);
                    if (T.Begin(dl, f, tex, c, s.Key.Contains('_') ? (float)(VH * s.W / s.H) : VW, VH, mouse, click, false, (eye - s.C).Length() < (inside ? 1.6 : 3.2))) Page(T, s.Key, facts, For(v));
                }
            }
            if (cv != null && RoverOps.Is(cv) && vp.Mode != CameraMode.IVA && !StarAntRts.On) Panel(cv, vp, dl, Font, () => f, () => tex);
        }
        catch (Exception ex) { Log.Debug($"rover screens: {ex.Message}"); }
    }

    /// <summary>Nothing of the rover between the eye and a glass: the lock and the cabin are two rooms, with the hatch between them; outside, the kitten itself.</summary>
    private static bool Sees(Vehicle v, RoverGeo.Screen s, double3 eye, double3 ego, double3 com, doubleQuat a2e)
    {
        if (s.Key == "door_out")
        {
            if ((eye - s.C).Length() > 5 || eye.Y > s.C.Y) return false;
            if (Program.ControlledVehicle is not KittenEva k || HlsCrew.Looking) return true;
            double3 b = (Program.MainViewport.GetCamera().GetPositionEgo(k) - ego).Transform(a2e.Inverse()) + com, d = s.C - eye; double t = Math.Clamp(double3.Dot(b - eye, d) / double3.Dot(d, d), 0, 1); return (eye + d * t - b).Length() > 0.42;
        }
        bool there = s.C.Y < RoverGeo.Bulk, here = eye.Y < RoverGeo.Bulk; if (there == here) return true;
        if (RoverOps.Of(v).Clips["hatch"].T < 0.9) return false;
        double q = (RoverGeo.Bulk - eye.Y) / (s.C.Y - eye.Y); double3 p = eye + (s.C - eye) * q; return Math.Abs(p.Z) < 0.34 && p.X > 1.30 && p.X < 2.42;             // through the open way
    }

    /// <summary>Is this point in the cabin (the bodywork's round, a little in).</summary>
    public static bool Inside(double3 p) => p.X > 1.2 && p.X < 3.05 && p.Y > -2.1 && p.Y < 2.3 && Math.Abs(p.Z) < 1.45;

    private static void Panel(Vehicle v, IGameViewport vp, ImDrawListPtr dl, Action font, Func<ImFontPtr> f, Func<ImTextureRef> tex)
    {
        float2 m = ImGui.GetMousePos(); bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().WantCaptureMouse;
        float w = Math.Min(VW * 0.86f, vp.Size.X * 0.45f), k = w / VW, h = VH * k, th = 30, x = vp.Position.X + vp.Size.X / 2 - w / 2, y = vp.Position.Y + vp.Size.Y - 14 - (_open ? h : 0) - th;
        font();
        Span<float2> c = stackalloc float2[] { new(x, y), new(x + w, y), new(x + w, y + th), new(x, y + th) };
        if (T.Begin(dl, f(), tex(), c, w, th, m, click, false, true))
        {
            float tw = (w - 34) / Tabs.Length;
            for (int i = 0; i < Tabs.Length; i++) if (T.Button(i * tw, 0, tw - 2, th - 2, Tabs[i].name, true, _open && _tab == Tabs[i].key, 14)) { _open = !(_open && _tab == Tabs[i].key); _tab = Tabs[i].key; }
            if (T.Button(w - 32, 0, 32, th - 2, _open ? "-" : "+", true, false, 16)) _open = !_open;
        }
        if (!_open) return;
        c[0] = new(x, y + th); c[1] = new(x + w, y + th); c[2] = new(x + w, y + th + h); c[3] = new(x, y + th + h);
        if (T.Begin(dl, f(), tex(), c, VW, VH, m, click, false, true)) Page(T, _tab, Read(v), For(v));
    }

    private static Orders For(Vehicle v) => new()
    {
        Do = what =>
        {
            RoverOps.State s = RoverOps.Of(v);
            switch (what)
            {
                case "crab": s.Drive.Crab = !s.Drive.Crab; break;
                case "beam:0": case "beam:1": case "beam:2": s.Light.Beam = what[5] - '0'; break;
                case "work": s.Light.Work = !s.Light.Work; break;
                case "hazard": s.Light.Hazard = !s.Light.Hazard; break;
                case "up": RoverWalk.YKey(v); break;
                case "air": s.Air.Full = !s.Air.Full; break;
                case "lights": s.Cabin = !s.Cabin; break;
                case "wings": s.Clips["sun"].Out = !s.Clips["sun"].Out; break;
                case "mast": s.Clips["mast"].Out = !s.Clips["mast"].Out; break;
                case "door": if (s.Clips["door"].Out) RoverCrew.Close(s); else if (!s.Drive.Busy) RoverCrew.Open(s); break;
                case "hatch": RoverWalk.Hatch(v, !s.Clips["hatch"].Out); break;
                case "sun": ToSun(v); break;
                case "right": string r = RoverOps.Right(v); if (r.Length > 0) UI.MainWindow.Notify(r); break;
                case "stop": s.Order = s.Face = null; break;
                case "look": RoverStow.Now = RoverStow.Now >= 0 ? -1 : RoverStow.Aboard(v).FirstOrDefault(x => !RoverStow.Looked.Contains(x.No))?.No ?? -1; RoverStow.Done = 0; break;
                default:
                    if (what.StartsWith("out:", StringComparison.Ordinal) && RoverCrew.Seat(v, what[4..]) is IVASeat o) RoverCrew.GetOut(v, o);
                    else if (what.StartsWith("sys:", StringComparison.Ordinal)) { LifeStatus.Read(v); if (LifeStatus.Systems.FirstOrDefault(q => q.Name == what[4..]) is { } q) LifeStatus.Toggle(q); }
                    break;
            }
        },
        Move = (a, b) => { if (RoverCrew.Seat(v, a) is IVASeat x && RoverCrew.Seat(v, b) is IVASeat y && !RoverWalk.Send(v, x, y)) RoverCrew.Swap(x, y); },
    };

    /// <summary>Its flank to the Sun: a low Sun then falls square on a raised wing. Whichever side is the shorter turn.</summary>
    public static void ToSun(Vehicle v)
    {
        if (v.Parent is not Celestial body) return;
        double3 ccf = RoverOps.CcfOf(v), up = double3.Normalize(ccf); var (d, flux, _) = RoverLife.Sun(body, ccf);
        if (flux <= 0) { UI.MainWindow.Notify("The Sun is under the horizon"); return; }
        double3 side = d - up * double3.Dot(d, up); if (side.Length() < 0.05) return;
        double3 nose = double3.Normalize(double3.Cross(up, side)), now = new double3(0, 1, 0).Transform(RoverOps.Body2Ccf(v));
        RoverOps.Turn(v, double3.Dot(nose, now) >= 0 ? nose : -nose);
    }

    private static readonly Dictionary<string, (double at, Facts f)> Cache = new();
    private static Facts Read(Vehicle v)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (Cache.TryGetValue(v.Id, out var c) && wall - c.at < 0.1) return c.f;
        RoverOps.State s = RoverOps.Of(v); RoverLife.Store l = s.Life; double3 ccf = RoverOps.CcfOf(v), u = double3.Normalize(ccf); LifeStatus.Read(v);
        double3 fw = new double3(0, 1, 0).Transform(RoverOps.Body2Ccf(v)); var (n, e, _) = SciFrames.Compass(ccf); double hd = Math.Atan2(double3.Dot(fw, e), double3.Dot(fw, n));
        double speed = Math.Sqrt(s.Drive.V * s.Drive.V + s.Drive.Side * s.Drive.Side) * (s.Drive.V < -0.05 ? -1 : 1), share = v.TotalMass * s.G / 6;
        var f = new Facts
        {
            Name = v.Id, Speed = speed, Safe = s.Drive.Safe, Pitch = s.Pitch, Roll = s.Roll, RangeM = RoverLife.RangeM(v, s), OdoM = l.Odo, Battery = RoverOps.BatteryFraction(v), Cells = l.CellsJ / RoverLife.CellsCapJ, SunW = l.SunW, UseW = l.UseW + LifeStatus.SystemsW, MotorW = l.MotorW,
            CellsW = l.CellsW, BaseW = l.BaseW, El = l.Elevation, SunUp = l.Flux > 0, Lat = Math.Asin(Math.Clamp(u.Z, -1, 1)) * 57.29578, Lon = Math.Atan2(u.Y, u.X) * 57.29578, Heading = (hd * 57.29578 + 360) % 360, Crab = s.Drive.Crab, Busy = s.Drive.Busy || s.Order != null || s.Face != null,
            Lamps = s.Lamps, Lights = s.Cabin, Wings = s.Clips["sun"].T, WingsOut = s.Clips["sun"].Out, Mast = s.Clips["mast"].T, MastOut = s.Clips["mast"].Out, Door = s.Clips["door"].T, DoorOut = s.Clips["door"].Out, Steps = s.Clips["steps"].T, Steer = s.Drive.Steer, Load = s.Drive.Load, Share = share,
            LifeOn = LifeStatus.LsEnabled, AirS = LifeStatus.AirS, WaterS = LifeStatus.WaterS, FoodS = LifeStatus.FoodS, ScrubS = LifeStatus.ScrubS, AirKg = LifeStatus.AirKg, WaterKg = LifeStatus.WaterKg, Meals = LifeStatus.Meals, Kittens = LifeStatus.Kittens, Chart = l.Chart, GroundPts = l.GroundPts, Cells150 = l.Ground.Count,
            Beam = s.Light.Beam, Work = s.Light.Work, Hazard = s.Light.Hazard, Brake = s.Light.Brake, Reverse = s.Light.Reverse, Turn = s.Light.Turn, HatchOut = s.Clips["hatch"].Out, Hatch = s.Clips["hatch"].T, Lock = s.Air.Lock, Out = s.Air.Out, LockFull = s.Air.Full, LockMoving = s.Air.Moving, HatchSafe = s.Air.HatchSafe, DoorSafe = s.Air.DoorSafe, Flow = s.Air.Flow, Wait = s.Wait,
            Mars = v.Parent?.Id == "Mars", LifeW = LifeStatus.SystemsW, LampW = (s.Light.Beam == RoverLamps.High ? 420 : s.Lamps ? 160 : 0) + (s.Light.Work ? 360 : 0) + (s.Cabin ? 60 : 0), Curve = s.Drive.Crab ? 0 : s.Drive.Curve, Seated = Program.ControlledVehicle == v && Program.MainViewport.Mode == CameraMode.IVA && RoverWalk.Player(v) == null, Standing = RoverWalk.Player(v) != null, InLock = RoverWalk.Player(v) is { } pw && RoverWalk.InLock(pw.Y),
            Looking = RoverStow.Now, Looked = RoverStow.Done, AtBench = RoverCrew.Seat(v, "bench") is IVASeat b && b.AssignedKittenHash != KeyHash.Zero,
        };
        foreach (IVASeat x in RoverCrew.Seats(v)) f.Seats.Add((RoverCrew.KeyOf(x), RoverCrew.Who(x)));
        foreach (IVASeat x in RoverCrew.Seats(v)) if (RoverWalk.Of(x) is { } w) f.Walking.Add((RoverCrew.KeyOf(x), w.Y, w.Z));
        f.Afoot.AddRange(RoverHouse.On(v));
        foreach (var x in LifeStatus.Systems) f.Systems.Add((x.Name, x.On, x.Running, x.W));
        foreach (Sample x in RoverStow.Aboard(v)) f.Samples.Add((x.No, SciCatalog.RockName(x.Type), x.Kg, RoverStow.Worth(x), RoverStow.Looked.Contains(x.No)));
        for (int i = 0; i < RoverStow.Count; i++) { var t = RoverStow.In(v.Id, i).Select(q => SciCatalog.Of(q.K).Name).ToList(); f.Stowed.Add((RoverStow.NameOf(i), t.Count == 0 ? "empty" : string.Join(", ", t))); }
        if (v.Parent is Celestial body) GroundMap.Look(v.Id, body, ccf, fw);
        Cache[v.Id] = (wall, f);
        return f;
    }

    /// <summary>The land in front of it as its eye has measured it, a few rows each time: 100 m ahead, its nose up.</summary>
    internal static class GroundMap
    {
        public const int NX = 47, NY = 41; public const double Cell = 2.5, Behind = 10;
        public static double?[,] H = new double?[NX, NY]; public static List<(string name, double ahead, double side)> Marks = new();
        private static double3 _at, _fw; private static string _who = ""; private static int _row; private static double?[,] _new = new double?[NX, NY]; private static double _marksAt;
        public static void Look(string who, Celestial body, double3 ccf, double3 fwd)
        {
            double wall = Environment.TickCount64 / 1000.0; double3 up = double3.Normalize(ccf); fwd = double3.Normalize(fwd - up * double3.Dot(fwd, up));
            if (who != _who) { _who = who; _row = 0; H = new double?[NX, NY]; }
            if (_row == 0) { _at = ccf; _fw = fwd; _new = new double?[NX, NY]; }
            double3 u0 = double3.Normalize(_at), side = double3.Cross(u0, _fw);
            for (int k = 0; k < 6 && _row < NY; k++, _row++) for (int i = 0; i < NX; i++) _new[i, _row] = body.GetTerrainHeightFromDirCcf(double3.Normalize(_at + _fw * (_row * Cell - Behind) - side * ((i - NX / 2) * Cell)), true);
            if (_row >= NY) { _row = 0; H = _new; }
            if (wall - _marksAt < 0.5) return;
            _marksAt = wall; var l = new List<(string, double, double)>(); double3 sd = double3.Cross(up, fwd);
            void Mark(string n, double3 p) { double3 d = p - ccf; if (d.Length() < 20000) l.Add((n, double3.Dot(d, fwd), double3.Dot(d, sd))); }
            if (Universe.CurrentSystem != null) foreach (Vehicle v in RoverOps.Vehicles()) if (!v.IsDisposed && v.Id != who && v.Parent == body && !StarAnt.Is(v) && !Optimus.Is(v) && !OptimusCrate.Is(v) && KsaBridge.OnGround(v)) Mark(v.Id, RoverOps.CcfOf(v));
            foreach (Base.BaseWorld.Site s in Base.BaseWorld.Sites) if (s.Complete && s.Body == body.Id) Mark(Base.HudKit.Short(s.Bp.Name), s.Origin);
            Marks = l;
        }
    }
}
