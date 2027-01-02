using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KittenJeb.Core.Crafts;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Econ;

/// <summary>One booster or one ship, by its name (user 12-25: "quiero elegir qué vehículos lanzar, por ejemplo S42 y booster B32 si ya han sido lanzados").</summary>
internal sealed class Craft
{
    public string Name { get; set; } = "";
    /// <summary>None: a booster.</summary>
    public Fleet.Upper Kind { get; set; }
    public int Flights { get; set; }
    public int Caught { get; set; }
    /// <summary>hangar, pad (stacked), flight, arms (caught, not yet taken in), ground (on a stand, or the ground crew has it), lost.</summary>
    public string State { get; set; } = "hangar";
    /// <summary>The vehicle it is in now, "" in the hangar.</summary>
    public string Vehicle { get; set; } = "";
    /// <summary>What its re-entries have left on it, 0..1 (WearBook); null: never written, a game from before 317.</summary>
    public double? Wear { get; set; }
    /// <summary>A booster: what the ships' engines have left on its dome, as KittenPlasma writes it (ScorchText); "" nothing.</summary>
    public string Marks { get; set; } = "";
    /// <summary>The saved build it was made from, "" not known.</summary>
    public string Build { get; set; } = "";
    /// <summary>A ship V3 Cargo: the payload in its bay (PayloadBook), "" none.</summary>
    public string Payload { get; set; } = "";
    /// <summary>A ship V3 with the refuelling port (RefuelPort).</summary>
    public bool Port { get; set; }
    /// <summary>A ship V3 Cargo with the Mars landing legs (MarsLegs).</summary>
    public bool Legs { get; set; }
    /// <summary>Its hull's kind, for whoever only cares about its engines and its size.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Hull => (int)Fleet.HullOf(Kind);
    /// <summary>Serial numbers of its Raptors, in the order they went in; empty: not known (made before the Starfactory).</summary>
    public List<int> Engines { get; set; } = new();
    /// <summary>Places of its engines that are out (Starfactory.EngineBook).</summary>
    public List<int> Out { get; set; } = new();
    /// <summary>Places that have no engine: not mounted yet, or taken out for a cryo test (Starfactory.EngineBook).</summary>
    public List<int> Gone { get; set; } = new();
    /// <summary>It has passed its cryo test; every engine that is in it now has passed a static fire.</summary>
    public bool Cryo { get; set; }
    public bool Fired { get; set; }
    /// <summary>What the checks before a launch found and nobody has mended (Poll.Flaws), and before which flight they were last made.</summary>
    public List<Poll.Flaw> Flaws { get; set; } = new();
    public int CheckedFor { get; set; } = -1;
    public List<Money.Line> Story { get; set; } = new();
    public bool Booster => Kind == Fleet.Upper.None;
    public bool Flown => Flights > 0;
}

internal static partial class Fleet
{
    private static readonly object Gate = new();          // a split is told from the vehicles' own update
    public static List<Craft> Crafts => Money.S.Crafts;

    public static Craft? Named(string name) => name.Length == 0 ? null : Crafts.FirstOrDefault(c => c.Name == name);
    public static List<Craft> In(string vehicle) => vehicle.Length == 0 ? new() : Crafts.Where(c => c.Vehicle == vehicle).ToList();

    public static void Tell(Craft c, string what)
    {
        c.Story.Add(new Money.Line { T = Money.Now, What = what });
        if (c.Story.Count > 30) c.Story.RemoveAt(0);
        Log.Info($"fleet: {c.Name} {what}");
    }

    // ------------------------------------------------------------------ names
    private static bool Taken(string name) => Named(name) != null || Starfactory.PlantOps.Named(name) || Universe.CurrentSystem?.All.TryGet(name, out Astronomical _) == true;

    public static string NextBooster(int skip = 0)
    {
        int n = Math.Max(1, Money.S.NextBooster);
        for (int i = 0; i < 9999; i++, n++) if (!Taken("B" + n) && skip-- <= 0) return "B" + n;
        return "B" + n;
    }

