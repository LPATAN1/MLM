using System;
using System.Collections.Generic;
using System.Linq;

namespace KittenJeb.Game.Base;

/// <summary>What a research can make better (a multiplier on a machine's number; 1 = as built). Research.M(stat) gives the product of every
/// finished research's factors for it. Docs: docs/PROGRESION.md.</summary>
internal enum Stat
{
    MreEnergy,      // kWh per kg of O2 in the MRE cells (lower is better)
    CellCurrent,    // the MRE cells' full current (more O2 per cell)
    AnodeLife,      // hours an inert anode set lasts
    CellKeep,       // W to keep a cell molten (insulation, lower is better)
    Liquefy,        // kWh per kg to liquefy the oxygen (lower is better)
    Elevator,       // the refinery's feed (bucket elevator) t/h
    BweRate,        // the bucket-wheel excavator's digging and loading
    TruckSpeed, TruckCap,
    DrumLoad,       // the drum excavator's load
    ScanSpeed,      // the prospector's sweep
    BuildTime,      // the Optimus' time on each building element (lower is better)
    RobotDrain,     // the Optimus' power draw (lower is better)
    RobotBattery,   // the Optimus' battery capacity
    PrintTime,      // the printer's time per part (lower is better)
    Solar,          // solar arrays' output
    BatteryCap,     // the batteries' capacity
    ReactorEta,     // the T4's conversion efficiency
    Radiator,       // heat a radiator panel rejects
    FuelRecovery,   // the fuel salt plant's recovery
    FuelSlag,       // the fuel salt plant's slag throughput
    LabSpeed,       // the labs' research speed
    T1Plant,        // the T1 plant's processes
    CastSpeed,      // the refinery's caster and refiner
    FarmGrowth,     // the farms' crops
}

/// <summary>Who runs a research's experiments.</summary>
internal enum LabKind { Process, Science }

/// <summary>An experiment station. The process lab's (the Optimus): a vacuum furnace with a mini MRE cell, a wear rig, a hot press, a tensile
/// tester, a spin pit, a thermal-vacuum chamber, a cycler rack, a laser bench, a microscope bench, the console, a robot test track, the field.
/// The science module's (the Kittens): a glovebox, a microscope desk, the greenhouse racks, the screen wall, the field (geology), deploying an
/// instrument, the telescope.</summary>
internal enum Rig
{
    Furnace, Wear, Press, Tensile, Spin, Thermal, Cycler, Laser, Microscope, Console, Track, Field,
    Glovebox, Scope, Greenhouse, Board, Geology, Deploy, Telescope,
}

internal sealed record Fx(Stat S, double M);

/// <summary>One research: its branch and tier, what it needs first (other researches; a milestone), what it costs (lab-days, materials brought
/// to the lab and used up by its experiments), what it does (factors, buildings unlocked), the experiments seen, and why it is realistic.</summary>
internal sealed class ResearchNode
{
    public string Id = "", Name = "", Branch = "", Info = "", See = "";
    public int Tier = 1;
    public LabKind Lab = LabKind.Process;
    public double Days = 20;
    public string[] Pre = Array.Empty<string>();
    public (Item item, int n)[] Cost = Array.Empty<(Item, int)>();
    public Fx[] Fx = Array.Empty<Fx>();
    public string[] Unlock = Array.Empty<string>();
    public Rig[] Rigs = { Rig.Console };
    /// <summary>A colony tier's gate: done, the colony is in the next tier.</summary>
    public int Gate;
    /// <summary>A milestone the colony must reach first (Research.Milestones), "" none.</summary>
    public string Needs = "";
    public bool Real = true;             // based on real work (NASA, SpaceX, ESA, universities), shown with a mark
    /// <summary>11-20 (user: "investigaciones de boost ... infinitos ... que vayan subiendo de 5 %"): done again and again, each level +5 % to its
    /// stats (Research.Levels); each level a little longer and dearer than the last. Its Name, Days and Cost are those of its next level.</summary>
    public bool Repeat;
    public string BaseName = "";
    public double BaseDays;
    public (Item item, int n)[] BaseCost = Array.Empty<(Item, int)>();
}

internal static class ResearchTree
{
    public static readonly string[] Branches = { "PROCESS", "MINING", "POWER", "ROBOTICS", "MATERIALS", "SCIENCE", "COLONY", "UPGRADES" };

    /// <summary>A repeatable line (11-20): +5 % a level to its stats, for ever; tier t from the gate before it.</summary>
    private static void Up(int tier, string id, string name, double days, string info, string see, Rig[] rigs, Stat[] stats, (Item, int)[] cost, LabKind lab = LabKind.Process)
    {
        string[] pre = tier switch { 2 => new[] { "c_industrial" }, 3 => new[] { "c_solar_industry" }, 4 => new[] { "c_nuclear" }, 5 => new[] { "c_mega" }, _ => Array.Empty<string>() };
        ResearchNode n = N("UPGRADES", tier, id, name, days, info, see, rigs, pre: pre, cost: cost, fx: stats.Select(st => F(st, Research.LowerBetter(st) ? 1 / 1.05 : 1.05)).ToArray(), lab: lab);
        n.Repeat = true; n.BaseName = name; n.BaseDays = days; n.BaseCost = n.Cost;
    }

    /// <summary>A repeatable line's next level: its name, lab-days (x1.15 a level) and materials (+50 % a level).</summary>
    public static void Relevel(ResearchNode n, int level)
    {
        if (!n.Repeat) return;
        n.Name = $"{n.BaseName} {level + 1}";
        n.Days = Math.Round(n.BaseDays * Math.Pow(1.15, level), 1);
        // what the next level adds to what there is now (+5 % of the first number each: level 11 of a time is -3 %, not -5 %)
        double up = (1 + 0.05 * (level + 1)) / (1 + 0.05 * level);
        n.Fx = n.Fx.Select(f => new Fx(f.S, Research.LowerBetter(f.S) ? 1 / up : up)).ToArray();
        n.Cost = n.BaseCost.Select(c => (c.item, (int)Math.Ceiling(c.n * (1 + 0.5 * level)))).ToArray();
    }

    public static readonly Dictionary<string, ResearchNode> All = new();
    public static readonly List<ResearchNode> List = new();

    private static ResearchNode N(string branch, int tier, string id, string name, double days, string info, string see, Rig[] rigs,
        string[]? pre = null, (Item, int)[]? cost = null, Fx[]? fx = null, string[]? unlock = null, LabKind lab = LabKind.Process, int gate = 0, string needs = "", bool real = true)
    {
        var n = new ResearchNode
        {
            Id = id, Name = name, Branch = branch, Tier = tier, Days = days, Info = info, See = see, Rigs = rigs, Pre = pre ?? Array.Empty<string>(),
            Cost = cost ?? Array.Empty<(Item, int)>(), Fx = fx ?? Array.Empty<Fx>(), Unlock = unlock ?? Array.Empty<string>(), Lab = lab, Gate = gate, Needs = needs, Real = real,
        };
        All[id] = n;
        List.Add(n);
        return n;
    }

