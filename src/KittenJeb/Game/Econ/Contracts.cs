using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Game.Base;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using Sample = KittenJeb.Game.Sci.Sample;
using KSA;

namespace KittenJeb.Game.Econ;

/// <summary>One contract, as it is saved. What it says and how each step is judged comes from its kind (Contracts.Steps).</summary>
internal sealed class Contract
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public string State { get; set; } = "offer";       // offer, active, done, failed
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Radius { get; set; }
    public string Place { get; set; } = "";
    public string What { get; set; } = "";
    public int N { get; set; }
    public double Reward { get; set; }
    public double Advance { get; set; }
    public double Days { get; set; }                   // 0: no limit
    public double OfferUntil { get; set; }
    public double TakenAt { get; set; }
    public double Deadline { get; set; }               // 0: none
    public double EndedAt { get; set; }
    public int Step { get; set; }
    public bool Tracked { get; set; }
    /// <summary>The counters when it was taken (and "sent": when its step began).</summary>
    public Dictionary<string, double> Was { get; set; } = new();
}

/// <summary>
/// NASA's and other clients' contracts (user 12-25: "los contratos te dirían ve a esta zona y haz x cosa ... dentro tendrás los pasos y pistas que seguir"): two
/// programmes that lead from the first Starlink launch to a reactor on the Moon, and a board of offers that changes with the days. Each is a list of
/// steps judged from the game itself, one after another, with a hint for each.
/// </summary>
internal static class Contracts
{
    public const int MaxTaken = 3, BoardSize = 6, MaxRides = 3;
    /// <summary>A rideshare mission: beside the board and not counted among the three.</summary>
    public const string Ride = "b_ride";
    /// <summary>A big satellite's, the same way.</summary>
    public const string Big = "b_big";
    public const int MaxBig = 2;
    public static bool Beside(Contract c) => c.Kind is Ride or Big;
    public static bool Counts(Contract c) => !Programme(c) && !Beside(c);

    /// <summary>What the contracts look at (Read), apart so that a bench can make its own.</summary>
    public sealed class World
    {
        public double Now;
        public int Sats, Launches, Boosters, Ships, Tests, Sent;
        public Dictionary<string, int> Shells = new();
        public double Points, O2Kg, DepotKg, NetW;
        public bool Depot, HlsAtMoon, HlsDown, CargoDown, Kit, StationLive;
        public int Linked, RobotsOut, CrewIn;
        public List<double3> Kittens = new(), Landed = new();      // on the Moon, CCF
        public List<Sample> Samples = new();
        public Dictionary<string, int> Built = new();
        public double SiteLat, SiteLon;
        public Func<Item, int> Stock = _ => 0;
        /// <summary>Of a rideshare mission: it is in a bay; how many of its satellites are out.</summary>
        public Func<string, bool> RideIn = _ => false;
        public Func<string, int> RideOut = _ => 0;
        /// <summary>Somebody has asked for it: its contract is taken with it.</summary>
        public Func<string, bool> RideAsked = _ => false;
        public Func<double, double, double3> At = (la, lo) => default;
        public int B(string id) => Built.GetValueOrDefault(id);
    }

    public sealed record Step(string Text, string Hint, Func<World, Contract, (double have, double need)> Done, string Act = "", bool Mark = false);
    public sealed record Kind(string Id, string Client, string Title, string Brief, Step[] Steps);

    // ------------------------------------------------------------------ helpers of the steps
    private static (double, double) Yes(bool b) => (b ? 1 : 0, 1);
    private static double Since(Contract c, string k, double now) => now - c.Was.GetValueOrDefault(k, now);
    private static bool Near(World w, Contract c, IEnumerable<double3> who, double m)
    {
        double3 at = w.At(c.Lat, c.Lon);
        return who.Any(p => (p - at).Length() < m);
    }
    private static int Taken(World w, Contract c, double m, Func<Sample, bool>? ok = null)
    {
        double3 at = w.At(c.Lat, c.Lon);
        return w.Samples.Count(s => s.TakenAt >= c.TakenAt && s.Body == "Luna" && (s.At - at).Length() < m && (ok == null || ok(s)));
    }

    private const string SendHint = "Three places send them: the central station (a kitten beside it: SEND THE RESULTS TO NASA), a habitat's computer (SCIENCE page) or the colony screen of a science module. The HLS cabin's SCIENCE screen too.";

    // ------------------------------------------------------------------ the programmes: always there, no deadline, one after another
    public static readonly string[] Orbit = { "p_first", "p_home", "p_net100", "p_net500" }, Moon = { "p_boots", "p_station", "p_cargo", "p_power", "p_house", "p_industry", "p_nuclear" };

    private static readonly Dictionary<string, double> ProgrammePay = new()
    {
        ["p_first"] = 150e6, ["p_home"] = 120e6, ["p_net100"] = 200e6, ["p_net500"] = 600e6,
        ["p_boots"] = 350e6, ["p_station"] = 100e6, ["p_cargo"] = 150e6, ["p_power"] = 150e6, ["p_house"] = 250e6, ["p_industry"] = 400e6, ["p_nuclear"] = 900e6,
    };

