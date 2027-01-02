using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;

namespace KittenJeb.Game.Base;

/// <summary>Where a machine's material waits: an output (a product waits there for an operator: to another station of the machine or to its rack)
/// or an input (operators bring material there; the machine takes it from there). Places: where each held item stands (local, on the module).</summary>
internal enum StationKind { Out, In }

internal sealed record Station(string Name, StationKind Kind, Item[] Items, double3[] Places, double2 Spot, double2 Face, int To = -1, bool Hidden = false, double Yaw = 0)
{
    public int Cap => Places.Length;
}

/// <summary>Something a machine needs a human hand for (user 11-12: "ver que tocan botones"): an operator walks to the spot, faces the panel and
/// works it for Secs (Work.Test: keying; Work.Place: handling). The machine waits for it; T (0..1) drives its animation (the furnace tilting).</summary>
internal sealed class Act
{
    public string Key = "", Name = "";
    public double2 Spot, Face;
    public Work Kind = Work.Test;
    public double Secs = 8;
    public Optimus.Bot? By;
    public bool Done;
    public double T;
    /// <summary>The crew role it belongs to (-1: any operator; the refinery T2's metal and slag operators, 11-17).</summary>
    public int Role = -1;
    /// <summary>In a kitten's paws: "kitten" the farm's own (FarmHand), "you" the player's (SciInteract); "" for the robots.</summary>
    public string Hand = "";
}

/// <summary>
/// A machine run by its crew (user 11-12: "todas estas máquinas necesitarían unos 2 Optimus por máquina para funcionar ... que se les vea llevar
/// material de un sitio a otro, los lingotes a la zona de descarga, ver que tocan botones"): the refinery (MiningWorld.Plant) and the 3D printer.
/// Two Optimus are its crew, picked from the free ones (BaseJobs.CrewWork): operator 1 carries (products off the stations, materials in from the
/// stockpiles, finished parts to the rack), operator 2 runs it (its panels: charging, pouring, tapping, starting a print; loading; the control rounds).
/// One alone does both, slower; none: it stops.
/// </summary>
internal abstract class Works
{
    public int SiteId;
    public Station[] St;
    public List<Item>[] Held;
    public List<double>[] HeldAt;            // game time each was laid (an ingot cools before it is handled)
    public List<Item>[] Incoming;            // on their way here (operators carrying)
    public int[] Reserved;                   // operators on their way to take one
    public readonly List<Act> Acts = new();
    public double RoundAt;
    public readonly List<string> Crew = new();
    public bool AutoCrew = true;
    public int Present;                      // crew at work now (BaseJobs.CrewWork)
    public double CrewFactor => CrewSize == 0 ? 1 : Math.Min(Present, CrewSize) / (double)CrewSize;
    /// <summary>How many Optimus run it (the T1 machines 2, the refinery T2 4: user 11-17).</summary>
    public virtual int CrewSize => 2;
    /// <summary>A role's kind: 0 carrying (logistics), 1 running the machine (its acts, loading, the control rounds).</summary>
    public virtual int RoleKind(int role) => role == 0 ? 0 : 1;
    public virtual string RoleName(int role) => role == 0 ? "OPERATOR 1 (logistics)" : "OPERATOR 2 (control)";
    public virtual string RoleShort(int role) => role == 0 ? "operator 1: logistics" : "operator 2: control";
    public string Status = "";
    public double DemandW, Supply = 1;       // W wanted; 0..1 of it given by the grid

    protected Works(Station[] st)
    {
        St = st;
        Held = st.Select(_ => new List<Item>()).ToArray();
        HeldAt = st.Select(_ => new List<double>()).ToArray();
        Incoming = st.Select(_ => new List<Item>()).ToArray();
        Reserved = new int[st.Length];
    }

    public abstract (string name, double2 spot, double2 face)[] Panels { get; }
    public abstract bool Running { get; }
    /// <summary>Built far enough to want its crew.</summary>
    public abstract bool Staffed(BaseWorld.Site s);
    /// <summary>The crew's place to wait, by role (local).</summary>
    public abstract double2 Post(int role);

