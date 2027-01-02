using System;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.MarsBase;
using Fg = KittenJeb.Game.MarsBase.FarmGeo;
using M = KittenJeb.Game.MarsBase.MarsSite;
using G = KittenJeb.Game.Base.BaseGeo;

namespace KittenJeb.Game.Base;

/// <summary>
/// Mars' fuel farm, level 2 (user 01-01-2027: "la lvl2... refuelear casi una ship en 1 dia, tiene su propia cabeza minera que extrae el hielo infinito... casi una industria entera"). Three lines of
/// machines on one pipe rack: an ice well, a row of air coolers, a stack of electrolysis cells and a methane column each; the water works, the cold box, the tanks, the switchgear and the flare are
/// shared. It works from the first line on; the other two are put in while it runs. Model: tools/mars/farm.py. What it does: MarsBase/MarsWorks.cs; what moves: MarsBase/FuelFarmFx.cs.
/// </summary>
internal static partial class BaseCatalog
{
    public const string FarmWired = "Wiring", FarmSecond = "Second line", FarmThird = "Third line";

    private static Blueprint FuelFarmBp()
    {
        var b = new Blueprint
        {
            Id = MarsWorks.FarmId, Name = "Fuel farm, level 2 (methane and oxygen)", Consumer = true, Flexible = true,
            Info = "A small petrochemical works: its own ice wells, air coolers, electrolysis cells, methane columns, cold box and tanks on one pipe rack. Three lines of 20 MW: with all of them, 288 t of propellant a day, nearly a ship. The first line runs as soon as it is wired; the other two go in while it works. Pipe it to the big spherical tanks, or let a refuelling robot draw from it.",
            PadCentre = new double2(0, 0), PadHalf = new double2(17.2, 24.6),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf, 1.8));
        var r = new StageDef { Name = "Pipe rack", Info = "eight frames down the middle, the beams between them, the bridge for the cables" };
        for (int i = 0; i < Fg.Frames.Length; i++)
            r.Elements.Add(new ElementDef { Name = "rack frame", Model = M.Fbent, At = new double3(0, Fg.Frames[i], 0), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 18, Spot = new double3(0, Fg.Frames[i] - 1.1, 0) });
        for (int i = 0; i + 1 < Fg.Frames.Length; i++)
            r.Elements.Add(new ElementDef { Name = "rack beams", Model = M.Fspan, At = new double3(0, Fg.Frames[i], 0), Scale = new double3(1, Fg.Frames[i + 1] - Fg.Frames[i], 1), Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 14, Spot = new double3(0, (Fg.Frames[i] + Fg.Frames[i + 1]) / 2, 0), High = true, Order = 1 });
        r.Elements.Add(new ElementDef { Name = "cross beams", Model = M.Fmid, At = double3.Zero, Tool = Tool.Welder, Work = Work.Weld, Seconds = 30, Spot = new double3(0, 1, 0), High = true, Order = 2 });
        b.Stages.Add(r);
        var c = new StageDef { Name = "Works", Info = "what the three lines share: water, cold box, tanks, air intake, reactor tower, switchgear, control room, flare" };
        foreach (string u in new[] { "TANKO", "TANKC", "COLD", "REACT", "AIRF", "WATER", "FLARE", "SUB", "CTRL" }) c.Elements.Add(FarmUnit(u));
        c.Elements.Add(new ElementDef { Name = "cable bridge", Model = M.Fbridge, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 20, Spot = new double3(-2.7, 0.6, 0), High = true, Order = 1 });
        b.Stages.Add(c);
        var l = new StageDef { Name = "First line", Info = "the first well, its air coolers, its cells and its methane column" };
        foreach (Fg.Unit u in Fg.Units.Where(u => u.Line == 1 && u.Id.EndsWith('1') || u.Id == "WELLA")) l.Elements.Add(FarmUnit(u.Id));
        b.Stages.Add(l);
        var p = new StageDef { Name = "Pipes", Info = "gases, water, cold liquids and the flare's lines on the rack, each welded to its flanges" };
        foreach (var (name, model, y) in new[] { ("gas lines", M.Flgas, -2.0), ("water lines", M.Flwat, 12.5), ("cold lines", M.Flcry, -13.0), ("flare lines", M.Flfla, -17.0), ("outlets", M.Fouts, -20.0) })
            p.Elements.Add(new ElementDef { Name = name, Model = model, At = double3.Zero, Needs = Item.PipeSection, Tool = Tool.Welder, Work = Work.Weld, Seconds = 40, Spot = new double3(0, y, 0), High = true });
        b.Stages.Add(p);
        var w = new StageDef { Name = FarmWired, Info = "a cable from the switchgear to every machine, then the junction: the first line runs" };
        w.Elements.Add(new ElementDef { Name = "cables", Model = M.Fwire1, At = double3.Zero, Needs = Item.Cable, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 45, Spot = new double3(0, 4.4, 0), High = true });
        w.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = Fg.Junction, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 8, Spot = Fg.Junction + new double3(0.8, 0, 0), Order = 1 });
        b.Stages.Add(w);
        for (int n = 2; n <= 3; n++)
        {
            var s = new StageDef { Name = n == 2 ? FarmSecond : FarmThird, Info = $"{(n == 2 ? "a second" : "a third")} well, coolers, cells and column beside the running ones, piped and wired: 20 MW more" };
            foreach (Fg.Unit u in Fg.Units.Where(u => u.Line == n)) s.Elements.Add(FarmUnit(u.Id));
            s.Elements.Add(new ElementDef { Name = "its pipes", Model = n == 2 ? M.Flin2 : M.Flin3, At = double3.Zero, Needs = Item.PipeSection, Tool = Tool.Welder, Work = Work.Weld, Seconds = 40, Spot = new double3(0, n == 2 ? 6.5 : 0.5, 0), High = true, Order = 1 });
            s.Elements.Add(new ElementDef { Name = "its cables", Model = n == 2 ? M.Fwire2 : M.Fwire3, At = double3.Zero, Needs = Item.Cable, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 30, Spot = new double3(0, n == 2 ? 4.4 : -1.0, 0), High = true, Order = 2 });
            b.Stages.Add(s);
        }
        b.Ports.Add(new PortDef("oxygen outlet", Fg.LoxPort, -Math.PI / 2, Fluid.LOX, PortDir.Out, "Pipes"));
        b.Ports.Add(new PortDef("methane outlet", Fg.Ch4Port, -Math.PI / 2, Fluid.LCH4, PortDir.Out, "Pipes"));
        b.Ports.Add(new PortDef("water outlet", Fg.WaterPort, Math.PI, Fluid.Water, PortDir.Out, "Pipes"));
        return b;
    }

    private static ElementDef FarmUnit(string id)
    {
        Fg.Unit u = Fg.Units.First(x => x.Id == id);
        string name = id switch { "AIRF" => "air intake", "WATER" => "water works", "REACT" => "reactor tower", "COLD" => "cold box", "TANKO" => "oxygen tank", "TANKC" => "methane tank", "FLARE" => "flare", "SUB" => "switchgear", "CTRL" => "control room",
            _ => id[..2] switch { "WE" => "ice well", "AI" => "air coolers", "EL" => "electrolysis cells", _ => "methane column" } };
        // from the lane under the rack, clear of its frames (the crate is laid down half a metre behind the robot); the three that stand further out, from their own side of the pad
        double y = u.Y; while (Fg.Frames.Any(f => Math.Abs(f - y) < 1.0 || Math.Abs(f - y + 0.45) < 1.0)) y += 0.25;
        double3 spot = id switch { "FLARE" => new double3(10.2, -19.5, 0), "SUB" => new double3(-15.2, 9.3, 0), "CTRL" => new double3(-14.2, 14.7, 0), _ => new double3(u.X > 0 ? 2.2 : -2.7, y, 0) };
        return new ElementDef { Name = name, Model = u.Model, At = new double3(u.X, u.Y, 0), Rot = Yaw(u.Turned ? Math.PI : 0), Needs = Item.FarmModule, Work = Work.Place, Seconds = 30, Spot = spot };
    }
}
