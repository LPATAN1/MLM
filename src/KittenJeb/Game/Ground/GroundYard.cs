using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace KittenJeb.Game.GroundCrew;

/// <summary>The last three belong to Massey's: the static-fire stand and the two for the cryo tests. (The saved games keep the numbers.)</summary>
internal enum StandKind { Low, Tall, Boost, Fire, ShipCryo, BoostCryo }

/// <summary>Where Massey's is (tools/masseys/plan.py, net2.py): its origin in metres east and north of Pad 2, its three places. Without KSA: the benches use it.</summary>
internal static class MasseyAt
{
    public const double E0 = -9185.28, N0 = -5185.30;
    public const string Fire = "MFIRE", Ship = "MSHIP", Boost = "MBOOST";
    public static bool Is(string? spot) => spot is Fire or Ship or Boost;
    /// <summary>The middle of the static-fire stand, the axis of trench and tower.</summary>
    public static readonly Pt Mount = new(E0 - 69.0, N0 - 81.5);
}

/// <summary>A transport stand: on its own legs, or on a transporter's decks.</summary>
internal sealed class Stand
{
    public int Id { get; set; }
    public StandKind Kind { get; set; }
    public string Name { get; set; } = "";
    public double E { get; set; }
    public double N { get; set; }
    /// <summary>Heading, rad, east towards north.</summary>
    public double H { get; set; }
    /// <summary>How far its legs are off the ground (m).</summary>
    public double Up { get; set; }
    /// <summary>The place it stands in, "" on the way or left somewhere by hand.</summary>
    public string Spot { get; set; } = "";
    /// <summary>The vehicle on it, and its turn about its axis from the stand's heading.</summary>
    public string Load { get; set; } = "";
    public double Turn { get; set; }
    [JsonIgnore] public Pt At { get => new(E, N); set { E = value.E; N = value.N; } }
    [JsonIgnore] public bool ForShip => Kind is not (StandKind.Boost or StandKind.BoostCryo);
    /// <summary>One of Massey's: only for the tests, its home is there.</summary>
    [JsonIgnore] public bool ForTest => Kind is StandKind.Fire or StandKind.ShipCryo or StandKind.BoostCryo;
    [JsonIgnore] public string Home => Kind switch { StandKind.Fire => MasseyAt.Fire, StandKind.ShipCryo => MasseyAt.Ship, StandKind.BoostCryo => MasseyAt.Boost, _ => "" };
    /// <summary>Where the vehicle's base rests, over the ground (tools/starfactory/model.py SEAT).</summary>
    [JsonIgnore] public double Seat => (Kind switch { StandKind.Low => 3.80, StandKind.Tall => 8.20, StandKind.Fire => 7.50, StandKind.ShipCryo => 6.60, _ => 6.20 }) + Up;
}

internal enum JobStage { ToStand, Lift, Carry, Gate, Lower, Hold, ToPlace }

/// <summary>What a transporter is doing: fetch a stand, carry it to a place (or only drive to one).</summary>
internal sealed class RigJob
{
    public int Stand { get; set; } = -1;
    public string To { get; set; } = "";
    public JobStage Stage { get; set; }
    /// <summary>Metres done of the present way.</summary>
    public double S { get; set; }
    /// <summary>Where the present way began (E, N, heading, under something): the same way is worked out again after a load.</summary>
    public double[]? From { get; set; }
    [JsonIgnore] public List<Pt>? Path;
    /// <summary>What stood about when its way was laid out (E, N, heading, transporter, stand): the same headings are worked out again after a load.</summary>
    public double[][]? Others { get; set; }
    /// <summary>Its heading at each metre: either end first, sideways where that is quicker than turning (GroundNet.Plan).</summary>
    [JsonIgnore] public double[] Head = Array.Empty<double>();
    /// <summary>The metres where it stops and goes on the other way.</summary>
    [JsonIgnore] public List<int> Stops = new();
    public bool Waiting { get; set; }
    [JsonIgnore] public double Look;
    /// <summary>Who set off first: the later one keeps clear of the whole way the earlier one still has to go (one behind the other on the road, never face to face).</summary>
    public int Seq { get; set; }
    /// <summary>The metre it may go to now, and the transporter that stands in its way there (-1 none).</summary>
    [JsonIgnore] public double Room = double.NaN;
    [JsonIgnore] public int By = -1;
    /// <summary>The heading its stand must have at the end (null: either end first): what hangs from the arms hangs one way round.</summary>
    public double? EndH { get; set; }
    /// <summary>What it waits for.</summary>
    [JsonIgnore] public string For = "";
    /// <summary>A place it stands aside at first, when all of them were waiting for one another ("" none), and the seconds it has waited.</summary>
    public string Via { get; set; } = "";
    [JsonIgnore] public double Stood;
}

/// <summary>A transporter: two trains of self-propelled trailers driven as one.</summary>
internal sealed class Rig
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public double E { get; set; }
    public double N { get; set; }
    public double H { get; set; }
    /// <summary>Decks: 0 down (1.30 m), 1 up (1.50 m, the stand's legs 0.15 m off the ground).</summary>
    public double Deck { get; set; }
    /// <summary>The stand on its decks, -1 none.</summary>
    public int Stand { get; set; } = -1;
    public RigJob? Job { get; set; }
    /// <summary>Driven by hand.</summary>
    [JsonIgnore] public bool Manual;
    [JsonIgnore] public double V, Side, Yaw;          // m/s ahead and to the left, rad/s: what the wheels are drawn by
    [JsonIgnore] public double Rolled;                 // metres its wheels have turned
    [JsonIgnore] public string Say = "";
    [JsonIgnore] public Pt At { get => new(E, N); set { E = value.E; N = value.N; } }
    [JsonIgnore] public double DeckTop => 1.30 + 0.20 * Deck;
}

