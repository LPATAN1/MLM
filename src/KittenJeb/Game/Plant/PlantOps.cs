using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Starfactory;

/// <summary>The Starfactory in the game: its works belong to the save (Econ.Money.Saved.Works), a finished vehicle stands in a place of the Gigabay till it is fetched; the transporters bring and take vehicles by its aisles.</summary>
internal static class PlantOps
{
    /// <summary>Where a transporter's stand is set in each of the Gigabay's two aisles, under its crane.</summary>
    public const string Dock = "F1", Dock2 = "F6";
    private static PlantWorks? _bound;
    private static double _last = double.NaN, _handAt, _errorAt;

    public static PlantWorks? Works => _bound != null && ReferenceEquals(_bound, Money.S.Works) ? _bound : null;
    private static double Wall => Environment.TickCount64 / 1000.0;

    /// <summary>Names already given to what is being built.</summary>
    public static bool Named(string name) => Money.S.Works is { } w && w.Jobs.Exists(j => j.Name == name);

    private static bool Start()
    {
        if (!GroundOps.On || !PlantSite.Load()) return false;
        PlantWorks w = Money.S.Works ??= new PlantWorks();
        if (ReferenceEquals(_bound, w)) return true;
        w.Map = PlantSite.Map!;
        w.VacAt = PlantSite.VacAt;
        w.Mend();
        w.Tell = t => Log.Info("plant: " + t);
        w.AisleWhy = AisleWhy;
        w.HandOver = HandOver;
        w.Tall = PlantSite.TallOf;
        w.Pieces = PlantSite.PiecesOf;
        w.Ready = Ready;
        w.RigIn = RigIn;
        w.Loaded = Loaded;
        w.Taken = m => { if (GroundOps.Yard?.With(m.Vehicle) is { } s) { s.Load = ""; s.Turn = 0; } };
        w.Given = Given;
        w.Stored = m => Money.Say($"{m.Name} stands in the Gigabay, place {m.Place + 1}.");
        PlantSite.ShiftOf = ShiftOf;
        PlantSite.NumberAt = EngineBook.NumberAt;
        w.Pulled = EngineBook.Pulled;
        w.Fitted = EngineBook.Fitted;
        w.HoldOf = LiftOps.HoldOf;
        w.DoorNow = LiftOps.DoorNow;
        w.Exchange = LiftOps.Exchange;
        w.Empty = (j, i) => Fleet.Named(j.Name)?.Gone?.Contains(i) == true;
        _leave.Clear(); _ask.Clear(); _swap = "";
        _bound = w;
        _last = double.NaN;
        Log.Info($"plant: {w.Jobs.Count} in the works, next engine {w.NextEngine}");
        return true;
    }

    /// <summary>Main thread, once a frame, after the ground crew's own.</summary>
    public static void Tick()
    {
        if (Universe.CurrentSystem == null || Program.IsEditorOpen || Wall < _errorAt) return;
        try
        {
            if (!Start()) return;
            double now = KsaBridge.Now, dt = double.IsNaN(_last) ? 0 : now - _last;
            _last = now;
            if (dt is > 0 and < 1e7) _bound!.Step(Math.Min(dt, 7200));
            if (_swap.Length > 0 && !MissionMenu.Busy && !_bound!.Jobs.Exists(j => j.Real == _swap)) _swap = "";
            LiftOps.Tick(_bound!);
            Leave();
            Doors(_bound!);
            EngineBook.Tick(_bound!, Wall);
            EngineBook.Veil(_bound);
        }
        catch (Exception ex) { _errorAt = Wall + 30; Log.Error("plant", ex); }
    }

    /// <summary>The real ships in the places: the door of the dispenser is open while satellites go in by it, else shut (one made with it open, too).</summary>
    private static void Doors(PlantWorks w)
    {
        for (int i = 0; i < PlantWorks.PlacesN; i++)
            if (w.Berths[i].Length > 0 && GroundOps.Find(w.Berths[i]) is { } v) Starlink.Door(v, w.Jobs.Find(j => j.Real == w.Berths[i]) is { } j && PlantWorks.DoorOf(j) > 0);
    }

