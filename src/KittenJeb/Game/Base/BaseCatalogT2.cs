using System;
using System.Collections.Generic;
using Brutal.Numerics;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.RefineryT2Layout;

namespace KittenJeb.Game.Base;

/// <summary>The T2 industry's blueprints (user 11-17, docs/INDUSTRY_T2.md): the MRE refinery T2, the T1 spherical tank, the T3 solar tower.
/// Models: tools/hls/blender/industry_props.py, tank_props.py, solar3_props.py (the same numbers).</summary>
internal static partial class BaseCatalog
{
    private static ElementDef T2E(string name, int model, double2 at, Item needs, Tool tool, Work work, double secs, double2 spot, double hx = 0, double hy = 0, int order = 0, double yaw = 0) =>
        new() { Name = name, Model = model, At = new double3(at.X, at.Y, 0), Rot = Yaw(yaw), Needs = needs, Tool = tool, Work = work, Seconds = secs, Spot = new double3(spot.X, spot.Y, 0.05), Order = order, Foot = new double2(hx, hy) };

    private static double2 D(double2 a, double x, double y) => new(a.X + x, a.Y + y);

    // ------------------------------------------------------------------ the MRE refinery T2
    /// <summary>The MRE refinery T2 (user 11-17: "refinería T2 industrial, súper realista y funcional, animaciones, 4 Optimus"): molten regolith
    /// electrolysis on an industrial scale, ~2.5 t of oxygen an hour at its full ~27 MW (a field of T3 towers), liquefied and sent down its pipe
    /// port; its metal (Fe, Si, Al, Ti) refined in the lunar vacuum and cast; its slag cooled in its pit (feedstock for sintering). Four Optimus run
    /// it: logistics, control, the metal (taps, pours) and the slag and anodes. Built in seven stages after the survey and the ground.</summary>
    private static Blueprint RefineryT2Bp()
    {
        var b = new Blueprint
        {
            Id = "refinery_t2", Name = "Refinery T2 (MRE, industrial, ~2.5 t O2/h)", Consumer = true, FlexPart = true,
            Info = "Molten regolith electrolysis on an industrial scale: four cells kept molten by their own current split the regolith into oxygen and metal. The oxygen is liquefied and sent down its pipe port (hook it to the spherical tanks); the metal (Fe, Si, Al, Ti) is refined in the vacuum and cast; the slag is tapped into its pit. ~2.5 t of oxygen an hour at full power (~27 MW: its cells take only spare power). Four Optimus run it.",
            PadCentre = new double2(0, 0), PadHalf = new double2(L.PadHx, L.PadHy),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        // foundations: the cells' plinths, the towers' footings, the heavy equipment's
        var f = new StageDef { Name = "Foundations", Info = "sintered footings under the cells, the towers and the heavy equipment" };
        foreach (double cx in L.CellsX)
            foreach (int sx in new[] { -1, 1 })
                f.Elements.Add(T2E("cell footing", -1, new double2(cx + sx * 1.0, L.CellY), Item.Footing, Tool.None, Work.Place, 8, new double2(cx + sx * 1.0, L.CellY + L.CellHy + 1.0)));
        foreach (double2 at in new[] { L.Elev, L.Pre, L.Cooler, L.Cold, L.Refiner, L.Comp })
            f.Elements.Add(T2E("footing", -1, at, Item.Footing, Tool.None, Work.Place, 8, D(at, 0, -2.6)));
        b.Stages.Add(f);
        // receiving: the truck dump, the apron feeder, the bucket elevator, the cyclone preheater, the feed gallery, the junction
        var r = new StageDef { Name = "Receiving", Info = "the truck dump bunker and its grizzly, the apron feeder, the bucket elevator, the cyclone preheater tower, the overhead feed gallery" };
        r.Elements.Add(T2E("dump bunker", G.Rt2Dump, L.Dump, Item.PadTiles, Tool.None, Work.Place, 20, D(L.Dump, 0, 4.0), 3.7, 3.2));
        r.Elements.Add(T2E("bunker walls", -1, L.Dump, Item.PadTiles, Tool.None, Work.Place, 20, D(L.Dump, 1.5, 4.0), 0, 0, 1));
        r.Elements.Add(T2E("grizzly", -1, L.Dump, Item.Beam, Tool.Welder, Work.Weld, 18, D(L.Dump, -1.5, 4.0), 0, 0, 2));
        r.Elements.Add(T2E("apron feeder", G.Rt2Feeder, L.Feeder, Item.Beam, Tool.Driver, Work.Bolt, 16, D(L.Feeder, 0, 2.0), 1.6, 0.9));
        r.Elements.Add(T2E("bucket elevator", G.Rt2Elevator, L.Elev, Item.Plate, Tool.Welder, Work.Weld, 26, D(L.Elev, 0.3, 2.2), 0.85, 1.05));
        r.Elements.Add(T2E("elevator casing", -1, L.Elev, Item.Plate, Tool.Welder, Work.Weld, 20, D(L.Elev, -0.3, 2.2), 0, 0, 1));
        r.Elements.Add(T2E("preheater tower", G.Rt2Preheat, L.Pre, Item.Beam, Tool.Driver, Work.Bolt, 30, D(L.Pre, 0, 3.2), 2.35, 2.35));
        for (int k = 0; k < 3; k++)
            r.Elements.Add(T2E("cyclone", -1, L.Pre, Item.Plate, Tool.Welder, Work.Weld, 18, D(L.Pre, -1.4 + k * 1.4, 3.2), 0, 0, 1));
        r.Elements.Add(T2E("feed gallery", G.Rt2Feedscrew, new double2(0.8, L.CellY), Item.Beam, Tool.Driver, Work.Bolt, 24, new double2(0.8, L.CellY + 3.3)));
        r.Elements.Add(T2E("junction", G.Junction, L.Junction, Item.None, Tool.Driver, Work.Bolt, 6, D(L.Junction, 0.6, -0.6), 0, 0, 3));
        b.Stages.Add(r);
        // the cells: refractory lining, shell, anodes; the busbars and rectifiers
        var c = new StageDef { Name = "Cells", Info = "four MRE cells (refractory lining, steel shell, the inert anodes), the aluminium busbars, the rectifier-transformers" };
        for (int k = 0; k < L.CellsX.Length; k++)
        {
            double cx = L.CellsX[k];
            var sp = new double2(cx - 1.0, L.CellY + L.CellHy + 1.1);
            c.Elements.Add(T2E("cell lining", -1, new double2(cx, L.CellY), Item.Refractory, Tool.None, Work.Place, 14, sp));
            c.Elements.Add(T2E("cell lining", -1, new double2(cx, L.CellY), Item.Refractory, Tool.None, Work.Place, 14, sp + new double2(1.6, 0)));
            c.Elements.Add(T2E("cell shell", G.Rt2Cell, new double2(cx, L.CellY), Item.Plate, Tool.Welder, Work.Weld, 26, sp + new double2(0.8, 0), L.CellHx + 0.2, L.CellHy + 0.25, 1));
            c.Elements.Add(T2E("anode set", -1, new double2(cx, L.CellY), Item.AnodeSet, Tool.Driver, Work.Bolt, 18, sp + new double2(2.0, 0), 0, 0, 2));
        }
        c.Elements.Add(T2E("busbar trunk", G.Rt2Busbar, new double2(0, L.BusY), Item.Cable, Tool.Driver, Work.Bolt, 20, new double2(-12.0, L.BusY - 1.4), 0, 0, 3));
        c.Elements.Add(T2E("busbars", -1, new double2(0, L.BusY), Item.Cable, Tool.Driver, Work.Bolt, 20, new double2(2.0, L.BusY - 1.4), 0, 0, 3));
        foreach (double2 rr in L.Rect)
            c.Elements.Add(T2E("rectifier-transformer", G.Rt2Rectifier, rr, Item.KitSystems, Tool.Driver, Work.Bolt, 22, D(rr, 3.0, 0), 2.35, 1.95, 3));
        b.Stages.Add(c);
        // the metal and slag lines
        var m = new StageDef { Name = "Metal and slag", Info = "the ladle's rail and car, the vacuum refiner, the chain caster; the slag rail and car, the slag pit" };
        double ladleMid = (L.RailX0 + L.RailX1) / 2, slagMid = (L.RailX0 + L.SlagX1) / 2;
        m.Elements.Add(T2E("ladle rail", G.Rt2RailsLadle, new double2(ladleMid, L.LadleY), Item.Beam, Tool.Driver, Work.Bolt, 16, new double2(ladleMid - 3, L.LadleY + 1.5)));
        m.Elements.Add(T2E("ladle rail", -1, new double2(ladleMid, L.LadleY), Item.Beam, Tool.Driver, Work.Bolt, 16, new double2(ladleMid + 3, L.LadleY + 1.5)));
        m.Elements.Add(T2E("ladle car", -1, new double2(L.LadlePark, L.LadleY), Item.Plate, Tool.Welder, Work.Weld, 18, new double2(L.LadlePark, L.LadleY + 1.6), 0, 0, 1));
        m.Elements.Add(T2E("vacuum refiner", G.Rt2Refiner, L.Refiner, Item.Refractory, Tool.None, Work.Place, 16, D(L.Refiner, 0, 2.4), 1.75, 1.65));
        m.Elements.Add(T2E("refiner power", -1, L.Refiner, Item.KitSystems, Tool.Driver, Work.Bolt, 18, D(L.Refiner, 2.4, 0.5), 0, 0, 1));
        m.Elements.Add(T2E("chain caster", G.Rt2Caster, L.Caster, Item.Beam, Tool.Driver, Work.Bolt, 22, D(L.Caster, 0, -1.9), 4.1, 1.05));
        m.Elements.Add(T2E("caster moulds", -1, L.Caster, Item.Plate, Tool.Welder, Work.Weld, 16, D(L.Caster, 1.6, -1.9), 0, 0, 1));
        m.Elements.Add(T2E("slag rail", G.Rt2RailsSlag, new double2(slagMid, L.SlagY), Item.Beam, Tool.Driver, Work.Bolt, 16, new double2(slagMid - 3, L.SlagY - 1.5)));
        m.Elements.Add(T2E("slag rail", -1, new double2(slagMid, L.SlagY), Item.Beam, Tool.Driver, Work.Bolt, 16, new double2(slagMid + 3, L.SlagY - 1.5)));
        m.Elements.Add(T2E("slag car", -1, new double2(L.SlagPark, L.SlagY), Item.Plate, Tool.Welder, Work.Weld, 18, new double2(L.SlagPark, L.SlagY - 1.6), 0, 0, 1));
        m.Elements.Add(T2E("slag pit", G.Rt2Slagpit, L.SlagPit, Item.PadTiles, Tool.None, Work.Place, 16, D(L.SlagPit, -2.0, 3.6), 3.6, 2.9));
        m.Elements.Add(T2E("slag pit walls", -1, L.SlagPit, Item.PadTiles, Tool.None, Work.Place, 16, D(L.SlagPit, 0.5, 3.6), 0, 0, 1));
        b.Stages.Add(m);
        // the oxygen train
        var o = new StageDef { Name = "Oxygen", Info = "the hot oxygen header, the gas cooler and filter, the oxygen compressor, the cold box (liquefier), the LOX day tank, the radiators, the line to the pipe port" };
        o.Elements.Add(T2E("oxygen header", G.Rt2O2header, new double2(L.CellsX[0], L.HeadY), Item.Plate, Tool.Welder, Work.Weld, 22, new double2(L.CellsX[0] + 4.0, L.HeadY - 1.6)));
        o.Elements.Add(T2E("gas cooler and filter", G.Rt2Cooler, L.Cooler, Item.Plate, Tool.Welder, Work.Weld, 22, D(L.Cooler, -2.4, -0.4), 1.75, 1.25));
        o.Elements.Add(T2E("oxygen compressor", G.Rt2Compressor, L.Comp, Item.KitSystems, Tool.Driver, Work.Bolt, 20, D(L.Comp, -2.4, 0), 1.75, 1.25));
        o.Elements.Add(T2E("cold box (liquefier)", G.Rt2Coldbox, L.Cold, Item.KitSystems, Tool.Driver, Work.Bolt, 24, D(L.Cold, -2.2, 0), 1.55, 1.55));
        o.Elements.Add(T2E("cold box shell", -1, L.Cold, Item.Plate, Tool.Welder, Work.Weld, 18, D(L.Cold, -2.2, 0.8), 0, 0, 1));
        o.Elements.Add(T2E("LOX day tank", G.Rt2Loxtank, L.Lox, Item.Plate, Tool.Welder, Work.Weld, 24, D(L.Lox, -2.2, 0), 1.55, 3.35));
        o.Elements.Add(T2E("LOX day tank jacket", -1, L.Lox, Item.Plate, Tool.Welder, Work.Weld, 20, D(L.Lox, -2.2, -1.5), 0, 0, 1));
        foreach (double y in L.RadsY)
            o.Elements.Add(T2E("radiator", G.Rt2Radiator, new double2(L.RadX, y), Item.Plate, Tool.Driver, Work.Bolt, 14, new double2(L.RadX - 1.5, y), 0.55, 1.45));
        o.Elements.Add(T2E("LOX line to the port", -1, L.Port, Item.PipeSection, Tool.Welder, Work.Weld, 12, D(L.Port, -1.2, -0.6), 0, 0, 2));
        b.Stages.Add(o);
        // the control house
        var ct = new StageDef { Name = "Control", Info = "the control house and its consoles" };
        ct.Elements.Add(T2E("control house", G.Rt2Control, L.Control, Item.PadTiles, Tool.None, Work.Place, 20, D(L.Control, 3.6, 0), 2.85, 2.05));
        ct.Elements.Add(T2E("consoles", -1, L.Control, Item.KitSystems, Tool.Driver, Work.Bolt, 18, D(L.Control, 0, 1.6), 0, 0, 1));
        b.Stages.Add(ct);
        b.Ports.Add(new PortDef("LOX outlet", new double3(L.Port.X, L.Port.Y, 0), 0, Fluid.LOX, PortDir.Out, "Oxygen"));
        // the preheater's cold trap: the ice in the feed sublimes at ~150 C and is caught as water (11-17)
        b.Ports.Add(new PortDef("water outlet", new double3(L.WaterPort.X, L.WaterPort.Y, 0), -Math.PI / 2, Fluid.Water, PortDir.Out, "Receiving"));
        return b;
    }

    // ------------------------------------------------------------------ the T1 spherical tank
    public const double TankRIn = 7.0, TankROut = 7.8, TankCz = 10.8, TankRLeg = TankROut + 0.25;
    public const int TankLegs = 10, TankGores = 12;
    public static readonly double2 TankStair = new(10.6, -3.2), TankCooler = new(-3.0, -10.6), TankPort = new(0, -TankRLeg - 2.6);

    /// <summary>The T1 spherical tank (user 11-17: "bolas gigantes ... de un solo elemento químico ... unos pequeños enfriadores"): a double-walled
    /// sphere like the LC-39 ones at KSC, 14 m inside (1437 m3: 1640 t of LOX, 607 t of LCH4, 102 t of LH2), its inner vessel of lunar aluminium
    /// gores hung inside the outer shell, the annulus filled with glass bubbles from the tailings and open to the lunar vacuum; on ten columns.
    /// One fluid at a time (chosen, or the first that comes); a cryocooler takes the heat leak out (else it boils off and vents).</summary>
    private static Blueprint TankSphere()
    {
        double R = TankRLeg + 1.4;
        var b = new Blueprint
        {
            Id = "tank_sphere", Name = "Spherical tank T1 (14 m, one fluid)", Consumer = true, HasPad = true,
            Info = "A double-walled sphere for one cryogenic fluid: 1640 t of liquid oxygen, or 607 t of methane, or 102 t of hydrogen, or 1430 t of water. The gap between its walls is packed with glass bubbles made from the tailings and open to the vacuum; a reverse Brayton cryocooler (a few kW) takes the heat leak out, without power it boils off and vents. Pick its fluid or let it take the first that comes; tanks of one fluid fill one after the other. Its pipe port takes the pipe network.",
            PadCentre = new double2(0, 0), PadHalf = new double2(R, R),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var fd = new StageDef { Name = "Foundations", Info = "ten sintered piers on a ring" };
        var cl = new StageDef { Name = "Columns", Info = "the ten columns, the tie-rod bracing between them" };
        for (int k = 0; k < TankLegs; k++)
        {
            double a = 2 * Math.PI * k / TankLegs;
            var at = new double2(TankRLeg * Math.Cos(a), TankRLeg * Math.Sin(a));
            var sp = new double2((TankRLeg + 1.4) * Math.Cos(a), (TankRLeg + 1.4) * Math.Sin(a));
            fd.Elements.Add(new ElementDef { Name = "pier", Model = G.TankPier, At = new double3(at.X, at.Y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 10, Spot = new double3(sp.X, sp.Y, 0.05), Foot = new double2(0.8, 0.8) });
            cl.Elements.Add(new ElementDef { Name = "column", Model = G.TankLeg, At = new double3(at.X, at.Y, 0), Rot = Yaw(a), Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 18, Spot = new double3(sp.X, sp.Y, 0.05), High = true });
        }
        for (int k = 0; k < TankLegs; k++)
        {
            double a = 2 * Math.PI * (k + 0.5) / TankLegs;
            cl.Elements.Add(new ElementDef { Name = "bracing", Model = G.TankBrace, At = double3.Zero, Rot = Yaw(2 * Math.PI * k / TankLegs), Needs = Item.Cable, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12,
                Spot = new double3((TankRLeg + 1.2) * Math.Cos(a), (TankRLeg + 1.2) * Math.Sin(a), 0.05), Order = 1 });
        }
        b.Stages.Add(fd);
        b.Stages.Add(cl);
        // the inner vessel: 24 aluminium gores (12 a hemisphere) welded (the lower ones first, on the equator girder's temporary ring)
        var iv = new StageDef { Name = "Inner vessel", Info = "the equator girder, then the inner vessel's 24 aluminium gores welded (the lower hemisphere first)" };
        iv.Elements.Add(new ElementDef { Name = "equator girder", Model = G.TankEquator, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 30, Spot = new double3(TankRLeg + 1.4, 1.0, 0.05), High = true });
        // the outer shell: the same, white
        var os = new StageDef { Name = "Outer shell", Info = "the outer shell's 24 gores welded over it (the vacuum jacket)" };
        for (int h = 0; h < 2; h++)
            for (int k = 0; k < TankGores; k++)
            {
                double a = 2 * Math.PI * k / TankGores;
                // the upper gores: the lower gore turned over (180 degrees about X) and placed at the azimuth -a (the turn mirrors it)
                doubleQuat rot = h == 0 ? Yaw(a) : doubleQuat.Concatenate(Yaw(-a), doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.PI));
                double3 at = h == 0 ? double3.Zero : new double3(0, 0, 2 * TankCz);
                var sp = new double3((TankRLeg + 1.5) * Math.Cos(a), (TankRLeg + 1.5) * Math.Sin(a), 0.05);
                iv.Elements.Add(new ElementDef { Name = h == 0 ? "inner gore (lower)" : "inner gore (upper)", Model = G.TankGoreIn, At = at, Rot = rot, Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 16, Spot = sp, High = true, Order = 1 + h, Temporary = false });
                os.Elements.Add(new ElementDef { Name = h == 0 ? "outer gore (lower)" : "outer gore (upper)", Model = G.TankGoreOut, At = at, Rot = rot, Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 16, Spot = sp, High = true, Order = h });
            }
        b.Stages.Add(iv);
        b.Stages.Add(os);
        // the insulation: glass bubbles from the tailings poured into the annulus from the top, the annulus open to the vacuum
        var ins = new StageDef { Name = "Insulation", Info = "the annulus filled with hollow glass bubbles made from the tailings (as NASA did at KSC), then opened to the lunar vacuum" };
        for (int k = 0; k < 8; k++)
        {
            double a = 2 * Math.PI * k / 8;
            ins.Elements.Add(new ElementDef { Name = "glass bubbles", Model = -1, At = double3.Zero, Needs = Item.FeedCrate, Work = Work.Place, Seconds = 10, Spot = new double3((TankRLeg + 1.5) * Math.Cos(a), (TankRLeg + 1.5) * Math.Sin(a), 0.05) });
        }
        b.Stages.Add(ins);
        // the systems: top, stair, manifold and port, cooler, junction
        var sy = new StageDef { Name = "Systems", Info = "the top platform and relief valves, the stair tower, the outlet manifold and its pipe port, the cryocooler, the junction" };
        sy.Elements.Add(new ElementDef { Name = "top platform and valves", Model = G.TankTop, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16, Spot = new double3(TankRLeg + 1.4, -1.0, 0.05) });
        sy.Elements.Add(new ElementDef { Name = "stair tower", Model = G.TankStair, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 24, Spot = new double3(TankStair.X, TankStair.Y - 2.4, 0.05), Foot = new double2(0, 0) });
        sy.Elements.Add(new ElementDef { Name = "outlet manifold", Model = G.TankManifold, At = double3.Zero, Needs = Item.PipeSection, Tool = Tool.Welder, Work = Work.Weld, Seconds = 18, Spot = new double3(1.4, -3.6, 0.05) });
        sy.Elements.Add(new ElementDef { Name = "cryocooler", Model = G.TankCooler, At = double3.Zero, Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 20, Spot = new double3(TankCooler.X + 2.4, TankCooler.Y - 0.8, 0.05) });
        sy.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(TankCooler.X + 2.6, TankCooler.Y + 1.6, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(TankCooler.X + 3.3, TankCooler.Y + 1.6, 0.05), Order = 1 });
        b.Stages.Add(sy);
        b.Ports.Add(new PortDef("fill and draw", new double3(TankPort.X, TankPort.Y, 0), Math.PI, Fluid.None, PortDir.Both, "Systems"));
        return b;
    }

    // ------------------------------------------------------------------ the T3 solar tower
    public const double T3SecH = 4.0, T3MastZ0 = 0.8, T3ArrayY = 1.9, T3CasW = 6.0, T3CasH = 2.4, T3RowP = 2.5, T3RowZ0 = 12.2, T3Eff = 0.20;
    public const int T3NSec = 8, T3Cols = 4, T3Rows = 8;
    public static readonly double T3HeadZ = T3MastZ0 + T3NSec * T3SecH;

    /// <summary>The T3 solar tower (user 11-17): a 32 m mast with a 24 x 20 m array of 32 PV cassettes turning after the Sun, ~125 kW. Built as
    /// the T2 mast: the head first, each section slid in under the stack and jacked up, the array hoisted a row at a time from its carriage.</summary>
    private static Blueprint SolarT3()
    {
        var b = new Blueprint
        {
            Id = "solar_t3", Name = "Solar tower T3 (125 kW, lunar silicon)", Power = T3Cols * T3Rows * T3CasW * T3CasH * 1361 * T3Eff,
            Info = "A 32 m tracking tower with a 24 x 20 m vertical array: thirty-two cassettes of lunar heterojunction silicon (~20 %), about 125 kW at full sun. The colony's power plant is a field of them: the MRE refinery T2 takes ~27 MW at full rate.",
            PadCentre = new double2(0, 0), PadHalf = new double2(4.5, 4.5), HasPad = false,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        var f = new StageDef { Name = "Foundation", Info = "eight sintered blocks round the cast core, the base plate, the power house" };
        for (int k = 0; k < 8; k++)
        {
            double a = Math.PI / 8 + k * Math.PI / 4;
            f.Elements.Add(new ElementDef { Name = "foundation block", Model = k == 0 ? G.T3MastBase : -1, At = double3.Zero, Needs = Item.Footing, Work = Work.Place, Seconds = 10,
                Spot = new double3(4.0 * Math.Cos(a), 4.0 * Math.Sin(a), 0) });
        }
        b.Stages.Add(f);
        var m = new StageDef { Name = "Mast", Info = "bottom-jacked: the slew head first, then each 4 m section slid in under the stack and the mast jacked up" };
        m.Elements.Add(new ElementDef { Name = "slew head", Model = G.T3MastHead, At = new double3(0, 0, T3HeadZ), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 20, Spot = new double3(0, -3.0, 0), Lift = 1, Order = 0 });
        for (int i = T3NSec - 1; i >= 0; i--)
            m.Elements.Add(new ElementDef { Name = "mast section", Model = G.T3MastSection, At = new double3(0, 0, T3MastZ0 + i * T3SecH), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt,
                Seconds = 20, Spot = new double3(i % 2 == 0 ? 2.6 : -2.6, -2.6, 0), Lift = 1, Order = T3NSec - i });
        b.Stages.Add(m);
        var ar = new StageDef { Name = "Array", Info = "the carriage on the head, then row by row from the top: its frame hung under the last one, its four cassettes bolted on, the array hoisted one row" };
        ar.Elements.Add(new ElementDef { Name = "array carriage", Model = G.T3ArrayCarriage, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 20, Spot = new double3(0, 4.2, 0), Lift = 2, Track = true, Order = 0 });
        for (int r = T3Rows - 1; r >= 0; r--)
        {
            int ord = 1 + 2 * (T3Rows - 1 - r);
            ar.Elements.Add(new ElementDef { Name = "array row frame", Model = G.T3ArrayRow, At = new double3(0, 0, r * T3RowP), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt,
                Seconds = 14, Spot = new double3(0, T3ArrayY + 2.2, 0), Lift = 2, Track = true, Order = ord });
            for (int c = 0; c < T3Cols; c++)
            {
                double x = -T3Cols * T3CasW / 2 + (c + 0.5) * T3CasW;
                ar.Elements.Add(new ElementDef { Name = "PV cassette", Model = G.T3Cassette, At = new double3(x, T3ArrayY + 0.05, T3RowZ0 + T3CasH / 2 + r * T3RowP), Needs = Item.PvCassette,
                    Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(x, T3ArrayY + 2.0, 0), Lift = 2, Track = true, Order = ord + 1 });
            }
        }
        ar.Elements.Add(new ElementDef { Name = "lower guide", Model = G.T3ArrayGuide, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16,
            Spot = new double3(0, 4.2, 0), Lift = 2, Track = true, Order = 1 + 2 * T3Rows });
        ar.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(3.1, -2.5, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
            Spot = new double3(3.8, -2.5, 0), Order = 2 + 2 * T3Rows });
        b.Stages.Add(ar);
        return b;
    }
}