    public static bool IsIngot(Item i) => i is Item.IngotFe or Item.IngotAl or Item.IngotTi or Item.IngotSi or Item.IngotAlSi or Item.IngotCu;
    public static double CoolS => MiningWorld.Speed > 1 ? 20 : 150;   // s of game time a fresh ingot glows in its mould before it can be lifted out

    public bool ReadyAt(int k, int i, double now) => St[k].Kind == StationKind.In || !IsIngot(Held[k][i]) || now - HeldAt[k][i] >= CoolS;
    public int ReadyIndex(int k, Item it, double now)
    {
        for (int i = 0; i < Held[k].Count; i++) if (Held[k][i] == it && ReadyAt(k, i, now)) return i;
        return -1;
    }
    public int Room(int k) => St[k].Cap - Held[k].Count - Incoming[k].Count;
    public bool Lay(int k, Item it, double now)
    {
        if (Held[k].Count >= St[k].Cap) return false;
        Held[k].Add(it);
        HeldAt[k].Add(now);
        if (this is MiningWorld.Plant) CatchUp.Made(SiteId, it);
        return true;
    }
    public void TakeAt(int k, int i) { Held[k].RemoveAt(i); HeldAt[k].RemoveAt(i); }
    public int Count(int k, Item it) => Held[k].Count(x => x == it);

    /// <summary>What an input station wants brought now (None: nothing), and where from (an input station of the machine; -1: a stockpile).</summary>
    public virtual Item WantAt(int k) => Item.None;
    public virtual int SourceOf(int k) => -1;

    /// <summary>The machine asks for a hand (once per key).</summary>
    public Act Ask(string key, string name, double2 spot, double2 face, Work kind, double secs)
    {
        Act? a = Acts.FirstOrDefault(x => x.Key == key);
        if (a != null) return a;
        a = new Act { Key = key, Name = name, Spot = spot, Face = face, Kind = kind, Secs = secs };
        Acts.Add(a);
        return a;
    }
    public Act? ActOf(string key) => Acts.FirstOrDefault(x => x.Key == key);
    /// <summary>The act with this key is done: it is removed, true.</summary>
    public bool Finished(string key)
    {
        Act? a = ActOf(key);
        if (a == null || !a.Done) return false;
        Acts.Remove(a);
        return true;
    }

    // saved
    public sealed class SavedWorks
    {
        public List<int[]> Held { get; set; } = new();
        public List<string> Crew { get; set; } = new();
        public bool Auto { get; set; } = true;
        public List<string> Acts { get; set; } = new();
    }

    public SavedWorks SaveWorks()
    {
        var f = new SavedWorks { Crew = Crew.ToList(), Auto = AutoCrew, Acts = Acts.Where(a => !a.Done).Select(a => a.Key).ToList() };
        for (int k = 0; k < St.Length; k++) f.Held.Add(Held[k].Select(x => (int)x).ToArray());
        return f;
    }

    public void LoadWorks(SavedWorks? f, double now)
    {
        if (f == null) return;
        for (int k = 0; k < St.Length && k < f.Held.Count; k++)
            foreach (int x in f.Held[k].Take(St[k].Cap)) { Held[k].Add((Item)x); HeldAt[k].Add(now - CoolS); }
        Crew.Clear();
        Crew.AddRange(f.Crew.Take(CrewSize));
        AutoCrew = f.Auto;
    }
}

// ====================================================================================================== the refinery's stations
/// <summary>The refinery's stations (user 11-12): inside it the operators carry the reactor's iron to the furnace's charging table, the TiO2 and the
/// plagioclase to the electrolysis cells' feeder; out of it the ingots (from the moulds, once cool), the bottles and the feedstock crates go to its rack.</summary>
internal static class RefineryStations
{
    public const int FurnaceMoulds = 0, ChargeTable = 1, CellMoulds = 2, CellFeeder = 3, ReactorIron = 4, ReactorTiO2 = 5, ESepBins = 6, O2 = 7, H2 = 8, Water = 9, Filler = 10;