    /// <summary>What a contract says and asks, from its numbers.</summary>
    public static Kind Of(Contract c)
    {
        string n = c.N.ToString();
        switch (c.Kind)
        {
            // ---------------------------------------------------------- the company
            case "p_first": return new(c.Kind, "The company", "First light",
                "No satellites, no income. Put the first Starlink V3 in service: each one is a petabyte of connection and pays every day.", new Step[]
                {
                    new("Launch a Starship with Starlink", "MISSIONS: choose Starship + Starlink V3 on a pad and how many go aboard, then Set up. AUTO LAUNCH is in the STARSHIP tab.", (w, k) => (w.Launches, 1)),
                    new("Have 20 satellites in service", "Release them from the ship, then the STARLINK tab: give the group its shell. They count once they are open and on the shell.", (w, k) => (w.Sats, 20)),
                });
            case "p_home": return new(c.Kind, "The company", "Home again",
                "A new booster costs 100 M and a new ship as much. Caught by the tower, they fly again for the price of the propellant.", new Step[]
                {
                    new("Catch a booster with the tower", "Leave booster recovery on (it is by default): after hot staging it comes back by itself. Keep the tower's arms free.", (w, k) => (w.Boosters, 1)),
                    new("Catch a ship with the tower", "From orbit: LAND tab, the tower as target. It waits for the right orbit and flies the re-entry. Clear the pad first.", (w, k) => (w.Ships, 1)),
                });
            case "p_net100": return new(c.Kind, "The company", "A hundred up there", "A real network needs numbers.", new Step[]
                { new("Have 100 satellites in service", "Two launches of 58 do it. Send every group to a shell: the ones still climbing do not pay yet.", (w, k) => (w.Sats, 100)) });
            case "p_net500": return new(c.Kind, "The company", "Half a thousand", "50 million a day. With this the Moon pays for itself.", new Step[]
                { new("Have 500 satellites in service", "Nine launches of 58. With two pads and both vehicles caught, each costs little more than its satellites.", (w, k) => (w.Sats, 500)) });
            // ---------------------------------------------------------- NASA: the Moon
            case "p_boots": return new(c.Kind, "NASA, Artemis", "Boots on the Moon", "Take a crew down to the lunar surface with the Starship HLS.", new Step[]
                {
                    new("An HLS round the Moon", "MISSIONS: a depot in orbit and Starship HLS on a pad. Launch at its window, dock with the depot, fill up, then MOON TRIP in the STARSHIP tab.", (w, k) => Yes(w.HlsAtMoon || w.HlsDown)),
                    new("Land it", "The trip goes on to the landing by itself: answer GO at the deorbit burn. The site is in the STARSHIP tab.", (w, k) => Yes(w.HlsDown)),
                    new("A kitten on the ground", "Airlock deck, suit on, outer hatch, and down in the lift.", (w, k) => (w.Kittens.Count, 1)),
                });
            case "p_station": return new(c.Kind, "NASA, Artemis", "The first station", "Set up the science station the HLS carries and send its first results.", new Step[]
                {
                    new("Central station up, with power", "The kit is in the airlock deck's cabinets. Set the station down, point its antenna at the Earth and cable the RTG (with its fuel) or the solar panel to it.", (w, k) => Yes(w.StationLive)),
                    new("Two experiments connected", "Seismometer, magnetometer, spectrometer, heat flow: set one up (its mini game) and run a cable from it to the station.", (w, k) => (w.Linked, 2)),
                    new("Send the results to NASA", SendHint, (w, k) => (Since(k, "sent", w.Sent), 1)),
                });
            case "p_cargo": return new(c.Kind, "NASA, Artemis", "The first cargo", "Robots before people: bring the Optimus and the parts of a base.", new Step[]
                {
                    new("A cargo ship on the Moon", "MISSIONS: CARGO chooses what it carries, then 'Cargo to Malapert'. Answer GO at the deorbit burn.", (w, k) => Yes(w.CargoDown)),
                    new("The supply container open", "RTS button, UNLOAD twice. The StarAnts take each crate where you say; the supply one opens where it is put down.", (w, k) => Yes(w.Kit)),
                    new("Eight robots at work", "The Optimus crate's panel: ALL OUT.", (w, k) => (w.RobotsOut, 8)),
                });
            case "p_power": return new(c.Kind, "NASA, Artemis", "Living off the land", "Oxygen made from lunar ground: the day the base stops depending on the Earth.", new Step[]
                {
                    new("Two solar arrays and a battery", "RTS: POWER. Stake out a parts stockpile first or the parts stay in the container.", (w, k) => (Math.Min(2, w.B("solar")) + Math.Min(1, w.B("battery")), 3)),
                    new("The T1 refinery", "RTS: INDUSTRY. The robots build it and cable it to the grid.", (w, k) => (w.B("plant") + w.B("refinery_t2"), 1)),
                    new("100 kg of oxygen", "Mark a mine zone near the refinery (MINING): the excavators feed it. It needs power and a processed stockpile.", (w, k) => (w.O2Kg, 100)),
                });
            case "p_house": return new(c.Kind, "NASA, Artemis", "A house on the Moon", "Kittens living in something that is not a spaceship.", new Step[]
                {
                    new("A habitat", "RTS: HABITATION. It needs airlock, systems and interior kits: from a cargo ship or printed.", (w, k) => (w.B("habitat"), 1)),
                    new("A kitten living inside", "Walk in through the airlock: its panel runs the doors.", (w, k) => (w.CrewIn, 1)),
                    new("Two experiments run there", "Sit at the computer, SCIENCE page: RUN. Each takes a few minutes and can be repeated every ten days.", (w, k) => (Since(k, "tests", w.Tests), 2)),
                    new("Send the results to NASA", SendHint, (w, k) => (Since(k, "sent", w.Sent), 1)),
                });
            case "p_industry": return new(c.Kind, "NASA, Artemis", "Heavy industry", "Fifty tonnes of oxygen: enough to start filling ships up here.", new Step[]
                {
                    new("A T2 refinery", "Research the second tier in the labs. It melts the ground: it wants more than a megawatt to spare.", (w, k) => (w.B("refinery_t2"), 1)),
                    new("50 t of oxygen", "Bucket-wheel excavator and haul truck feed it by the hundred tonnes. Piped into spherical tanks.", (w, k) => (w.O2Kg / 1000, 50)),
                });
            case "p_nuclear": return new(c.Kind, "NASA, Artemis", "A second sun", "Twenty megawatts through the lunar night.", new Step[]
                {
                    new("A T4 power unit", "Research it, build its cradle, and bring the reactor module: a cargo ship's container holds exactly one (CARGO, 'Reactor').", (w, k) => (w.B("nuke_t4"), 1)),
                    new("Over 20 MW", "Its CONTROL ROOM: START, and follow the heat-up.", (w, k) => (w.NetW / 1e6, 20)),
                });
            // ---------------------------------------------------------- the board
            case "b_soil": return new(c.Kind, "NASA, Johnson", $"Soil from {c.Place}", $"The lab in Houston wants {n} bags of regolith from one precise spot. Not beside it: from it.", new Step[]
                {
                    new("Walk a kitten to the zone", "The marker on the screen shows it, with the distance. Take the scoop and bags in the cart.", (w, k) => Yes(Near(w, k, w.Kittens, k.Radius)), "", true),
                    new($"{n} samples of the ground", "Scoop or rake in hand, click the ground inside the ring. The gnomon beside it makes a better sample.", (w, k) => (Taken(w, k, k.Radius + 6), k.N), "", true),
                    new("In a sample box", "The box in the cart or on the ground: put the bags in.", (w, k) => (Taken(w, k, k.Radius + 6, s => s.Box >= 0 || s.Returned), k.N)),
                    new("Send the field report", SendHint, (w, k) => (Since(k, "sent", w.Sent), 1)),
                });
            case "b_core": return new(c.Kind, "JPL", $"A core from {c.Place}", "Layers nobody has disturbed for a billion years. Drive a tube there and bring it up whole.", new Step[]
                {
                    new("Walk a kitten to the zone", "The marker on the screen shows it. You need a core tube and the hammer from the cart.", (w, k) => Yes(Near(w, k, w.Kittens, k.Radius)), "", true),
                    new($"{n} core{(c.N > 1 ? "s" : "")} from the ring", "Set the tube upright and hammer it down, steady, then pull it out.", (w, k) => (Taken(w, k, k.Radius + 6, s => s.Type == SciCatalog.Rock.Core), k.N), "", true),
                    new("Send the field report", SendHint, (w, k) => (Since(k, "sent", w.Sent), 1)),
                });
            case "b_land": return new(c.Kind, "NASA, Headquarters", $"Expedition: {c.Place}", c.What, new Step[]
                {
                    new("Set the landing site", "The button below writes the place into the STARSHIP tab, so the Moon trip goes there.", (w, k) => Yes(Math.Abs(w.SiteLat - k.Lat) < 0.02 && Math.Abs(w.SiteLon - k.Lon) < 0.02), "site"),
                    new("Land within 5 km", "An HLS filled up at a depot. If the ground is too steep the landing looks for a flat spot nearby: that still counts.", (w, k) => Yes(Near(w, k, w.Landed, k.Radius)), "", true),
                    new("A kitten outside", "Airlock, hatch, lift.", (w, k) => Yes(Near(w, k, w.Kittens, k.Radius + 1500))),
                    new("One sample of the place", "Anything from the ground there: scoop, tongs, rake or core.", (w, k) => (Taken(w, k, k.Radius + 1500), 1)),
                });
            case "b_sats": return new(c.Kind, "A telecom operator", $"{n} satellites at {c.What.Split(" / ")[0]}", $"They pay for coverage on one shell: {c.What}. {n} more in service there than today.", new Step[]
                {
                    new("Launch them", "MISSIONS: Starship + Starlink V3 with that many aboard, or more.", (w, k) => (Since(k, "launches", w.Launches), 1)),
                    new($"{n} more in service there", $"STARLINK tab: choose the shell {c.What} for the group.", (w, k) => (w.Shells.GetValueOrDefault(k.What) - k.Was.GetValueOrDefault("shell"), k.N)),
                });
            case "b_catch": return new(c.Kind, "An insurance company", "Prove it comes back", "Their price depends on it: one booster and one ship, both caught by the tower, from now on.", new Step[]
                {
                    new("Catch a booster", "Booster recovery on, arms free.", (w, k) => (Since(k, "boosters", w.Boosters), 1)),
                    new("Catch a ship", "LAND tab, tower as target, and an empty pad under it.", (w, k) => (Since(k, "ships", w.Ships), 1)),
                });
            case "b_rapid": return new(c.Kind, "The US Space Force", "Rapid reuse", "Two launches and two boosters caught in three days. Show them an airline.", new Step[]
                {
                    new("Two launches", "Set up both pads at once, launch one after the other.", (w, k) => (Since(k, "launches", w.Launches), 2)),
                    new("Two boosters caught", "Each comes back to its own tower.", (w, k) => (Since(k, "boosters", w.Boosters), 2)),
                });
            case "b_supply": return new(c.Kind, "NASA, logistics", $"{n} x {ItemName(c.What)}", "Made on the Moon it costs a fraction of lifting it. They collect it at your stockpiles.", new Step[]
                {
                    new($"{n} in the stockpiles", "Leave the refinery or the printer making it. Parts already reserved for a building do not count until it is done.", (w, k) => (w.Stock(ItemOf(k.What)), k.N)),
                    new("Hand it over", "The button below. It leaves your stockpiles.", (w, k) => (0, 1), "hand"),
                });
            case "b_tests": return new(c.Kind, "A university", "Home economics", $"{n} experiments run in a lunar habitat, and their results.", new Step[]
                {
                    new($"Run {n} experiments", "Habitat computer, SCIENCE page, RUN. Each can be repeated every ten days.", (w, k) => (Since(k, "tests", w.Tests), k.N)),
                    new("Send the results", SendHint, (w, k) => (Since(k, "sent", w.Sent), 1)),
                });
            case "b_data": return new(c.Kind, "NASA, Goddard", "A quiet listener", $"{n} science points of good data from your station's instruments.", new Step[]
                {
                    new($"{n} points of data", "The instruments make them by themselves while the station has power and sees the Earth. More of them connected, faster.", (w, k) => (Since(k, "points", w.Points), k.N)),
                    new("Send the results", SendHint, (w, k) => (Since(k, "sent", w.Sent), 1)),
                });
            case "b_depot": return new(c.Kind, "NASA, Marshall", "Orbital petrol station", $"{n} t of propellant moved into a depot. They want the numbers of the transfer.", new Step[]
                {
                    new($"{n} t more in the depot", "MISSIONS: Starship tanker. MEET takes it to the depot, dock and transfer. One flight carries about 120 t.", (w, k) => ((w.DepotKg - k.Was.GetValueOrDefault("depot")) / 1000, k.N)),
                });
        }
        if (c.Kind == Ride && Rideshare.RideBook.Of(c.What) is { } q)
            return new(c.Kind, Rideshare.RideBook.Client(q), $"{q.Name} Mission", $"{Rideshare.RideBook.Wares(q)}, {q.Kg / 1000:0} t on a turning column. They pay {Rideshare.RideBook.UsdPerKg:#,0} $ a kilo and up, and their engines take them on to {q.Orbit}.", new Step[]
                {
                    new("Put it in a ship V3 Cargo", "The button below: choose a pad, or put it in a ship of the Gigabay with the payload lift. The ship's orbit is set by itself.", (w, k) => Yes(w.RideIn(k.What) || w.RideOut(k.What) > 0), "ride"),
                    new($"Let its {q.Count} satellites go in orbit", "RELEASE THE SATELLITES, in orbit: the doors open, a row goes out, the column turns to the next. Then bring the ship home.", (w, k) => (w.RideOut(k.What), k.N)),
                });
        if (c.Kind == Big && BigSats.BigBook.Of(c.What) is { } b)
            return new(c.Kind, b.Client, $"{b.Name} Mission", $"EXPERIMENTAL. {b.Wares}. {b.Kg / 1000:0} t in one piece, to {b.Orbit}. It comes ready in the bay.", new Step[]
                {
                    new("Put it in a ship V3 Cargo", "The button below: choose a pad, or put it in a ship of the Gigabay with the payload lift. The ship's orbit is set by itself.", (w, k) => Yes(w.RideIn(k.What) || w.RideOut(k.What) > 0), "ride"),
                    new("Let it go in orbit", "DEPLOY PAYLOAD, in orbit: the doors open and it goes out on its own. The ship backs off.", (w, k) => Yes(w.RideOut(k.What) > 0)),
                    new("Let it open", $"By itself, when the ship is {b.Geo.Reach + BigSats.BigOps.Room:0} m away: {Dur.Of(b.Geo.Open)}. Its orbit has to stay above {BigSats.BigOps.LowestPe / 1000:0} km.", (w, k) => Yes(w.RideOut(k.What) > 1)),
                });
        return new(c.Kind, "?", c.Kind, "", Array.Empty<Step>());
    }

