using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Starfactory;
using KittenJeb.Modules;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>
/// The tests in the game (user 12-28): what TestLogic asks for, done with the real vehicles, the Gigabay's crane, the transporters and Massey's. The engines that fire are the
/// real ones: the vehicle is held (GroundHold), so they push against nothing.
/// </summary>
internal static class TestOps
{
    /// <summary>What a test costs besides the work on the engines: nitrogen, propellant, people; a leak welded.</summary>
    public const double CryoUsd = 4e5, FireUsd = 9e5, PadFireUsd = 2.5e6, WeldUsd = 2e5;

    private static readonly Crew Work = new();
    private static double _last = double.NaN, _errorAt;
    private static readonly Dictionary<string, double> _lost = new();
    private static double Wall => Environment.TickCount64 / 1000.0;

    public static List<TestJob> All => GroundOps.On ? GroundOps.S.Tests : None;
    private static readonly List<TestJob> None = new();
    public static TestJob? For(string vehicle) => vehicle.Length == 0 || All.Count == 0 ? null : All.Find(t => t.Vehicle == vehicle);
    public static TestJob? OnPad(int pad) => All.Count == 0 ? null : All.Find(t => t.Pad == pad);
    /// <summary>A game from before 376: what its static fires passed did not burn. They count as not done, once.</summary>
    public static void Unproven(GroundSaved s)
    {
        if (s.FireProof >= 1) return;
        s.FireProof = 1;
        foreach (Craft c in Money.S.Crafts)
            if (c.Fired) { c.Fired = false; Fleet.Tell(c, "its static fire does not count: no engine had lit"); Log.Info($"test: {c.Name}'s static fire is to be done again, no engine had lit"); }
        foreach (TestJob j in s.Tests) if (j.Fire && j.Stage != TestStage.Back) j.Single = j.Passed = false;
    }

    public static double LevelOf(TestJob j) => Work.Level(j);
    public static string Says(TestJob j) => TestLogic.Says(j, LevelOf(j));
    public static bool Watered(TestJob j) => Work.Wet.Contains(j.Name);
    public static void Forget() { _last = double.NaN; _lost.Clear(); Work.Wet.Clear(); Work.Swept.Clear(); TestFx.Clear(); }

    // ------------------------------------------------------------------ orders of the player
    public static double Price(Craft c, bool fire, bool pad = false) => pad ? PadFireUsd : fire ? FireUsd : CryoUsd + EngineBook.Work * (PlantSite.Layout(c.Hull).Length - c.Gone.Count);

    /// <summary>Why what stands in this place of the Gigabay cannot be sent to a test, "" when it can.</summary>
    public static string WhyNot(int place, bool fire)
    {
        if (PlantOps.WhyNotFetch(place) is { Length: > 0 } no) return no;
        if (EngineBook.In(place) is not { } c) return "it is not in the books";
        if (!MasseySite.HasModels || GroundOps.Yard is not { } y) return "Massey's is not there";
        if (fire && c.Booster) return "a booster has its static fire on the launch pad";
        if (fire && c.Gone.Count > 0) return "mount its engines first";
        if (fire && c.Out.Count > 0) return "a broken engine has to be changed first";
        StandKind k = new TestJob { Kind = c.Hull, Fire = fire }.Stand;
        if (All.Find(t => t.Pad < 0 && t.Stand == k) is { } o) return $"{o.Name} has that stand";
        if (!y.Stands.Exists(s => s.Kind == k)) return "Massey's stand is not there";
        if (c.Kind == Fleet.Upper.Ship && PlantOps.SatsIn(place) > 0) return "it has satellites aboard";
        if (c.Payload.Length > 0) return "it has a payload in its bay";
        return Money.CanPay(Price(c, fire)) ? "" : "not enough money";
    }

    public static void Start(int place, bool fire)
    {
        string no = WhyNot(place, fire);
        if (no.Length > 0) { Money.Say($"Place {place + 1}: {no}.", false); return; }
        Craft c = EngineBook.In(place)!;
        All.Add(new TestJob { Name = c.Name, Vehicle = c.Vehicle, Kind = c.Hull, Fire = fire });
        Money.Pay(Price(c, fire), $"{c.Name}: {(fire ? "static fire" : "cryo test")}");
        Money.Note(fire ? $"{c.Name} goes to Massey's for its static fire." : $"{c.Name} goes to Massey's for its cryo test.{(c.Gone.Count < PlantSite.Layout(c.Hull).Length ? " Its engines come out first." : "")}");
    }