    /// <summary>A vehicle under warp is drawn a step behind where it is sent (GroundHold.Shift): what holds it is drawn with it.</summary>
    private static Camera? _cam;
    private static double3 ShiftOf(string vehicle)
    {
        if (GroundOps.Find(vehicle) is not { } v) return default;
        if (_cam == null) return default;
        GPose d = GroundHold.Shift(v, _cam);
        double c = Math.Cos(PlantSite.Turned), s = Math.Sin(PlantSite.Turned);
        return new double3(d.E * c + d.N * s, -d.E * s + d.N * c, d.Z);
    }

    public static void Draw(IViewport viewport, Celestial c, int frame) { _cam = viewport.GetCamera(); PlantSite.Draw(viewport, c, frame, Works); Tycoon.Draw(viewport, c, frame, Works); Control.ControlSite.Draw(viewport, c, frame); NightLights.Draw(viewport, c, frame); }

    // ------------------------------------------------------------------ the transporters' stands in the two aisles
    public static string DockOf(int hall) => hall == 0 ? Dock : Dock2;
    private static Stand? Still(int hall) => GroundOps.Yard is { } y && y.In(DockOf(hall)) is { } s && y.Carrier(s) == null && y.Doing(s) == null ? s : null;
    private static readonly Dictionary<string, (double at, string said)> _ask = new();

    /// <summary>Asked by each at most every second and a half: moving things is for the ground crew.</summary>
    internal static string Ask(string who, Func<string> what)
    {
        if (_ask.TryGetValue(who, out var q) && Wall < q.at) return q.said;
        string said = what();
        _ask[who] = (Wall + 1.5, said);
        return said;
    }

    /// <summary>What stands in an aisle's place leaves it, to a free place outside.</summary>
    private static string Clear(GroundYard y, int hall)
    {
        if (y.In(DockOf(hall)) is not { } there) return "";
        if (Works!.Moves.Find(m => m.Hall == hall && m.Stage != "wait") is { } busy) return $"the crane is busy with {busy.Name}";
        if (there.Load.Length > 0 && MoveOf(there.Load) is { } own && own.Hall == hall || Reserved(there)) return $"{there.Name} goes first";
        if (y.Doing(there) is { Job: not null } r) return $"{r.Name} takes {there.Name} away";
        Spot? to = there.ForTest ? y.Net.Find(there.Home) : y.Free("factory", there.At) ?? y.Free("yard", there.At);
        if (to == null) return $"{there.Name} is in the way, no place is free for it";
        string no = y.Send(there, to.Id);                                 // an order to a pad stays: it goes on from there
        return no.Length > 0 ? $"{there.Name} is in the way ({no})" : $"{there.Name} makes way";
    }

    /// <summary>The test stand it is wanted on: "C" for the cryo tests, "F" for the static fire. Null: an ordinary one.</summary>
    private static StandKind? TestKind(PMove m) => m.Then == "F" ? StandKind.Fire : m.Then == "C" ? m.Kind == 0 ? StandKind.BoostCryo : StandKind.ShipCryo : null;
    private static bool Fits(PMove m, Stand s) => TestKind(m) is { } k ? s.Kind == k : !s.ForTest && s.ForShip == (m.Kind != 0);

    internal static PMove? MoveOf(string vehicle) => Works?.Moves.Find(m => m.Vehicle == vehicle);

    /// <summary>A stand kept for something that is fetched out of its place.</summary>
    public static bool Reserved(Stand s)
    {
        if (Works is not { } w || GroundOps.Yard is not { } y) return false;
        for (int h = 0; h < 2; h++) if (s.Spot == DockOf(h) && w.Moves.Exists(m => m.Hall == h && m.Stage != "wait") || (s.Spot == DockOf(h) || y.Doing(s)?.Job?.To == DockOf(h)) && w.Moves.Exists(m => m.Hall == h && !m.In && Fits(m, s))) return true;
        return false;
    }

