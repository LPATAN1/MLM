using System;
using Brutal.Numerics;
using KittenJeb.Game.MarsBase;
using M = KittenJeb.Game.MarsBase.MarsSite;
using G = KittenJeb.Game.Base.BaseGeo;

namespace KittenJeb.Game.Base;

/// <summary>
/// What is built on Mars (user 01-01-2027, docs/MARTE.md): the propellant plant, the robot that plugs into the ship, the landing pad of melted ground and the radioisotope generator.
/// The machines come from the Earth in crates, in a supply container; the pad is made of Mars itself. Models: tools/mars/msite.py. What they do: MarsBase/MarsWorks.cs, MarsSqd.cs.
/// </summary>
internal static partial class BaseCatalog
{
    public const double RtgW = 2400;
    public static bool IsMars(string id) => id is "mars_plant" or MarsWorks.FarmId or "mars_sqd" or "mars_pad";
    public static bool Crated(Item i) => i is Item.MarsModule or Item.MarsSqd or Item.MarsRtg or Item.FarmModule;

    /// <summary>Why this cannot be built on that world; null: it can.</summary>
    public static string? WrongWorld(string id, string body) => IsMars(id) && body != "Mars" ? id is "mars_plant" or MarsWorks.FarmId ? "it takes its carbon dioxide from the air of Mars: only there" : "made for Mars: only there" : null;

    private static void AddMars()
    {
        Blueprints["mars_plant"] = MarsPlantBp();
        Blueprints[MarsWorks.FarmId] = FuelFarmBp();
        Blueprints["mars_sqd"] = MarsSqdBp();
        Blueprints["mars_pad"] = MarsPadBp();
        Blueprints["mars_rtg"] = MarsRtgBp();
    }

    private static Blueprint MarsPlantBp()
    {
        var b = new Blueprint
        {
            Id = "mars_plant", Name = "Propellant plant (methane and oxygen)", Consumer = true, Flexible = true,
            Info = "Mars' air is carbon dioxide and there is ice under the ground: this plant turns both into liquid methane and liquid oxygen, what the ship burns. It runs on the power the rest of the base does not use. A refuelling robot near it takes the propellant to the ship: the ship is its tank.",
            PadCentre = new double2(0, -0.3), PadHalf = new double2(5.8, 8.2),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var u = new StageDef { Name = "Units", Info = "its five units brought from the stockpile on pallet jacks and stood on their feet" };
        string[] names = { "air intake", "reactors", "ice well", "tanks", "cold box" };
        for (int i = 0; i < M.Units.Length; i++)
        {
            var (model, y, side) = M.Units[i];
            u.Elements.Add(new ElementDef { Name = names[i], Model = model, At = new double3(side * M.UnitOff, y, 0), Rot = Yaw(side > 0 ? 0 : Math.PI), Needs = Item.MarsModule, Work = Work.Place, Seconds = 25, Spot = new double3(side * 5.25, y, 0) });
        }
        b.Stages.Add(u);
        var l = new StageDef { Name = "Pipes", Info = "the rack over the lane, its pipes welded to the units, then the junction" };
        l.Elements.Add(new ElementDef { Name = "pipe rack", Model = M.Lines, At = double3.Zero, Tool = Tool.Welder, Work = Work.Weld, Seconds = 60, Spot = new double3(0, 7.2, 0) });
        l.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(5.0, 7.1, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 8, Spot = new double3(4.3, 7.1, 0), Order = 1 });
        b.Stages.Add(l);
        // its pipe ports, past the tanks' end (428: it had none, so no pipe could start at it)
        b.Ports.Add(new PortDef("oxygen outlet", new double3(-4.4, -7.6, 0), -Math.PI / 2, Fluid.LOX, PortDir.Out, "Pipes"));
        b.Ports.Add(new PortDef("methane outlet", new double3(-1.6, -7.6, 0), -Math.PI / 2, Fluid.LCH4, PortDir.Out, "Pipes"));
        return b;
    }