    private static double2 A(double2 m, double x, double y) => new(m.X + x, m.Y + y);
    private static double3 A3(double2 m, double x, double y, double z) => new(m.X + x, m.Y + y, z);
    private static readonly double2 F = PlantLayout.Furnace, C = PlantLayout.Cell;

    public static readonly Station[] All =
    {
        new("the furnace's casting moulds", StationKind.Out, new[] { Item.IngotFe },
            new[] { A3(F, -1.07, -0.22, 0.60), A3(F, -0.63, -0.22, 0.60), A3(F, -1.07, 0.22, 0.60), A3(F, -0.63, 0.22, 0.60) }, A(F, -0.85, -1.45), A(F, -0.85, 0), Yaw: Math.PI / 2),
        new("the furnace's charging table", StationKind.In, new[] { Item.IronCrate },
            new[] { A3(F, 1.02, -0.52, 0.52), A3(F, 1.02, -0.52, 0.86) }, A(F, 1.02, -1.40), A(F, 1.02, -0.52), Yaw: Math.PI / 2),
        new("the electrolysis cells' moulds", StationKind.Out, new[] { Item.IngotFe, Item.IngotAl, Item.IngotTi, Item.IngotSi, Item.IngotCu },
            new[] { A3(C, -0.85, 0.62, 0.42), A3(C, -0.43, 0.62, 0.42), A3(C, -0.01, 0.62, 0.42) }, A(C, -0.43, 1.45), A(C, -0.43, 0.62), Yaw: Math.PI / 2),
        new("the electrolysis cells' feeder", StationKind.In, new[] { Item.TiO2Crate, Item.AnorthiteCrate },
            new[] { A3(C, 0.70, 0.58, 0.46), A3(C, 1.12, 0.58, 0.46) }, A(C, 0.91, 1.45), A(C, 0.91, 0.58), Yaw: Math.PI / 2),
        new("the reactor's iron discharge", StationKind.Out, new[] { Item.IronCrate }, new[] { A3(PlantLayout.Reactor, -0.95, 0.35, 0) }, A(PlantLayout.Reactor, -1.60, 0.35), A(PlantLayout.Reactor, -0.95, 0.35), To: ChargeTable, Yaw: Math.PI / 2),
        new("the reactor's residue discharge", StationKind.Out, new[] { Item.TiO2Crate }, new[] { A3(PlantLayout.Reactor, -0.95, -0.35, 0) }, A(PlantLayout.Reactor, -1.60, -0.35), A(PlantLayout.Reactor, -0.95, -0.35), To: CellFeeder, Yaw: Math.PI / 2),
        new("the electrostatic separator's bins", StationKind.Out, new[] { Item.AnorthiteCrate }, new[] { A3(PlantLayout.ESep, 0.62, -0.86, 0) }, A(PlantLayout.ESep, 0.62, -1.55), A(PlantLayout.ESep, 0.62, -0.86), To: CellFeeder, Yaw: Math.PI / 2),
        new("the oxygen filling station", StationKind.Out, new[] { Item.O2Bottle }, new[] { A3(PlantLayout.Electro, -0.60, 0.95, 0) }, A(PlantLayout.Electro, -0.60, 1.65), A(PlantLayout.Electro, -0.60, 0.95), Yaw: Math.PI / 2),
        new("the hydrogen filling station", StationKind.Out, new[] { Item.H2Bottle }, new[] { A3(PlantLayout.Electro, 0.0, 0.95, 0) }, A(PlantLayout.Electro, 0.0, 1.65), A(PlantLayout.Electro, 0.0, 0.95), Yaw: Math.PI / 2),
        new("the water filling station", StationKind.Out, new[] { Item.WaterBottle }, new[] { A3(PlantLayout.Electro, 0.60, 0.95, 0) }, A(PlantLayout.Electro, 0.60, 1.65), A(PlantLayout.Electro, 0.60, 0.95), Yaw: Math.PI / 2),
        new("the feedstock filler", StationKind.Out, new[] { Item.FeedCrate }, new[] { A3(PlantLayout.Bagger, 0, -0.30, 0.046) }, A(PlantLayout.Bagger, 0, -1.05), A(PlantLayout.Bagger, 0, -0.30)),
    };

