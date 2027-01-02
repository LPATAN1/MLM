using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace KittenJeb.Game.Starfactory;

/// <summary>Where something hangs or stands in the Gigabay: its lower edge (f, l, z) and its heading, rad.</summary>
internal readonly record struct PHung(double F, double L, double Z, double Head);

/// <summary>A bridge crane of the Gigabay, one to each of its halls: trolley and hook.</summary>
internal sealed class PBridge { public double F { get; set; } public double L { get; set; } public double Z { get; set; } = PlantWorks.HookTop; }

/// <summary>A finished vehicle the bridge crane takes from a transport stand to a place of the Gigabay, or from its place to a stand.</summary>
internal sealed class PMove
{
    public string Vehicle { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Fleet.Upper as a number; 0: a booster.</summary>
    public int Kind { get; set; }
    public int Place { get; set; }
    /// <summary>True: into its place; false: out of it.</summary>
    public bool In { get; set; }
    /// <summary>wait (for its stand, the crane, the aisle), hook, lift, carry, down.</summary>
    public string Stage { get; set; } = "wait";
    public double P { get; set; }
    /// <summary>What comes after it is on its stand: "" to a place outside, "0" or "1" to that pad.</summary>
    public string Then { get; set; } = "";
    /// <summary>How it stands on the stand: f, l, z, heading.</summary>
    public double[]? Rest { get; set; }
    [JsonIgnore] public string Why = "";
    [JsonIgnore] public bool Hangs => Stage is "lift" or "carry" or "down";
    [JsonIgnore] public int Hall => PlantWorks.HallOf(Place);
}

/// <summary>
/// The Gigabay's fixed stands (user 12-27: "los gridfins y otras cosas se montan cuando ya está en el stand", "guardar una ship en una bay"): eighteen places, six
/// before the stacking cells and twelve in the second hall. A finished stack is set on one and gets its fins, flaps, legs, engines and satellites there; it stays
/// there until it is fetched. Vehicles come from outside and leave on the transporters' stands, by the aisle of each hall and its bridge crane.
/// </summary>
internal sealed partial class PlantWorks
{
    public const int PlacesN = 18, First = 6;
    /// <summary>Heights of a vehicle's lower edge: on a fixed stand, hanging, on its cart. The hook when nothing hangs from it.</summary>
    public const double PlaceZ = 8.38, HangZ = 9.6, CartZ = 1.05, HookTop = 84, Over = 2.2;
    /// <summary>How far the hoist of a cell rolls aside for the bridge crane.</summary>
    public const double AsideM = 11.2;
    public const double Facing = -Math.PI / 2;
    /// <summary>Where the transporters' stand stands along each aisle, where the satellites' loader does.</summary>
    public const double DockL = -90, LoaderL = -128;
    public static int HallOf(int place) => place < First ? 0 : 1;
    public static string PlaceName(int place) => $"Gigabay {place + 1}";

    /// <summary>The vehicle in each place, "" none.</summary>
    public string[] Berths { get; set; } = NoBerths();
    private static string[] NoBerths() => Enumerable.Repeat("", PlacesN).ToArray();
    public List<PMove> Moves { get; set; } = new();
    public PBridge[] Bridges { get; set; } = { new() { F = 2, L = -152 }, new() { F = -53, L = -150 } };
    /// <summary>How far each cell's hoist is from its cell now.</summary>
    public double[] Aside { get; set; } = new double[4];

