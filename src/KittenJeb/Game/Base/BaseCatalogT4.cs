using System;
using Brutal.Numerics;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.NukeLayout;

namespace KittenJeb.Game.Base;

/// <summary>Where the T4 power unit's parts stand (site frame: X right, Y forward, Z up; tools/hls/blender/nuke_props.py has the models).
/// The module lies along Y: its reactor half toward -Y inside the shield, its power-conversion half and its nozzles toward the radiator field
/// (+Y). Thirty 12 x 12 m radiator panels in five rows either side of the coolant trunk (~99 MW rejected: the full 160 MW thermal).</summary>
internal static class NukeLayout
{
    public static readonly double2 Mod = new(0, -21.0);
    public const double ModYaw = Math.PI / 2, CradleH = 0.6, CourseH = 0.45, LidZ = 3.6, LidT = 0.6, HousingH = 1.0, VesX = -1.45, VesY = 0.2, RodRing = 0.36;
    public const int Courses = 8;
    public static readonly double2 Switch = new(13.0, -22.0), Junction = new(17.5, -25.5), Comms = new(-13.0, -22.0);
    public const double DishZ = 8.35, TrunkY0 = -17.9, TrunkSeg = 10.0;
    public const int TrunkSegs = 5;
    public static readonly double[] RowsY = { -10, -1, 8, 17, 26 };
    public static readonly double[] PanelsX = { -31.5, -19.0, -6.5, 6.5, 19.0, 31.5 };
    public static readonly double2 PadC = new(0, 1.0), PadH = new(38.5, 30.0);

    /// <summary>A point of the module's own frame (X along it, reactor half at -X) in the site's.</summary>
    public static double3 M(double x, double y, double z) => new(Mod.X - y, Mod.Y + x, z);           // yaw +90 deg: module +X = site +Y, module +Y = site -X

    /// <summary>The six control rods' indicator positions (module frame).</summary>
    public static double2 Rod(int k) => new(VesX + RodRing * Math.Cos(k * Math.PI / 3 + Math.PI / 6), VesY + RodRing * Math.Sin(k * Math.PI / 3 + Math.PI / 6));

    // the fuel salt plant
    public static readonly double2 FpFeed = new(-10.0, -3.0), FpMill = new(-3.5, -3.0), FpFluor = new(5.0, -2.5), FpHot = new(7.0, 5.5), FpControl = new(-10.0, 6.0), FpJunction = new(-13.5, 8.5);
    public const double FpMillZ = 1.4;
    public static readonly double2 FpYard = new(-4.5, 5.0);
    /// <summary>The reactor's fuel port (user 11-18): where the Optimus set the fuel salt canisters down, beside the module's -X door platform.</summary>
    public static readonly double2 FuelPort = new(-3.6, -19.0);
}

