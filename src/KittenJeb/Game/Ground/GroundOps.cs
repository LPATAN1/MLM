using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Game.Econ;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>What stays of the ground crew's work in a saved game (Econ.Money.Saved.Ground).</summary>
internal sealed class GroundSaved
{
    public GroundYard? Yard { get; set; }
    public List<ArmJob> Arms { get; set; } = new();
    /// <summary>Standing on the mounts by the crew's hand, not yet one stack: by pad.</summary>
    public string[] Lower { get; set; } = { "", "" };
    public string[] Upper { get; set; } = { "", "" };
    public List<StackOrder> Orders { get; set; } = new();
    /// <summary>Stacks whose tanks have not been filled yet.</summary>
    public List<string> Dry { get; set; } = new();
    /// <summary>Vehicles that are being tested (TestOps).</summary>
    public List<TestJob> Tests { get; set; } = new();
    /// <summary>1: its static fires were real ones. Builds 368 to 375 passed them by the engines' switches, and with a ground camera open none had lit.</summary>
    public int FireProof { get; set; }
    /// <summary>Where a stand goes once the arms are done with it: "yard", "factory" or "" (stays).</summary>
    public string Then { get; set; } = "yard";
    /// <summary>Pads whose stand goes there once the cars of a crew are gone.</summary>
    public List<int> Leave { get; set; } = new();
    /// <summary>Crews on their way to the ship on each pad, and the towers' access arms (Crew.BoardOps).</summary>
    public Crew.BoardJob?[] Board { get; set; } = new Crew.BoardJob?[2];
    public Crew.AccessArm[] Access { get; set; } = { new(), new() };
}

/// <summary>A loaded stand on its way to a tower, to be stacked there.</summary>
internal sealed class StackOrder
{
    public int Stand { get; set; }
    public int Pad { get; set; }
    /// <summary>What it waits for.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Why = "";
}

/// <summary>
/// The ground crew of Starbase (user 12-26): transporters, stands, the towers' arms as cranes, and what stands on them. Everything is ordered from the menu's
/// GROUND page or by hand from the overhead view; the vehicles are the real ones, held by GroundHold.
/// </summary>
internal static class GroundOps
{
    /// <summary>A stage is being let go by the arms: nobody flies it (Separation).</summary>
    [ThreadStatic] public static bool Quiet;

    private static GroundNet? _net;
    private static bool _netTried;
    private static GroundSaved? _bound;
    private static double _last = double.NaN;

    public static GroundSaved S => Money.S.Ground ??= new GroundSaved();
    public static GroundYard? Yard => _bound != null && ReferenceEquals(_bound, Money.S.Ground) ? _bound.Yard : null;
    public static GroundNet? Net => _net;
    public static bool On => Yard != null;
    public static readonly string[] Slot = { "PAD2", "PAD1" };
    public static string PadName(int pad) => pad == 0 ? "Pad A" : "Pad B";

    private static bool Start()
    {
        if (StarbasePad.PadCount < 2 || !GroundSite.HasModels || !GroundSite.Ready(out _)) return false;
        if (_net == null)
        {
            if (_netTried) return false;
            _netTried = true;
            string dll = Path.GetDirectoryName(typeof(GroundOps).Assembly.Location) ?? ".", dir = Path.Combine(Path.GetDirectoryName(dll) ?? ".", "KittenJebParts", "KJGROUND");
            if (!File.Exists(Path.Combine(dir, "net.json"))) { Log.Warn($"ground: {dir} has no net.json - no transporters"); return false; }
            _net = GroundNet.Load(dir);
            Log.Info($"ground: {_net.Spots.Count} places, {_net.Nodes.Count} crossings");
        }
        GroundSaved s = S;
        if (ReferenceEquals(_bound, s)) return true;
        // a new game, or another save
        GroundHold.Clear();
        GroundArms.Forget();
        MasseySite.Forget();
        _split.Clear(); _gone.Clear(); Array.Clear(_towers); _said.Clear();
        if (s.Yard != null) { s.Yard.Net = _net; if (!s.Yard.Mend()) s.Yard = null; }
        s.Yard ??= GroundYard.Fresh(_net);
        s.Yard.Net = _net;
        s.Yard.GateOpen = Gate;
        s.Yard.Tell = t => Log.Info("ground: " + t);
        s.Yard.Enlist();
        s.Arms.RemoveAll(a => a.Pad is < 0 or > 1);
        s.Orders.RemoveAll(o => o.Pad is < 0 or > 1);
        s.Tests ??= new();
        s.Tests.RemoveAll(t => !TestLogic.Sound(t));
        TestOps.Unproven(s);
        TestOps.Forget();
        if (s.Lower is not { Length: 2 }) s.Lower = new[] { "", "" };
        if (s.Upper is not { Length: 2 }) s.Upper = new[] { "", "" };
        s.Leave ??= new();
        Crew.BoardOps.Mend(s);
        _bound = s;
        _last = double.NaN;
        Log.Info($"ground: {s.Yard.Rigs.Count} transporters, {s.Yard.Stands.Count} stands, {s.Arms.Count} tower(s) at work");
        return true;
    }

    // ------------------------------------------------------------------ who is where
    public static Vehicle? Find(string id) => id.Length > 0 && Universe.CurrentSystem?.All.TryGet(id, out Astronomical? a) == true && a is Vehicle { IsDisposed: false } v ? v : null;

    private static readonly Vehicle?[] _towers = new Vehicle?[2];
    private static readonly double[] _towerAt = new double[2];
    private static readonly int[] _towerParts = new int[2];
    private static double Wall => Environment.TickCount64 / 1000.0;

