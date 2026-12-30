using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.LabLayout;

namespace KittenJeb.Game.Base;

/// <summary>
/// The labs at work (user 11-18: "que se les vea hacer el experimento ... una animación guapa"): the process lab's rigs move with the cycle
/// its Optimus run - the furnace's bell lifted to load and lowered to run, its glow; the press ram stroking; the tensile tester's crosshead
/// pulling; the chamber's door; the cycler's lights stepping; the laser's beam; the spin pit's rotor; the wear rig's drum; the specimen in the
/// rig; the field instrument where the robot samples. The science module: its two kittens (KSA's own kitten, KittenRenderable) walking between
/// its stations, helmets on in the airlock and off inside, out to the telescope, to set instruments down (they stay), far out to the rim; the
/// telescope slewing. Lights: the hall's, the furnace's glow, the module's and the greenhouse's pink.
/// </summary>
internal static class LabFx
{
    private static readonly double3 One = new(1, 1, 1);
    private static doubleQuat Yaw(double a) => doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a);
    private static doubleQuat RotX(double a) => doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), a);
    private sealed class RigState { public double Spin, Drum, Bell, Door, Ram, Head, Slew, Tilt; }
    private static readonly Dictionary<int, RigState> States = new();
    private static int _frame = -1;
    private static double _lastWall = double.NaN, _wallDt;
    private static readonly Random Rng = new();

    private static readonly float3 Warm = new(1.0f, 0.93f, 0.82f), Melt = new(1.0f, 0.55f, 0.18f), Pink = new(1.0f, 0.35f, 0.75f), Ir = new(1.0f, 0.25f, 0.12f), LaserC = new(0.3f, 1.0f, 0.4f);

    private static RigState St(int id) => States.TryGetValue(id, out RigState? s) ? s : States[id] = new RigState();

    private static bool Built(BaseWorld.Site s, int model)
    {
        for (int si = 0; si < s.Bp.Stages.Count && si <= s.Stage; si++)
        {
            var els = s.Bp.Stages[si].Elements;
            for (int i = 0; i < els.Count; i++) if (els[i].Model == model) return si < s.Stage || s.Elements[si][i].Done;
        }
        return false;
    }

    private static double Ease(double cur, double goal, double rate) => cur + Math.Clamp(goal - cur, -rate * _wallDt, rate * _wallDt);

    // ------------------------------------------------------------------ drawing (PlantFx's pass, every viewport)
    public static void Draw(Camera cam, IViewport vp, int frame)
    {
        if (frame != _frame)
        {
            _frame = frame;
            double wall = Environment.TickCount64 / 1000.0;
            _wallDt = double.IsNaN(_lastWall) ? 0 : Math.Clamp(wall - _lastWall, 0, 0.1);
            _lastWall = wall;
            try { StepKittens(); } catch (Exception ex) { Log.Debug($"lab kittens: {ex.Message}"); }
        }
        double t = KsaBridge.Now;
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (!Labs.IsLab(s) || BaseWorld.BodyOf(s) is not Celestial body) continue;
            if (BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            if (new double3(w.M41, w.M42, w.M43).Length() > 1500) continue;
            try
            {
                if (Labs.ProcOf(s) is ProcessLab pl) ProcDraw(s, pl, t, w, vp, frame);
                else if (Labs.SciOf(s) is ScienceLab sl) SciDraw(cam, s, body, sl, w, vp, frame);
            }
            catch (Exception ex) { Log.Debug($"lab draw {s.Name}: {ex.Message}"); }
        }
    }

    private static void Put(int model, double3 at, doubleQuat q, double4x4 w, IViewport vp, int frame) => BaseDraw.PutModel(model, BaseDraw.Local(at, q, One) * w, vp, frame);
    private static void PutS(int model, double3 at, doubleQuat q, double3 sc, double4x4 w, IViewport vp, int frame) => BaseDraw.PutModel(model, BaseDraw.Local(at, q, sc) * w, vp, frame);

    private static double3 P3(double2 p, double z) => new(p.X, p.Y, z);

    private static void ProcDraw(BaseWorld.Site s, ProcessLab pl, double t, double4x4 w, IViewport vp, int frame)
    {
        RigState rs = St(s.Id);
        double wall = Environment.TickCount64 / 1000.0;
        PlantFx.Held(pl, t, w, vp, frame);
        bool on = pl.Phase == 4 && pl.RigOn > 0.5;
        bool loading = pl.Phase is 2 or 3 or 5;
        Rig r = pl.Rig;
        double frac = pl.RunH > 0 ? Math.Clamp(pl.RunT / pl.RunH, 0, 1) : 0;
        // the vacuum furnace: its bell lifted to load and unload, down while it runs; the melt glowing in the open crucible's place
        if (Built(s, G.LabFurnace))
        {
            var p = L.Place(Rig.Furnace);
            rs.Bell = Ease(rs.Bell, r == Rig.Furnace && loading ? 0.62 : 0, 0.25);
            Put(G.LabFurnaceBell, P3(p.At, 0.95 + rs.Bell), Yaw(p.Yaw), w, vp, frame);
            if (r == Rig.Furnace && on)
            {
                double g = 0.85 + 0.15 * Math.Sin(wall * 9.1) * Math.Sin(wall * 3.7);
                PutS(G.FxGlow, P3(p.At, 1.15), doubleQuat.Identity, new double3(0.32 * g, 0.32 * g, 0.32 * g), w, vp, frame);
            }
            if (r == Rig.Furnace && pl.Phase is >= 3 and <= 5) Put(G.LabSpecimen, P3(p.At, 0.98), Yaw(pl.Variant * 0.37), w, vp, frame);
        }
        // the hot press: the ram stroking down on the specimen and up again while it runs
        if (Built(s, G.LabPress))
        {
            var p = L.Place(Rig.Press);
            double goal = r == Rig.Press && on ? 0.5 + 0.5 * Math.Cos(wall * (0.9 + pl.Variant % 5 * 0.12)) : 1;
            rs.Ram = Ease(rs.Ram, goal, 0.8);
            Put(G.LabPressRam, P3(p.At, 1.05 + 0.38 * rs.Ram), Yaw(p.Yaw), w, vp, frame);
            if (r == Rig.Press && pl.Phase is >= 3 and <= 5) Put(G.LabSpecimen, P3(p.At, 0.92), Yaw(pl.Variant * 0.37), w, vp, frame);
        }
        // the tensile tester: its crosshead creeping up as it pulls, back down for the next
        if (Built(s, G.LabTensile))
        {
            var p = L.Place(Rig.Tensile);
            rs.Head = Ease(rs.Head, r == Rig.Tensile && on ? frac : 0, 0.15);
            Put(G.LabTensileHead, P3(p.At, 1.25 + 0.35 * rs.Head), Yaw(p.Yaw), w, vp, frame);
        }
        // the thermal-vacuum chamber: its door swung open to load, shut to run
        if (Built(s, G.LabThermal))
        {
            var p = L.Place(Rig.Thermal);
            rs.Door = Ease(rs.Door, r == Rig.Thermal && loading ? 1.6 : 0, 0.8);
            Put(G.LabThermalDoor, new double3(p.At.X - 0.95, p.At.Y - 1.06, 0.15), Yaw(-rs.Door), w, vp, frame);
        }
        // the cycler: its rows of lights stepping through charge and discharge
        if (Built(s, G.LabCycler) && (r == Rig.Cycler && on || pl.Phase == 4))
        {
            var p = L.Place(Rig.Cycler);
            // each channel module's display lit while its channel runs (the model faces -Y, turned to the aisle: its x mirrored)
            bool all = r == Rig.Cycler && on;
            int step = (int)(wall * 1.6);
            foreach (double dx in new[] { 0.79, -0.45 })
                for (int k = 0; k < 8; k++)
                    if (all ? (k + step + (dx > 0 ? 3 : 0)) % 4 != 0 : k == 7) Put(G.LabLed, new double3(p.At.X + dx, p.At.Y + 0.258, 0.33 + k * 0.17), Yaw(p.Yaw), w, vp, frame);
        }
        // the laser bench: the beam pulsing along the bench
        if (Built(s, G.LabLaser) && r == Rig.Laser && on && (wall * 3) % 1.0 < 0.75)
        {
            var p = L.Place(Rig.Laser);
            Put(G.LabBeam, P3(p.At, 1.08), Yaw(p.Yaw), w, vp, frame);
        }
        // the spin pit: the rotor spun up to speed and coasting down
        if (Built(s, G.LabSpin))
        {
            var p = L.Place(Rig.Spin);
            double target = r == Rig.Spin && on ? 9.0 : 0;
            rs.Tilt = Ease(rs.Tilt, target, 1.5);
            rs.Spin += rs.Tilt * _wallDt;
            Put(G.LabSpinRotor, P3(p.At, 0.35), Yaw(rs.Spin), w, vp, frame);
        }
        // the wear rig: its drum turning against the regolith
        if (Built(s, G.LabWear))
        {
            var p = L.Place(Rig.Wear);
            if (r == Rig.Wear && on) rs.Drum += 2.4 * _wallDt;
            Put(G.LabWearDrum, P3(p.At, 0.85), doubleQuat.Concatenate(RotX(rs.Drum), Yaw(p.Yaw)), w, vp, frame);
        }
        // the field: the robot's instrument where it samples
        if (r == Rig.Field && pl.Phase is 2 or 4) Put(G.LabFieldKit, P3(pl.FieldAt + new double2(0, -0.9), 0), Yaw(pl.Variant), w, vp, frame);
    }

    // ------------------------------------------------------------------ the science module
    private static void SciDraw(Camera cam, BaseWorld.Site s, Celestial body, ScienceLab sl, double4x4 w, IViewport vp, int frame)
    {
        RigState rs = St(s.Id);
        foreach (double3 d in sl.Deployed) Put(G.SciSeismo, d, Yaw(d.X * 0.7), w, vp, frame);
        if (Built(s, G.SciTelescope))
        {
            bool using_ = sl.Crew.Any(k => k.At == Rig.Telescope && k.WorkLeft > 0);
            if (using_) rs.Slew += 0.05 * _wallDt;
            Put(G.SciScopeTube, P3(L.Telescope, 1.55), doubleQuat.Concatenate(RotX(using_ ? 0.55 + 0.15 * Math.Sin(rs.Slew * 3) : 0.2), Yaw(rs.Slew)), w, vp, frame);
        }
        if (!s.Complete) return;
        for (int i = 0; i < sl.Crew.Count; i++)
            if (!sl.Crew[i].Helmet && !Config.Current.KittenSuits) Put(G.SciHelmet, L.HelmetShelf(i) + new double3(0, 0.12, 0.25), Yaw(Math.PI), w, vp, frame);      // ours: HungSuits
        foreach (ScienceLab.Sci k in sl.Crew) DrawKitten(cam, s, body, k, vp, frame);
    }

    // ---- the kittens' routine (wall time: a gentle speed-up with warp, never a jump)
    private static double3 Ground(BaseWorld.Site s, double2 p)
    {
        if (Inside(p)) return new double3(p.X, p.Y, L.FloorZ);
        if (BaseWorld.BodyOf(s) is not Celestial body) return new double3(p.X, p.Y, 0);
        double3 dir = double3.Normalize(s.ToCcf(new double3(p.X, p.Y, 0)));
        double h = body.GetTerrainHeightFromDirCcf(dir, true);
        return new double3(p.X, p.Y, s.ToLocal(dir * (body.MeanRadius + h)).Z);
    }

    private static bool Inside(double2 p) => Math.Abs(p.X - L.Module.X) < L.ModHx - 0.05 && Math.Abs(p.Y - L.Module.Y) < L.ModHy - 0.05;
    private static bool InAirlock(double2 p) => p.X >= L.InnerDoor.X - 0.05 && p.X <= L.OuterDoor.X + 0.05 && Math.Abs(p.Y - L.InnerDoor.Y) < 1.0;

    private static List<double2> Route(double2 from, double2 to)
    {
        bool a = Inside(from) || InAirlock(from), b = Inside(to);
        const double cy = 2.0;
        var r = new List<double2>();
        if (a && b) { r.Add(new double2(from.X, cy)); r.Add(new double2(to.X, cy)); r.Add(to); }
        else if (a) { r.Add(new double2(from.X, cy)); r.Add(L.InnerDoor - new double2(0.4, 0)); r.Add(L.InnerDoor); r.Add(L.OuterDoor); r.Add(L.Outside); r.Add(to); }
        else if (b) { r.Add(L.Outside); r.Add(L.OuterDoor); r.Add(L.InnerDoor); r.Add(L.InnerDoor - new double2(0.4, 0)); r.Add(new double2(to.X, cy)); r.Add(to); }
        else r.Add(to);
        return r;
    }

    private static void StepKittens()
    {
        double speedUp = Math.Clamp(Universe.GetSimulationSpeed(), 1, 3);
        double workUp = Math.Clamp(Universe.GetSimulationSpeed(), 1, 10);
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (Labs.SciOf(s) is not ScienceLab sl || !s.Complete) continue;
            for (int i = 0; i < sl.Crew.Count; i++)
            {
                ScienceLab.Sci k = sl.Crew[i];
                double2 here = new(k.Pos.X, k.Pos.Y);
                // walking its path
                if (k.Path.Count > 0)
                {
                    double2 goal = new(k.Path[0].X, k.Path[0].Y);
                    double2 d = goal - here;
                    double len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
                    double v = (k.Out ? 1.05 : 0.85) * speedUp;
                    double step = v * _wallDt;
                    if (len <= step || len < 0.02) { here = goal; k.Path.RemoveAt(0); }
                    else
                    {
                        here += d * (step / len);
                        double want = Math.Atan2(-d.X, d.Y);
                        k.Yaw += Math.Clamp(Math.IEEERemainder(want - k.Yaw, 2 * Math.PI), -4 * _wallDt, 4 * _wallDt);
                    }
                    k.Speed = k.Path.Count > 0 ? v : 0;
                    k.Pos = Ground(s, here);
                    k.Out = !Inside(here) && !InAirlock(here);
                    continue;
                }
                k.Speed = 0;
                k.Pos = Ground(s, here);
                // at work where its step took it
                if (k.WorkLeft > 0)
                {
                    k.WorkLeft -= _wallDt * workUp;
                    double want = Math.Atan2(-(k.Face.X - here.X), k.Face.Y - here.Y);
                    k.Yaw += Math.Clamp(Math.IEEERemainder(want - k.Yaw, 2 * Math.PI), -3 * _wallDt, 3 * _wallDt);
                    if (k.WorkLeft > 0) continue;
                    ScienceLab.KStep? done = k.Now;
                    k.Now = null;
                    if (done is { Helmet: >= 0 })
                    {
                        k.Helmet = done.Helmet == 1;
                        Log.Info($"Research: {k.Name} {(k.Helmet ? "puts its helmet on" : "takes its helmet off and hangs it on its hook")} ({s.Name})");
                    }
                    if (done is { Deploy: true })
                    {
                        double2 at = here + new double2(-Math.Sin(k.Yaw), Math.Cos(k.Yaw)) * 0.8;
                        sl.Deployed.Add(Ground(s, at));
                        if (sl.Deployed.Count > 10) sl.Deployed.RemoveAt(0);
                        Log.Info($"Research: {k.Name} set an instrument down out of {s.Name}");
                    }
                }
                // its next step (the plan made when its queue is empty)
                if (k.Steps.Count == 0) Plan(s, sl, k, i, here);
                if (k.Steps.Count == 0) continue;
                ScienceLab.KStep st = k.Steps.Dequeue();
                k.Now = st;
                k.Task = st.Task;
                foreach (double2 p in Route(here, st.To)) k.Path.Add(new double3(p.X, p.Y, 0));
                k.Face = new double3(st.Face.X, st.Face.Y, 0);
                k.WorkLeft = Math.Max(0.1, st.Secs);
            }
        }
    }

    /// <summary>A kitten's next station (the research's own, the kittens taking turns; idle: the screen wall, the desk, the greenhouse), and on
    /// the way out or in its stop at the helmet station: the helmet on before the airlock, off and hung on its hook when back inside.</summary>
    private static void Plan(BaseWorld.Site s, ScienceLab sl, ScienceLab.Sci k, int i, double2 here)
    {
        ResearchNode? n = sl.Node;
        Rig[] rigs = n != null && n.Lab == LabKind.Science ? n.Rigs : new[] { Rig.Board, Rig.Scope, Rig.Greenhouse };
        if (!sl.Habitat || sl.Supply < 0.3) rigs = new[] { Rig.Board };
        Rig rig = rigs[(k.Turn + i) % rigs.Length];
        k.Turn++;
        k.At = rig;
        double2 to, face;
        double secs;
        string task;
        bool deploy = false;
        if (rig is Rig.Geology or Rig.Deploy)
        {
            double ang = -Math.PI / 2 + (Rng.NextDouble() - 0.5) * 2.4 + (i == 0 ? -0.2 : 0.2);
            double dist = rig == Rig.Geology ? 50 + Rng.NextDouble() * 60 : 22 + Rng.NextDouble() * 22;
            to = new double2(Math.Cos(ang) * dist, Math.Sin(ang) * dist);
            face = to + new double2(Math.Cos(ang), Math.Sin(ang));
            secs = rig == Rig.Geology ? 35 + Rng.NextDouble() * 25 : 22;
            deploy = rig == Rig.Deploy;
            task = rig == Rig.Geology ? "FIELD GEOLOGY ON THE RIM" : "SETTING AN INSTRUMENT OUT";
        }
        else
        {
            var st = L.Station(rig, i);
            to = st.at; face = st.face;
            secs = 25 + Rng.NextDouble() * 30;
            task = ("AT " + st.name).ToUpperInvariant();
        }
        bool nowIn = Inside(here) || InAirlock(here), goIn = Inside(to);
        double2 spot = L.HelmetSpot(i), hook = new(L.HelmetShelf(i).X, L.HelmetShelf(i).Y);
        if (nowIn && !goIn && !k.Helmet) k.Steps.Enqueue(new ScienceLab.KStep(spot, hook, 6, "PUTTING THE HELMET ON", Helmet: 1));
        if (!nowIn && goIn && k.Helmet) k.Steps.Enqueue(new ScienceLab.KStep(spot, hook, 6, "TAKING THE HELMET OFF", Helmet: 0));
        else if (nowIn && goIn && k.Helmet) k.Steps.Enqueue(new ScienceLab.KStep(spot, hook, 6, "TAKING THE HELMET OFF", Helmet: 0));
        k.Steps.Enqueue(new ScienceLab.KStep(to, face, secs, task, Deploy: deploy));
    }

    // ---- drawing a kitten (KSA's own: its fur, its suit, its walk on the Moon)
    private static bool _kittensFailed;
    private static readonly FieldInfo? AvatarF = typeof(KittenRenderable).GetField("_characterAvatar", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? AttachF = typeof(CharacterAvatar).GetField("Attachments", BindingFlags.Instance | BindingFlags.Public);
    private static readonly FieldInfo? HelmetF = AttachF?.FieldType.GetField("Helmet", BindingFlags.Instance | BindingFlags.Public);
    private static readonly FieldInfo? EnabledF = HelmetF?.FieldType.GetField("Enabled", BindingFlags.Instance | BindingFlags.Public);

    internal static void SetHelmet(KittenRenderable r, bool on)
    {
        if (AvatarF?.GetValue(r) is not CharacterAvatar a || AttachF == null || HelmetF == null || EnabledF == null) return;
        object att = AttachF.GetValue(a)!;
        object hel = HelmetF.GetValue(att)!;
        if ((bool)EnabledF.GetValue(hel)! == on) return;
        EnabledF.SetValue(hel, on);
        HelmetF.SetValue(att, hel);
        AttachF.SetValue(a, att);
    }

    internal static void DrawKitten(Camera cam, BaseWorld.Site s, Celestial body, ScienceLab.Sci k, IViewport vp, int frame)
    {
        if (_kittensFailed) return;
        try
        {
            if (k.Renderable is not KittenRenderable r) { r = new KittenRenderable(k.Character); k.Renderable = r; Log.Info($"Research: {k.Name} drawn as {k.Character}"); }
            double3 up = s.Up;
            double3 fwdL = new(-Math.Sin(k.Yaw), Math.Cos(k.Yaw), 0);
            double3 fwd = double3.Normalize(s.Right * fwdL.X + s.Fwd * fwdL.Y);
            double3 right = double3.Cross(fwd, up);
            doubleQuat q = KittenJeb.Modules.DockJets.FromAxes(fwd, right, -up);
            double3 origin = s.ToCcf(k.Pos) + up * (0.01 + k.FootFix);
            if (BaseDraw.FrameToEgo(cam, body, origin, q) is not double4x4 m) return;
            if (new double3(m.M41, m.M42, m.M43).Length() > 400) return;
            SetHelmet(r, k.Helmet);
            var loco = new LocomotionState { Mode = LocomotionMode.Grounded, GroundSpeed = (float)k.Speed, GravityMagnitude = 1.62f, UprightAlignment = 1f, SupportRatio = 1f };
            var inputs = new KittenAnimInputs { MoveHeld = k.Speed > 0.05 };
            // not here: KSA empties its lists of these meshes after this moment, and the kitten was never seen (12-26)
            HungSuits.Later(vp, () =>
            {
                try
                {
                    r.UpdateRenderData(vp, frame, Program.GetPlayerDeltaTime(), float4x4.Pack(in m), double3.Zero, double3.Zero, in loco, in inputs);
                    if (!k.Measured) { k.Measured = true; Measure(k, r); }
                }
                catch (Exception ex) { Stop(ex); }
            });
        }
        catch (Exception ex) { Stop(ex); }

        static void Stop(Exception ex)
        {
            _kittensFailed = true;
            Log.Warn($"Research: the lab kittens cannot be drawn ({ex.GetType().Name}: {ex.Message}) - the research goes on without them");
        }
    }

    /// <summary>Once: where the kitten's lowest bone is in its body frame (Z down), logged; if its origin is not at its feet, its height corrected.</summary>
    private static void Measure(ScienceLab.Sci k, KittenRenderable r)
    {
        try
        {
            if (AvatarF?.GetValue(r) is not CharacterAvatar a) return;
            object? core = a.GetType().GetField("Core")?.GetValue(a) ?? a.GetType().GetProperty("Core")?.GetValue(a);
            object? model = core?.GetType().GetField("CharacterModel")?.GetValue(core) ?? core?.GetType().GetProperty("CharacterModel")?.GetValue(core);
            object? skel = model?.GetType().GetProperty("Skeleton")?.GetValue(model) ?? model?.GetType().GetField("Skeleton")?.GetValue(model);
            var names = skel?.GetType().GetField("BoneNames")?.GetValue(skel) as List<string> ?? skel?.GetType().GetProperty("BoneNames")?.GetValue(skel) as List<string>;
            if (names == null) { Log.Info($"Research: {k.Name}'s skeleton not readable"); return; }
            float lo = float.MinValue, hi = float.MaxValue;
            string loName = "";
            for (int i = 0; i < names.Count; i++)
            {
                float3 o = r.GetBoneAsmbOffset(i);
                if (o.Z > lo) { lo = o.Z; loName = names[i]; }
                hi = Math.Min(hi, o.Z);
            }
            // body Z down: the lowest bone has the largest Z; a kitten whose origin is at its feet has it near 0
            if (lo > 0.15f && lo < 1.5f) k.FootFix = lo - 0.03f;
            Log.Info($"Research: {k.Name}'s skeleton: {names.Count} bones, lowest '{loName}' at {lo:0.00} m below its origin, top {-hi:0.00} m above; feet fix {k.FootFix:0.00} m");
        }
        catch (Exception ex) { Log.Debug($"kitten measure: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ lights (BaseDraw's light pass)
    public static void Lights(Camera cam, IViewport vp)
    {
        double wall = Environment.TickCount64 / 1000.0;
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (!Labs.IsLab(s) || !s.Complete || BaseWorld.BodyOf(s) is not Celestial body || BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            if (new double3(w.M41, w.M42, w.M43).Length() > 120) continue;
            void Lt(double3 local, float range, float power, float3 col)
            {
                double3 ego = double3.Transform(local, w);
                Program.LightSystem.CreateLightInstance(Light.CreatePointLight(ego, range, col, power, ELightFlags.CastsShadows | ELightFlags.SoftShadows), vp);
            }
            if (Labs.ProcOf(s) is ProcessLab pl)
            {
                if (pl.Supply < 0.3) continue;
                foreach (double x in new[] { -6.0, 0.0, 6.0 }) Lt(new double3(x, L.Hall.Y, L.HallH - 0.5), 9f, 3f, Warm);
                if (pl.Rig == Rig.Furnace && pl.Phase == 4) Lt(P3(L.Place(Rig.Furnace).At, 1.4), 4f, 2.4f * (float)(0.85 + 0.15 * Math.Sin(wall * 9.1)), Melt);
                if (pl.Rig == Rig.Thermal && pl.Phase == 4) Lt(P3(L.Place(Rig.Thermal).At, 1.6), 3f, 1.2f, Ir);
                if (pl.Rig == Rig.Laser && pl.Phase == 4 && (wall * 3) % 1.0 < 0.75) Lt(P3(L.Place(Rig.Laser).At, 1.2), 2.5f, 0.9f, LaserC);
            }
            else if (Labs.SciOf(s) is ScienceLab sl)
            {
                if (sl.Supply < 0.3) continue;
                foreach (double x in new[] { -3.5, 0.5, 4.0 }) Lt(new double3(x, L.Module.Y, L.ModH - 0.45), 5.5f, 2.2f, Warm);
                Lt(new double3(3.0, 4.0, 2.1), 3.5f, 2.0f, Pink);
            }
        }
    }
}