    /// <summary>Where a stored vehicle's stand is, and what still has to happen before the crane can begin.</summary>
    private static (string, PHung) Ready(PMove m)
    {
        if (GroundOps.Yard is not { } y) return ("no ground crew", default);
        string dock = DockOf(m.Hall);
        Stand? here = Still(m.Hall);
        if (MissionMenu.Busy) return ("a pad is being set up", default);
        if (m.In)
        {
            if (y.With(m.Vehicle) is not { } s) return ("it stands on no transport stand", default);
            if (here == s) return ("", OnStand(s, m.Kind, s.Turn));
            return (Ask(m.Vehicle, () =>
            {
                if (y.In(dock) is { } o && o != s) return Clear(y, m.Hall);
                if (y.Doing(s) is { Job: not null } r) return $"{r.Name} brings it";
                if (y.Bound(dock) is { } b) return $"{b.Name} is on its way there";
                string no = GroundOps.Move(s, dock);
                return no.Length > 0 ? no : "it is brought to the Gigabay";
            }), default);
        }
        bool booster = m.Kind == 0;
        if (here is { Load: "" } e && Fits(m, e)) return ("", OnStand(e, m.Kind, TurnOn(e, m.Kind)));
        return (Ask(m.Vehicle, () =>
        {
            if (y.In(dock) != null) return Clear(y, m.Hall);
            if (y.Bound(dock) is { } b) return $"{b.Name} brings a stand";
            if (TestKind(m) is { } test)
            {
                if (y.Stands.Find(q => q.Kind == test) is not { } t) return "Massey's stand is not there";
                if (t.Load.Length > 0) return $"{GroundOps.NameOf(t.Load)} is on the {t.Name.ToLowerInvariant()}";
                if (y.Doing(t) is { Job: { } } d && !GroundYard.NotOff(d.Job)) return $"{d.Name} {d.Say}";
                string not = GroundOps.Move(t, dock);
                return not.Length > 0 ? $"{t.Name}: {not}" : $"{t.Name} is on its way from Massey's";
            }
            if (GroundOps.StandForNew(booster) is not { } s) return $"no {(booster ? "booster" : "ship")} stand is empty";
            string no = GroundOps.Move(s, dock);
            return no.Length > 0 ? $"{s.Name}: {no}" : $"{s.Name} is on its way";
        }), default);
    }

    /// <summary>A transporter at work in an aisle, or driven there by hand.</summary>
    private static string RigIn(int hall)
    {
        if (GroundOps.Yard is not { } y || Works is not { } w) return "";
        foreach (Rig r in y.Rigs)
        {
            FL p = PlantSite.FromSite(r.E, r.N);
            if ((r.Job != null || r.Manual) && Math.Abs(p.F - w.AisleOf(hall)) < 9 && p.L is > -222 and < -60) return r.Name;
        }
        return "";
    }

    /// <summary>A loaded stand in an aisle: told to leave, unless the crane is to take what it carries.</summary>
    private static string Loaded(int hall)
    {
        if (GroundOps.Yard is not { } y || y.In(DockOf(hall)) is not { Load.Length: > 0 } s) return "";
        if (MoveOf(s.Load) == null) Ask("aisle" + hall, () => Clear(y, hall));
        return GroundOps.NameOf(s.Load);
    }

    /// <summary>A nose comes down the aisle: nothing drives there, and for the first two cells no stand is in its way.</summary>
    private static string AisleWhy(PJob j)
    {
        if (GroundOps.Yard is not { } y) return "";
        if (RigIn(0) is { Length: > 0 } r) return $"{r} is in the Gigabay's aisle";
        if (PlantSite.Map!.Cells[j.Home] < PlantWorks.DockL - 22 || y.In(Dock) is not { } s) return "";
        if (s.Load.Length > 0 && MoveOf(s.Load) != null || Reserved(s)) return $"{s.Name} waits in the aisle for the crane";
        return Ask(j.Name, () => Clear(y, 0));
    }

    /// <summary>May a transporter come into an aisle, or leave it: not while a nose or the satellites' loader is in there, or the crane is at work over it.</summary>
    public static bool Gate(string spot) => spot is not (Dock or Dock2) || Works is not { } w || !w.Shut(spot == Dock ? 0 : 1);