    public static string NextShip(int skip = 0)
    {
        int n = ShipNumber.NextFree(Config.Current.Starship.NextShipNumber, Taken);
        for (; skip > 0; skip--) n = ShipNumber.NextFree(n + 1, Taken);
        return ShipNumber.Name(n);
    }

    internal static Craft Build(Upper kind, string name)
    {
        var c = new Craft { Name = name, Kind = kind };
        Crafts.Add(c);
        if (kind == Upper.None) { if (name.Length > 1 && int.TryParse(name.AsSpan(1), out int n) && name[0] == 'B' && n >= Money.S.NextBooster) Money.S.NextBooster = n + 1; }
        return c;
    }

    /// <summary>A game from the day before (312) had only two counts.</summary>
    internal static void FromCounts()
    {
        for (; Money.S.Boosters > 0; Money.S.Boosters--) { Craft c = Build(Upper.None, NextBooster()); c.Flights = 1; }
        for (; Money.S.Ships > 0; Money.S.Ships--)
        {
            int n = ShipNumber.NextFree(Config.Current.Starship.NextShipNumber, Taken);
            Craft c = Build(Upper.Ship, ShipNumber.Name(n));
            c.Flights = 1;
        }
    }

    // ------------------------------------------------------------------ what is where
    public sealed record Seen(string Id, Census C, string State);
    private static readonly Dictionary<Craft, int> Missing = new();
    private static readonly Dictionary<string, int> Aloft = new();

    /// <summary>The books put in step with the world: a craft follows the vehicle it is in (docked, undocked, renamed); what is ours and in no book is
    /// written down; what is nowhere any more for three looks running is lost.</summary>
    internal static void Sync(List<Seen> world)
    {
        lock (Gate)
        {
            var by = new Dictionary<string, Seen>();
            foreach (Seen s in world) by[s.Id] = s;
            int Room(Seen s, Upper k) => s.C.Of(k) - Crafts.Count(c => c.Vehicle == s.Id && c.Kind == k);
            foreach (Craft c in Crafts.ToList())
            {
                if (c.Vehicle.Length == 0) continue;
                if (by.TryGetValue(c.Vehicle, out Seen? at) && Room(at, c.Kind) >= 0) { Missing.Remove(c); if (RefuelPort.Takes(c.Kind) && at.C.Uppers == 1 && at.C.Port && !c.Port) c.Port = true; if (MarsBase.MarsLegs.Takes(c.Kind) && at.C.Uppers == 1 && at.C.Legs && !c.Legs) c.Legs = true; continue; }
                // in another one: docked to it, or let go from it
                Seen? now = by.GetValueOrDefault(c.Name) is { } own && Room(own, c.Kind) > 0 ? own : world.FirstOrDefault(s => Room(s, c.Kind) > 0 && s.Id.StartsWith(c.Vehicle + "_", StringComparison.Ordinal))
                            ?? world.FirstOrDefault(s => Room(s, c.Kind) > 0);
                if (now != null) { Log.Info($"fleet: {c.Name} is in '{now.Id}' now (was in '{c.Vehicle}')"); c.Vehicle = now.Id; Missing.Remove(c); continue; }
                int n = Missing[c] = Missing.GetValueOrDefault(c) + 1;
                if (n < 3) continue;
                Missing.Remove(c);
                c.Vehicle = "";
                if (c.State == "pad") { c.State = "hangar"; continue; }
                if (c.State == "lost") continue;          // told already: it went into the sea
                c.State = "lost";
                Tell(c, "was lost");
                Money.Say($"{c.Name} was lost.", false);
            }
            // launched by hand, without our countdown: five looks running in the air, off its pad
            foreach (Seen s in world)
            {
                if (s.State != "flight" || !Crafts.Any(c => c.Vehicle == s.Id && c.State == "pad")) { Aloft.Remove(s.Id); continue; }
                if ((Aloft[s.Id] = Aloft.GetValueOrDefault(s.Id) + 1) < 5) continue;
                Aloft.Remove(s.Id);
                Liftoff(s.Id);
            }
            foreach (Seen s in world)
                foreach (Upper k in new[] { Upper.None, Upper.Ship, Upper.Hls, Upper.Cargo, Upper.Depot, Upper.Bay })
                    for (int r = Room(s, k); r > 0; r--) Adopt(s, k);
        }
    }