    /// <summary>The booster on this mount, its engines lit where it stands: "" when it can be done now.</summary>
    public static string WhyNotPad(int pad)
    {
        GroundOps.Pad p = GroundOps.Look(pad);
        if (p.Tower == null) return "no tower stands there";
        if (p.Booster.Length == 0) return "no booster on the mount";
        if (p.Ship.Length > 0) return "the ship comes off first";
        if (p.Caught.Length > 0) return "the arms hold what they caught";
        if (GroundOps.WhyNoArms(pad) is { Length: > 0 } no) return no;
        if (global::KittenJeb.Game.Crew.BoardOps.Holds(pad) is { Length: > 0 } crew) return crew;          // nobody walks to the cars beside 33 engines
        if (Fleet.In(p.Booster).Find(c => c.Booster) is not { } b) return "it is not in the books";
        if (b.Gone.Count > 0) return "it has no engines, mount them in the Gigabay";
        if (EngineBook.WhyNot(p.Booster) is { Length: > 0 } sick) return sick;
        if (GroundOps.Yard is { } y && y.Net.Find(GroundOps.Slot[pad]) is { } slot && (y.In(slot.Id) != null || y.Rigs.Exists(r => (r.At - slot.At).Len < 40 || r.Job?.To == slot.Id))) return "a transporter stands beside the mount";
        return Money.CanPay(PadFireUsd) ? "" : "not enough money";
    }

    /// <summary>The pad where a booster from the Gigabay can have its static fire, -1: none is free.</summary>
    public static int PadFree()
    {
        for (int p = 0; p < 2; p++) if (GroundOps.Look(p) is { Tower: not null, Booster.Length: 0, Ship.Length: 0, Caught.Length: 0 }) return p;
        return -1;
    }

    /// <summary>Why a booster in the Gigabay cannot go to a pad for its static fire, "" when it can.</summary>
    public static string WhyNotToPad(int place) =>
        PlantOps.WhyNotFetch(place) is { Length: > 0 } no ? no : EngineBook.In(place) is not { } c ? "it is not in the books" : c.Gone.Count > 0 ? "mount its engines first"
        : EngineBook.WhyNot(c.Vehicle) is { Length: > 0 } sick ? sick : PadFree() < 0 ? "its static fire is on a pad, and none is free" : "";

    /// <summary>A booster fires on the launch mount (user 12-28): from the Gigabay it goes there, and the player starts it on the pad's page.</summary>
    public static void ToPad(int place)
    {
        if (WhyNotToPad(place) is { Length: > 0 } no) { Money.Say($"Place {place + 1}: {no}.", false); return; }
        int pad = PadFree();
        string name = EngineBook.In(place)!.Name;
        PlantOps.Fetch(place, pad.ToString());
        Money.Say($"{name} goes to {GroundOps.PadName(pad)} for its static fire. Once it is on the mount, start it there.");
    }

    public static void StartPad(int pad)
    {
        string no = WhyNotPad(pad);
        if (no.Length > 0) { Money.Say($"{GroundOps.PadName(pad)}: {no}.", false); return; }
        GroundOps.Pad p = GroundOps.Look(pad);
        Craft c = Fleet.In(p.Booster).Find(q => q.Booster)!;
        var j = new TestJob { Name = c.Name, Vehicle = p.Booster, Kind = 0, Fire = true, Pad = pad };
        TestLogic.Begin(j, Work, j.All);
        All.Add(j);
        PadLaunch.OpenArms(p.Tower!);
        Money.Pay(PadFireUsd, $"{c.Name}: static fire");
        Money.Note($"{c.Name}: static fire on {GroundOps.PadName(pad)}, it is being filled.");
    }

