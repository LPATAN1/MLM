using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Game.Starfactory;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using Camera = KSA.Camera;

namespace KittenJeb.Game.Control;

/// <summary>How mission control looks: the building on the offices' roof, its glass, the lamp of each console, its lights, and the kittens at work in it (tools/control: static objects KJCR_*).</summary>
internal static class ControlSite
{
    private const double FarM = 9000, RoomM = 700, GlassM = 600, KittensM = 45, LightM = 260;
    private static bool _failed, _kittensFailed, _glassFailed;
    private static readonly Dictionary<string, StaticObject?> Found = new();
    private static StaticMeshRenderable? _pane;
    private static readonly List<KittenRenderable> Kittens = new();
    private static ulong _madeAt;

    /// <summary>For the bench: what is drawn where.</summary>
    internal static Action<string, double4x4>? Spy;

    private static StaticObject? Model(string id) { if (!Found.TryGetValue(id, out var o)) Found[id] = o = StaticObject.Find(id); return o; }

    /// <summary>The room's frame on the planet: its origin, and the ways right, ahead and up.</summary>
    public static void Axes(ControlPlan p, out double3 o, out double3 right, out double3 ahead, out double3 up)
    {
        var (f, l, z) = p.ToPlant(new C3(0, 0, 0));
        // the factory is drawn flat, in one frame (PlantSite.Draw): the roof is where that puts it
        Pt o0 = PlantSite.ToSite(0, 0);
        GroundSite.Axes(o0.E, o0.N, PlantSite.Turned, out up, out double3 pf, out double3 pl);
        o = GroundSite.Point(o0.E, o0.N, 0) + pf * f + pl * l + up * z;
        double c = Math.Cos(ControlPlan.Head), s = Math.Sin(ControlPlan.Head);
        ahead = pf * c + pl * s;
        right = pf * s - pl * c;
    }

