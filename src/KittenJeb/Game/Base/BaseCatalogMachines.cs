using System;
using Brutal.Numerics;
using KSA;
using G = KittenJeb.Game.Base.BaseGeo;

namespace KittenJeb.Game.Base;

/// <summary>The mining machines put together on the ground by the Optimus (user 12-23: "habrá que poner para construir lo demás que no tiene construcción: rovers
/// prospectores, excavadoras, bucket wheel, haul truck"): a building site whose pieces are the machine's own, where the machine has them at rest
/// (MiningDraw). Finished, the site is the machine (MiningMachines.UpdateAssembly) and drives off. Everything in them comes out of the printer.</summary>
internal static partial class BaseCatalog
{
    public const string AsmPrefix = "asm_";
    public static bool IsAsm(string bp) => bp.StartsWith(AsmPrefix, StringComparison.Ordinal);
    /// <summary>The machine it becomes: "prospector", "excavator", "truck", "bwe".</summary>
    public static string AsmKind(string bp) => bp[AsmPrefix.Length..];

    private static doubleQuat AboutX(double a) => doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), a);

    private static ElementDef Asm(string name, int model, double3 at, Item needs, Tool tool, double secs, double2 spot, int order = 0, bool high = false, doubleQuat? rot = null, double scale = 1, double2 foot = default) =>
        new()
        {
            Name = name, Model = model, At = at, Rot = rot ?? doubleQuat.Identity, Scale = new double3(scale, scale, scale), Needs = needs, Tool = tool,
            Work = tool == Tool.Welder ? Work.Weld : tool == Tool.Driver ? Work.Bolt : Work.Place, Seconds = secs, Spot = new double3(spot.X, spot.Y, 0), Order = order, High = high, Foot = foot,
        };

    private static ElementDef Stand(int model, double x, double y, double2 spot)
    {
        ElementDef e = Asm("service stand", model, new double3(x, y, 0), Item.None, Tool.None, 4, spot);
        e.Temporary = true;
        return e;
    }

    private static Blueprint AsmExcavator()
    {
        var b = new Blueprint
        {
            Id = "asm_excavator", Name = "Drum excavator (90 kg a load)", HasPad = false, PadHalf = new double2(1.3, 1.7),
            Info = "Two counter-turning drums on arms (as NASA's RASSOR): it scrapes the mine zone lane by lane and takes 90 kg a trip to the refinery. Put together on the spot from printed parts, then it drives off by itself.",
        };
        var c = new StageDef { Name = "Rolling chassis", Info = "the chassis on a service stand, then its four wheels" };
        c.Elements.Add(Stand(G.ToolStand, 0, 0, new(-1.1, 0)));
        c.Elements.Add(Asm("chassis", G.MineExcavator, default, Item.Beam, Tool.Welder, 14, new(-1.1, 0.1), 1, foot: new(0.45, 0.5)));
        int k = 0;
        foreach (int sx in new[] { -1, 1 })
            foreach (int sy in new[] { -1, 1 })
                c.Elements.Add(Asm("wheel", G.MineWheel, new double3(sx * 0.42, sy * 0.36, 0.22), k++ == 0 ? Item.Beam : Item.None, Tool.Driver, 6, new(sx * 1.15, sy * 0.45), 2, scale: 0.88));
        b.Stages.Add(c);
        var d = new StageDef { Name = "Digging arms", Info = "the two arms, then a drum on each" };
        foreach (int sy in new[] { 1, -1 })
        {
            doubleQuat yaw = sy > 0 ? doubleQuat.Identity : Yaw(Math.PI), arm = doubleQuat.Concatenate(AboutX(0.17), yaw);
            double3 pivot = new(0, sy * 0.30, 0.46);
            d.Elements.Add(Asm("arm", G.MineArm, pivot, Item.None, Tool.Driver, 8, new(1.05, sy * 0.75), 0, rot: arm));
            d.Elements.Add(Asm("drum", G.MineDrum, pivot + new double3(0, 0.56, 0).Transform(arm), Item.Beam, Tool.Driver, 10, new(0, sy * 1.65), 1, rot: yaw));
        }
        b.Stages.Add(d);
        var s = new StageDef { Name = "Systems", Info = "the battery, the wiring and the first start" };
        s.Elements.Add(Asm("battery", -1, default, Item.Battery, Tool.Driver, 10, new(-1.1, 0)));
        s.Elements.Add(Asm("wiring", -1, default, Item.Cable, Tool.Driver, 8, new(1.1, 0), 1));
        b.Stages.Add(s);
        return b;
    }

    private static Blueprint AsmProspector()
    {
        var b = new Blueprint
        {
            Id = "asm_prospector", Name = "Prospector rover (maps the ground)", HasPad = false, PadHalf = new double2(1.4, 1.4),
            Info = "Ground-penetrating radar, a neutron spectrometer and a core drill on four wire wheels: it sweeps a prospecting area and maps what the ground holds. Put together on the spot from printed parts, then it drives off by itself.",
        };
        var c = new StageDef { Name = "Rolling chassis", Info = "the chassis on a service stand, then its four wheels" };
        c.Elements.Add(Stand(G.ToolStand, 0, 0, new(-1.3, 0)));
        c.Elements.Add(Asm("chassis", G.MineProspector, default, Item.Beam, Tool.Welder, 14, new(-1.3, 0.1), 1, foot: new(0.65, 0.7)));
        int k = 0;
        foreach (int sx in new[] { -1, 1 })
            foreach (int sy in new[] { -1, 1 })
                c.Elements.Add(Asm("wheel", G.MineWheel, new double3(sx * 0.62, sy * 0.60, 0.25), k++ == 0 ? Item.Beam : Item.None, Tool.Driver, 6, new(sx * 1.35, sy * 0.6), 2));
        b.Stages.Add(c);
        var s = new StageDef { Name = "Instruments", Info = "the core drill, the solar deck, the battery, then the instruments wired up" };
        s.Elements.Add(Asm("core drill", G.MineDrill, new double3(0, 0.48, 1.14), Item.Beam, Tool.Driver, 10, new(0, 1.35)));
        s.Elements.Add(Asm("solar deck", -1, default, Item.KitSolar, Tool.Driver, 10, new(-1.3, 0)));
        s.Elements.Add(Asm("battery", -1, default, Item.Battery, Tool.Driver, 10, new(1.3, 0)));
        s.Elements.Add(Asm("radar and spectrometer wiring", -1, default, Item.Cable, Tool.Driver, 10, new(0, -1.35), 1));
        b.Stages.Add(s);
        return b;
    }

    // the truck's joints and the pose of its crane on the road: MiningDraw.Truck
    private static Blueprint AsmTruck()
    {
        var b = new Blueprint
        {
            Id = "asm_truck", Name = "Haul truck (20 t a load)", HasPad = false, PadHalf = new double2(3.0, 5.4),
            Info = "An autonomous 20 t hauler with its own crane. It loads under the bucket-wheel excavator or a T2 drill and tips into the refinery. Built where you place it, on stands, from printed beams and plates; then it drives off by itself.",
        };
        var c = new StageDef { Name = "Rolling chassis", Info = "the box frame on four service stands, then the six wire wheels" };
        foreach (int sx in new[] { -1, 1 }) foreach (int sy in new[] { -1, 1 }) c.Elements.Add(Stand(G.ToolStandHigh, sx * 0.62, sy * 1.28, new(sx * 1.95, sy * 1.28)));
        c.Elements.Add(Asm("frame", G.TruckBody, default, Item.Beam, Tool.Welder, 24, new(-2.3, 1.3), 1, foot: new(1.6, 3.8)));
        for (int i = 0; i < 3; i++) c.Elements.Add(Asm("frame beam", -1, default, Item.Beam, Tool.Welder, 18, new(i == 0 ? 2.3 : i == 1 ? -2.3 : 2.3, i == 0 ? 1.3 : -1.3), 1));
        foreach (double y in new[] { 2.55, 0.0, -2.55 })
            foreach (int sx in new[] { -1, 1 })
                c.Elements.Add(Asm("wheel", G.TruckWheel, new double3(sx * 1.275, y, 0.85), Item.Beam, Tool.Driver, 14, new(sx * 2.4, y), 2));
        b.Stages.Add(c);
        double3 hinge = new(0, -3.45, 1.17), crane = new(0, 2.35, 1.25);
        var bd = new StageDef { Name = "Tipping body", Info = "the 20 t body on its rear hinge" };
        bd.Elements.Add(Asm("body", G.TruckBed, hinge, Item.Plate, Tool.Welder, 22, new(-2.4, -1.4), high: true));
        for (int i = 0; i < 3; i++) bd.Elements.Add(Asm("body plate", -1, default, Item.Plate, Tool.Welder, 16, new(i == 1 ? -2.4 : 2.4, i == 0 ? -1.4 : i == 1 ? 0.6 : -2.6), 1, true));
        b.Stages.Add(bd);
        var cr = new StageDef { Name = "Crane", Info = "the crane: its column, the two booms with their rams, the grab" };
        double3 p1 = crane + new double3(0, 0.25, 1.15);
        doubleQuat q1 = AboutX(1.50), q2 = AboutX(-0.60);
        double3 p2 = p1 + new double3(0, 3.2, 0).Transform(q1), p3 = p2 + new double3(0, 2.8, 0).Transform(q2);
        cr.Elements.Add(Asm("crane column", G.TruckCraneTurret, crane, Item.Beam, Tool.Driver, 16, new(-2.4, 2.4), high: true));
        cr.Elements.Add(Asm("lower boom", G.TruckCraneBoom1, p1, Item.Beam, Tool.Driver, 14, new(2.4, 2.4), 1, true, q1));
        cr.Elements.Add(Asm("upper boom", G.TruckCraneBoom2, p2, Item.Beam, Tool.Driver, 14, new(-2.4, 3.6), 2, true, q2));
        cr.Elements.Add(Asm("grab", G.TruckGrab, p3, Item.None, Tool.Driver, 8, new(1.5, 5.9), 3, true));
        void Ram(string n, double3 a, double3 z, double x)
        {
            double3 d = z - a;
            double ang = Math.Atan2(d.Z, d.Y);
            cr.Elements.Add(Asm(n, G.TruckRamBarrel, a, Item.None, Tool.Driver, 6, new(x, 2.6), 3, true, AboutX(ang)));
            cr.Elements.Add(Asm(n + " rod", G.TruckRamRod, z, Item.None, Tool.Driver, 4, new(x, 3.3), 3, true, AboutX(ang + Math.PI)));
        }
        Ram("lift ram", crane + new double3(0, 0.36, 0.42), p1 + new double3(0, 1.05, -0.26).Transform(q1), -2.4);
        Ram("knuckle ram", p1 + new double3(0, 2.35, 0.26).Transform(q1), p2 + new double3(0, -0.42, 0.20).Transform(q2), 2.4);
        b.Stages.Add(cr);
        var s = new StageDef { Name = "Power", Info = "two T2 battery modules, the cables and the first start" };
        s.Elements.Add(Asm("battery module", -1, default, Item.BatteryT2, Tool.Driver, 16, new(-2.3, 3.2)));
        s.Elements.Add(Asm("battery module", -1, default, Item.BatteryT2, Tool.Driver, 16, new(2.3, 3.2)));
        s.Elements.Add(Asm("cables", -1, default, Item.Cable, Tool.Driver, 10, new(-2.4, 0), 1));
        s.Elements.Add(Asm("cables", -1, default, Item.Cable, Tool.Driver, 10, new(2.4, 0), 1));
        b.Stages.Add(s);
        return b;
    }

    // the excavator's joints: MiningDraw.BucketWheel, at rest (Machine: slew 0, boom -0.18, discharge 0.9 pi)
    private static Blueprint AsmBwe()
    {
        var b = new Blueprint
        {
            Id = "asm_bwe", Name = "Bucket-wheel excavator (240 t/h)", HasPad = false, PadCentre = new double2(0, 3.5), PadHalf = new double2(5.0, 15.5),
            Info = "The big digger: its wheel sweeps the mine zone and its discharge boom fills the haul trucks. Fed by cable from the grid. A long job for the Optimus: leave it 31 m of flat ground, then it crawls off by itself.",
        };
        var c = new StageDef { Name = "Crawler", Info = "the two tracks on their frame" };
        c.Elements.Add(Asm("crawler", G.BweCrawler, default, Item.Beam, Tool.Welder, 30, new(-4.1, 0), foot: new(3.25, 3.7)));
        foreach (var (x, y) in new[] { (4.1, 0.0), (-4.1, 2.4), (4.1, 2.4), (-4.1, -2.4), (4.1, -2.4) }) c.Elements.Add(Asm("track beam", -1, default, Item.Beam, Tool.Welder, 20, new(x, y), 1));
        b.Stages.Add(c);
        double3 sup = new(0, 0, 2.6);
        var u = new StageDef { Name = "Superstructure", Info = "the slewing deck, its mast and its counterweight" };
        u.Elements.Add(Asm("slewing deck", G.BweSuper, sup, Item.Beam, Tool.Welder, 30, new(-4.1, 0.6), high: true));
        foreach (var (x, y) in new[] { (4.1, 0.6), (-4.1, -1.6), (4.1, -1.6), (-1.5, -4.7) }) u.Elements.Add(Asm("mast beam", -1, default, Item.Beam, Tool.Welder, 20, new(x, y), 1, true));
        foreach (int sx in new[] { -1, 1 }) u.Elements.Add(Asm("counterweight plate", -1, default, Item.Plate, Tool.Welder, 18, new(sx * 1.6, -5.4), 1, true));
        b.Stages.Add(u);
        doubleQuat qb = AboutX(-0.18);
        double3 boom = sup + new double3(0, 2.2, 2.4);
        var w = new StageDef { Name = "Wheel boom", Info = "the 14 m boom, then the bucket wheel on its end" };
        w.Elements.Add(Asm("wheel boom", G.BweBoom, boom, Item.Beam, Tool.Welder, 26, new(-2.6, 7.0), high: true, rot: qb));
        foreach (var (x, y) in new[] { (2.8, 7.0), (-2.6, 11.0), (2.8, 11.0) }) w.Elements.Add(Asm("boom beam", -1, default, Item.Beam, Tool.Welder, 18, new(x, y), 1, true));
        w.Elements.Add(Asm("bucket wheel", G.BweWheel, boom + new double3(0, 14.0, 0).Transform(qb), Item.Beam, Tool.Driver, 26, new(-1.9, 16.0), 2, true));
        foreach (int sx in new[] { -1, 1 }) w.Elements.Add(Asm("buckets", -1, default, Item.Plate, Tool.Welder, 18, new(sx * 1.9, sx < 0 ? 17.4 : 16.4), 3, true));
        b.Stages.Add(w);
        var di = new StageDef { Name = "Discharge boom", Info = "the boom that fills the trucks" };
        di.Elements.Add(Asm("discharge boom", G.BweDischarge, sup + new double3(0, -1.6, 1.2), Item.Beam, Tool.Welder, 24, new(-3.4, -6.4), high: true, rot: doubleQuat.Concatenate(AboutX(0.17), Yaw(Math.PI * 0.9))));
        foreach (var (x, y) in new[] { (-0.6, -7.4), (-4.2, -9.0) }) di.Elements.Add(Asm("conveyor beam", -1, default, Item.Beam, Tool.Welder, 18, new(x, y), 1, true));
        b.Stages.Add(di);
        var s = new StageDef { Name = "Power and control", Info = "the trailing cable, the control module and the first start" };
        s.Elements.Add(Asm("control and backup battery", -1, default, Item.BatteryT2, Tool.Driver, 18, new(-4.1, -0.6)));
        foreach (var (x, y) in new[] { (4.1, -0.6), (-4.1, 1.8), (4.1, 1.8), (0.0, -4.7) }) s.Elements.Add(Asm("power cable", -1, default, Item.Cable, Tool.Driver, 10, new(x, y), 1));
        b.Stages.Add(s);
        return b;
    }
}
