using System;
using System.Collections.Generic;
using Brutal.Numerics;
using G = KittenJeb.Game.Base.BaseGeo;

namespace KittenJeb.Game.Base;

/// <summary>What a stockpile holds (docs/BASE_BUILDING.md). Phase 1-3 uses the parts; the sacks are there for mining and smelting (phase 4).</summary>
internal enum Item { None, Beam, Plate, Footing, KitAirlock, KitSystems, KitInterior, KitSolar, SackRegolith, SackIron, Battery, Cable, PadTiles, IronCrate, TiO2Crate, AnorthiteCrate, O2Bottle, H2Bottle, WaterBottle, IngotFe, IngotAl, IngotTi, IngotSi, FeedCrate, PvModule, BatteryT2, IngotAlSi, SodiumLamp, PipeSection, Refractory, AnodeSet, PvCassette, FuelCanister, BatteryT3, MiniReactor, Hauler, FoodCrate, MarsModule, MarsSqd, MarsRtg, FarmModule, IngotCu }

/// <summary>The Optimus' tools, kept on the racks of their crates (user 11-10).</summary>
internal enum Tool { None, Surveyor, Mallet, Compactor, Driver, Welder, Pick, Shovel, PalletJack }

/// <summary>How a robot works (OptimusAnim's work poses): which tool, which motion.</summary>
internal enum Work { None, Survey, Stake, Compact, Bolt, Weld, Place, Test, Rack, Cable }

/// <summary>Which stockpile an item goes to.</summary>
internal enum ZoneKind { Raw, Processed, Parts }

internal sealed record ItemDef(Item Id, string Name, int Model, double MassKg, ZoneKind Zone, int PerSlot, bool Shoulder, string Made);

internal sealed record ToolDef(Tool Id, string Name, int Model, int PerCrate);

/// <summary>One thing to do on a site: a model put somewhere (or a job with none, as a lane of compaction), what it takes and how long.
/// Local frame of the site: X across, Y along, Z up, origin on the floor at the site's middle. Order: within a stage, an element waits for every
/// element of a lower order (the tripod before the stakes). To: a compaction lane's other end (the robot walks it while working).</summary>
internal sealed class ElementDef
{
    public int Model = -1;
    public double3 At;
    public doubleQuat Rot = doubleQuat.Identity;
    public double3 Scale = new(1, 1, 1);
    public Item Needs;
    public Tool Tool;
    public Work Work;
    public double Seconds = 5;
    public double3 Spot;                 // where the robot stands
    public double3? To;                  // compaction: the lane's end
    public int Order;
    public bool High;                    // over its head: arms up
    public double2 Foot;                 // a machine module's footprint (half sizes, local): the robots walk round it (Nav)
    public bool Temporary;               // gone once its stage is done (the tripod) - or, for survey stakes of a building, once the ground is done
    public string Name = "";
    /// <summary>T2 solar mast (11-14): 1 = in the mast's stack (bottom-jacked: drawn lowered by the sections still to come), 2 = in the array
    /// (hoisted row by row as it is built); Track: turns about the site's Z with the array after the Sun once the mast is complete.</summary>
    public int Lift;
    public bool Track;
    /// <summary>Done by a delivery from the cargo, not by a robot (the T4 reactor module set down on its cradle): never an open job.</summary>
    public bool Delivery;
}

internal sealed class StageDef
{
    public string Name = "";
    public string Info = "";
    public bool Ground;                  // the compaction stage: its lanes raise the pad
    public readonly List<ElementDef> Elements = new();
}

internal sealed class Blueprint
{
    public string Id = "", Name = "", Info = "";
    public double2 PadCentre, PadHalf;   // the compacted pad (and the survey stakes at its corners), local
    public bool HasPad = true;
    public bool Habitat;
    public double Power;                 // W it gives (solar) at full sun
    public double StorageJ;              // what it stores (battery bank)
    public bool LandingPad;              // a landing site for the ships (BasePads)
    public bool Consumer;                // takes power from the grid (the processing plant, MiningWorld)
    public bool Flexible;                // a consumer on the spare power only (sun the rest does not use, a battery over half full): the cell banks
    public bool PadRound;                // its pad round (radius PadHalf.X), not square
    /// <summary>Its pipe ports (user 11-17: every building that makes or takes a fluid has its own stub to hook to the pipe network; BaseFluids).</summary>
    public readonly List<PortDef> Ports = new();
    /// <summary>The cells of the MRE refinery T2 run on spare power only (as the cell banks), the rest of it is an ordinary consumer.</summary>
    public bool FlexPart;
    /// <summary>The T4 reactor (user 11-18): its electricity from its own state (Nuclear.GenW), not the sun.</summary>
    public bool Nuclear;
    /// <summary>The T3 reserve battery (11-20): charged like any store, but what it holds goes only to the critical loads (the reactor's heaters,
    /// pumps and controls, the cryocoolers, the habitats) - the refineries can never empty it (BasePower).</summary>
    public bool Steady;                  // 11-20: the mini reactor - its Power day and night, not the sun
    public bool Reserve;
    public double DeckR;                 // a landing pad's deck: its radius (0: the lunar pad's), under which its ground is not drawn
    public double PadRaise;              // a pad built up this far over the highest ground under it (a landing pad: a raised platform)
    public const double RampHalfW = 5.4 * BaseCatalog.PadK, RampRun = 7.0;   // a landing pad's cargo ramp on its -Y side: half width, run per metre of height
    public readonly List<StageDef> Stages = new();
}

