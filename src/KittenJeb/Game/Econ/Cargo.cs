using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Base;

namespace KittenJeb.Game.Econ;

/// <summary>
/// What a cargo ship carries (user 12-25: "poder cargar la ship HLS Cargo con los materiales que se quiera hasta un máximo ... cada Cargo ship puedas elegir si
/// quieres 2 cajas de Optimus, el reactor nuclear, el mini"). Two crates: each an Optimus crate or a supply container; a container has 1000 slots and a
/// mass limit, and every thing takes its slots, its kilos and its dollars. The ship's name keeps its load until it is opened on the ground.
/// </summary>
internal static class Cargo
{
    public const int Slots = 1000;
    public const double MaxKg = 45000;
    public const double OptimusCrateUsd = 6e6, FreightPerKg = 1500;
    public const string Module = "module";

    public enum Bay { Optimus, Supplies, Empty, Rover }          // (saved by number: new ones at the end)

    /// <summary>One container's contents, by the goods' names.</summary>
    public sealed class Box
    {
        public Bay Kind { get; set; }
        public Dictionary<string, int> Goods { get; set; } = new();
        public Box Copy() => new() { Kind = Kind, Goods = new(Goods) };
    }

    public sealed class Load
    {
        public Box A { get; set; } = new();
        public Box B { get; set; } = new();
        public Box this[int i] => i == 0 ? A : B;
        public Load Copy() => new() { A = A.Copy(), B = B.Copy() };
    }

    public sealed record Good(string Id, string Name, string Group, int Slots, double Kg, double Usd, Item Item, string Note);

    public static readonly string[] Groups = { "MACHINES", "ENERGY", "BUILDING PARTS", "METALS", "SUPPLIES" };

    private static List<Good>? _all;
    private static Dictionary<string, Good>? _byId;

    /// <summary>Everything the Earth sells. Vehicles and the T4 module are not items: they are set down beside the container when it opens.</summary>
    public static List<Good> All
    {
        get
        {
            if (_all != null) return _all;
            var l = new List<Good>
            {
                new("prospector", "Prospector rover", Groups[0], 45, 420, 12e6, Item.None, "Maps what the ground holds and drills cores."),
                new("excavator", "Drum excavator", Groups[0], 40, 380, 10e6, Item.None, "Digs regolith and takes it to the refinery."),
                new("truck", "Haul truck", Groups[0], 380, 9000, 30e6, Item.None, "Carries the bucket-wheel excavator's regolith."),
                new("bwe", "Bucket-wheel excavator", Groups[0], 900, 28000, 75e6, Item.None, "Digs by the hundred tonnes. It needs a haul truck beside it."),
            };
            void I(Item it, string group, int slots, double usd, string note = "")
            {
                ItemDef d = BaseCatalog.Of(it);
                l.Add(new Good(it.ToString(), HudKit.Short(d.Name), group, slots, d.MassKg, usd, it, note.Length > 0 ? note : HudKit.Sub(d.Name)));
            }
            I(Item.Hauler, Groups[0], 35, 3e6, "Small battery truck for the T1 drills.");
            I(Item.MiniReactor, Groups[1], 180, 45e6, "175 kW day and night for ten years.");
            l.Add(new(Module, "T4 reactor module", Groups[1], 950, 38000, 220e6, Item.None, "Thorium breeder with its first fuel. For a T4 site whose cradle is built."));
            I(Item.MarsModule, Groups[0], 90, 22e6, "Mars only. Five make a propellant plant.");
            I(Item.FarmModule, Groups[0], 68, 32e6, "Mars only. 13 start a level 2 farm, 4 more a line.");
            I(Item.MarsSqd, Groups[0], 90, 18e6, "Mars only. Plugs into a ship and fills it.");
            I(Item.MarsRtg, Groups[1], 30, 35e6, "2.4 kW day and night, in any dust storm.");
            I(Item.KitSolar, Groups[1], 4, 0.25e6);
            I(Item.PvModule, Groups[1], 4, 0.06e6);
            I(Item.Battery, Groups[1], 2, 0.12e6);
            I(Item.BatteryT2, Groups[1], 10, 0.6e6);
            I(Item.BatteryT3, Groups[1], 40, 6e6);
            I(Item.Cable, Groups[1], 1, 0.02e6);
            I(Item.FuelCanister, Groups[1], 10, 8e6);
            I(Item.KitSystems, Groups[2], 8, 0.7e6);
            I(Item.KitAirlock, Groups[2], 14, 1.1e6);
            I(Item.KitInterior, Groups[2], 8, 0.3e6);
            I(Item.Beam, Groups[2], 2, 0.015e6);
            I(Item.Plate, Groups[2], 2, 0.012e6);
            I(Item.Footing, Groups[2], 2, 0.01e6);
            I(Item.PadTiles, Groups[2], 4, 0.012e6);
            I(Item.PipeSection, Groups[2], 3, 0.03e6);
            I(Item.Refractory, Groups[2], 4, 0.03e6);
            I(Item.AnodeSet, Groups[2], 8, 0.25e6);
            I(Item.SodiumLamp, Groups[2], 2, 0.03e6);
            I(Item.IngotFe, Groups[3], 1, 0.002e6);
            I(Item.IngotAl, Groups[3], 1, 0.003e6);
            I(Item.IngotCu, Groups[3], 1, 0.004e6);
            I(Item.IngotTi, Groups[3], 1, 0.012e6);
            I(Item.IngotSi, Groups[3], 1, 0.006e6);
            I(Item.IngotAlSi, Groups[3], 1, 0.008e6);
            I(Item.FeedCrate, Groups[3], 2, 0.002e6);
            I(Item.O2Bottle, Groups[4], 2, 0.01e6);
            I(Item.WaterBottle, Groups[4], 2, 0.006e6);
            I(Item.H2Bottle, Groups[4], 2, 0.012e6);
            I(Item.FoodCrate, Groups[4], 3, 0.01e6);
            return _all = l;
        }
    }