/// <summary>
/// The transporters and stands of Starbase and what they do (user 12-26: "que funcionen a la perfección"): on known lanes, one never in another's way,
/// turning as real ones do (every wheel steers, they can turn on the spot). Pure logic, tested outside the game.
/// </summary>
internal sealed class GroundYard
{
    public const double DeckLow = 1.30, Beam = 1.35, VLoaded = 1.3, VEmpty = 2.2, Accel = 0.25, KeepApart = 30;
    public const double HalfLength = 12.6, TrainHalf = 4.9, StandHalf = 7.7;
    public List<Rig> Rigs { get; set; } = new();
    public List<Stand> Stands { get; set; } = new();
    /// <summary>1 real pace, 3, 10: only the transporters go faster.</summary>
    public int Pace { get; set; } = 1;

    [JsonIgnore] public GroundNet Net = null!;
    /// <summary>May the transporter go in under this tower now (its arms are open and out of the way).</summary>
    [JsonIgnore] public Func<string, bool> GateOpen = _ => true;
    [JsonIgnore] public Action<string> Tell = _ => { };

    public static GroundYard Fresh(GroundNet net)
    {
        var y = new GroundYard { Net = net };
        void S(int id, StandKind k, string name, string spot) { Spot s = net.Find(spot)!; y.Stands.Add(new Stand { Id = id, Kind = k, Name = name, E = s.At.E, N = s.At.N, H = s.Head, Spot = spot }); }
        S(0, StandKind.Low, "Ship stand 1", "Y1"); S(1, StandKind.Tall, "Ship stand 2", "Y5"); S(2, StandKind.Boost, "Booster stand 1", "Y3"); S(3, StandKind.Boost, "Booster stand 2", "Y6");
        S(4, StandKind.Low, "Ship stand 3", "F2"); S(5, StandKind.Boost, "Booster stand 3", "F4");
        void R(int id, int stand) { Stand s = y.Stands[stand]; y.Rigs.Add(new Rig { Id = id, Name = $"SPMT {id + 1}", E = s.E, N = s.N, H = s.H }); }
        R(0, 0); R(1, 1); R(2, 4);
        y.Settle();
        y.Enlist();
        return y;
    }

    /// <summary>Two transporters for the pads and two for the factory (user 12-27: "hay que tener 2 SPMT en la zona de producción"); a game begun with three gets its fourth there.</summary>
    public const int Fleet = 4;

    /// <summary>Massey's three stands at their places (user 12-28), also in a game begun before there was a Massey's.</summary>
    private void Settle()
    {
        foreach (var (k, name, spot) in new[] { (StandKind.Fire, "Static-fire stand", MasseyAt.Fire), (StandKind.ShipCryo, "Ship cryo stand", MasseyAt.Ship), (StandKind.BoostCryo, "Booster cryo stand", MasseyAt.Boost) })
            if (!Stands.Exists(s => s.Kind == k) && Net.Find(spot) is { } p) Stands.Add(new Stand { Id = Stands.Max(s => s.Id) + 1, Kind = k, Name = name, E = p.At.E, N = p.At.N, H = p.Head, Spot = spot });
    }

    public void Enlist()
    {
        Settle();
        // a fifth one waits at Massey's: the stand that is wanted at the Gigabay can set off at once
        if (Rigs.Count == Fleet && Net.Spots.Find(p => p.Kind == "wait" && FreeSpot(p)) is { } m) { int id = Rigs.Max(r => r.Id) + 1; Rigs.Add(new Rig { Id = id, Name = $"SPMT {id + 1}", E = m.At.E, N = m.At.N, H = m.Head }); Tell($"SPMT {id + 1} waits at Massey's"); }
        while (Rigs.Count < Fleet)
        {
            bool Alone(Pt p) => !Rigs.Exists(r => (r.At - p).Len < 16);
            int id = Rigs.Max(r => r.Id) + 1;
            Rig n = new() { Id = id, Name = $"SPMT {id + 1}" };
            // under an empty stand that waits there, like the others, or on a free place; never in the Gigabay's aisle
            if (Stands.Find(s => Net.Find(s.Spot) is { Kind: "factory" } p && s.Load.Length == 0 && Carrier(s) == null && Doing(s) == null && Alone(s.At)) is { } st) { n.At = st.At; n.H = st.H; }
            else if (Net.Spots.Find(p => p.Kind == "factory" && FreeSpot(p)) is { } f) { n.At = f.At; n.H = f.Head; }
            else if (Net.Spots.Find(p => p.Kind == "yard" && FreeSpot(p)) is { } g) { n.At = g.At; n.H = g.Head; }
            else return;
            Rigs.Add(n);
            Tell($"{n.Name} is new");
            if (Rigs.Count == Fleet) { Enlist(); return; }
        }
    }

    /// <summary>After a load: nothing impossible kept, the ways worked out again.</summary>
    public bool Mend()
    {
        if (Rigs.Count == 0 || Stands.Count == 0) return false;
        foreach (var a in Rigs) if (!double.IsFinite(a.E + a.N + a.H + a.Deck)) return false;
        foreach (var a in Stands) if (!double.IsFinite(a.E + a.N + a.H + a.Up + a.Turn)) return false;
        foreach (Rig r in Rigs)
        {
            if (Get(r.Stand) == null) r.Stand = -1;
            if (r.Job != null && (r.Job.To.Length > 0 && Net.Find(r.Job.To) == null || r.Job.Stand >= 0 && Get(r.Job.Stand) == null)) r.Job = null;
            if (r.Job != null && Net.Find(r.Job.Via ??= "") == null) r.Job.Via = "";
        }
        // a place that moved since the game was saved (12-27: the ones beside the towers): what stands on it goes along
        foreach (Stand s in Stands)
        {
            if (Net.Find(s.Spot) is not { } p || (p.At - s.At).Len < 0.05 || (p.At - s.At).Len > (p.Kind is "factory" or "bay" ? 1e4 : 25) || Rigs.Exists(r => r.Job?.Stand == s.Id && r.Job.Stage != JobStage.Hold)) continue;
            Pt was = s.At;
            double h = Math.Abs(Wrap(s.H - p.Head)) < Math.PI / 2 ? p.Head : Wrap(p.Head + Math.PI);
            foreach (Rig r in Rigs) if (r.Stand == s.Id || r.Job == null && r.Stand < 0 && (r.At - was).Len < 0.5) { r.E = p.At.E; r.N = p.At.N; r.H = Math.Abs(Wrap(r.H - h)) < Math.PI / 2 ? h : Wrap(h + Math.PI); }
            s.E = p.At.E; s.N = p.At.N; s.H = h;
        }
        if (Pace is not (1 or 3 or 10)) Pace = 1;
        return true;
    }

