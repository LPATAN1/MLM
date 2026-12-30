using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Crew;

/// <summary>
/// The crew of a Starship HLS goes aboard at the tower (user 12-28): chosen in the menu, driven to the tower, up its lift, over the access arm into the ship's own lift
/// up in it and, once the ship's door is shut, into their seats (BoardLogic). The arm is the first thing away from the ship: until it is, no propellant, no tower arms, no launch.
/// For any other launch it stays turned away.
/// </summary>
internal static class BoardOps
{
    public const int Most = 4;
    private static CrewPlan? _plan;
    private static bool _asked;

    /// <summary>The arm, the lift and the cars are in the parts pack.</summary>
    public static CrewPlan? Plan
    {
        get
        {
            if (_asked) return _plan;
            _asked = true;
            try
            {
                string file = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(typeof(BoardOps).Assembly.Location) ?? ".") ?? ".", "KittenJebParts", "KJCREW", "crew.json");
                if (!File.Exists(file) || StaticObject.Find("KJCA_SWING") == null) { Log.Info("crew: no access arm in the parts pack, crews are aboard from the start"); return null; }
                _plan = CrewPlan.Load(file);
                Log.Info($"crew: access arm {_plan.Reach:0.0} m, {string.Join(" and ", _plan.Parts.Keys)}");
            }
            catch (Exception ex) { _plan = null; Log.Error("crew: the access arm stays out", ex); }
            return _plan;
        }
    }

    public static bool On => GroundOps.On && Plan != null;
    public static BoardJob? Job(int pad) => On && pad is 0 or 1 ? GroundOps.S.Board[pad] : null;
    public static AccessArm? Arm(int pad) => On && pad is 0 or 1 ? GroundOps.S.Access[pad] : null;

    // ------------------------------------------------------------------ who can go
    public static List<KittenRosterEntryData> Free() => Universe.KittenRoster.Kittens.Where(k => !k.Kia && !k.Retired && string.IsNullOrEmpty(k.AssignedVehicleId) && !Travels(k.Name)).ToList();
    private static bool Travels(string name) => On && GroundOps.S.Board.Any(j => j != null && j.Riders.Exists(r => r.Leg != Leg.Seated && r.Name == name));

    /// <summary>An HLS with a lift and seats (the ship, or the stack it is on).</summary>
    public static bool Fits(Vehicle v) => HlsElevator.Has(v) && HlsAirlock.Has(v) && v.Parts.Modules.Get<IVASeat>().Length > 0;
    public static int Seats(Vehicle v) { int n = 0; foreach (IVASeat s in v.Parts.Modules.Get<IVASeat>()) if (s.AssignedKittenHash == KeyHash.Zero) n++; return n; }
    public static int Aboard(Vehicle v) => v.Parts.Modules.Get<IVASeat>().Length - Seats(v);

    /// <summary>What the arm or the boarding forbids on this pad, "" when nothing.</summary>
    public static string Holds(int pad) =>
        Job(pad) is { Leaving: true } ? "its crew is getting off" : Job(pad) is { } j && !(j.AllSeated && Arm(pad)!.Away) ? "its crew is going aboard" : Arm(pad) is { Away: false } ? "the crew access arm is still at the ship" : "";

    /// <summary>The same for the chopsticks: free as soon as a crew that gets off is in the tower's lift and the access arm is back. Launch, propellant and fire wait until they are gone (Holds).</summary>
    public static string HoldsArms(int pad) => Job(pad) is { } j && j.Clear(Arm(pad)!) ? "" : Holds(pad);

    /// <summary>Cars that fetch a crew are still on this pad: no transporter comes or goes beside them.</summary>
    public static bool CarsAt(int pad) => Job(pad) is { Leaving: true } j && j.Cars.Exists(c => !c.Gone);

    public static string WhyNot(int pad)
    {
        if (!On) return "there is no access arm";
        GroundOps.Pad p = GroundOps.Look(pad);
        if (p.Tower == null || !p.Stack || !Fits(p.Tower)) return "no HLS stands there";
        if (Job(pad) != null) return Job(pad)!.Leaving ? "its crew is getting off" : "its crew is on the way";
        if (GroundOps.JobAt(pad) != null) return "the arms are at work";
        if (TestOps.OnPad(pad) != null) return "a static fire is under way";
        if (PadFueling.IsOn(p.Tower)) return "it is being filled";
        if (!double.IsNaN(PadLaunch.TMinus(p.Tower)) || Poll.LaunchPoll.Running(p.Tower)) return "a launch is under way";
        if (Seats(p.Tower) == 0) return "all its seats are taken";
        return Free().Count == 0 ? "no kitten is free" : "";
    }

    /// <summary>Why the crew of the ship on this pad cannot get off now, "" when it can.</summary>
    public static string WhyNotOff(int pad)
    {
        if (!On) return "there is no access arm";
        GroundOps.Pad p = GroundOps.Look(pad);
        if (p.Tower == null || !p.Stack || !Fits(p.Tower)) return "no HLS stands there";
        if (Job(pad) is { } j) return j.Leaving ? "its crew is getting off" : "its crew is on the way";
        if (Aboard(p.Tower) == 0) return "nobody is aboard";
        if (GroundOps.JobAt(pad) != null) return "the arms are at work";
        if (TestOps.OnPad(pad) != null) return "a static fire is under way";
        if (PadFueling.IsOn(p.Tower)) return "it is being filled";
        if (!double.IsNaN(PadLaunch.TMinus(p.Tower)) || Poll.LaunchPoll.Running(p.Tower)) return "stop the launch first";
        return HlsElevator.AnyEngineOn(p.Tower) ? "its engines are lit" : "";
    }

    // ------------------------------------------------------------------ orders
    /// <summary>The crew out of the ship: the arm and the cars come, down with them, and away. The tanks stay as they are.</summary>
    public static bool GetOff(int pad)
    {
        if (WhyNotOff(pad) is { Length: > 0 } no) { Money.Say($"{GroundOps.PadName(pad)}: {no}.", false); return false; }
        Vehicle v = GroundOps.Look(pad).Tower!;
        var names = new List<string>();
        foreach (IVASeat s in v.Parts.Modules.Get<IVASeat>()) if (s.AssignedKittenHash != KeyHash.Zero && Universe.KittenRoster.Find(s.AssignedKittenHash) is { } k) names.Add(k.Name);
        if (names.Count == 0) return false;
        int more = names.Count - Most;
        names = names.Take(Most).ToList();
        BoardJob j = BoardJob.StartOff(pad, v.Id, names, Plan!);
        GroundOps.S.Board[pad] = j;
        Money.Say($"{GroundOps.PadName(pad)}: {string.Join(", ", names)} get{(names.Count == 1 ? "s" : "")} off {ShipName(v.Id)}{(more > 0 ? $", the other {more} afterwards" : "")}.");
        Log.Info($"crew: {string.Join(", ", names)} off '{v.Id}' on pad {pad}, {j.Cars.Count} car(s){(more > 0 ? $", {more} more aboard" : "")}");
        return true;
    }

    /// <summary>A launch was called off: whoever is aboard can get off now, and how.</summary>
    public static void TellOff(Vehicle v)
    {
        int pad = On && Fits(v) && Aboard(v) > 0 ? StarbasePad.PadOf(v) : -1;
        if (pad >= 0) Money.Say($"{GroundOps.PadName(pad)}: the crew is still aboard {ShipName(v.Id)}. GET THE CREW OFF brings it down (GROUND page, or the TOWER screen of mission control).");
    }

    /// <summary>These kittens to the ship on this pad. fill: its tanks are emptied now and filled once they are aboard and the arm is away.</summary>
    public static bool Send(int pad, Vehicle v, IEnumerable<string> names, bool fill)
    {
        if (!On || !Fits(v)) return false;
        var free = Free().Select(k => k.Name).ToHashSet();
        List<string> go = names.Where(free.Contains).Distinct().Take(Math.Min(Most, Seats(v))).ToList();
        if (go.Count == 0) return false;
        BoardJob j = BoardJob.Start(pad, v.Id, go, Plan!);
        GroundOps.S.Board[pad] = j;
        if (fill) { GroundOps.Emptied(v); j.FillAfter = true; }
        Money.Say($"{GroundOps.PadName(pad)}: {string.Join(", ", go)} on the way to {ShipName(v.Id)}.");
        Log.Info($"crew: {string.Join(", ", go)} to '{v.Id}' on pad {pad}, {j.Cars.Count} car(s){(fill ? ", propellant afterwards" : "")}");
        return true;
    }

    /// <summary>The first free ones (mission control: nobody is chosen there).</summary>
    public static bool SendAny(int pad) => WhyNot(pad).Length == 0 && GroundOps.Look(pad).Tower is { } v && Send(pad, v, Free().Select(k => k.Name), false);

    private static string ShipName(string vehicle) => Fleet.In(vehicle).FirstOrDefault(c => !c.Booster)?.Name ?? vehicle;

    /// <summary>In their seats at once.</summary>
    public static void Skip(int pad) { if (Job(pad) is { Skip: false } j) { j.Skip = true; Log.Info($"crew: pad {pad}: {(j.Leaving ? "out of the ship" : "to their seats")} at once"); } }

    /// <summary>The pad is cleared: whoever was on the way goes home.</summary>
    public static void Cleared(int pad) { if (GroundOps.S.Board is { Length: 2 } b) { if (b[pad] != null) Log.Info($"crew: pad {pad} cleared, the boarding is off"); b[pad] = null; } }

    /// <summary>A game was loaded: what is saved must be whole.</summary>
    public static void Mend(GroundSaved s)
    {
        if (s.Board is not { Length: 2 }) s.Board = new BoardJob?[2];
        if (s.Access is not { Length: 2 }) s.Access = new[] { new AccessArm(), new AccessArm() };
        for (int i = 0; i < 2; i++)
        {
            s.Access[i] ??= new AccessArm();
            if (s.Board[i] is not { } j) continue;
            if (Plan == null || j.Pad != i || j.Cars.Count != j.Kinds.Count || j.Escort < 0 || j.Riders.Exists(r => r.Car < j.Escort || r.Car >= j.Cars.Count || r.Spot is < 0 or > 3)) { Log.Warn($"crew: the boarding saved for pad {i} does not fit, dropped"); s.Board[i] = null; }
            else Log.Info($"crew: pad {i} goes on: {j.Say(s.Access[i])}");
        }
        _lost[0] = _lost[1] = 0;
    }

    // ------------------------------------------------------------------ every frame
    private static readonly double[] _lost = new double[2];
    private static readonly string[] _said = { "", "" };

    public static void Step(GroundSaved s, GroundYard y, double dt)
    {
        if (Plan is not { } p || !(dt > 0)) return;
        for (int pad = 0; pad < 2; pad++)
        {
            BoardJob? j = s.Board[pad];
            AccessArm arm = s.Access[pad];
            if (j == null && arm.Away) continue;
            HlsShip? ship = null;
            bool alone = j != null && j.Clear(arm);          // down to the cars without the ship: the chopsticks may have taken it already
            if (alone) _lost[pad] = 0;
            else if (j != null)
            {
                if (GroundOps.Find(j.Ship) is { } v && StarbasePad.PadOf(v) == pad) { _lost[pad] = 0; if (Fits(v)) ship = new HlsShip(v, p); }
                else if (_lost[pad] == 0) _lost[pad] = Environment.TickCount64 / 1000.0;
                else if (Environment.TickCount64 / 1000.0 - _lost[pad] > 15) { Log.Info($"crew: '{j.Ship}' is gone from pad {pad}, the boarding is off"); s.Board[pad] = null; continue; }
            }
            if (j != null && ship == null && !alone) continue;                                 // a game just loaded: the arm stays where it is until the ship is there
            double carriage = j != null && ship != null && j.WantsArm(ship, arm) ? ArmsUp(pad, ship.Ship, dt) : double.NaN;
            int m = Math.Clamp((int)Math.Ceiling(dt / 0.1), 1, 3000);
            for (int i = 0; i < m; i++)
            {
                arm.Step(j != null && j.WantsArm(ship, arm) && arm.MayCome(carriage), dt / m);
                j?.Step(p, arm, ship, dt / m, q => Blocked(y, q));
            }
            if (j == null) continue;
            string say = j.Say(arm);
            if (say != _said[pad]) { _said[pad] = say; Log.Info($"crew: pad {pad}: {say}"); }
            if (j.FillAfter && j.AllSeated && arm.Away && ship != null)
            {
                j.FillAfter = false;
                GroundOps.FillNow(ship.Ship);
                Money.Say($"{GroundOps.PadName(pad)}: the crew of {ShipName(j.Ship)} is aboard and the access arm is away. Propellant loading begins.");
            }
            if (j.Over(arm)) { if (j.Leaving) Money.Note($"{GroundOps.PadName(pad)}: the crew of {ShipName(j.Ship)} is home."); s.Board[pad] = null; _said[pad] = ""; }
        }
    }

    // how fast the carriage goes up, and where it was last told to be
    private static readonly double[] _up = new double[2], _told = { double.NaN, double.NaN };

    /// <summary>The chopsticks open and up to the top of the tower, out of the access arm's way. Where their carriage is (0 the top); NaN: this tower has none.</summary>
    private static double ArmsUp(int pad, Vehicle v, double dt)
    {
        if (Tower.MechazillaOf(v) is not { } mz) return double.NaN;
        double now = Tower.Current(mz, "Lift");
        if (double.IsNaN(now) || AccessArm.Under(now) && Tower.Goal(mz, "Lift") < 0.004) { _up[pad] = 0; _told[pad] = double.NaN; return now; }
        if (double.IsNaN(_told[pad]) || Math.Abs(_told[pad] - Tower.Goal(mz, "Lift")) > 0.01)          // the first time, or somebody else moved it
        {
            _told[pad] = now; _up[pad] = 0;
            if (!PadLaunch.ArmsClear(v)) PadLaunch.OpenArms(v);
            Log.Info(FormattableString.Invariant($"crew: pad {pad}: the chopsticks go up out of the access arm's way (carriage {now:0.000})"));
        }
        _told[pad] = AccessArm.Up(_told[pad], ref _up[pad], Math.Min(dt, 60));
        Tower.Drive(mz, "Lift", _told[pad]);
        return now;
    }

    /// <summary>A transporter stands or drives there.</summary>
    private static bool Blocked(GroundYard y, Pt q)
    {
        foreach (Rig r in y.Rigs)
        {
            Pt d = q - r.At;
            if (Math.Abs(d.E) > 14 || Math.Abs(d.N) > 14) continue;
            double c = Math.Cos(r.H), n = Math.Sin(r.H);
            if (Math.Abs(d.E * c + d.N * n) < 11 && Math.Abs(d.N * c - d.E * n) < 6.2) return true;
        }
        return false;
    }
}