    public static Good? Of(string id)
    {
        _byId ??= All.ToDictionary(g => g.Id);
        return _byId.GetValueOrDefault(id);
    }

    // ------------------------------------------------------------------ sums and limits
    public static (int slots, double kg, double usd) Sum(Box b)
    {
        if (b.Kind == Bay.Optimus) return (Slots, 6000, OptimusCrateUsd);
        if (b.Kind == Bay.Empty) return (0, 0, 0);
        if (b.Kind == Bay.Rover) return (Slots, Rover.RoverGeo.Kg, Rover.RoverCargo.Usd);
        int s = 0; double kg = 0, usd = 0;
        foreach (var (id, n) in b.Goods) if (Of(id) is Good g && n > 0) { s += g.Slots * n; kg += g.Kg * n; usd += g.Usd * n; }
        return (s, kg, usd);
    }

    public static double Price(Load l) => Sum(l.A).usd + Sum(l.B).usd;

    /// <summary>How many more of it fit in this container.</summary>
    public static int Room(Box b, Good g)
    {
        if (b.Kind != Bay.Supplies) return 0;
        var (s, kg, _) = Sum(b);
        return Math.Max(0, Math.Min((Slots - s) / g.Slots, (int)Math.Floor((MaxKg - kg + 1e-6) / g.Kg)));
    }

    /// <summary>Up to n more (n below zero: fewer). What was really put in or out.</summary>
    public static int Put(Box b, string id, int n)
    {
        if (Of(id) is not Good g || b.Kind != Bay.Supplies) return 0;
        int have = b.Goods.GetValueOrDefault(id);
        int d = n >= 0 ? Math.Min(n, Room(b, g)) : -Math.Min(-n, have);
        if (have + d <= 0) b.Goods.Remove(id); else b.Goods[id] = have + d;
        return d;
    }

    /// <summary>Another kind for this place. A container never filled starts with the first base's; one emptied on purpose stays empty when its own button is pressed again (426).</summary>
    public static void Choose(Box b, Bay k)
    {
        if (b.Kind == k) return;
        b.Kind = k;
        if (k == Bay.Supplies && b.Goods.Count == 0) b.Goods = FirstBase().Goods;
    }

    // ------------------------------------------------------------------ ready loads
    /// <summary>The first base's container, as every cargo ship carried until 12-25 (ColonyKit.Manifest and its four machines).</summary>
    public static Box FirstBase()
    {
        var b = new Box { Kind = Bay.Supplies };
        foreach (var (it, n) in ColonyKit.Manifest()) b.Goods[it.ToString()] = n;
        b.Goods["prospector"] = 2; b.Goods["excavator"] = 2;
        return b;
    }

    public static Load Standard() => new() { A = new Box { Kind = Bay.Optimus }, B = FirstBase() };

    public static readonly (string name, string note)[] Presets =
    {
        ("First base", "Everything to start from nothing"), ("Power", "Mini reactors, batteries and cable"), ("Reactor", "The T4 module, nothing else fits"),
        ("Digging", "Bucket-wheel excavator"), ("Building", "Kits, beams and plates to grow fast"), ("Mars", "Propellant plant, refuelling robot, two reactors"), ("Fuel farm", "Level 2 farm with its first line"), ("Farm lines", "Its second and third line"), ("Empty", "Choose it all yourself"),
    };