    public Stand? Get(int id) => Stands.Find(s => s.Id == id);
    public Rig? Carrier(Stand s) => Rigs.Find(r => r.Stand == s.Id);
    public Rig? Under(Stand s) => Carrier(s) ?? Rigs.Find(r => r.Job == null && (r.At - s.At).Len < 0.5 && r.Stand < 0);
    public Stand? In(string spot) => Stands.Find(s => s.Spot == spot);
    public Stand? With(string vehicle) => vehicle.Length == 0 ? null : Stands.Find(s => s.Load == vehicle);
    /// <summary>The job that has this stand, or this place as its end.</summary>
    public Rig? Doing(Stand s) => Rigs.Find(r => r.Job?.Stand == s.Id);
    public Rig? Bound(string spot) => Rigs.Find(r => r.Job?.To == spot);

    public bool FreeSpot(Spot s, Rig? but = null) =>
        !Stands.Any(x => (x.At - s.At).Len < 16 && !(but != null && but.Stand == x.Id)) && !Rigs.Any(r => r != but && (r.Job?.To == s.Id || r.Job?.Via == s.Id || (r.At - s.At).Len < 16));

    /// <summary>A free place of a kind, the nearest to a point.</summary>
    public Spot? Free(string kind, Pt near) => Net.Spots.Where(s => s.Kind == kind && FreeSpot(s)).OrderBy(s => (s.At - near).Len).FirstOrDefault();

    // ------------------------------------------------------------------ orders
    /// <summary>A stand, with what is on it, to a place. "" when it goes, else why not.</summary>
    public string Send(Stand s, string to, double? endH = null)
    {
        if (Net.Find(to) is not { } at) return "no such place";
        if (s.Spot == to && Carrier(s) == null) return $"{s.Name} is there already";
        if (WrongPlace(s, at) is { Length: > 0 } no) return no;
        Rig? r = Carrier(s) ?? Doing(s);
        if (r is { Job: { Stage: not JobStage.Hold } j }) return j.Stand == s.Id ? $"{s.Name} is on its way to {PlaceName(j.To)}" : $"{r.Name} is at work";
        if (!FreeSpot(at, r)) return $"{PlaceName(to)} is taken";
        r ??= Under(s) ?? Rigs.Where(x => x.Job == null && !x.Manual && x.Stand < 0 && (s.ForTest || x.E > -5000)).OrderBy(x => (x.At - s.At).Len).FirstOrDefault();
        if (r == null) return "no transporter is free";
        if (Rigs.Find(x => x != r && (x.At - s.At).Len < 12) is { } o) return $"{o.Name} still stands under it";
        if (r.Manual) return $"{r.Name} is driven by hand";
        r.Job = new RigJob { Stand = s.Id, To = to, EndH = endH, Stage = r.Stand == s.Id ? r.Deck >= 1 ? JobStage.Carry : JobStage.Lift : (r.At - s.At).Len < 0.5 ? JobStage.Lift : JobStage.ToStand };
        Tell($"{r.Name}: {s.Name} to {PlaceName(to)}");
        return "";
    }

    /// <summary>Massey's places are for its own stands, and those go nowhere else but into the Gigabay: they are too wide for the towers and the yard's rows.</summary>
    public static string WrongPlace(Stand s, Spot to) =>
        to.Kind == "wait" ? "only transporters wait there"
        : to.Kind == "test" && s.Home != to.Id ? "Massey's has its own stands"
        : s.ForTest && s.Home != to.Id && to.Kind != "bay" ? $"{s.Name} only goes between Massey's and the Gigabay" : "";

    /// <summary>An empty transporter to a place.</summary>
    public string SendRig(Rig r, string to)
    {
        if (Net.Find(to) is not { } at) return "no such place";
        if (r.Job != null || r.Manual) return $"{r.Name} is at work";
        if (r.Stand >= 0) return Send(Get(r.Stand)!, to);
        if (!FreeSpot(at, r)) return $"{PlaceName(to)} is taken";
        r.Job = new RigJob { To = to, Stage = JobStage.ToPlace };
        return "";
    }

    /// <summary>Stop where it is. What it carries stays on its decks.</summary>
    public void Halt(Rig r)
    {
        if (r.Job is { Stage: JobStage.Lift or JobStage.Lower }) return;
        r.Job = null; r.V = r.Side = r.Yaw = 0; r.Say = "";
    }

    public string PlaceName(string id) => id switch { "PAD2" => "Pad A", "PAD1" => "Pad B", "F1" => "the Gigabay's first aisle", "F6" => "the Gigabay's second aisle", MasseyAt.Fire => "Massey's static-fire trench", MasseyAt.Ship => "Massey's ship cryo place", MasseyAt.Boost => "Massey's booster cryo place", _ => id.StartsWith("MP", StringComparison.Ordinal) ? "Massey's" : Net.Find(id)?.Kind == "factory" ? $"Factory {id[1..]}" : $"Yard {id[1..]}" };