    /// <summary>One of ours nobody had written down: from a saved game of before, or launched from KSA's own editor.</summary>
    private static void Adopt(Seen s, Upper k)
    {
        Craft? c = Named(s.Id) is { Vehicle.Length: 0 } known && known.Kind == k ? known : null;
        if (c == null)
        {
            string name = k == Upper.None ? NextBooster() : Named(s.Id) == null && s.Id.Length <= 20 && !s.Id.Contains('_') ? s.Id : NextShip();
            c = Build(k, name);
            if (s.State != "pad") { c.Flights = 1; if (s.State == "arms") c.Caught = 1; }
        }
        c.Vehicle = s.Id;
        c.State = s.State;
        if (RefuelPort.Takes(k) && s.C.Uppers == 1 && s.C.Port) c.Port = true;
        if (MarsBase.MarsLegs.Takes(k) && s.C.Uppers == 1 && s.C.Legs) c.Legs = true;
        Log.Info($"fleet: '{s.Id}' has {c.Name} ({(k == Upper.None ? "booster" : NameOf(k))}, {s.State})");
    }

    // ------------------------------------------------------------------ as the flight goes
    public static void Liftoff(string vehicle)
    {
        lock (Gate)
        {
            Money.S.Launches++;
            foreach (Craft c in In(vehicle))
            {
                c.Flights++;
                c.State = "flight";
                string with = string.Join(", ", In(vehicle).Where(x => x != c).Select(x => x.Name));
                Tell(c, $"flight {c.Flights}" + (with.Length > 0 ? $", with {with}" : ""));
            }
        }
    }

    /// <summary>The name the piece about to leave takes, null: KSA's own ("S42_2"). piece: what goes; whole: what it leaves.</summary>
    internal static string? NameOfPiece(string whole, Census all, Census piece)
    {
        lock (Gate)
        {
            List<Craft> l = In(whole);
            Craft? c = null;
            if (piece.Boosters == 1 && piece.Uppers == 0) c = l.FirstOrDefault(x => x.Booster);
            else if (piece.Uppers == 1 && piece.Boosters == 0 && all.Uppers > 1)
            {
                var may = l.Where(x => !x.Booster && x.Kind == piece.Top && x.Name != whole).ToList();
                if (may.Count == 1) c = may[0];
            }
            return c != null && c.Name != whole && Universe.CurrentSystem?.All.TryGet(c.Name, out Astronomical _) != true ? c.Name : null;
        }
    }

    /// <summary>A vehicle came apart in two: who went with whom.</summary>
    internal static void OnSplit(string left, Census a, string gone, Census b)
    {
        lock (Gate)
        {
            foreach (Upper k in new[] { Upper.None, Upper.Ship, Upper.Hls, Upper.Cargo, Upper.Depot, Upper.Bay })
            {
                int n = b.Of(k);
                if (n == 0) continue;
                foreach (Craft c in In(left).Where(c => c.Kind == k).OrderBy(c => c.Name == gone ? 0 : c.Name == left ? 2 : 1).Take(n).ToList())
                    if (a.Of(k) == 0 || In(left).Count(x => x.Kind == k) > a.Of(k)) c.Vehicle = gone;
            }
        }
    }