    public static int For(Item item) { for (int k = 0; k < All.Length; k++) if (All[k].Kind == StationKind.Out && Array.IndexOf(All[k].Items, item) >= 0) return k; return -1; }

    // the operators' panels (the acts and the control rounds)
    public static readonly double2 FurnaceConsoleSpot = A(F, -0.20, -1.40), FurnaceConsole = A(F, -0.20, -0.75);
    public static readonly double2 ChargeSpot = A(F, 1.02, -1.40), ChargeFace = A(F, 1.02, -0.52);
    public static readonly double2 CellConsoleSpot = A(C, 1.95, -0.35), CellConsole = A(C, 1.30, -0.35);

    public static readonly (string name, double2 spot, double2 face)[] Panels =
    {
        ("the furnace's console", FurnaceConsoleSpot, FurnaceConsole),
        ("the magnetic separator's panel", A(PlantLayout.MagSep, 1.15, 0.29), A(PlantLayout.MagSep, 0.60, 0.29)),
        ("the electrolyser's panel", A(PlantLayout.Electro, 0.72, 1.20), A(PlantLayout.Electro, 0.72, 0.50)),
        ("the electrolysis cells' rectifier", CellConsoleSpot, CellConsole),
        ("the hopper's feeder", A(PlantLayout.Hopper, 0.30, 0.95), A(PlantLayout.Hopper, 0.30, 0.42)),
    };

    public const double RoundEvery = 240;                     // s of game time between control rounds (a machine that runs)
}

// ====================================================================================================== the 3D printer
/// <summary>Where the printer's modules stand on its pad (its frame).</summary>
internal static class PrinterLayout
{
    public static readonly double2 Bed = new(0.6, 0.0), Crucible = new(-2.9, 1.4), Hopper = new(-2.9, -1.4), IngotRack = new(-5.0, 1.4), Pallet = new(-5.0, -1.4),
        Console = new(0.6, -2.85), Junction = new(5.4, -4.0);
    public static readonly double2[] RackAt = { new(4.8, 2.9), new(4.8, 1.0), new(4.8, -0.9), new(4.8, -2.8) };
    public const double PlateZ = 0.92, PlateDrop = 0.55;      // the build plate's top at the start of a print, and how far it lowers by its end
    public const double GantryHalfY = 1.15, HeadHalfX = 1.45, HeadZ = 1.62;
}

internal sealed record Recipe(Item Out, (Item item, int n)[] In, double Minutes, bool Sinter, double PowerW);

/// <summary>The printer (user 11-12): one part at a time from its order queue (or, on AUTO, what the building sites are short of). Its operators fill
/// its ingot rack / feedstock pallet from the stockpiles, load the crucible (metal: melted, jetted drop by drop) or the hopper (regolith: spread and
/// laser-fused), start the print at the console; the part grows on the plate as it lowers; done, it is lifted off to the output rack.</summary>
internal sealed class Printer : Works
{
    public const int Rack = 0, Pallet = 1, Crucible = 2, Hopper = 3, Plate = 4;
    private static double2 A(double2 m, double x, double y) => new(m.X + x, m.Y + y);
    private static double3 A3(double2 m, double x, double y, double z) => new(m.X + x, m.Y + y, z);