/// <summary>The HLS on the mount: its lift (HlsElevator), its airlock (HlsAirlock), its seats.</summary>
internal sealed class HlsShip : IBoardShip
{
    public readonly Vehicle Ship;
    private readonly CrewPlan _p;
    public HlsShip(Vehicle v, CrewPlan p) { Ship = v; _p = p; }

    public double Cage => HlsElevator.Time(Ship);
    public double GateOut => HlsElevator.Opening(Ship, HlsElevator.GateOut);
    public bool Moving => HlsElevator.Moving(Ship) || HlsAirlock.Cycle(Ship).Cycling || Part(HlsElevator.GateOut) || Part(HlsElevator.GateIn);
    private bool Part(string gate) => HlsElevator.Commanded(Ship, gate) ? !HlsElevator.IsOpen(Ship, gate) : !HlsElevator.IsShut(Ship, gate);

    /// <summary>Its floor, from the drawn cage: 35.07 m over the ship's foot is the floor at the airlock, and the railing a metre over it.</summary>
    public (double Out, double Up) CageAt => HlsElevator.CageToNose(Ship, double3.Zero) is { } c ? (c.Z, _p.Cage0 + c.X - 36.07) : (3.05, _p.Cage0);

    public void Deploy() => Tell(HlsElevator.Deploy(Ship));
    public void Lower(double clip) => Tell(HlsElevator.LowerTo(Ship, clip));
    public void Gate(bool open) => Tell(HlsElevator.SetGate(Ship, HlsElevator.GateOut, open));
    public void CycleIn() => HlsAirlock.CycleIn(Ship);
    private static string _told = "";
    private void Tell(string why) { if (why.Length > 0 && why != _told) { _told = why; Log.Warn($"crew: '{Ship.Id}': the lift does not go: {why}"); } }