    /// <summary>The vehicle whose launch mount stands on this pad: the tower alone, or with what stands on it.</summary>
    public static Vehicle? TowerAt(int pad)
    {
        if (Wall < _towerAt[pad] && (_towers[pad] is null || _towers[pad] is { IsDisposed: false } t && t.Parts.Count == _towerParts[pad])) return _towers[pad];
        _towerAt[pad] = Wall + 0.3;
        _towers[pad] = StarbaseTowers.At(pad);
        _towerParts[pad] = _towers[pad]?.Parts.Count ?? 0;            // a stack that left it: not the tower any more
        return _towers[pad];
    }
    private static void LookAgain() { _towerAt[0] = _towerAt[1] = 0; }

    public static ArmJob? JobAt(int pad) => _bound?.Arms.Find(a => a.Pad == pad);

    /// <summary>The moments of a job that need KSA's physics: a vehicle comes loose, or is taken over from a catch. The rest is done on rails, at any warp.</summary>
    public static bool ArmsTake(Vehicle tower) => _bound is { Arms.Count: > 0 } b && b.Arms.Exists(a => ReferenceEquals(_towers[a.Pad], tower) && (a.Stage == ArmStage.Seat || a.Caught && a.Stage == ArmStage.Ready));

    /// <summary>The arms of this tower work as a crane: it does not park, and nothing else moves them.</summary>
    public static bool ArmsBusy(Vehicle tower) => _bound is { Arms.Count: > 0 } b && b.Arms.Exists(a => ReferenceEquals(_towers[a.Pad], tower));

    /// <summary>A stage stands on this mount, hangs in its arms or is on its way there.</summary>
    public static bool Uses(int pad) => _bound is { } b && (b.Lower[pad].Length > 0 || b.Upper[pad].Length > 0 || JobAt(pad) != null || b.Orders.Exists(o => o.Pad == pad));

    /// <summary>The pad a held vehicle stands on, or hangs over; -1: on a stand.</summary>
    public static int PadOf(Vehicle v) => PadOf(v.Id);
    public static int PadOf(string v)
    {
        if (_bound is not { } b) return -1;
        for (int i = 0; i < 2; i++)
            if (v.Length > 0 && (b.Lower[i] == v || b.Upper[i] == v || b.Arms.Exists(a => a.Pad == i && a.Vehicle == v && a.Hangs))) return i;
        return -1;
    }

    private static bool Gate(string slot)
    {
        if (GroundYard.Dock(slot)) return Starfactory.PlantOps.Gate(slot);
        if (slot == MasseyAt.Fire) return MasseySite.Closed;
        int pad = Array.IndexOf(Slot, slot);
        return pad < 0 || JobAt(pad) is not { } j || !j.Up && j.Stage <= ArmStage.Wait;
    }

    public static Stand? StandReady(int pad, bool booster) =>
        Yard?.In(Slot[pad]) is { Load: "" } s && s.ForShip == !booster && Yard.Carrier(s)?.Job?.Stage == JobStage.Hold ? s : null;

    /// <summary>What a vehicle is called: its craft, by its name.</summary>
    public static string NameOf(string vehicle) => string.Join(" + ", Fleet.In(vehicle).Select(c => c.Name).DefaultIfEmpty(vehicle));

    /// <summary>Where a craft on the ground is, for the lists.</summary>
    public static string Where(string vehicle)
    {
        if (Yard is not { } y) return "at Starbase";
        if (y.With(vehicle) is { } s) return s.Spot.Length > 0 ? $"on {s.Name}, {y.PlaceName(s.Spot)}" : $"on {s.Name}, on the road";
        if (Starfactory.PlantOps.Works is { } w)
        {
            if (w.PlaceOf(vehicle) is >= 0 and var at) return $"in the Gigabay, place {at + 1}";
            if (w.Moves.Exists(m => m.Vehicle == vehicle)) return "under the crane, Gigabay";
        }
        for (int i = 0; i < 2; i++)
        {
            if (_bound!.Lower[i] == vehicle || _bound.Upper[i] == vehicle) return "on " + PadName(i);
            if (JobAt(i) is { } j && j.Vehicle == vehicle) return $"in the arms, {PadName(i)}";
        }
        return "at Starbase";
    }

    // ------------------------------------------------------------------ what can be done on a pad
    /// <summary>What a pad holds now: the ship and the booster to be taken, and by what they are held.</summary>
    internal readonly record struct Pad(Vehicle? Tower, string Ship, string Booster, bool Stack, string Caught);

    public static Pad Look(int pad)
    {
        Vehicle? t = TowerAt(pad);
        if (t == null || _bound == null) return new Pad(t, "", "", false, "");
        Fleet.Census c = Fleet.CountCached(t);
        string low = _bound.Lower[pad].Length > 0 ? _bound.Lower[pad] : c.Boosters > 0 ? t.Id : "", up = _bound.Upper[pad].Length > 0 ? _bound.Upper[pad] : c.Uppers > 0 ? t.Id : "";
        string caught = JobAt(pad) == null && Tower.Caught(t) is { IsDisposed: false } v ? v.Id : "";
        return new Pad(t, up, low, c.Boosters > 0 && c.Uppers > 0, caught);
    }

    /// <summary>Why the arms of this pad cannot work now, "" when they can.</summary>
    public static string WhyNoArms(int pad)
    {
        if (!On) return "no ground crew";
        if (TowerAt(pad) is not { } t) return "no tower stands there";
        if (JobAt(pad) != null) return "the arms are at work";
        if (TestOps.OnPad(pad) != null) return "a static fire is under way";
        if (MissionMenu.Busy) return "a pad is being set up";
        if (!double.IsNaN(PadLaunch.TMinus(t)) && PadLaunch.TMinus(t) > -30 || Poll.LaunchPoll.Running(t)) return "a launch is under way";
        if (PadFueling.IsOn(t)) return "it is being filled";
        if (Crew.BoardOps.HoldsArms(pad) is { Length: > 0 } crew) return crew;
        if (Tower.MechazillaOf(t) == null) return "the tower is not ready yet";
        if (!Tower.IsAnchored(t)) return "the tower is not ready yet";
        if (Universe.CurrentSystem != null)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (!v.IsDisposed && v is not KittenEva && !GroundHold.Is(v) && Autopilots.TryGet(v, out var ap) && ap is { DriverKind: DriverKind.Landing } && v.Parent is Celestial { Id: "Earth" } && !Tower.IsHeld(v))
                    return $"'{v.Id}' is coming down to land";
        return "";
    }