    public static readonly Station[] Stations =
    {
        new("the printer's ingot rack", StationKind.In, new[] { Item.IngotFe, Item.IngotAl, Item.IngotTi, Item.IngotSi, Item.IngotAlSi, Item.IngotCu },
            new[] { A3(PrinterLayout.IngotRack, 0.05, -0.36, 0.30), A3(PrinterLayout.IngotRack, 0.05, 0.0, 0.30), A3(PrinterLayout.IngotRack, 0.05, 0.36, 0.30),
                    A3(PrinterLayout.IngotRack, 0.05, -0.36, 0.78), A3(PrinterLayout.IngotRack, 0.05, 0.0, 0.78), A3(PrinterLayout.IngotRack, 0.05, 0.36, 0.78) },
            A(PrinterLayout.IngotRack, 1.0, 0), PrinterLayout.IngotRack),
        new("the printer's feedstock pallet", StationKind.In, new[] { Item.FeedCrate },
            new[] { A3(PrinterLayout.Pallet, 0, -0.22, 0.14), A3(PrinterLayout.Pallet, 0, 0.22, 0.14), A3(PrinterLayout.Pallet, 0, -0.22, 0.48), A3(PrinterLayout.Pallet, 0, 0.22, 0.48) },
            A(PrinterLayout.Pallet, 1.0, 0), PrinterLayout.Pallet),
        new("the printer's crucible", StationKind.In, new[] { Item.IngotFe, Item.IngotAl, Item.IngotTi, Item.IngotSi, Item.IngotAlSi, Item.IngotCu },
            Enumerable.Range(0, 30).Select(i => A3(PrinterLayout.Crucible, 0, 0, 1.0)).ToArray(), A(PrinterLayout.Crucible, 0, 1.05), PrinterLayout.Crucible, Hidden: true),
        new("the printer's feedstock hopper", StationKind.In, new[] { Item.FeedCrate },
            Enumerable.Range(0, 4).Select(i => A3(PrinterLayout.Hopper, 0, 0, 1.0)).ToArray(), A(PrinterLayout.Hopper, 0, -1.05), PrinterLayout.Hopper, Hidden: true),
        new("the printer's build plate", StationKind.Out, Recipes.Select(r => r.Out).Concat(new[] { Item.MarsModule, Item.FarmModule, Item.MarsSqd }).ToArray(),
            new[] { A3(PrinterLayout.Bed, 0, 0, PrinterLayout.PlateZ) }, A(PrinterLayout.Bed, 0, 2.30), A(PrinterLayout.Bed, 0, 0.6), Hidden: true),
    };