    // ------------------------------------------------------------------ exactly where the real one stands
    internal static double Edge(int kind) => kind == 0 ? 33.754 : kind == (int)Fleet.Upper.Ship ? 19.737 : 19.721;
    private static Shape ShapeOf(int kind) => new() { Booster = kind == 0, Base = kind == 0 ? 33.5 : 19.77, OnMount = Shape.Turn + (kind is 0 or (int)Fleet.Upper.Ship ? -1 : 1) * Math.PI / 2 };
    /// <summary>As the ground crew holds it (GroundOps.PoseOn): the hull's tiled side is 90 deg left of the reference part's Y axis.</summary>
    private static PHung OnStand(Stand s, int kind, double turn) { FL p = PlantSite.FromSite(s.E, s.N); return new(p.F, p.L, GroundSite.Paving(s.E) + s.Seat + ShapeOf(kind).Base - Edge(kind), s.H + turn + Math.PI / 2 - PlantSite.Turned); }
    /// <summary>The turn a stand has under it: as the arms would have set it down, the way round that needs no turning in the aisle.</summary>
    private static double TurnOn(Stand s, int kind)
    {
        double a = ShapeOf(kind).OnStand;
        if (s.ForTest) a = Math.Round(a / (Math.PI / 2)) * (Math.PI / 2);          // square with it: its tiles to the north, its steel to the quick disconnect
        double head = s.H + a + Math.PI / 2 - PlantSite.Turned;
        return Math.Cos(head - PlantWorks.Facing) >= 0 ? a : GroundYard.Wrap(a + Math.PI);
    }
    /// <summary>Where a ship stands in one of the places, for real.</summary>
    public static GPose PoseIn(int place) => Real(PlantWorks.PlacePose(PlantSite.Map!, place), 1);
    public static GPose Real(PHung q, int kind) { Pt p = PlantSite.ToSite(q.F, q.L); return new(p.E, p.N, q.Z + Edge(kind), GroundYard.Wrap(q.Head - Math.PI / 2 + PlantSite.Turned)); }

    /// <summary>Everything the Gigabay holds of the real vehicles: where each is to be, and where in so many seconds.</summary>
    public static IEnumerable<(string id, GPose at, Func<double, GPose>? soon)> Held()
    {
        if (Works is not { } w) yield break;
        for (int i = 0; i < PlantWorks.PlacesN; i++)
        {
            string id = w.Berths[i];
            if (id.Length == 0) continue;
            int kind = KindOf(id);
            yield return (id, Real(w.Jobs.Find(j => j.Real == id) is { } l ? w.PoseOf(l) : PlantWorks.PlacePose(w.Map, i), kind), null);
        }
        foreach (PMove m in w.Moves) if (m.Hangs) { PMove q = m; yield return (m.Vehicle, Real(w.PoseOf(m), m.Kind), t => Real(w.PoseOf(q, t), q.Kind)); }
    }
    public static IEnumerable<string> Ids() => Works is { } w ? w.Berths.Where(b => b.Length > 0).Concat(w.Moves.Where(m => m.Hangs).Select(m => m.Vehicle)).ToList() : Array.Empty<string>();
    public static bool Swaps(string id) => id.Length > 0 && id == _swap;
    public static int KindOf(string vehicle) => Fleet.In(vehicle).FirstOrDefault() is { } c ? c.Hull : GroundOps.Find(vehicle) is { } v && Body.Of(v) is { } b ? b.Booster ? 0 : b.OnMount < 0 ? (int)Fleet.Upper.Ship : (int)Fleet.Upper.Hls : 0;

    // ------------------------------------------------------------------ orders of the player
    /// <summary>Why what is on this stand cannot be put in the Gigabay, "" when it can.</summary>
    public static string WhyNotStore(Stand s)
    {
        if (Works is not { } w) return "the Starfactory is not there";
        if (s.Load.Length == 0) return "the stand is empty";
        if (Fleet.In(s.Load).Count > 1) return "it is a whole stack";
        if (w.Moves.Exists(m => m.Vehicle == s.Load)) return "it is on its way there";
        if (TestOps.For(s.Load) != null) return "it is being tested";
        return w.PlaceFor() < 0 ? "no place is free in the Gigabay" : GroundOps.WhyNotMove(s);
    }
    public static void Store(Stand s)
    {
        string no = WhyNotStore(s);
        if (no.Length > 0) { Money.Say($"{GroundOps.NameOf(s.Load)}: {no}.", false); return; }
        PlantWorks w = Works!;
        GroundOps.S.Orders.RemoveAll(o => o.Stand == s.Id);
        int to = w.PlaceFor();
        w.TakeIn(s.Load, GroundOps.NameOf(s.Load), KindOf(s.Load), to);
        Money.Note($"{GroundOps.NameOf(s.Load)} goes to the Gigabay, place {to + 1}.");
    }