    public static void Draw(IViewport viewport, Celestial c, int frame)
    {
        if (_failed || ControlRoom.Plan is not { } p || !GroundSite.Ready(out _)) return;
        try
        {
            Camera cam = viewport.GetCamera();
            doubleQuat c2e = c.GetCcf2Cce();
            double3 body = cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero));
            Axes(p, out double3 o, out double3 r, out double3 a, out double3 u);
            o = o.Transform(c2e) + body; r = r.Transform(c2e); a = a.Transform(c2e); u = u.Transform(c2e);
            double3 At(C3 q) => o + r * q.X + a * q.Y + u * q.Z;
            double4x4 At4(C3 q) { double3 w = At(q); return new double4x4(u.X, u.Y, u.Z, 0, a.X, a.Y, a.Z, 0, -r.X, -r.Y, -r.Z, 0, w.X, w.Y, w.Z, 1); }          // a mesh's own axes: X up, Y ahead, Z to the left
            void Put(string id, C3 q) { double4x4 m = At4(q); if (Spy != null) Spy(id, m); else Model(id)?.UpdateRenderData(viewport, frame, in m); }
            double off = At(new C3(0, 5, 2)).Length();
            if (off > FarM) return;
            Put("KJCR_SHELL", default);
            if (off > RoomM) return;
            Put("KJCR_ROOM", default);
            foreach (Seat s in p.Seats)
                if (s.Lamp is { } lamp) Put("KJCR_LAMP_" + (!ControlRoom.Asking ? "W" : ControlRoom.Word(s.Name) switch { 1 => "G", 2 => "A", 3 => "R", 0 => "B", _ => "W" }), lamp);
            double3 eye = new(-double3.Dot(o, r), -double3.Dot(o, a), -double3.Dot(o, u));
            bool inside = eye.X > p.X0 && eye.X < p.X1 && eye.Y > 0 && eye.Y < p.Y1 && eye.Z > -0.5 && eye.Z < p.H;
            if (viewport.IsMain())
            {
                if (off < LightM && Spy == null)
                {
                    double fade = Math.Clamp((LightM - off) / 80, 0, 1);
                    foreach (C3 l in p.Lights) Program.LightSystem.CreateLightInstance(Light.CreatePointLight(At(l), 12f, new float3(0.86f, 0.92f, 1f), (float)(16 * fade), ELightFlags.None), viewport);
                }
                if (off < KittensM) People(viewport, frame, p, At, r, a, u);
            }
            // from within the panes are left out: nothing between the player and the rocket
            if (inside || off > GlassM || _glassFailed || Spy != null) return;
            if (_pane == null) try { _pane = Suits.Glass("KJCR_SHELL_glass"); } catch (Exception ex) { _glassFailed = true; Log.Warn($"control room: no glass ({ex.Message})"); return; }
            double4x4 g = At4(default);
            StaticMeshRenderable pane = _pane;
            HungSuits.Later(viewport, () =>
            {
                try { pane.Transform = float4x4.Pack(in g); pane.Draw(Program.Instance.SuperMeshRenderSystem.ViewForViewport(viewport)); }
                catch (Exception ex) { _glassFailed = true; Log.Error("control room: glass left out", ex); }
            });
        }
        catch (Exception ex) { _failed = true; Log.Error("control room: not drawn", ex); }
    }

    /// <summary>How deep a sitting kitten's own origin is under its floor's chair: its seat is 0.10 m over it, the cushion 0.34 m over the floor.</summary>
    internal const double SeatUp = 0.24;

    /// <summary>KSA's own kittens, sitting, in our cabin suit without helmet. One is made a frame, and none in the chair the player is in.</summary>
    private static void People(IViewport vp, int frame, ControlPlan p, Func<C3, double3> at, double3 right, double3 ahead, double3 up)
    {
        var seats = p.Seats.Where(s => s.Name != "FLIGHT").ToList();
        if (Spy == null && _kittensFailed) return;
        for (int i = 0; i < seats.Count; i++)
        {
            if (ControlRoom.On && ControlRoom.Where == "C" + i) continue;
            double3 w = at(new C3(seats[i].X, seats[i].Y, seats[i].Z + SeatUp));
            var m = new float4x4((float)ahead.X, (float)ahead.Y, (float)ahead.Z, 0, (float)right.X, (float)right.Y, (float)right.Z, 0, (float)-up.X, (float)-up.Y, (float)-up.Z, 0, (float)w.X, (float)w.Y, (float)w.Z, 1);
            if (Spy != null) { Spy("KITTEN", new double4x4(up.X, up.Y, up.Z, 0, ahead.X, ahead.Y, ahead.Z, 0, -right.X, -right.Y, -right.Z, 0, w.X, w.Y, w.Z, 1)); continue; }
            try
            {
                if (i >= Kittens.Count)
                {
                    if (_madeAt == Program.FrameNumber) return;
                    _madeAt = Program.FrameNumber;
                    var bodies = Universe.KittenRoster.Kittens.Select(q => q.Character).Where(q => !string.IsNullOrEmpty(q)).Distinct().ToList();
                    if (bodies.Count == 0) return;
                    Kittens.Add(new KittenRenderable(bodies[i % bodies.Count], seated: true));
                    if (i == 0) Log.Info($"control room: the kittens take their seats ({bodies.Count} kinds)");
                }
                KittenRenderable k = Kittens[i];
                double fast = Universe.GetSimulationSpeed() * Universe.GetAchivedSpeedFraction(), dt = fast > 1e-3 ? Math.Min(Program.GetPlayerDeltaTime(), 0.1) / fast : 0;          // by the clock, also under warp
                var loco = default(LocomotionState);
                var inputs = default(KittenAnimInputs);
                HungSuits.Later(vp, () =>
                {
                    try { LabFx.SetHelmet(k, false); k.UpdateRenderData(vp, frame, dt, m, double3.Zero, double3.Zero, in loco, in inputs); }
                    catch (Exception ex) { Stop(ex); }
                });
            }
            catch (Exception ex) { Stop(ex); return; }
        }
    }

    private static void Stop(Exception ex) { _kittensFailed = true; Log.Error("control room: nobody sits there", ex); }
}