    /// <summary>A vehicle's height over its lower edge, and how many pieces are hung on it on the stand. The game asks its models.</summary>
    [JsonIgnore] public Func<int, double> Tall = kind => kind == 0 ? 67.45 : 51.3;
    [JsonIgnore] public Func<int, int> Pieces = kind => kind == 0 ? 3 : 2;
    /// <summary>Why a move cannot begin yet, as far as its stand goes ("" it can), and how the vehicle stands on it, or will.</summary>
    [JsonIgnore] public Func<PMove, (string why, PHung at)> Ready = _ => ("", new PHung(-1.1, DockL, 6.5, Facing));
    /// <summary>A transporter is at work in a hall's aisle: who, else "".</summary>
    [JsonIgnore] public Func<int, string> RigIn = _ => "";
    /// <summary>What stands on a loaded stand in a hall's aisle, else "". Asked by who wants to pass there: it is told to leave.</summary>
    [JsonIgnore] public Func<int, string> Loaded = _ => "";
    /// <summary>It hangs: its stand is empty now. It stands on the stand. It is in its place.</summary>
    [JsonIgnore] public Action<PMove> Taken = _ => { }, Given = _ => { }, Stored = _ => { };

    public double AisleOf(int hall) => hall == 0 ? Map.Aisle : Map.Aisle2;
    public bool FreePlace(int i) => Berths[i].Length == 0 && !Jobs.Exists(j => j.Slot == i) && !Moves.Exists(m => m.Place == i);
    public int PlaceOf(string vehicle) => vehicle.Length == 0 ? -1 : Array.IndexOf(Berths, vehicle);

    // ------------------------------------------------------------------ who has a hall's crane
    private static bool Bridged(PJob j) => j.Slot >= 0 && (j.Bay is "free" or "hook" or "lift" or "carry" or "down" || j.Bay == "fins" && j.Booster || Loading(j));
    /// <summary>What a hall's crane is doing for somebody else, "" nothing.</summary>
    private string Crane(int hall, object me)
    {
        if (Jobs.Find(j => j != me && Bridged(j) && HallOf(j.Slot) == hall) is { } b) return $"the crane is busy with {b.Name}";
        return Moves.Find(m => m != me && m.Hall == hall && m.Stage != "wait") is { } o ? $"the crane is busy with {o.Name}" : "";
    }
    /// <summary>Transporters stay out of a hall's aisle, and what stands in it stays there.</summary>
    public bool Shut(int hall) => hall == 0 && (NoseInAisle || Jobs.Exists(j => j.Slot >= 0 && j.Bay is "free" or "hook" or "lift" or "carry" or "down")) || Jobs.Exists(j => Loading(j) && HallOf(j.Slot) == hall) || Moves.Exists(m => m.Hall == hall && m.Stage != "wait");

    /// <summary>Is a loaded stand in the way along an aisle between two places.</summary>
    private string Passes(int hall, double a, double b)
    {
        if (Math.Max(a, b) < DockL - 13 || Math.Min(a, b) > DockL + 13) return "";
        string who = Loaded(hall);
        return who.Length > 0 ? $"{who} stands in the aisle" : "";
    }

    // ------------------------------------------------------------------ orders
    /// <summary>The place a vehicle from outside goes to: in the second hall, else in the first as long as two stay free for the works. -1: none.</summary>
    public int PlaceFor()
    {
        for (int i = First; i < PlacesN; i++) { int k = First + (i - First) / 2 + (i % 2) * First; if (FreePlace(k)) return k; }
        int free = Enumerable.Range(0, First).Count(FreePlace);
        return free > 2 ? Enumerable.Range(0, First).Last(FreePlace) : -1;
    }
    public PMove TakeIn(string vehicle, string name, int kind, int place) { var m = new PMove { Vehicle = vehicle, Name = name, Kind = kind, Place = place, In = true }; Moves.Add(m); Tell($"{name} goes to {PlaceName(place)}"); return m; }
    public PMove? Fetch(int place, string name, int kind, string then)
    {
        if (Berths[place].Length == 0 || Moves.Exists(m => m.Place == place)) return null;
        var m = new PMove { Vehicle = Berths[place], Name = name, Kind = kind, Place = place, Then = then };
        Moves.Add(m); Tell($"{name} leaves {PlaceName(place)}");
        return m;
    }