    public static bool Known(Contract c) => c.Kind != null && Of(c).Steps.Length > 0;
    private static Item ItemOf(string s) => Enum.TryParse(s, out Item i) ? i : Item.None;
    private static string ItemName(string s) => HudKit.Short(BaseCatalog.Of(ItemOf(s)).Name);
    public static bool Programme(Contract c) => c.Kind.StartsWith("p_", StringComparison.Ordinal);

    public static IEnumerable<Contract> Active => Money.S.Contracts.Where(c => c.State == "active");
    public static IEnumerable<Contract> Offers => Money.S.Contracts.Where(c => c.State == "offer");
    public static Contract? Tracked => Money.On ? Active.FirstOrDefault(c => c.Tracked) : null;
    public static int Stars => Money.S.Rep switch { >= 30 => 5, >= 18 => 4, >= 10 => 3, >= 5 => 2, >= 2 => 1, _ => 0 };
    public static double Bonus => 1 + 0.1 * Stars;

    // ------------------------------------------------------------------ taking and leaving them
    public static bool CanTake(Contract c) => c.State == "offer" && (Beside(c) || Active.Count(Counts) < MaxTaken);

    public static bool Take(Contract c, World w)
    {
        if (!CanTake(c)) return false;
        Begin(c, w);
        if (c.Days > 0) c.Deadline = w.Now + c.Days * Money.Day;
        if (c.Advance > 0) Money.Gain(c.Advance, $"Advance: {Of(c).Title}");
        Track(c);
        Log.Info($"contract taken: {c.Id} {c.Kind} '{Of(c).Title}' {c.Lat:0.000},{c.Lon:0.000}");
        return true;
    }