    public static Box Preset(string name)
    {
        if (name == "First base") return FirstBase();
        var b = new Box { Kind = Bay.Supplies };
        void P(string id, int n) => Put(b, id, n);
        switch (name)
        {
            case "Power": P("MiniReactor", 3); P("BatteryT2", 24); P("Cable", 40); P("KitSolar", 40); break;
            case "Reactor": P(Module, 1); P("Cable", 20); break;
            case "Digging": P("bwe", 1); P("Cable", 20); P("IngotFe", 40); break;
            case "Mars": P("MarsModule", 5); P("MarsSqd", 1); P("MarsRtg", 1); P("MiniReactor", 2); P("Cable", 10); P("PipeSection", 20); break;
            case "Fuel farm": P("FarmModule", 13); P("Beam", 16); P("PipeSection", 5); P("Cable", 8); break;
            case "Farm lines": P("FarmModule", 8); P("MarsSqd", 1); P("PipeSection", 40); P("Cable", 20); break;
            case "Building": P("KitSystems", 21); P("KitAirlock", 4); P("KitInterior", 8); P("Beam", 90); P("Plate", 80); P("Footing", 48); P("PadTiles", 24); P("Cable", 32); P("KitSolar", 16); break;
        }
        return b;
    }

    /// <summary>The load being prepared for the next ship (kept with the game).</summary>
    public static Load Plan => Money.S.Plan ??= Standard();

    // ------------------------------------------------------------------ the ships that carry one
    private static bool Split(string crate, out string ship, out int bay)
    {
        bay = crate.EndsWith(" crate 2", StringComparison.Ordinal) ? 1 : crate.EndsWith(" crate", StringComparison.Ordinal) ? 0 : -1;
        ship = bay < 0 ? "" : crate[..^(bay == 1 ? 8 : 6)];
        return bay >= 0;
    }

    /// <summary>What crate n of this ship is: by its load, or as before 12-25 (the colony's ship: robots, then supplies; any other: robots).</summary>
    public static Bay BayOf(string ship, int n) =>
        Money.S.Loads.TryGetValue(Fleet.LoadKey(ship), out Load? l) ? l[n].Kind
        : n == 1 && ship.StartsWith(CargoLift.StarterId, StringComparison.Ordinal) ? Bay.Supplies : Bay.Optimus;

    /// <summary>What was chosen for this ship; null: nobody wrote it down.</summary>
    public static Load? LoadOf(string ship) => Money.S.Loads.GetValueOrDefault(Fleet.LoadKey(ship));

    /// <summary>A crate of a ship whose load was chosen.</summary>
    public static bool Chosen(string crate) => Split(crate, out string ship, out _) && Money.S.Loads.ContainsKey(Fleet.LoadKey(ship));

    public static bool IsSupply(string crate) => Split(crate, out string ship, out int n) && BayOf(ship, n) == Bay.Supplies;

    /// <summary>The colony's usual ship: robots first, the first base's supplies second (the tutorial tells that one).</summary>
    public static bool Usual(string ship) => !Money.S.Loads.TryGetValue(Fleet.LoadKey(ship), out Load? l) || l.A.Kind == Bay.Optimus && l.B.Kind == Bay.Supplies
        && FirstBase().Goods.All(g => l.B.Goods.GetValueOrDefault(g.Key) >= g.Value);

    /// <summary>What a supply crate holds when it opens: the parts for its container and the machines beside it.</summary>
    public static (Dictionary<Item, int> parts, List<string> machines, int modules) Open(string crate)
    {
        Box b = Split(crate, out string ship, out int n) && Money.S.Loads.TryGetValue(Fleet.LoadKey(ship), out Load? l) ? l[n] : FirstBase();
        var parts = new Dictionary<Item, int>();
        var machines = new List<string>();
        int modules = 0;
        foreach (var (id, k) in b.Goods)
        {
            if (Of(id) is not Good g || k <= 0) continue;
            if (g.Item != Item.None) parts[g.Item] = k;
            else if (id == Module) modules += k;
            else for (int i = 0; i < k; i++) machines.Add(id);
        }
        return (parts, machines, modules);
    }

    /// <summary>Something ordered from the colony's own menu: its price and its freight.</summary>
    public static double Ordered(string id) => Of(id) is Good g ? g.Usd + g.Kg * FreightPerKg : 0;
}
