using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KittenJeb.Game.Starfactory;

/// <summary>A point of the production site: f along the road towards the pads, l away from the road (m, tools/starfactory/line.py).</summary>
internal readonly record struct FL(double F, double L)
{
    public static FL operator -(FL a, FL b) => new(a.F - b.F, a.L - b.L);
    public static FL operator +(FL a, FL b) => new(a.F + b.F, a.L + b.L);
    public static FL operator *(FL a, double k) => new(a.F * k, a.L * k);
    public double Len => Math.Sqrt(F * F + L * L);
    public static FL Mix(FL a, FL b, double k) => new(a.F + (b.F - a.F) * k, a.L + (b.L - a.L) * k);
}

internal sealed record PStation(string Id, char Row, int I, FL At, string Kind, string Name, double Turn);
internal sealed record PProp(string Piece, FL At, double Z, double Deg, bool Lie, double Kx, double Ky, double Kz);
internal sealed record PArm(string Station, FL At, double Deg, bool Mast, double Lo, double Hi, double Side, string Tool);

/// <summary>The hall as tools/starfactory/line.py laid it out (line.json).</summary>
internal sealed class PlantMap
{
    public readonly List<PStation> Stations = new();
    public readonly List<PProp> Props = new();
    public readonly List<PArm> Arms = new();
    public readonly Dictionary<char, double> Lane = new();
    public double[] Cells = Array.Empty<double>();
    public double Cross, CellF, Aisle, Aisle2 = -53;
    /// <summary>The fixed stands of the Gigabay: six before the cells, two rows of six in the second hall.</summary>
    public FL[] Slots = Array.Empty<FL>();
    public FL Park;
    public FL[] NoseWay = Array.Empty<FL>();
    /// <summary>Along l: where a nose on its way out turns from 90 to 0 degrees (its open flaps are wider than the door behind).</summary>
    public FL NoseTurn;
    /// <summary>A nose's heading on its way, rad.</summary>
    /// <summary>In the aisle, before its cell, it turns so that its flaps go in by the cell's mouth.</summary>
    public double NoseHead(FL at, double cell) => at.F > Aisle + 0.5 && at.F < CellF + 0.5 && at.L > NoseTurn.L ? -Math.PI / 2 : at.F < 57 && at.L > NoseTurn.L ? -Math.PI / 2 * Math.Clamp(1 - (Math.Abs(at.L - cell) - 1) / 9, 0, 1) : NoseHead(at);
    private double NoseHead(FL at) => at.F > 60 ? Math.PI / 2 : Math.PI / 2 * (1 - Math.Clamp((NoseTurn.F - at.L) / (NoseTurn.F - NoseTurn.L), 0, 1)) * (at.F > 57 ? 1 : 0);
    private readonly Dictionary<string, PStation> _by = new();
    public PStation? Find(string id) => _by.GetValueOrDefault(id);

    public static PlantMap Load(string file)
    {
        var m = new PlantMap();
        using var d = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement r = d.RootElement;
        foreach (var s in r.GetProperty("stations").EnumerateArray())
        {
            var q = new PStation(s.GetProperty("id").GetString()!, s.GetProperty("row").GetString()![0], s.GetProperty("i").GetInt32(), new FL(s.GetProperty("f").GetDouble(), s.GetProperty("l").GetDouble()), s.GetProperty("kind").GetString()!, s.GetProperty("name").GetString()!, s.GetProperty("turn").GetDouble() * Math.PI / 180);
            m.Stations.Add(q); m._by[q.Id] = q;
        }
        foreach (var l in r.GetProperty("lanes").EnumerateObject()) m.Lane[l.Name[0]] = l.Value.GetDouble();
        m.Cells = r.GetProperty("cells").EnumerateArray().Select(c => c.GetDouble()).ToArray();
        m.Cross = r.GetProperty("cross").GetDouble(); m.CellF = r.GetProperty("cellf").GetDouble(); m.Aisle = r.GetProperty("aisle").GetDouble();
        double[] sf = r.GetProperty("slots")[0].EnumerateArray().Select(v => v.GetDouble()).ToArray(), sl = r.GetProperty("slots")[1].EnumerateArray().Select(v => v.GetDouble()).ToArray();
        m.Slots = sf.SelectMany(f => sl.Select(l => new FL(f, l))).ToArray();
        FL P(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble());
        m.Park = P(r.GetProperty("park"));
        m.NoseWay = r.GetProperty("noseway").EnumerateArray().Select(P).ToArray();
        m.NoseTurn = P(r.GetProperty("noseturn"));
        foreach (var p in r.GetProperty("props").EnumerateArray())
        {
            bool lie = p[5].ValueKind == JsonValueKind.String;
            m.Props.Add(new PProp(p[0].GetString()!, new FL(p[1].GetDouble(), p[2].GetDouble()), p[3].GetDouble(), p[4].GetDouble() * Math.PI / 180, lie, lie ? 1 : p[5].GetDouble(), lie ? 1 : p[6].GetDouble(), lie ? 1 : p[7].GetDouble()));
        }
        foreach (var a in r.GetProperty("arms").EnumerateArray())
            m.Arms.Add(new PArm(a.GetProperty("st").GetString()!, new FL(a.GetProperty("f").GetDouble(), a.GetProperty("l").GetDouble()), a.GetProperty("deg").GetDouble() * Math.PI / 180, a.GetProperty("kind").GetString() == "mast", a.GetProperty("lo").GetDouble(), a.GetProperty("hi").GetDouble(), a.GetProperty("side").GetDouble() * Math.PI / 180, a.GetProperty("tool").GetString()!));
        return m;
    }
}

