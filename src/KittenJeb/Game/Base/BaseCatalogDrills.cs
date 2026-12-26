using Brutal.Numerics;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.DrillLayout;

namespace KittenJeb.Game.Base;

/// <summary>The surface drills and the water splitter (user 12-23, docs/DRILLS.md): how the Optimus build them. Places from DrillLayout
/// (tools/hls/blender/drill_props.py).</summary>
internal static partial class BaseCatalog
{
    private static Blueprint DrillT1()
    {
        var b = new Blueprint
        {
            Id = "drill_t1", Name = "Surface drill T1 (0.5 t/h, all materials)", Consumer = true,
            Info = "A percussive rotary drill on its own mast. It brings up everything the ground holds - iron, titanium, aluminium and silicon, and the ice - richer than an excavator's scoop. "
                 + "Its slider gives one of them up to half of the output. It only goes on a hole where a kitten has taken a core. Mini haulers carry its ore to the refinery; its water leaves by pipe or in bottles.",
            PadCentre = L.T1Pad, PadHalf = L.T1PadHalf,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var fr = new StageDef { Name = "Frame", Info = "the base frame over the core hole, then the mast stood up on it" };
        fr.Elements.Add(T2E("base frame", G.Drill1Base, new(0, 0), Item.Beam, Tool.Welder, Work.Weld, 16, new(0.2, -1.75), 0.8, 0.8));
        ElementDef mast = T2E("mast", G.Drill1Mast, new(0, 0), Item.Beam, Tool.Driver, Work.Bolt, 18, new(-0.2, 1.65), order: 1);
        mast.High = true;
        fr.Elements.Add(mast);
        b.Stages.Add(fr);
        var dr = new StageDef { Name = "Drill", Info = "the drill head, the screw lift and the ore bin with its chute" };
        dr.Elements.Add(T2E("drill head", -1, new(0, 0), Item.Beam, Tool.Driver, Work.Bolt, 16, new(0.3, -1.75)));        // drawn on its mast, moving (MiningDrawDrills)
        dr.Elements.Add(T2E("screw lift", G.Drill1Lift, new(0, 0), Item.Beam, Tool.Welder, Work.Weld, 12, new(1.0, 1.55)));
        dr.Elements.Add(T2E("ore bin", G.Drill1Bin, L.T1Bin, Item.Plate, Tool.Welder, Work.Weld, 16, new(2.0, -1.45), 0.7, 0.7, 1));
        b.Stages.Add(dr);
        var sy = new StageDef { Name = "Systems", Info = "the power cabinet, the ice melter with its water tank, the bottle dispenser, the junction" };
        sy.Elements.Add(T2E("power cabinet", G.Drill1Power, L.T1Power, Item.Battery, Tool.Driver, Work.Bolt, 12, new(-1.95, 2.35), 0.5, 0.35));
        sy.Elements.Add(T2E("ice melter and water tank", G.Drill1Water, L.T1Water, Item.PipeSection, Tool.Welder, Work.Weld, 16, new(-3.0, 0.75), 0.7, 0.45));
        sy.Elements.Add(T2E("bottle dispenser", G.DrillDispWater, L.T1Disp, Item.Plate, Tool.Driver, Work.Bolt, 10, new(-1.8, -2.3), 0.55, 0.35, 1));
        sy.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(L.T1Junction.X, L.T1Junction.Y, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(-0.2, 2.2, 0.05), Order = 1 });
        b.Stages.Add(sy);
        b.Ports.Add(new PortDef("water outlet", new double3(L.T1Port.X, L.T1Port.Y, 0), System.Math.PI, Fluid.Water, PortDir.Out, "Systems"));
        return b;
    }