    private static void Begin(Contract c, World w)
    {
        c.State = "active"; c.TakenAt = w.Now; c.Step = 0;
        c.Was = new() { ["launches"] = w.Launches, ["boosters"] = w.Boosters, ["ships"] = w.Ships, ["tests"] = w.Tests, ["sent"] = w.Sent, ["points"] = w.Points,
                        ["depot"] = w.DepotKg, ["shell"] = w.Shells.GetValueOrDefault(c.What) };
    }

    public static void Track(Contract? c)
    {
        foreach (Contract x in Money.S.Contracts) x.Tracked = ReferenceEquals(x, c);
    }

    public static void Drop(Contract c)
    {
        if (c.State != "active" || Programme(c)) return;
        End(c, false, "Contract given up");
    }

    private static void End(Contract c, bool done, string why = "")
    {
        SiteBack(c);
        Kind k = Of(c);
        c.State = done ? "done" : "failed";
        c.EndedAt = Money.Now;
        bool tracked = c.Tracked;
        c.Tracked = false;
        if (done)
        {
            Money.S.Rep += Programme(c) ? 2 : 1;
            Money.Gain(c.Reward - c.Advance, $"Contract: {k.Title}");
            Money.Say($"CONTRACT DONE: {k.Title}  +{Money.Str(c.Reward - c.Advance)}");
            if (Programme(c)) Money.S.Programme.Add(c.Kind);
        }
        else
        {
            Money.S.Rep = Math.Max(0, Money.S.Rep - 1);
            Money.Fine(c.Advance, $"Advance returned: {k.Title}");
            Money.Say($"{why}: {k.Title}", false);
        }
        // the ended ones stay a while in the list, the newest dozen
        foreach (Contract old in Money.S.Contracts.Where(x => x.State is "done" or "failed").OrderByDescending(x => x.EndedAt).Skip(12).ToList()) Money.S.Contracts.Remove(old);
        if (tracked) Track(Active.OrderBy(a => Programme(a) ? 1 : 0).FirstOrDefault());
    }