internal static partial class BaseCatalog
{
    private static doubleQuat YawQ(double a) => doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a);

    /// <summary>The T4 power unit (user 11-18): the molten-salt thorium breeder module from the Earth in one crate, the rest built on the Moon.
    /// No crew to run it: remote control from the Earth (or a habitat on its grid).</summary>
    private static Blueprint NukeT4()
    {
        var b = new Blueprint
        {
            Id = "nuke_t4", Name = "Nuclear power unit T4 (molten-salt thorium breeder, 60 MWe)", Consumer = true, Nuclear = true,
            Info = "A molten-salt thorium breeder in one cargo crate: ~160 MW of heat, two supercritical-CO2 turbo-alternators, ~60 MW of electricity day and night - two refineries T2 at full power. The module comes from the Earth (BUILD > POWER > Reactor module) with its first fuel; the Optimus build its cradle, the shield of sintered blocks round it, the switchyard and the radiator field (30 panels of 12 x 12 m: they set how much power it can make). Run remotely from the Earth or from a habitat: no crew. Its thorium is topped up by the fuel salt plant.",
            PadCentre = L.PadC, PadHalf = L.PadH,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        // the cradle: a cast plinth with its catch pan
        var c = new StageDef { Name = "Cradle", Info = "the cast-basalt cradle and the stainless catch pan the module sits in, the cable trench" };
        c.Elements.Add(new ElementDef { Name = "cradle plinth", Model = G.NkCradle, At = L.M(0, 0, 0), Rot = YawQ(L.ModYaw), Needs = Item.Footing, Work = Work.Place, Seconds = 14,
            Spot = L.M(0, -2.4, 0.05), Foot = new double2(1.7, 3.0) });
        foreach (double x in new[] { -2.0, 0.0, 2.0 })
            c.Elements.Add(new ElementDef { Name = "plinth block", Model = -1, At = L.M(x, 0, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 10, Spot = L.M(x, 2.4, 0.05), Order = 1 });
        c.Elements.Add(new ElementDef { Name = "catch pan", Model = -1, At = L.M(0, 0, 0.5), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 20, Spot = L.M(1.0, -2.4, 0.05), Order = 2 });
        b.Stages.Add(c);
        // the module: set down from the cargo, its doors opened, connected
        var m = new StageDef { Name = "Reactor module", Info = "the module from the Earth set down on its cradle (BUILD > POWER > Reactor module), its doors opened, its loops and power connected" };
        m.Elements.Add(new ElementDef { Name = "reactor module (from the cargo)", Model = G.NkModule, At = L.M(0, 0, L.CradleH), Rot = YawQ(L.ModYaw), Delivery = true, Seconds = 1,
            Spot = L.M(0, -2.6, 0.05), Order = 0, Foot = new double2(1.3, 2.6) });
        foreach (int sy in new[] { -1, 1 })
            m.Elements.Add(new ElementDef { Name = "open the doors", Model = -1, At = L.M(1.25, sy * 1.25, L.CradleH), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 14,
                Spot = L.M(1.25, sy * 3.0, 0.05), Order = 1 });
        m.Elements.Add(new ElementDef { Name = "connect the radiator loop", Model = -1, At = L.M(2.7, 0, 1.6), Tool = Tool.Welder, Work = Work.Weld, Seconds = 30, Spot = L.M(3.6, 0.6, 0.05), Order = 2 });
        m.Elements.Add(new ElementDef { Name = "connect the I&C and the busbars", Model = -1, At = L.M(2.3, -0.6, 1.2), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 24, Spot = L.M(3.6, -0.8, 0.05), Order = 2 });
        b.Stages.Add(m);
        // the shield: eight courses of sintered blocks in a U round the reactor half, the cast lid
        var sh = new StageDef { Name = "Shielding", Info = "a U wall of sintered regolith blocks, 1.5 m thick, round the reactor half (eight courses), then the cast-basalt lid with the rod drives through it" };
        for (int k = 0; k < L.Courses; k++)
            foreach (int part in new[] { 0, 1 })
                sh.Elements.Add(new ElementDef { Name = "shield blocks", Model = part == 0 ? G.NkShieldCourse : -1, At = L.M(0, 0, k * L.CourseH), Rot = YawQ(L.ModYaw), Needs = Item.PadTiles,
                    Work = Work.Place, Seconds = 16, Spot = part == 0 ? L.M(-3.6, 3.8, 0.05) : L.M(-3.6, -3.8, 0.05), Order = k, Foot = part == 0 ? new double2(3.1, 2.3) : default });
        sh.Elements.Add(new ElementDef { Name = "shield lid", Model = G.NkShieldLid, At = L.M(0, 0, 0), Rot = YawQ(L.ModYaw), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 30,
            Spot = L.M(-2.0, -4.0, 0.05), Order = L.Courses });
        b.Stages.Add(sh);
        // the switchyard, the comms mast and its dish
        var sw = new StageDef { Name = "Switchyard", Info = "the 60 MVA step-up transformer and breaker to the colony's grid, the junction, the comms mast and its Earth-link dish (the remote control)" };
        sw.Elements.Add(new ElementDef { Name = "transformer", Model = G.NkSwitch, At = new double3(L.Switch.X, L.Switch.Y, 0), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 30,
            Spot = new double3(L.Switch.X - 4.0, L.Switch.Y, 0.05), Foot = new double2(3.5, 2.5) });
        sw.Elements.Add(new ElementDef { Name = "breaker and controls", Model = -1, At = new double3(L.Switch.X + 1.6, L.Switch.Y, 0), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 20,
            Spot = new double3(L.Switch.X + 1.6, L.Switch.Y - 3.2, 0.05), Order = 1 });
        sw.Elements.Add(new ElementDef { Name = "comms mast", Model = G.NkComms, At = new double3(L.Comms.X, L.Comms.Y, 0), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 24,
            Spot = new double3(L.Comms.X - 1.6, L.Comms.Y - 1.6, 0.05), Foot = new double2(1.2, 1.2) });
        sw.Elements.Add(new ElementDef { Name = "Earth-link dish", Model = -1, At = new double3(L.Comms.X, L.Comms.Y, L.DishZ), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 18,
            Spot = new double3(L.Comms.X + 1.6, L.Comms.Y - 1.6, 0.05), Order = 1 });
        sw.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(L.Junction.X, L.Junction.Y, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
            Spot = new double3(L.Junction.X + 0.6, L.Junction.Y - 0.6, 0.05), Order = 2 });
        b.Stages.Add(sw);
        // the radiator field: the trunk, then the panels row by row from the module out
        var rd = new StageDef { Name = "Radiators", Info = "the coolant trunk, then thirty 12 x 12 m radiator panels (~3.3 MW each): the reactor makes as much power as they can reject, so it runs on what is built" };
        for (int k = 0; k < L.TrunkSegs; k++)
            rd.Elements.Add(new ElementDef { Name = "coolant trunk", Model = G.NkTrunk, At = new double3(0, L.TrunkY0 + k * L.TrunkSeg, 0), Needs = Item.PipeSection, Tool = Tool.Welder, Work = Work.Weld,
                Seconds = 20, Spot = new double3(1.4, L.TrunkY0 + k * L.TrunkSeg + 5, 0.05), Order = 0 });
        for (int r = 0; r < L.RowsY.Length; r++)
            foreach (double x in L.PanelsX)
                rd.Elements.Add(new ElementDef { Name = "radiator panel", Model = G.NkRadPanel, At = new double3(x, L.RowsY[r], 0), Rot = YawQ(x < 0 ? Math.PI : 0), Needs = Item.Plate,
                    Tool = Tool.Welder, Work = Work.Weld, Seconds = 40, Spot = new double3(x, L.RowsY[r] - 3.8, 0.05), Order = 1 + r, Foot = new double2(6.2, 0.4) });
        b.Stages.Add(rd);
        return b;
    }

    /// <summary>The fuel salt plant (user 11-18: "el fabricador de uranio"): the refinery T2's slag milled and fluorinated, the thorium and the
    /// uranium separated and cast into fuel salt in a hot cell, the casks carried to the reactors. Remote, no crew.</summary>
    private static Blueprint FuelPlantBp()
    {
        var b = new Blueprint
        {
            Id = "fuel_plant", Name = "Fuel salt plant (lunar thorium and uranium)", Consumer = true,
            Info = "Works the slag of the refineries T2 within 3 km: the thorium and the uranium stay in the MRE slag (~2 ppm Th, ~0.6 ppm U at Malapert). It mills it, fluorinates it (the fluorine recycled), separates ThF4 and UF4 and casts them into fuel salt in its hot cell; a cask carrier takes it to the T4 reactors. ~15 t of slag an hour, ~0.6 kg of thorium a day - enough for about three reactors. 1.6 MW, run remotely.",
            PadCentre = new double2(0, 1.5), PadHalf = new double2(15.0, 10.0),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var f = new StageDef { Name = "Foundations", Info = "sintered footings under the mill, the fluorinator and the hot cell" };
        foreach (double2 at in new[] { L.FpFeed, L.FpMill, L.FpFluor, L.FpHot })
            f.Elements.Add(new ElementDef { Name = "footing", Model = -1, At = new double3(at.X, at.Y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 10, Spot = new double3(at.X, at.Y - 3.4, 0.05) });
        b.Stages.Add(f);
        var p = new StageDef { Name = "Process", Info = "the slag bin and jaw crusher, the ball mill, the fluorination train (fluidised bed, cyclone, filters, cold traps, fluorine cell)" };
        p.Elements.Add(new ElementDef { Name = "slag bin and crusher", Model = G.NkFpFeed, At = new double3(L.FpFeed.X, L.FpFeed.Y, 0), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 24,
            Spot = new double3(L.FpFeed.X, L.FpFeed.Y - 2.6, 0.05), Foot = new double2(1.5, 1.5) });
        p.Elements.Add(new ElementDef { Name = "mill bearings and drive", Model = G.NkFpMillbase, At = new double3(L.FpMill.X, L.FpMill.Y, 0), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 18,
            Spot = new double3(L.FpMill.X, L.FpMill.Y - 2.6, 0.05), Foot = new double2(2.3, 1.3) });
        p.Elements.Add(new ElementDef { Name = "ball mill drum", Model = -1, At = new double3(L.FpMill.X, L.FpMill.Y, L.FpMillZ), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 24,
            Spot = new double3(L.FpMill.X + 1.0, L.FpMill.Y - 2.6, 0.05), Order = 1 });
        p.Elements.Add(new ElementDef { Name = "fluorination train", Model = G.NkFpFluor, At = new double3(L.FpFluor.X, L.FpFluor.Y, 0), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 36,
            Spot = new double3(L.FpFluor.X - 1.0, L.FpFluor.Y - 3.4, 0.05), Foot = new double2(3.4, 2.4) });
        p.Elements.Add(new ElementDef { Name = "fluorine cell electronics", Model = -1, At = new double3(L.FpFluor.X + 3.9, L.FpFluor.Y - 1.4, 0), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16,
            Spot = new double3(L.FpFluor.X + 3.9, L.FpFluor.Y - 3.2, 0.05), Order = 1 });
        b.Stages.Add(p);
        var h = new StageDef { Name = "Hot cell", Info = "the shielded hot cell where the fluorides are cast into fuel salt, its manipulators and cask port; the control cabin and its Earth link; the junction" };
        h.Elements.Add(new ElementDef { Name = "hot cell walls", Model = G.NkFpHotcell, At = new double3(L.FpHot.X, L.FpHot.Y, 0), Needs = Item.PadTiles, Work = Work.Place, Seconds = 30,
            Spot = new double3(L.FpHot.X - 2.0, L.FpHot.Y - 3.0, 0.05), Foot = new double2(3.2, 2.0) });
        h.Elements.Add(new ElementDef { Name = "manipulators and windows", Model = -1, At = new double3(L.FpHot.X, L.FpHot.Y - 1.8, 1.5), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 20,
            Spot = new double3(L.FpHot.X + 1.0, L.FpHot.Y - 3.0, 0.05), Order = 1 });
        h.Elements.Add(new ElementDef { Name = "control cabin", Model = G.NkFpControl, At = new double3(L.FpControl.X, L.FpControl.Y, 0), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16,
            Spot = new double3(L.FpControl.X + 0.8, L.FpControl.Y - 2.0, 0.05), Foot = new double2(1.6, 1.2) });
        h.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(L.FpJunction.X, L.FpJunction.Y, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
            Spot = new double3(L.FpJunction.X + 0.6, L.FpJunction.Y - 0.6, 0.05), Order = 2 });
        b.Stages.Add(h);
        return b;
    }
}