    // ------------------------------------------------------------------ time
    public void Step(double dt)
    {
        if (!(dt > 0)) return;
        dt = Math.Min(dt, 7200);
        // nothing moves: nothing to compute
        if (Rigs.All(r => r.Job == null || r.Job.Stage == JobStage.Hold)) { foreach (Rig r in Rigs) if (!r.Manual) r.V = r.Side = r.Yaw = 0; return; }
        double t = dt * Pace, h = Math.Clamp(t / 40, 0.05, 1.0);
        for (; t > 1e-9; t -= h) { double q = Math.Min(h, t); foreach (Rig r in Rigs) if (r.Job != null && (!r.Manual || r.Job.Stage is JobStage.Lift or JobStage.Lower)) One(r, r.Job, q); }
    }

    /// <summary>How far before its end a way has its gate: a tower's arms, the Gigabay's door (F1 is deep in its aisle).</summary>
    public static bool Dock(string? spot) => spot is "F1" or "F6";
    private static double GateM(string spot) => Dock(spot) ? 145 : GroundNet.Lane;
    private bool Shut(string? spot) => Net.Find(spot ?? "") is { } p && (p.Kind is "slot" or "bay" || p.Id == MasseyAt.Fire) && !GateOpen(p.Id);

    private void One(Rig r, RigJob j, double dt)
    {
        Stand? s = Get(j.Stand);
        // parked in one of the Gigabay's aisles: it does not set off under what hangs from the crane
        if (NotOff(j) && Net.Spots.Find(p => Dock(p.Id) && (p.At - r.At).Len < 3) is { } dock && Shut(dock.Id)) { r.V = r.Side = r.Yaw = 0; r.Say = "waits for the crane of the Gigabay"; return; }
        switch (j.Stage)
        {
            case JobStage.ToStand:
                if (s == null) { r.Job = null; return; }
                if (r.Deck > 0) { r.Deck = Math.Max(0, r.Deck - dt / 5); return; }
                if (Travel(r, j, s.At, s.H, Net.Find(s.Spot)?.Node, dt, (Dock(s.Spot) || s.Spot == MasseyAt.Fire) && Shut(s.Spot) ? GateM(s.Spot) : 0)) { Arrived(r, j); j.Stage = JobStage.Lift; }
                r.Say = j.Waiting || Behind(r) ? $"waits for {j.For} to clear the way" : $"to {s.Name}";
                return;
            case JobStage.Lift:
                if (s == null) { r.Job = null; return; }
                r.V = r.Side = r.Yaw = 0;
                if (Dock(s.Spot) && j.To.Length > 0 && r.Deck <= 0 && Shut(s.Spot)) { r.Say = "waits for the crane of the Gigabay"; return; }
                // exactly under it, along it
                double k = Math.Min(1, dt / 1.5);
                r.At += (s.At - r.At) * k; r.H += Half(s.H - r.H) * k;
                r.Deck = Math.Min(1, r.Deck + dt / 8);
                s.Up = Math.Max(0, r.DeckTop - Beam);
                r.Say = $"lifts {s.Name}";
                if (r.Deck < 1) return;
                r.At = s.At; r.H = s.H + Math.Round((r.H - s.H) / Math.PI) * Math.PI;
                r.Stand = s.Id; s.Up = 0.15; s.Spot = ""; j.Path = null; j.From = null; j.Stage = JobStage.Carry;
                if (j.To.Length == 0) { r.Job = null; r.Say = ""; }          // taken by hand: driven by hand
                return;
            case JobStage.Carry:
            case JobStage.Gate:
            case JobStage.ToPlace:
                Spot to = Net.Find(j.To)!;
                double gate = Shut(to.Id) ? GateM(to.Id) : 0;
                bool there = Travel(r, j, to.At, to.Head, to.Node, dt, gate);
                if (s != null) Follow(r, s);
                r.Say = j.Waiting || Behind(r) ? $"waits for {j.For} to clear the way" : gate > 0 && r.V == 0 && Left(r, j) < gate + 1 ? to.Kind == "slot" ? $"waits for the arms of {PlaceName(j.To)}" : to.Id == MasseyAt.Fire ? "waits for the leaves over the trench" : "waits at the Gigabay's door" : $"to {PlaceName(j.To)}";
                if (!there) return;
                Arrived(r, j);
                if (s == null) { r.Job = null; r.Say = ""; return; }
                Follow(r, s); s.Spot = j.To;
                j.Stage = to.Kind == "slot" ? JobStage.Hold : JobStage.Lower;
                Tell($"{r.Name}: {s.Name} at {PlaceName(j.To)}");
                return;
            case JobStage.Hold:
                r.V = r.Side = r.Yaw = 0; r.Say = $"holds {s?.Name} at {PlaceName(j.To)}";
                return;
            case JobStage.Lower:
                r.Deck = Math.Max(0, r.Deck - dt / 8);
                if (s != null) s.Up = Math.Max(0, r.DeckTop - Beam);
                r.Say = $"sets {s?.Name} down";
                if (r.Deck > 0) return;
                if (s != null) s.Up = 0;
                r.Stand = -1; r.Job = null; r.Say = "";
                return;
        }
    }

    private static void Arrived(Rig r, RigJob j) { r.V = r.Side = r.Yaw = 0; j.Path = null; j.From = null; j.S = 0; }

    /// <summary>The stand and what is on it go with the decks.</summary>
    public static void Follow(Rig r, Stand s) { double was = s.H; s.At = r.At; s.H = r.H + Math.Round((was - r.H) / Math.PI) * Math.PI; s.Up = Math.Max(0, r.DeckTop - Beam); }

    public double Left(Rig r, RigJob j) => j.Path == null ? double.PositiveInfinity : j.Path.Count - 1 - j.S;