    /// <summary>The button of a step: the landing site written down, the goods handed over.</summary>
    /// <summary>The expedition over: the HLS's landing site is again what it was, unless the player has changed it since.</summary>
    private static void SiteBack(Contract c)
    {
        var sc = Config.Current.Starship;
        if (!c.Was.TryGetValue("siteLat", out double la) || !c.Was.TryGetValue("siteLon", out double lo) || Math.Abs(sc.HlsSiteLat - c.Lat) > 1e-6 || Math.Abs(sc.HlsSiteLon - c.Lon) > 1e-6) return;
        sc.HlsSiteLat = la; sc.HlsSiteLon = lo;
        Config.Save();
        Log.Info(FormattableString.Invariant($"contract {c.Id}: landing site back to {la:0.000} {lo:0.000}"));
    }

    public static string Act(Contract c)
    {
        Step? s = StepOf(c);
        if (s == null || s.Act.Length == 0) return "";
        if (s.Act == "site")
        {
            if (!c.Was.ContainsKey("siteLat")) { c.Was["siteLat"] = Config.Current.Starship.HlsSiteLat; c.Was["siteLon"] = Config.Current.Starship.HlsSiteLon; }
            Config.Current.Starship.HlsSiteLat = c.Lat; Config.Current.Starship.HlsSiteLon = c.Lon;
            Config.Save();
            return "Landing site set";
        }
        if (s.Act == "ride") { MissionMenu.OpenRide(c.What); return ""; }
        Item it = ItemOf(c.What);
        if (it == Item.None || !BaseWorld.Take(it, c.N)) return "Not enough free in the stockpiles: some is reserved, or still in the container";
        Log.Info($"contract {c.Id}: {c.N} {it} handed over");
        End(c, true);
        return "Handed over";
    }

    public static Step? StepOf(Contract c) { var st = Of(c).Steps; return c.State == "active" && c.Step < st.Length ? st[c.Step] : null; }