    /// <summary>Why this pad's ship (or booster) cannot be lowered now.</summary>
    public static string WhyNotLower(int pad, bool booster)
    {
        Pad p = Look(pad);
        if (p.Caught.Length > 0)
        {
            Fleet.Census c = Find(p.Caught) is { } v ? Fleet.CountCached(v) : default;
            if (booster != c.Boosters > 0) return booster ? "the arms hold a ship" : "the arms hold a booster";
        }
        else if (booster && p.Booster.Length == 0) return "no booster there";
        else if (!booster && p.Ship.Length == 0) return "no ship there";
        else if (booster && p.Ship.Length > 0) return "the ship comes off first";
        return WhyNoArms(pad);
    }

    // ------------------------------------------------------------------ orders
    public static void Lower(int pad, bool booster)
    {
        string why = WhyNotLower(pad, booster);
        if (why.Length > 0) { Money.Say($"{PadName(pad)}: {why}.", false); return; }
        GroundYard y = Yard!;
        Pad p = Look(pad);
        bool caught = p.Caught.Length > 0;
        string id = caught ? p.Caught : booster ? p.Booster : p.Ship;
        // a stand for it on its way, if none is there
        if (StandReady(pad, booster) == null)
        {
            Spot slot = _net!.Find(Slot[pad])!;
            if (y.In(slot.Id) is { } there && y.Doing(there)?.Job?.Stage is null or JobStage.Hold && y.In(slot.Id) is { } wrong) { string no = Crew.BoardOps.CarsAt(pad) ? "the crew's cars leave first" : Away(wrong); if (no.Length > 0) { Money.Say($"{PadName(pad)}: {wrong.Name} is in the way ({no}).", false); return; } }
            else if (y.Bound(slot.Id) is { Job.Stand: >= 0 } b && y.Get(b.Job!.Stand) is { } coming && (coming.ForShip == booster || coming.Load.Length > 0)) { Money.Say($"{PadName(pad)}: {coming.Name} is on its way there.", false); return; }
            if (y.Bound(slot.Id) == null) S.Orders.Add(new StackOrder { Stand = booster ? -2 : -1, Pad = pad });
        }
        if (TowerAt(pad) is { } t && p.Stack && !S.Dry.Contains(t.Id)) { Empty(t); Money.Gain(Fleet.Propellant, $"{NameOf(t.Id)}: propellant back in the farm", false); S.Dry.Add(t.Id); }
        double lift0 = Tower.MechazillaOf(p.Tower!) is { } mz ? Tower.Current(mz, "Lift") : 0, arms0 = Tower.MechazillaOf(p.Tower!) is { } m2 ? Tower.Current(m2, "ArmLeft") : -1;
        S.Arms.Add(new ArmJob { Pad = pad, Vehicle = id, Booster = booster, Caught = caught, OverBooster = !booster && p.Booster.Length > 0, Lift0 = double.IsNaN(lift0) || caught ? 0 : lift0, Arms0 = caught || double.IsNaN(arms0) ? -1 : arms0 });
        Money.Note($"{PadName(pad)}: {(booster ? "booster" : "ship")} {OneName(id, booster)} comes down to a stand.");
    }

    /// <summary>Why what the arms caught cannot go straight to the mount, "" when it can.</summary>
    public static string WhyNotMount(int pad, bool booster)
    {
        Pad p = Look(pad);
        if (p.Caught.Length == 0) return "the arms hold nothing";
        if (booster ? p.Booster.Length > 0 : p.Ship.Length > 0) return $"a {(booster ? "booster" : "ship")} is on the mount";
        if (booster && p.Ship.Length > 0) return "a ship is on the mount";
        return !booster && p.Booster.Length == 0 ? "a booster goes on the mount first" : WhyNoArms(pad);
    }

    /// <summary>What the arms caught, set on the mount of their own tower: no stand, no transporter (user 12-27).</summary>
    public static void Mount(int pad, bool booster)
    {
        string why = WhyNotMount(pad, booster);
        if (why.Length > 0) { Money.Say($"{PadName(pad)}: {why}.", false); return; }
        string id = Look(pad).Caught;
        S.Arms.Add(new ArmJob { Pad = pad, Vehicle = id, Booster = booster, Up = true, Caught = true, OverBooster = !booster, Arms0 = -1 });
        Money.Note($"{PadName(pad)}: {OneName(id, booster)} goes {(booster ? "back on the mount" : "on the booster")}.");
    }

    public static string OneName(string vehicle, bool booster) => Fleet.In(vehicle).FirstOrDefault(c => c.Booster == booster)?.Name ?? vehicle;

    /// <summary>Why what is on this stand cannot be stacked on that pad now.</summary>
    public static string WhyNotStack(Stand s, int pad)
    {
        if (!On) return "no ground crew";
        if (s.Load.Length == 0) return "the stand is empty";
        if (s.ForTest) return "it stands on a test stand: back to the Gigabay first";
        Pad p = Look(pad);
        if (p.Tower == null) return "no tower stands there";
        if (S.Orders.Exists(o => o.Stand == s.Id)) return "it is on its way to a tower already";
        bool Coming(bool ship) => S.Orders.Exists(o => o.Pad == pad && o.Stand >= 0 && Yard!.Get(o.Stand)?.ForShip == ship) || JobAt(pad) is { Up: true } j && j.Booster == !ship;
        if (Coming(s.ForShip)) return "another one is on its way there";
        if (s.ForShip && p.Ship.Length > 0) return "a ship is on it already";
        if (!s.ForShip && p.Booster.Length > 0) return "a booster is on it already";
        if (p.Caught.Length > 0) return "the arms hold what they caught";
        return s.ForShip && p.Booster.Length == 0 && !Coming(false) ? "a booster goes on the mount first" : "";
    }

