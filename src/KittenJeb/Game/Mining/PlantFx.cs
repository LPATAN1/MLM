using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;
using KSA.Rendering.Lighting;
using G = KittenJeb.Game.Base.BaseGeo;
using static KittenJeb.Game.Base.MiningWorld;
using static KittenJeb.Game.Base.MiningMachines;

namespace KittenJeb.Game.Base;

/// <summary>
/// The refinery, the printer and the machines at work (user 11-11 "full animaciones y partículas", 11-12 "que este currado"): the screen box shaking on
/// its springs, the magnet drum turning, clods riding the belt, regolith falling from the excavators' drums and thrown up as they dig, stones off the
/// oversize chute; the induction furnace's crucible tilting to pour its melt down the launder into the moulds, the electrolysis cells tapped into theirs,
/// the fresh ingots glowing as they cool, sparks off the pours; the printer's gantry and head tracing each layer while the build plate lowers and the part
/// grows on it, the molten drops (metal) or the laser (regolith) at the nozzle. Lights: the melt's glow, the status lamps, the beacons.
/// Everything runs off what the machines are really doing. Particles fly as on the Moon: no air, 1.62 m/s2, straight ballistic arcs.
/// </summary>
internal static partial class PlantFx
{
    private sealed class Grain { public string Body = ""; public double3 Ccf, Vel; public double FloorR, Age, Life = 4; public float Scale; public int Model = G.FxGrain; }