/// <summary>One section of a vehicle on its way through the hall, always on its own cart.</summary>
internal sealed class PSection
{
    /// <summary>N:3, FX:4 ... as they are called.</summary>
    public string Code { get; set; } = "";
    public int Rings { get; set; }
    public bool Dome { get; set; }
    public bool Thrust { get; set; }
    public char Row { get; set; }
    /// <summary>The stop it is at, or goes to: an index in Stops; -1 not begun.</summary>
    public int At { get; set; } = -1;
    /// <summary>How much of this stop's work is done, 0..1.</summary>
    public double P { get; set; }
    /// <summary>Metres done of the way to this stop, NaN when it stands there. Json has no NaN: -1.</summary>
    public double S { get; set; } = -1;
    /// <summary>hall, way (from the last stop to the bay), bay (under the stack), back (the empty cart), done.</summary>
    public string Where { get; set; } = "hall";
    [JsonIgnore] public bool Moving => S >= 0;
    [JsonIgnore] public bool Nose => Row == 'N';
}

/// <summary>A Raptor with its number.</summary>
internal sealed class PEngine { public int No { get; set; } public bool Vac { get; set; } }

/// <summary>A vehicle being built, from the first ring to its stand.</summary>
internal sealed class PJob
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Fleet.Upper as a number; 0: a booster.</summary>
    public int Kind { get; set; }
    /// <summary>The saved build it becomes, and what goes in it.</summary>
    public string Build { get; set; } = "";
    public int Sats { get; set; }
    /// <summary>What was paid for it besides the hull.</summary>
    public double Paid { get; set; }
    /// <summary>A Cargo ship's load as it was ordered (json).</summary>
    public string Extra { get; set; } = "";
    public List<PSection> Secs { get; set; } = new();
    public int Cell { get; set; } = -1;
    /// <summary>Sections already in the stack.</summary>
    public int Stacked { get; set; }
    /// <summary>What the bay does with it. In the cell: wait, take (the nose into the hook), in, lower, weld, raise; free (its hoist rolls aside), hook, lift, carry,
    /// down (the bridge crane sets it on a fixed stand). On the stand: fins (fins, flaps or legs), engines, then for a ship with satellites sbox (the loader drives in),
    /// slift (its box goes up beside the ship), sload, sdown, sout; out (the real one is made), gone.</summary>
    public string Bay { get; set; } = "wait";
    public double P { get; set; }
    /// <summary>Serial numbers of the engines that are in, or just going in, in that order.</summary>
    public List<int> Engines { get; set; } = new();
    public bool Out { get; set; }
    /// <summary>The fixed stand it goes to, -1 not known yet; the cell it was stacked in.</summary>
    public int Slot { get; set; } = -1;
    public int Came { get; set; } = -1;
    [JsonIgnore] public int Home => Cell >= 0 ? Cell : Came;
    /// <summary>From an older game: it already hung high, its satellites were in.</summary>
    public bool High { get; set; }
    public bool Aboard { get; set; }
    /// <summary>The real vehicle that stands in the place and only gets satellites; "" a new one.</summary>
    public string Real { get; set; } = "";
    /// <summary>Engines of the real vehicle in the place that are changed (their places), how many are done, the number on the lift, and those it gave back to the store (PlantSwap).</summary>
    public List<int> Swap { get; set; } = new();
    public int K { get; set; }
    public int New { get; set; }
    public List<int> Olds { get; set; } = new();
    [JsonIgnore] public int Hall => PlantWorks.HallOf(Slot);
    public string Why { get; set; } = "";
    [JsonIgnore] public bool Booster => Kind == 0;
    [JsonIgnore] public int Rings { get { int n = 0; foreach (PSection s in Secs) n += s.Rings; return n; } }
    /// <summary>Rings of the stack as it hangs.</summary>
    [JsonIgnore] public int Up { get { int n = 0; for (int i = 0; i < Stacked && i < Secs.Count; i++) n += Secs[i].Rings; return n; } }
}

/// <summary>
/// The Starfactory at work (user 12-27: "una cadena hiperrealista"): how a V3 is really put together (docs/PRODUCCION.md). Rings are welded into sections, which go
/// from station to station down their row; in the Gigabay the stack hangs from the crane and each new section comes in under it, from the top of the vehicle to
/// its engines. Pure logic, tested outside the game (tools/starfactory/LineBench): no KSA in here.
/// </summary>
internal sealed partial class PlantWorks
{
    public const double Ring = 1.8333, Speed = 1.1, NoseH = 13.6;
    public List<PJob> Jobs { get; set; } = new();
    public int NextJob { get; set; } = 1;
    public int NextEngine { get; set; } = 201;
    /// <summary>1, 3 or 10 times as fast.</summary>
    public int Pace { get; set; } = 3;
    /// <summary>Seconds the hall has worked: the arms and presses move by it.</summary>
    public double Clock { get; set; }