    /// <summary>What an order waits for before its stand sets off, "" when it can.</summary>
    private static string NotYet(Stand s, int pad)
    {
        Pad p = Look(pad);
        if (JobAt(pad) != null) return "the arms are at work";
        if (Crew.BoardOps.CarsAt(pad)) return "the crew's cars leave first";
        if (p.Caught.Length > 0) return "the arms hold what they caught";
        if (p.Ship.Length > 0) return "a ship is on the mount";
        if (s.ForShip && p.Booster.Length == 0) return "the booster goes first";
        return !s.ForShip && p.Booster.Length > 0 ? "a booster is on the mount" : "";
    }

    public static void Stack(Stand s, int pad)
    {
        string why = WhyNotStack(s, pad);
        if (why.Length > 0) { Money.Say($"{NameOf(s.Load)}: {why}.", false); return; }
        S.Orders.Add(new StackOrder { Stand = s.Id, Pad = pad });
        Money.Note($"{NameOf(s.Load)} goes to {PadName(pad)} to be stacked.");
    }

    /// <summary>A loaded stand to a tower, the way round its load will hang.</summary>
    private static string ToSlot(Stand s, int pad)
    {
        GroundYard y = Yard!;
        if (y.In(Slot[pad]) is { } there && there != s) { string no = Away(there); if (no.Length > 0) return $"{there.Name} is in the way ({no})"; return $"{there.Name} makes way first"; }
        double head = _net!.Find(Slot[pad])!.Head;
        double? end = null;
        if (Find(s.Load) is { } v && Body.Of(v) is { } b) end = Math.Abs(GroundYard.Wrap(head + s.Turn - (head + b.OnStand))) < Math.PI / 2 ? head : head + Math.PI;
        return y.Send(s, Slot[pad], end);
    }

    /// <summary>A stand out of a slot, to where the stands go afterwards.</summary>
    private static string Away(Stand s)
    {
        GroundYard y = Yard!;
        Spot? to = (S.Then == "factory" ? y.Free("factory", s.At) : null) ?? y.Free("yard", s.At) ?? y.Free("factory", s.At);
        return to == null ? "no free place" : y.Send(s, to.Id);
    }

    /// <summary>Why a stand cannot be sent anywhere now, "" when it can: also from the decks of a transporter that has not set off yet.</summary>
    public static string WhyNotMove(Stand s)
    {
        if (Yard is not { } y) return "no ground crew";
        for (int i = 0; i < 2; i++) if (s.Spot == Slot[i] && JobAt(i) is { } j && !(!j.Up && j.Stage < ArmStage.Lower)) return "the arms are at work over it";
        Rig? r = y.Carrier(s) ?? y.Doing(s);
        if (r is { Manual: true }) return $"{r.Name} is driven by hand";
        if (TestOps.For(s.Load) is { Stage: not (TestStage.Back or TestStage.Fetch) }) return "it is being tested";
        if (r?.Job is { Stage: not JobStage.Hold } job && !GroundYard.NotOff(job)) return $"{r.Name} is on its way to {(job.To.Length > 0 ? y.PlaceName(job.To) : "it")}: stop it first";
        return "";
    }

    /// <summary>The nearest free place in the yard or at the factory.</summary>
    public static Spot? FreeFor(Rig? r, Pt at, string kind) => Yard is { } y ? y.Net.Spots.Where(s => s.Kind == kind && (s.At - at).Len > 1 && y.FreeSpot(s, r)).OrderBy(s => (s.At - at).Len).FirstOrDefault() : null;

    /// <summary>A stand anywhere. "" it goes, else why not.</summary>
    public static string Move(Stand s, string to)
    {
        if (Yard is not { } y) return "no ground crew";
        for (int i = 0; i < 2; i++)
        {
            if (s.Spot == Slot[i] && JobAt(i) is { } j && !(!j.Up && j.Stage < ArmStage.Lower)) return "the arms are at work over it";
            if (to == Slot[i]) return s.Load.Length > 0 ? ToSlot(s, i) : y.Send(s, to);
        }
        if (WhyNotMove(s) is { Length: > 0 } no) return no;
        S.Orders.RemoveAll(o => o.Stand == s.Id);
        if ((y.Carrier(s) ?? y.Doing(s)) is { Job: { } had } w && GroundYard.NotOff(had)) { if (!y.FreeSpot(y.Net.Find(to)!, w)) return $"{y.PlaceName(to)} is taken"; y.Halt(w); }          // another place instead
        return y.Send(s, to);
    }

    // ------------------------------------------------------------------ propellant
    public static bool IsDry(Vehicle v) => _bound != null && _bound.Dry.Contains(v.Id);

    private static void Empty(Vehicle v)
    {
        PadFueling.Set(v, false);
        PropTransfer.Fill(v, PropTransfer.Propellant(v), 0, 400000);
    }

    public static string WhyNoFuel(int pad)
    {
        Pad p = Look(pad);
        if (p.Tower == null || !p.Stack) return "no stack there";
        if (JobAt(pad) != null) return "the arms are at work";
        if (TestOps.OnPad(pad) != null) return "a static fire is under way";
        if (PadFueling.IsOn(p.Tower)) return "it is being filled";
        if (Crew.BoardOps.Holds(pad) is { Length: > 0 } crew) return crew;
        if (PropTransfer.Get(p.Tower) != null) return "its tanks are being emptied";
        if (!S.Dry.Contains(p.Tower.Id)) return "its tanks are full";
        return Money.CanPay(Fleet.Propellant) ? "" : "not enough money";
    }

    /// <summary>A new stack whose crew goes aboard first: its propellant, paid for, is loaded afterwards.</summary>
    public static void Emptied(Vehicle v) { Empty(v); if (!S.Dry.Contains(v.Id)) S.Dry.Add(v.Id); }
    public static void FillNow(Vehicle v) { S.Dry.Remove(v.Id); if (PropTransfer.Get(v) is { } j) PropTransfer.Stop(j, "it is filled now"); PadFueling.Set(v, true); }