    /// <summary>The way goes on to its end. True: there, and turned as it should be.</summary>
    private bool Travel(Rig r, RigJob j, Pt to, double toHead, string? node, double dt, double gate)
    {
        if (j.Via.Length > 0)
        {
            if (Net.Find(j.Via) is { } v && !Go(r, j, v.At, v.Head, v.Node, dt, 0)) return false;
            j.Via = ""; j.Path = null; j.From = null; j.Stood = 0; j.Look = 20;          // there: the others have a while to go, then on to where it was sent
            return false;
        }
        return Go(r, j, to, toHead, node, dt, gate);
    }

    /// <summary>
    /// An idle one stands where this one has to pass: it goes to the nearest free place that is not on that way. Under the ship's cryo stand its ends reach into the lane of the static-fire
    /// stand, which stood aside for it, tried again and stood aside, for ever (user 12-28: "se quedan dando tumbos").
    /// </summary>
    private void MakeWay(Rig o, Rig r, RigJob j)
    {
        foreach (Spot s in Net.Spots.Where(s => s.Kind is not ("slot" or "bay" or "test") && s.Id != j.To && FreeSpot(s, o)).OrderBy(s => (s.At - o.At).Len))
        {
            if (Meets(j.Path!, j.Head, r.Stand >= 0, s.At, s.Head, true, false, 1)) continue;
            if (SendRig(o, s.Id).Length == 0) { Tell($"{o.Name} makes way for {r.Name}, to {PlaceName(s.Id)}"); return; }
        }
    }

    /// <summary>Nobody moves and each waits for another: one goes to a free place out of the others' ways, and on from there afterwards.</summary>
    private void StandAside(Rig r, RigJob j)
    {
        foreach (Spot s in Net.Spots.Where(s => s.Kind is not ("slot" or "bay" or "test") && s.Id != j.To && FreeSpot(s, r)).OrderBy(s => (s.At - r.At).Len))
        {
            if (Rigs.Any(o => o != r && o.Job is { Path: { } his } q && Meets(his, q.Head, o.Stand >= 0, s.At, s.Head, true, r.Stand >= 0, 1))) continue;
            string? from = Net.Spots.Find(q => (q.At - r.At).Len < 0.5)?.Node;
            var way = Net.Way(r.At, r.H, Stands.Any(q => q.Id != r.Stand && (q.At - r.At).Len < 18), s.At, s.Head, s.Node, from);
            if (way == null || way.Count < 2) continue;
            double[] off = Net.Plan(way, r.H, r.Stand >= 0 ? 7.4 : 0, s.Head, null, Standing(r, j, r.At));
            if (Rigs.Any(o => o != r && Meets(way, off, r.Stand >= 0, o.At, o.H, true, o.Stand >= 0, 1)) || Stands.Any(q => q.Id != r.Stand && (q.At - r.At).Len > 1 && Carrier(q) == null && Meets(way, off, r.Stand >= 0, q.At, q.H, false, true, 1))) continue;
            j.Via = s.Id; j.Path = null; j.From = null; j.Look = 0; j.Stood = 0;
            Tell($"{r.Name} stands aside at {PlaceName(s.Id)} for {j.For}");
            return;
        }
        j.Stood = 0;          // none now: asked again in a minute
    }

    private bool Go(Rig r, RigJob j, Pt to, double toHead, string? node, double dt, double gate)
    {
        if (j.Path == null)
        {
            r.V = 0;
            if ((r.At - to).Len < 0.05) return Turn(r, toHead, dt);
            bool again = j.From is { Length: 4 } && double.IsFinite(j.From[0] + j.From[1] + j.From[2]);
            if (!again) j.From = new[] { r.E, r.N, r.H, Stands.Any(s => s.Id != r.Stand && (s.At - r.At).Len < 18) ? 1.0 : 0 };
            Pt began = new(j.From![0], j.From[1]); double h = j.From[2];
            string? from = Net.Spots.Find(s => (s.At - began).Len < 0.5)?.Node;
            var way = Net.Way(began, h, j.From[3] > 0, to, toHead, node, from);
            if (way == null || way.Count < 2) { Tell($"{r.Name}: no way to there"); r.Job = null; return false; }
            if (again && (On(way, j.S) - r.At).Len > 1) { j.From = null; return false; }          // moved since: a new one
            j.Path = way;
            if (!again) { j.S = 0; j.Waiting = true; j.Others = Standing(r, j, began).ToArray(); }
            double? exact = j.EndH is { } eh && j.Via.Length == 0 && Get(r.Stand) is { } st ? eh - (st.H - r.H) : null;
            j.Head = Net.Plan(way, h, r.Stand >= 0 ? 7.4 : 0, toHead, exact, j.Others ?? Array.Empty<double[]>());
            j.Stops = GroundNet.Cusps(way);
        }
        if (j.Waiting)
        {
            r.V = 0; r.Yaw = 0;
            if ((j.Look -= dt) > 0) return false;
            j.Look = 4;
            if (InTheWay(r, j))
            {
                // what was in its way when it laid out its headings may have gone, or come: laid out anew
                if (Standing(r, j, r.At) is { } now && !Same(now, j.Others)) { j.Path = null; j.From = null; j.Stood += 4; return false; }
                if (j.Via.Length > 0) { j.Via = ""; j.Path = null; j.From = null; return false; }
                Rig? there = Rigs.Find(o => o != r && o.Name == j.For);
                if (there is { Job: null, Manual: false, Stand: < 0 }) { MakeWay(there, r, j); return false; }
                if (there?.Job == null) return false;          // a stand on its legs, one driven by hand: they do not go by themselves, and standing aside for them is of no use
                if ((j.Stood += 4) >= 60 && Rigs.TrueForAll(o => o.Job == null || o.V == 0 && o.Yaw == 0 && (o.Job.Stage == JobStage.Hold || o.Job.Waiting || Behind(o)))) StandAside(r, j);
                return false;
            }
            j.Stood = 0;
            j.Waiting = false; j.Look = 0; j.Room = double.NaN;
            j.Seq = 1 + Rigs.Max(o => o != r && o.Job is { Waiting: false } q ? q.Seq : 0);
            foreach (Rig o in Rigs) if (o != r && o.Job is { Waiting: false, Path: not null } q && q.By == r.Id) q.Seq = j.Seq + 1;          // it stands and waits for this one: now it lets it by
        }
        double len = j.Path.Count - 1, end = gate > 0 ? Math.Max(j.S, len - gate) : len;
        if ((gate <= 0 || len - j.S < gate - 1) && len - j.S <= 1e-6) { r.V = r.Side = 0; return Turn(r, toHead, dt); }
        if ((j.Look -= dt) <= 0 || !(j.Room - j.S > 3)) { j.Look = 0.5; j.Room = RoomFor(r, j, 60); }
        end = Math.Min(end, Math.Max(j.S, j.Room));
        bool loaded = r.Stand >= 0;
        double yawMax = (loaded ? 3.0 : 5.0) * Math.PI / 180;
        double err = Wrap(HeadAt(j, j.S) - r.H);
        double top = (loaded ? VLoaded : VEmpty) * Math.Clamp(1 - (Math.Abs(err) * 180 / Math.PI - 2) / 7, 0, 1);
        top = Math.Min(top, Math.Sqrt(2 * Accel * Math.Max(0, end - j.S)) + 0.004);
        foreach (int q in j.Stops) if (q > j.S) { top = Math.Min(top, Math.Sqrt(2 * Accel * (q - j.S)) + 0.1); break; }
        double v = Math.Sqrt(r.V * r.V + r.Side * r.Side);
        v = v < top ? Math.Min(top, v + Accel * dt) : Math.Max(top, v - 2 * Accel * dt);
        double ds = Math.Min(v * dt, Math.Max(0, end - j.S));
        if (end - j.S < 0.004) { ds = end - j.S; v = 0; }
        j.S += ds;
        double turn = Math.Clamp(err, -yawMax * dt, yawMax * dt);
        r.H += turn; r.Yaw = dt > 0 ? turn / dt : 0;
        r.At = On(j.Path, j.S);
        // on a bend the middle goes along the line while the train points a little off it: the wheels crab
        double off = Wrap(Tangent(j.Path, j.S) - r.H);
        r.V = v * Math.Cos(off); r.Side = v * Math.Sin(off); r.Rolled += ds * Math.Sign(r.V == 0 ? 1 : r.V);
        if (len - j.S > 1e-6) return false;
        r.V = r.Side = 0;
        return Turn(r, toHead, dt);
    }