    // ------------------------------------------------------------------ the engines: ordered, brought by the tug, kept in the store till a vehicle takes them
    public const int Room = 96, Trailer = 6;
    /// <summary>The tug's trip: to the store, put down, back (s).</summary>
    public const double TugGo = 110, TugPut = 40, TugBack = 80;
    /// <summary>What stands in the store, what is ordered and not here yet, what the tug has on its trailer.</summary>
    public List<PEngine> Store { get; set; } = new();
    public List<PEngine> Road { get; set; } = new();
    public List<PEngine> Tug { get; set; } = new();
    /// <summary>Seconds of the tug's trip, -1: it stands at the dock.</summary>
    public double TugT { get; set; } = -1;
    /// <summary>Is a vehicle's engine n a vacuum one. The game asks the real vehicle.</summary>
    [JsonIgnore] public Func<int, int, bool> VacAt = (kind, i) => kind != 0 && i >= 3;

    /// <summary>Engines of a kind that nobody waits for: here or on their way, less what the vehicles in the works still need.</summary>
    public int Free(bool vac)
    {
        int n = Store.Count(e => e.Vac == vac) + Road.Count(e => e.Vac == vac) + Tug.Count(e => e.Vac == vac);
        foreach (PJob j in Jobs) n -= Needs(j, vac);
        return n;
    }
    private int Needs(PJob j, bool vac)
    {
        int n = 0;
        for (int i = j.K; i < j.Swap.Count; i++) if (VacAt(j.Kind, j.Swap[i]) == vac && !(i == j.K && j.New > 0)) n++;
        if (j.Real.Length > 0) return n;
        for (int i = j.Engines.Count; i < EnginesOf(j.Booster); i++) if (VacAt(j.Kind, i) == vac) n++;
        return n;
    }
    /// <summary>How many engines have to be bought for a new vehicle of this kind besides those that are free.</summary>
    public (int sl, int vac) Missing(int kind)
    {
        int v = 0, n = EnginesOf(kind == 0);
        for (int i = 0; i < n; i++) if (VacAt(kind, i)) v++;
        return (Math.Max(0, n - v - Math.Max(0, Free(false))), Math.Max(0, v - Math.Max(0, Free(true))));
    }
    /// <summary>All there is room for: the store, the way to it.</summary>
    public int Places => Math.Max(0, Room - Store.Count - Road.Count - Tug.Count);
    public (int first, int last) Buy(int n, bool vac)
    {
        int a = NextEngine;
        for (int i = 0; i < n; i++) Road.Add(new PEngine { No = NextEngine++, Vac = vac });
        return (a, NextEngine - 1);
    }
    /// <summary>Numbers told shortly: 201 to 206, 210.</summary>
    public static string Runs(IEnumerable<int> no)
    {
        var l = no.OrderBy(n => n).ToList();
        var say = new List<string>();
        for (int i = 0; i < l.Count;)
        {
            int k = i;
            while (k + 1 < l.Count && l[k + 1] == l[k] + 1) k++;
            say.Add(k == i ? $"{l[i]}" : k == i + 1 ? $"{l[i]}, {l[k]}" : $"{l[i]} to {l[k]}");
            i = k + 1;
        }
        return string.Join(", ", say);
    }
    private void Bring(double dt)
    {
        if (TugT < 0)
        {
            if (Road.Count == 0 || Store.Count >= Room + 60) return;
            // a trailer takes six of one kind, or three with the wide bells
            bool vac = Road[0].Vac;
            Tug = Road.Where(e => e.Vac == vac).Take(vac ? 3 : Trailer).ToList();
            Road.RemoveAll(Tug.Contains);
            TugT = 0;
        }
        TugT += dt;
        if (Tug.Count > 0 && TugT >= TugGo)
        {
            // one after another off the trailer
            int left = (int)Math.Ceiling(_onTrailer(Tug[0].Vac) * (1 - Math.Clamp((TugT - TugGo) / TugPut, 0, 1)));
            while (Tug.Count > left) { Store.Add(Tug[^1]); Tug.RemoveAt(Tug.Count - 1); }
        }
        if (TugT >= TugGo + TugPut + TugBack) { TugT = -1; if (Tug.Count > 0) { Store.AddRange(Tug); Tug.Clear(); } }
    }
    private static int _onTrailer(bool vac) => vac ? 3 : Trailer;
    /// <summary>Metres of its 1 way done: 1 at the store.</summary>
    [JsonIgnore] public double TugAt => TugT < 0 ? 0 : TugT < TugGo ? TugT / TugGo : TugT < TugGo + TugPut ? 1 : Math.Max(0, 1 - (TugT - TugGo - TugPut) / TugBack);

