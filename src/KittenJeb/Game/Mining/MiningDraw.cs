using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;
using G = KittenJeb.Game.Base.BaseGeo;
using static KittenJeb.Game.Base.MiningWorld;
using static KittenJeb.Game.Base.MiningMachines;

namespace KittenJeb.Game.Base;

/// <summary>Draws the mining (BaseDraw's instanced models, KJBASE): the machines with their moving parts (wheels, arms, drums, the drill string),
/// the dug ground of the mine zones (each cell's scraped patch on the ground's own slope) and the plant's reject pile. The map is drawn by MiningUi.</summary>
internal static partial class MiningDraw
{
    private static readonly double3 One = new(1, 1, 1);
    private static doubleQuat RotX(double a) => doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), a);
    private static doubleQuat RotZ(double a) => doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a);

    public static void Draw(Camera cam, IViewport vp, int frame)
    {
        foreach (Machine m in All)
        {
            if (BodyOf(m) is not Celestial body) continue;
            if (BaseDraw.FrameToEgo(cam, body, m.Pos, m.Rot) is not double4x4 w) continue;
            if (m.Kind == "prospector") Prospector(m, w, vp, frame);
            else if (m.Kind == "bwe") BucketWheel(m, w, vp, frame);
            else if (m.Kind == "truck") Truck(m, w, vp, frame);
            else if (m.Kind == "hauler") Hauler(m, w, vp, frame);
            else Excavator(m, w, vp, frame);
        }
        DrillSites(cam, vp, frame);
        foreach (Area a in Areas)
            if (a.Kind == "mine" && MiningWorld.BodyOf(a) is Celestial b) Dug(a, b, cam, vp, frame);
        foreach (BaseWorld.Site s in BaseWorld.Sites)
            if (s.Bp.Id == "plant" && PlantOf(s) is Plant p && p.CoarseKg > 20 && BaseWorld.BodyOf(s) is Celestial pb && BaseDraw.SiteToEgo(cam, s, pb) is double4x4 pw)
            {
                // the reject pile grows with what the screen throws out (its volume ~ the mass)
                double k = Math.Clamp(Math.Cbrt(p.CoarseKg / 2500), 0.25, 1.3);
                double3 at = new(PlantLayout.Pile.X, PlantLayout.Pile.Y, BaseWorld.PadTopNow(s) - s.PadTop);
                BaseDraw.PutModel(G.MinePile, BaseDraw.Local(at, doubleQuat.Identity, new double3(k, k, k)) * pw, vp, frame);
            }
    }

    private static void Prospector(Machine m, double4x4 w, IViewport vp, int frame)
    {
        BaseDraw.PutModel(G.MineProspector, BaseDraw.Local(double3.Zero, RotZ(0), One) * w, vp, frame);
        foreach (int sx in new[] { -1, 1 })
            foreach (int sy in new[] { -1, 1 })
                BaseDraw.PutModel(G.MineWheel, BaseDraw.Local(new double3(sx * 0.62, sy * 0.60, 0.25), RotX(-m.WheelAng), One) * w, vp, frame);
        // the drill string: out of its guide and down into the ground as it drills
        BaseDraw.PutModel(G.MineDrill, BaseDraw.Local(new double3(0, 0.48, 1.14 - m.DrillOut * 1.05), doubleQuat.Identity, One) * w, vp, frame);
    }

    // the bucket-wheel excavator and the haul truck (tools/hls/blender/bwe_props.py, truck_props.py: the same joints)
    private static readonly double3 BwBoomPin = new(0, 2.2, 2.4), BwDisPin = new(0, -1.6, 1.2);
    private const double BwSlewZ = 2.6, BwBoomL = 14.0;

    private static void BucketWheel(Machine m, double4x4 w, IViewport vp, int frame)
    {
        BaseDraw.PutModel(G.BweCrawler, BaseDraw.Local(double3.Zero, doubleQuat.Identity, One) * w, vp, frame);
        double3 sup = new(0, 0, BwSlewZ);
        doubleQuat qs = RotZ(m.BwSlew);
        BaseDraw.PutModel(G.BweSuper, BaseDraw.Local(sup, qs, One) * w, vp, frame);
        double3 boom = sup + BwBoomPin.Transform(qs);
        doubleQuat qb = doubleQuat.Concatenate(RotX(m.BwPitch), qs);
        BaseDraw.PutModel(G.BweBoom, BaseDraw.Local(boom, qb, One) * w, vp, frame);
        double3 wheel = boom + new double3(0, BwBoomL, 0).Transform(qb);
        BaseDraw.PutModel(G.BweWheel, BaseDraw.Local(wheel, doubleQuat.Concatenate(RotX(m.WheelAng), qs), One) * w, vp, frame);
        double3 dis = sup + BwDisPin.Transform(qs);
        doubleQuat qd = doubleQuat.Concatenate(RotX(0.17), doubleQuat.Concatenate(RotZ(m.BwDis), qs));
        BaseDraw.PutModel(G.BweDischarge, BaseDraw.Local(dis, qd, One) * w, vp, frame);
    }

    private static readonly double[] TruckAxles = { 2.55, 0.0, -2.55 };
    private static readonly double3 TruckBedHinge = new(0, -3.45, 1.17), TruckCrane = new(0, 2.35, 1.25);

    private static void Truck(Machine m, double4x4 w, IViewport vp, int frame)
    {
        BaseDraw.PutModel(G.TruckBody, BaseDraw.Local(double3.Zero, doubleQuat.Identity, One) * w, vp, frame);
        foreach (double y in TruckAxles)
            foreach (int sx in new[] { -1, 1 })
                BaseDraw.PutModel(G.TruckWheel, BaseDraw.Local(new double3(sx * 1.275, y, 0.85), RotX(-m.WheelAng * 0.25 / 0.85), One) * w, vp, frame);
        BaseDraw.PutModel(G.TruckBed, BaseDraw.Local(TruckBedHinge, RotX(m.BedTip), One) * w, vp, frame);
        // the load heaped in the body (user 11-17: "que se les vea llenos"), as full as it is; it rides the body as it tips
        if (m.LoadKg > 50)
        {
            double f = Math.Clamp(m.LoadKg / TruckCapKg, 0, 1);
            BaseDraw.PutModel(G.TruckLoad, BaseDraw.Local(TruckBedHinge, RotX(m.BedTip), new double3(1, 1, Math.Max(0.12, Math.Pow(f, 0.75)))) * w, vp, frame);
        }
        // the crane parked for the road (11-15: laid back it went through the body): boom 1 near upright behind the power module, boom 2 out
        // forward and down over it, the grab hanging clear in front of the nose
        doubleQuat qt = doubleQuat.Identity;
        BaseDraw.PutModel(G.TruckCraneTurret, BaseDraw.Local(TruckCrane, qt, One) * w, vp, frame);
        double3 p1 = TruckCrane + new double3(0, 0.25, 1.15).Transform(qt);
        doubleQuat q1 = doubleQuat.Concatenate(RotX(1.50), qt);
        BaseDraw.PutModel(G.TruckCraneBoom1, BaseDraw.Local(p1, q1, One) * w, vp, frame);
        double3 p2 = p1 + new double3(0, 3.2, 0).Transform(q1);
        doubleQuat q2 = doubleQuat.Concatenate(RotX(-0.60), qt);
        BaseDraw.PutModel(G.TruckCraneBoom2, BaseDraw.Local(p2, q2, One) * w, vp, frame);
        double3 p3 = p2 + new double3(0, 2.8, 0).Transform(q2);
        BaseDraw.PutModel(G.TruckGrab, BaseDraw.Local(p3, qt, One) * w, vp, frame);
        // the electric rams, barrel from one joint and rod from the other (they overlap: always joined, whatever the pose)
        Ram(TruckCrane + new double3(0, 0.36, 0.42).Transform(qt), p1 + new double3(0, 1.05, -0.26).Transform(q1), qt, w, vp, frame);
        Ram(p1 + new double3(0, 2.35, 0.26).Transform(q1), p2 + new double3(0, -0.42, 0.20).Transform(q2), qt, w, vp, frame);
    }

    /// <summary>A screw ram between two joints in the crane's plane (the turret's YZ): the barrel at a pointing to b, the rod at b pointing to a.</summary>
    private static void Ram(double3 a, double3 b, doubleQuat qt, double4x4 w, IViewport vp, int frame)
    {
        double3 d = (b - a).Transform(doubleQuat.Inverse(qt));
        double ang = Math.Atan2(d.Z, d.Y);
        BaseDraw.PutModel(G.TruckRamBarrel, BaseDraw.Local(a, doubleQuat.Concatenate(RotX(ang), qt), One) * w, vp, frame);
        BaseDraw.PutModel(G.TruckRamRod, BaseDraw.Local(b, doubleQuat.Concatenate(RotX(ang + Math.PI), qt), One) * w, vp, frame);
    }

    private static void Excavator(Machine m, double4x4 w, IViewport vp, int frame)
    {
        BaseDraw.PutModel(G.MineExcavator, BaseDraw.Local(double3.Zero, doubleQuat.Identity, One) * w, vp, frame);
        var ws = new double3(0.88, 0.88, 0.88);
        foreach (int sx in new[] { -1, 1 })
            foreach (int sy in new[] { -1, 1 })
                BaseDraw.PutModel(G.MineWheel, BaseDraw.Local(new double3(sx * 0.42, sy * 0.36, 0.22), RotX(-m.WheelAng * 0.25 / 0.22), ws) * w, vp, frame);
        // the arms: from the pivots at each end, out along +Y (front) and -Y (rear), turned up or down; the drums on their ends
        foreach (int sy in new[] { 1, -1 })
        {
            double ang = sy > 0 ? m.ArmF : m.ArmR;
            double3 pivot = new(0, sy * 0.30, 0.46);
            doubleQuat yaw = sy > 0 ? doubleQuat.Identity : RotZ(Math.PI);
            doubleQuat arm = doubleQuat.Concatenate(RotX(ang), yaw);
            BaseDraw.PutModel(G.MineArm, BaseDraw.Local(pivot, arm, One) * w, vp, frame);
            double3 drumAt = pivot + new double3(0, 0.56, 0).Transform(arm);
            double spin = sy > 0 ? m.DrumF : m.DrumR;
            BaseDraw.PutModel(G.MineDrum, BaseDraw.Local(drumAt, doubleQuat.Concatenate(RotX(spin), yaw), One) * w, vp, frame);
        }
    }

    // ------------------------------------------------------------------ the dug ground
    private static readonly Dictionary<int, double[]> CornerZ = new();

    private static void Dug(Area a, Celestial body, Camera cam, IViewport vp, int frame)
    {
        var site = new BaseWorld.Site { Origin = a.Origin, Fwd = a.Fwd };
        if (BaseDraw.FrameToEgo(cam, body, a.Origin, site.Rot) is not double4x4 w) return;
        // the ground's height (zone frame) at a cell corner, worked out the first time it is needed (a 1 km zone has 250 000 of them)
        if (!CornerZ.TryGetValue(a.Id, out double[]? z))
        {
            z = new double[(a.Nx + 1) * (a.Ny + 1)];
            Array.Fill(z, double.NaN);
            CornerZ[a.Id] = z;
        }
        double Z(int i, int j)
        {
            int k = j * (a.Nx + 1) + i;
            if (double.IsNaN(z[k])) z[k] = a.ToLocal(Ground(body, a.ToCcf(new double3(-a.Hx + i * CellM, -a.Hy + j * CellM, 0)))).Z;
            return z[k];
        }
        // only the cells within 120 m of the camera
        if (!double4x4.Invert(w, out double4x4 inv)) return;
        double3 cam0 = double3.Transform(double3.Zero, inv);
        const double R = 120;
        int i0 = Math.Max(0, (int)Math.Floor((cam0.X - R + a.Hx) / CellM)), i1 = Math.Min(a.Nx - 1, (int)Math.Floor((cam0.X + R + a.Hx) / CellM));
        int j0 = Math.Max(0, (int)Math.Floor((cam0.Y - R + a.Hy) / CellM)), j1 = Math.Min(a.Ny - 1, (int)Math.Floor((cam0.Y + R + a.Hy) / CellM));
        for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
            {
                if (a.Mined[j * a.Nx + i] < 0.004) continue;
                double z00 = Z(i, j), z10 = Z(i + 1, j), z01 = Z(i, j + 1), z11 = Z(i + 1, j + 1);
                // the patch on the cell's own slope (the plane through its corners), a centimetre over it
                double3 n = double3.Normalize(new double3(-((z10 + z11) - (z00 + z01)) / (2 * CellM), -((z01 + z11) - (z00 + z10)) / (2 * CellM), 1));
                double3 ax = double3.Cross(new double3(0, 0, 1), n);
                doubleQuat q = ax.LengthSquared() < 1e-10 ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(double3.Normalize(ax), Math.Acos(Math.Clamp(n.Z, -1, 1)));
                double3 c = a.CellLocal(i, j);
                c.Z = (z00 + z10 + z01 + z11) / 4 + 0.008;
                BaseDraw.PutModel(G.MineScrape, BaseDraw.Local(c, q, One) * w, vp, frame);
            }
    }

    public static void Forget(int areaId) => CornerZ.Remove(areaId);
}