    /// <summary>Its heading on its way after so many metres.</summary>
    private static double HeadAt(RigJob j, double s) { s = Math.Clamp(s, 0, j.Head.Length - 1); int i = Math.Min((int)s, j.Head.Length - 2); return j.Head[i] + (j.Head[i + 1] - j.Head[i]) * (s - i); }

    /// <summary>What stands about now and stays, but its own: idle transporters and stands on their legs.</summary>
    private List<double[]> Standing(Rig r, RigJob j, Pt began)
    {
        var l = new List<double[]>();
        foreach (Rig o in Rigs) if (o != r && (o.Job == null || o.Job.Stage == JobStage.Hold)) l.Add(new[] { o.E, o.N, o.H, 1.0, o.Stand >= 0 ? 1 : 0 });
        foreach (Stand s in Stands) if (s.Id != r.Stand && s.Id != j.Stand && (s.At - began).Len > 1 && Carrier(s) == null) l.Add(new[] { s.E, s.N, s.H, 0.0, 1 });
        return l;
    }
    private static bool Same(List<double[]> a, double[][]? b) => b != null && a.Count == b.Length && a.Zip(b).All(q => q.First.Zip(q.Second).All(w => Math.Abs(w.First - w.Second) < 0.01));

    // ------------------------------------------------------------------ by hand
    /// <summary>One moment of driving by hand: the speeds asked for (ahead, to the left, turning). It speeds up as a real one and stops at what it would touch.</summary>
    public void Drive(Rig r, double ahead, double left, double turn, double dt)
    {
        if (r.Job != null) return;
        dt = Math.Clamp(dt, 0, 0.1);
        double top = r.Stand >= 0 ? VLoaded : VEmpty, y = (r.Stand >= 0 ? 3.0 : 5.0) * Math.PI / 180;
        static double To(double x, double want, double by) => x + Math.Clamp(want - x, -by, by);
        r.V = To(r.V, ahead * top, (ahead == 0 ? 3 : 1.5) * Accel * Math.Max(1, Math.Max(Math.Abs(ahead), Math.Abs(r.V) / top)) * dt);
        r.Side = To(r.Side, left * top * 0.6, (left == 0 ? 3 : 1.5) * Accel * dt);
        r.Yaw = To(r.Yaw, turn * y, y * 1.5 * dt);
        r.Say = "";
        if (r.V == 0 && r.Side == 0 && r.Yaw == 0) return;
        double h = r.H + r.Yaw * dt; Pt f = Pt.Dir(h), at = r.At + f * (r.V * dt) + new Pt(-f.N, f.E) * (r.Side * dt);
        // going in under a stand almost in line: the wheels bring it into line
        if (r.Stand < 0 && r.Deck <= 0.01 && Stands.Find(q => Carrier(q) == null && (q.At - at).Len < 26 && Math.Abs(Half(h - q.H)) < 0.14) is { } into)
        {
            Pt f2 = Pt.Dir(into.H), d = at - into.At, side = new(-f2.N, f2.E);
            double lat = d.E * side.E + d.N * side.N, k = Math.Min(1, Math.Abs(r.V) * dt * 0.25);
            if (Math.Abs(lat) < 2.5) { at -= side * (lat * k); h += Half(into.H - h) * k; }
        }
        if (Hits(r, at, h) is { } what && !(Hits(r, r.At, r.H) != null && Clear(r, at, h) >= Clear(r, r.At, r.H))) { r.V = r.Side = r.Yaw = 0; r.Say = $"stopped: {what}"; return; }
        r.At = at; r.H = h; r.Rolled += r.V * dt;
        if (Get(r.Stand) is { } s) Follow(r, s);
    }