    public bool Unseat(string name)
    {
        if (Universe.KittenRoster.Kittens.FirstOrDefault(k => k.Name == name) is not { } kit) return false;
        // whoever looks through its eyes is put outside first
        try { if (ViewportRegistry.MainViewport is { Mode: CameraMode.IVA } vp && vp.IvaController.Seat is IVASeat s && s.AssignedKittenHash == kit.NameHash) vp.SetCameraMode(CameraMode.Orbit); }
        catch (Exception ex) { Log.Debug($"crew: seat view: {ex.Message}"); }
        CrewRemoveResult r = Ship.RemoveCrew(kit.NameHash);
        if (r != CrewRemoveResult.Removed) { Log.Warn($"crew: {name} is not in a seat of '{Ship.Id}' ({r})"); return false; }
        kit.EndMission();
        if (kit.MissionCount > 0) kit.MissionCount--;          // it never flew: Seat counted it
        Log.Info($"crew: {name} out of its seat in '{Ship.Id}'");
        return true;
    }

    public bool Seat(string name)
    {
        if (Universe.KittenRoster.Kittens.FirstOrDefault(k => k.Name == name) is not { Kia: false } kit || !string.IsNullOrEmpty(kit.AssignedVehicleId)) { Log.Warn($"crew: {name} is somewhere else, not seated"); return false; }
        CrewSeatResult r = Ship.AddCrewToFirstAvailableSeat(kit.NameHash);
        if (r != CrewSeatResult.Seated) { Log.Warn($"crew: no seat for {name} ({r})"); return false; }
        kit.StartMission(Ship.Id);
        Log.Info($"crew: {name} in a seat of '{Ship.Id}'");
        return true;
    }
}