    private static Fx F(Stat s, double m) => new(s, m);
    private static (Item, int) C(Item i, int n) => (i, n);

    /// <summary>The buildings each research unlocks; the ones no research unlocks are there from the start (tier 1).</summary>
    public static bool Locked(string bpId, out ResearchNode? by)
    {
        by = List.FirstOrDefault(n => n.Unlock.Contains(bpId));
        return by != null && !Research.Done(by.Id);
    }

    static ResearchTree()
    {
        // ================================================================================================ TIER 1 - FOUNDATION (days 0-300)
        // what the first ship's colony learns with its first lab: how its own regolith and machines behave
        N("COLONY", 1, "c_regolith", "Local regolith characterisation", 12,
          "The first samples from the colony's own ground sieved, weighed and baked: grain size, ilmenite, glass, the volatiles. Every process after this is tuned to Malapert's soil instead of the Apollo averages.",
          "an Optimus walks out with a scoop, brings a sample back, sieves it at the microscope bench and keys the results in", new[] { Rig.Field, Rig.Microscope, Rig.Console },
          cost: new[] { C(Item.FeedCrate, 2) }, fx: new[] { F(Stat.T1Plant, 1.10), F(Stat.ScanSpeed, 1.15) });
        N("ROBOTICS", 1, "r_tools2", "Construction tools v2", 15,
          "Faster torque drivers, a self-indexing welder head and a laser-guided pallet jack, tested on mock joints: each building element takes less time.",
          "a robot bolts and welds test joints on the hot press frame, another times it at the console", new[] { Rig.Press, Rig.Console },
          cost: new[] { C(Item.IngotFe, 2), C(Item.IngotAl, 1) }, fx: new[] { F(Stat.BuildTime, 0.85) });
        N("ROBOTICS", 1, "r_gait", "Low-gravity gait tuning", 10,
          "The Optimus' walk retuned for 1/6 g on the test track: longer, flatter strides waste less energy in the bounce.",
          "an Optimus walks laps of the test track carrying a load while the other watches the console", new[] { Rig.Track, Rig.Console },
          fx: new[] { F(Stat.RobotDrain, 0.90) });
        N("PROCESS", 1, "p_thermal_t1", "Furnace heat losses", 14,
          "The T1 furnace and cells mapped with a thermal camera: the hot spots lagged with sintered regolith blankets.",
          "a sample melted in the vacuum furnace, its glow filmed; a sinter brick pressed and tested", new[] { Rig.Furnace, Rig.Press, Rig.Console },
          cost: new[] { C(Item.FeedCrate, 2) }, fx: new[] { F(Stat.T1Plant, 1.15) });
        N("MATERIALS", 1, "m_sinter", "Sintered regolith properties", 14,
          "Bricks sintered at different temperatures and crushed in the tensile tester: the strongest recipe for footings and pad tiles.",
          "bricks pressed hot, then crushed one by one in the tensile tester", new[] { Rig.Press, Rig.Tensile, Rig.Microscope },
          cost: new[] { C(Item.FeedCrate, 3) }, fx: new[] { F(Stat.PrintTime, 0.92) });
        N("MATERIALS", 1, "m_print1", "Printer process qualification", 16,
          "Test coupons printed, cut and pulled apart: the printer's parameters qualified for flight-grade aluminium and steel parts.",
          "coupons pulled to breaking in the tensile tester, the fracture looked at under the microscope", new[] { Rig.Tensile, Rig.Microscope, Rig.Console },
          pre: new[] { "m_sinter" }, cost: new[] { C(Item.IngotAl, 2), C(Item.IngotFe, 1) }, fx: new[] { F(Stat.PrintTime, 0.85) });
        N("POWER", 1, "e_dust", "Electrodynamic dust shields", 12,
          "Transparent electrodes on the PV glass that walk the dust off with a travelling wave (NASA Kennedy's EDS, flown on Blue Ghost in 2025).",
          "a dusted PV coupon under the laser bench, its output measured before and after the field is switched on", new[] { Rig.Laser, Rig.Thermal, Rig.Console },
          cost: new[] { C(Item.IngotSi, 1) }, fx: new[] { F(Stat.Solar, 1.06) });
        N("SCIENCE", 1, "s_crew_med", "Crew health in 1/6 g", 20,
          "The kittens' bone and muscle measured each week, a training plan made: a healthier crew works faster.",
          "a kitten in the science module at the glovebox, another at the screen wall going over the results", new[] { Rig.Glovebox, Rig.Board },
          lab: LabKind.Science, fx: new[] { F(Stat.LabSpeed, 1.10) });
        N("SCIENCE", 1, "s_geo1", "Field geology of the rim", 18,
          "Kittens in suits walk the crater rim, hammer out samples and map the layers: where the best ground lies.",
          "two kittens put their helmets on, walk out to the rim and come back with samples", new[] { Rig.Geology, Rig.Scope, Rig.Board },
          lab: LabKind.Science, fx: new[] { F(Stat.ScanSpeed, 1.20), F(Stat.DrumLoad, 1.05) });
        // the gate: tier 2
        N("COLONY", 1, "c_industrial", "Industrial base", 30,
          "The plan for an industry that needs nothing from the Earth: the refinery T2, the solar masts, the sodium batteries. The colony's first big step.",
          "the robots run the furnace, the press and the console in turn while the plan is drawn up", new[] { Rig.Furnace, Rig.Press, Rig.Console },
          pre: new[] { "c_regolith", "r_tools2", "p_thermal_t1" }, cost: new[] { C(Item.IngotFe, 4), C(Item.IngotAl, 4), C(Item.IngotSi, 2) }, unlock: new[] { "farm" }, gate: 2, needs: "t2");

        // ================================================================================================ TIER 2 - INDUSTRY (days 300-600)
        N("PROCESS", 2, "p_mre", "Industrial MRE cells", 40,
          "Molten regolith electrolysis at tonnes a day (NASA's MOXIE-like inert anodes, Lunar Resources' and Helios' MRE reactors): a mini cell run for weeks.",
          "the mini MRE cell in the vacuum furnace glowing white, its anode raised and lowered; the metal looked at under the microscope", new[] { Rig.Furnace, Rig.Microscope, Rig.Console },
          pre: new[] { "c_industrial" }, cost: new[] { C(Item.IngotFe, 4), C(Item.IngotTi, 2), C(Item.FeedCrate, 4) }, unlock: new[] { "refinery_t2" });
        N("POWER", 2, "e_pv", "Lunar PV modules", 30,
          "Silicon from the cells' metal refined and cut into wafers on the Moon: the T2 masts' modules made here.",
          "a wafer drawn and cut on the laser bench, then lit and measured", new[] { Rig.Laser, Rig.Furnace, Rig.Console },
          pre: new[] { "c_industrial" }, cost: new[] { C(Item.IngotSi, 4), C(Item.IngotAl, 2) }, unlock: new[] { "solar_t2" });
        N("POWER", 2, "e_naion", "Sodium-ion cells", 30,
          "Sodium from the plagioclase, iron and manganese oxides as the cathode, hard carbon brought once: MWh of storage from lunar materials.",
          "test cells cycled on the rack, its lights stepping through charge and discharge", new[] { Rig.Cycler, Rig.Thermal, Rig.Console },
          pre: new[] { "c_industrial" }, cost: new[] { C(Item.IngotFe, 3), C(Item.AnorthiteCrate, 2) }, unlock: new[] { "battery_t2" });
        N("PROCESS", 2, "p_cryo", "Cryogenic storage", 25,
          "Spherical tanks with multilayer insulation and the cryocoolers, and the buried vacuum-jacketed lines between them.",
          "a test vessel chilled in the thermal-vacuum chamber, its boil-off weighed", new[] { Rig.Thermal, Rig.Console },
          pre: new[] { "c_industrial" }, cost: new[] { C(Item.IngotAl, 4) }, unlock: new[] { "tank_sphere", "pipe", "splitter" });
        N("MINING", 2, "x_bwe", "Bucket-wheel excavation", 35,
          "A wheel that cuts as it turns, loading a conveyor: hundreds of tonnes an hour in regolith with no water and no air.",
          "bucket teeth run in the wear rig, a scale wheel turned in the pit; the robots take a sample run out in the field", new[] { Rig.Wear, Rig.Field, Rig.Console },
          pre: new[] { "c_industrial" }, cost: new[] { C(Item.IngotFe, 6) }, unlock: new[] { "asm_bwe", "asm_truck", "drill_t2" });
        N("PROCESS", 2, "p_anode1", "Long-life inert anodes", 45,
          "Iridium-coated and ferrite anodes that do not burn in the oxide melt: the sets last far longer.",
          "an anode lowered into the white-hot mini cell, taken out, cut and looked at under the microscope", new[] { Rig.Furnace, Rig.Microscope, Rig.Tensile },
          pre: new[] { "p_mre" }, cost: new[] { C(Item.IngotTi, 2), C(Item.AnodeSet, 1) }, fx: new[] { F(Stat.AnodeLife, 2.0) });
        N("PROCESS", 2, "p_slagheat", "Slag heat recovery", 40,
          "The 1600 C slag and metal give their heat back to the incoming regolith (a regenerative exchanger, as in cement kilns).",
          "hot slag poured over the exchanger in the furnace, the thermal camera on the console", new[] { Rig.Furnace, Rig.Thermal, Rig.Console },
          pre: new[] { "p_mre" }, cost: new[] { C(Item.FeedCrate, 4), C(Item.IngotFe, 2) }, fx: new[] { F(Stat.MreEnergy, 0.92) });
        N("PROCESS", 2, "p_lining", "Cold-wall cell lining", 35,
          "A frozen skull of the melt itself as the cell's wall: the refractory lasts and less heat leaks out.",
          "the mini cell run with a cooled wall, the skull cut in two on the press", new[] { Rig.Furnace, Rig.Press, Rig.Microscope },
          pre: new[] { "p_mre" }, cost: new[] { C(Item.Refractory, 2) }, fx: new[] { F(Stat.CellKeep, 0.80) });
        N("PROCESS", 2, "p_feed", "Feed preheater tuning", 25,
          "The cyclone preheater's stages balanced and the elevator speeded up: more regolith into the cells.",
          "a test batch through the furnace and the wear rig, flows timed at the console", new[] { Rig.Furnace, Rig.Wear, Rig.Console },
          pre: new[] { "p_mre" }, cost: new[] { C(Item.FeedCrate, 2) }, fx: new[] { F(Stat.Elevator, 1.30) });
        N("MINING", 2, "x_teeth", "Hardened bucket teeth", 30,
          "Teeth of lunar steel case-hardened by the plasma in the furnace: they cut faster and wear four times slower.",
          "a tooth run against regolith in the wear rig, dust flying, then measured under the microscope", new[] { Rig.Wear, Rig.Microscope },
          pre: new[] { "x_bwe" }, cost: new[] { C(Item.IngotFe, 2), C(Item.IngotTi, 1) }, fx: new[] { F(Stat.BweRate, 1.10) });
        N("MINING", 2, "x_haul", "Autonomous haulage v2", 30,
          "The trucks' planner learns the colony's roads: no waiting at crossings, faster on known tracks.",
          "a robot drives the test track's lap again and again while the console replays it", new[] { Rig.Track, Rig.Console },
          pre: new[] { "x_bwe" }, fx: new[] { F(Stat.TruckSpeed, 1.25) });
        N("MINING", 2, "x_drum", "Drum excavator v2", 20,
          "Deeper buckets on the counter-rotating drums (NASA's RASSOR) and a finer cut.",
          "a drum turned in the wear rig, its loads weighed", new[] { Rig.Wear, Rig.Console },
          pre: new[] { "c_regolith" }, cost: new[] { C(Item.IngotAl, 2) }, fx: new[] { F(Stat.DrumLoad, 1.30) });
        N("ROBOTICS", 2, "r_battery2", "Optimus battery pack v2", 30,
          "Cells re-packed with lunar aluminium cases and better cooling: more work between charges.",
          "packs cycled hot and cold in the chamber and on the rack", new[] { Rig.Cycler, Rig.Thermal },
          pre: new[] { "e_naion" }, cost: new[] { C(Item.BatteryT2, 1) }, fx: new[] { F(Stat.RobotBattery, 1.30) });
        N("ROBOTICS", 2, "r_tools3", "Construction tools v3", 30,
          "Self-feeding bolt guns and orbital welders: the robots build each element in less time.",
          "test joints welded and bolted on the press frame, pulled apart in the tensile tester", new[] { Rig.Press, Rig.Tensile, Rig.Console },
          pre: new[] { "r_tools2" }, cost: new[] { C(Item.IngotFe, 3) }, fx: new[] { F(Stat.BuildTime, 0.85) });
        N("MATERIALS", 2, "m_alsi", "Al-Si casting alloys", 25,
          "The cells' Al-Si metal cast and tested as structure: the printer uses less pure aluminium and works faster.",
          "test bars cast in the furnace, pulled in the tensile tester", new[] { Rig.Furnace, Rig.Tensile, Rig.Microscope },
          pre: new[] { "m_print1" }, cost: new[] { C(Item.IngotAlSi, 2) }, fx: new[] { F(Stat.PrintTime, 0.90) });
        N("MATERIALS", 2, "m_caster", "Continuous casting", 30,
          "The refinery's caster and vacuum refiner run with less waiting between heats.",
          "a melt poured in the furnace, the ingot's grain looked at under the microscope", new[] { Rig.Furnace, Rig.Microscope, Rig.Console },
          pre: new[] { "p_mre" }, cost: new[] { C(Item.IngotFe, 2) }, fx: new[] { F(Stat.CastSpeed, 1.40) });
        N("SCIENCE", 2, "s_ice1", "Ice in the cold traps", 40,
          "Kittens with lamps walk into the shadowed crater floor, drill cores and read the ice: where the water is.",
          "two kittens in helmets walk far out to the crater floor, come back, and look at the cores", new[] { Rig.Geology, Rig.Glovebox, Rig.Board },
          pre: new[] { "s_geo1" }, lab: LabKind.Science, fx: new[] { F(Stat.ScanSpeed, 1.20) });
        N("SCIENCE", 2, "s_method", "Research methods", 30,
          "Lab automation and better statistics: every experiment gives more per day.",
          "a kitten at the screen wall, another at the glovebox, robots running samples", new[] { Rig.Board, Rig.Glovebox, Rig.Scope },
          pre: new[] { "s_crew_med" }, lab: LabKind.Science, fx: new[] { F(Stat.LabSpeed, 1.20) });
        N("POWER", 2, "e_pv2", "PV module encapsulation", 30,
          "Glass made from lunar regolith over the cells, no polymer to yellow under UV: more output for longer.",
          "glass cast in the furnace, PV coupons lit on the laser bench and baked in the chamber", new[] { Rig.Furnace, Rig.Laser, Rig.Thermal },
          pre: new[] { "e_pv" }, cost: new[] { C(Item.IngotSi, 2), C(Item.FeedCrate, 2) }, fx: new[] { F(Stat.Solar, 1.08) });
        // the gate: tier 3
        N("COLONY", 2, "c_solar_industry", "Solar industry", 60,
          "The plan for the big solar field: towers, a refinery running day and night with the cell bank, the LOX farm.",
          "a solar test cassette in the chamber, the furnace and the console busy", new[] { Rig.Thermal, Rig.Furnace, Rig.Console },
          pre: new[] { "p_mre", "e_pv", "e_naion", "p_cryo" }, cost: new[] { C(Item.IngotSi, 6), C(Item.IngotAl, 6), C(Item.IngotFe, 6) }, unlock: new[] { "robot_factory" }, gate: 3, needs: "t3");

        // ================================================================================================ TIER 3 - BIG SOLAR (days 600-900)
        N("POWER", 3, "e_hjt", "Heterojunction lunar silicon", 70,
          "Heterojunction cells (~20 %) grown from lunar silicon (Blue Origin's Blue Alchemist made solar cells from regolith simulant in 2025): the T3 towers' cassettes.",
          "a wafer drawn in the furnace, layered and cut with the laser, lit and measured", new[] { Rig.Furnace, Rig.Laser, Rig.Microscope, Rig.Console },
          pre: new[] { "c_solar_industry", "e_pv2" }, cost: new[] { C(Item.IngotSi, 6), C(Item.IngotAl, 2) }, unlock: new[] { "solar_t3" });
        N("PROCESS", 3, "p_anode2", "Iridium-free anodes", 70,
          "Ferrite-spinel anodes that need no iridium from the Earth and last even longer.",
          "anodes made on the press, run in the mini cell, cut and looked at", new[] { Rig.Press, Rig.Furnace, Rig.Microscope },
          pre: new[] { "p_anode1", "c_solar_industry" }, cost: new[] { C(Item.IngotFe, 4), C(Item.IngotTi, 2) }, fx: new[] { F(Stat.AnodeLife, 1.5), F(Stat.MreEnergy, 0.95) });
        N("PROCESS", 3, "p_current1", "High-current cells", 80,
          "Thicker busbars and a deeper melt: each cell takes more current and makes more oxygen.",
          "the mini cell run at double current, arcs on the busbar, the console logging", new[] { Rig.Furnace, Rig.Console, Rig.Thermal },
          pre: new[] { "p_lining", "c_solar_industry" }, cost: new[] { C(Item.IngotAl, 6) }, fx: new[] { F(Stat.CellCurrent, 1.25) });
        N("PROCESS", 3, "p_liquefier", "Reverse-Brayton liquefier v2", 50,
          "A turbo-Brayton cold box with a better recuperator: less power per kg of LOX.",
          "a rotor spun up in the spin pit, the cold head tested in the chamber", new[] { Rig.Spin, Rig.Thermal, Rig.Console },
          pre: new[] { "p_cryo", "c_solar_industry" }, cost: new[] { C(Item.IngotAl, 3), C(Item.IngotTi, 1) }, fx: new[] { F(Stat.Liquefy, 0.70) });
        N("PROCESS", 3, "p_feed2", "Twin-string elevator", 40,
          "A second bucket string on the elevator and a bigger apron feeder.",
          "buckets run in the wear rig, flows timed", new[] { Rig.Wear, Rig.Console },
          pre: new[] { "p_feed", "c_solar_industry" }, cost: new[] { C(Item.IngotFe, 4) }, fx: new[] { F(Stat.Elevator, 1.40) });
        N("MINING", 3, "x_bwe2", "Bucket-wheel v2", 60,
          "A bigger wheel at a higher speed, its boom and discharge reinforced.",
          "a wheel segment in the spin pit, teeth in the wear rig, a field trial", new[] { Rig.Spin, Rig.Wear, Rig.Field },
          pre: new[] { "x_teeth", "c_solar_industry" }, cost: new[] { C(Item.IngotFe, 6) }, fx: new[] { F(Stat.BweRate, 1.25) });
        N("MINING", 3, "x_truck2", "40 t haul trucks", 50,
          "A longer bed and stronger axles on the same truck: twice the load a trip.",
          "an axle pulled in the tensile tester, the truck's lap on the track", new[] { Rig.Tensile, Rig.Track, Rig.Console },
          pre: new[] { "x_haul", "c_solar_industry" }, cost: new[] { C(Item.IngotFe, 6), C(Item.IngotAl, 2) }, fx: new[] { F(Stat.TruckCap, 1.5) });
        N("MINING", 3, "x_benef", "Electrostatic beneficiation", 60,
          "The regolith sorted by charge before the cells: the iron- and titanium-rich fines go in, less inert ballast.",
          "grains drop through the laser bench's field, sorted ones under the microscope", new[] { Rig.Laser, Rig.Microscope, Rig.Field },
          pre: new[] { "x_bwe", "c_solar_industry" }, cost: new[] { C(Item.FeedCrate, 4) }, fx: new[] { F(Stat.MreEnergy, 0.95), F(Stat.Elevator, 1.10) });
        N("POWER", 3, "e_track", "Two-axis tracking v2", 40,
          "The towers follow the low polar Sun better and stow faster from the dust.",
          "a drive run thousands of turns in the wear rig, its encoder on the laser bench", new[] { Rig.Wear, Rig.Laser },
          pre: new[] { "e_hjt" }, cost: new[] { C(Item.IngotAl, 2) }, fx: new[] { F(Stat.Solar, 1.08) });
        N("POWER", 3, "e_naion2", "Sodium-ion v2", 50,
          "Prussian-white cathodes with lunar iron: more energy per cell.",
          "cells cycled for weeks on the rack, one opened in the glovebox of the robots' bench", new[] { Rig.Cycler, Rig.Microscope, Rig.Thermal },
          pre: new[] { "e_naion", "c_solar_industry" }, cost: new[] { C(Item.IngotFe, 4), C(Item.AnorthiteCrate, 2) }, fx: new[] { F(Stat.BatteryCap, 1.35) });
        N("ROBOTICS", 3, "r_charge", "Fast charging", 40,
          "Robot packs that take a charge in half the time without heating up.",
          "packs charged hard on the rack and watched in the chamber", new[] { Rig.Cycler, Rig.Thermal },
          pre: new[] { "r_battery2" }, fx: new[] { F(Stat.RobotDrain, 0.90), F(Stat.RobotBattery, 1.15) });
        N("ROBOTICS", 3, "r_planner", "Site planner AI", 50,
          "The robots plan the building site together: fewer trips, less waiting for parts.",
          "the console replays building sites while a robot walks the track", new[] { Rig.Console, Rig.Track },
          pre: new[] { "r_tools3" }, fx: new[] { F(Stat.BuildTime, 0.85) });
        N("MATERIALS", 3, "m_print2", "Multi-head printing", 60,
          "Two heads on the gantry and a hotter crucible: parts print in less time.",
          "parts printed in the furnace's crucible, cut in two on the press, measured", new[] { Rig.Furnace, Rig.Press, Rig.Microscope },
          pre: new[] { "m_alsi", "c_solar_industry" }, cost: new[] { C(Item.IngotTi, 2) }, fx: new[] { F(Stat.PrintTime, 0.80) });
        N("MATERIALS", 3, "m_electronics", "Basic lunar electronics", 120,
          "Power electronics and simple logic from lunar silicon (no advanced chips): the kits need much less from the Earth.",
          "a wafer patterned with the laser, a kitten checks it at the microscope desk", new[] { Rig.Laser, Rig.Microscope, Rig.Thermal, Rig.Console },
          pre: new[] { "e_hjt" }, cost: new[] { C(Item.IngotSi, 8), C(Item.IngotAl, 2) }, fx: new[] { F(Stat.PrintTime, 0.90), F(Stat.BuildTime, 0.95) });
        N("SCIENCE", 3, "s_dust", "Dust and the human body", 50,
          "The sharp lunar dust studied in the glovebox: better seals and filters, fewer repairs.",
          "a kitten at the glovebox, another at the microscope desk", new[] { Rig.Glovebox, Rig.Scope, Rig.Board },
          pre: new[] { "s_method" }, lab: LabKind.Science, fx: new[] { F(Stat.RobotDrain, 0.95), F(Stat.BweRate, 1.05) });
        N("SCIENCE", 3, "s_greenhouse", "Lunar greenhouse", 60,
          "Plants under pink LEDs in lunar regolith with nutrients: fresh food and a happier crew.",
          "a kitten tends the green racks under pink light", new[] { Rig.Greenhouse, Rig.Scope, Rig.Board },
          pre: new[] { "s_crew_med" }, lab: LabKind.Science, fx: new[] { F(Stat.LabSpeed, 1.10), F(Stat.FarmGrowth, 1.20) });
        N("SCIENCE", 3, "s_seismic", "Seismic network", 40,
          "Seismometers set out round the colony listen to the Moon's quakes: where the ground is firm for the big plants.",
          "a kitten carries a seismometer out, sets it down and walks back", new[] { Rig.Deploy, Rig.Board },
          pre: new[] { "s_geo1" }, lab: LabKind.Science, fx: new[] { F(Stat.BuildTime, 0.95) });
        // the gate: tier 4 (the nuclear age)
        N("COLONY", 3, "c_nuclear", "Lunar fission licence", 90,
          "From here on, to grow the colony you need nuclear power for the big smelters: the safety case, the site and the plan for the reactor modules from the Earth (2 cargo ships, 4 modules).",
          "the robots test shield blocks on the press, a kitten presents the safety case at the screen wall", new[] { Rig.Press, Rig.Thermal, Rig.Console },
          pre: new[] { "c_solar_industry", "e_hjt", "p_current1" }, cost: new[] { C(Item.IngotFe, 8), C(Item.PadTiles, 4), C(Item.IngotTi, 2) }, unlock: new[] { "nuke_t4", "battery_t3" }, gate: 4, needs: "t4");

        // ================================================================================================ TIER 4 - NUCLEAR (days 900-1200)
        N("POWER", 4, "e_fuel", "Slag fluorination", 80,
          "Thorium and uranium recovered from the MRE slag by fluorination (as the Oak Ridge MSRE's fuel processing): the reactors fed from the Moon.",
          "slag milled in the wear rig, fluorinated in the furnace, a cask sample in the glovebox", new[] { Rig.Wear, Rig.Furnace, Rig.Microscope },
          pre: new[] { "c_nuclear" }, cost: new[] { C(Item.IngotTi, 3), C(Item.IngotFe, 3) }, unlock: new[] { "fuel_plant" });
        N("PROCESS", 4, "p_couple", "Nuclear process heat", 90,
          "The reactor's 700 C salt preheats the regolith before the cells: less electricity for each kg of oxygen.",
          "a salt-to-gas exchanger tested in the furnace and the chamber, a kitten signs off the design", new[] { Rig.Furnace, Rig.Thermal, Rig.Console },
          pre: new[] { "c_nuclear", "p_slagheat" }, cost: new[] { C(Item.IngotFe, 6), C(Item.IngotTi, 2) }, fx: new[] { F(Stat.MreEnergy, 0.88) });
        N("POWER", 4, "e_sco2", "High-temperature sCO2 turbine", 120,
          "The turbo-alternators run hotter with lunar nickel alloys: more electricity from the same heat.",
          "a turbine rotor spun in the pit, its blades pulled and looked at", new[] { Rig.Spin, Rig.Tensile, Rig.Microscope },
          pre: new[] { "c_nuclear" }, cost: new[] { C(Item.IngotTi, 4), C(Item.IngotFe, 4) }, fx: new[] { F(Stat.ReactorEta, 1.12) });
        N("POWER", 4, "e_rad", "High-emissivity radiators", 70,
          "A ceramic coating that glows better in the infrared: each panel throws away more heat.",
          "a coated panel glowing in the chamber, measured on the laser bench", new[] { Rig.Thermal, Rig.Laser },
          pre: new[] { "c_nuclear" }, cost: new[] { C(Item.IngotAl, 4), C(Item.FeedCrate, 2) }, fx: new[] { F(Stat.Radiator, 1.25) });
        N("POWER", 4, "e_fuel2", "Fuel salt plant v2", 90,
          "Better fluorination and cold traps: more thorium from the same slag.",
          "slag fluorinated in the furnace, a kitten checks the yield in the glovebox", new[] { Rig.Furnace, Rig.Microscope, Rig.Console },
          pre: new[] { "e_fuel" }, cost: new[] { C(Item.IngotTi, 2) }, fx: new[] { F(Stat.FuelRecovery, 1.15), F(Stat.FuelSlag, 1.5) });
        N("PROCESS", 4, "p_current2", "Very-high-current cells", 120,
          "Cells sized for the reactor's power: a deeper melt, water-free cooled busbars, much more oxygen each.",
          "the mini cell pushed hard in the furnace, busbars glowing in the chamber", new[] { Rig.Furnace, Rig.Thermal, Rig.Console },
          pre: new[] { "p_current1", "c_nuclear" }, cost: new[] { C(Item.IngotAl, 8), C(Item.IngotTi, 2) }, fx: new[] { F(Stat.CellCurrent, 1.25) });
        N("PROCESS", 4, "p_anode3", "Cermet anodes", 100,
          "Ceramic-metal anodes that barely wear: the cells run months between changes.",
          "anodes pressed hot, run in the mini cell, sectioned", new[] { Rig.Press, Rig.Furnace, Rig.Microscope },
          pre: new[] { "p_anode2", "c_nuclear" }, cost: new[] { C(Item.IngotFe, 4), C(Item.IngotTi, 4) }, fx: new[] { F(Stat.AnodeLife, 2.0), F(Stat.MreEnergy, 0.95) });
        N("PROCESS", 4, "p_insul2", "Vacuum-jacketed cells", 80,
          "The cells wrapped in vacuum multilayer insulation (the Moon's vacuum is free): far less heat lost.",
          "a cell shell baked in the chamber, its heat leak measured", new[] { Rig.Thermal, Rig.Console },
          pre: new[] { "p_lining", "c_nuclear" }, cost: new[] { C(Item.IngotAl, 4) }, fx: new[] { F(Stat.CellKeep, 0.70), F(Stat.MreEnergy, 0.97) });
        N("MINING", 4, "x_bwe3", "Bucket-wheel v3", 100,
          "A colony-sized wheel: the boom lengthened, the drive doubled.",
          "a drive in the spin pit, field runs", new[] { Rig.Spin, Rig.Field, Rig.Console },
          pre: new[] { "x_bwe2", "c_nuclear" }, cost: new[] { C(Item.IngotFe, 8) }, fx: new[] { F(Stat.BweRate, 1.30) });
        N("MINING", 4, "x_fleet", "Fleet dispatch", 70,
          "The trucks dispatched as one fleet: no two at the same dump, no empty runs.",
          "the console replays the fleet, a robot on the test track", new[] { Rig.Console, Rig.Track },
          pre: new[] { "x_truck2", "c_nuclear" }, fx: new[] { F(Stat.TruckSpeed, 1.20) });
        N("ROBOTICS", 4, "r_swarm", "Swarm construction", 90,
          "The robots work the same element in pairs and hand parts on: the big plants go up faster.",
          "two robots on the track carrying together, the console watching", new[] { Rig.Track, Rig.Console, Rig.Press },
          pre: new[] { "r_planner", "c_nuclear" }, fx: new[] { F(Stat.BuildTime, 0.80) });
        N("ROBOTICS", 4, "r_actuators", "Lunar-made actuators", 100,
          "Motors and gearboxes for the robots printed and wound on the Moon: lighter and more efficient.",
          "a gearbox run in the wear rig, a motor in the spin pit", new[] { Rig.Wear, Rig.Spin, Rig.Microscope },
          pre: new[] { "m_print2", "c_nuclear" }, cost: new[] { C(Item.IngotFe, 4), C(Item.IngotAl, 2) }, fx: new[] { F(Stat.RobotDrain, 0.85) });
        N("MATERIALS", 4, "m_superalloy", "Lunar nickel superalloys", 110,
          "Nickel from the meteoritic iron, refined in vacuum: hot parts for the turbines and the cells.",
          "a melt in the furnace, test bars pulled hot in the tensile tester", new[] { Rig.Furnace, Rig.Tensile, Rig.Microscope },
          pre: new[] { "m_caster", "c_nuclear" }, cost: new[] { C(Item.IngotFe, 6) }, fx: new[] { F(Stat.CastSpeed, 1.30), F(Stat.ReactorEta, 1.03) });
        N("SCIENCE", 4, "s_radbio", "Radiation biology", 90,
          "The crew's exposure near the reactors measured and the shielding of the habitats improved.",
          "a kitten at the glovebox with dosimeters, another sets one out in the field", new[] { Rig.Glovebox, Rig.Deploy, Rig.Board },
          pre: new[] { "s_dust", "c_nuclear" }, lab: LabKind.Science, fx: new[] { F(Stat.LabSpeed, 1.15) });
        N("SCIENCE", 4, "s_telescope", "Polar telescope", 80,
          "A small telescope on the crater rim (always dark sky in the cold traps' shadow): the colony's science draws attention and know-how.",
          "a kitten at the telescope at night, another at the screen wall", new[] { Rig.Telescope, Rig.Board },
          pre: new[] { "s_seismic" }, lab: LabKind.Science, fx: new[] { F(Stat.LabSpeed, 1.10) });
        // the gate: tier 5 (beyond 1500 t a day)
        N("COLONY", 4, "c_mega", "Lunar megaprojects", 150,
          "The colony makes more oxygen than it uses: a lunar propellant economy (1500 t of LOX a day and beyond), a mass driver someday.",
          "every rig in the lab in turn, the kittens at the screen wall", new[] { Rig.Furnace, Rig.Spin, Rig.Thermal, Rig.Console },
          pre: new[] { "p_couple", "e_sco2", "p_current2", "x_bwe3" }, cost: new[] { C(Item.IngotFe, 10), C(Item.IngotAl, 10), C(Item.IngotTi, 4) }, gate: 5, needs: "t5");

        // ================================================================================================ TIER 5 - MEGAPROJECTS (beyond 1500 t a day)
        N("PROCESS", 5, "p_current3", "Giga-cells", 200,
          "Cells the size of aluminium pots on the Earth (hundreds of kA): the most oxygen per cell the melt allows.",
          "the mini cell at its limit, the console logging the arcs", new[] { Rig.Furnace, Rig.Console, Rig.Thermal },
          pre: new[] { "p_current2", "c_mega" }, cost: new[] { C(Item.IngotAl, 12) }, fx: new[] { F(Stat.CellCurrent, 1.20) });
        N("PROCESS", 5, "p_thermo", "Near-thermodynamic MRE", 220,
          "Every loss hunted down: the cells within ~1.5 times the oxides' theoretical energy (~4-5 kWh a kg of O2 is the floor).",
          "weeks of runs in the furnace and the chamber, a kitten checks the energy balance", new[] { Rig.Furnace, Rig.Thermal, Rig.Microscope, Rig.Console },
          pre: new[] { "p_couple", "p_anode3", "c_mega" }, cost: new[] { C(Item.IngotTi, 6) }, fx: new[] { F(Stat.MreEnergy, 0.90) });
        N("PROCESS", 5, "p_liq2", "Liquefier v3", 120,
          "A bigger turbo-Brayton with cold energy recovered from the LOX already made.",
          "rotors in the spin pit, cold heads in the chamber", new[] { Rig.Spin, Rig.Thermal },
          pre: new[] { "p_liquefier", "c_mega" }, cost: new[] { C(Item.IngotAl, 4) }, fx: new[] { F(Stat.Liquefy, 0.80) });
        N("POWER", 5, "e_brayton2", "Combined-cycle conversion", 200,
          "A bottoming cycle on the turbines' waste heat: still more electricity per MW of fission.",
          "a second rotor spun in the pit, the chamber hot", new[] { Rig.Spin, Rig.Thermal, Rig.Console },
          pre: new[] { "e_sco2", "c_mega" }, cost: new[] { C(Item.IngotTi, 6) }, fx: new[] { F(Stat.ReactorEta, 1.08) });
        N("POWER", 5, "e_rad2", "Liquid-droplet radiators", 180,
          "Sheets of hot droplets spray and are caught again: a huge radiating area for little mass.",
          "a droplet sheet sprayed in the chamber, caught and weighed", new[] { Rig.Thermal, Rig.Laser, Rig.Console },
          pre: new[] { "e_rad", "c_mega" }, cost: new[] { C(Item.IngotAl, 6) }, fx: new[] { F(Stat.Radiator, 1.30) });
        N("MINING", 5, "x_wheel4", "Twin-wheel excavators", 160,
          "Two wheels on one crawler: the excavator digs twice as much.",
          "wheels in the spin pit, field runs", new[] { Rig.Spin, Rig.Field, Rig.Wear },
          pre: new[] { "x_bwe3", "c_mega" }, cost: new[] { C(Item.IngotFe, 12) }, fx: new[] { F(Stat.BweRate, 1.40) });
        N("MINING", 5, "x_truck3", "80 t haul trucks", 120,
          "Lunar-built trucks twice the size.",
          "axles in the tensile tester, laps on the track", new[] { Rig.Tensile, Rig.Track },
          pre: new[] { "x_truck2", "c_mega" }, cost: new[] { C(Item.IngotFe, 10) }, fx: new[] { F(Stat.TruckCap, 1.6) });
        N("PROCESS", 5, "p_feed3", "Pneumatic-free feed lines", 120,
          "Vibrating feeders and screw conveyors made for vacuum: the cells never starve.",
          "a screw run in the wear rig, flows timed at the console", new[] { Rig.Wear, Rig.Console },
          pre: new[] { "p_feed2", "c_mega" }, cost: new[] { C(Item.IngotFe, 6) }, fx: new[] { F(Stat.Elevator, 1.50) });
        N("ROBOTICS", 5, "r_gen2", "Optimus generation 2 retrofit", 200,
          "Lunar-made limbs and packs on the Earth's brains: the robots work longer and faster.",
          "a robot walks the track on new legs, packs cycle on the rack", new[] { Rig.Track, Rig.Cycler, Rig.Spin },
          pre: new[] { "r_actuators", "r_swarm", "c_mega" }, cost: new[] { C(Item.IngotAl, 6), C(Item.IngotTi, 4) }, fx: new[] { F(Stat.RobotBattery, 1.40), F(Stat.BuildTime, 0.85) });
        N("MATERIALS", 5, "m_print3", "Industrial printing", 160,
          "Printer farms with powder beds made from lunar metal: big parts in hours.",
          "parts printed, cut and measured", new[] { Rig.Furnace, Rig.Press, Rig.Microscope },
          pre: new[] { "m_print2", "c_mega" }, cost: new[] { C(Item.IngotTi, 4) }, fx: new[] { F(Stat.PrintTime, 0.70) });
        N("SCIENCE", 5, "s_university", "Lunar university", 200,
          "The colony teaches: new crews trained on the Moon, every lab faster.",
          "kittens at the screen wall and the glovebox, all the desks busy", new[] { Rig.Board, Rig.Glovebox, Rig.Scope },
          pre: new[] { "s_radbio", "s_telescope", "c_mega" }, lab: LabKind.Science, fx: new[] { F(Stat.LabSpeed, 1.30) });
        N("POWER", 5, "e_solar4", "Thin-film lunar arrays", 150,
          "Thin-film cells laid straight on the regolith by a rover (as Lunar Resources propose): solar fields by the square kilometre.",
          "a film coupon in the chamber and on the laser bench", new[] { Rig.Thermal, Rig.Laser, Rig.Field },
          pre: new[] { "e_track", "c_mega" }, cost: new[] { C(Item.IngotSi, 8) }, fx: new[] { F(Stat.Solar, 1.15) });

        // ================================================================================================ UPGRADES - repeatable, +5 % a level (11-20)
        // tier 1: from the start
        Up(1, "u_build", "Construction drill", 10, "The crews drill the same joints again and again: every building element takes 5 % less time a level.",
           "robots bolt test joints on the press frame against the clock", new[] { Rig.Press, Rig.Console }, new[] { Stat.BuildTime }, new[] { C(Item.IngotFe, 2) });
        Up(1, "u_drain", "Robot efficiency", 10, "Motor drives and gait retuned: the Optimus use 5 % less power a level.",
           "an Optimus walks laps of the test track, its draw logged", new[] { Rig.Track, Rig.Console }, new[] { Stat.RobotDrain }, new[] { C(Item.IngotAl, 1) });
        Up(1, "u_print", "Print speed", 10, "Faster toolpaths and hotter beds, qualified coupon by coupon: printing 5 % faster a level.",
           "coupons printed and pulled in the tensile tester", new[] { Rig.Tensile, Rig.Microscope }, new[] { Stat.PrintTime }, new[] { C(Item.IngotAl, 1), C(Item.IngotFe, 1) });
        // tier 2
        Up(2, "u_lab", "Research methods", 14, "Better instruments and better habits: every lab 5 % faster a level.",
           "kittens at the screen wall and the glovebox", new[] { Rig.Board, Rig.Glovebox }, new[] { Stat.LabSpeed }, Array.Empty<(Item, int)>(), LabKind.Science);
        Up(2, "u_dig", "Mining machines", 14, "Teeth, drums and sweeps worn in the wear rig and redesigned: the prospectors and drum excavators +5 % a level.",
           "a tooth run in the wear rig, a robot on the field", new[] { Rig.Wear, Rig.Field }, new[] { Stat.DrumLoad, Stat.ScanSpeed }, new[] { C(Item.IngotFe, 2) });
        Up(2, "u_battery", "Robot batteries", 14, "Cells cycled on the rack, the packs rebuilt: the Optimus' battery +5 % a level.",
           "packs cycle on the rack", new[] { Rig.Cycler, Rig.Thermal }, new[] { Stat.RobotBattery }, new[] { C(Item.IngotAl, 1), C(Item.IngotSi, 1) });
        Up(2, "u_t1", "T1 plant tuning", 14, "The first plant's furnace and cells tuned again: its rates +5 % a level.",
           "a sample melted in the vacuum furnace", new[] { Rig.Furnace, Rig.Console }, new[] { Stat.T1Plant }, new[] { C(Item.FeedCrate, 2) });
        // tier 3
        Up(3, "u_feed", "Refinery feed", 20, "The bucket elevator and feeders: the refinery's feed +5 % a level.",
           "a feeder run in the wear rig", new[] { Rig.Wear, Rig.Console }, new[] { Stat.Elevator }, new[] { C(Item.IngotFe, 3) });
        Up(3, "u_current", "Cell current", 20, "Bigger electrodes, better contacts: the MRE cells +5 % current a level.",
           "a mini cell run hot in the vacuum furnace", new[] { Rig.Furnace, Rig.Microscope }, new[] { Stat.CellCurrent }, new[] { C(Item.IngotFe, 2), C(Item.IngotAl, 1) });
        Up(3, "u_mre", "Cell energy", 20, "Losses chased in the melt: 5 % less energy per kg of oxygen a level - down to the thermodynamic floor (4.5 kWh/kg).",
           "a mini cell in the furnace, its voltage logged", new[] { Rig.Furnace, Rig.Console }, new[] { Stat.MreEnergy }, new[] { C(Item.FeedCrate, 2), C(Item.IngotFe, 1) });
        Up(3, "u_solar", "Solar output", 20, "Cells, covers and trackers: the arrays +5 % a level.",
           "a PV coupon on the laser bench", new[] { Rig.Laser, Rig.Thermal }, new[] { Stat.Solar }, new[] { C(Item.IngotSi, 2) });
        Up(3, "u_store", "Battery capacity", 20, "Denser electrodes: every battery +5 % capacity a level.",
           "cells cycle on the rack", new[] { Rig.Cycler, Rig.Console }, new[] { Stat.BatteryCap }, new[] { C(Item.IngotAl, 2) });
        // tier 4
        Up(4, "u_bwe", "Bucket-wheel output", 30, "Buckets and slewing drives: the bucket-wheel excavators +5 % a level.",
           "a bucket lip in the wear rig", new[] { Rig.Wear, Rig.Tensile }, new[] { Stat.BweRate }, new[] { C(Item.IngotFe, 4) });
        Up(4, "u_haul", "Haulage", 30, "Faster and bigger trucks: speed and load +5 % a level.",
           "axles in the tensile tester, laps on the track", new[] { Rig.Tensile, Rig.Track }, new[] { Stat.TruckSpeed, Stat.TruckCap }, new[] { C(Item.IngotFe, 3), C(Item.IngotAl, 1) });
        Up(4, "u_liq", "Liquefaction", 30, "Better cold boxes: 5 % less energy to liquefy the oxygen a level (down to ~0.22 kWh/kg).",
           "a cold head in the thermal chamber", new[] { Rig.Thermal, Rig.Console }, new[] { Stat.Liquefy }, new[] { C(Item.IngotAl, 3) });
        Up(4, "u_cast", "Casting and anodes", 30, "The caster and the inert anodes: casting faster and anodes lasting longer, +5 % a level.",
           "an anode coupon in the furnace, a casting timed", new[] { Rig.Furnace, Rig.Microscope }, new[] { Stat.CastSpeed, Stat.AnodeLife }, new[] { C(Item.IngotFe, 3) });
        // tier 5
        Up(5, "u_eta", "Reactor efficiency", 45, "The power conversion tuned: the reactors +5 % efficiency a level (up to 52 %).",
           "a turbine model spun in the spin pit", new[] { Rig.Spin, Rig.Console }, new[] { Stat.ReactorEta }, new[] { C(Item.IngotTi, 1), C(Item.IngotFe, 3) });
        Up(5, "u_rad", "Radiator panels", 45, "Thinner, hotter panels: each radiator panel rejects 5 % more a level.",
           "a panel coupon in the thermal chamber", new[] { Rig.Thermal, Rig.Laser }, new[] { Stat.Radiator }, new[] { C(Item.IngotAl, 4) });
        Up(5, "u_fuel", "Fuel salt process", 45, "The mill, the fluorinator and the cold traps: slag throughput and recovery +5 % a level (recovery up to 97 %).",
           "a slag sample milled and fluorinated", new[] { Rig.Furnace, Rig.Microscope }, new[] { Stat.FuelSlag, Stat.FuelRecovery }, new[] { C(Item.IngotFe, 4) });
        Up(5, "u_keep", "Cell insulation", 45, "Better linings: 5 % less heat lost to keep a cell molten a level.",
           "a lining coupon in the thermal chamber", new[] { Rig.Thermal, Rig.Press }, new[] { Stat.CellKeep }, new[] { C(Item.Refractory, 1) });
    }
}