internal static partial class BaseCatalog
{
    public static readonly ItemDef[] Items =
    {
        new(Item.None, "-", -1, 0, ZoneKind.Parts, 0, false, ""),
        new(Item.Beam, "Beam (lunar iron)", G.ItemBeam, 28, ZoneKind.Parts, 12, true, "lunar: iron (with a little meteoritic nickel) from ilmenite and the tailings' FeO"),
        new(Item.Plate, "Shell plate", G.ItemPlate, 42, ZoneKind.Parts, 8, false, "lunar: cast basalt from the refinery's tailings"),
        new(Item.Footing, "Basalt footing", G.ItemFooting, 120, ZoneKind.Parts, 8, false, "lunar: sintered regolith, smelter T1"),
        new(Item.KitAirlock, "Airlock kit", G.KitAirlock, 160, ZoneKind.Parts, 2, false, "lunar: iron frame and hatches, aluminium actuators, soft-metal seals in place of rubber - printer"),
        new(Item.KitSystems, "Systems kit", G.KitSystems, 90, ZoneKind.Parts, 2, false, "lunar: silicon power electronics (coarse chips), aluminium wiring, iron cores - printer"),
        new(Item.KitInterior, "Interior kit", G.KitInterior, 60, ZoneKind.Parts, 2, false, "lunar: aluminium, glass fibre"),
        new(Item.KitSolar, "Solar kit", G.KitSolar, 70, ZoneKind.Parts, 2, false, "lunar: silicon cells under tailings glass, aluminium conductors"),
        new(Item.SackRegolith, "Regolith (bag)", G.SackRaw, 900, ZoneKind.Raw, 1, false, "dug"),
        new(Item.SackIron, "Iron powder (bag)", G.SackProc, 900, ZoneKind.Processed, 1, false, "magnetic sieve / smelter"),
        new(Item.Battery, "Battery module (Na-ion)", G.ItemBattery, 80, ZoneKind.Parts, 4, false, "lunar: sodium and iron from regolith, assembler T2"),
        new(Item.Cable, "Cable reel (25 m)", G.ToolReel, 22, ZoneKind.Parts, 6, false, "lunar: aluminium wire, glass-fibre sheath"),
        new(Item.PadTiles, "Pad tiles (pallet)", G.ItemTiles, 140, ZoneKind.Parts, 4, false, "lunar: sintered regolith, smelter T1"),
        // the processing plant's products (docs/MINING.md 5), 40 kg crates carried in both arms (user 11-11)
        new(Item.IronCrate, "Iron powder (crate, 40 kg)", G.ItemCrateIron, 40, ZoneKind.Processed, 6, false, "lunar: native iron + hydrogen-reduced ilmenite"),
        new(Item.TiO2Crate, "Titanium oxide (crate, 40 kg)", G.ItemCrateTio2, 40, ZoneKind.Processed, 6, false, "lunar: the reactor's residue"),
        new(Item.AnorthiteCrate, "Plagioclase concentrate (crate, 40 kg)", G.ItemCrateAnorthite, 40, ZoneKind.Processed, 6, false, "lunar: electrostatic cut, for aluminium (later)"),
        // liquids and gases in pressurised bottles (user 11-11): the bottle's mass with what is in it
        new(Item.O2Bottle, "Oxygen (bottle, 10 kg at 300 bar)", G.ItemBottleO2, 32, ZoneKind.Processed, 6, false, "lunar: electrolysis of the reactor's and the ice's water"),
        new(Item.H2Bottle, "Hydrogen (bottle, 1 kg at 300 bar)", G.ItemBottleH2, 24, ZoneKind.Processed, 6, false, "lunar: electrolysis of the ice's water"),
        new(Item.WaterBottle, "Water (pressurised bottle, 40 kg)", G.ItemBottleWater, 52, ZoneKind.Processed, 6, false, "lunar: polar ice, boiled off and condensed"),
        // the refinery's materials (user 11-12: the refinery gives only materials - ingots - and the printer makes the objects): cast ingots, in both arms
        new(Item.IngotFe, "Iron ingot (20 kg)", G.ItemIngotFe, 20, ZoneKind.Processed, 12, false, "lunar: reduced and native iron melted in the induction furnace, cast"),
        new(Item.IngotAl, "Aluminium ingot (15 kg)", G.ItemIngotAl, 15, ZoneKind.Processed, 12, false, "lunar: plagioclase by molten salt electrolysis"),
        new(Item.IngotTi, "Titanium ingot (10 kg)", G.ItemIngotTi, 10, ZoneKind.Processed, 12, false, "lunar: ilmenite's TiO2 by FFC molten salt electrolysis"),
        new(Item.IngotSi, "Silicon bar (8 kg)", G.ItemIngotSi, 8, ZoneKind.Processed, 12, false, "lunar: plagioclase by molten salt electrolysis"),
        new(Item.FeedCrate, "Sinter feedstock (crate, 40 kg)", G.ItemCrateFeed, 40, ZoneKind.Processed, 6, false, "lunar: sieved fine regolith (the separators' tailings), for the printer's sinter bed"),
        // T2 power, 100 % lunar (user 11-14)
        new(Item.PvModule, "PV module (lunar silicon, 2.1 x 1.05 m)", G.T2PvModule, 26, ZoneKind.Parts, 12, false, "lunar: silicon cells, a cover of glass from the tailings, aluminium frame - printer"),
        new(Item.BatteryT2, "Battery module T2 (Na-ion, 62.5 kWh)", G.ItemBatteryT2, 400, ZoneKind.Parts, 2, false, "lunar: sodium, iron, aluminium and silicon from regolith - printer (pallet jack)"),
        // the colony's titanium stand-in (user 11-14: Malapert has ~0.05 % TiO2): a hypereutectic Al-Si alloy like A390 (~21 % Si), lighter than titanium, hard and
        // wear-resistant, about a third of Ti-6Al-4V's strength - for the parts that do not need real titanium
        new(Item.IngotAlSi, "Al-Si alloy ingot (lunar titanium substitute, 30 kg)", G.ItemIngotAl, 30, ZoneKind.Processed, 12, false, "lunar: 2 aluminium ingots + 1 silicon bar melted together in the printer's crucible (like A390)"),
        new(Item.SodiumLamp, "Sodium lamps (pair, luminaires)", G.KitSolar, 24, ZoneKind.Parts, 6, false, "lunar: low-pressure sodium tubes (sodium from the plagioclase, tailings glass, iron-nickel electrodes) in aluminium housings - printer"),
        // T2 industry (user 11-17, docs/INDUSTRY_T2.md)
        new(Item.PipeSection, "Pipe section (4 m, vacuum-jacketed)", G.ItemPipe, 30, ZoneKind.Parts, 8, true, "lunar: an aluminium inner line in an aluminium jacket, the gap evacuated and wrapped in tailings-glass fibre - printer"),
        new(Item.Refractory, "Refractory bricks (pallet)", G.ItemRefractory, 140, ZoneKind.Parts, 4, false, "lunar: alumina-rich slag sintered with the tailings - printer (laser sinter)"),
        new(Item.AnodeSet, "Inert anode set (6, Fe-Cr-Al)", G.ItemAnode, 120, ZoneKind.Parts, 2, false, "lunar: iron-chromium-aluminium alloy anodes (the chromium from the regolith's spinel, concentrated in the MRE metal) - printer"),
        new(Item.PvCassette, "PV cassette T3 (6 x 2.4 m, ~3.9 kW)", G.ItemPvCassette, 150, ZoneKind.Parts, 2, false, "lunar: heterojunction silicon cells (zone-refined lunar silicon) under tailings glass, aluminium frame - printer"),
        // the T4's fuel from the Moon (user 11-18: "algo físico que se traiga directamente y se inyecte a la central nuclear")
        new(Item.FuelCanister, "Fuel salt canister (ThF4-UF4, 4 kg of thorium)", G.ItemFuelCanister, 90, ZoneKind.Processed, 1, false, "lunar: thorium and uranium from the MRE slag, fluorinated and cast in the fuel salt plant's hot cell"),
        // T3 (11-20): the reserve hall's rack cassettes - 480 kg is the pallet jack's game limit (a real 1 MWh rack would be several tonnes)
        new(Item.BatteryT3, "Battery rack T3 (Na-ion, 1 MWh)", G.ItemBatteryT3, 480, ZoneKind.Parts, 1, false, "lunar: sodium, iron, aluminium and silicon - printer (pallet jack)"),
        new(Item.MiniReactor, "Mini reactor (fission, 175 kWe)", G.NmPacked, 6000, ZoneKind.Parts, 1, false, "Earth: assembled and fuelled for ten years"),
        // the mini haul truck, folded on its pallet (user 12-23: "un pequeño rover que también se podrá construir en la impresora 3D")
        new(Item.Hauler, "Mini hauler (300 kg, folded)", G.ItemHauler, 150, ZoneKind.Parts, 1, false, "lunar: iron frame and wheels, aluminium bed, a small sodium battery - printer (pallet jack)"),
        // the hydroponic farm's harvest (user 12-25): the Optimus take it to the cold stores
        new(Item.FoodCrate, "Sealed food case (60 meals)", G.ItemFood, 20, ZoneKind.Processed, 8, false, "lunar: vegetables and wheat in a pressure case with its own air - hydroponic farm"),
        // Mars (user 01-01-2027): what comes from the Earth in crates of its own, on a pallet jack (a third of the weight here)
        new(Item.MarsModule, "Propellant plant unit (crated)", MarsBase.MarsSite.Unit, 3500, ZoneKind.Parts, 1, false, "Earth: one of the five units of Mars' propellant plant. Printed on Mars too, once a plant works there"),
        new(Item.MarsSqd, "Refuelling robot (crated)", MarsBase.MarsSite.Unit, 2500, ZoneKind.Parts, 1, false, "Earth: the robot, its station and its hoses. Printed on Mars too, once one stands there"),
        new(Item.MarsRtg, "Radioisotope generator (2.4 kWe)", MarsBase.MarsSite.Unit, 600, ZoneKind.Parts, 1, false, "Earth: six plutonium heaters in their cage"),
        new(Item.FarmModule, "Fuel farm module (crated)", MarsBase.MarsSite.Unit, 3000, ZoneKind.Parts, 1, false, "Earth: a machine of Mars' big fuel farm, folded in its crate. Thirteen make the first line, four more each line after it. Printed on Mars too, once the first line works"),
        new(Item.IngotCu, "Copper ingot (20 kg)", MarsBase.MarsSite.Ingotcu, 20, ZoneKind.Processed, 12, false, "Mars: from the copper sulphides that come with its iron, in either refinery. On Mars it takes aluminium's place in the printed parts"),
    };

    public static ItemDef Of(Item i) => Items[(int)i];

    public static readonly ToolDef[] Tools =
    {
        new(Tool.None, "-", -1, 0),
        new(Tool.Surveyor, "Laser surveyor", G.ToolSurveyor, 2),
        new(Tool.Mallet, "Mallet and stakes", G.ToolMallet, 4),
        new(Tool.Compactor, "Plate compactor", G.ToolCompactor, 3),
        new(Tool.Driver, "Impact driver", G.ToolDriver, 8),
        new(Tool.Welder, "E-beam welder", G.ToolWelder, 6),
        new(Tool.Pick, "Pick", G.ToolPick, 2),
        new(Tool.Shovel, "Shovel", G.ToolShovel, 2),
        new(Tool.PalletJack, "Pallet jack", G.ToolJack, 2),
    };

    /// <summary>Too heavy to carry by hand (user 11-10): on a pallet jack. Not the bulk bags (900 kg): those wait for a forklift.</summary>
    public static bool Heavy(Item i) => i != Item.None && (Of(i).MassKg > 60 && Of(i).MassKg < 500 || i == Item.MiniReactor || Crated(i));   // the mini reactor (6 t, ~1 t of weight here): on a pallet jack, on its own wheels

    public static ToolDef Of(Tool t) => Tools[(int)t];

    public static int ZoneSign(ZoneKind k) => k switch { ZoneKind.Raw => G.SignRaw, ZoneKind.Processed => G.SignProc, _ => G.SignParts };

    public static readonly Dictionary<string, Blueprint> Blueprints = new();