    public static string WhyNotFetch(int place) => Works is { } w && w.Berths[place].Length > 0 && TestOps.For(w.Berths[place]) != null ? "it is being tested" : Taken(place);
    /// <summary>What is done with it there, "" nothing.</summary>
    internal static string Taken(int place)
    {
        if (Works is not { } w || w.Berths[place].Length == 0) return "the place is empty";
        if (w.Moves.Exists(m => m.Place == place)) return "it is on its way out";
        if (w.Jobs.Find(j => j.Slot == place) is { } at) return at.Swap.Count > 0 ? "its engines are being changed" : at is { Lift: true, Take: true } ? "its payload is being taken out" : "it is being loaded";
        return w.Wants.ContainsKey(w.Berths[place]) ? "it waits for its payload" : "";
    }
    /// <summary>A vehicle out of its place. then: "" to stand outside, "0" or "1" to be stacked on that pad.</summary>
    public static void Fetch(int place, string then)
    {
        string no = WhyNotFetch(place);
        if (no.Length > 0) { Money.Say($"Place {place + 1}: {no}.", false); return; }
        string id = Works!.Berths[place], name = GroundOps.NameOf(id);
        if (then is "0" or "1" && EngineBook.In(place) is { Gone.Count: > 0 }) { Money.Say($"{name}: mount its engines first.", false); return; }
        Works.Fetch(place, name, KindOf(id), then);
        Money.Note($"{name} leaves the Gigabay{(then.Length > 0 ? " for " + GroundOps.PadName(then[0] - '0') : "")}.");
    }
    public static void Cancel(PMove m) { if (m.Stage == "wait") Works?.Moves.Remove(m); }

    private static readonly HashSet<int> _leave = new();
    private static double _leaveAt;

    /// <summary>On its stand in the aisle: on to where it was wanted.</summary>
    private static void Given(PMove m)
    {
        if (GroundOps.Yard?.In(DockOf(m.Hall)) is not { Load: "" } s) { Log.Warn($"plant: {m.Name} set down, but no stand is there"); return; }
        s.Load = m.Vehicle;
        s.Turn = TurnOn(s, m.Kind);
        if (TestKind(m) != null) return;                                  // TestOps takes it from here
        if (m.Then.Length > 0)
        {
            int pad = m.Then[0] - '0';
            if (GroundOps.WhyNotStack(s, pad) is { Length: > 0 } no) Money.Say($"{m.Name} waits at the factory: {no}.", false); else { GroundOps.Stack(s, pad); return; }
        }
        _leave.Add(s.Id);
    }

    private static void Leave()
    {
        if (Wall < _leaveAt || GroundOps.Yard is not { } y) return;
        _leaveAt = Wall + 3;
        // a test stand that nobody waits for goes home
        foreach (Stand t in y.Stands) if (t.ForTest && t.Load.Length == 0 && t.Spot is Dock or Dock2 && y.Doing(t) == null && !Reserved(t)) y.Send(t, t.Home);
        foreach (int id in _leave.ToArray())
        {
            if (y.Get(id) is not { Load.Length: > 0 } s || s.Spot is not (Dock or Dock2) || y.Doing(s) != null || MoveOf(s.Load) != null) { _leave.Remove(id); continue; }
            Spot? to = y.Free("factory", s.At) ?? y.Free("yard", s.At);
            if (to != null && y.Send(s, to.Id).Length == 0) _leave.Remove(id);
        }
    }

    // ------------------------------------------------------------------ satellites for a ship that stands in the bay
    public const int MaxSats = 58;
    public static int SatsIn(int place) => Works is { } w && GroundOps.Find(w.Berths[place]) is { } v ? Fleet.CountCached(v).Sats : 0;
    public static string WhyNotFill(int place)
    {
        if (WhyNotFetch(place) is { Length: > 0 } no) return no;
        if (KindOf(Works!.Berths[place]) != (int)Fleet.Upper.Ship) return "only a Starship has the dispenser";
        if (Fleet.In(Works!.Berths[place]).Any(c => c.Kind == Fleet.Upper.Bay)) return "a ship V3 Cargo has a payload bay, not the dispenser";
        return SatsIn(place) >= MaxSats ? "its dispenser is full" : "";
    }
    public static void Fill(int place, int sats)
    {
        sats = Math.Min(sats, MaxSats - SatsIn(place));
        string no = WhyNotFill(place);
        double usd = sats * Fleet.Sat;
        if (no.Length == 0 && sats <= 0) no = "no satellites chosen";
        if (no.Length == 0 && !Money.CanPay(usd)) no = "not enough money";
        string name = GroundOps.NameOf(Works?.Berths[place] ?? "");
        if (no.Length > 0) { Money.Say($"{name}: {no}.", false); return; }
        if (Works!.Fill(place, name, (int)Fleet.Upper.Ship, sats, usd) == null) return;
        Money.Pay(usd, $"{name}: {sats} satellites");
    }