    /// <summary>Home without the test, or after it: what is in the tanks goes out first, a move that has not begun is given up.</summary>
    public static void SendHome(TestJob j)
    {
        j.Home = true;
        // the engine on the lift comes down, the others stay in
        if (j.Stage == TestStage.Strip && PlantOps.Works?.Jobs.Find(q => q.Name == j.Name && q.Strip) is { } out_ && out_.Swap.Count > out_.K + 1) out_.Swap.RemoveRange(out_.K + 1, out_.Swap.Count - out_.K - 1);
        if (j.Stage is TestStage.Load or TestStage.Hold or TestStage.Count or TestStage.Burn) j.Ask = "abort";
        if (j.Stage == TestStage.Fetch && PlantOps.MoveOf(j.Vehicle) is { Stage: "wait" } m) PlantOps.Cancel(m);
    }

    // ------------------------------------------------------------------ one moment
    /// <summary>Main thread, once a frame, after the Gigabay's own.</summary>
    public static void Tick()
    {
        if (Wall < _errorAt) return;
        try
        {
            if (GroundOps.Yard == null || PlantOps.Works == null) return;
            double now = KsaBridge.Now, dt = double.IsNaN(_last) ? 0 : now - _last;
            _last = now;
            if (!(dt >= 0) || dt > 1e6) dt = 0;
            foreach (TestJob j in All.ToArray())
            {
                if (Fleet.Named(j.Name) is { Vehicle.Length: > 0 } c) j.Vehicle = c.Vehicle;
                if (Gone(j)) { Log.Warn($"test: {j.Name} is not there any more, given up"); Work.Water(j, false); All.Remove(j); continue; }
                TestStage was = j.Stage;
                bool on = TestLogic.Step(j, Work, dt);
                if (j.Stage != was) Log.Info(FormattableString.Invariant($"test: {j.Name} {(j.Fire ? "static fire" : "cryo")} {was} -> {j.Stage}, tanks {LevelOf(j) * 100:0.0} %{(j.Result.Length > 0 ? ", " + j.Result : "")}"));
                if (on) continue;
                if (!j.Fire && Fleet.Named(j.Name) is { Gone.Count: > 0 }) Money.Say($"{j.Name} is in the Gigabay without engines. Mount them there when you want.");
                All.Remove(j);
                Work.Water(j, false);
            }
            MasseySite.Join = All.Exists(t => t.Fire && t.Pad < 0 && (t.Stage == TestStage.Set && t.T > 0 || t.Stage == TestStage.Ready && !t.Home || t.Live));
            TestFx.Tick(dt);
        }
        catch (Exception ex) { _errorAt = Wall + 5; Log.Error("tests", ex); }
    }

    /// <summary>It is no more where a test can go on: destroyed, taken in by the menu, or put somewhere else.</summary>
    private static bool Gone(TestJob j)
    {
        bool here = GroundOps.Find(j.Vehicle) != null && (j.Pad >= 0 ? GroundOps.Look(j.Pad).Booster == j.Vehicle : Work.InBay(j) || PlantOps.MoveOf(j.Vehicle) != null || GroundOps.Yard!.With(j.Vehicle) != null);
        if (here) { _lost.Remove(j.Name); return false; }
        if (!_lost.TryGetValue(j.Name, out double at)) { _lost[j.Name] = Wall; return false; }
        if (Wall - at < 20) return false;
        _lost.Remove(j.Name);
        return true;
    }

    /// <summary>The engines that may fire, by place: of the ship its six, of the booster all.</summary>
    internal static List<EngineController> Controllers(Vehicle v, bool booster)
    {
        var l = new List<EngineController>();
        var span = v.Parts.Own<EngineController>();
        for (int i = 0; i < span.Length; i++) if (booster ? EngineModes.IsCluster(span[i]) : EngineModes.ShipRaptor(span[i])) l.Add(span[i]);
        return l;
    }

    internal static bool SeaLevel(EngineController e) => e.Parent?.FullPart?.Template.Id.StartsWith("KJV3_R3_SL", StringComparison.Ordinal) == true;

    // ------------------------------------------------------------------ the crew
    private sealed class Crew : ITestCrew
    {
        public readonly HashSet<string> Wet = new(), Swept = new();
        private readonly Dictionary<string, (Vehicle v, int parts, Tank[] tanks, double kg)> _tanks = new();
        private double _tellAt;

        private static Craft? Book(TestJob j) => Fleet.Named(j.Name);
        private static int Place(TestJob j) => PlantOps.Works?.PlaceOf(j.Vehicle) ?? -1;
        private static int[] Places(TestJob j) => Enumerable.Range(0, PlantSite.Layout(j.Kind).Length).ToArray();