    /// <summary>The next engine for a vehicle, out of the store. Null: none is there.</summary>
    private PEngine? Take(bool vac)
    {
        int i = Store.FindIndex(e => e.Vac == vac);
        if (i < 0) return null;
        PEngine e = Store[i];
        Store.RemoveAt(i);
        return e;
    }

    [JsonIgnore] public PlantMap Map = null!;
    /// <summary>Why the nose cannot come in by the Gigabay's aisle now (a transporter in it, a finished vehicle before its cell), "" it can.</summary>
    [JsonIgnore] public Func<PJob, string> AisleWhy = _ => "";
    /// <summary>It is finished in its place: the real vehicle is made there. Its id, null: not yet.</summary>
    [JsonIgnore] public Func<PJob, string?> HandOver = j => j.Name;
    [JsonIgnore] public Action<string> Tell = _ => { };

    // ------------------------------------------------------------------ what each kind of section goes through
    private static readonly Dictionary<char, int[]> Stops = new()
    {
        ['N'] = new[] { 10, 9, 8, 7, 6, 5, 4, 3, 2, 1 }, ['A'] = new[] { 8, 7, 6, 5, 4, 3, 2, 1 }, ['B'] = new[] { 8, 7, 6, 5, 4, 3, 2, 1 },
        ['D'] = new[] { 8, 7, 6, 5, 4, 3, 1 }, ['E'] = new[] { 8, 7, 6, 5, 4, 3, 1 }, ['F'] = new[] { 8, 7, 6, 5, 4, 1 },
    };

    /// <summary>Seconds of work at a station.</summary>
    public static double Work(string kind) => kind switch
    {
        "weld1" or "weld2" => 80, "header" => 45, "npins" => 70, "flaps" => 60, "ntiles1" or "ntiles2" => 100, "paint" => 60, "payload" => 90,
        "stack" or "stack2" => 95, "domefit" => 60, "pins" => 80, "tiles1" or "tiles2" => 95, "outfit" => 55, "stiff" or "stiff2" => 60, "aft" => 70, "hot" => 60, "fins" => 45, _ => 4,
    };

    public PStation Station(PSection s, int at) => Map.Find($"{s.Row}{Stops[s.Row][Math.Clamp(at, 0, Stops[s.Row].Length - 1)]}")!;
    public static int LastStop(PSection s) => Stops[s.Row].Length - 1;

    /// <summary>Stations this section only passes by.</summary>
    public static bool Skips(PSection s, string kind) => kind switch { "domefit" => !s.Dome, "aft" => !s.Thrust, "hot" or "fins" => s.Thrust, _ => false };

    /// <summary>How much of what a kind of station does is done on a section: 0 not there yet, 1 behind it or no such station on its row.</summary>
    public double Did(PSection s, string kind)
    {
        if (s.Where != "hall") return 1;
        int[] st = Stops[s.Row];
        for (int i = 0; i < st.Length; i++)
        {
            if (Map.Find($"{s.Row}{st[i]}")!.Kind != kind) continue;
            return i < s.At ? 1 : i == s.At && !s.Moving ? Math.Clamp(s.P, 0, 1) : 0;
        }
        return 1;
    }

    /// <summary>Its sections, from the top of the vehicle down: the order they are stacked in.</summary>
    public static List<PSection> SectionsOf(bool booster)
    {
        var l = new List<PSection>();
        void A(string code, int n, char row, bool dome = false, bool thrust = false) => l.Add(new PSection { Code = $"{code}:{n}", Rings = n, Row = row, Dome = dome, Thrust = thrust });
        if (booster)
        {
            A("FX", 3, 'F', true); A("F2", 4, 'D'); A("F3", 4, 'E'); A("CX", 3, 'D', true); A("A2", 4, 'E'); A("A3", 4, 'D'); A("A4", 4, 'E'); A("A5", 4, 'D'); A("A6", 4, 'E'); A("AX", 2, 'F', true, true);
        }
        else { A("N", 3, 'N'); A("FX", 4, 'A', true); A("CX", 3, 'B', true); A("A2", 3, 'A'); A("A3", 4, 'B'); A("AX", 4, 'A', true, true); }
        return l;
    }

    public static int EnginesOf(bool booster) => booster ? 33 : 6;

    public PJob Order(int kind, string name, string build, int sats, double paid)
    {
        var j = new PJob { Id = NextJob++, Name = name, Kind = kind, Build = build, Sats = sats, Paid = paid, Secs = SectionsOf(kind == 0) };
        var (sl, vac) = Missing(kind);
        if (sl > 0) Buy(sl, false);
        if (vac > 0) Buy(vac, true);
        Jobs.Add(j);
        Tell($"{name} ordered, with {sl} Raptors and {vac} vacuum Raptors that are not in the store");
        return j;
    }