    public static void Caught(string vehicle, bool booster)
    {
        lock (Gate)
        {
            if (booster) Money.S.BoostersCaught++; else Money.S.ShipsCaught++;
            foreach (Craft c in In(vehicle)) { c.Caught++; c.State = "arms"; Tell(c, "caught by the tower"); }
        }
    }

    /// <summary>NO GO for the catch: down on the sea, nothing hit. It never flies again.</summary>
    public static void Splashed(string vehicle)
    {
        lock (Gate)
        {
            var l = In(vehicle);
            foreach (Craft c in l) { c.State = "lost"; Tell(c, "came down on the sea, as if the arms were there"); }
            if (l.Count > 0) Money.Say($"{string.Join(" + ", l.Select(c => c.Name))} is in the sea. The tower is whole.");
        }
    }

    // ------------------------------------------------------------------ back to the hangar
    /// <summary>What a vehicle gives back besides its hardware: the satellites still aboard; and never flown, its propellant and its load.</summary>
    public static double Refund(string vehicle, Census m)
    {
        double usd = m.Sats * Sat;
        bool stack = m.Boosters > 0 && m.Uppers > 0;
        if (stack && Money.S.Ground?.Dry.Contains(vehicle) != true) usd += Propellant;
        if (stack && m.Cargo > 0 && Money.S.Loads.TryGetValue(LoadKey(vehicle), out Cargo.Load? l)) usd += Cargo.Price(l);
        usd += Payload.PayloadBook.Aboard(vehicle);
        return usd;
    }

    /// <summary>All it is made of into the hangar. The money is the caller's (Refund).</summary>
    public static List<Craft> TakeIn(string vehicle)
    {
        lock (Gate)
        {
            var l = In(vehicle);
            foreach (Craft c in l) { bool was = c.State != "pad"; c.State = "hangar"; c.Vehicle = ""; c.Payload = ""; if (was) Tell(c, "back in the hangar"); }
            return l;
        }
    }

    /// <summary>KSA's Recover, or our own button, on something of ours standing on the Earth.</summary>
    public static void Recovered(Vehicle v)
    {
        try
        {
            if (v.Orbit?.Parent is not Celestial { Id: "Earth" } || Crafts.All(c => c.Vehicle != v.Id)) return;
            double back = Refund(v.Id, CountOf(v));
            var l = TakeIn(v.Id);
            if (back > 0) Money.Gain(back, $"'{v.Id}' taken in", false);
            Money.Say($"{string.Join(" and ", l.Select(c => c.Name))} back in the hangar.");
        }
        catch (Exception ex) { Log.Debug($"fleet: {ex.Message}"); }
    }

    /// <summary>Whose load a cargo ship carries: by its own name, whatever vehicle it is in now.</summary>
    public static string LoadKey(string ship) =>
        In(ship).FirstOrDefault(c => (c.Kind == Upper.Cargo || c.Kind == Upper.Bay) && Money.S.Loads.ContainsKey(c.Name))?.Name ?? ship;

    /// <summary>The load a cargo ship leaves with: under her own name, and her vehicle's if that is another ("S46_2" while an old "S46" is about: the load of the flight before was found first).</summary>
    public static void SetLoad(string name, string vehicle, Cargo.Load load)
    {
        if (name.Length > 0) Money.S.Loads[name] = load;
        if (vehicle.Length > 0 && vehicle != name) Money.S.Loads[vehicle] = load.Copy();
    }

    /// <summary>No load written down for this vehicle: the one chosen now is hers from here on. False: she has one.</summary>
    public static bool Adopt(string vehicle)
    {
        if (Money.S.Loads.ContainsKey(LoadKey(vehicle))) return false;
        SetLoad(In(vehicle).FirstOrDefault(c => c.Kind is Upper.Cargo or Upper.Bay)?.Name ?? vehicle, vehicle, Cargo.Plan.Copy());
        return true;
    }