    /// <summary>What a transporter would touch there, null nothing.</summary>
    private string? Hits(Rig r, Pt at, double h)
    {
        foreach (Pt p in Outline(at, h, r.Stand >= 0 ? 7.4 : 0)) if (Net.Free(p) < 0.35) return "no way through there";
        foreach (Rig o in Rigs) if (o != r && Touch(at, h, true, r.Stand >= 0, o.At, o.H, true, o.Stand >= 0, 0.6)) return o.Name;
        foreach (Stand s in Stands)
            if (s.Id != r.Stand && Carrier(s) == null && !Under(r, s, at, h) && Touch(at, h, true, r.Stand >= 0, s.At, s.H, false, true, 0.3)) return s.Name;
        return null;
    }

    private double Clear(Rig r, Pt at, double h)
    {
        double d = Outline(at, h, r.Stand >= 0 ? 7.4 : 0).Min(p => Net.Free(p));
        foreach (Rig o in Rigs) if (o != r) d = Math.Min(d, (o.At - at).Len / 4);
        foreach (Stand s in Stands) if (s.Id != r.Stand) d = Math.Min(d, (s.At - at).Len / 4);
        return d;
    }

    /// <summary>In line with a stand, empty and with its decks down: it goes in between the legs.</summary>
    private static bool Under(Rig r, Stand s, Pt at, double h)
    {
        Pt d = at - s.At, f = Pt.Dir(s.H);
        return r.Stand < 0 && r.Deck <= 0.01 && Math.Abs(Half(h - s.H)) < 6 * Math.PI / 180 && Math.Abs(d.N * f.E - d.E * f.N) < 1.0;
    }

    /// <summary>The stand it could lift where it is.</summary>
    public Stand? Above(Rig r) => r.Stand >= 0 ? null : Stands.Find(s => Carrier(s) == null && Doing(s) == null && (s.At - r.At).Len < 1.5 && Under(r, s, r.At, r.H));

    /// <summary>By hand: take the stand it is under, or set down the one it carries. "" done, else why not.</summary>
    public string TakeOrSet(Rig r)
    {
        if (r.Job != null) return $"{r.Name} is at work";
        r.V = r.Side = r.Yaw = 0;
        if (r.Stand >= 0) { r.Job = new RigJob { Stand = r.Stand, Stage = JobStage.Lower }; Stand s = Get(r.Stand)!; s.Spot = Net.Spots.Find(p => p.Kind != "slot" && (p.At - s.At).Len < 0.6 && Math.Abs(Half(p.Head - s.H)) < 0.05)?.Id ?? ""; return ""; }
        if (Above(r) is not { } a) return "drive in under a stand first, in line with it";
        r.Job = new RigJob { Stand = a.Id, Stage = JobStage.Lift };
        return "";
    }

    /// <summary>On the spot to a heading, either way round.</summary>
    private static bool Turn(Rig r, double to, double dt)
    {
        double e = Half(to - r.H), m = 3 * Math.PI / 180 * dt, t = Math.Clamp(e, -m, m);
        r.H += t; r.Yaw = dt > 0 ? t / dt : 0;
        if (Math.Abs(e) > 1e-4) return false;
        r.Yaw = 0;
        return true;
    }

    /// <summary>Another one moving where this way goes, or something standing in it: it waits. One that moves never waits for one that waits.</summary>
    private bool InTheWay(Rig r, RigJob j)
    {
        var way = j.Path!;
        foreach (Rig o in Rigs)
        {
            if (o == r) continue;
            if (o.Job is { Waiting: false, Path: null, From: not null }) return true;          // just loaded: its way is worked out in a moment
            if (o.Job is { Waiting: false, Path: not null } his && his.By != r.Id)
            {
                // where it will stand in the end must leave the way free
                double h = his.Stage == JobStage.ToStand && Get(his.Stand) is { } t ? t.H : Net.Find(his.To)?.Head ?? o.H;
                if (Net.Find(his.Via) is { } aside) h = aside.Head;
                if (Meets(way, j.Head, r.Stand >= 0, his.Path[^1], h, true, his.Stand >= 0, 1)) { j.For = o.Name; return true; }
            }
            else if (Meets(way, j.Head, r.Stand >= 0, o.At, o.H, true, o.Stand >= 0, o.Manual ? 6 : 1)) { j.For = o.Name; return true; }
        }
        foreach (Stand s in Stands)
            if (s.Id != r.Stand && s.Id != j.Stand && (s.At - r.At).Len > 1 && Carrier(s) == null && Meets(way, j.Head, r.Stand >= 0, s.At, s.H, false, true, 1)) { j.For = s.Name; return true; }
        j.Seq = int.MaxValue;                                                       // whoever is under way goes first
        double room = RoomFor(r, j, 60);
        j.By = -1;
        return room < Math.Min(12, way.Count - 2);
    }