    private void MendBays()
    {
        if (Berths is not { Length: PlacesN }) Berths = NoBerths();
        for (int i = 0; i < PlacesN; i++) Berths[i] ??= "";
        if (Bridges is not { Length: 2 } || Bridges.Any(b => b == null || !double.IsFinite(b.F + b.L + b.Z))) Bridges = new PBridge[] { new() { F = 2, L = -152 }, new() { F = -53, L = -150 } };
        if (Aside is not { Length: 4 } || Aside.Any(a => !double.IsFinite(a))) Aside = new double[4];
        Moves ??= new();
        Moves.RemoveAll(m => m == null || m.Place is < 0 or >= PlacesN || m.Vehicle.Length == 0 || m.Hangs && m.Rest is not { Length: 4 });
        foreach (PMove m in Moves) { m.Then ??= ""; if (!double.IsFinite(m.P)) m.P = 0; if (m.Stage is not ("wait" or "hook" or "lift" or "carry" or "down")) m.Stage = "wait"; }
        Jobs.RemoveAll(j => j.Real.Length > 0 && (j.Slot is < 0 or >= PlacesN || Berths[j.Slot] != j.Real));
        var used = new HashSet<int>();
        foreach (PJob j in Jobs)
        {
            if (j.Real.Length > 0) continue;
            if (j.Slot >= First || j.Slot >= 0 && (!used.Add(j.Slot) || Berths[j.Slot].Length > 0)) j.Slot = -1;
            if (j.Slot >= 0 || j.Stacked < j.Secs.Count) continue;
            // begun before there were places (342): the finished stack hangs over its cell, with the engines and satellites it has; it is set on a stand now
            if (j.Bay == "raise") { j.Bay = "free"; j.P = 0; continue; }
            if (j.Bay is "free" or "weld") continue;
            if (j.Bay is "sdown" or "sout" or "carry" or "down") j.Aboard = true;
            foreach (PSection s in j.Secs) if (s.Where == "bay") s.P = 2;
            j.Bay = "free"; j.P = 1; j.High = true;
        }
    }

    /// <summary>A vehicle that is no longer in the world leaves its place.</summary>
    public void Gone(string vehicle)
    {
        for (int i = 0; i < PlacesN; i++) if (Berths[i] == vehicle) Berths[i] = "";
        Moves.RemoveAll(m => m.Vehicle == vehicle);
        Jobs.RemoveAll(j => j.Real == vehicle);
    }