    // the vault habitat (tools/hls/blender/base_props.py): R 2.75 m inside the ribs, 9 m long (6 bays of 1.5 m), airlock on +Y
    public const double RIn = 2.75, RibD = 0.16, ROut = RIn + RibD, Bay = 1.5, HalfLen = 4.5, AlW = 2.2, AlL = 2.4, DoorW = 1.0;
    /// <summary>The habitat's two suit stations by the inner door, the lunar suit's and the cabin suit's: as near the door as they fit, the outer one's helmet under the vault.</summary>
    public static readonly double[] SuitX = { -0.965, -1.70 };
    public static readonly double AlY = HalfLen + AlL / 2 + 0.04;          // the airlock module's middle

    static BaseCatalog()
    {
        Blueprints["habitat"] = Habitat();
        Blueprints["solar"] = Solar();
        Blueprints["battery"] = Battery();
        Blueprints["solar_t2"] = SolarT2();
        Blueprints["lamp"] = Lamp();
        Blueprints["battery_t2"] = BatteryT2();
        Blueprints["battery_t3"] = BatteryT3();
        Blueprints["pad"] = LandingPad();
        Blueprints["plant"] = Plant();
        Blueprints["printer"] = Printer();
        Blueprints["charger"] = Charger();
        Blueprints["cells"] = CellBank();
        Blueprints["refinery_t2"] = RefineryT2Bp();
        Blueprints["tank_sphere"] = TankSphere();
        Blueprints["solar_t3"] = SolarT3();
        Blueprints["nuke_t4"] = NukeT4();
        Blueprints["fuel_plant"] = FuelPlantBp();
        Blueprints["lab_process"] = LabProcess();
        Blueprints["lab_science"] = LabScience();
        Blueprints["warehouse"] = Warehouse();
        Blueprints["nuke_mini"] = NukeMini();
        Blueprints["drill_t1"] = DrillT1();
        Blueprints["drill_t2"] = DrillT2();
        Blueprints["splitter"] = SplitterBp();
        Blueprints["farm"] = FarmBp();
        Blueprints["fridge"] = FridgeBp();
        Blueprints["robot_factory"] = RobotFactoryBp();
        Blueprints[RobotChargers.BpId] = RobotChargerBp();
        Blueprints["asm_prospector"] = AsmProspector();
        Blueprints["asm_excavator"] = AsmExcavator();
        Blueprints["asm_truck"] = AsmTruck();
        Blueprints["asm_bwe"] = AsmBwe();
        Blueprints[ColonyKit.BpId] = ColonyKit.Bp();
        Blueprints[CrateLink.BpId] = CrateLink.Bp();
        AddMars();
        // the pipe ports of the buildings that were there before the pipes (11-17): the habitat's oxygen inlet, the T1 refinery's LOX outlet
        Blueprints["habitat"].Ports.Add(new PortDef("oxygen inlet", new double3(-(AlW / 2 + 0.9), AlY - 0.8, 0), Math.PI, Fluid.LOX, PortDir.In, "Systems"));
        Blueprints["plant"].Ports.Add(new PortDef("LOX outlet", new double3(8.3, 3.7, 0), 0, Fluid.LOX, PortDir.Out, "Reduction"));
        // the ice's water from the feeder's cold trap (11-17, user: "el agua se debería guardar"): piped to a tank instead of bottled
        Blueprints["plant"].Ports.Add(new PortDef("water outlet", new double3(8.3, 0.4, 0), 0, Fluid.Water, PortDir.Out, "Beneficiation"));
    }