    /// <summary>How far along its way it may go now: up to 30 m short of what those before it still have to cover, and short of anything that stands there. `look`: metres ahead seen.</summary>
    private double RoomFor(Rig r, RigJob j, double look)
    {
        var way = j.Path!;
        double room = double.PositiveInfinity;
        int from = (int)j.S, to = Math.Min(way.Count - 1, (int)(j.S + look));
        j.By = -1;
        void Short(double at, string by, int id) { at = Math.Max(j.S, at); if (at < room) { room = at; j.For = by; j.By = id; } }
        foreach (Rig o in Rigs)
        {
            if (o == r) continue;
            if (o.Job is { Waiting: false, Path: null, From: not null } soon && (soon.Seq, o.Id).CompareTo((j.Seq, r.Id)) < 0) { Short(j.S, o.Name, -1); continue; }          // after a load: its way in a moment
            if (o.Job is { Waiting: false, Path: not null } his)
            {
                if ((his.Seq, o.Id).CompareTo((j.Seq, r.Id)) > 0) continue;          // that one keeps clear of us
                for (int i = from; i <= to && i < room; i += 2)
                    for (int k = (int)his.S; k < his.Path.Count;)
                    {
                        double d = (his.Path[k] - way[i]).Len;
                        if (d < KeepApart) { Short(i - 2, o.Name, -1); break; }
                        k += Math.Max(4, (int)(d - KeepApart));
                    }
            }
            else if (Hits(o.At, o.H, true, o.Stand >= 0, o.Manual ? 4 : 0.5) is { } m) Short(m, o.Name, o.Id);
        }
        Pt began = j.From is { Length: 4 } f ? new(f[0], f[1]) : r.At;
        foreach (Stand s in Stands)
            if (s.Id != r.Stand && s.Id != j.Stand && (s.At - began).Len > 1 && Carrier(s) == null && Hits(s.At, s.H, false, true, 0.5) is { } m) Short(m, s.Name, -1);
        return room;

        double? Hits(Pt at, double h, bool rig, bool stand, double margin)
        {
            if ((at - r.At).Len > look + 35) return null;
            for (int i = from; i <= to; i++)
            {
                double d = (way[i] - at).Len;
                if (d > 32) { i += (int)(d - 31); continue; }
                if (Touch(way[i], i < j.Head.Length ? j.Head[i] : Tangent(way, i), true, r.Stand >= 0, at, h, rig, stand, margin)) return i - 1;
            }
            return null;
        }
    }

    /// <summary>It has its order but has not moved for it yet.</summary>
    public static bool NotOff(RigJob j) => j.Stage is JobStage.ToStand or JobStage.Carry or JobStage.ToPlace && (j.Waiting || j.Path == null && j.From == null);

    /// <summary>It stands on its way because of another.</summary>
    public static bool Behind(Rig r) => r.V == 0 && r.Yaw == 0 && r.Job is { Waiting: false, Path: not null } j && j.Room - j.S < 0.5;

    /// <summary>Does what goes along this way touch what stands there (their real outlines, with a margin)?</summary>
    private static bool Meets(List<Pt> way, double[] head, bool loaded, Pt at, double h, bool rig, bool stand, double margin)
    {
        for (int i = 0; i < way.Count; i++)
        {
            double d = (way[i] - at).Len;
            if (d > 32) { i += (int)(d - 31); continue; }
            double h1 = i < head.Length ? head[i] : Tangent(way, i), h0 = i > 0 && i <= head.Length ? head[i - 1] : h1;
            if (Touch(way[i], h1, true, loaded, at, h, rig, stand, margin) || Math.Abs(h1 - h0) > 0.08 && Touch(way[i], (h0 + h1) / 2, true, loaded, at, h, rig, stand, margin)) return true;
        }
        return false;
    }

    /// <summary>Two outlines on the ground, each a transporter, a stand or both: nearer than the margin?</summary>
    public static bool Touch(Pt a, double ha, bool rigA, bool standA, Pt b, double hb, bool rigB, bool standB, double margin)
    {
        foreach (var (la, wa) in Shapes(rigA, standA))
            foreach (var (lb, wb) in Shapes(rigB, standB))
            {
                Pt fa = Pt.Dir(ha), fb = Pt.Dir(hb), d = b - a; bool apart = false;
                foreach (Pt x in new[] { fa, new Pt(-fa.N, fa.E), fb, new Pt(-fb.N, fb.E) })
                {
                    double R(Pt f, double l, double w) => l * Math.Abs(f.E * x.E + f.N * x.N) + w * Math.Abs(-f.N * x.E + f.E * x.N);
                    if (Math.Abs(d.E * x.E + d.N * x.N) > R(fa, la, wa) + R(fb, lb, wb) + margin) { apart = true; break; }
                }
                if (!apart) return true;
            }
        return false;
    }

    private static IEnumerable<(double, double)> Shapes(bool rig, bool stand) { if (rig) yield return (HalfLength, TrainHalf); if (stand) yield return (StandHalf, 7.4); }

    // ------------------------------------------------------------------ geometry
    public static double Wrap(double a) { a = Math.IEEERemainder(a, 2 * Math.PI); return a; }
    /// <summary>The shorter turn to a heading or its opposite: a stand has no front.</summary>
    public static double Half(double a) => Math.IEEERemainder(a, Math.PI);
    public static Pt On(List<Pt> p, double s) { s = Math.Clamp(s, 0, p.Count - 1); int i = Math.Min((int)s, p.Count - 2); return p[i] + (p[i + 1] - p[i]) * (s - i); }
    public static double Tangent(List<Pt> p, double s) => (On(p, Math.Min(p.Count - 1, s + 1.5)) - On(p, Math.Max(0, Math.Min(s, p.Count - 1) - 1.5))).Head;

    /// <summary>The outline of a transporter at a pose, with a stand of this half width on it (0: none): the trains are long and narrow, the stand short and wide.</summary>
    public static IEnumerable<Pt> Outline(Pt at, double h, double halfWidth)
    {
        Pt f = Pt.Dir(h), l = new(-f.N, f.E);
        foreach (var (len, wide) in halfWidth > 0 ? new[] { (HalfLength, TrainHalf), (StandHalf, halfWidth) } : new[] { (HalfLength, TrainHalf) })
            foreach (double a in new[] { -1.0, 0, 1 }) { yield return at + f * (a * len) + l * wide; yield return at + f * (a * len) - l * wide; }
    }
}