    /// <summary>After a load: nothing impossible kept.</summary>
    public void Mend()
    {
        if (Pace is not (1 or 3 or 10)) Pace = 3;
        if (!double.IsFinite(Clock)) Clock = 0;
        Store ??= new(); Road ??= new(); Tug ??= new();
        if (!double.IsFinite(TugT)) TugT = -1;
        Jobs.RemoveAll(j => j == null || j.Name.Length == 0 || j.Secs.Count == 0 || j.Secs.Exists(s => !Stops.ContainsKey(s.Row)) || j.Out);
        var used = new HashSet<int>();
        foreach (PJob j in Jobs)
        {
            if (j.Cell >= Map.Cells.Length || j.Cell >= 0 && !used.Add(j.Cell)) j.Cell = -1;
            if (!double.IsFinite(j.P)) j.P = 0;
            j.Stacked = Math.Clamp(j.Stacked, 0, j.Secs.Count);
            j.Engines ??= new(); j.Swap ??= new(); j.Olds ??= new();
            j.K = Math.Clamp(j.K, 0, j.Swap.Count);
            // begun before there was a store: its engines had their numbers from the start, now they wait there
            if (j.Real.Length > 0) continue;
            int in_ = j.Slot >= 0 || j.Aboard ? j.Engines.Count : j.Bay is "wait" or "take" or "in" or "lower" or "weld" or "raise" or "free" ? 0 : j.Bay == "engines" ? Math.Min(j.Engines.Count, 1 + (int)(j.P * EnginesOf(j.Booster) + 1e-9)) : j.Engines.Count;
            for (int i = in_; i < j.Engines.Count; i++) Store.Add(new PEngine { No = j.Engines[i], Vac = VacAt(j.Kind, i) });
            j.Engines.RemoveRange(in_, j.Engines.Count - in_);
            if (j.Cell >= 0) j.Came = j.Cell; else if (j.Came >= Map.Cells.Length) j.Came = -1;
            foreach (PSection s in j.Secs) { s.At = Math.Clamp(s.At, -1, LastStop(s)); if (!double.IsFinite(s.P)) s.P = 0; if (!double.IsFinite(s.S)) s.S = -1; }
        }
        MendBays();
        foreach (bool vac in new[] { false, true }) if (Free(vac) < 0) Buy(-Free(vac), vac);          // nobody waits for ever
    }

    // ------------------------------------------------------------------ the ways
    private readonly Dictionary<(string, string), FL[]> _ways = new();

    /// <summary>From one station of a row to another: out by its mouth, down the lane, in by the mouth.</summary>
    public FL[] Way(PSection s)
    {
        PStation b = Station(s, s.At), a = Station(s, s.At - 1);
        if (_ways.TryGetValue((a.Id, b.Id), out var w)) return w;
        double l = Map.Lane[s.Row];
        return _ways[(a.Id, b.Id)] = new[] { a.At, new FL(a.At.F, l), new FL(b.At.F, l), b.At };
    }

    /// <summary>From the row's end to the bay: through its opening under the crane, or a nose by the road and the aisle.</summary>
    public FL[] BayWay(PSection s, int cell)
    {
        if (s.Nose) return _noses.TryGetValue(cell, out var nw) ? nw : _noses[cell] = Map.NoseWay[..^1].Concat(new[] { new FL(Map.Aisle, Map.Cells[cell]), new FL(Map.CellF, Map.Cells[cell]) }).ToArray();
        string k = $"{s.Row}>{cell}";
        if (_ways.TryGetValue((k, ""), out var w)) return w;
        PStation a = Station(s, LastStop(s));
        double l = Map.Lane[s.Row], c = Map.Cells[cell];
        return _ways[(k, "")] = new[] { a.At, new FL(a.At.F, l), new FL(Map.Cross, l), new FL(Map.Cross, c), new FL(Map.CellF, c) };
    }

    private readonly Dictionary<int, FL[]> _noses = new();
    private FL[] BackWay(int cell) => new[] { new FL(Map.CellF, Map.Cells[cell]), new FL(Map.Cross, Map.Cells[cell]), Map.Park };

    public static double Length(FL[] w) { double d = 0; for (int i = 1; i < w.Length; i++) d += (w[i] - w[i - 1]).Len; return d; }

    /// <summary>The point s metres along.</summary>
    public static FL Along(FL[] w, double s)
    {
        for (int i = 1; i < w.Length; i++)
        {
            double d = (w[i] - w[i - 1]).Len;
            if (s <= d || i == w.Length - 1) return FL.Mix(w[i - 1], w[i], d > 0 ? Math.Clamp(s / d, 0, 1) : 1);
            s -= d;
        }
        return w[0];
    }

    /// <summary>Metres done after a time: the cart starts and stops gently, at each corner too.</summary>
    private static double Pull(FL[] w, double s)
    {
        double a = 0, near = double.MaxValue;
        foreach (int i in Enumerable.Range(0, w.Length)) { if (i > 0) a += (w[i] - w[i - 1]).Len; near = Math.Min(near, Math.Abs(a - s)); }
        return Speed * Math.Clamp(0.18 + near / 2.5, 0.18, 1);
    }

    /// <summary>Where a section's cart is now, null: not in the hall.</summary>
    public FL? CartAt(PJob j, PSection s) => s.Where switch
    {
        "hall" => s.At < 0 ? null : s.Moving ? Along(Way(s), s.S) : Station(s, s.At).At,
        "way" => Along(BayWay(s, j.Home), Math.Max(0, s.S)),
        "bay" => new FL(Map.CellF, Map.Cells[j.Home]),
        "back" => Along(BackWay(j.Home), Math.Max(0, s.S)),
        _ => null,
    };