    /// <summary>What it prints and from what (masses: ingots of 20 / 15 / 10 / 8 kg, feedstock crates of 40 kg; times at full power, game time).</summary>
    public static Recipe[] Recipes => _recipes ??= new[]
    {
        // 11-20 (user: "la mayoría de nuestros materiales finales salen del aluminio ... 4 lingotes al día es poquísimo"): the structure from what the
        // Moon gives easily - beams of lunar iron, plates of cast basalt from the tailings; aluminium kept for the conductors
        new Recipe(Item.Beam, new[] { (Item.IngotFe, 2) }, 30, false, 9000),
        new Recipe(Item.Plate, new[] { (Item.FeedCrate, 2) }, 40, true, 7000),
        new Recipe(Item.Cable, new[] { (Item.IngotAl, 2) }, 20, false, 8000),
        new Recipe(Item.Battery, new[] { (Item.IngotFe, 3), (Item.IngotAl, 1) }, 45, false, 9000),
        new Recipe(Item.KitSolar, new[] { (Item.IngotSi, 2), (Item.IngotAl, 1), (Item.FeedCrate, 1) }, 50, false, 9000),
        new Recipe(Item.IngotAlSi, new[] { (Item.IngotAl, 2), (Item.IngotSi, 1) }, 20, false, 9000),
        new Recipe(Item.SodiumLamp, new[] { (Item.IngotAl, 1), (Item.IngotFe, 1), (Item.FeedCrate, 1) }, 20, false, 9000),
        new Recipe(Item.KitInterior, new[] { (Item.IngotAl, 2), (Item.IngotAlSi, 1) }, 35, false, 9000),
        new Recipe(Item.PvModule, new[] { (Item.IngotSi, 1), (Item.IngotAl, 1), (Item.FeedCrate, 1) }, 25, false, 9000),
        new Recipe(Item.BatteryT2, new[] { (Item.IngotFe, 4), (Item.IngotAl, 2), (Item.IngotSi, 1) }, 90, false, 9000),
        new Recipe(Item.BatteryT3, new[] { (Item.IngotFe, 16), (Item.IngotAl, 8), (Item.IngotSi, 4) }, 480, false, 9000),
        new Recipe(Item.Hauler, new[] { (Item.IngotFe, 3), (Item.IngotAl, 2) }, 40, false, 9000),      // the mini hauler (12-23): cheap on purpose
        // T2 industry (user 11-17): the pipe sections, the cells' refractory and anodes, the T3 cassettes
        new Recipe(Item.PipeSection, new[] { (Item.IngotAl, 2), (Item.FeedCrate, 1) }, 30, false, 9000),
        new Recipe(Item.AnodeSet, new[] { (Item.IngotFe, 6), (Item.IngotAl, 1) }, 90, false, 9000),
        new Recipe(Item.PvCassette, new[] { (Item.IngotSi, 4), (Item.IngotAl, 3), (Item.FeedCrate, 2) }, 120, false, 9000),
        new Recipe(Item.Refractory, new[] { (Item.FeedCrate, 4) }, 60, true, 7000),
        new Recipe(Item.Footing, new[] { (Item.FeedCrate, 3) }, 40, true, 7000),
        new Recipe(Item.PadTiles, new[] { (Item.FeedCrate, 4) }, 50, true, 7000),
        // 12-23 (user: "hay varios materiales que no puedo construir con la impresora 3d que son vitales"): these two came only from the Earth, 14 and 1 in the
        // starter cargo, and the later buildings take 23 and 2. Plausible with lunar stuff: coarse silicon power electronics, aluminium wiring; metal seals
        new Recipe(Item.KitSystems, new[] { (Item.IngotSi, 4), (Item.IngotAl, 2), (Item.IngotFe, 1) }, 60, false, 9000),
        new Recipe(Item.KitAirlock, new[] { (Item.IngotFe, 4), (Item.IngotAl, 2), (Item.IngotAlSi, 1) }, 90, false, 9000),
    };
    private static Recipe[]? _recipes;
    /// <summary>The recipe as on the Moon; a printer makes its own world's (List, Of).</summary>
    public static Recipe? RecipeOf(Item i) => Recipes.FirstOrDefault(r => r.Out == i);
    public string Body = "";                 // the world it stands on (MiningWorld.PrinterOf)
    public Recipe[] List => MarsRecipes.For(Body);
    public Recipe? Of(Item i) => MarsRecipes.Of(i, Body);

    public readonly List<Item> Queue = new();
    public bool Auto = true;
    public Item Order;                       // what it is making now (None: nothing)
    public int Phase;                        // 0 gathering and loading, 1 the start asked for, 2 printing, 3 the part waits on the plate
    public string Waiting = "";              // the materials it lacks for what is ordered (none in the stockpiles), for the HUD
    public double PrintT;                    // hours printed of this part
    public int Made;

    public Printer() : base(Stations) { }

    public Recipe? Current => Order == Item.None ? null : Of(Order) ?? MarsRecipes.Machines.FirstOrDefault(m => m.r.Out == Order).r;
    public double Progress => Current is Recipe r ? Math.Clamp(PrintT / (r.Minutes * Research.M(Stat.PrintTime) / 60), 0, 1) : 0;

    /// <summary>That many seconds of printing for the part on the plate (warp the real simulation cannot cover); what is left once it is done.</summary>
    public double Advance(double seconds)
    {
        if (Phase != 2 || Current is not Recipe r) return seconds;
        double use = Math.Clamp((r.Minutes * Research.M(Stat.PrintTime) / 60 - PrintT) * 3600, 0, seconds);
        PrintT += use / 3600;
        return seconds - use;
    }

    /// <summary>The queue as runs of the same part, for the screens: 39 racks in a row are one entry (12-24: only the first pieces were shown).</summary>
    public List<(Item item, int n, int last)> Runs()
    {
        var l = new List<(Item item, int n, int last)>();
        for (int i = 0; i < Queue.Count; i++)
            if (l.Count > 0 && l[^1].item == Queue[i]) l[^1] = (Queue[i], l[^1].n + 1, i);
            else l.Add((Queue[i], 1, i));
        return l;
    }
    public override bool Running => Phase == 2;
    public override bool Staffed(BaseWorld.Site s) => s.Complete;
    public override double2 Post(int role) => role == 0 ? new double2(-4.0, 3.2) : new double2(PrinterLayout.Console.X + 1.6, PrinterLayout.Console.Y - 0.7);