    /// <summary>REFUEL: the farm fills the stack.</summary>
    public static void Refuel(int pad)
    {
        string why = WhyNoFuel(pad);
        if (why.Length > 0) { Money.Say($"{PadName(pad)}: {why}.", false); return; }
        Vehicle v = Look(pad).Tower!;
        S.Dry.Remove(v.Id);
        Money.Pay(Fleet.Propellant, $"{NameOf(v.Id)}: propellant");
        PadFueling.Set(v, true);
        Money.Note($"{PadName(pad)}: {NameOf(v.Id)} is being filled.");
    }

    /// <summary>Why this stack must not be launched now (PadLaunch), "" when it may.</summary>
    public static string WhyNoLaunch(Vehicle v)
    {
        if (_bound == null || StarbasePad.PadOf(v) is not (>= 0 and var pad)) return "";
        if (Tower.IsBusy(v, v)) return "something hangs in its tower's arms: take it off first";
        if (Starfactory.EngineBook.WhyNot(v.Id) is { Length: > 0 } sick) return sick;
        if (Crew.BoardOps.Holds(pad) is { Length: > 0 } crew) return crew;
        if (IsDry(v)) return "its tanks are empty: REFUEL first (GROUND page, or the TOWER screen of mission control)";
        if (JobAt(pad) != null) return "the tower's arms are at work";
        if (TestOps.OnPad(pad) != null) return "a static fire is under way";
        if (Yard is { } y && (y.In(Slot[pad]) != null || y.Rigs.Exists(r => (r.At - _net!.Find(Slot[pad])!.At).Len < 30))) return "a transporter stands beside the mount: send it away on the GROUND page";
        return "";
    }

    // ------------------------------------------------------------------ the arms let go of a stage: through KSA's own decouple queue, without its charge
    private sealed record Cut(int Pad, bool Booster, GPose At, string? Name);
    private static readonly Dictionary<Decoupler, Cut> Cuts = new();
    private static readonly Dictionary<int, (string got, double asked)> _split = new();

    /// <summary>Crane: the vehicle by itself, from the mount, from the stack or off its stand. Null: not yet.</summary>
    public static string? Take(ArmJob j)
    {
        GroundSaved s = S;
        if (j.Up)
        {
            if (Yard?.With(j.Vehicle) is { } st) { st.Load = ""; st.Turn = 0; }
            return j.Vehicle;
        }
        string[] own = j.Booster ? s.Lower : s.Upper;
        if (own[j.Pad].Length > 0 && own[j.Pad] == j.Vehicle) { own[j.Pad] = ""; Note(j.Vehicle, null); return j.Vehicle; }
        if (_split.TryGetValue(j.Pad, out var got))
        {
            if (got.got.Length > 0 && Find(got.got) != null) { _split.Remove(j.Pad); LookAgain(); Note(got.got, null); return got.got; }
            if (Wall - got.asked < 4) return null;
        }
        if (Find(j.Vehicle) is not { } v || Body.Of(v, j.Booster) is not { } b) return null;
        if (PropTransfer.Get(v) != null || !v.HasPhysicsBubble) return null;
        if (Joint(b.Ref, j.Booster) is not { } link) { Log.Warn($"ground: no joint found to take the {(j.Booster ? "booster" : "ship")} off '{v.Id}'"); _split[j.Pad] = ("", Wall); return null; }
        var d = new Decoupler("KJ_Ground_Latch", new Decoupler.TemplateData { Key = "KJ_Ground_Latch", Connector = new Part.ConnectorReference { KeyRef = link.Id }, Force = 0 }) { Parent = link.ConnectionPart, Connector = link, Force = 0 };
        Cuts[d] = new Cut(j.Pad, j.Booster, GroundSite.Of(v, b.Ref), null);
        InputEvents.IActivateInputBuffer.Add(new InputEvents.IActivateInputData { Operation = InputEvents.ActivateOp.Decouple, Vehicle = v, Decoupler = d });
        _split[j.Pad] = ("", Wall);
        return null;
    }

    /// <summary>The joint under a ship (to the booster), or under a booster (to the mount).</summary>
    internal static Part.Connector? Joint(Part from, bool booster)
    {
        var seen = new Dictionary<Part, Part?> { [from] = null };
        var q = new Queue<Part>();
        q.Enqueue(from);
        while (q.Count > 0)
        {
            Part p = q.Dequeue();
            bool end = p.Template.Id.StartsWith("KJGSE_", StringComparison.Ordinal) || !booster && p.Template.Id == "KJV3_BOOSTER_CORE";
            if (end && seen[p] is { } before)
            {
                foreach (Part.Connection c in p.Connections)
                    if (ReferenceEquals(c.OtherPart(p), before))
                        return c.Connectors[0] as Part.Connector ?? c.Connectors[1] as Part.Connector;
                return null;
            }
            foreach (Part.Connection c in p.Connections)
                if (c.OtherPart(p) is { } o && seen.TryAdd(o, p)) q.Enqueue(o);
        }
        return null;
    }

    public static bool DecouplePrefix(Decoupler __instance, Vehicle oldVehicle, ref Vehicle? __result)
    {
        if (!Cuts.Remove(__instance, out Cut? cut)) return true;
        try
        {
            Quiet = true;
            Vehicle whole = __instance.Parent.FullPart.Tree?.OwningVehicle ?? oldVehicle;
            __result = whole.Split(__instance.Connector, 0.0, out _, NameFor(whole, __instance.Connector, cut));
            Vehicle? mine = __result != null && Body.Of(__result, cut.Booster) != null ? __result : Body.Of(whole, cut.Booster) != null ? whole : null;
            if (__result == null || mine == null) { Log.Warn($"ground: '{whole.Id}' did not come apart"); return false; }
            GroundHold.Set(mine, cut.At);
            _split[cut.Pad] = (mine.Id, Wall);
            Log.Info($"ground: '{mine.Id}' off '{(mine == whole ? __result.Id : whole.Id)}', without a push");
        }
        catch (Exception ex) { Log.Error("ground: letting go failed", ex); __result = null; }
        finally { Quiet = false; }
        return false;
    }