    /// <summary>A crate comes out under its vehicle's name of now ("S46_2" once its booster has kept "S46"): the load written under that name too, so the crate
    /// still knows what it holds with its ship gone or called something else.</summary>
    public static void KeepLoad(string vehicle)
    {
        string key = LoadKey(vehicle);
        if (key != vehicle && Money.S.Loads.TryGetValue(key, out Cargo.Load? l)) Money.S.Loads[vehicle] = l.Copy();
    }

    // ------------------------------------------------------------------ choosing
    /// <summary>Those that can fly from a pad: in the hangar, or standing on a pad that is cleared first. bare: those without engines too, to be rolled out.</summary>
    public static List<Craft> Ready(Upper kind, bool clear, bool bare = false) =>
        Crafts.Where(c => c.Kind == kind && (bare || c.Gone is not { Count: > 0 }) && (c.State == "hangar" || clear && (c.State is "pad" or "arms"))).OrderByDescending(c => c.Flights).ThenBy(c => c.Name.Length).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();

    public sealed class Bill
    {
        public readonly List<(string what, double usd)> Lines = new();
        public double Usd;
        public void Add(string what, double usd) { Lines.Add((what, usd)); Usd += usd; }
    }

    /// <summary>The bill of one pad: a craft that has flown costs nothing but its propellant (user: "si ya han sido lanzados 500k y ya").</summary>
    public static Bill Quote(Made m, Craft? booster, Craft? ship, string newBooster, string newShip, double load, string what = "Load")
    {
        var b = new Bill();
        string Old(Craft c) => $"{c.Name}, {(c.Flights == 0 ? "never flown" : c.Flights == 1 ? "1 flight" : $"{c.Flights} flights")}";
        if (m.Upper != Upper.None) b.Add(ship != null ? Old(ship) : $"New {NameOf(m.Upper)} {newShip}", ship != null ? 0 : PriceOf(m.Upper));
        if (m.Booster) b.Add(booster != null ? Old(booster) : $"New booster {newBooster}", booster != null ? 0 : Booster);
        if (m.Sats > 0) b.Add($"{m.Sats} satellites", m.Sats * Sat);
        if (load > 0) b.Add(what, load);
        b.Add("Propellant", Propellant);
        return b;
    }

    // ------------------------------------------------------------------ the world as it is, every two seconds
    private static double _syncAt;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, System.Runtime.CompilerServices.StrongBox<(int parts, Census c)>> Counted = new();

    /// <summary>What it holds, counted again only when its parts change.</summary>
    public static Census CountCached(Vehicle v)
    {
        var box = Counted.GetValue(v, _ => new System.Runtime.CompilerServices.StrongBox<(int, Census)>((-1, default)));
        int n = v.Parts.Count;
        if (box.Value.parts != n) box.Value = (n, CountOf(v));
        return box.Value.c;
    }

    public static void Tick(double wall, bool busy)
    {
        if (busy) { _syncAt = wall + 4; return; }             // a setup writes its own
        if (wall < _syncAt) return;
        bool first = _syncAt == 0;
        _syncAt = wall + 2;
        if (first || Universe.CurrentSystem == null) { _syncAt = wall + 6; return; }           // a game being loaded: its vehicles first
        var l = new List<Seen>();
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v.IsDisposed || v is KittenEva || v.Id.StartsWith(Constellation.Prefix, StringComparison.Ordinal)) continue;
            Census c = CountCached(v);
            if (!c.Any) continue;
            bool pad = StarbasePad.PadOf(v) >= 0;
            string state = GroundCrew.GroundHold.Is(v) ? "ground" : c.Boosters > 0 && c.Uppers > 0 && v.Parts.Count > 0 && pad && KsaBridge.OnGround(v) ? "pad"
                         : pad && v.GetSurfaceSpeed() < 0.5 ? "arms" : "flight";
            l.Add(new Seen(v.Id, c, state));
        }
        Sync(l);
    }

    internal static void Forget() { Missing.Clear(); Aloft.Clear(); _syncAt = 0; WearBook.Forget(); }
}