    public override (string name, double2 spot, double2 face)[] Panels => PanelList;
    private static readonly (string, double2, double2)[] PanelList =
    {
        ("the printer's console", A(PrinterLayout.Console, 0, -0.75), PrinterLayout.Console),
        ("the crucible's panel", A(PrinterLayout.Crucible, 0, 1.05), PrinterLayout.Crucible),
        ("the feedstock hopper's gauge", A(PrinterLayout.Hopper, 0, -1.05), PrinterLayout.Hopper),
    };

    public Printer On(string body) { Body = body; return this; }

    /// <summary>What lies in the crucible and is not of this recipe goes back to the stockpiles, and from a rack with no room left too (434: a load of before, with aluminium in it for what now takes copper).</summary>
    public void Clear(Recipe r, double3 near)
    {
        foreach (int k in new[] { LoadStation, StoreStation })
        {
            if (Incoming[k].Count > 0 || k == StoreStation && Room(k) > 1) continue;
            for (int i = Held[k].Count - 1; i >= 0; i--)
            {
                Item it = Held[k][i];
                if (r.In.Any(x => x.item == it) || Reserved[k] > 0) continue;
                TakeAt(k, i);
                if (BaseWorld.Spawn(it, 1, near) == 0) BaseWorld.ToStore(it, 1);
            }
        }
    }

    private int Need(Item it) => Current is Recipe r ? r.In.Where(x => x.item == it).Sum(x => x.n) : 0;
    private int LoadStation => Current is { Sinter: true } ? Hopper : Crucible;
    private int StoreStation => Current is { Sinter: true } ? Pallet : Rack;

    /// <summary>The rack / pallet: the order's next missing input (counting what is loaded, on the rack and on its way). The crucible / hopper: an input
    /// still to be loaded that is on the rack.</summary>
    public override Item WantAt(int k)
    {
        if (Current is not Recipe r || Phase != 0) return Item.None;
        foreach (var (it, n) in r.In)
        {
            int loaded = Count(LoadStation, it) + Incoming[LoadStation].Count(x => x == it);
            if (k == StoreStation)
            {
                int have = loaded + Count(StoreStation, it) + Incoming[StoreStation].Count(x => x == it);
                if (have < n && Room(k) > 0) return it;
            }
            else if (k == LoadStation)
            {
                if (loaded < n && Count(StoreStation, it) - Reserved[StoreStation] > 0) return it;
            }
        }
        return Item.None;
    }

    public override int SourceOf(int k) => k == Crucible ? Rack : k == Hopper ? Pallet : -1;

    public bool Loaded => Current is Recipe r && r.In.All(x => Count(LoadStation, x.item) >= x.n);
}

/// <summary>The crews' bookkeeping across the machines.</summary>
internal static class Crews
{
    private static readonly HashSet<string> _names = new();
    private static int _frame = -1;

    public static IEnumerable<(BaseWorld.Site s, Works w)> All()
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
            if (!s.Demolish && MiningWorld.WorksOf(s) is Works w) yield return (s, w);
    }

    public static bool IsCrew(Optimus.Bot b)
    {
        int f = Environment.TickCount;
        if (f != _frame) { _frame = f; _names.Clear(); foreach (var (_, w) in All()) foreach (string n in w.Crew) _names.Add(n); }
        return _names.Contains(b.Name);
    }

    public static void Forget() => _frame = -1;

    public static (BaseWorld.Site s, Works w, int role)? Of(Optimus.Bot b)
    {
        foreach (var (s, w) in All()) { int i = w.Crew.IndexOf(b.Name); if (i >= 0) return (s, w, i); }
        return null;
    }

    public static string Role(int i) => i == 0 ? "OPERATOR 1 (logistics)" : "OPERATOR 2 (control)";
}