    // ------------------------------------------------------------------ time
    public void Step(double dt)
    {
        if (!(dt > 0)) return;
        dt *= Pace;
        if (dt > 86400) dt = 86400;
        for (; dt > 0; dt -= 0.5) Small(Math.Min(dt, 0.5));
    }

    private void Small(double dt)
    {
        Clock += dt;
        foreach (PJob j in Jobs)
            if (j.Cell < 0 && j.Slot < 0 && !j.Out)
                for (int c = 0; c < Map.Cells.Length; c++) if (!Jobs.Exists(o => o.Cell == c)) { j.Cell = j.Came = c; break; }
        Bring(dt);
        Rows(dt);
        Crossing(dt);
        foreach (PJob j in Jobs) if (j.Home >= 0 || j.Slot >= 0) { Bay(j, dt); Follow(j); }
        Hoists(dt);
        Cranes(dt);
        Jobs.RemoveAll(j => j.Out && j.Secs.TrueForAll(s => s.Where == "done"));
    }

    private void Rows(double dt)
    {
        foreach (var (row, stops) in Stops)
        {
            var l = Jobs.SelectMany(j => j.Secs.Select(s => (j, s))).Where(x => x.s.Row == row && x.s.Where == "hall").ToList();     // in the order they were ordered: nobody overtakes
            (PJob j, PSection s) move = l.Find(x => x.s.Moving);
            bool lane = move.s != null || Jobs.Exists(j => j.Secs.Exists(s => s.Row == row && s.Where == "way" && s.S < Length(LaneOf(s, j))));
            foreach (var (j, s) in l)
            {
                if (s.At < 0)
                {
                    // the next one is begun once its job has a place in the bay and the first station is empty
                    if (j.Cell < 0) break;
                    if (l.Exists(x => x.s != s && (x.s.At == 0 || x.s.At == 1 && x.s.Moving))) break;
                    s.At = 0; s.P = 0;
                    break;
                }
                if (s.Moving)
                {
                    FL[] w = Way(s);
                    s.S += Pull(w, s.S) * dt;
                    if (s.S >= Length(w)) { s.S = -1; s.P = 0; }
                    continue;
                }
                PStation at = Station(s, s.At);
                if (s.P < 1) { s.P = Math.Min(1, s.P + dt / (Skips(s, at.Kind) ? 0.1 : Work(at.Kind))); continue; }
                if (s.At == LastStop(s) || lane) continue;
                if (l.Exists(x => x.s != s && x.s.At == s.At + 1)) continue;
                s.At++; s.S = 0; s.P = 0; lane = true;
            }
        }
    }

    /// <summary>The stretch of its way to the bay that lies in its own row's lane.</summary>
    private FL[] LaneOf(PSection s, PJob j) => BayWay(s, j.Home).Take(3).ToArray();

    /// <summary>The cross aisle and the openings: one cart at a time, there and back.</summary>
    private void Crossing(double dt)
    {
        PJob? user = Jobs.Find(j => j.Secs.Exists(s => s.Where is "way" or "back"));
        if (user != null)
        {
            PSection s = user.Secs.Find(q => q.Where is "way" or "back")!;
            FL[] w = s.Where == "way" ? BayWay(s, user.Home) : BackWay(user.Home);
            s.S += Pull(w, s.S) * dt;
            if (s.S < Length(w)) return;
            if (s.Where == "back") { s.Where = "done"; s.S = -1; return; }
            s.Where = "bay"; s.S = -1;
            user.Bay = s.Nose ? "take" : "in"; user.P = 0;
            return;
        }
        // an empty cart first: the bay waits for its floor
        foreach (PJob j in Jobs) foreach (PSection s in j.Secs) if (s.Where == "bay" && s.P >= 2) { s.Where = "back"; s.S = 0; return; }
        foreach (PJob j in Jobs)
        {
            if (j.Cell < 0 || j.Bay != "wait" || j.Stacked >= j.Secs.Count) continue;
            PSection s = j.Secs[j.Stacked];
            j.Why = "";
            if (s.Where != "hall" || s.At < LastStop(s) || s.Moving || s.P < 1) continue;
            if (Jobs.Exists(o => o.Secs.Exists(x => x.Row == s.Row && x.Moving && x.Where == "hall"))) continue;
            if (s.Nose && (Jobs.Exists(o => o != j && Aisled(o)) || Moves.Exists(m => m.Hall == 0 && m.Stage != "wait"))) { j.Why = "the Gigabay's aisle is taken"; continue; }
            if (s.Nose && (j.Why = AisleWhy(j)).Length > 0) continue;
            s.Where = "way"; s.S = 0;
            return;
        }
    }