    /// <summary>An empty tower left behind is called one; the rest as in flight (Patches.SplitNamePrefix).</summary>
    private static string? NameFor(Vehicle whole, Part.Connector link, Cut cut)
    {
        Part.Connection c = link.Connection!;
        var it = new PartTreeIterator(Part.FindSplitRoot(c.Connectors[0].ConnectionPart, c.Connectors[1].ConnectionPart));
        while (it.GetNextNode() is Part p) if (!p.Template.Id.StartsWith("KJGSE_", StringComparison.Ordinal)) return null;
        string first = $"Starbase tower Pad {(cut.Pad == 0 ? 2 : 1)}", id = first;
        for (int i = 2; Universe.CurrentSystem!.All.TryGet(id, out Astronomical _); i++) id = $"{first} {i}";
        return id;
    }

    /// <summary>In the books: on the ground, by itself.</summary>
    private static void Note(string vehicle, string? tell)
    {
        foreach (Craft c in Fleet.In(vehicle)) { if (c.Vehicle != vehicle) continue; c.State = "ground"; if (tell != null) Fleet.Tell(c, tell); }
    }

    public static void OnStand(ArmJob j, Stand s, GPose at)
    {
        s.Load = j.Vehicle;
        s.Turn = GroundYard.Wrap(at.H - s.H);
        Note(j.Vehicle, $"lowered onto {s.Name.ToLowerInvariant()}");
        Log.Info(FormattableString.Invariant($"ground: '{j.Vehicle}' on {s.Name}, turned {s.Turn * 180 / Math.PI:0.0} deg"));
    }

    public static void OnMount(ArmJob j)
    {
        (j.Booster ? S.Lower : S.Upper)[j.Pad] = j.Vehicle;
        Note(j.Vehicle, $"stacked on {PadName(j.Pad)}");
    }

    // ------------------------------------------------------------------ new from the factory, or out of the hangar
    /// <summary>The stand a rolled out vehicle would come on: at the factory if there is one.</summary>
    public static Stand? StandForNew(bool booster) => Yard?.Stands.Where(s => !s.ForTest && s.ForShip == !booster && s.Load.Length == 0 && !Starfactory.PlantOps.Reserved(s) && Yard.Carrier(s) == null && Yard.Doing(s) == null && !Slot.Contains(s.Spot) && !S.Orders.Exists(o => o.Stand == s.Id))
        .OrderBy(s => s.Spot.StartsWith('F') ? 0 : 1).ThenBy(s => s.Kind == StandKind.Tall ? 1 : 0).FirstOrDefault();

    public static GPose PoseOn(Stand s, Shape b) => new(s.E, s.N, GroundSite.Paving(s.E) + s.Seat + b.Base, s.H + s.Turn);

    /// <summary>A vehicle just made: put on its stand.</summary>
    public static void Deliver(Vehicle v, Stand s)
    {
        if (Body.Of(v) is not { } b) return;
        s.Load = v.Id;
        s.Turn = b.OnStand;
        GroundHold.Set(v, PoseOn(s, b));
        PropTransfer.Fill(v, PropTransfer.Propellant(v), 0, 1e7);
        Note(v.Id, $"rolled out onto {s.Name.ToLowerInvariant()}");
    }

    /// <summary>A vehicle just made, where it was built.</summary>
    public static void Deliver(Vehicle v, GPose at, string tell)
    {
        GroundHold.Set(v, at);
        PropTransfer.Fill(v, PropTransfer.Propellant(v), 0, 1e7);
        Note(v.Id, tell);
    }

    // ------------------------------------------------------------------ every frame
    private static readonly Dictionary<string, double> _gone = new();
    private static readonly HashSet<Vehicle> _live = new(ReferenceEqualityComparer.Instance as IEqualityComparer<Vehicle>);
    private static double _errorAt;

    /// <summary>Main thread, once a frame.</summary>
    public static void Tick()
    {
        if (Universe.CurrentSystem == null || Program.IsEditorOpen || Wall < _errorAt) return;
        try
        {
            if (!Start()) { if (GroundHold.Any) GroundHold.Clear(); return; }
            double now = KsaBridge.Now, dt = double.IsNaN(_last) ? 0 : now - _last;
            _last = now;
            if (!(dt >= 0) || dt > 1e6) dt = 0;
            GroundSaved s = _bound!;
            GroundYard y = s.Yard!;
            Missing(s, y);
            MasseySite.Step(y, dt * y.Pace);
            y.Step(dt);
            Orders(s, y);
            Cranes(s, y, dt);
            Adopt(s);
            Crew.BoardOps.Step(s, y, dt);
            Restack(s);
            Hold(s, y);
            Looks(y, dt);
        }
        catch (Exception ex) { _errorAt = Wall + 5; Log.Error("ground crew", ex); }
    }

    /// <summary>What is no longer in the world (recovered, destroyed) leaves its place: after some seconds, a game being loaded has them later.</summary>
    private static void Missing(GroundSaved s, GroundYard y)
    {
        bool Lost(string id)
        {
            if (id.Length == 0) return false;
            if (Find(id) != null) { _gone.Remove(id); return false; }
            if (!_gone.TryGetValue(id, out double at)) { _gone[id] = Wall; return false; }
            if (Wall - at < 15 && Fleet.In(id).Count > 0) return false;             // in no book any more: taken in, or destroyed
            _gone.Remove(id);
            Log.Info($"ground: '{id}' is gone");
            return true;
        }
        foreach (Stand t in y.Stands) if (Lost(t.Load)) { t.Load = ""; t.Turn = 0; }
        foreach (string id in Starfactory.PlantOps.Ids()) if (!Starfactory.PlantOps.Swaps(id) && Lost(id)) Starfactory.PlantOps.Works?.Gone(id);
        for (int i = 0; i < 2; i++) { if (Lost(s.Lower[i])) s.Lower[i] = ""; if (Lost(s.Upper[i])) s.Upper[i] = ""; }
        if (s.Dry.Count > 0) s.Dry.RemoveAll(Lost);
        // renamed in the books after a split elsewhere: nothing to do, ids do not change on the ground
    }