    // ------------------------------------------------------------------ where things hang
    private static double Soft(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    private static double Between(double x, double a, double b) => Math.Clamp((x - a) / (b - a), 0, 1);
    private static double Mix(double a, double b, double k) => a + (b - a) * k;

    /// <summary>Out into the aisle, along it, into the other place.</summary>
    private static FL[] Round(FL a, FL b, double aisle) => new[] { a, new FL(aisle, a.L), new FL(aisle, b.L), b };
    /// <summary>Metres of travel a turn in the aisle takes the time of.</summary>
    private static double TurnM(double turn) => 11 * Math.Abs(turn);
    /// <summary>Under the crane from one place to another. It turns in the middle of the aisle only: its flaps reach further than the stands' mouths are deep.</summary>
    private static PHung Carry(FL[] way, double h0, double h1, double p)
    {
        double turn = Math.IEEERemainder(h1 - h0, 2 * Math.PI), a = (way[1] - way[0]).Len, along = (way[2] - way[1]).Len, mid = Math.Max(along, TurnM(turn)), c = (way[3] - way[2]).Len, s = (a + mid + c) * Soft(p);
        double k = mid > 1e-6 ? Math.Clamp((s - a) / mid, 0, 1) : s >= a ? 1 : 0;
        FL at = s < a ? Along(way, s) : s > a + mid ? Along(way, a + along + (s - a - mid)) : way[1] + (way[2] - way[1]) * k;
        return new PHung(at.F, at.L, HangZ, h0 + turn * Soft(k));
    }
    private static double CarryS(FL[] way, double turn) => 14 + ((way[1] - way[0]).Len + Math.Max((way[2] - way[1]).Len, TurnM(turn)) + (way[3] - way[2]).Len) / 0.75;
    private FL[] WayOf(PJob j) => Round(new FL(Map.CellF, Map.Cells[j.Home]), Map.Slots[j.Slot], Map.Aisle);
    private FL[] WayOf(PMove m) { FL s = new(m.Rest![0], m.Rest[1]), p = Map.Slots[m.Place]; return m.In ? Round(s, p, AisleOf(m.Hall)) : Round(p, s, AisleOf(m.Hall)); }

    /// <summary>A finished stack: on its cart, under the crane, in its place.</summary>
    public PHung PoseOf(PJob j)
    {
        FL cell = new(Map.CellF, Map.Cells[Math.Max(0, j.Home)]), to = j.Slot >= 0 ? Map.Slots[j.Slot] : cell;
        double low = j.High ? HangZ : CartZ;
        return j.Bay switch
        {
            "free" or "hook" => new(cell.F, cell.L, low, Facing),
            "lift" => new(cell.F, cell.L, Mix(low, HangZ, Soft(j.P)), Facing),
            "carry" => Carry(WayOf(j), Facing, Rest(Map, j.Slot), j.P),
            "down" => new(to.F, to.L, Mix(HangZ, PlaceZ, Soft(j.P)), Rest(Map, j.Slot)),
            _ => new(to.F, to.L, PlaceZ, Rest(Map, j.Slot)),
        };
    }

    /// <summary>Which side of a place its aisle is on, along f.</summary>
    public static int Side(PlantMap map, int place) => place < 0 || (HallOf(place) == 0 ? map.Aisle : map.Aisle2) > map.Slots[place].F ? 1 : -1;
    /// <summary>How a vehicle stands in a place (user 12-27: "una ala a cada lado"): its slot to the aisle, a flap or a grid fin to each side of it.</summary>
    public static double Rest(PlantMap map, int place) => Facing - Math.PI / 2 * Side(map, place);

    /// <summary>
    /// Satellites for a ship that stands in one of the places (user 12-27: "la ship puedo llevarla a uno de esos stand y cargarle los starlink"): the same loader as
    /// for a new one, and the ship itself is the real vehicle.
    /// </summary>
    public PJob? Fill(int place, string name, int kind, int sats, double paid)
    {
        if (Berths[place].Length == 0 || Moves.Exists(m => m.Place == place) || Jobs.Exists(j => j.Slot == place)) return null;
        var j = new PJob { Id = NextJob++, Name = name, Kind = kind, Sats = sats, Paid = paid, Slot = place, Bay = "sbox", Real = Berths[place], Secs = SectionsOf(false) };
        foreach (PSection s in j.Secs) { s.Where = "done"; s.At = LastStop(s); s.P = 1; }
        j.Stacked = j.Secs.Count;
        Jobs.Add(j);
        Tell($"{name}: {sats} satellites to be loaded in {PlaceName(place)}");
        return j;
    }

    public static PHung PlacePose(PlantMap map, int place) => new(map.Slots[place].F, map.Slots[place].L, PlaceZ, Rest(map, place));

    /// <summary>A stored vehicle on its way, so many seconds from now.</summary>
    public PHung PoseOf(PMove m, double ahead = 0)
    {
        PHung place = PlacePose(Map, m.Place), stand = m.Rest is { Length: 4 } r ? new PHung(r[0], r[1], r[2], r[3]) : place, a = m.In ? stand : place, b = m.In ? place : stand;
        double p = m.Hangs ? Math.Min(1, m.P + ahead * Pace / Seconds(m)) : m.P;
        return m.Stage switch
        {
            "lift" => a with { Z = Mix(a.Z, HangZ, Soft(p)) },
            "carry" => Carry(WayOf(m), a.Head, b.Head, p),
            "down" => b with { Z = Mix(HangZ, b.Z, Soft(p)) },
            _ => a,
        };
    }
    private double Seconds(PMove m) => m.Stage switch { "hook" => 15, "lift" or "down" => 22, "carry" => CarryS(WayOf(m), m.Rest is { Length: 4 } r ? Math.IEEERemainder(r[3] - Rest(Map, m.Place), 2 * Math.PI) : 0), _ => 1 };

    // ------------------------------------------------------------------ the fins of a booster, by the crane
    /// <summary>Where a grid fin's middle goes on the standing booster, out of its axis in its own frame, and how high it is over the lower edge.</summary>
    private static readonly FL[] FinAt = { new(6.1, 0), new(0, 6.1), new(0, -6.1) };
    private FL FinOut(PJob j, int k) { double h = Rest(Map, j.Slot), c = Math.Cos(h), s = Math.Sin(h); return new(FinAt[k].F * c - FinAt[k].L * s, FinAt[k].F * s + FinAt[k].L * c); }
    public const double FinH = 60.87, FinHook = 4.2, FinLies = 1.05;
    /// <summary>A fin waits on the floor before its stand.</summary>
    private PHung FinRest(PJob j, int k) { FL p = Map.Slots[j.Slot]; return new(p.F + 9.4, p.L + 5.4 * (k - 1), FinLies, Rest(Map, j.Slot)); }
    public PHung FinPlace(PJob j, int k) { FL p = Map.Slots[j.Slot], o = FinOut(j, k); return new(p.F + o.F, p.L + o.L, PlaceZ + FinH, Rest(Map, j.Slot)); }
    /// <summary>The middle of fin k while the others are mounted; t: how far its own mounting is.</summary>
    public PHung FinPose(PJob j, int k, double t)
    {
        PHung a = FinRest(j, k), b = FinPlace(j, k);
        double top = PlaceZ + 69.6, off = 1.5 * (1 - Soft(Between(t, 0.74, 0.80))), go = Soft(Between(t, 0.40, 0.60));
        FL o = FinOut(j, k) * (off / 6.1);
        double bf = b.F + o.F, bl = b.L + o.L;
        double z = t < 0.60 ? Mix(a.Z, top, Soft(Between(t, 0.04, 0.42))) : Mix(top, b.Z, Soft(Between(t, 0.58, 0.74)));
        return new(Mix(a.F, bf, go), Mix(a.L, bl, go), z, b.Head);
    }

    // ------------------------------------------------------------------ the satellites' box
    /// <summary>The slot in a ship's side: how high over its lower edge; in the box, how high its rollers are; the deck of the transporter it comes on.</summary>
    public const double SlotH = 34.02, BoxSlot = 1.32, BoxDeck = 1.56;
    /// <summary>The door of the ship's slot (user 12-27: it opens for the satellites): up inside the hull before the box is there, down when the box has left. 0 shut .. 1 open.</summary>
    public static double DoorOf(PJob j) => j.Bay switch { "slift" => Soft(Between(j.P, 0.35, 0.65)), "sload" => 1, "sdown" => 1 - Soft(Between(j.P, 0.16, 0.44)), _ => 0 };
    /// <summary>Where the box hangs; it comes with its front along the aisle and is turned to the ship as it goes up.</summary>
    public PHung BoxPose(PJob j)
    {
        double up = 0, over = 0;
        if (j.Bay == "slift") { up = Soft(Between(j.P, 0.04, 0.44)); over = Between(j.P, 0.42, 1); }
        else if (j.Bay == "sload") up = over = 1;
        else if (j.Bay == "sdown") { over = 1 - Between(j.P, 0, 0.58); up = 1 - Soft(Between(j.P, 0.56, 0.96)); }
        FL p = Map.Slots[j.Slot];
        int side = Side(Map, j.Slot);
        return new(Mix(AisleOf(HallOf(j.Slot)), p.F + 8.95 * side, Soft(Between(over, 0.80, 1))), Mix(LoaderL, p.L, Soft(Between(over, 0, 0.82))), Mix(0.10 + BoxDeck, PlaceZ + SlotH - BoxSlot, up), Math.PI / 2 * (1 + side * Soft(up)));
    }
    public static double BoxHook(double z) => Math.Min(z + 15.5, HookTop);

    // ------------------------------------------------------------------ time
    private double HookOver(int kind, double z) => Math.Min(HookTop + 1, z + Tall(kind) + Over);

    /// <summary>The empty hook goes somewhere: up, across, down. True: it is there.</summary>
    private static bool Go(PBridge b, double f, double l, double z, double dt)
    {
        static double Near(double a, double to, double m) => Math.Abs(to - a) <= m ? to : a + Math.Sign(to - a) * m;
        bool over = Math.Abs(b.F - f) < 0.02 && Math.Abs(b.L - l) < 0.02;
        b.Z = Near(b.Z, over ? z : HookTop, 1.6 * dt);
        if (!over && b.Z > HookTop - 0.5) { b.F = Near(b.F, f, 1.1 * dt); b.L = Near(b.L, l, 1.5 * dt); }
        return over && Math.Abs(b.Z - z) < 0.02;
    }
    private static void Hold(PBridge b, double f, double l, double z) { b.F = f; b.L = l; b.Z = z; }

    private void Hoists(double dt)
    {
        for (int c = 0; c < Aside.Length; c++)
        {
            double to = Jobs.Exists(j => j.Cell == c && (j.Bay == "free" && j.P >= 1 || j.Bay is "hook" or "lift" or "carry")) ? AsideM : 0;
            Aside[c] = Math.Abs(to - Aside[c]) < 0.6 * dt ? to : Aside[c] + Math.Sign(to - Aside[c]) * 0.6 * dt;
        }
    }

    /// <summary>What a stack goes through after its last weld, up to its engines. True: this step is done with here.</summary>
    private bool Finishing(PJob j, double dt)
    {
        PBridge b = Bridges[0];
        PHung at = PoseOf(j);
        switch (j.Bay)
        {
            case "free":
                if (j.Slot < 0)
                {
                    double cell = Map.Cells[j.Cell];
                    int to = Enumerable.Range(0, First).Where(FreePlace).OrderBy(i => Math.Abs(Map.Slots[i].L - cell)).Append(-1).First();
                    j.Why = to < 0 ? "no stand is free in the Gigabay's first hall: take one out" : Crane(0, j);
                    if (j.Why.Length == 0) j.Why = RigIn(0) is { Length: > 0 } r ? $"{r} is in the Gigabay's aisle" : Passes(0, cell, Map.Slots[to].L);
                    if (j.Why.Length > 0) return true;
                    j.Slot = to;
                }
                // its hoist lets go and rolls aside; the bridge crane comes meanwhile
                Go(b, at.F, at.L, HookTop, dt);
                if (j.P < 1) return false;
                if (Aside[j.Cell] < AsideM) return true;
                Next(j, "hook");
                return true;
            case "hook":
                if (j.P <= 0 && !Go(b, at.F, at.L, HookOver(j.Kind, at.Z), dt)) return true;
                return false;
            case "carry":
                if (j.P <= 0)
                {
                    j.Why = NoseInAisle ? "a nose is in the aisle" : "";
                    if (j.Why.Length > 0) return true;
                }
                break;
            case "fins":
                if (!j.Booster) return false;
                int n = Math.Max(1, Pieces(j.Kind)), k = Math.Min(n - 1, (int)(j.P * n + 1e-6));
                double t = j.P * n - k;
                if (t < 1e-6) { PHung r = FinRest(j, k); if (!Go(b, r.F, r.L, r.Z + FinHook, dt)) return true; }
                j.P = Math.Min((k + 1.0) / n, j.P + dt / BayTime(j));
                if (k == n - 1 && j.P > 1 - 1e-9) { j.P = 1; return false; }
                PHung f = FinPose(j, k, Math.Min(1, j.P * n - k));
                Hold(b, f.F, f.L, f.Z + FinHook);
                return true;
        }
        return false;
    }

    /// <summary>The crane goes with what hangs from it; once a small step, after the bay's own.</summary>
    private void Follow(PJob j)
    {
        if (j.Slot < 0) return;
        PBridge b = Bridges[HallOf(j.Slot)];
        if (j.Lift) { if (j.Bay == "llift" && j.P > 0 || j.Bay is "ldock" or "lin" or "lswap" or "lout" or "lshut" or "ldown") { PHung c = LiftPose(j); Hold(b, c.F, c.L, LiftHook(c.Z)); } return; }
        if (j.Bay is "lift" or "carry" or "down") { PHung a = PoseOf(j); Hold(b, a.F, a.L, HookOver(j.Kind, a.Z)); }
        else if (j.Bay is "slift" && j.P > 0 || j.Bay is "sload" or "sdown") { PHung a = BoxPose(j); Hold(b, a.F, a.L, BoxHook(a.Z)); }
        // the cell is free for the next one as soon as the stack is out of it, and its last cart
        if (j.Cell >= 0 && !(j.Bay is "free" or "hook" or "lift" || j.Bay == "carry" && j.P < 0.6) && !j.Secs.Exists(s => s.Where is "bay" or "back")) j.Cell = -1;
    }

    private void Cranes(double dt)
    {
        foreach (PMove m in Moves.ToArray())
        {
            PBridge b = Bridges[m.Hall];
            if (m.Stage == "wait")
            {
                var (why, at) = Ready(m);
                if (why.Length == 0) why = Jobs.Find(j => j.Slot == m.Place) is { } l ? $"{l.Name} is being loaded" : Crane(m.Hall, m);
                if (why.Length == 0 && m.Hall == 0 && NoseInAisle) why = "a nose is in the aisle";
                if (why.Length == 0 && RigIn(m.Hall) is { Length: > 0 } r) why = $"{r} is in the aisle";
                m.Why = why;
                if (why.Length > 0) continue;
                m.Rest = new[] { at.F, at.L, at.Z, at.Head }; m.Stage = "hook"; m.P = 0;
            }
            if (m.Stage == "hook" && m.P <= 0) { PHung a = PoseOf(m); if (!Go(b, a.F, a.L, HookOver(m.Kind, a.Z), dt)) continue; }
            m.P = Math.Min(1, m.P + dt / Seconds(m));
            if (m.Hangs) { PHung a = PoseOf(m); Hold(b, a.F, a.L, HookOver(m.Kind, a.Z)); }
            if (m.P < 1) continue;
            m.P = 0;
            switch (m.Stage)
            {
                case "hook": m.Stage = "lift"; if (m.In) Taken(m); else Berths[m.Place] = ""; break;
                case "lift": m.Stage = "carry"; break;
                case "carry": m.Stage = "down"; break;
                case "down":
                    Moves.Remove(m);
                    if (m.In) { Berths[m.Place] = m.Vehicle; Tell($"{m.Name} stands in {PlaceName(m.Place)}"); Stored(m); } else Given(m);
                    break;
            }
        }
    }

    /// <summary>What a move is doing, in a few words.</summary>
    public static string Says(PMove m) => m.Stage switch
    {
        "wait" => m.Why.Length > 0 ? m.Why : "waits for the crane", "hook" => "the crane comes for it", "lift" => m.In ? "lifted off its stand" : "lifted out of its place",
        "carry" => "carried through the aisle", _ => m.In ? "set down in its place" : "set down on its stand",
    };
}