    private static readonly List<Grain> Grains = new();
    private const int MaxGrains = 600;
    private const double Gm = 1.62;
    private static readonly Random Rng = new(7);
    private static int _frame = -1;
    private static double _lastWall = double.NaN, _wallDt;
    private static double U(double a, double b) => a + (b - a) * Rng.NextDouble();
    private static readonly double3 One = new(1, 1, 1);
    private static doubleQuat Yaw(double a) => doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a);

    // ------------------------------------------------------------------ the particles: spawned and flown once a frame (not once a viewport)
    private static void Spawn(Celestial body, double3 at, double3 vel, double floorBelow, float scale = 1f, int model = -1, double life = 4)
    {
        if (Grains.Count >= MaxGrains) return;
        double r = at.Length();
        Grains.Add(new Grain { Body = body.Id, Ccf = at, Vel = vel, FloorR = r - floorBelow, Scale = scale, Model = model < 0 ? G.FxGrain : model, Life = life });
    }

    /// <summary>Welding sparks off a point of a site (the robot factory's arms): n of them this frame.</summary>
    internal static void Sparks(Celestial body, BaseWorld.Site s, double3 local, double n)
    {
        double3 at = s.ToCcf(local), up = s.Up;
        for (int k = Count(n, 1); k > 0; k--)
            Spawn(body, at, up * U(-0.2, 1.0) + s.Right * U(-0.8, 0.8) + s.Fwd * U(-0.8, 0.8), Math.Max(0.1, local.Z - 0.05), (float)U(0.25, 0.6), G.FxGlow, U(0.3, 0.9));
    }

    /// <summary>n per second of emission over dt, as a whole number this frame (the rest carried by chance).</summary>
    private static int Count(double perSecond, double dt) { double n = perSecond * dt; int k = (int)n; if (Rng.NextDouble() < n - k) k++; return k; }

    private static void Step(double dt)
    {
        for (int i = Grains.Count - 1; i >= 0; i--)
        {
            Grain g = Grains[i];
            double3 up = double3.Normalize(g.Ccf);
            g.Vel -= up * (Gm * dt);
            g.Ccf += g.Vel * dt;
            g.Age += dt;
            if (g.Ccf.Length() < g.FloorR || g.Age > g.Life) Grains.RemoveAt(i);
        }
    }

    /// <summary>A module of the site is up (its element done or its stage passed).</summary>
    public static bool Built(BaseWorld.Site s, int model)
    {
        for (int si = 0; si < s.Bp.Stages.Count; si++)
            for (int i = 0; i < s.Bp.Stages[si].Elements.Count; i++)
                if (s.Bp.Stages[si].Elements[i].Model == model) return si < s.Stage || s.Elements[si][i].Done;
        return false;
    }

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    // the furnace: its crucible's tilt (rad, negative: toward the launder at -X) through the pour act (up 20 %, held, back 15 %)
    public static readonly double3 Pivot = new(-0.05, 0, 1.00);         // the trunnions' axis, furnace frame
    public static readonly double3 LaunderEnd = new(-0.70, 0, 0.86);    // where the melt leaves the launder over the moulds
    public static double Tilt(Plant p)
    {
        if (p.Furnace != 3 || p.ActOf("pour") is not Act a || a.By == null) return 0;
        double t = a.T;
        return -1.25 * (t < 0.2 ? Smooth(t / 0.2) : t < 0.85 ? 1 : 1 - Smooth((t - 0.85) / 0.15));
    }
    private static bool Pouring(Plant p) => p.Furnace == 3 && p.ActOf("pour") is { By: not null } a && a.T > 0.18 && a.T < 0.86;
    private static bool Tapping(Plant p) => p.ActOf("tap") is { By: not null } a && a.T > 0.15 && a.T < 0.85;
    private static double3 FurnaceL(double x, double y, double z) => new(PlantLayout.Furnace.X + x, PlantLayout.Furnace.Y + y, z);
    private static double3 CellL(double x, double y, double z) => new(PlantLayout.Cell.X + x, PlantLayout.Cell.Y + y, z);
    private static double3 CellSpout => CellL(-0.43, 0.30, 0.97);

    /// <summary>The emitters: from the machines and from each running refinery and printer.</summary>
    private static void Emit(double dt)
    {
        EmitHaul(dt); EmitDrills(dt);
        EmitT2(dt);
        foreach (Machine m in All)
        {
            if (m.Kind != "excavator" || BodyOf(m) is not Celestial body) continue;
            double3 up = double3.Normalize(m.Pos);
            double3 fwd = m.Fwd, right = double3.Normalize(double3.Cross(fwd, up));
            if (m.State == "dig" && m.Speed > 0.02)
            {
                // the drums throw the regolith up as they cut: front forward, rear backward
                foreach (int sy in new[] { 1, -1 })
                {
                    double3 drum = m.Pos + fwd * (sy * 0.80) + up * 0.05;
                    for (int k = Count(26, dt); k > 0; k--)
                        Spawn(body, drum + right * U(-0.4, 0.4), up * U(0.5, 1.3) + fwd * (sy * U(0.1, 0.6)) + right * U(-0.25, 0.25), 0.05, (float)U(0.5, 1.0));
                }
            }
            if (m.State == "dump" && m.ArmF > 0.9 && m.T > 1.5 && m.T < 12)
            {
                // emptied over the hopper: a stream off the reversed front drum
                double3 drum = m.Pos + fwd * 0.55 + up * 0.97;
                for (int k = Count(70, dt); k > 0; k--)
                    Spawn(body, drum + right * U(-0.35, 0.35) + fwd * U(0, 0.1), fwd * U(0.05, 0.35) + up * U(-0.3, 0.1) + right * U(-0.1, 0.1), 0.45, (float)U(0.6, 1.2));
            }
        }
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (BaseWorld.BodyOf(s) is not Celestial body) continue;
            double3 up = s.Up;
            if (s.Bp.Id == "plant" && PlantOf(s) is Plant p)
            {
                double3 L(double2 at, double x, double y, double z) => s.ToCcf(new double3(at.X + x, at.Y + y, z));
                if (p.ScreenRate > 0.5)
                {
                    // the hopper's feeder onto the belt's tail; stones off the oversize chute to the pile; the cuts into the separator's bins
                    for (int k = Count(10, dt); k > 0; k--) Spawn(body, L(PlantLayout.Hopper, 0.86 + U(-0.05, 0.05), U(-0.15, 0.15), 0.34), s.Right * U(0.15, 0.4) + up * U(-0.1, 0.05), 0.05, (float)U(0.6, 1.0));
                    for (int k = Count(5, dt); k > 0; k--) Spawn(body, L(PlantLayout.Sieve, 0.70 + U(-0.12, 0.12), -1.12, 0.66), -s.Fwd * U(0.3, 0.6) + up * U(-0.2, 0.1), 0.64, (float)U(1.0, 1.8));
                    foreach (int sx in new[] { -1, 1 })
                        for (int k = Count(6, dt); k > 0; k--) Spawn(body, L(PlantLayout.MagSep, sx * 0.30 + U(-0.08, 0.08), -0.76, 0.30), -s.Fwd * U(0.1, 0.3) + up * U(-0.2, 0), 0.14, (float)U(0.4, 0.7));
                }
                // the pours: sparks and droplets bouncing off the mould where the stream lands
                if (Pouring(p))
                {
                    double3 hit = s.ToCcf(MouldHit(p, true));
                    for (int k = Count(55, dt); k > 0; k--)
                        Spawn(body, hit + up * 0.02, up * U(0.6, 1.8) + s.Right * U(-0.7, 0.7) + s.Fwd * U(-0.7, 0.7), 0.62, (float)U(0.5, 1.1), G.FxGlow, U(0.5, 1.1));
                }
                if (Tapping(p))
                {
                    double3 hit = s.ToCcf(MouldHit(p, false));
                    for (int k = Count(30, dt); k > 0; k--)
                        Spawn(body, hit + up * 0.02, up * U(0.4, 1.3) + s.Right * U(-0.5, 0.5) + s.Fwd * U(-0.5, 0.5), 0.44, (float)U(0.4, 0.9), G.FxGlow, U(0.4, 0.9));
                }
            }
            else if (s.Bp.Id == "printer" && PrinterOf(s) is Printer pr && pr.Phase == 2 && pr.Current is Recipe r && pr.Supply > 0.05)
            {
                // spatter off the nozzle: molten metal drops (metal) or glowing grains off the laser's melt pool (regolith)
                double3 tip = s.ToCcf(HeadAt(pr, KsaBridge.Now));
                for (int k = Count(r.Sinter ? 14 : 22, dt); k > 0; k--)
                    Spawn(body, tip, up * U(0.2, 0.9) + s.Right * U(-0.4, 0.4) + s.Fwd * U(-0.4, 0.4), PrinterLayout.PlateZ - PlateZ(pr) + 0.05, (float)U(0.3, 0.6), G.FxGlow, U(0.3, 0.7));
            }
        }
    }

    // ------------------------------------------------------------------ drawing (BaseDraw's pass, every viewport)
    public static void Draw(Camera cam, IViewport vp, int frame)
    {
        if (frame != _frame)
        {
            _frame = frame;
            double wall = Environment.TickCount64 / 1000.0;
            double dt = double.IsNaN(_lastWall) ? 0 : Math.Clamp(wall - _lastWall, 0, 0.1);
            _lastWall = wall;
            _wallDt = dt;
            // at a high warp the machines run on, but their particles would be a blur: they stop (and the ones in the air drop)
            if (Universe.GetSimulationSpeed() > 10.5) Grains.Clear();
            else { Emit(dt); Step(dt); }
        }
        double t = KsaBridge.Now;
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (s.Bp.Id is not ("plant" or "printer" or "refinery_t2" or "nuke_t4" or "fuel_plant") || BaseWorld.BodyOf(s) is not Celestial body) continue;
            if (BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            if (new double3(w.M41, w.M42, w.M43).Length() > 3000) continue;
            if (Nuclear.Of(s) is Reactor rx) { NukeDraw(s, rx, w, vp, frame, _wallDt); continue; }
            if (Nuclear.FuelOf(s) is FuelPlant fx) { FuelDraw(s, fx, w, vp, frame); continue; }
            if (T2Of(s) is RefineryT2 t2) { T2Draw(s, t2, t, w, vp, frame); continue; }
            if (PlantOf(s) is Plant p) Plant(s, p, t, w, vp, frame);
            else if (PrinterOf(s) is Printer pr) PrinterDraw(s, pr, t, w, vp, frame);
        }
        LabFx.Draw(cam, vp, frame);
        FarmFx.Draw(cam, vp, frame);
        foreach (Grain g in Grains)
        {
            if (Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet(g.Body, out Astronomical? a) || a is not Celestial b) continue;
            if (BaseDraw.FrameToEgo(cam, b, g.Ccf, doubleQuat.Identity) is not double4x4 gw) continue;
            float sc = g.Model == G.FxGlow ? g.Scale * (float)Math.Max(0.2, 1 - g.Age / g.Life) : g.Scale;
            BaseDraw.PutModel(g.Model, BaseDraw.Local(double3.Zero, doubleQuat.CreateFromAxisAngle(new double3(0.3, 0.8, 0.5), g.Age * 7), new double3(sc, sc, sc)) * gw, vp, frame);
        }
    }

    /// <summary>What a machine's stations hold, where they hold it (fresh ingots glowing until they cool).</summary>
    internal static void Held(Works wk, double t, double4x4 w, IViewport vp, int frame)
    {
        for (int k = 0; k < wk.St.Length; k++)
        {
            Station st = wk.St[k];
            if (st.Hidden) continue;
            for (int i = 0; i < wk.Held[k].Count && i < st.Places.Length; i++)
            {
                Item it = wk.Held[k][i];
                double3 at = st.Places[i];
                doubleQuat r = Yaw(st.Yaw);
                BaseDraw.PutModel(BaseCatalog.Of(it).Model, BaseDraw.Local(at, r, One) * w, vp, frame);
                if (Works.IsIngot(it) && t - wk.HeldAt[k][i] < Works.CoolS * 0.7)
                    BaseDraw.PutModel(G.FxIngotHot, BaseDraw.Local(at, r, IngotScale(it) * 1.004) * w, vp, frame);
            }
        }
    }

    /// <summary>The hot-ingot shell is modelled at the iron ingot's size: scaled to each metal's ingot.</summary>
    private static double3 IngotScale(Item it) => it switch
    {
        Item.IngotAl or Item.IngotCu => new double3(1.17, 1.36, 1.18),
        Item.IngotTi => new double3(0.89, 0.91, 0.94),
        Item.IngotSi => new double3(0.94, 1.09, 1.06),
        _ => One,
    };

    /// <summary>Where the stream lands: the mould being filled (local, site frame).</summary>
    private static double3 MouldHit(Plant p, bool furnace)
    {
        int k = furnace ? RefineryStations.FurnaceMoulds : RefineryStations.CellMoulds;
        Station st = p.St[k];
        int i = Math.Min(p.Held[k].Count, st.Cap - 1);
        if (furnace && p.ActOf("pour") is Act a)
        {
            // the moulds filled one after the other through the pour
            int n = Math.Max(1, Math.Min(st.Cap - p.Held[k].Count, (int)Math.Floor((p.MeltKg + p.HeelKg) / FeIngotKg)));
            i = Math.Clamp(p.Held[k].Count + Math.Min(n - 1, (int)((a.T - 0.18) / 0.68 * n)), 0, st.Cap - 1);
        }
        return st.Places[i] + new double3(0, 0, 0.06);
    }

    private static void Plant(BaseWorld.Site s, Plant p, double t, double4x4 w, IViewport vp, int frame)
    {
        bool ben = StageBuilt(s, "Beneficiation"), rec = StageBuilt(s, "Receiving");
        Held(p, t, w, vp, frame);
        // the screen box on its springs: at rest, or shaking at ~16 Hz, 3 mm (the frame stays still)
        if (ben)
        {
            bool run = p.ScreenRate > 0.5;
            double3 shake = run ? new double3(0.003 * Math.Sin(t * 2 * Math.PI * 16), 0, 0.002 * Math.Sin(t * 2 * Math.PI * 16 + 1.2)) : double3.Zero;
            BaseDraw.PutModel(G.PlantSieveBox, BaseDraw.Local(new double3(PlantLayout.Sieve.X, PlantLayout.Sieve.Y, 0) + shake, doubleQuat.Identity, One) * w, vp, frame);
            // the magnet drum behind its window
            double ang = run ? t * 2.2 : 0;
            BaseDraw.PutModel(G.PlantMagsepDrum, BaseDraw.Local(new double3(PlantLayout.MagSep.X + 0.20, PlantLayout.MagSep.Y + 0.404, 0.56),
                doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), ang % (2 * Math.PI)), One) * w, vp, frame);
        }
        // clods riding the belt (0.5 m/s) while the screen takes feed
        if (rec && p.ScreenRate > 0.5)
        {
            const double Lb = 3.2, z0 = 0.30, z1 = 1.62;
            for (int k = 0; k < 9; k++)
            {
                double x = (t * 0.5 + k * 0.36) % Lb;
                double z = z0 + x / Lb * (z1 - z0) + 0.05;
                double y = 0.06 * Math.Sin(k * 2.7);
                BaseDraw.PutModel(G.FxGrain, BaseDraw.Local(new double3(PlantLayout.Conveyor.X + x, PlantLayout.Conveyor.Y + y, z), doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), k * 1.3), new double3(2.2, 2.2, 1.6)) * w, vp, frame);
            }
        }
        // the induction furnace: its crucible on its trunnions (tilting through a pour), the melt in it, the stream down the launder into a mould
        if (Built(s, G.PlantFurnace))
        {
            double tilt = Tilt(p);
            doubleQuat rq = doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), tilt);
            double3 pivot = FurnaceL(Pivot.X, Pivot.Y, Pivot.Z);
            BaseDraw.PutModel(G.PlantFurnacePot, BaseDraw.Local(pivot, rq, One) * w, vp, frame);
            double fill = p.Furnace == 2 ? Math.Clamp(p.FurnaceRate, 0.15, 1) : p.Furnace == 3 ? 1 : p.HeelKg > 1 ? 0.12 : 0;
            if (fill > 0)
            {
                // the melt's surface: level in the world, so it stays flat as the crucible tips (down as it empties)
                double pour = p.Furnace == 3 && p.ActOf("pour") is Act a ? Math.Clamp((a.T - 0.18) / 0.68, 0, 1) : 0;
                double level = -0.40 + 0.55 * fill * (1 - 0.85 * pour);
                double3 c = double3.Transform(new double3(0.40, 0, level), rq);
                double rr = 1 - 0.25 * Math.Abs(tilt);
                BaseDraw.PutModel(G.FxPool, BaseDraw.Local(pivot + c, doubleQuat.Identity, new double3(rr, rr, 1)) * w, vp, frame);
            }
            if (Pouring(p))
            {
                // down the launder, then a falling stream into the mould being filled
                double3 a0 = FurnaceL(LaunderEnd.X, LaunderEnd.Y, LaunderEnd.Z), a1 = MouldHit(p, true);
                Stream(a0, a1, 0.022, w, vp, frame);
                Stream(FurnaceL(-0.30, 0, 1.05), a0 + new double3(0, 0, 0.03), 0.03, w, vp, frame);
            }
        }
        // the cells: tapped into a mould (a siphon stream)
        if (Built(s, G.PlantCell) && Tapping(p)) Stream(CellSpout, MouldHit(p, false), 0.016, w, vp, frame);
    }

    /// <summary>A stream of molten metal from a to b (local): FxMelt is 1 m long down -Z, radius 1 (scaled).</summary>
    internal static void Stream(double3 a, double3 b, double r, double4x4 w, IViewport vp, int frame)
    {
        double3 d = b - a;
        double L = d.Length();
        if (L < 0.01) return;
        double3 dn = d / L;
        double3 down = new(0, 0, -1);
        double3 ax = double3.Cross(down, dn);
        double s = ax.Length();
        doubleQuat q = s < 1e-6 ? (double3.Dot(down, dn) > 0 ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.PI))
                                : doubleQuat.CreateFromAxisAngle(ax / s, Math.Atan2(s, double3.Dot(down, dn)));
        double wob = 1 + 0.12 * Math.Sin(Environment.TickCount64 / 1000.0 * 23);
        BaseDraw.PutModel(G.FxMelt, BaseDraw.Local(a, q, new double3(r * wob, r * wob, L)) * w, vp, frame);
    }

    // ------------------------------------------------------------------ the printer
    private static (double hx, double hy, double h, double z0) Shape(Item it) => it switch
    {
        Item.Beam => (0.06, 0.80, 0.13, 0),
        Item.Plate => (0.45, 0.74, 0.30, 0),
        Item.Cable => (0.18, 0.22, 0.44, 0.22),
        Item.Battery => (0.31, 0.21, 0.40, 0),
        Item.Footing => (0.25, 0.25, 0.33, 0),
        Item.PadTiles => (0.60, 0.45, 0.34, 0),
        Item.PvModule => (1.05, 0.04, 1.05, 0.525),           // printed standing (the model's origin at its middle)
        Item.BatteryT2 => (0.53, 0.31, 0.55, 0),
        Item.BatteryT3 => (0.65, 0.68, 1.31, 0),
        Item.PipeSection => (0.12, 1.95, 0.24, 0.12),
        Item.Refractory => (0.50, 0.40, 0.48, 0),
        Item.AnodeSet => (0.50, 0.30, 0.88, 0),
        Item.PvCassette => (1.10, 0.40, 1.15, 0),
        Item.MarsModule or Item.FarmModule or Item.MarsSqd => (0.38, 0.53, 0.82, 0),      // at half its size, as the kits
        _ => (0.30, 0.28, 0.36, 0),
    };

    /// <summary>The build plate's top (local z): it lowers by the part's height through the print, so the layer being printed stays at the nozzle.</summary>
    public static double PlateZ(Printer pr)
    {
        if (pr.Current is not Recipe r) return PrinterLayout.PlateZ;
        double h = Shape(r.Out).h;
        return pr.Phase == 2 ? PrinterLayout.PlateZ - h * pr.Progress : pr.Phase == 3 ? PrinterLayout.PlateZ - h : PrinterLayout.PlateZ;
    }

    /// <summary>The nozzle (local): tracing the layer, a serpentine over the part's footprint (fast along X, stepping along Y); parked otherwise.</summary>
    public static double3 HeadAt(Printer pr, double t)
    {
        double2 b = PrinterLayout.Bed;
        if (pr.Phase != 2 || pr.Current is not Recipe r) return new double3(b.X - 1.2, b.Y + 0.9, PrinterLayout.PlateZ + 0.30);
        var (hx, hy, _, _) = Shape(r.Out);
        double x = hx * Math.Sin(t * 2.6);
        double y = hy * (2 * Math.Abs((t * 0.11) % 2 - 1) - 1);
        return new double3(b.X + x, b.Y + y, PrinterLayout.PlateZ + 0.02);
    }

    private static void PrinterDraw(BaseWorld.Site s, Printer pr, double t, double4x4 w, IViewport vp, int frame)
    {
        Held(pr, t, w, vp, frame);
        if (!Built(s, G.PrinterFrame)) return;
        double2 b = PrinterLayout.Bed;
        double pz = PlateZ(pr);
        BaseDraw.PutModel(G.PrinterPlate, BaseDraw.Local(new double3(b.X, b.Y, pz), doubleQuat.Identity, One) * w, vp, frame);
        double3 head = HeadAt(pr, t);
        // the gantry rides its rails along Y; the head runs along the bridge in X; the nozzle at the layer
        BaseDraw.PutModel(G.PrinterGantry, BaseDraw.Local(new double3(b.X, head.Y, 0), doubleQuat.Identity, One) * w, vp, frame);
        BaseDraw.PutModel(G.PrinterHead, BaseDraw.Local(head, doubleQuat.Identity, One) * w, vp, frame);
        // the part: growing on the plate (printing), whole (waiting to be lifted off)
        if (pr.Current is Recipe r && pr.Phase >= 2)
        {
            var (_, _, _, z0) = Shape(r.Out);
            double f = pr.Phase == 2 ? Math.Max(0.02, pr.Progress) : pr.Held[Printer.Plate].Count > 0 ? 1 : 0;
            double k = r.Out is Item.KitInterior or Item.KitSolar ? 0.7 : BaseCatalog.Crated(r.Out) ? 0.5 : 1;
            if (f > 0)
            {
                BaseDraw.PutModel(BaseCatalog.Of(r.Out).Model, BaseDraw.Local(new double3(b.X, b.Y, pz + z0 * f * k), doubleQuat.Identity, new double3(k, k, k * f)) * w, vp, frame);
                if (pr.Phase == 2 && pr.Supply > 0.05)
                {
                    // the fresh layer glowing at the nozzle, and the falling drops (metal) / the laser (regolith)
                    BaseDraw.PutModel(G.FxGlow, BaseDraw.Local(head + new double3(0, 0, -0.01), doubleQuat.Identity, new double3(1.4, 1.4, 0.6)) * w, vp, frame);
                    if (r.Sinter) Stream(head + new double3(0, 0, 0.22), head, 0.004, w, vp, frame);
                    else
                        for (int i = 0; i < 3; i++)
                        {
                            double ph = (t * 9 + i / 3.0) % 1;
                            BaseDraw.PutModel(G.FxGlow, BaseDraw.Local(head + new double3(0, 0, 0.12 * (1 - ph)), doubleQuat.Identity, new double3(0.45, 0.45, 0.45)) * w, vp, frame);
                        }
                }
            }
        }
    }

    // ------------------------------------------------------------------ lights (BaseDraw's light pass)
    private static readonly float3 Orange = new(1.0f, 0.45f, 0.12f), Melt = new(1.0f, 0.62f, 0.25f), Green = new(0.3f, 1.0f, 0.4f), Amber = new(1.0f, 0.65f, 0.1f),
        Cyan = new(0.4f, 0.85f, 1.0f), Red = new(1.0f, 0.15f, 0.1f), Hot = new(1.0f, 0.35f, 0.08f), Spark = new(1.0f, 0.85f, 0.6f);

    public static void Lights(Camera cam, IViewport vp)
    {
        try { FarmFx.Lights(cam, vp); } catch (Exception ex) { KittenJeb.Util.Log.Debug($"farm lights: {ex.Message}"); }
        try { LabFx.Lights(cam, vp); } catch (Exception ex) { KittenJeb.Util.Log.Debug($"lab lights: {ex.Message}"); }
        double t = KsaBridge.Now, wall = Environment.TickCount64 / 1000.0;
        void L(double4x4 w, double3 local, float range, float power, float3 col)
        {
            double3 ego = double3.Transform(local, w);
            Program.LightSystem.CreateLightInstance(Light.CreatePointLight(ego, range, col, power, ELightFlags.CastsShadows | ELightFlags.SoftShadows), vp);
        }
        float Flick(double a, double b) => (float)(0.85 + 0.15 * Math.Sin(wall * a) * Math.Sin(wall * b));
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (BaseWorld.BodyOf(s) is not Celestial body || BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            if (new double3(w.M41, w.M42, w.M43).Length() > (s.Bp.Id is "refinery_t2" or "nuke_t4" or "fuel_plant" ? 140 : 80)) continue;
            if (Nuclear.Of(s) is Reactor rl) { NukeLights(s, rl, w, vp, wall); continue; }
            if (Nuclear.FuelOf(s) is FuelPlant fl) { FuelLights(s, fl, w, vp, wall); continue; }
            if (s.Bp.Id == "plant" && PlantOf(s) is Plant p)
            {
                bool powered = p.Supply > 0.05 && BasePower.JunctionUp(s);
                // the reactor's status lamp: green blinking while it reduces, red blinking without power
                if (StageBuilt(s, "Reduction"))
                {
                    bool on = (wall % 1.0) < 0.5;
                    if (p.ReactorRate > 0.05 && on) L(w, new double3(PlantLayout.Reactor.X, PlantLayout.Reactor.Y + 0.65, 1.50), 1.6f, 0.7f, Green);
                    else if (!powered && on) L(w, new double3(PlantLayout.Reactor.X, PlantLayout.Reactor.Y + 0.65, 1.50), 1.6f, 0.7f, Red);
                    if (p.ElectroRate > 0.01) L(w, new double3(PlantLayout.Electro.X + 0.72, PlantLayout.Electro.Y + 0.65, 1.30), 1.4f, 0.6f, Cyan);
                }
                // the furnace: the melt's glow up from the open crucible; the pour lights the moulds; fresh ingots glowing as they cool
                if (Built(s, G.PlantFurnace))
                {
                    if (p.Furnace == 2) L(w, FurnaceL(0.35, 0, 1.55), 3.5f, 2.2f * Flick(11, 4.3) * (float)Math.Clamp(p.FurnaceRate, 0.3, 1), Melt);
                    if (Pouring(p)) { L(w, MouldHit(p, true) + new double3(0, 0, 0.3), 4.5f, 3.4f * Flick(17, 5.1), Melt); L(w, FurnaceL(-0.2, 0, 1.3), 3f, 1.8f, Melt); }
                    double hotF = p.HeldAt[RefineryStations.FurnaceMoulds].Select(x => 1 - (t - x) / Works.CoolS).DefaultIfEmpty(0).Max();
                    if (hotF > 0) L(w, FurnaceL(-0.85, 0, 0.95), 2.2f, (float)(1.6 * hotF), Hot);
                    // the console: amber while the furnace waits for its operator
                    if (p.Acts.Any(a => a.Key is "charge" or "pour" && a.By == null) && (wall % 1.2) < 0.6) L(w, FurnaceL(-0.20, -0.80, 1.25), 1.2f, 0.6f, Amber);
                }
                if (Built(s, G.PlantCell))
                {
                    if (p.CellRate > 0.01) L(w, CellL(0, -0.15, 1.30), 2.2f, 0.9f * Flick(7, 3.1), Hot);
                    if (Tapping(p)) L(w, MouldHit(p, false) + new double3(0, 0, 0.3), 3.2f, 2.4f * Flick(19, 6.3), Melt);
                    double hotC = p.HeldAt[RefineryStations.CellMoulds].Select(x => 1 - (t - x) / Works.CoolS).DefaultIfEmpty(0).Max();
                    if (hotC > 0) L(w, CellL(-0.43, 0.62, 0.80), 2.0f, (float)(1.3 * hotC), Hot);
                    if (p.ActOf("tap") is { By: null } && (wall % 1.2) < 0.6) L(w, CellL(1.30, -0.35, 1.25), 1.2f, 0.6f, Amber);
                }
                // the hopper's beacon while a machine empties into it
                if (All.Any(m => m.State == "dump" && m.PlantId == s.Id))
                    L(w, new double3(PlantLayout.Hopper.X + 1.2, PlantLayout.Hopper.Y - 1.2, 1.35), 4f, (float)(1.5 + 1.5 * Math.Max(0, Math.Sin(wall * 8))), Amber);
                if (All.Any(m => m.Charging && m.PlantId == s.Id))
                    L(w, new double3(PlantLayout.Charge.X + 1.25, PlantLayout.Charge.Y + 1.20, 1.0), 3f, (float)(1.0 + 0.6 * Math.Sin(wall * 3)), Green);
            }
            else if (s.Bp.Id == "printer" && PrinterOf(s) is Printer pr && s.Complete)
            {
                bool powered = pr.Supply > 0.05 && BasePower.JunctionUp(s);
                double2 b = PrinterLayout.Bed;
                // the nozzle: molten drops (white-orange) or the laser's melt pool (orange-red)
                if (pr.Phase == 2 && powered && pr.Current is Recipe r)
                    L(w, HeadAt(pr, t) + new double3(0, 0, 0.08), 2.6f, (r.Sinter ? 1.6f : 2.2f) * Flick(29, 7.7), r.Sinter ? Orange : Spark);
                // the crucible's glow once loaded (the metal held molten)
                if (pr.Held[Printer.Crucible].Count > 0 && powered)
                    L(w, new double3(PrinterLayout.Crucible.X, PrinterLayout.Crucible.Y, 1.45), 1.8f, 0.9f * Flick(9, 2.3), Melt);
                // the status tower on the frame's corner: green printing, amber waiting (crew, materials, the part to lift off), red no power
                float3 col = !powered ? Red : pr.Phase == 2 ? Green : Amber;
                bool blink = !powered || pr.Phase != 2;
                if (!blink || (wall % 1.0) < 0.55) L(w, new double3(b.X + 2.25, b.Y - 1.65, 2.35), 1.8f, 0.8f, col);
            }
            else if (T2Of(s) is RefineryT2 t2) T2Lights(s, t2, w, vp, wall, t);
            else if (s.Bp.Id == "charger" && s.Complete)
            {
                bool busy = All.Any(m => m.Charging && m.PlantId == s.Id);
                bool powered = SupplyOf(s) > 0.05;
                if (busy) L(w, new double3(1.25, 1.20, 1.0), 3f, (float)(1.0 + 0.6 * Math.Sin(wall * 3)), powered ? Green : Red);
                else if (!powered && (wall % 1.4) < 0.4) L(w, new double3(1.25, 1.20, 1.0), 1.8f, 0.5f, Red);
            }
        }
    }
}