        public bool Bare(TestJob j) => Book(j) is { } c && c.Gone.Count >= PlantSite.Layout(j.Kind).Length && !Changing(j);
        private static bool Changing(TestJob j) => PlantOps.Works!.Jobs.Exists(q => q.Name == j.Name);

        public string Strip(TestJob j)
        {
            PlantWorks w = PlantOps.Works!;
            int at = Place(j);
            if (at < 0) return "it is not in its place";
            if (w.Jobs.Find(q => q.Name == j.Name) is { } on) return w.Says(on);
            if (PlantOps.MoveOf(j.Vehicle) is { Stage: "wait" } m) PlantOps.Cancel(m);
            if (PlantOps.Taken(at) is { Length: > 0 } no) return no;
            Craft c = Book(j)!;
            EngineBook.Numbers(c, w);
            w.Change(at, j.Name, j.Kind, Places(j).Where(i => !c.Gone.Contains(i)), 0, true);
            return "";
        }

        public bool InBay(TestJob j) => Place(j) >= 0 && PlantOps.MoveOf(j.Vehicle) is not { Hangs: true };
        public Stand? On(TestJob j) => GroundOps.Yard!.With(j.Vehicle);

        public string FromBay(TestJob j)
        {
            PlantWorks w = PlantOps.Works!;
            if (PlantOps.MoveOf(j.Vehicle) is { } m) return PlantWorks.Says(m);
            int at = Place(j);
            if (at < 0) return "it is not in the Gigabay";
            if (PlantOps.Taken(at) is { Length: > 0 } no) return no;
            w.Fetch(at, j.Name, j.Kind, j.Fire ? "F" : "C");
            return "";
        }

        public string ToPlace(TestJob j, Stand s)
        {
            GroundYard y = GroundOps.Yard!;
            if ((y.Carrier(s) ?? y.Doing(s)) is { Job: not null } r) return $"{r.Name} {r.Say}";
            // the crane still hangs over it
            if (PlantOps.MoveOf(j.Vehicle) != null) return "the crane lets go of it";
            double home = y.Net.Find(j.Spot)!.Head, h = GroundYard.Wrap(-s.Turn);          // the steel side to the quick disconnect: its Y axis to the east
            double end = Math.Abs(GroundYard.Wrap(home - h)) < Math.PI / 2 ? home : GroundYard.Wrap(home + Math.PI);
            return PlantOps.Ask("test " + j.Name, () => y.Send(s, j.Spot, j.Fire ? end : null));
        }

        public string ToBay(TestJob j, Stand s)
        {
            if (PlantOps.MoveOf(j.Vehicle) is { } m) return m.Why.Length > 0 ? m.Why : PlantWorks.Says(m);
            if (s == null) return "it is not on a stand";
            PlantWorks w = PlantOps.Works!;
            int to = w.PlaceFor();
            if (to < 0) return "no place is free in the Gigabay";
            w.TakeIn(j.Vehicle, j.Name, j.Kind, to);
            return "";
        }

        public string Alone(TestJob j)
        {
            GroundYard y = GroundOps.Yard!;
            Pt at = y.Net.Find(j.Spot)!.At;
            double off = j.Fire ? 36 : 26;
            if (y.Rigs.Find(q => (q.At - at).Len < off) is not { } r) return "";
            if (r.Manual) return $"{r.Name} stands there, driven by hand";
            if (r.Job == null && r.Stand < 0)
                PlantOps.Ask("alone " + r.Name, () => (y.Net.Spots.Where(p => p.Kind == "wait" && y.FreeSpot(p, r)).OrderBy(p => (p.At - at).Len).FirstOrDefault() ?? y.Free("factory", at) ?? y.Free("yard", at)) is { } to ? y.SendRig(r, to.Id) : "no free place");
            return $"{r.Name} drives out of the way";
        }

        public bool Join(TestJob j, bool on) => !j.Fire || (on ? MasseySite.Open && MasseySite.Sqd >= 0.999 : MasseySite.Sqd <= 0.001);