    private static void Orders(GroundSaved s, GroundYard y)
    {
        for (int i = s.Orders.Count - 1; i >= 0; i--)
        {
            StackOrder o = s.Orders[i];
            if (o.Stand < 0)
            {
                // an empty stand for what the arms take down
                bool booster = o.Stand == -2;
                if (JobAt(o.Pad) is not { Up: false } j || j.Booster != booster) { s.Orders.RemoveAt(i); continue; }
                if (y.In(Slot[o.Pad]) != null || y.Bound(Slot[o.Pad]) != null) { if (StandReady(o.Pad, booster) != null || y.Bound(Slot[o.Pad]) is { Job.Stand: >= 0 }) s.Orders.RemoveAt(i); continue; }
                if (Crew.BoardOps.CarsAt(o.Pad)) continue;
                Pt at = _net!.Find(Slot[o.Pad])!.At;
                foreach (Stand f in y.Stands.Where(q => !q.ForTest && q.ForShip == !booster && q.Load.Length == 0 && y.Doing(q) == null).OrderBy(q => (q.At - at).Len))
                    if (y.Send(f, Slot[o.Pad]).Length == 0) { s.Orders.RemoveAt(i); break; }
                continue;
            }
            if (y.Get(o.Stand) is not { } st || st.Load.Length == 0) { s.Orders.RemoveAt(i); continue; }
            Rig? r = y.Carrier(st);
            if (st.Spot == Slot[o.Pad] && r?.Job?.Stage == JobStage.Hold && JobAt(o.Pad) == null)
            {
                string why = WhyNoArms(o.Pad);
                o.Why = why;
                if (why.Length > 0) continue;
                Part? mz = Tower.MechazillaOf(TowerAt(o.Pad)!);
                double l0 = mz != null ? Tower.Current(mz, "Lift") : 0, a0 = mz != null ? Tower.Current(mz, "ArmLeft") : -1;
                s.Arms.Add(new ArmJob { Pad = o.Pad, Vehicle = st.Load, Booster = !st.ForShip, Up = true, OverBooster = st.ForShip, Lift0 = double.IsNaN(l0) ? 0 : l0, Arms0 = double.IsNaN(a0) ? -1 : a0 });
                s.Orders.RemoveAt(i);
            }
            else if ((r?.Job == null || r.Job.Stage == JobStage.Hold) && y.Doing(st) is null or { Job.Stage: JobStage.Hold })
            {
                if (st.Spot == Slot[o.Pad] && r == null) { o.Why = "no transporter is under it"; if (y.Rigs.Exists(q => q.Job == null && q.Stand < 0 && !q.Manual)) { string no = Away(st); if (no.Length > 0) o.Why = no; } continue; }
                if (Wall < _askAt) continue;
                _askAt = Wall + 1;
                o.Why = NotYet(st, o.Pad);
                if (o.Why.Length == 0) o.Why = ToSlot(st, o.Pad);
            }
            else o.Why = "";
        }
    }

    private static readonly HashSet<string> _said = new();
    private static double _askAt;
    private static readonly double[] _joinAt = new double[2];

    private static void Cranes(GroundSaved s, GroundYard y, double dt)
    {
        foreach (int pad in s.Leave.ToArray()) if (!Crew.BoardOps.CarsAt(pad)) { s.Leave.Remove(pad); SendOff(s, y, pad); }
        if (s.Arms.Count == 0) return;
        foreach (ArmJob j in s.Arms.ToArray())
        {
            if (GroundArms.Of(j.Pad) is not { } c) continue;
            bool over = ArmsLogic.Run(j, c, dt, y.Pace);
            c.ShowYaw(over ? 0 : j.Yaw);
            if (!over) continue;
            s.Arms.Remove(j);
            if (j is { Up: true, Booster: false } && TowerAt(j.Pad) is { } done) GroundArms.Connect(done);
            LookAgain();
            Log.Info($"ground: arms of {PadName(j.Pad)} done, what hung in them never more than {j.Apart.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)} m off their height");
            // the stand out of the way, with what it carries
            if (!Crew.BoardOps.CarsAt(j.Pad)) SendOff(s, y, j.Pad); else if (!s.Leave.Contains(j.Pad)) s.Leave.Add(j.Pad);          // after the crew's cars
        }
    }

    private static void SendOff(GroundSaved s, GroundYard y, int pad)
    {
        if (y.In(Slot[pad]) is { } st && s.Then.Length > 0 && Away(st) is { Length: > 0 } no) Money.Say($"{st.Name} stays beside {PadName(pad)}: {no}.", false);
    }

    private static double _adoptAt;

    /// <summary>A ship that stands loose exactly where it stood on its booster (336 left an HLS so, its arms gone home): it is on the mount again, and is joined.</summary>
    private static void Adopt(GroundSaved s)
    {
        if (Wall < _adoptAt) return;
        _adoptAt = Wall + 3;
        for (int i = 0; i < 2; i++)
        {
            if (s.Upper[i].Length > 0 || JobAt(i) != null || MissionMenu.Busy || TowerAt(i) is not { } t || Look(i) is not { Booster.Length: > 0, Ship.Length: 0, Caught.Length: 0 } || !double.IsNaN(PadLaunch.TMinus(t)) || GroundArms.Of(i) is not { } c) continue;
            GPose m = c.Mount;
            foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
            {
                if (v.IsDisposed || v is KittenEva || ReferenceEquals(v, t) || v.Parent is not Celestial { Id: "Earth" } || s.Yard!.With(v.Id) != null || GroundHold.Is(v) || KsaBridge.EngineThrusting(v) || Body.Of(v) is not { Booster: false } b) continue;
                GPose at = GroundSite.Of(v, b.Ref), on = ArmsLogic.OnMount(m, b);
                if ((at.At - on.At).Len > 0.5 || Math.Abs(at.Z - on.Z) > 0.5) continue;
                _split.Remove(i);
                s.Upper[i] = v.Id;
                Log.Info($"ground: '{v.Id}' stands loose on the booster of {PadName(i)}: joined again");
                break;
            }
        }
    }