    private static Blueprint DrillT2()
    {
        var b = new Blueprint
        {
            Id = "drill_t2", Name = "Deep drill T2 (24 t/h, all materials)", Consumer = true,
            Info = "Three counter-turning strings under a 10 m tower, 30 m down: nearly fifty times a T1. The same slider, the same core hole, but the haul trucks load under its 30 t silo and take the ore to the refinery T2.",
            PadCentre = L.T2Pad, PadHalf = L.T2PadHalf,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var fd = new StageDef { Name = "Foundations", Info = "sintered footings under the tower and the silo" };
        foreach (var (x, y) in new[] { (-1.5, -1.7), (1.5, -1.7), (4.2, -1.9), (6.0, -1.9) })
            fd.Elements.Add(new ElementDef { Name = "footing", Model = -1, At = new double3(x, y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(x, y - 0.7, 0.05) });
        b.Stages.Add(fd);
        var tw = new StageDef { Name = "Tower", Info = "the base, then the lattice tower" };
        tw.Elements.Add(T2E("drill base", G.Drill2Base, new(0, 0), Item.Beam, Tool.Welder, Work.Weld, 24, new(0.4, -2.9), 1.8, 1.5));
        for (int i = 0; i < 4; i++)
        {
            ElementDef e = T2E(i == 0 ? "tower" : "tower bracing", i == 0 ? G.Drill2Tower : -1, new(0, 0), Item.Beam, Tool.Welder, Work.Weld, 20, new(i < 2 ? -1.6 + i * 3.2 : -1.2 + (i - 2) * 2.4, i < 2 ? -3.0 : 2.6), order: i == 0 ? 1 : 2);
            e.High = true;
            tw.Elements.Add(e);
        }
        b.Stages.Add(tw);
        var dr = new StageDef { Name = "Drill", Info = "the triple head, the bucket elevator and the 30 t silo with its truck chute" };
        dr.Elements.Add(T2E("triple drill head", -1, new(0, 0), Item.Beam, Tool.Driver, Work.Bolt, 24, new(-0.6, -3.0)));
        dr.Elements.Add(T2E("drill strings", -1, new(0, 0), Item.Beam, Tool.Driver, Work.Bolt, 20, new(1.0, -3.0), order: 1));
        dr.Elements.Add(T2E("bucket elevator", G.Drill2Elev, L.T2Elev, Item.Beam, Tool.Welder, Work.Weld, 20, new(2.9, -1.9), 0.55, 0.7));
        dr.Elements.Add(T2E("silo", G.Drill2Silo, L.T2Silo, Item.Plate, Tool.Welder, Work.Weld, 26, new(5.1, -2.3), 1.45, 1.45));
        dr.Elements.Add(T2E("silo plates", -1, L.T2Silo, Item.Plate, Tool.Welder, Work.Weld, 20, new(5.1, 2.3), order: 1));
        dr.Elements.Add(T2E("silo plates", -1, L.T2Silo, Item.Plate, Tool.Welder, Work.Weld, 20, new(3.4, 2.2), order: 1));
        b.Stages.Add(dr);
        var sy = new StageDef { Name = "Systems", Info = "the power house, the ice melter with its 3 t tank, the bottle dispenser, the junction" };
        sy.Elements.Add(T2E("power house", G.Drill2Power, L.T2Power, Item.Battery, Tool.Driver, Work.Bolt, 20, new(-3.75, 3.7), 1.35, 0.95));
        sy.Elements.Add(T2E("ice melter and water tank", G.Drill2Water, L.T2Water, Item.PipeSection, Tool.Welder, Work.Weld, 22, new(-5.5, 0.4), 1.3, 0.9));
        sy.Elements.Add(T2E("water line", -1, L.T2Water, Item.PipeSection, Tool.Welder, Work.Weld, 12, new(-1.8, -1.9), order: 1));
        sy.Elements.Add(T2E("bottle dispenser", G.DrillDispWater, L.T2Disp, Item.Plate, Tool.Driver, Work.Bolt, 10, new(-3.6, -3.75), 0.55, 0.35, 1));
        sy.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(L.T2Junction.X, L.T2Junction.Y, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(-1.0, 3.6, 0.05), Order = 1 });
        b.Stages.Add(sy);
        b.Ports.Add(new PortDef("water outlet", new double3(L.T2Port.X, L.T2Port.Y, 0), System.Math.PI, Fluid.Water, PortDir.Out, "Systems"));
        return b;
    }

    private static Blueprint SplitterBp()
    {
        var b = new Blueprint
        {
            Id = "splitter", Name = "Water splitter (oxygen and hydrogen)", Consumer = true,
            Info = "Electrolysis: water in, liquid oxygen and liquid hydrogen out, each by its own pipe. Without pipes, each has a small dispenser that fills bottles. Eight of every nine kilos of water are oxygen.",
            PadCentre = L.SpPad, PadHalf = L.SpPadHalf,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var fr = new StageDef { Name = "Frame", Info = "the skid everything stands on" };
        fr.Elements.Add(T2E("skid", G.SepBase, new(0, 0), Item.Beam, Tool.Welder, Work.Weld, 18, new(-0.6, -1.5), 2.7, 0.9));
        b.Stages.Add(fr);
        var pr = new StageDef { Name = "Process", Info = "the water tank and purifier, the electrolyser stack, the gas driers, the liquefier" };
        pr.Elements.Add(T2E("feed tank and purifier", G.SepFeed, L.SpFeed, Item.PipeSection, Tool.Driver, Work.Bolt, 16, new(-2.0, -1.4)));
        pr.Elements.Add(T2E("electrolyser stack", G.SepStack, L.SpStack, Item.AnodeSet, Tool.Driver, Work.Bolt, 18, new(-0.4, -1.4)));
        pr.Elements.Add(T2E("gas driers", G.SepGas, L.SpGas, Item.PipeSection, Tool.Welder, Work.Weld, 16, new(0.9, -1.4)));
        pr.Elements.Add(T2E("liquefier and cold tanks", G.SepCold, L.SpCold, Item.PipeSection, Tool.Welder, Work.Weld, 20, new(2.9, 1.6)));
        b.Stages.Add(pr);
        var sy = new StageDef { Name = "Systems", Info = "the three bottle dispensers, the lines to the ports, the junction" };
        int[] disp = { G.DrillDispWater, G.DrillDispO2, G.DrillDispH2 };
        string[] names = { "water dispenser", "oxygen dispenser", "hydrogen dispenser" };
        for (int i = 0; i < 3; i++) sy.Elements.Add(T2E(names[i], disp[i], L.SpDisp[i], Item.Plate, Tool.Driver, Work.Bolt, 10, new(L.SpDisp[i].X + 0.15, -3.05), 0.55, 0.35));
        sy.Elements.Add(T2E("lines to the ports", -1, new(0, 0), Item.PipeSection, Tool.Welder, Work.Weld, 14, new(3.0, -1.3), order: 1));
        sy.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(L.SpJunction.X, L.SpJunction.Y, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(0.7, 2.2, 0.05), Order = 1 });
        b.Stages.Add(sy);
        b.Ports.Add(new PortDef("water inlet", new double3(-3.30, 0.15, 0), System.Math.PI, Fluid.Water, PortDir.In, "Systems"));
        b.Ports.Add(new PortDef("oxygen outlet", new double3(3.30, -0.12, 0), 0, Fluid.LOX, PortDir.Out, "Systems"));
        b.Ports.Add(new PortDef("hydrogen outlet", new double3(3.30, 0.78, 0), 0, Fluid.LH2, PortDir.Out, "Systems"));
        return b;
    }
}
