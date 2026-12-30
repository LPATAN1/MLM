using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Game.Base;
using KittenJeb.Util;
using KSA;
using Camera = KSA.Camera;

namespace KittenJeb.Game.Crew;

/// <summary>How the access arm, the tower's lift, the cars and the crew look (tools/crew: static objects KJCA_*, their glass, KSA's kittens). Drawn on the towers that really stand there.</summary>
internal static class CrewSite
{
    private const double FarM = 9000, NearM = 1500, CarsM = 1800, KittensM = 260, GlassM = 700;
    private static bool _failed, _kittensFailed, _glassFailed;
    private static readonly Dictionary<string, StaticObject?> Found = new();
    private static readonly Dictionary<string, StaticMeshRenderable?> Panes = new();
    private static readonly Dictionary<string, KittenRenderable> Kittens = new();
    private static readonly HashSet<string> NoBody = new();
    private static readonly Dictionary<string, KittenRenderable> Sitting = new();
    private static ulong _madeAt;
    private static readonly List<(StaticMeshRenderable r, double4x4 m)> _glass = new();

    /// <summary>For the bench: what is drawn where (StoreCheck CREWSITE).</summary>
    internal static Action<string, double4x4>? Spy;

    internal readonly record struct Frame(double3 O, double3 X, double3 Y, double3 Z)
    {
        public double3 At(double x, double y, double z) => O + X * x + Y * y + Z * z;
        public Frame Move(double x, double y, double z) => this with { O = At(x, y, z) };
        /// <summary>Turned about its Z.</summary>
        public Frame Turn(double a) { double c = Math.Cos(a), s = Math.Sin(a); return this with { X = X * c + Y * s, Y = Y * c - X * s }; }
        /// <summary>Turned about an axis given in the frame itself.</summary>
        public Frame Turn(P3 axis, double a)
        {
            double3 k = X * axis.X + Y * axis.Y + Z * axis.Z;
            double c = Math.Cos(a), s = Math.Sin(a);
            double3 R(double3 v) => v * c + double3.Cross(k, v) * s + k * (double3.Dot(k, v) * (1 - c));
            return new Frame(O, R(X), R(Y), R(Z));
        }
    }

    private static StaticObject? Model(string id) { if (!Found.TryGetValue(id, out var o)) Found[id] = o = StaticObject.Find(id); return o; }

    /// <summary>A mesh's own axes (KSA's parts): X up, Y ahead, Z to the left.</summary>
    private static double4x4 Matrix(Frame f) => new(f.Z.X, f.Z.Y, f.Z.Z, 0.0, f.X.X, f.X.Y, f.X.Z, 0.0, f.Y.X, f.Y.Y, f.Y.Z, 0.0, f.O.X, f.O.Y, f.O.Z, 1.0);

    private static void Put(IViewport vp, int frame, string id, Frame f)
    {
        double4x4 m = Matrix(f);
        if (Spy != null) { Spy(id, m); return; }
        if (Model(id) is not { } o) return;
        o.UpdateRenderData(vp, frame, in m);
        if (_glassFailed || f.O.Length() > GlassM) return;
        if (!Panes.TryGetValue(id, out var g))
        {
            g = null;
            if (HasGlass.Contains(id)) try { g = Suits.Glass(id + "_glass"); } catch (Exception ex) { _glassFailed = true; Log.Warn($"crew: no glass ({ex.Message})"); }
            Panes[id] = g;
        }
        if (g != null) _glass.Add((g, m));
    }

    private static readonly HashSet<string> HasGlass = new() { "KJCA_CABIN", "KJCA_SWING", "KJCA_SLIDE", "KJCA_CT_BODY", "KJCA_CT_DFL", "KJCA_CT_DFR", "KJCA_CT_DRL", "KJCA_CT_DRR", "KJCA_RO_BODY", "KJCA_RO_DL", "KJCA_RO_DR" };