    /// <summary>Something of this job is in the Gigabay's aisle besides a nose: the satellites' loader, or the whole vehicle under the crane.</summary>
    private static bool Aisled(PJob j) => Loading(j) && j.Hall == 0 || j.Slot >= 0 && j.Bay is "lift" or "carry" or "down";
    /// <summary>The loader is in the bay, or on its way in or out.</summary>
    public static bool Loading(PJob j) => j.Bay is "slift" or "sload" or "sdown" or "sout" || j.Bay == "sbox" && j.P > 0;

    /// <summary>A nose is in the Gigabay's aisle, or on its way there: transporters wait at the door.</summary>
    [JsonIgnore] public bool NoseInAisle => Jobs.Exists(j => j.Secs[0] is { Nose: true, Where: "way" });

    /// <summary>Seconds for one engine, for one satellite.</summary>
    public const double EngineS = 12, SatS = 5;
    /// <summary>Seconds each thing takes in the bay.</summary>
    public double BayTime(PJob j) => TimeOf(j, j.Bay);
    /// <summary>What is still done with a stack after its last weld.</summary>
    private static readonly string[] Last = { "free", "hook", "lift", "carry", "down", "fins", "engines", "sbox", "slift", "sload", "sdown", "sout" };
    private double TimeOf(PJob j, string bay) => bay switch
    {
        "take" => 45, "in" => 4, "lower" => 14, "weld" => 60, "raise" => 16, "free" => 22, "hook" => 18, "lift" => 24, "carry" => j.Slot >= 0 && j.Home >= 0 ? CarryS(WayOf(j), Math.PI / 2) : 90, "down" => 24,
        "fins" => Pieces(j.Kind) * (j.Booster ? 110 : j.Kind == 1 ? 80 : 50), "engines" => EngineS * EnginesOf(j.Booster),
        "sbox" or "sout" or "slift" or "sload" or "sdown" when j.Sats <= 0 || j.Booster || j.Aboard => 0, "sbox" or "sout" => 70, "slift" or "sdown" => 50 + (j.Slot >= 0 ? 1.9 * Math.Abs(Map.Slots[j.Slot].L - LoaderL) : 20), "sload" => SatS * Math.Max(1, j.Sats), _ => 1,
    };

    private void Bay(PJob j, double dt)
    {
        if (j.Bay is "wait" or "gone") return;
        if (j.Swap.Count > 0) { Changes(j, dt); return; }
        if (j.Bay == "take" && Aside[j.Home] > 0) return;                 // its hoist is still beside the cell
        if (j.Bay == "sbox" && j.P <= 0)
        {
            j.Why = j.Hall == 0 && NoseInAisle ? "its satellites wait: a nose is in the aisle" : Crane(j.Hall, j);
            if (j.Why.Length == 0) j.Why = RigIn(j.Hall) is { Length: > 0 } r ? $"{r} is in the Gigabay's aisle" : Passes(j.Hall, LoaderL, Map.Slots[j.Slot].L);
            if (j.Why.Length > 0) return;
        }
        if (j.Bay == "sbox") Go(Bridges[j.Hall], AisleOf(j.Hall), LoaderL, BoxHook(0.10 + BoxDeck), dt);
        if (j.Bay == "slift" && j.P <= 0 && !Go(Bridges[j.Hall], AisleOf(j.Hall), LoaderL, BoxHook(0.10 + BoxDeck), dt)) return;
        if (Finishing(j, dt)) return;
        if (j.Bay == "engines")
        {
            int n = EnginesOf(j.Booster), k = Math.Min(n - 1, (int)(j.P * n + 1e-6));
            j.Why = "";
            if (j.Engines.Count <= k)
            {
                bool vac = VacAt(j.Kind, k);
                if (Take(vac) is not { } e)
                {
                    if (Free(vac) < 0) Buy(-Free(vac), vac);
                    j.Why = $"waits for {(vac ? "a vacuum Raptor" : "Raptors")}: {Road.Count(q => q.Vac == vac) + Tug.Count(q => q.Vac == vac)} on their way";
                    return;
                }
                j.Engines.Add(e.No);
            }
            j.P = Math.Min((k + 1.0) / n, j.P + dt / BayTime(j));
            if (k < n - 1 || j.P < 1 - 1e-9) return;
            j.P = 1;
        }
        if (j.P < 1) { j.P = Math.Min(1, j.P + dt / Math.Max(0.1, BayTime(j))); if (j.P < 1) return; }
        switch (j.Bay)
        {
            case "take": j.Secs[0].P = 2; j.Stacked = 1; Next(j, "wait"); break;
            case "in": Next(j, j.Stacked == 0 ? "raise" : "lower"); if (j.Stacked == 0) j.Stacked = 1; break;
            case "lower": j.Stacked++; Next(j, "weld"); break;
            case "weld": Next(j, j.Stacked < j.Secs.Count ? "raise" : "free"); break;          // the finished stack stays on its last cart till the bridge crane has it
            case "free": break;
            case "hook": Next(j, "lift"); break;
            case "lift": foreach (PSection s in j.Secs) if (s.Where == "bay") s.P = 2; j.High = false; Next(j, "carry"); break;
            case "carry": Next(j, "down"); break;
            case "down": Tell($"{j.Name} stands in {PlaceName(j.Slot)}"); Next(j, Pieces(j.Kind) > 0 ? "fins" : "engines"); break;
            case "fins": Next(j, "engines"); j.P = Math.Min(1, j.Engines.Count / (double)EnginesOf(j.Booster)); break;
            case "raise":
                j.Secs[j.Stacked - 1].P = 2;                               // its cart may go
                Tell($"{j.Name}: {j.Secs[j.Stacked - 1].Code} is in the stack, {j.Up} of {j.Rings} rings");
                Next(j, "wait");
                break;
            case "engines":
                Tell($"{j.Name}: {j.Engines.Count} engines in"); Next(j, j.Sats > 0 && !j.Booster && !j.Aboard ? "sbox" : "out"); break;
            case "sbox": Next(j, "slift"); break;
            case "slift": Next(j, "sload"); break;
            case "sload": Tell($"{j.Name}: {j.Sats} satellites in the dispenser"); Next(j, "sdown"); break;
            case "sdown": Next(j, "sout"); break;
            case "sout": Next(j, "out"); break;
            case "out": if (HandOver(j) is { Length: > 0 } id) { Berths[j.Slot] = id; j.Slot = -1; j.Out = true; j.Cell = -1; Next(j, "gone"); } break;
        }
    }