    // ------------------------------------------------------------------ as the game goes
    /// <summary>The steps judged in order, a done one stays done; the deadlines; the programmes' next; the board.</summary>
    public static void Judge(World w, Random rnd)
    {
        if (!Money.On) return;
        foreach (string[] line in new[] { Orbit, Moon })
        {
            string? next = line.FirstOrDefault(k => !Money.S.Programme.Contains(k));
            if (next == null || Money.S.Contracts.Any(c => c.Kind == next && c.State == "active")) continue;
            var p = new Contract { Id = Money.S.NextContract++, Kind = next, Reward = ProgrammePay[next] };
            Money.S.Contracts.Add(p);
            Begin(p, w);
            if (!Active.Any(c => c.Tracked)) p.Tracked = true;
        }
        foreach (Contract c in Offers.Where(c => Beside(c) && w.RideAsked(c.What)).ToList()) Take(c, w);          // chosen for a ship: taken
        foreach (Contract c in Active.ToList())
        {
            Step[] st = Of(c).Steps;
            while (c.Step < st.Length)
            {
                var (have, need) = st[c.Step].Done(w, c);
                if (!(have >= need - 1e-9)) break;
                if (st[c.Step].Text.StartsWith("In a sample box", StringComparison.Ordinal) || c.Kind == "b_core" && c.Step == 1) Findings.Add("Field report", 0.25e6);
                c.Step++;
                c.Was["sent"] = w.Sent;
                if (c.Step < st.Length) Money.Say($"{Of(c).Title}: {st[c.Step - 1].Text} - done");
            }
            if (c.Step >= st.Length) End(c, true);
            else if (c.Deadline > 0 && w.Now > c.Deadline) End(c, false, "Out of time");
        }
        Money.S.Contracts.RemoveAll(c => c.State == "offer" && c.OfferUntil < w.Now);
        int guard = 0;
        while (Offers.Count(c => !Beside(c)) < BoardSize && w.Now >= Money.S.BoardAt && guard++ < 12)
            if (Offer(w, rnd) is Contract o) Money.S.Contracts.Add(o);
        if (Offers.Count(c => !Beside(c)) >= BoardSize || guard > 0) Money.S.BoardAt = w.Now + 0.25 * Money.Day;
        BigOffers(w, rnd);
        // the rideshare missions: two to begin with, then another from time to time while there are fewer than three
        while (w.Now >= Money.S.RideAt && Money.S.Contracts.Count(c => c.Kind == Ride && c.State is "offer" or "active" && c.Kind == Ride) < MaxRides)
        {
            Contract o = RideOffer(w, rnd);
            Money.S.Contracts.Add(o);
            if (Rideshare.RideBook.S.Next == 2) continue;
            Money.S.RideAt = w.Now + (0.5 + rnd.NextDouble()) * Money.Day;
            if (Rideshare.RideBook.S.Next > 3) Money.Say($"New on the board: {o.What}, {Money.Str(o.Reward)}.");
        }
    }

    /// <summary>The big satellites: the first one at once, then another every few days while there are fewer than two.</summary>
    private static void BigOffers(World w, Random rnd)
    {
        var s = BigSats.BigBook.S;
        if (w.Now < s.At || Money.S.Contracts.Count(c => c.Kind == Big && (c.State == "offer" || c.State == "active")) >= MaxBig || BigSats.BigBook.Next() is not { } m) return;
        double usd = Math.Round(m.Usd * Bonus / 1e6) * 1e6;
        s.Made[BigSats.BigBook.Word(m.K)] = m.S;
        s.At = w.Now + (1.5 + 2 * rnd.NextDouble()) * Money.Day;
        Money.S.Contracts.Add(new Contract { Id = Money.S.NextContract++, Kind = Big, What = m.Name, N = 1, Place = m.Orbit, Reward = usd, Advance = Math.Round(usd * 0.2 / 1e6) * 1e6, Days = 90, OfferUntil = w.Now + (10 + 8 * rnd.NextDouble()) * Money.Day });
        Money.Say($"New on the board: {m.Name}, {Money.Str(usd)}.");
    }

    private static Contract RideOffer(World w, Random rnd)
    {
        var s = Rideshare.RideBook.S;
        while (Rideshare.RideBook.FlownOf(s.Next) != null) s.Next++;
        var r = Rideshare.RideBook.Of(s.Next++);
        double usd = Math.Round(r.Usd * Bonus / 1e5) * 1e5;
        return new Contract { Id = Money.S.NextContract++, Kind = Ride, What = r.Name, N = r.Count, Place = r.Orbit, Reward = usd, Advance = Math.Round(usd * 0.2 / 1e5) * 1e5, Days = 60, OfferUntil = w.Now + (8 + 6 * rnd.NextDouble()) * Money.Day };
    }

    // ------------------------------------------------------------------ the board
    private static readonly (string name, double lat, double lon, string why)[] Places =
    {
        ("Tranquility Base", 0.674, 23.473, "Look, and do not touch: how has Apollo 11's site aged? Land well away from the flag."),
        ("Surveyor crater", -3.012, -23.422, "Apollo 12 walked to a probe here. What has the Sun done to both in fifty years?"),
        ("Hadley rille", 26.132, 3.634, "A lava river a kilometre wide. Apollo 15 saw its layers and could not go down."),
        ("Taurus-Littrow", 20.191, 30.772, "Orange glass from a fire fountain. Apollo 17 found it on its last day."),
        ("Tycho", -40.9, -11.4, "The youngest big crater of the near side. Surveyor 7 landed on its skirts."),
        ("Copernicus", 9.62, -20.08, "Its rays cross half the Moon. Its floor holds rock from ten kilometres down."),
        ("Aristarchus", 24.6, -49.0, "The brightest ground of the Moon, and the one with the most reports of strange lights."),
        ("Reiner Gamma", 7.5, -59.0, "A white swirl with its own magnetic field and no crater to explain it."),
        ("Shackleton's ridge", -89.45, -137.3, "Sun nearly all year, and ice in the dark two kilometres away."),
        ("Nobile", -85.4, 31.7, "Where the ice rover was to go. Somebody has to."),
        ("Von Karman", -45.44, 177.6, "The far side. No signal from the Earth, and the oldest hole in the Moon."),
    };

    private static readonly Item[] Wanted = { Item.O2Bottle, Item.WaterBottle, Item.IngotFe, Item.IngotAl, Item.IngotSi, Item.IngotTi, Item.Beam, Item.PvModule, Item.FoodCrate };