        // ---- tanks
        private (Vehicle v, Tank[] tanks, double kg)? Tanks(TestJob j)
        {
            if (GroundOps.Find(j.Vehicle) is not { } v) return null;
            if (_tanks.TryGetValue(j.Name, out var h) && ReferenceEquals(h.v, v) && h.parts == v.Parts.Count) return (v, h.tanks, h.kg);
            var l = new List<Tank>();
            // the propellant, not the thrusters' little ones, nor any of the pad it may be joined to
            foreach (Tank t in v.Parts.Own<Tank>()) if (PropTransfer.Capacity(v, new[] { t }) >= 5000 && t.Parent?.FullPart?.Template.Id.StartsWith("KJGSE", StringComparison.Ordinal) != true) l.Add(t);
            Tank[] a = l.ToArray();
            double kg = PropTransfer.Capacity(v, a);
            _tanks[j.Name] = (v, v.Parts.Count, a, kg);
            return (v, a, kg);
        }
        public double Level(TestJob j) => Tanks(j) is { kg: > 0 } t && PropTransfer.Full(t.v, t.tanks) is var f ? TestLogic.Both(f.lox, f.fuel) : 0;

        public void Fill(TestJob j, double to, double seconds)
        {
            if (Tanks(j) is not { } t || t.kg <= 0) return;
            bool fire = j.Fire && to > 0;
            double lox = fire ? 1 : to, fuel = fire ? TestLogic.Fuel(j) : double.NaN;
            if (PropTransfer.Get(t.v) is { } on) { if (on.FillTo == lox && on.FuelTo.Equals(fuel)) return; PropTransfer.Stop(on, "the test wants something else"); }
            PropTransfer.Fill(t.v, t.tanks, lox, t.kg * (j.Fire ? TestLogic.FireLevel(j) : 1) / seconds, fuel);
        }
        /// <summary>An emptying one goes on to the last drop.</summary>
        public void Still(TestJob j) { if (Tanks(j) is { } t && PropTransfer.Get(t.v) is { FillTo: > 0 } on) PropTransfer.Stop(on, "enough for the test"); }

        // ---- the fire
        public void Water(TestJob j, bool on)
        {
            if (on == Wet.Contains(j.Name)) { if (!on || Swept.Contains(j.Name)) return; }
            if (on) { Wet.Add(j.Name); Swept.Add(j.Name); } else { Wet.Remove(j.Name); Swept.Remove(j.Name); }
            if (j.Pad < 0 || GroundOps.TowerAt(j.Pad) is not { } t) return;
            foreach (Part p in t.Parts.Parts)
                if (p.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) { PadEffects.Set(p, "pad_trench", on); PadEffects.Set(p, "pad_deluge", on); }
        }

        public int Engines(TestJob j, int n)
        {
            if (GroundOps.Find(j.Vehicle) is not { } v) return 0;
            var all = Controllers(v, j.Booster);
            var ctl = Autopilots.For(v).Control;
            if (n <= 0)
            {
                foreach (EngineController e in all) if (e.IsActive) e.SetIsActive(v, false);
                if (VehicleControl.EngineOn(v)) ctl.SetEngine(false, 0);
                return 0;
            }
            if (j.Booster) { if (all.Exists(e => !e.IsActive && !EngineModes.Dead(e))) EngineModes.Set(v, ClusterSet.All33, true); }
            else
            {
                // one by itself: a sound sea-level one (the vacuum ones only with the rest), the same till the end
                EngineController? one = null;
                if (n == 1)
                {
                    var sea = all.FindAll(e => SeaLevel(e) && !EngineModes.Dead(e));
                    one = sea.Find(e => e.IsActive) ?? (sea.Count > 0 ? sea[j.Name.Sum(q => (int)q) % sea.Count] : null);
                    if (one == null) { foreach (EngineController e in all) if (e.IsActive) e.SetIsActive(v, false); if (VehicleControl.EngineOn(v)) ctl.SetEngine(false, 0); return 0; }
                }
                foreach (EngineController e in all)
                {
                    bool want = !EngineModes.Dead(e) && (one == null || ReferenceEquals(e, one));
                    if (e.IsActive != want) e.SetIsActive(v, want);
                }
            }
            // KSA puts the engine command out by itself while its flight computer has a burn to do
            if (v.FlightComputer.BurnMode == FlightComputerBurnMode.Auto) v.FlightComputer.BurnMode = FlightComputerBurnMode.Manual;
            ctl.SetEngine(true, 1);
            // what really burns, by its nozzles: a controller that is on proves nothing (375 passed two tests in which no engine had lit)
            var lit = Alight(v, j.Booster);
            int told = all.Where(e => e.IsActive).Sum(e => e.Rockets.Count(r => EngineModes.HealthOf(r) > 0)), burn = 0;
            // all of them have to burn; one that is out for two seconds ends it
            if (told > 0 && lit.Count >= told) { j.FullAt = KsaBridge.Now; burn = lit.Count; }
            else if (j.Lit > 0 && !double.IsNaN(j.FullAt) && KsaBridge.Now - j.FullAt < 2) burn = Math.Max(1, lit.Count);
            if (Wall > _tellAt)
            {
                _tellAt = Wall + 3;
                var (thrust, _, burning) = PadLaunch.Thrust(v);
                Log.Info(FormattableString.Invariant($"test: '{v.Id}' {TestLogic.Clock(j)}: {lit.Count} engines burn of {told} told to ({all.Count(e => e.IsActive)} of {all.Count} controllers), {burning} nozzles with exhaust, {thrust / 1e6:0.0} MN, tanks {Level(j) * 100:0.00} %, held {GroundHold.Is(v)}, in physics {v.HasPhysicsBubble}"));
            }
            return burn;
        }