    private static void Next(PJob j, string bay) { j.Bay = bay; j.P = 0; }

    // ------------------------------------------------------------------ told in words
    /// <summary>How far a vehicle is, 0..1, by the work of its parts.</summary>
    public double Done(PJob j)
    {
        if (j.Swap.Count > 0) return Changed(j);
        double all = 0, got = 0;
        foreach (PSection s in j.Secs)
        {
            int[] st = Stops[s.Row];
            for (int i = 0; i < st.Length; i++)
            {
                string k = Map.Find($"{s.Row}{st[i]}")!.Kind;
                double w = Skips(s, k) ? 0 : Work(k);
                all += w;
                if (s.Where != "hall" || i < s.At) got += w; else if (i == s.At && !s.Moving) got += w * Math.Min(1, s.P);
            }
            all += 90;
        }
        got += 90 * j.Stacked;
        if (j.Real.Length > 0) all = got = 0;
        int now = j.Out || j.Bay == "out" ? Last.Length : Array.IndexOf(Last, j.Bay);
        for (int i = 0; i < Last.Length; i++) { double t = j.Real.Length > 0 && Last[i][0] != 's' ? 0 : TimeOf(j, Last[i]); all += t; got += i < now ? t : i == now ? t * Math.Min(1, j.P) : 0; }
        return Math.Clamp(got / all, 0, 1);
    }

    /// <summary>What goes on with it now, in a few words.</summary>
    private static string Named(PSection s) => s.Nose ? "nose" : "section " + s.Code.Split(':')[0];
    public string Says(PJob j)
    {
        if (j.Slot < 0 && (j.Home < 0 || j.Cell < 0 && j.Bay == "wait")) return "waits for a free stacking cell";
        if (j.Swap.Count > 0) return SaysChange(j);
        int n = Math.Min(j.Stacked, j.Secs.Count - 1);
        switch (j.Bay)
        {
            case "take": return "the crane takes the nose";
            case "in": case "lower": return $"{Named(j.Secs[n])} goes under the stack";
            case "weld": return $"{Named(j.Secs[Math.Max(0, j.Stacked - 1)])} is welded on";
            case "raise": return "the stack is lifted";
            case "engines": return j.Why.Length > 0 ? j.Why : j.Engines.Count == 0 ? "ready for its engines" : $"engine {j.Engines.Count} of {EnginesOf(j.Booster)} goes in, number {j.Engines[^1]}";
            case "free": return j.Why.Length > 0 ? "stacked, waits: " + j.Why : "stacked: its hoist makes way for the big crane";
            case "hook": return "the big crane comes for it";
            case "lift": return "lifted off its cart";
            case "fins": { int k = Math.Min(Pieces(j.Kind), 1 + (int)(j.P * Pieces(j.Kind) + 1e-6)); return $"{(j.Booster ? "grid fin" : j.Kind == 1 ? "after flap" : "leg")} {k} of {Pieces(j.Kind)} is mounted"; }
            case "out": return "finished";
            case "sbox": return j.Why.Length > 0 ? j.Why : "the satellite loader drives in";
            case "slift": return "the loader's box goes up to the ship";
            case "sload": return $"satellite {Math.Min(j.Sats, 1 + (int)(j.P * j.Sats))} of {j.Sats} goes in";
            case "sdown": case "sout": return "the satellite loader leaves";
            case "carry": return j.Why.Length > 0 ? "hangs from the crane: " + j.Why : $"carried to its stand, {PlaceName(j.Slot).Replace("Gigabay ", "place ")}";
            case "down": return "set down on its stand";
        }
        PSection s = j.Secs[n];
        if (j.Why.Length > 0) return j.Why;
        return s.Where == "way" ? $"{Named(s)} on its way to the bay" : s.At < 0 ? "its first rings wait for a free station" : $"{Named(s)}: {Station(s, s.At).Name.ToLowerInvariant()}";
    }
}