    /// <summary>One more offer, only of what can be done with what the player has now.</summary>
    internal static Contract? Offer(World w, Random rnd)
    {
        var kinds = new List<string> { "b_sats", "b_catch", "b_rapid", "b_land" };
        if (w.HlsDown || w.B("habitat") > 0 && w.Kittens.Count > 0) { kinds.Add("b_soil"); kinds.Add("b_soil"); kinds.Add("b_core"); }
        if (w.B("habitat") > 0) kinds.Add("b_tests");
        if (w.StationLive) kinds.Add("b_data");
        if (w.Depot) kinds.Add("b_depot");
        if (Wanted.Any(i => w.Stock(i) > 0) && w.O2Kg > 0) { kinds.Add("b_supply"); kinds.Add("b_supply"); }
        string kind = kinds[rnd.Next(kinds.Count)];
        // one of each at a time; places, shells and goods may differ
        int same = Money.S.Contracts.Count(c => c.Kind == kind && c.State is "offer" or "active" && c.Kind == kind);
        if (same >= (kind is "b_soil" or "b_supply" or "b_land" or "b_sats" ? 2 : 1)) return null;
        var o = new Contract { Kind = kind };
        double pay;
        switch (kind)
        {
            case "b_soil" or "b_core":
                if (Spot(w, rnd) is not var (lat, lon, dist)) return null;
                o.Lat = lat; o.Lon = lon; o.Radius = 25; o.Place = ZoneName(rnd);
                o.N = kind == "b_core" ? rnd.Next(1, 3) : rnd.Next(2, 5);
                o.Days = 20;
                pay = (kind == "b_core" ? 22 : 16) + o.N * (kind == "b_core" ? 9 : 4) + dist / 40;
                break;
            case "b_land":
                var free = Places.Where(p => !Money.S.Contracts.Any(c => c.Place == p.name) && !Near(w, new Contract { Lat = p.lat, Lon = p.lon }, w.Landed, 50000)).ToList();
                if (free.Count == 0) return null;
                var pl = free[rnd.Next(free.Count)];
                o.Lat = pl.lat; o.Lon = pl.lon; o.Radius = 5000; o.Place = pl.name; o.What = pl.why; o.Days = 60;
                pay = 330 + 10 * rnd.Next(0, 8) + (Math.Abs(pl.lon) > 90 && pl.lat > -80 ? 120 : 0);
                break;
            case "b_sats":
                o.What = Constellation.Shells[rnd.Next(Constellation.Shells.Length)].Name;
                if (Money.S.Contracts.Any(c => c.Kind == kind && c.What == o.What && c.State is "offer" or "active" && c.What == o.What)) return null;
                o.N = 5 * rnd.Next(4, 12); o.Days = 45;
                pay = 40 + o.N * 1.4;
                break;
            case "b_catch": o.Days = 20; pay = 60; break;
            case "b_rapid": o.Days = 3; pay = 110; break;
            case "b_supply":
                var goods = Wanted.Where(i => w.Stock(i) > 0 && !Money.S.Contracts.Any(c => c.Kind == kind && c.What == i.ToString() && c.State != "done" && c.State != "failed")).ToList();
                if (goods.Count == 0) return null;
                Item it = goods[rnd.Next(goods.Count)];
                o.What = it.ToString(); o.N = 4 * rnd.Next(3, 11); o.Days = 30;
                pay = Math.Round(3 + o.N * (BaseCatalog.Of(it).MassKg * 15000 + (Cargo.Of(o.What)?.Usd ?? 0) * 2) / 1e6);
                break;
            case "b_tests": o.N = rnd.Next(2, 4); o.Days = 25; pay = 14 + 6 * o.N; break;
            case "b_data": o.N = 50 * rnd.Next(3, 9); o.Days = 30; pay = 15 + o.N * 0.06; break;
            default: o.N = 20 * rnd.Next(4, 9); o.Days = 30; pay = 35 + o.N * 0.35; break;
        }
        o.Reward = Math.Round(pay * Bonus) * 1e6;
        o.Advance = Math.Round(o.Reward * 0.2 / 1e6) * 1e6;
        o.OfferUntil = w.Now + (4 + 6 * rnd.NextDouble()) * Money.Day;
        o.Id = Money.S.NextContract++;
        return o;
    }

    private static string ZoneName(Random rnd)
    {
        string[] a = { "Whisker", "Copper", "Lantern", "Paw", "Quiet", "Broken", "Silver", "Long", "Tin", "Shadow", "Milk", "Amber" }, b = { "ridge", "hollow", "rim", "flat", "bend", "step", "field", "crater" };
        return $"{a[rnd.Next(a.Length)]} {b[rnd.Next(b.Length)]}";
    }