        /// <summary>The Raptors of the craft that burn at this moment: gas goes through their nozzles.</summary>
        private static HashSet<Rocket> Alight(Vehicle v, bool booster)
        {
            var on = new HashSet<Rocket>();
            var mine = EngineModes.Raptors(v, booster).Select(q => q.r).ToHashSet();
            var en = v.Parts.RocketNozzles.ModulesAndAllStates.GetEnumerator();
            while (en.MoveNext())
            {
                var q = en.Current;
                if (q.State.ThrustFraction >= 0.01 && q.State.Performance.MassFlowRate > 0 && q.Module.Rocket is { } r && mine.Contains(r)) on.Add(r);
            }
            return on;
        }

        public int Broke(TestJob j, double dt)
        {
            if (!(dt > 0) || GroundOps.Find(j.Vehicle) is not { } v) return 0;
            int n = 0;
            double part = Math.Min(1, dt / TestLogic.BurnS(j));
            foreach (EngineController e in Controllers(v, j.Booster))
                if (e.IsActive)
                    foreach (Rocket r in e.Rockets.ToArray())
                        if (EngineModes.HealthOf(r) > 0 && EngineRisk.Dice.NextDouble() < Poll.Flaws.Chance(v, r, EngineRisk.PerFlight, false) * part && EngineModes.Fail(v, r)) n++;
            return n;
        }

        public void Slow(double most)
        {
            if (Universe.SimulationSpeed <= most * 1.0001) return;
            if (Universe.IsAutoWarpActive) Universe.AutoWarpStop(true);
            Universe.SetSimulationSpeed(most, false);
            Log.Info(FormattableString.Invariant($"test: time acceleration x{most:0} for the static fire"));
        }

        public void Ended(TestJob j, string how)
        {
            if (Book(j) is not { } c) return;
            string test = j.Fire ? "static fire" : "cryo test";
            switch (how)
            {
                case "passed" when !j.Fire: c.Cryo = true; Fleet.Tell(c, "cryo test passed"); Money.Say($"{c.Name}: cryo test passed, no leaks."); break;
                case "passed" when j.Shot < j.All: Fleet.Tell(c, "one sea-level engine fired 15 s at Massey's"); Money.Say($"{c.Name}: one engine fired well for 15 s. Next, all six for 1 min."); break;
                case "passed": c.Fired = true; Fleet.Tell(c, "static fire passed"); Money.Say($"{c.Name}: static fire passed, all {j.All} engines."); break;
                case "leak": Fleet.Tell(c, "a leak in the cryo test"); Money.Pay(WeldUsd, $"{c.Name}: leak welded"); Money.Say($"{c.Name}: a leak in a tank weld. Emptied, welded and tested again.", false); break;
                case "broke": Fleet.Tell(c, "static fire stopped, an engine broke"); Money.Say($"{c.Name}: static fire stopped, an engine broke. Change it in the Gigabay.", false); break;
                case "dark": Money.Say($"{c.Name}: no engine lit.", false); break;
                default: Money.Say($"{c.Name}: {test} stopped."); break;
            }
        }

        public double Dice() => EngineRisk.Dice.NextDouble();
    }
}
