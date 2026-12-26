using System;
using System.Linq;
using Brutal.Numerics;
using KSA;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.DrillLayout;
using static KittenJeb.Game.Base.MiningWorld;
using static KittenJeb.Game.Base.MiningMachines;

namespace KittenJeb.Game.Base;

/// <summary>The drills' moving parts (12-23, tools/hls/blender/drill_props.py): the head on its mast with the turning string, the bottle being
/// filled on a dispenser's cradle, the core holes that have no drill yet, and the mini hauler.</summary>
internal static partial class MiningDraw
{
    private static void DrillSites(Camera cam, IViewport vp, int frame)
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            Drills.Drill? d = Drills.Of(s);
            Drills.Splitter? p = d == null ? Drills.SplitterOf(s) : null;
            if (d == null && p == null || BaseWorld.BodyOf(s) is not Celestial body || BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            double z0 = BaseWorld.PadTopNow(s) - s.PadTop;
            if (d != null && StageBuilt(s, "Drill"))
            {
                bool t2 = Drills.IsT2(s);
                double z = z0 + (t2 ? L.T2HeadLow + (L.T2HeadHigh - L.T2HeadLow) * d.Head : L.T1HeadLow + (L.T1HeadHigh - L.T1HeadLow) * d.Head);
                BaseDraw.PutModel(t2 ? G.Drill2Head : G.Drill1Head, BaseDraw.Local(new double3(0, 0, z), doubleQuat.Identity, One) * w, vp, frame);
                if (t2) for (int i = -1; i <= 1; i++) BaseDraw.PutModel(G.Drill2String, BaseDraw.Local(new double3(i * 0.8, 0, z), RotZ(i == 0 ? -d.Spin : d.Spin), One) * w, vp, frame);
                else BaseDraw.PutModel(G.Drill1String, BaseDraw.Local(new double3(0, 0, z), RotZ(d.Spin), One) * w, vp, frame);
            }
            if (d != null && d.Water.Fill > 0) Bottle(d.Water, Drills.IsT2(s) ? L.T2Disp : L.T1Disp, z0, w, vp, frame);
            if (p != null) for (int i = 0; i < 3; i++) if (p.Disps[i].Fill > 0) Bottle(p.Disps[i], L.SpDisp[i], z0, w, vp, frame);
        }
        foreach (Drills.Spot sp in Drills.Spots)
        {
            if (Drills.DrillOn(sp) != null || SpotSite(sp) is not (BaseWorld.Site f, Celestial b) || BaseDraw.SiteToEgo(cam, f, b) is not double4x4 w) continue;
            BaseDraw.PutModel(G.DrillSpot, BaseDraw.Local(double3.Zero, doubleQuat.Identity, One) * w, vp, frame);
        }
    }

    private static void Bottle(Drills.Disp d, double2 at, double z0, double4x4 w, IViewport vp, int frame) =>
        BaseDraw.PutModel(BaseCatalog.Of(d.Bottle).Model, BaseDraw.Local(new double3(at.X + L.Cradle.X, at.Y + L.Cradle.Y, z0 + L.Cradle.Z), doubleQuat.Identity, One) * w, vp, frame);

    private static (BaseWorld.Site, Celestial)? SpotSite(Drills.Spot sp)
    {
        if (Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet(sp.Body, out Astronomical? a) || a is not Celestial b) return null;
        double3 up = double3.Normalize(sp.At), e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
        return (new BaseWorld.Site { Body = sp.Body, Origin = sp.At, Fwd = double3.Normalize(double3.Cross(up, e)) }, b);
    }

    private static void Hauler(Machine m, double4x4 w, IViewport vp, int frame)
    {
        BaseDraw.PutModel(G.MineHauler, w, vp, frame);
        foreach (int sx in new[] { -1, 1 })
            foreach (int sy in new[] { -1, 1 })
                BaseDraw.PutModel(G.MineWheel, BaseDraw.Local(new double3(sx * 0.44, sy * 0.50, 0.25), RotX(-m.WheelAng), One) * w, vp, frame);
        double3 hinge = new(0, -0.60, 0.44 + m.BedLift);
        BaseDraw.PutModel(G.MineHaulerLift, BaseDraw.Local(new double3(0, -0.24, 0.40), doubleQuat.Identity, new double3(1, 1, Math.Max(0.03, hinge.Z - 0.42))) * w, vp, frame);
        doubleQuat q = RotX(m.BedTip);
        BaseDraw.PutModel(G.MineHaulerBed, BaseDraw.Local(hinge, q, One) * w, vp, frame);
        if (m.LoadKg > 2)
            BaseDraw.PutModel(G.MineHaulerLoad, BaseDraw.Local(hinge + new double3(0, 0.45, 0.20).Transform(q), q, new double3(1, 1, Math.Max(0.15, Math.Pow(Math.Clamp(m.LoadKg / HaulerCapKg, 0, 1), 0.75)))) * w, vp, frame);
    }
}