    private static Blueprint MarsSqdBp()
    {
        var b = new Blueprint
        {
            Id = "mars_sqd", Name = "Refuelling robot (quick disconnect)", Consumer = true,
            Info = "A station with a robot on eight wheels. Ask it to connect: it drives round to the ship's own refuelling port, puts its feet down, lifts its head to the port's height and plugs in. What the propellant plants make goes straight into the ship. Place it 20 to 90 m from where ships land, and within 150 m of a plant.",
            PadCentre = new double2(0, 0), PadHalf = new double2(3.0, 4.6),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var st = new StageDef { Name = "Station", Info = "the station out of its crate, set on the pad" };
        st.Elements.Add(new ElementDef { Name = "station", Model = M.Dock, At = new double3(0, MarsSqd.DockY, 0), Needs = Item.MarsSqd, Work = Work.Place, Seconds = 25, Spot = new double3(0, -0.1, 0) });
        b.Stages.Add(st);
        var r = new StageDef { Name = "Robot", Info = "the robot unfolded and its hoses joined, then the junction" };
        r.Elements.Add(new ElementDef { Name = "robot", At = new double3(0, MarsSqd.RestY, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 45, Spot = new double3(1.7, MarsSqd.RestY, 0) });
        r.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(-2.5, -4.1, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 8, Spot = new double3(-1.8, -4.1, 0), Order = 1 });
        b.Stages.Add(r);
        // behind each of its two valve trains; a little sunk, its foot goes under the station's slab
        b.Ports.Add(new PortDef("oxygen inlet", new double3(1.0, -4.1, -0.015), -Math.PI / 2, Fluid.LOX, PortDir.In, "Station"));
        b.Ports.Add(new PortDef("methane inlet", new double3(-1.1, -4.1, -0.015), -Math.PI / 2, Fluid.LCH4, PortDir.In, "Station"));
        return b;
    }

    private static Blueprint MarsPadBp()
    {
        const double R = 18.6;
        var b = new Blueprint
        {
            Id = "mars_pad", Name = "Mars landing pad (melted ground)", LandingPad = true, PadRaise = 0.5, PadRound = true, DeckR = M.PadR,
            Info = "The ground of Mars melted into glass slab by slab, 28 m across, inside a wall of bags that stops the stones the engines throw. It needs nothing from the Earth: only robots with welders, and time. Once built it is a landing site: pick it in the MARS tab or from orbit.",
            PadCentre = new double2(0, 0), PadHalf = new double2(R, R),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var d = new StageDef { Name = "Deck", Info = "eighteen slabs melted where they lie, with the landing marks fused in: the middle, then the ring" };
        for (int k = 0; k < 18; k++)
        {
            bool inner = k < 6;
            int i = inner ? k : k - 6;
            // the slab's middle: the models' own frame (y ahead, z to the left) in the base's
            double a = (i + 0.5) * 2 * Math.PI / (inner ? 6 : 12), rr = inner ? 3.8 : 10.0;
            d.Elements.Add(new ElementDef { Name = inner ? "slab, middle" : "slab, ring", Model = (inner ? M.Padin0 : M.Padout0) + i, At = new double3(0, 0, -0.085), Tool = Tool.Welder, Work = Work.Weld, Seconds = 16,
                Spot = new double3(-rr * Math.Sin(a), rr * Math.Cos(a), 0.05), Order = inner ? 0 : 1 });
        }
        b.Stages.Add(d);
        var w = new StageDef { Name = "Wall", Info = "bags filled with the ground around, stacked round the pad with a way in on one side, then the beacons" };
        for (int k = 0; k < 24; k++)
        {
            if (k is 5 or 6 or 7) continue;                  // the way in, on -Y
            double a = k * Math.PI / 12;
            w.Elements.Add(new ElementDef { Name = "wall", Model = M.Berm, At = double3.Zero, Rot = Yaw(a), Work = Work.Place, Seconds = 9, Spot = new double3(-15.7 * Math.Cos(a), -15.7 * Math.Sin(a), 0.05) });
        }
        for (int k = 0; k < 8; k++)
        {
            double a = k * Math.PI / 4 + Math.PI / 8;
            var at = new double3(-14.9 * Math.Cos(a), -14.9 * Math.Sin(a), 0);
            w.Elements.Add(new ElementDef { Name = "beacon", Model = M.Beacon, At = at, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 4, Spot = at * 0.95, Order = 1 });
        }
        b.Stages.Add(w);
        return b;
    }

    private static Blueprint MarsRtgBp()
    {
        var b = new Blueprint
        {
            Id = "mars_rtg", Name = "Radioisotope generator (2.4 kWe)", Power = RtgW, Steady = true, HasPad = false,
            Info = "Six plutonium heaters with their fins on one frame. It gives 2.4 kW day and night, in any dust storm: enough to keep a habitat and the robots alive, not to make propellant.",
            PadCentre = new double2(0, 0), PadHalf = new double2(1.5, 1.8),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        var d = new StageDef { Name = "Set down", Info = "the generator brought on a pallet jack and stood on its feet, then the junction" };
        d.Elements.Add(new ElementDef { Name = "generator", Model = M.Rtg, At = double3.Zero, Needs = Item.MarsRtg, Work = Work.Place, Seconds = 15, Spot = new double3(0, -1.9, 0) });
        d.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(1.9, 1.3, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 8, Spot = new double3(2.6, 1.3, 0), Order = 1 });
        b.Stages.Add(d);
        return b;
    }
}