    public static void Draw(IViewport viewport, Celestial c, int frame)
    {
        if (_failed || BoardOps.Plan is not { } p || !GroundOps.On) return;
        try
        {
            Camera cam = viewport.GetCamera();
            doubleQuat c2e = c.GetCcf2Cce();
            double3 body = cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero));
            Frame Site(double e, double n, double z, double h)
            {
                GroundSite.Axes(e, n, h, out double3 u, out double3 f, out double3 l);
                return new Frame(GroundSite.Point(e, n, z).Transform(c2e) + body, f.Transform(c2e), l.Transform(c2e), u.Transform(c2e));
            }
            _glass.Clear();
            for (int pad = 0; pad < 2; pad++)
            {
                if (GroundOps.TowerAt(pad) is not { } t || Mount(t) is not { } olm) continue;
                GPose m = GroundSite.Drawn(t, olm, cam, c);
                Pt o = CrewPlan.ToSite(m.E, m.N, m.H, 0, 0);
                Frame w = Site(o.E, o.N, m.Z - CrewPlan.MountUp, CrewPlan.PlanHead(m.H));
                double far = w.At(-5, -5, 60).Length();
                if (far > FarM) continue;
                Tower(viewport, frame, p, BoardOps.Arm(pad)!, BoardOps.Job(pad), w, far, Site);
            }
            if (_glass.Count > 0)
            {
                var panes = _glass.ToArray();
                HungSuits.Later(viewport, () =>
                {
                    try
                    {
                        var view = Program.Instance.SuperMeshRenderSystem.ViewForViewport(viewport);
                        foreach (var (r, m) in panes) { r.Transform = float4x4.Pack(in m); r.Draw(view); }
                    }
                    catch (Exception ex) { _glassFailed = true; Log.Error("crew: glass left out", ex); }
                });
            }
        }
        catch (Exception ex) { _failed = true; Log.Error("crew: the access arm is not drawn", ex); }
    }

    internal static void Tower(IViewport vp, int frame, CrewPlan p, AccessArm arm, BoardJob? j, Frame w, double far, Func<double, double, double, double, Frame> site)
    {
        Put(vp, frame, "KJCA_GALLERY", w);
        Frame swing = w.Move(p.H.X, p.H.Y, p.Floor).Turn(p.Ang - p.Turn * arm.Turn), slide = swing.Move(-p.Run * (1 - arm.Run), 0, 0);
        Put(vp, frame, "KJCA_SWING", swing);
        Put(vp, frame, "KJCA_SLIDE", slide);
        for (int k = 0; k < 2; k++) { var (at, axis, sign) = p.Leaf[k]; Put(vp, frame, k == 0 ? "KJCA_HATCHL" : "KJCA_HATCHR", slide.Move(at.X, at.Y, at.Z).Turn(axis, sign * 97 * Math.PI / 180 * arm.Hatch)); }
        if (far < NearM)
        {
            Put(vp, frame, "KJCA_SHAFT", w);
            Put(vp, frame, "KJCA_DOOR", w);
            Put(vp, frame, "KJCA_CABIN", w.Move(p.Cab.X, p.Cab.Y, j is { Cabin: >= 0 } ? j.Cabin : p.Lobby));
        }
        if (j != null) Crew(vp, frame, p, j, w, site);
    }

    private static Part? Mount(Vehicle t)
    {
        foreach (Part q in t.Parts.Parts) if (q.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) return q;
        return null;
    }

    private static void Crew(IViewport vp, int frame, CrewPlan p, BoardJob j, Frame w, Func<double, double, double, double, Frame> site)
    {
        CrewPlan.Road road = p.Roads[j.Pad];
        var cars = new Frame?[j.Cars.Count];
        for (int i = 0; i < j.Cars.Count; i++)
        {
            CrewCar a = j.Cars[i];
            if (a.Gone) continue;
            var (at, head, z, steer) = CrewPlan.Pose(road, a.S);
            Frame f = site(at.E, at.N, z, head);
            if (f.O.Length() > CarsM) continue;
            cars[i] = f;
            string kind = p.Parts.ContainsKey(j.Kinds[i]) ? j.Kinds[i] : "truck";
            Car(vp, frame, p, kind, f, a.S, steer, a.Doors);
            // somebody else drives, never one of the crew (user 12-29)
            if (f.O.Length() < KittensM) Sit(vp, frame, "driver " + i, Driver(j, i), Chair(kind, f, 0));
        }
        HlsShip? ship = GroundOps.Find(j.Ship) is { } v && BoardOps.Fits(v) ? new HlsShip(v, p) : null;
        foreach (Rider r in j.Riders)
        {
            double3 at, ahead;
            if (r.Leg is Leg.Car or Leg.OffCar)
            {
                if (j.Skip && j.Leaving) continue;          // they are home already, the cars go back empty
                // as far as on foot (KittensM): at 90 m the cars looked empty (user 12-29)
                if (cars[r.Car] is { } f && f.O.Length() < KittensM) Sit(vp, frame, r.Name, BodyOf(r.Name), Chair(j.Kinds[r.Car], f, 1 + r.Place));
                continue;
            }
            else
            {
                if (j.Where(p, ship, r) is not { } q) continue;
                at = w.At(q.at.X, q.at.Y, q.at.Z);
                ahead = w.X * Math.Cos(q.head) + w.Y * Math.Sin(q.head);
            }
            if (at.Length() < KittensM) Kitten(vp, frame, r, at, ahead, w.Z);
        }
    }

    private const double WheelR = 0.4425;
    private static void Car(IViewport vp, int frame, CrewPlan p, string kind, Frame f, double s, double steer, double doors)
    {
        string pre = kind == "roadster" ? "KJCA_RO_" : "KJCA_CT_";
        Put(vp, frame, pre + "BODY", f);
        if (f.O.Length() > 900) return;
        foreach (var (name, o) in p.Parts[kind])
        {
            if (name.StartsWith("axis_", StringComparison.Ordinal)) continue;
            Frame g = f.Move(o.X, o.Y, o.Z);
            if (name.StartsWith("wheel_", StringComparison.Ordinal))
            {
                bool left = name[^1] == 'L';
                if (name[6] == 'F') g = g.Turn(steer);
                double a = s / (kind == "roadster" ? o.Z : WheelR) % (2 * Math.PI), c = Math.Cos(a), n = Math.Sin(a);
                Put(vp, frame, pre + (left ? "WL" : "WR"), g with { X = g.X * c - g.Z * n, Z = g.Z * c + g.X * n });
            }
            else
            {
                bool left = name[^1] == 'L';
                if (p.Parts[kind].TryGetValue("axis_" + name[5..], out P3 hinge))        // butterfly doors: up and out, both sides
                {
                    double w = 62 * Math.PI / 180 * (doors * doors * (3 - 2 * doors));
                    Put(vp, frame, pre + "D" + name[5..], doors > 0 ? g.Turn(hinge, left ? -w : w) : g);
                    continue;
                }
                left &= name[^2] == 'R';                              // the driver's stays shut
                Put(vp, frame, pre + "D" + name[5..], left && doors > 0 ? g.Turn(-58 * Math.PI / 180 * (doors * doors * (3 - 2 * doors))) : g);
            }
        }
    }

    // ------------------------------------------------------------------ the kittens: KSA's own, in our cabin suit (Suits), in no vehicle
    private static void Kitten(IViewport vp, int frame, Rider r, double3 at, double3 ahead, double3 up)
    {
        if (Spy != null) { Spy("KITTEN", Matrix(new Frame(at, ahead, double3.Cross(up, ahead), up))); return; }
        if (_kittensFailed) return;
        try
        {
            if (!Kittens.TryGetValue(r.Name, out var k))
            {
                string body = BodyOf(r.Name);
                if (body.Length == 0) { if (NoBody.Add(r.Name)) Log.Warn($"crew: {r.Name} has no body in the roster, not drawn on the way"); return; }
                k = Kittens[r.Name] = new KittenRenderable(body);
                Log.Info($"crew: {r.Name} drawn as {body}");
            }
            ahead = (ahead - up * double3.Dot(ahead, up)).Normalized();
            double3 right = double3.Cross(ahead, up);
            at += up * 0.01;
            var m = new float4x4((float)ahead.X, (float)ahead.Y, (float)ahead.Z, 0, (float)right.X, (float)right.Y, (float)right.Z, 0, (float)-up.X, (float)-up.Y, (float)-up.Z, 0, (float)at.X, (float)at.Y, (float)at.Z, 1);
            var loco = new LocomotionState { Mode = LocomotionMode.Grounded, GroundSpeed = (float)r.V, GravityMagnitude = 9.81f, UprightAlignment = 1f, SupportRatio = 1f };
            var inputs = new KittenAnimInputs { MoveHeld = r.V > 0.05 };
            HungSuits.Later(vp, () =>
            {
                try { LabFx.SetHelmet(k, false); k.UpdateRenderData(vp, frame, Program.GetPlayerDeltaTime(), m, double3.Zero, double3.Zero, in loco, in inputs); }
                catch (Exception ex) { Stop(ex); }
            });
        }
        catch (Exception ex) { Stop(ex); }
    }

    private static string BodyOf(string name) => Spy != null ? "" : Universe.KittenRoster.Kittens.FirstOrDefault(q => q.Name == name)?.Character ?? "";

    /// <summary>One of KSA's kittens at the wheel, the same one all the way.</summary>
    private static string Driver(BoardJob j, int car)
    {
        if (Spy != null) return "";
        var bodies = Universe.KittenRoster.Kittens.Select(q => q.Character).Where(q => !string.IsNullOrEmpty(q)).Distinct().OrderBy(q => q, StringComparer.Ordinal).ToList();
        return bodies.Count == 0 ? "" : bodies[(j.Drivers + car) % bodies.Count];
    }

    /// <summary>A seat of a car, where KSA's sitting kitten has its origin: 0 the driver's, 1 and 2 the truck's rear ones (left, right). Ahead, left, up, and how far it leans back: tools/crew/fit.py looks
    /// for places where all of a kitten is inside, ears too.</summary>
    private static Frame Chair(string kind, Frame f, int seat)
    {
        if (kind == "roadster") return f.Move(0.02, seat == 2 ? -0.34 : 0.34, 0.26).Turn(new P3(0, 1, 0), -0.65);
        return seat == 0 ? f.Move(0.38, 0.32, 0.61).Turn(new P3(0, 1, 0), -0.10) : f.Move(-0.28, seat == 2 ? -0.36 : 0.36, 0.54);
    }

    /// <summary>A kitten sitting in a car: KSA's own way of sitting, by the clock also under time warp. One is made a frame.</summary>
    private static void Sit(IViewport vp, int frame, string who, string body, Frame s)
    {
        if (Spy != null) { Spy("KITTEN_SITS", Matrix(s)); return; }
        if (_kittensFailed || body.Length == 0) return;
        try
        {
            string key = who + "/" + body;
            if (!Sitting.TryGetValue(key, out var k))
            {
                if (_madeAt == Program.FrameNumber) return;
                _madeAt = Program.FrameNumber;
                k = Sitting[key] = new KittenRenderable(body, seated: true);
                Log.Info($"crew: {who} sits in a car as {body}");
            }
            double3 a = s.X, r = -s.Y, d = -s.Z, o = s.O;
            var m = new float4x4((float)a.X, (float)a.Y, (float)a.Z, 0, (float)r.X, (float)r.Y, (float)r.Z, 0, (float)d.X, (float)d.Y, (float)d.Z, 0, (float)o.X, (float)o.Y, (float)o.Z, 1);
            double fast = Universe.GetSimulationSpeed() * Universe.GetAchivedSpeedFraction(), dt = fast > 1e-3 ? Math.Min(Program.GetPlayerDeltaTime(), 0.1) / fast : 0;
            var loco = default(LocomotionState);
            var inputs = default(KittenAnimInputs);
            HungSuits.Later(vp, () =>
            {
                try { LabFx.SetHelmet(k, false); k.UpdateRenderData(vp, frame, dt, m, double3.Zero, double3.Zero, in loco, in inputs); }
                catch (Exception ex) { Stop(ex); }
            });
        }
        catch (Exception ex) { Stop(ex); }
    }

    private static void Stop(Exception ex) { _kittensFailed = true; Log.Error("crew: the kittens on the way are not drawn", ex); }
}
