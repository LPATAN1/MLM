using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KSA;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game;

/// <summary>
/// Drawn on the ground in the RTS view (428): where a cargo ship's lift comes down, which side its loads leave by, the feet nothing may run into, and how near a crate may be put. The Martian lift has one ramp only, and
/// from above nothing told which side it was on.
/// </summary>
internal static class RtsGround
{
    private static Vehicle? _mark; private static string _markText = ""; private static double _markAt;
    /// <summary>A ship pointed at in a panel: ringed on the ground, with its name.</summary>
    public static void Mark(Vehicle v, string text) { _mark = v; _markText = text; _markAt = Environment.TickCount64 / 1000.0; }

    public static void Draw(Camera cam, IGameViewport vp, ImDrawListPtr dl, Celestial body, double3 focus, bool placing)
    {
        if (_mark is { IsDisposed: false } m && m.Parent == body && Environment.TickCount64 / 1000.0 - _markAt < 0.25)
        {
            double3 c = StarAnt.CcfOf(m);
            Ring(cam, vp, dl, body, c, 7.5, Accent, 4, 48);
            if (See(cam, vp, body, Ground(body, c), out float2 p)) Plate(dl, p, $"{m.Id}: {_markText}", Accent);
        }
        foreach (Vehicle ship in CargoLift.Ships())
        {
            if (ship.IsDisposed || ship.Parent != body || !KsaBridge.Stands(ship) || (StarAnt.CcfOf(ship) - focus).Length() > 400) continue;
            if (CargoLift.LandingSpot(ship, out double3 mid, out double3 y, out double3 z, out bool sides)) Lift(cam, vp, dl, body, ship, mid, y, z, sides);
            Feet(cam, vp, dl, body, ship);
            if (placing) Ring(cam, vp, dl, body, StarAnt.CcfOf(ship), StarAntRts.ShipClearM, A(Bad, 150), 1.5f, 48);
        }
    }

    private static double3 Ground(Celestial c, double3 at) { double3 up = double3.Normalize(at); return up * (c.MeanRadius + c.GetTerrainHeightFromDirCcf(up, true) + 0.05); }

    private static bool See(Camera cam, IGameViewport vp, Celestial c, double3 ccf, out float2 p)
    {
        float2 s = cam.EgoToScreen(cam.GetPositionEgo(c) + ccf.Transform(c.GetCcf2Cce()));
        p = vp.Position + s;
        return !float.IsNaN(s.X);
    }

    private static void Lift(Camera cam, IGameViewport vp, ImDrawListPtr dl, Celestial c, Vehicle ship, double3 mid, double3 y, double3 z, bool sides)
    {
        double hy = CargoLift.PlatY, hz = CargoLift.PlatZ, run = CargoLiftGeo.RampRun;
        bool down = CargoLift.Time(ship) >= CargoLiftGeo.Lowered - 0.01, moving = CargoLift.Moving(ship);
        string on = down ? CargoLift.Occupied(ship) : "";
        Col col = moving ? Warn : on.Length > 0 ? Teal : down ? Good : A(Warn, 170);
        float2[] Q(double y0, double y1, double z0, double z1)
        {
            var l = new List<float2>();
            foreach (var (a, b) in new[] { (y0, z0), (y1, z0), (y1, z1), (y0, z1) }) { if (!See(cam, vp, c, Ground(c, mid + y * a + z * b), out float2 p)) return Array.Empty<float2>(); l.Add(p); }
            return l.ToArray();
        }
        void Area(float2[] q, byte fill, float line)
        {
            if (q.Length < 4) return;
            if (fill > 0) dl.AddQuadFilled(q[0], q[1], q[2], q[3], A(col, fill));
            for (int i = 0; i < 4; i++) dl.AddLine(q[i], q[(i + 1) % 4], A(col, 220), line);
        }
        if (!down) Area(Q(-hy, hy, -hz, hz), 26, 2);          // (down, the platform itself is there to be seen)
        Area(Q(-hy, hy, hz, hz + run), 34, 2);
        if (sides) { Area(Q(-hy - run, -hy, -hz, hz), 16, 1); Area(Q(hy, hy + run, -hz, hz), 16, 1); }
        // the way out: three arrowheads off the ramp, one after the other
        double wall = Environment.TickCount64 / 1000.0;
        for (int i = 0; i < 3; i++)
        {
            double far = hz + run + 0.9 + i * 1.1; byte a = (byte)(70 + 185 * Math.Max(0, 1 - Math.Abs((wall * 1.2 - i * 0.33) % 1 - 0.3) * 2.5));
            if (See(cam, vp, c, Ground(c, mid + z * (far + 0.7)), out float2 tip) && See(cam, vp, c, Ground(c, mid + z * far - y * 0.9), out float2 l) && See(cam, vp, c, Ground(c, mid + z * far + y * 0.9), out float2 r))
            { dl.AddLine(l, tip, A(col, a), 3); dl.AddLine(tip, r, A(col, a), 3); }
        }
        if (See(cam, vp, c, Ground(c, mid + z * (hz + run + 4.6)), out float2 t)) Plate(dl, t, moving ? "LIFT MOVING: KEEP CLEAR" : on.Length > 0 ? "COMING OFF HERE" : down ? "RAMP: CRATES LEAVE HERE" : "THE LIFT COMES DOWN HERE", col);
    }

    private static void Feet(Camera cam, IGameViewport vp, ImDrawListPtr dl, Celestial c, Vehicle ship)
    {
        if (!MarsBase.MarsLegs.Has(ship) || LegSuspension.Get(ship)?.Physics is not { } legs) return;
        doubleQuat q = StarAnt.Body2Ccf(ship); double3 at = StarAnt.CcfOf(ship);
        foreach (var f in legs.Feet) Ring(cam, vp, dl, c, at + new double3(0, f.PosBody.Y, f.PosBody.Z).Transform(q), StarAntNav.MarsFoot, A(Bad, 200), 2, 20);
    }

    private static void Ring(Camera cam, IGameViewport vp, ImDrawListPtr dl, Celestial c, double3 at, double r, Col col, float w, int n)
    {
        double3 up = double3.Normalize(at), e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up)), f = double3.Cross(up, e);
        bool have = false; float2 last = default;
        for (int i = 0; i <= n; i++)
        {
            double a = i * 2 * Math.PI / n;
            if (!See(cam, vp, c, Ground(c, at + e * (r * Math.Cos(a)) + f * (r * Math.Sin(a))), out float2 p)) { have = false; continue; }
            if (have) dl.AddLine(last, p, col, w);
            last = p; have = true;
        }
    }

    private static void Plate(ImDrawListPtr dl, float2 p, string text, Col col)
    {
        float w = W(text, 13) + 20;
        float2 a = V(p.X - w / 2, p.Y - 12), b = V(p.X + w / 2, p.Y + 12);
        CutFill(dl, a, b, 6, new Col(10, 16, 26, 215)); CutEdge(dl, a, b, 6, A(col, 220), 1.3f);
        Txt(dl, V(a.X + 10, a.Y + 4), Text, text, 13);
    }
}