    /// <summary>Booster and ship on the mount, one over the other: they become one stack again, the real one.</summary>
    private static void Restack(GroundSaved s)
    {
        for (int i = 0; i < 2; i++)
        {
            if (s.Upper[i].Length == 0 || JobAt(i) != null || MissionMenu.Busy || Wall < _joinAt[i]) continue;
            _joinAt[i] = Wall + 20;
            string low = s.Lower[i].Length > 0 ? s.Lower[i] : TowerAt(i)?.Id ?? "";
            Craft? ship = Fleet.In(s.Upper[i]).FirstOrDefault(c => !c.Booster), booster = Fleet.In(low).FirstOrDefault(c => c.Booster);
            if (ship == null || booster == null || Find(s.Upper[i]) is not { } v) continue;
            string why = MissionMenu.Restack(i, ship, booster, Fleet.CountOf(v).Sats);
            if (why.Length > 0 && _said.Add($"{ship.Name} {why}")) Money.Say($"{PadName(i)}: {ship.Name} on {booster.Name} not joined: {why}.", false);
        }
    }

    /// <summary>The mission menu cleared a pad: nothing of ours stands there any more.</summary>
    public static void PadCleared(int pad)
    {
        if (_bound is not { } s) return;
        s.Lower[pad] = s.Upper[pad] = "";
        s.Arms.RemoveAll(a => a.Pad == pad);
        s.Orders.RemoveAll(o => o.Pad == pad);
        s.Leave.Remove(pad);
        s.Dry.RemoveAll(id => Find(id) is not { } v || StarbasePad.PadOf(v) == pad);           // the next stack may bear the same name, with full tanks
        _split.Remove(pad);
        Crew.BoardOps.Cleared(pad);
        LookAgain();
    }

    private static void Hold(GroundSaved s, GroundYard y)
    {
        _live.Clear();
        void Put(string id, Func<Body, GPose> at, Func<Body, double, GPose>? soon = null)
        {
            if (id.Length == 0 || Find(id) is not { } v || (GroundHold.BodyOf(v) ?? Body.Of(v)) is not { } b) return;
            _live.Add(v);
            GroundHold.Set(v, at(b), soon == null ? null : t => soon(b, t));
        }
        foreach (Stand t in y.Stands) Put(t.Load, b => PoseOn(t, b));
        foreach (var (id, at, soon) in Starfactory.PlantOps.Held()) Put(id, _ => at, soon == null ? null : (_, t) => soon(t));
        for (int i = 0; i < 2; i++)
        {
            if (s.Lower[i].Length == 0 && s.Upper[i].Length == 0 && JobAt(i) is not { Hangs: true }) continue;
            if (GroundArms.Of(i) is not { } c) continue;
            GPose m = c.Mount;
            Put(s.Lower[i], b => ArmsLogic.OnMount(m, b));
            Put(s.Upper[i], b => ArmsLogic.OnMount(m, b));
            if (JobAt(i) is { Hangs: true } j) Put(j.Vehicle, b => ArmsLogic.Hanging(j, c, b), (b, t) => ArmsLogic.Hanging(j, c, b, t));
        }
        // just let go, waiting for the arms to notice
        foreach (var (_, (got, _)) in _split) if (Find(got) is { } v) _live.Add(v);
        GroundHold.Keep(_live);
    }

    // ------------------------------------------------------------------ how it looks
    private static readonly Dictionary<int, GroundSite.Look> _looks = new();

    private static void Looks(GroundYard y, double dt)
    {
        foreach (Rig r in y.Rigs)
        {
            if (!_looks.TryGetValue(r.Id, out var w)) _looks[r.Id] = w = new GroundSite.Look();
            if (r.V == 0 && r.Side == 0 && r.Yaw == 0) continue;
            double step = Math.Min(dt, 0.2) * (r.Manual ? 1 : y.Pace);
            for (int i = 0; i < GroundSite.Lines * 4; i++)
            {
                // every wheel along its own way over the ground
                var (x, l) = GroundSite.WheelAt(i);
                double vx = r.V - r.Yaw * l, vy = r.Side + r.Yaw * x, v = Math.Sqrt(vx * vx + vy * vy);
                if (v < 1e-4) continue;
                double a = Math.Atan2(vy, vx), dir = 1;
                if (Math.Abs(a) > Math.PI / 2) { a = GroundYard.Wrap(a + Math.PI); dir = -1; }
                double d = Math.IEEERemainder(a - w.Steer[i], Math.PI), m = 0.7 * Math.Max(step, 0.005);
                w.Steer[i] = (float)GroundYard.Wrap(w.Steer[i] + Math.Clamp(d, -m, m));
                w.Roll[i] = (float)GroundYard.Wrap(w.Roll[i] + dir * v * step / GroundSite.WheelR);
            }
        }
    }

    /// <summary>With the launch site (StarbasePad.DrawSite).</summary>
    public static void Draw(IViewport viewport, Celestial c, int frame)
    {
        if (Yard is not { } y || !GroundSite.Ready(out _)) return;
        GroundSite.Draw(viewport, c, frame, y, r => _looks.TryGetValue(r.Id, out var w) ? w : _looks[r.Id] = new GroundSite.Look(),
            id => y.Get(id) is { Load.Length: > 0 } s && Find(s.Load) is { } v ? GroundHold.Shift(v, viewport.GetCamera()) : default);
        Crew.CrewSite.Draw(viewport, c, frame);
    }
}