    // ------------------------------------------------------------------ finished
    private static string _swap = "";
    /// <summary>The ship that is being made again now.</summary>
    internal static string Swapping { get => _swap; set => _swap = value; }
    private static string? HandOver(PJob j)
    {
        if (j.Lift) return LiftOps.Left(j);
        if (j.Strip) return j.Real;
        if (j.Swap.Count > 0)
        {
            Money.Say($"{j.Name}: {j.Swap.Count} engine{(j.Swap.Count == 1 ? " is" : "s are")} in. {(Fleet.Named(j.Name) is { } c ? EngineBook.State(c, Works!) : "")}");
            return j.Real;
        }
        if (j.Real.Length > 0) return Filled(j);
        if (Wall < _handAt || MissionMenu.Busy) return null;
        _handAt = Wall + 3;
        string no = MissionMenu.FromWorks(j, Real(w_(j), j.Kind), out string id);
        if (no.Length > 0) { Log.Warn($"plant: {j.Name} is not handed over: {no}"); _handAt = Wall + 20; return null; }
        if (Fleet.Crafts.Find(c => c.Name == j.Name) is { } made) EngineBook.Unfitted(made);
        if (MissionMenu.PayloadFor(j) is { Length: > 0 } pay) Works!.Wants[id] = pay;             // the lift brings it
        Money.Say($"{j.Name} is finished: it stands in place {j.Slot + 1} of the Gigabay, without engines. Mount them there when you want.");
        return id;
    }
    private static PHung w_(PJob j) => Works!.PoseOf(j);

    /// <summary>The satellites are in: the ship with them takes its own place, the same ship in the books.</summary>
    private static string? Filled(PJob j)
    {
        if (_swap != j.Real)
        {
            if (Wall < _handAt || MissionMenu.Busy || _swap.Length > 0) return null;
            _handAt = Wall + 5;
            string no = MissionMenu.Refit(j.Real, j.Sats + SatsIn(j.Slot), Real(w_(j), j.Kind));
            if (no.Length > 0) { j.Why = no; Log.Warn($"plant: {j.Name}: {no}"); return null; }
            _swap = j.Real;
            return null;
        }
        if (MissionMenu.Busy) return null;
        _swap = "";
        string id = Fleet.Crafts.Find(c => c.Name == j.Name)?.Vehicle ?? "";
        if (id.Length == 0) { Works!.Berths[j.Slot] = ""; return j.Real; }          // it went to the hangar: told by the menu
        Money.Say($"{j.Name} has {j.Sats} satellites more: place {j.Slot + 1} of the Gigabay.");
        return id;
    }

    // ------------------------------------------------------------------ told in the menu
    /// <summary>Minutes a vehicle has still to go at this pace, roughly.</summary>
    public static double Left(PlantWorks w, PJob j) => (1 - w.Done(j)) * (j.Swap.Count > 0 ? Trips(j) : j.Lift ? w.LiftWhole(j) : Whole(j.Booster, j.Sats)) / w.Pace;
    private static double Trips(PJob j) { var gone = Fleet.Named(j.Name)?.Gone; return j.Swap.Sum(i => j.Strip ? PlantWorks.OutS : gone?.Contains(i) == true ? PlantWorks.InS : PlantWorks.OutS + PlantWorks.InS); }
    /// <summary>Seconds from the order to the stand at x1, nothing in its way (LineBench part 1).</summary>
    public static double Whole(bool booster, int sats) => booster ? 5154 : 3878 + (sats > 0 ? 230 + PlantWorks.SatS * sats : 0);

