using System;
using Brutal.Numerics;
using KittenJeb.Game;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.FarmLayout;
using R = KittenJeb.Game.Base.FridgeLayout;
using Fa = KittenJeb.Game.Base.FactoryLayout;

namespace KittenJeb.Game.Base;

/// <summary>The hydroponic farm, the cold store and the robot factory (user 12-25, docs/FARM.md): how the Optimus build them.</summary>
internal static partial class BaseCatalog
{
    private static ElementDef In(string name, int model, double2 at, double z, Item needs, Tool tool, Work work, double secs, double2 spot, double hx = 0, double hy = 0, int order = 0, double yaw = 0, bool high = false) =>
        new() { Name = name, Model = model, At = new double3(at.X, at.Y, z), Rot = Yaw(yaw), Needs = needs, Tool = tool, Work = work, Seconds = secs, Spot = new double3(spot.X, spot.Y, 0.05), Order = order, Foot = new double2(hx, hy), High = high };

    private static Blueprint FarmBp()
    {
        var b = new Blueprint
        {
            Id = "farm", Name = "Hydroponic farm", Consumer = true,
            Info = "Food grown in lunar regolith: washed of its salts and sharp dust, fed with minerals, laid in trays and planted. Lettuce, potatoes, wheat and tomatoes on four racks of three tiers. "
                 + "Two Optimus run it by themselves, slowly, or one kitten of the crew does every step by hand, faster. It needs water: by pipe, or in bottles the robots bring. Its food goes to the cold stores.",
            PadCentre = L.PadC, PadHalf = L.PadH,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var fd = new StageDef { Name = "Foundations", Info = "sintered footings under the module's four corners" };
        foreach (var (x, y) in new[] { (-6.0, -1.6), (6.0, -1.6), (6.0, 4.6), (-6.0, 4.6) })
            fd.Elements.Add(new ElementDef { Name = "footing", Model = -1, At = new double3(x, y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(x, y + (y < 0 ? -0.9 : 1.0), 0) });
        b.Stages.Add(fd);
        var md = new StageDef { Name = "Module", Info = "the vault's ribs, its panels and windows, then the airlock with its sliding doors" };
        md.Elements.Add(In("vault ribs", G.FarmModule, L.M, 0, Item.Beam, Tool.Welder, Work.Weld, 24, new(-1.5, -3.0), high: true));
        md.Elements.Add(In("vault ribs", -1, L.M, 0, Item.Beam, Tool.Welder, Work.Weld, 18, new(3.5, -3.0), order: 1, high: true));
        md.Elements.Add(In("vault ribs", -1, L.M, 0, Item.Beam, Tool.Welder, Work.Weld, 18, new(-4.8, -3.0), order: 1, high: true));
        for (int k = 0; k < 5; k++) md.Elements.Add(In(k % 2 == 0 ? "vault panels" : "windows", -1, new(-6.4 + 3.2 * k, -1.4), 1.2, Item.Plate, Tool.Welder, Work.Weld, 14, new(-6.4 + 3.2 * k, -3.0), order: 2));
        for (int k = 0; k < 2; k++) md.Elements.Add(In("back panels", -1, new(-4.0 + 8.0 * k, 4.4), 1.2, Item.Plate, Tool.Welder, Work.Weld, 14, new(-4.0 + 8.0 * k, 6.6), order: 2));
        md.Elements.Add(In("airlock doors", -1, L.OuterDoor, 1.0, Item.KitAirlock, Tool.Driver, Work.Bolt, 18, L.Outside + new double2(0.2, 0.9), order: 3));
        for (int k = 0; k < 3; k++)
        {
            ElementDef c = In("sun collector", G.FarmCollector, L.A(-4.8 + 4.8 * k, 0), L.Crown + 0.9, k == 0 ? Item.KitSolar : Item.None, Tool.Driver, Work.Bolt, 10, new(-4.8 + 4.8 * k, -3.0), order: 3, high: true);
            c.Rot = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), 0.5), Yaw(2.6));
            md.Elements.Add(c);
        }
        b.Stages.Add(md);
        var gr = new StageDef { Name = "Growing room", Info = "the four racks, the regolith washer, the nutrient mixer, the benches and the germination cabinet" };
        for (int k = 0; k < 4; k++) gr.Elements.Add(In("grow rack " + (k + 1), G.FarmRack, L.A(L.RackX[k], L.RackY), L.FZ, k % 2 == 0 ? Item.Beam : Item.KitInterior, Tool.Driver, Work.Bolt, 14, L.RackSpot(k), 1.15, 0.38));
        gr.Elements.Add(In("regolith washer", G.FarmWash, L.Wash, L.FZ, Item.KitSystems, Tool.Driver, Work.Bolt, 16, L.WashSpot, 0.8, 0.5));
        gr.Elements.Add(In("nutrient mixer", G.FarmMixer, L.Mixer, L.FZ, Item.Plate, Tool.Welder, Work.Weld, 14, L.MixSpot, 0.55, 0.5));
        gr.Elements.Add(In("potting bench", G.FarmBench, L.BenchAt, L.FZ, Item.Plate, Tool.Driver, Work.Bolt, 10, L.BenchSpot, 0.9, 0.33));
        gr.Elements.Add(In("packing table", G.FarmPack, L.Pack, L.FZ, Item.Plate, Tool.Driver, Work.Bolt, 10, L.PackSpot, 0.9, 0.33));
        gr.Elements.Add(In("food shelf", G.FarmShelf, L.Shelf, L.FZ, Item.Beam, Tool.Driver, Work.Bolt, 10, L.ShelfSpot, 0.95, 0.33));
        gr.Elements.Add(In("germination cabinet", G.FarmGerm, L.Germ, L.FZ, Item.KitInterior, Tool.None, Work.Place, 10, L.GermSpot, 0.6, 0.35));
        b.Stages.Add(gr);
        var sy = new StageDef { Name = "Systems", Info = "the water tank and its intake, the grow lamps, the air fans, the two desks, the junction" };
        sy.Elements.Add(In("water tank", G.FarmTank, L.Tank, L.FZ, Item.PipeSection, Tool.Welder, Work.Weld, 16, L.A(-6.75, -1.35), 0.55, 0.42));
        sy.Elements.Add(In("intake shelf", G.FarmIntake, L.Intake, L.FZ, Item.Plate, Tool.Driver, Work.Bolt, 10, L.IntakeSpot, 1.0, 0.33));
        sy.Elements.Add(In("grow lamps", -1, L.A(0.7, L.RackY), 1.6, Item.SodiumLamp, Tool.Driver, Work.Bolt, 12, L.RackSpot(1, 0.3), high: true));
        sy.Elements.Add(In("grow lamps", -1, L.A(5.9, L.RackY), 1.6, Item.SodiumLamp, Tool.Driver, Work.Bolt, 12, L.RackSpot(3, -0.3), high: true));
        sy.Elements.Add(In("farmer's desk", G.FarmDeskK, L.DeskK, L.FZ, Item.KitInterior, Tool.None, Work.Place, 10, L.A(-6.25, -0.75), 0.35, 0.65, 1));
        sy.Elements.Add(In("control console", G.FarmDeskO, L.DeskO, L.FZ, Item.KitSystems, Tool.Driver, Work.Bolt, 14, L.DeskOSpot, 0.35, 0.42, 1));
        sy.Elements.Add(In("junction", G.Junction, L.Junction, 0, Item.None, Tool.Driver, Work.Bolt, 6, L.Junction + new double2(-0.9, 0.3), order: 1));
        b.Stages.Add(sy);
        b.Ports.Add(new PortDef("water inlet", L.WaterPort, -Math.PI / 2, Fluid.Water, PortDir.In, "Systems"));
        return b;
    }

    private static Blueprint FridgeBp()
    {
        var b = new Blueprint
        {
            Id = "fridge", Name = "Cold store (12,000 meals)", Consumer = true,
            Info = "A big fridge for the colony's food: 12,000 meals, a year for eleven kittens. It is built empty: the Optimus fill it with the farm's sealed food cases. "
                 + "Every kitten and every ship within 5 km eats from it by itself: nobody has to go and get anything.",
            PadCentre = R.PadC, PadHalf = R.PadH,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var c = new StageDef { Name = "Cabinet", Info = "the insulated cabinet, its glass doors, the cooling unit and the junction" };
        c.Elements.Add(In("cabinet", G.FridgeBox, new(0, 0), 0, Item.Plate, Tool.Welder, Work.Weld, 18, new(0.3, -1.95), 1.5, 1.05));
        c.Elements.Add(In("insulation", -1, new(0, 0), 1, Item.Plate, Tool.Driver, Work.Bolt, 12, new(-1.0, -1.95), order: 1));
        c.Elements.Add(In("glass doors", -1, new(0, -1.0), 1, Item.Plate, Tool.Driver, Work.Bolt, 12, new(0.6, -1.95), order: 2));
        c.Elements.Add(In("cooling unit", -1, new(1.5, 0), 1, Item.Cable, Tool.Driver, Work.Bolt, 12, new(2.2, 0.3), order: 2));
        c.Elements.Add(In("junction", G.Junction, R.Junction, 0, Item.None, Tool.Driver, Work.Bolt, 6, R.Junction + new double2(0, 0.9), order: 2));
        b.Stages.Add(c);
        return b;
    }

    /// <summary>The robots' charging station (RobotChargers): one small slab, four places, a cable to the grid.</summary>
    private static Blueprint RobotChargerBp()
    {
        var b = new Blueprint
        {
            Id = RobotChargers.BpId, Name = "Robot charging station (4 robots, 10 kW)", Consumer = true,
            Info = "Four places where Optimus and lunar robots charge from the grid, 2.5 kW each. A robot that runs low goes to the nearest free place by itself, this one or its own port: "
                 + "put one near the work that is far from the crates. Its junction must be cabled to the grid. Each station also gives the robot factories of the base room for eight more robots.",
            PadCentre = new double2(-0.1, 0), PadHalf = new double2(2.5, 2.1),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var c = new StageDef { Name = "Station", Info = "the column with its four posts, the canopy, the cables and the junction" };
        c.Elements.Add(In("column and posts", G.RobStation, new(0, 0), 0, Item.Plate, Tool.Welder, Work.Weld, 14, new(0.2, -1.75), 1.3, 1.08));
        c.Elements.Add(In("canopy", -1, new(0, 0), 1, Item.Plate, Tool.Driver, Work.Bolt, 10, new(-0.4, 1.75), order: 1));
        c.Elements.Add(In("chargers", -1, new(-1.1, 0), 0.8, Item.Cable, Tool.Driver, Work.Bolt, 10, new(-1.75, -0.2), order: 2));
        c.Elements.Add(In("junction", G.Junction, new(-2.0, 1.4), 0, Item.None, Tool.Driver, Work.Bolt, 6, new(-2.0, 0.6), order: 2));
        b.Stages.Add(c);
        return b;
    }

    private static Blueprint RobotFactoryBp()
    {
        var b = new Blueprint
        {
            Id = "robot_factory", Name = "Robot factory (lunar robots)", Consumer = true,
            Info = "Order one, order four: a line of four stations turns iron, aluminium, silicon and a battery into working robots, hung from an overhead rail. Two Optimus run it. "
                 + "The lunar robots are made of what the Moon gives: slower, with a small battery and half the load of an Optimus, but they do the same work and nothing comes from the Earth. A factory has room for eight, and each robot charging station adds eight more.",
            PadCentre = Fa.PadC, PadHalf = Fa.PadH,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var fd = new StageDef { Name = "Foundations", Info = "sintered footings under the hall's columns" };
        foreach (double x in new[] { -8.0, 0.0, 8.0 })
            foreach (double y in new[] { -4.0, 4.0 })
                fd.Elements.Add(new ElementDef { Name = "column footing", Model = -1, At = new double3(x, y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(x + (x > 0 ? -1.0 : 1.0), y, 0) });
        b.Stages.Add(fd);
        var h = new StageDef { Name = "Hall", Info = "the columns and trusses, the roof under its regolith bags, the overhead rail" };
        h.Elements.Add(In("columns and trusses", G.FacHall, new(0, 0), 0, Item.Beam, Tool.Welder, Work.Weld, 24, new(-3.0, -4.9), high: true));
        for (int k = 0; k < 3; k++) h.Elements.Add(In("truss", -1, new(-4.0 + 4.0 * k, 0), Fa.HalfY, Item.Beam, Tool.Welder, Work.Weld, 16, new(-4.0 + 4.0 * k, -4.9), order: 1, high: true));
        for (int k = 0; k < 4; k++) h.Elements.Add(In("roof plates", -1, new(-6.0 + 4.0 * k, 0), 3.9, Item.Plate, Tool.Driver, Work.Bolt, 12, new(-6.0 + 4.0 * k, 4.9), order: 2, high: true));
        h.Elements.Add(In("overhead rail", -1, new(0, Fa.LineY), Fa.RailZ, Item.Beam, Tool.Driver, Work.Bolt, 14, new(1.0, -0.9), order: 2, high: true));
        b.Stages.Add(h);
        var ln = new StageDef { Name = "Line", Info = "the press, the coil winder, the battery cabinet and the scan gate, with the three robot arms" };
        ln.Elements.Add(In("frame press", G.FacPress, Fa.Press, Fa.FZ, Item.Beam, Tool.Welder, Work.Weld, 18, new(-5.4, 1.15), 0.9, 0.6));
        ln.Elements.Add(In("coil winder", G.FacWinder, Fa.Winder, Fa.FZ, Item.KitSystems, Tool.Driver, Work.Bolt, 16, new(-1.8, 1.25), 0.8, 0.5));
        ln.Elements.Add(In("battery cabinet", G.FacPower, Fa.Power, Fa.FZ, Item.Battery, Tool.Driver, Work.Bolt, 16, new(1.8, 1.40), 0.8, 0.45));
        ln.Elements.Add(In("scan gate", G.FacGate, Fa.Gate, Fa.FZ, Item.KitSystems, Tool.Driver, Work.Bolt, 16, new(5.4, -0.95)));
        for (int k = 0; k < 3; k++) ln.Elements.Add(In("robot arm", G.FacArmBase, new(Fa.StationX[k] + Fa.ArmDx, Fa.ArmY), Fa.FZ, k == 0 ? Item.KitSystems : Item.Plate, Tool.Driver, Work.Bolt, 14, new(Fa.StationX[k] + Fa.ArmDx, -0.45), 0.28, 0.28, 1));
        ln.Elements.Add(In("parts rack", G.FacRack, Fa.Rack, Fa.FZ, Item.Beam, Tool.Driver, Work.Bolt, 10, Fa.RackSpot, 1.08, 0.40, 1));
        b.Stages.Add(ln);
        var sy = new StageDef { Name = "Systems", Info = "the eight charging docks, the two desks and the junction" };
        for (int k = 0; k < Fa.Docks; k++) sy.Elements.Add(In("charging dock " + (k + 1), G.FacDock, Fa.Dock(k), 0.02, k % 2 == 0 ? Item.Cable : Item.None, Tool.Driver, Work.Bolt, 8, Fa.Dock(k) + new double2(0, -0.9)));
        sy.Elements.Add(In("foreman's desk", G.FacDeskK, Fa.DeskK, Fa.FZ, Item.KitInterior, Tool.None, Work.Place, 10, Fa.DeskKSpot, 0.65, 0.35, 1, -Math.PI / 2));
        sy.Elements.Add(In("control console", G.FacDeskO, Fa.DeskO, Fa.FZ, Item.KitSystems, Tool.Driver, Work.Bolt, 14, Fa.DeskOSpot, 0.42, 0.35, 1, -Math.PI / 2));
        sy.Elements.Add(In("junction", G.Junction, Fa.Junction, 0, Item.None, Tool.Driver, Work.Bolt, 6, Fa.Junction + new double2(-0.9, 0.2), order: 1));
        b.Stages.Add(sy);
        return b;
    }
}