    private static doubleQuat Yaw(double a) => doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a);
    private static doubleQuat AboutY(double a) => doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), a);

    /// <summary>The survey: the tripod set up off a corner, then a stake at each corner of the pad (the tape runs between them).</summary>
    private static StageDef Survey(double2 c, double2 h)
    {
        var s = new StageDef { Name = "Survey", Info = "laser surveyor on its tripod, then a stake at each corner" };
        s.Elements.Add(new ElementDef { Name = "tripod", Model = G.ToolTripod, At = new double3(c.X - h.X - 1.2, c.Y - h.Y - 1.2, 0), Tool = Tool.Surveyor, Work = Work.Survey,
            Seconds = 8, Spot = new double3(c.X - h.X - 1.2, c.Y - h.Y - 1.9, 0), Temporary = true, Order = 0 });
        foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
        {
            var at = new double3(c.X + sx * h.X, c.Y + sy * h.Y, 0);
            s.Elements.Add(new ElementDef { Name = "stake", Model = G.ToolStake, At = at, Tool = Tool.Mallet, Work = Work.Stake, Seconds = 5,
                Spot = at + new double3(sx * 0.55, sy * 0.25, 0), Order = 1, Temporary = true });
        }
        return s;
    }

    /// <summary>Levelling and compacting the pad: lanes along Y, one plate compactor's pass each (0.9 m apart); each raises the pad toward level.</summary>
    private static StageDef Ground(double2 c, double2 h, double lane = 0.9)
    {
        var s = new StageDef { Name = "Ground", Info = "level and compact the pad (plate compactor, lane by lane)", Ground = true };
        int n = Math.Max(2, (int)Math.Ceiling(2 * h.X / lane));
        for (int i = 0; i < n; i++)
        {
            double x = c.X - h.X + 0.45 + i * (2 * h.X - 0.9) / Math.Max(1, n - 1);
            bool up = i % 2 == 0;
            var a = new double3(x, c.Y + (up ? -h.Y + 0.4 : h.Y - 0.4), 0);
            var b = new double3(x, c.Y + (up ? h.Y - 0.4 : -h.Y + 0.4), 0);
            s.Elements.Add(new ElementDef { Name = "lane", Tool = Tool.Compactor, Work = Work.Compact, Spot = a, To = b, Seconds = 0 });
        }
        return s;
    }

    private static Blueprint Habitat()
    {
        var b = new Blueprint
        {
            Id = "habitat", Name = "Habitat (vault, 4 crew)", Habitat = true,
            Info = "A rigid vault 5.5 x 9 m on a compacted pad: ribs, stringers, shell, airlock, power and air systems, beds for four, lockers, water, a desk.",
            PadCentre = new double2(0, 1.25), PadHalf = new double2(4.0, 6.9),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        double ribX = RIn + RibD / 2;
        // foundations: a basalt footing under each foot of each rib
        var f = new StageDef { Name = "Foundations", Info = "a cast basalt footing under each foot of each rib" };
        for (int k = 0; k <= 6; k++)
            foreach (int sx in new[] { -1, 1 })
            {
                double y = -HalfLen + k * Bay;
                f.Elements.Add(new ElementDef { Name = "footing", Model = G.HabFooting, At = new double3(sx * ribX, y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 4,
                    Spot = new double3(sx * (ribX - 0.75), y, 0) });
            }
        b.Stages.Add(f);
        var fl = new StageDef { Name = "Floor", Info = "aluminium deck panels bolted bay by bay" };
        for (int k = 0; k < 6; k++)
        {
            double y = -HalfLen + Bay / 2 + k * Bay;
            fl.Elements.Add(new ElementDef { Name = "deck", Model = G.HabFloor, At = new double3(0, y, 0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
                Spot = new double3(-1.2, y, 0.05) });
        }
        b.Stages.Add(fl);
        // the frame: seven arch ribs, then three stringers in each bay
        var fr = new StageDef { Name = "Frame", Info = "seven arch ribs, then the stringers between them (impact driver)" };
        for (int k = 0; k <= 6; k++)
        {
            double y = -HalfLen + k * Bay;
            fr.Elements.Add(new ElementDef { Name = "rib", Model = G.HabRib, At = new double3(0, y, 0), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10,
                Spot = new double3(ribX - 0.7, y + 0.5, 0.05), Order = 0, High = true });
        }
        foreach (double a in new[] { Math.PI / 4, Math.PI / 2, 3 * Math.PI / 4 })
            for (int k = 0; k < 6; k++)
            {
                double y = -HalfLen + Bay / 2 + k * Bay, r = RIn + RibD / 2;
                fr.Elements.Add(new ElementDef { Name = "stringer", Model = G.HabStringer, At = new double3(r * Math.Cos(a), y, r * Math.Sin(a)), Rot = AboutY(Math.PI / 2 - a),
                    Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 7, Spot = new double3(1.1 * Math.Cos(a), y, 0.05), Order = 1, High = true });
            }
        b.Stages.Add(fr);
        // the airlock module and the end walls, before the shell closes the vault
        var al = new StageDef { Name = "Airlock and ends", Info = "the airlock module and its doors, the two end walls (welded)" };
        al.Elements.Add(new ElementDef { Name = "airlock", Model = G.HabAirlock, At = new double3(0, AlY, 0), Needs = Item.KitAirlock, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16,
            Spot = new double3(AlW / 2 + 0.7, AlY, 0) });
        al.Elements.Add(new ElementDef { Name = "door wall", Model = G.HabEndDoor, At = new double3(0, HalfLen, 0), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 12,
            Spot = new double3(1.6, HalfLen - 0.8, 0.05), High = true });
        al.Elements.Add(new ElementDef { Name = "window wall", Model = G.HabEndWindow, At = new double3(0, -HalfLen, 0), Rot = Yaw(Math.PI), Needs = Item.Plate, Tool = Tool.Welder,
            Work = Work.Weld, Seconds = 12, Spot = new double3(0.9, -HalfLen + 0.8, 0.05), High = true });
        // the doors hang on their hinges (at +X of the opening), inside the airlock and inside the cabin: each opens toward the higher pressure
        al.Elements.Add(new ElementDef { Name = "outer door", Model = G.HabDoor, At = new double3(DoorW / 2 + 0.02, AlY + AlL / 2 - 0.075, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 5,
            Spot = new double3(0.4, AlY + AlL / 2 + 0.8, 0), Order = 1 });
        al.Elements.Add(new ElementDef { Name = "inner door", Model = G.HabDoor, At = new double3(DoorW / 2 + 0.02, HalfLen - 0.075, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 5,
            Spot = new double3(0.4, HalfLen + 0.9, 0.05), Order = 1 });
        b.Stages.Add(al);
        // the shell: four 45-degree panels a bay, welded from outside
        var sh = new StageDef { Name = "Shell", Info = "24 shell panels welded to the ribs: then the vault holds pressure" };
        for (int q = 0; q < 4; q++)
            for (int k = 0; k < 6; k++)
            {
                double y = -HalfLen + Bay / 2 + k * Bay, mid = (q + 0.5) * Math.PI / 4;
                int side = Math.Cos(mid) >= 0 ? 1 : -1;
                sh.Elements.Add(new ElementDef { Name = "panel", Model = G.HabPanel, At = new double3(0, y, 0), Rot = AboutY(-q * Math.PI / 4), Needs = Item.Plate, Tool = Tool.Welder,
                    Work = Work.Weld, Seconds = 8, Spot = new double3(side * (ROut + 0.75), y, 0), High = q == 1 || q == 2, Order = q == 1 || q == 2 ? 1 : 0 });
            }
        b.Stages.Add(sh);
        // the systems, inside: power and batteries, the CO2 scrubber, oxygen bottles, the lights along the crown
        var sy = new StageDef { Name = "Systems", Info = "power unit and batteries, CO2 scrubber, oxygen bottles, lights" };
        sy.Elements.Add(new ElementDef { Name = "power unit", Model = G.HabPower, At = new double3(1.85, -1.2, 0.05), Rot = Yaw(Math.PI / 2), Scale = new double3(0.75, 0.75, 0.75), Needs = Item.KitSystems, Tool = Tool.Driver,
            Work = Work.Bolt, Seconds = 12, Spot = new double3(1.0, -1.2, 0.05) });
        sy.Elements.Add(new ElementDef { Name = "scrubber", Model = G.HabScrubber, At = new double3(1.95, 0.2, 0.05), Rot = Yaw(Math.PI / 2), Needs = Item.KitSystems, Tool = Tool.Driver,
            Work = Work.Bolt, Seconds = 12, Spot = new double3(1.0, 0.2, 0.05) });
        sy.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(AlW / 2 + 0.9, AlY - 0.8, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
            Spot = new double3(AlW / 2 + 1.6, AlY - 0.8, 0) });
        sy.Elements.Add(new ElementDef { Name = "oxygen", Model = G.HabO2, At = new double3(1.95, 1.6, 0.05), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10,
            Spot = new double3(0.9, 1.6, 0.05) });
        for (int k = 0; k < 6; k++)
        {
            double y = -HalfLen + Bay / 2 + k * Bay;
            sy.Elements.Add(new ElementDef { Name = "light", Model = G.HabLight, At = new double3(0, y, RIn - 0.20), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 4,
                Spot = new double3(0.5, y, 0.05), High = true, Order = 1 });
        }
        b.Stages.Add(sy);
        // the interior (user 11-10): food lockers, water, a desk, two beds and a bunk
        var it = new StageDef { Name = "Interior", Info = "food lockers, water tanks, a desk, two beds and a bunk bed" };
        it.Elements.Add(new ElementDef { Name = "lockers", Model = G.HabLockers, At = new double3(-2.05, 3.0, 0.05), Rot = Yaw(-Math.PI / 2), Needs = Item.KitInterior, Work = Work.Place, Seconds = 6, Spot = new double3(-0.9, 3.0, 0.05) });
        it.Elements.Add(new ElementDef { Name = "lockers", Model = G.HabLockers, At = new double3(-2.05, 1.6, 0.05), Rot = Yaw(-Math.PI / 2), Needs = Item.KitInterior, Work = Work.Place, Seconds = 6, Spot = new double3(-0.9, 1.6, 0.05) });
        it.Elements.Add(new ElementDef { Name = "suit station", Model = G.HabSuit, At = new double3(SuitX[0], HalfLen - 0.08, 0.05), Rot = Yaw(Math.PI), Needs = Item.KitInterior, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(-1.0, HalfLen - 1.1, 0.05) });
        it.Elements.Add(new ElementDef { Name = "suit station", Model = G.HabSuit, At = new double3(SuitX[1], HalfLen - 0.08, 0.05), Rot = Yaw(Math.PI), Needs = Item.KitInterior, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(-1.75, HalfLen - 1.1, 0.05) });
        it.Elements.Add(new ElementDef { Name = "water", Model = G.HabWater, At = new double3(1.70, 3.3, 0.05), Scale = new double3(0.75, 0.75, 0.75), Needs = Item.KitInterior, Work = Work.Place, Seconds = 5, Spot = new double3(1.1, 3.3, 0.05) });
        it.Elements.Add(new ElementDef { Name = "water", Model = G.HabWater, At = new double3(1.70, 2.7, 0.05), Scale = new double3(0.75, 0.75, 0.75), Needs = Item.KitInterior, Work = Work.Place, Seconds = 5, Spot = new double3(1.1, 2.7, 0.05) });
        it.Elements.Add(new ElementDef { Name = "desk", Model = G.HabDesk, At = new double3(-1.95, -0.3, 0.05), Rot = Yaw(Math.PI / 2), Needs = Item.KitInterior, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 8, Spot = new double3(-0.8, -0.3, 0.05) });
        it.Elements.Add(new ElementDef { Name = "bed", Model = G.HabBed, At = new double3(-1.85, -3.3, 0.05), Scale = new double3(0.75, 0.75, 0.75), Needs = Item.KitInterior, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 7, Spot = new double3(-0.9, -2.4, 0.05) });
        it.Elements.Add(new ElementDef { Name = "bed", Model = G.HabBed, At = new double3(-0.85, -3.3, 0.05), Scale = new double3(0.75, 0.75, 0.75), Needs = Item.KitInterior, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 7, Spot = new double3(0.1, -2.3, 0.05) });
        it.Elements.Add(new ElementDef { Name = "bunk", Model = G.HabBunk, At = new double3(1.55, -3.3, 0.05), Scale = new double3(0.75, 0.75, 0.75), Needs = Item.KitInterior, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 9, Spot = new double3(0.5, -2.2, 0.05) });
        b.Stages.Add(it);
        var t = new StageDef { Name = "Pressure test", Info = "doors shut, the vault filled to 70 kPa and held: then it is a home" };
        t.Elements.Add(new ElementDef { Name = "test", Work = Work.Test, Seconds = 12, Spot = new double3(AlW / 2 + 0.6, AlY + AlL / 2 - 0.3, 0) });
        b.Stages.Add(t);
        return b;
    }

    private static Blueprint Solar()
    {
        var b = new Blueprint
        {
            Id = "solar", Name = "Solar array (4 trackers)", Power = 4 * 2 * 2.2 * 1361 * 0.22,
            Info = "Four tracking posts with two lunar-silicon wings each, about 5 kW at full sun; it powers the habitats within 60 m.",
            PadCentre = new double2(0, 0), PadHalf = new double2(5.0, 2.2), HasPad = false,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        var p = new StageDef { Name = "Posts", Info = "four tracking posts on basalt ballast" };
        for (int k = 0; k < 4; k++)
        {
            double x = -3.6 + k * 2.4;
            p.Elements.Add(new ElementDef { Name = "post", Model = G.SolarPost, At = new double3(x, 0, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 6, Spot = new double3(x, -1.0, 0) });
        }
        b.Stages.Add(p);
        var w = new StageDef { Name = "Panels", Info = "two wings on each post, then the cabling (impact driver)" };
        for (int k = 0; k < 4; k++)
            foreach (int s in new[] { -1, 1 })
            {
                double x = -3.6 + k * 2.4;
                w.Elements.Add(new ElementDef { Name = "wing", Model = G.SolarPanel, At = new double3(x, s * 0.62, 1.95), Needs = Item.KitSolar, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 7,
                    Spot = new double3(x, s * 1.6, 0), High = true });
            }
        w.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(5.4, 0, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(6.1, 0, 0), Order = 1 });
        b.Stages.Add(w);
        return b;
    }

    // ------------------------------------------------------------------ T2 power, 100 % lunar (user 11-14; models tools/hls/blender/power_props.py)
    public const double MastR = 0.50, SecH = 3.0, MastZ0 = 0.40, ArrayY = 1.05, ModW = 2.10, ModH = 1.05, RowP = 1.10, RowZ0 = 3.80;
    public const int NSec = 5, ArrayCols = 4, ArrayRows = 10;
    public static readonly double HeadZ = MastZ0 + NSec * SecH;
    /// <summary>The array while it is built: the row being hung sits this far lower than its place (its modules at the crew's chest height).</summary>
    public const double ArrayDrop = 1.5;

    /// <summary>The T2 solar mast (user 11-14, like NASA's VSAT for the lunar south pole): a tall vertical array turning after the Sun, which stays
    /// on the horizon there. Built from the ground: the mast is bottom-jacked (the head first, then each 3 m section slid in under the stack), the
    /// array is hoisted row by row from its carriage. 40 lunar-silicon modules, 88 m2 at ~15 %: ~15 kW.</summary>
    private static Blueprint SolarT2()
    {
        var b = new Blueprint
        {
            Id = "solar_t2", Name = "Solar mast T2 (15 kW, lunar silicon)", Power = ArrayCols * ArrayRows * ModW * ModH * 1361 * 0.125,
            Info = "An 18 m mast with a vertical 8 x 11 m array turning after the low polar Sun: forty lunar-silicon modules, about 15 kW. Everything made on the Moon: sintered foundation, aluminium lattice, silicon and tailings glass.",
            PadCentre = new double2(0, 0), PadHalf = new double2(2.4, 2.4), HasPad = false,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        var f = new StageDef { Name = "Foundation", Info = "the octagonal sintered foundation, the base plate and the power cabinet" };
        for (int k = 0; k < 4; k++)
        {
            double a = Math.PI / 4 + k * Math.PI / 2;
            f.Elements.Add(new ElementDef { Name = "foundation block", Model = k == 0 ? G.T2MastBase : -1, At = double3.Zero, Needs = Item.Footing, Work = Work.Place, Seconds = 8,
                Spot = new double3(2.3 * Math.Cos(a), 2.3 * Math.Sin(a), 0) });
        }
        b.Stages.Add(f);
        var m = new StageDef { Name = "Mast", Info = "bottom-jacked: the slew head first, then each 3 m lattice section slid in under the stack and the mast jacked up" };
        m.Elements.Add(new ElementDef { Name = "slew head", Model = G.T2MastHead, At = new double3(0, 0, HeadZ), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 14,
            Spot = new double3(0, -2.0, 0), Lift = 1, Order = 0 });
        for (int i = NSec - 1; i >= 0; i--)
            m.Elements.Add(new ElementDef { Name = "mast section", Model = G.T2MastSection, At = new double3(0, 0, MastZ0 + i * SecH), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt,
                Seconds = 16, Spot = new double3(i % 2 == 0 ? 1.6 : -1.6, -1.6, 0), Lift = 1, Order = NSec - i });
        b.Stages.Add(m);
        var ar = new StageDef { Name = "Array", Info = "the carriage on the head, then row by row from the top: its frame hung under the last one, its four modules bolted on, the array hoisted one row" };
        ar.Elements.Add(new ElementDef { Name = "array carriage", Model = G.T2ArrayCarriage, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 14,
            Spot = new double3(0, 2.6, 0), Lift = 2, Track = true, Order = 0 });
        for (int r = ArrayRows - 1; r >= 0; r--)
        {
            int ord = 1 + 2 * (ArrayRows - 1 - r);
            ar.Elements.Add(new ElementDef { Name = "array row frame", Model = G.T2ArrayRow, At = new double3(0, 0, r * RowP), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt,
                Seconds = 10, Spot = new double3(0, ArrayY + 1.3, 0), Lift = 2, Track = true, Order = ord });
            for (int c = 0; c < ArrayCols; c++)
            {
                double x = -ArrayCols * ModW / 2 + (c + 0.5) * ModW;
                ar.Elements.Add(new ElementDef { Name = "PV module", Model = G.T2PvModule, At = new double3(x, ArrayY + 0.03, RowZ0 + ModH / 2 + r * RowP), Needs = Item.PvModule,
                    Tool = Tool.Driver, Work = Work.Bolt, Seconds = 7, Spot = new double3(x, ArrayY + 1.2, 0), Lift = 2, Track = true, Order = ord + 1 });
            }
        }
        ar.Elements.Add(new ElementDef { Name = "lower guide", Model = G.T2ArrayGuide, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12,
            Spot = new double3(0, 2.6, 0), Lift = 2, Track = true, Order = 1 + 2 * ArrayRows });
        ar.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(1.95, -1.15, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
            Spot = new double3(2.6, -1.15, 0), Order = 2 + 2 * ArrayRows });
        b.Stages.Add(ar);
        return b;
    }

    /// <summary>The light mast (user 11-15: lunar street lights on the grid): a sintered footing, a 7 m aluminium pole with a double arm, two
    /// low-pressure sodium luminaires (all lunar: sodium, tailings glass, iron-nickel electrodes), its junction. 360 W; lit only while powered.</summary>
    private static Blueprint Lamp()
    {
        var b = new Blueprint
        {
            Id = "lamp", Name = "Light mast (sodium, 360 W)", Consumer = true, HasPad = false,
            Info = "A 7 m lunar street light: two low-pressure sodium lamps (the warm orange light), made entirely on the Moon. It lights the ground around it while the grid powers it; its junction must be cabled.",
            PadCentre = new double2(0, 0), PadHalf = new double2(1.2, 1.2),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        var st = new StageDef { Name = "Mast", Info = "the footing block, the pole raised on it, the sodium luminaires, then the junction" };
        st.Elements.Add(new ElementDef { Name = "footing", Model = G.LampBase, At = double3.Zero, Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(-1.4, 0, 0) });
        st.Elements.Add(new ElementDef { Name = "pole", Model = G.LampPole, At = double3.Zero, Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(-1.4, 0.3, 0), Order = 1 });
        st.Elements.Add(new ElementDef { Name = "sodium luminaires", At = new double3(0, 0, 7.2), Needs = Item.SodiumLamp, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10, Spot = new double3(-1.4, -0.3, 0), Order = 2 });
        st.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(0.9, -1.1, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(1.5, -1.1, 0), Order = 3 });
        b.Stages.Add(st);
        return b;
    }

    public const double BatL = 7.60, BatW = 2.60, BatH = 2.70;

    /// <summary>The T2 battery container (user 11-14): sodium-ion, 2 MWh, all lunar (sodium, iron, aluminium, silicon): a sintered plinth, four
    /// aluminium frame bays, ribbed walls with MLI, the door end and the thermal end (heat exchanger, night heater), roof panels, thirty-two 62.5 kWh
    /// modules (pallet jack), vertical roof radiators edge-on to the low Sun, its junction.</summary>
    private static Blueprint BatteryT2()
    {
        var b = new Blueprint
        {
            Id = "battery_t2", Name = "Battery container T2 (Na-ion, 2 MWh)", StorageJ = 2000 * 3.6e6, HasPad = false,
            Info = "A sodium-ion battery container, 2 MWh in thirty-two modules: lunar sodium, iron, aluminium and silicon. Its thermal loop and roof radiators keep the cells at temperature through day and night.",
            PadCentre = new double2(0, 0), PadHalf = new double2(4.6, 2.0),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        double bay = BatL / 4;
        var pl = new StageDef { Name = "Plinth", Info = "four sintered plinth blocks" };
        for (int k = 0; k < 4; k++)
        {
            double x = -BatL / 2 + (k + 0.5) * bay;
            pl.Elements.Add(new ElementDef { Name = "plinth block", Model = G.T2BatBlock, At = new double3(x, 0, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(x, -2.3, 0) });
        }
        b.Stages.Add(pl);
        var fr = new StageDef { Name = "Frame", Info = "four aluminium frame bays bolted together" };
        for (int k = 0; k < 4; k++)
        {
            double x = -BatL / 2 + (k + 0.5) * bay;
            fr.Elements.Add(new ElementDef { Name = "frame bay", Model = G.T2BatBay, At = new double3(x, 0, 0), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(x, -2.0, 0) });
        }
        b.Stages.Add(fr);
        var mo = new StageDef { Name = "Modules", Info = "thirty-two battery modules rolled in on the pallet jack and bolted into the racks" };
        for (int k = 0; k < 32; k++)
        {
            double x = -BatL / 2 + (k / 8 + 0.5) * bay;
            double sy = k % 2 == 0 ? -1 : 1;
            mo.Elements.Add(new ElementDef { Name = "module", At = new double3(x, sy * 0.85, 0.8), Needs = Item.BatteryT2, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(x, sy * 2.0, 0) });
        }
        b.Stages.Add(mo);
        var sh = new StageDef { Name = "Shell", Info = "the ribbed wall panels, the door end and the thermal end, the roof panels" };
        for (int k = 0; k < 4; k++)
        {
            double x = -BatL / 2 + (k + 0.5) * bay;
            sh.Elements.Add(new ElementDef { Name = "wall panel", Model = G.T2BatWall, At = new double3(x, 0, 0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 9, Spot = new double3(x, 2.0, 0) });
            sh.Elements.Add(new ElementDef { Name = "wall panel", Model = G.T2BatWall, At = new double3(x, 0, 0), Rot = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI),
                Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 9, Spot = new double3(x, -2.0, 0) });
        }
        sh.Elements.Add(new ElementDef { Name = "door end", Model = G.T2BatEndDoor, At = double3.Zero, Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(-BatL / 2 - 1.2, 0, 0) });
        sh.Elements.Add(new ElementDef { Name = "thermal end", Model = G.T2BatEndThermal, At = double3.Zero, Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 14, Spot = new double3(BatL / 2 + 1.3, 0.8, 0) });
        for (int k = 0; k < 4; k++)
        {
            double x = -BatL / 2 + (k + 0.5) * bay;
            sh.Elements.Add(new ElementDef { Name = "roof panel", Model = G.T2BatRoof, At = new double3(x, 0, 0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 9,
                Spot = new double3(x, -2.0, 0), High = true, Order = 1 });
        }
        b.Stages.Add(sh);
        var th = new StageDef { Name = "Thermal", Info = "the roof radiators on their struts, then the junction" };
        for (int k = 0; k < 4; k++)
        {
            double x = -BatL / 2 + (k + 0.5) * bay;
            th.Elements.Add(new ElementDef { Name = "radiator", Model = G.T2BatRadiator, At = new double3(x, 0, 0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10,
                Spot = new double3(x, 2.0, 0), High = true });
        }
        th.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(BatL / 2 + 0.9, -1.3, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
            Spot = new double3(BatL / 2 + 0.9, -2.0, 0), Order = 1 });
        b.Stages.Add(th);
        return b;
    }

    // ------------------------------------------------------------------ the T3 reserve battery (11-20)
    /// <summary>tools/hls/blender/power_props.py B3L ...: the hall 24 x 8 x 4 m on its 0.4 m slab, six 4 m bays.</summary>
    public const double Bat3L = 24.0, Bat3W = 8.0, Bat3Z0 = 0.40;
    public const int Bat3Bays = 6;

    /// <summary>The reactor's reserve battery (user 11-20: "que sea capaz de almacenar lo suficiente para que nunca se apague un reactor + 5 %").
    /// What the T4 needs from outside: a cold black start - melt its 21 t of salt from -20 C (60 MJ/K x 529 K + 9.7 GJ latent: 11.5 MWh at
    /// 1.2 MW, ~9.6 h), fill the core and approach criticality (~1.1 MWh) - and a day of hot standby on its heaters, pumps and controls
    /// (0.85 MW x 24 h = 20.4 MWh): 33 MWh, +5 % 34.7 MWh; 36 racks of 1 MWh installed. It charges from the network like any store (the reactor
    /// fills it), but its energy goes only to the critical loads (Blueprint.Reserve).</summary>
    private static Blueprint BatteryT3()
    {
        var b = new Blueprint
        {
            Id = "battery_t3", Name = "Reserve battery T3 (Na-ion, 36 MWh)", StorageJ = 36000 * 3.6e6, HasPad = false, Reserve = true,
            Info = "The reactor's reserve: 36 MWh in thirty-six 1 MWh racks, enough for a cold start of the T4 and a day hot on standby (+5 %). It charges from the network; only the critical loads (the reactor, the cryocoolers, the habitats) may draw on it.",
            PadCentre = new double2(0, 0), PadHalf = new double2(Bat3L / 2 + 1.8, Bat3W / 2 + 0.7),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        double bay = Bat3L / Bat3Bays;
        double Bx(int k) => -Bat3L / 2 + (k + 0.5) * bay;
        var sl = new StageDef { Name = "Slab", Info = "six sintered slab segments" };
        for (int k = 0; k < Bat3Bays; k++)
            sl.Elements.Add(new ElementDef { Name = "slab segment", Model = G.T3BatSlab, At = new double3(Bx(k), 0, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 10, Spot = new double3(Bx(k), -Bat3W / 2 - 1.0, 0) });
        b.Stages.Add(sl);
        var fr = new StageDef { Name = "Frame", Info = "six steel portal bays with their racks" };
        for (int k = 0; k < Bat3Bays; k++)
            fr.Elements.Add(new ElementDef { Name = "portal bay", Model = G.T3BatBay, At = new double3(Bx(k), 0, 0), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16, Spot = new double3(Bx(k), -Bat3W / 2 - 0.9, 0) });
        b.Stages.Add(fr);
        var rk = new StageDef { Name = "Racks", Info = "thirty-six 1 MWh rack cassettes rolled in on the pallet jack and plugged into the busbars" };
        for (int k = 0; k < 36; k++)
        {
            int bayK = k / 6, slot = k % 3;
            double sy = k % 6 < 3 ? 1 : -1;
            double x = Bx(bayK) + (slot - 1) * 1.17;
            rk.Elements.Add(new ElementDef { Name = "rack", Model = G.ItemBatteryT3, At = new double3(x, sy * (Bat3W / 2 - 1.35), Bat3Z0 + 0.04), Scale = new double3(0.88, 1, 1),
                Rot = sy > 0 ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI),
                Needs = Item.BatteryT3, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10, Spot = new double3(x, sy * 1.0, 0) });
        }
        b.Stages.Add(rk);
        var sh = new StageDef { Name = "Shell", Info = "the ribbed wall panels, the door end and the switchgear end, the roof panels" };
        for (int k = 0; k < Bat3Bays; k++)
        {
            sh.Elements.Add(new ElementDef { Name = "wall panel", Model = G.T3BatWall, At = new double3(Bx(k), 0, 0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10, Spot = new double3(Bx(k), Bat3W / 2 + 1.0, 0) });
            sh.Elements.Add(new ElementDef { Name = "wall panel", Model = G.T3BatWall, At = new double3(Bx(k), 0, 0), Rot = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI),
                Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10, Spot = new double3(Bx(k), -Bat3W / 2 - 1.0, 0) });
        }
        sh.Elements.Add(new ElementDef { Name = "door end", Model = G.T3BatEndDoor, At = double3.Zero, Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 14, Spot = new double3(-Bat3L / 2 - 1.9, 1.6, 0) });
        sh.Elements.Add(new ElementDef { Name = "switchgear end", Model = G.T3BatEndSwitch, At = double3.Zero, Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 20, Spot = new double3(Bat3L / 2 + 1.9, -1.2, 0) });
        for (int k = 0; k < Bat3Bays; k++)
            sh.Elements.Add(new ElementDef { Name = "roof panel", Model = G.T3BatRoof, At = new double3(Bx(k), 0, 0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10,
                Spot = new double3(Bx(k), -Bat3W / 2 - 1.0, 0), High = true, Order = 1 });
        b.Stages.Add(sh);
        var th = new StageDef { Name = "Thermal", Info = "the roof radiators on their struts, then the junction" };
        for (int k = 0; k < Bat3Bays; k++)
            th.Elements.Add(new ElementDef { Name = "radiator", Model = G.T3BatRadiator, At = new double3(Bx(k), 0, 0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12,
                Spot = new double3(Bx(k), Bat3W / 2 + 1.0, 0), High = true });
        th.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(Bat3L / 2 + 1.4, -Bat3W / 2 - 0.6, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6,
            Spot = new double3(Bat3L / 2 + 1.4, -Bat3W / 2 - 1.3, 0), Order = 1 });
        b.Stages.Add(th);
        return b;
    }

    /// <summary>The battery bank (user 11-10): four sodium-ion cabinets of four modules (25 kWh each: 400 kWh), its junction. Modules weigh 80 kg: pallet jack.</summary>
    private static Blueprint Battery()
    {
        var b = new Blueprint
        {
            Id = "battery", Name = "Battery bank (Na-ion, 400 kWh)", StorageJ = 400 * 3.6e6, HasPad = false,
            Info = "Four sodium-ion cabinets (lunar sodium and iron), 400 kWh in all: it stores the arrays' power for the night and feeds every habitat on its network.",
            PadCentre = new double2(0, 0), PadHalf = new double2(3.6, 1.6),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        var c = new StageDef { Name = "Cabinets", Info = "four battery cabinets set on their plinths" };
        for (int k = 0; k < 4; k++)
        {
            double x = -2.4 + k * 1.6;
            c.Elements.Add(new ElementDef { Name = "cabinet", Model = G.BatteryCabinet, At = new double3(x, 0.3, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 6, Spot = new double3(x, -0.9, 0) });
        }
        b.Stages.Add(c);
        var m = new StageDef { Name = "Modules", Info = "sixteen battery modules slid into the cabinets, then the junction" };
        for (int k = 0; k < 16; k++)
        {
            double x = -2.4 + (k / 4) * 1.6;
            m.Elements.Add(new ElementDef { Name = "module", At = new double3(x, 0.3, 0.6), Needs = Item.Battery, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 5, Spot = new double3(x + (k % 2 == 0 ? -0.3 : 0.3), -0.95, 0) });
        }
        m.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(3.4, -0.6, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(3.4, -1.3, 0), Order = 1 });
        b.Stages.Add(m);
        return b;
    }

    /// <summary>A landing pad (user 11-10, the user's model and picture; "circular a poder ser"): a raised, compacted round platform (R 12.2 m) with
    /// sloped sides, a deck of 16 sintered pieces (4 inner quarters, 12 outer ring sectors), the markings (white circle, yellow ring of four arcs, the X
    /// the ship lands on), curved barrier blocks round its edge with the cargo opening and its ramp on -Y, eight beacons. Many uses (user 11-10): landing
    /// and launch site, cargo transfer apron for StarAnts and pallet jacks, later the fuelling robot's station.</summary>
    /// <summary>The round pad's scale over its models (user 11-10: "un poco más grandes, que podamos tener un poco de fallo"): 1.35 x the 24.4 m
    /// first pad, a 33 m platform, a 30 m deck to land on. Its models (deck pieces, markings, barriers) are drawn scaled by it in X and Y.</summary>
    public const double PadK = 1.35;

    private static Blueprint LandingPad()
    {
        const double R = 12.2 * PadK;
        var b = new Blueprint
        {
            Id = "pad", Name = "Landing pad (round, 33 m)", LandingPad = true, PadRaise = 0.9, PadRound = true,
            Info = "A raised round platform for the HLS and the cargo ships: deck, markings, barriers with a cargo opening and ramp, beacons. Once built it is a landing site: pick it from orbit.",
            PadCentre = new double2(0, 0), PadHalf = new double2(R, R),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var d = new StageDef { Name = "Deck", Info = "sixteen sintered deck pieces: the inner disc, then the outer ring" };
        for (int k = 0; k < 4; k++)
        {
            double a = k * Math.PI / 2 + Math.PI / 4;
            d.Elements.Add(new ElementDef { Name = "deck centre", Model = G.PadSectorInner, At = new double3(0, 0, 0.012), Rot = Yaw(k * Math.PI / 2), Scale = new double3(PadK, PadK, 1), Needs = Item.PadTiles,
                Work = Work.Place, Seconds = 7, Spot = new double3(3.3 * PadK * Math.Cos(a), 3.3 * PadK * Math.Sin(a), 0.05) });
        }
        for (int k = 0; k < 12; k++)
        {
            double a = k * Math.PI / 6 + Math.PI / 12;
            d.Elements.Add(new ElementDef { Name = "deck ring", Model = G.PadSectorOuter, At = new double3(0, 0, 0.012), Rot = Yaw(k * Math.PI / 6), Scale = new double3(PadK, PadK, 1), Needs = Item.PadTiles,
                Work = Work.Place, Seconds = 7, Spot = new double3(7.6 * PadK * Math.Cos(a), 7.6 * PadK * Math.Sin(a), 0.05), Order = 1 });
        }
        b.Stages.Add(d);
        var m = new StageDef { Name = "Markings", Info = "the circle, the ring and the X painted on the deck" };
        m.Elements.Add(new ElementDef { Name = "markings", Model = G.PadMarks, At = new double3(0, 0, 0.012), Scale = new double3(PadK, PadK, 1), Work = Work.Place, Seconds = 20, Spot = new double3(-2.5, -1.5, 0.05) });
        b.Stages.Add(m);
        var br = new StageDef { Name = "Barriers", Info = "curved barrier blocks round the edge (open on -Y for the cargo ramp), then the beacons" };
        for (int k = 0; k < 12; k++)
        {
            if (k is 8 or 9) continue;                    // the cargo opening, 240..300 degrees: round -Y
            double a = k * Math.PI / 6 + Math.PI / 12;
            br.Elements.Add(new ElementDef { Name = "barrier", Model = G.PadCurbArc, At = new double3(0, 0, 0), Rot = Yaw(k * Math.PI / 6), Scale = new double3(PadK, PadK, 1), Needs = Item.Footing, Work = Work.Place,
                Seconds = 5, Spot = new double3(10.2 * PadK * Math.Cos(a), 10.2 * PadK * Math.Sin(a), 0.05) });
        }
        for (int k = 0; k < 8; k++)
        {
            double a = k * Math.PI / 4 + Math.PI / 8, rr = 10.4 * PadK;
            var at = new double3(rr * Math.Cos(a), rr * Math.Sin(a), 0);
            br.Elements.Add(new ElementDef { Name = "beacon", Model = G.PadLight, At = at, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 4, Spot = at * 0.92, Order = 1 });
        }
        b.Stages.Add(br);
        return b;
    }

    /// <summary>A universal charging pad (user 11-11: "charge pads para todos los vehículos, conectado con cable"): an inductive slab any machine parks on
    /// (one at a time, 3 kW), its junction cabled to the grid like every installation.</summary>
    private static Blueprint Charger()
    {
        var b = new Blueprint
        {
            Id = "charger", Name = "Charging pad (universal, 3 kW)", Consumer = true,          // on a levelled, compacted pad (user 11-12: it sank into the slope)
            Info = "An inductive charging pad for the machines (prospectors, excavators, later every vehicle): one at a time, 3 kW from the grid. Its junction must be cabled to the solar arrays / a battery bank.",
            PadCentre = new double2(0, 0), PadHalf = new double2(1.6, 1.8),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var st = new StageDef { Name = "Pad", Info = "the inductive slab, then its junction" };
        st.Elements.Add(new ElementDef { Name = "charging pad", Model = G.PlantChargepad, At = new double3(0, 0, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(-1.9, 0, 0.05) });
        st.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(1.6, -1.6, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(2.3, -1.6, 0.05), Order = 1 });
        b.Stages.Add(st);
        return b;
    }

    /// <summary>The regolith processing plant (user 11-11, docs/MINING.md 4): on a compacted pad, built in four stages that each start a process -
    /// receiving (hopper, conveyor, the machines' charging pad, the junction), beneficiation (screen, magnetic and electrostatic separators),
    /// reduction (hydrogen reduction reactor, electrolyser, liquid oxygen tank), sintering (furnace and press). Its outputs go to its output bay.</summary>
    private static Blueprint Plant()
    {
        var L = PlantLayout.Hopper;
        var b = new Blueprint
        {
            Id = "plant", Name = "Refinery (regolith processing plant)", Consumer = true,
            Info = "Receives the excavators' regolith; screens it, separates ilmenite, native iron and plagioclase, reduces the ilmenite with hydrogen, electrolyses water (also from ice); melts the iron and casts ingots, electrolyses TiO2 and plagioclase in molten salt (titanium, aluminium, silicon, oxygen). Only materials come out: ingots, bottled gases and water, sinter feedstock. Two Optimus run it.",
            PadCentre = new double2(0.6, 0), PadHalf = new double2(8.2, 5.2),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        ElementDef E(string name, int model, double2 at, double yaw, Item needs, Tool tool, Work work, double secs, double2 spot, int order = 0) =>
            new() { Name = name, Model = model, At = new double3(at.X, at.Y, 0), Rot = Yaw(yaw), Needs = needs, Tool = tool, Work = work, Seconds = secs, Spot = new double3(spot.X, spot.Y, 0.05), Order = order };
        var r = new StageDef { Name = "Receiving", Info = "the receiving hopper and its conveyor, the machines' charging pad, the junction" };
        r.Elements.Add(E("hopper", G.PlantHopper, PlantLayout.Hopper, 0, Item.Plate, Tool.Welder, Work.Weld, 18, new double2(L.X, L.Y - 1.7)));
        r.Elements.Add(E("conveyor", G.PlantConveyor, PlantLayout.Conveyor, 0, Item.Beam, Tool.Driver, Work.Bolt, 12, new double2(-2.4, -0.9)));
        r.Elements.Add(E("charging pad", G.PlantChargepad, PlantLayout.Charge, 0, Item.Footing, Tool.None, Work.Place, 8, new double2(-3.4, -3.6)));
        r.Elements.Add(E("junction", G.Junction, PlantLayout.Junction, 0, Item.None, Tool.Driver, Work.Bolt, 6, new double2(7.6, -5.0), 1));
        b.Stages.Add(r);
        var be = new StageDef { Name = "Beneficiation", Info = "the vibrating screen, the magnetic drum separator, the electrostatic separator" };
        be.Elements.Add(E("screen", G.PlantSieve, PlantLayout.Sieve, 0, Item.KitSystems, Tool.Driver, Work.Bolt, 12, new double2(0.1, -1.3)));
        be.Elements.Add(E("magnetic separator", G.PlantMagsep, PlantLayout.MagSep, 0, Item.KitSystems, Tool.Driver, Work.Bolt, 12, new double2(1.9, -1.3)));
        be.Elements.Add(E("electrostatic separator", G.PlantEsep, PlantLayout.ESep, 0, Item.KitSystems, Tool.Driver, Work.Bolt, 14, new double2(3.4, 0.4)));
        b.Stages.Add(be);
        var rd = new StageDef { Name = "Reduction", Info = "the hydrogen reduction reactor, the water electrolyser, the liquid oxygen tank" };
        rd.Elements.Add(E("reactor", G.PlantReactor, PlantLayout.Reactor, 0, Item.Plate, Tool.Welder, Work.Weld, 25, new double2(3.8, -0.9)));
        rd.Elements.Add(E("electrolyser", G.PlantElectrolyser, PlantLayout.Electro, 0, Item.KitSystems, Tool.Driver, Work.Bolt, 14, new double2(6.1, -0.8)));
        rd.Elements.Add(E("oxygen tank", G.PlantO2tank, PlantLayout.O2Tank, 0, Item.Plate, Tool.Welder, Work.Weld, 20, new double2(5.9, 1.2)));
        b.Stages.Add(rd);
        // smelting (user 11-12): the induction furnace with its casting moulds, the molten salt electrolysis cells with theirs, the feedstock filler
        var si = new StageDef { Name = "Smelting", Info = "the induction furnace and its moulds, the molten salt electrolysis cells, the sinter feedstock filler" };
        si.Elements.Add(F(E("induction furnace", G.PlantFurnace, PlantLayout.Furnace, 0, Item.KitSystems, Tool.Driver, Work.Bolt, 18, new double2(PlantLayout.Furnace.X + 0.4, 1.75)), 1.35, 0.85));
        si.Elements.Add(F(E("electrolysis cells", G.PlantCell, PlantLayout.Cell, 0, Item.Plate, Tool.Welder, Work.Weld, 22, new double2(PlantLayout.Cell.X, -1.5)), 1.25, 0.85));
        si.Elements.Add(F(E("feedstock filler", G.PlantBagger, PlantLayout.Bagger, 0, Item.Beam, Tool.Driver, Work.Bolt, 10, new double2(PlantLayout.Bagger.X, PlantLayout.Bagger.Y - 1.0)), 0.5, 0.45));
        b.Stages.Add(si);
        return b;
    }

    private static ElementDef F(ElementDef e, double hx, double hy) { e.Foot = new double2(hx, hy); return e; }

    /// <summary>A bank of industrial molten-salt cells beside a refinery (user 11-13: "con 1 poder ir escalando poco a poco sin mandar materiales desde la
    /// Tierra"): four inert-anode cells of 5 kg/h each on sintered refractory bases, their aluminium shells welded, a busbar. Every part is lunar (footings,
    /// shell plates, cable from the printer). Each cell works as soon as it is up; it takes the plagioclase and TiO2 of the nearest refinery (40 m) through
    /// that refinery's feeder and is tapped by its crew. 30 kW a cell (~6 kWh a kg of oxide), on spare power only, so the base never goes dark for it.</summary>
    public const int BankCells = 4;
    public const double BankReach = 40;

    private static Blueprint CellBank()
    {
        var b = new Blueprint
        {
            Id = "cells", Name = "Cell bank (molten salt, 4 x 5 kg/h)", Consumer = true, Flexible = true,
            Info = "Four industrial molten-salt electrolysis cells for the nearest refinery (within 40 m): each turns 5 kg/h of plagioclase or TiO2 into aluminium, silicon, titanium and oxygen. All lunar parts (footings, shell plates, cable). 30 kW a cell, on spare power only: build solar arrays and batteries to run more of them.",
            PadCentre = new double2(0, 0), PadHalf = new double2(6.6, 2.6),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var bs = new StageDef { Name = "Bases", Info = "a sintered refractory base under each cell" };
        var cs = new StageDef { Name = "Cells", Info = "the cells' shells welded, then the busbar and the junction" };
        for (int k = 0; k < BankCells; k++)
        {
            double x = -4.5 + k * 3.0;
            bs.Elements.Add(new ElementDef { Name = "refractory base", Model = -1, At = new double3(x, 0, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 6, Spot = new double3(x, -1.6, 0.05) });
            cs.Elements.Add(F(new ElementDef { Name = "cell", Model = G.PlantCell, At = new double3(x, 0, 0), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 22, Spot = new double3(x, -1.6, 0.05) }, 1.25, 0.85));
        }
        cs.Elements.Add(new ElementDef { Name = "busbar", Model = -1, At = new double3(0, 1.6, 0), Needs = Item.Cable, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10, Spot = new double3(0, 2.2, 0.05), Order = 1 });
        cs.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(6.2, -2.2, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = new double3(6.9, -2.2, 0.05), Order = 1 });
        b.Stages.Add(bs);
        b.Stages.Add(cs);
        return b;
    }

    /// <summary>The 3D printer (user 11-12: "una impresora 3D, pones los materiales fundidos y la crea", two Optimus run it): a gantry printer on a
    /// compacted pad. Metal: the ingots are melted in its induction crucible and the molten metal is jetted drop by drop by the print head
    /// (magnetohydrodynamic liquid-metal printing); regolith: the sinter feedstock is spread on the bed and fused by the head's laser. The build plate
    /// lowers a layer at a time. Its ingot rack and feedstock pallet (filled by its operators from the stockpiles), its output rack.</summary>
    private static Blueprint Printer()
    {
        var b = new Blueprint
        {
            Id = "printer", Name = "Printer (3D, metal and regolith)", Consumer = true,
            Info = "Prints the base's parts from the refinery's materials: beams, shell plates and cable from aluminium, batteries from iron, solar and interior kits, footings and pad tiles sintered from regolith feedstock. Two Optimus run it: one brings the ingots and takes the parts away, one loads the crucible and runs the prints.",
            PadCentre = new double2(0, 0), PadHalf = new double2(6.2, 4.6),
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        ElementDef E(string name, int model, double2 at, Item needs, Tool tool, Work work, double secs, double2 spot, double hx, double hy, int order = 0) =>
            new() { Name = name, Model = model, At = new double3(at.X, at.Y, 0), Needs = needs, Tool = tool, Work = work, Seconds = secs, Spot = new double3(spot.X, spot.Y, 0.05), Order = order, Foot = new double2(hx, hy) };
        var fr = new StageDef { Name = "Frame", Info = "the gantry frame, its rails and enclosure, the build plate and its lift" };
        fr.Elements.Add(E("gantry frame", G.PrinterFrame, PrinterLayout.Bed, Item.Beam, Tool.Driver, Work.Bolt, 20, new double2(PrinterLayout.Bed.X, -2.4), 2.35, 1.75));
        fr.Elements.Add(E("enclosure panels", -1, PrinterLayout.Bed, Item.Plate, Tool.Welder, Work.Weld, 14, new double2(PrinterLayout.Bed.X - 1.4, 2.4), 0, 0, 1));
        b.Stages.Add(fr);
        var sy = new StageDef { Name = "Systems", Info = "the induction crucible and the feedstock hopper, the control console, the ingot rack, the feedstock pallet, the junction" };
        sy.Elements.Add(E("induction crucible", G.PrinterCrucible, PrinterLayout.Crucible, Item.KitSystems, Tool.Driver, Work.Bolt, 16, new double2(PrinterLayout.Crucible.X, PrinterLayout.Crucible.Y + 1.0), 0.6, 0.6));
        sy.Elements.Add(E("feedstock hopper", G.PrinterHopper, PrinterLayout.Hopper, Item.Plate, Tool.Welder, Work.Weld, 12, new double2(PrinterLayout.Hopper.X, PrinterLayout.Hopper.Y - 1.0), 0.6, 0.6));
        sy.Elements.Add(E("control console", G.PrinterConsole, PrinterLayout.Console, Item.KitSystems, Tool.Driver, Work.Bolt, 10, new double2(PrinterLayout.Console.X + 1.0, PrinterLayout.Console.Y - 0.6), 0.55, 0.35));
        sy.Elements.Add(E("ingot rack", G.PrinterRack, PrinterLayout.IngotRack, Item.Beam, Tool.Driver, Work.Bolt, 8, new double2(PrinterLayout.IngotRack.X + 1.0, PrinterLayout.IngotRack.Y), 0.45, 0.6));
        sy.Elements.Add(E("feedstock pallet", G.PrinterPallet, PrinterLayout.Pallet, Item.Footing, Tool.None, Work.Place, 6, new double2(PrinterLayout.Pallet.X + 1.0, PrinterLayout.Pallet.Y), 0.5, 0.6));
        sy.Elements.Add(E("junction", G.Junction, PrinterLayout.Junction, Item.None, Tool.Driver, Work.Bolt, 6, new double2(PrinterLayout.Junction.X, PrinterLayout.Junction.Y - 0.7), 0, 0, 1));
        b.Stages.Add(sy);
        return b;
    }

    /// <summary>A stockpile zone's own blueprint: only the survey (its stakes stay, the tape marks it out).</summary>
    public static Blueprint Zone(double hx, double hy)
    {
        var b = new Blueprint { Id = "zone", Name = "Stockpile", PadCentre = new double2(0, 0), PadHalf = new double2(hx, hy), HasPad = false };
        StageDef s = Survey(b.PadCentre, b.PadHalf);
        foreach (ElementDef e in s.Elements) if (e.Model == G.ToolStake) e.Temporary = false;
        b.Stages.Add(s);
        return b;
    }
}