    private const string Boss = "The boss";
    /// <summary>Views into the works: name, where one looks at (f, l, height), how far off, from which side (deg in the site's frame), how steeply.</summary>
    public static readonly (string name, double f, double l, double z, double dist, double head, double pitch)[] Views =
    {
        ("Noses", 199, -158, 4, 24, 180, .10), ("Ship rings", 262, -122, 3, 13, 205, .16), ("Booster rings", 255, -16, 2.6, 10, 200, .20), ("Domes", 251.95, -62, 2.2, 13, 200, .16), ("Engine store", 115, -56, 1.8, 13, 118, .16), ("Stacking bay", 17, -96, 13, 20, 20, .02), ("Fins and flaps", -13, -96, 14, 26, 235, .05), ("Engines", -17, -96, 4, 14, 215, .04), ("Satellite loader", -9, -96, 45, 22, 290, .12), ("Second hall", -53, -120, 14, 34, 30, .06), ("Mega Bay", -30, -8, 8, 17, 180, -.06), ("The site", 60, -40, 20, 420, 60, .50), (Boss, 90, -10, .62, 3.4, 0, .10),
    };
    /// <summary>One of the Gigabay's places.</summary>
    public static void SeePlace(int place)
    {
        if (PlantSite.Map is not { } m) return;
        FL a = m.Slots[place];
        Pt p = PlantSite.ToSite(a.F, a.L);
        GroundCam.OpenAt(p.E, p.N, 22, 46, (place / PlantWorks.First == 1 ? 25 : 205) * Math.PI / 180 + PlantSite.Turned, .08);
    }
    /// <summary>The payload lift at the doors of the ship in a place, from one side.</summary>
    public static void SeeLift(int place)
    {
        if (PlantSite.Map is not { } m) return;
        FL a = m.Slots[place];
        int side = PlantWorks.Side(m, place);
        Pt p = PlantSite.ToSite(a.F + 8 * side, a.L);
        GroundCam.OpenAt(p.E, p.N, 46.5, 24, ((side < 0 ? 25 : 205) + 30) * Math.PI / 180 + PlantSite.Turned, .12);
    }
    /// <summary>Up at the engines of what stands in a place.</summary>
    public static void SeeEngines(int place)
    {
        if (PlantSite.Map is not { } m) return;
        FL a = m.Slots[place];
        Pt p = PlantSite.ToSite(a.F, a.L);
        GroundCam.OpenAt(p.E, p.N, 4.5, 15, (place / PlantWorks.First == 1 ? 25 : 205) * Math.PI / 180 + PlantSite.Turned, .02);
    }
    public static void See(int i)
    {
        var v = Views[i];
        double l = v.l;
        double f = v.f;
        if (v.name == Boss)
        {
            // from before him, and along with him (Tycoon): he is found once the view is near enough
            Pt b = Tycoon.Where?.at ?? PlantSite.ToSite(f, l);
            GroundCam.OpenAt(b.E, b.N, v.z, v.dist, (Tycoon.Where?.head ?? PlantSite.Turned) + 2.7, v.pitch);
            GroundCam.With = () => Tycoon.Where?.at;
            return;
        }
        // the bay's views go to where something is done
        if (Works is { } w && w.Map is { } map)
        {
            PJob? job = v.name switch
            {
                "Engines" => w.Jobs.Find(j => j.Swap.Count > 0) ?? w.Jobs.Find(j => j.Slot >= 0 && j.Real.Length == 0), "Fins and flaps" => w.Jobs.Find(j => j.Bay == "fins") ?? w.Jobs.Find(j => j.Slot >= 0 && j.Real.Length == 0),
                "Satellite loader" => w.Jobs.Find(PlantWorks.Loading), "Stacking bay" => w.Jobs.Find(j => j.Cell >= 0 && j.Stacked > 0 && j.Slot < 0) ?? w.Jobs.Find(j => j.Cell >= 0), _ => null,
            };
            if (job is { Slot: >= 0 } && v.name != "Stacking bay") { l = map.Slots[job.Slot].L; f += map.Slots[job.Slot].F - map.Slots[0].F; }
            else if (job is { Cell: >= 0 } && v.name == "Stacking bay") l = map.Cells[job.Cell];
        }
        Pt p = PlantSite.ToSite(f, l);
        GroundCam.OpenAt(p.E, p.N, v.z, v.dist, v.head * Math.PI / 180 + PlantSite.Turned, v.pitch);
    }
}