    /// <summary>A spot to walk to, 150 to 650 m from a ship or a habitat, on ground a kitten can climb.</summary>
    private static (double lat, double lon, double dist)? Spot(World w, Random rnd)
    {
        var from = w.Landed.Count > 0 ? w.Landed : w.Kittens;
        if (from.Count == 0) return null;
        double3 c = from[rnd.Next(from.Count)];
        for (int k = 0; k < 14; k++)
        {
            double a = rnd.NextDouble() * 2 * Math.PI, r = 150 + rnd.NextDouble() * 500;
            double3 up = double3.Normalize(c), e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up)), n = double3.Cross(up, e);
            double3 d = double3.Normalize(c + e * (r * Math.Sin(a)) + n * (r * Math.Cos(a)));
            var (lat, lon) = Geo.LatLonFromDirection(new Vec3(d.X, d.Y, d.Z));
            double3 g = w.At(lat, lon);
            if (g.LengthSquared() < 1) return null;
            // the slope over 10 m there, and the climb from here
            double lo = double.MaxValue, hi = 0;
            for (int i = 0; i < 4; i++)
            {
                double3 q = double3.Normalize(g + e * (10 * Math.Cos(i * Math.PI / 2)) + n * (10 * Math.Sin(i * Math.PI / 2)));
                var (la, lb) = Geo.LatLonFromDirection(new Vec3(q.X, q.Y, q.Z));
                double h = w.At(la, lb).Length();
                lo = Math.Min(lo, h); hi = Math.Max(hi, h);
            }
            if (hi - lo > 5 || Math.Abs(g.Length() - c.Length()) > 0.25 * r) continue;
            return (lat, lon, r);
        }
        return null;
    }

    // ------------------------------------------------------------------ the game's own world
    private static double _wall;
    private static readonly Random Rnd = new();
    public static World Last = new();
    private static readonly Dictionary<(double, double), double3> Ground = new();

    public static void Forget() { Last = new World(); Ground.Clear(); _wall = 0; }

    public static void Tick()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _wall || !Money.On) return;
        if (_wall == 0) { _wall = wall + 4; return; }              // a game just loaded: its vehicles and sites first
        _wall = wall + 1;
        Last = Read();
        Judge(Last, Rnd);
    }

    public static double3 PlaceOf(double lat, double lon)
    {
        if (Ground.TryGetValue((lat, lon), out double3 g)) return g;
        if (Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet("Luna", out Astronomical? a) || a is not Celestial moon) return default;
        double3 p = SciFrames.Ground(moon, moon.GetDirCcfFromLatLon(lat, lon) * moon.MeanRadius);
        if (Ground.Count > 2000) Ground.Clear();
        return Ground[(lat, lon)] = p;
    }

    public static World Read()
    {
        Money.Saved s = Money.S;
        var sc = Config.Current.Starship;
        var w = new World
        {
            Now = Money.Now, Sats = Money.Sats, Shells = new(Money.OnShell), Launches = s.Launches, Boosters = s.BoostersCaught, Ships = s.ShipsCaught, Tests = s.TestsRun, Sent = s.ResultsSent,
            Points = SciLedger.Points, Samples = SciWorld.Samples, SiteLat = sc.HlsSiteLat, SiteLon = sc.HlsSiteLon, Stock = BaseWorld.CountItem, At = PlaceOf,
            RideIn = n => s.Crafts.Any(c => string.Equals(c.Payload, n, StringComparison.OrdinalIgnoreCase)), RideOut = n => BigSats.BigBook.Is(n) ? BigSats.BigBook.Stage(n) : Rideshare.RideBook.OutOf(n), RideAsked = n => BigSats.BigBook.Where(n).Length > 0,
        };
        if (Universe.CurrentSystem == null) return w;
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v.IsDisposed || v.Id.StartsWith(Constellation.Prefix, StringComparison.Ordinal) || v.Orbit?.Parent is not Celestial c) continue;
            bool moon = c.Id == "Luna";
            if (v is KittenEva)
            {
                if (moon && !Optimus.Is(v)) w.Kittens.Add(SciFrames.Ccf(v));
                continue;
            }
            if (moon)
            {
                if (StarAnt.Is(v) || Rover.RoverOps.Is(v) || CargoLift.IsCrate(v)) continue;
                bool hls = StarshipControl.IsHls(v), cargo = hls && HasNose(v);
                if (KsaBridge.OnGround(v))
                {
                    w.Landed.Add(SciFrames.Ccf(v));
                    if (cargo) w.CargoDown = true; else if (hls) w.HlsDown = true;
                }
                else if (hls && !cargo) w.HlsAtMoon = true;
            }
            else if (c.Id == "Earth" && !KsaBridge.OnGround(v) && StarshipControl.IsDepot(v) && !StarshipControl.IsBooster(v)) { w.Depot = true; w.DepotKg += v.PropellantMass; }
        }
        foreach (BaseWorld.Site x in BaseWorld.Sites)
        {
            if (ColonyKit.Is(x)) w.Kit = true;
            else if (x.Kind != "zone" && x.Complete) w.Built[x.Bp.Id] = w.Built.GetValueOrDefault(x.Bp.Id) + 1;
            if (x.Hab is { } h) w.CrewIn += h.Crew;
            if (x.Bp?.Id == "nuke_t4" && Nuclear.Of(x) is Reactor r) w.NetW = Math.Max(w.NetW, r.NetW);
        }
        w.O2Kg = Research.O2MadeKg;
        w.RobotsOut = Optimus.AllBots().Count(b => b.At != Optimus.Where.Seat);
        foreach (SciWorld.Net n in SciWorld.Nets)
        {
            if (!n.HasStation || !n.Live) continue;
            w.StationLive = true;
            w.Linked = Math.Max(w.Linked, n.Members.Count(m => SciCatalog.Of(m.K).PtsPerHour > 0));
        }
        return w;
    }

    private static bool HasNose(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts) if (p.Template.Id == CargoLiftGeo.Nose) return true;
        return false;
    }
}
