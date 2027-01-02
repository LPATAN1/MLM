using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Starfactory;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Poll;

/// <summary>Engines swung without burning (the checks before a launch). Read by the flight computer's own step (GridFins.TvcPostfix).</summary>
internal static class GimbalTest
{
    /// <summary>What each is told, a part of its travel: -1..1 each way.</summary>
    public static readonly ConcurrentDictionary<GimbalController, (float y, float z)> Asked = new();
    /// <summary>The widest it was seen to go (rad).</summary>
    public static readonly ConcurrentDictionary<GimbalController, float> Seen = new();
}

/// <summary>
/// GO / NO GO before a launch (user 12-27, PLAN_STARFACTORY D): the stack's engines are looked at, those that swing are swung, the grid fins and the flaps are moved, in sight, and the pad is
/// gone over. Then it waits for the player, GO or NO GO, green or red: left alone it never launches (user 12-27). In red they may also look again or let the crew mend it. A launch of the exact kind
/// (RendezvousLaunch) is asked before its wait; tests and the trailer go straight to PadLaunch.Start.
/// </summary>
internal static class LaunchPoll
{
    /// <summary>One vehicle's checks. Kept with the game (OrderMemo).</summary>
    private sealed class Run
    {
        /// <summary>checks, hold (something red), go (all green), both waiting for the player's word, passed (asked before a wait: may go when its time comes).</summary>
        public string Stage = "checks";
        public double T, At;
        public bool Wait;
        public int Times;
        public double Last = double.NaN, SeenAt;
        public bool Told;
    }
    private static readonly ConditionalWeakTable<Vehicle, Run> Runs = new();
    private static readonly ConditionalWeakTable<Vehicle, PollPanel> Panels = new();
    private static readonly List<Vehicle> Asked = new();

    // when each thing is looked at, from the start (s)
    private static readonly (double a, double b) BEng = (0, 2.4), BGim = (2.0, 5.6), FinT = (5.2, 8.2), SEng = (7.4, 8.8), SGim = (8.6, 11.6), FlapT = (11.2, 15.2), PadT = (15.0, 16.4);
    private const double End = 16.8, Settle = 2.5;

    public static bool Running(Vehicle v) => Runs.TryGetValue(v, out Run? r) && r.Stage != "passed";
    public static bool Passed(Vehicle v) => Runs.TryGetValue(v, out Run? r) && r.Stage == "passed" && Money.Now - r.At is >= 0 and < 5 * 86400;
    public static bool Holding(Vehicle v) => Runs.TryGetValue(v, out Run? r) && r.Stage == "hold";
    public static string Status(Vehicle v) => Runs.TryGetValue(v, out Run? r) ? r.Stage == "hold" ? "NO GO: it holds, your call" : r.Stage == "go" ? "all green: GO or NO GO, your call" : "checks before the launch" : "";

    /// <summary>The player starts a launch.</summary>
    public static void Start(Vehicle v)
    {
        if (PadLaunch.Detect(v) && RendezvousLaunch.Takes(v)) return;          // to a depot: its own second, its own GO / NO GO
        if (!Config.Current.LaunchChecks || !PadLaunch.Detect(v)) { PadLaunch.Start(v); return; }
        Begin(v, false);
    }

    /// <summary>wait: only the checks; the countdown is somebody else's.</summary>
    public static bool Begin(Vehicle v, bool wait)
    {
        if (Running(v) || PadLaunch.Running(v)) return false;
        if (GroundCrew.GroundOps.WhyNoLaunch(v) is { Length: > 0 } why) { Money.Say($"'{v.Id}' cannot be launched: {why}.", false); return false; }
        double now = KsaBridge.Now;
        foreach (Craft c in Fleet.In(v.Id))
            if (c.Flaws.Where(f => f.FixedAt > 0).Select(f => f.FixedAt).DefaultIfEmpty(0).Max() is var till && till > now) { Money.Say($"{c.Name}: the crew works on it, {Dur.Of(till - now)} left.", false); return false; }
        var r = new Run { T = now, Wait = wait };
        Runs.AddOrUpdate(v, r);
        foreach (Craft c in Fleet.In(v.Id))
        {
            if (c.CheckedFor == c.Flights) continue;
            c.CheckedFor = c.Flights;
            foreach (Flaw f in c.Flaws) { f.SticksAt = 0; f.Stuck = false; }
            var at = PlantSite.Layout(c.Hull);
            c.Flaws.AddRange(Flaws.Draw(at.Length, Flaws.Swinging(c.Booster, at), c.Booster ? GridFins.Get(v)?.Fins.Length ?? 0 : 0, c.Booster ? 0 : Flaps.Get(v)?.Units.Length ?? 0, EngineRisk.Dice)
                .Where(f => !c.Out.Contains(f.At) || f.Kind is "fin" or "flap").Where(f => !c.Flaws.Exists(o => o.Kind == f.Kind && o.At == f.At)));
        }
        GridFins.Get(v)?.Held.Clear();          // stuck on an earlier flight, and mended since
        Flaps.Get(v)?.Held.Clear();
        PadLaunch.StopWarp(v);
        PadLaunch.OpenArms(v);
        GimbalTest.Seen.Clear();
        Radio.RadioOps.Say("poll");
        Log.Info($"'{v.Id}': checks before the launch: {string.Join(", ", Fleet.In(v.Id).Select(c => $"{c.Name} {c.Flaws.Count} finding(s) {string.Join("/", c.Flaws.Select(f => $"{f.Kind} {f.At}"))}"))}");
        return true;
    }

    public static void CallOff(Vehicle v, bool mend)
    {
        if (!Runs.TryGetValue(v, out Run? r)) return;
        Rest(v, r);
        Runs.Remove(v);
        Radio.RadioOps.Off();
        int n = 0, engines = 0;
        foreach (Craft c in Fleet.In(v.Id))
        {
            // where there is no Starfactory to change an engine in, the crew does it on the pad
            if (mend) { bool here = PlantOps.Works == null; n += Flaws.Mend(c.Flaws, KsaBridge.Now, here); }
            engines += c.Flaws.Count(f => f.FixedAt <= 0);
        }
        if (n > 0) Money.Pay(Math.Min(n * Flaws.RepairUsd, Math.Max(Money.S.Usd, 0)), $"{v.Id}: mended on the pad");
        Money.Say(n > 0 ? $"{v.Id}: launch called off. The crew mends it in {Dur.Of(Flaws.RepairSeconds)}." : engines > 0 && mend ? $"{v.Id}: launch called off. A Raptor is changed in the Gigabay." : $"{v.Id}: launch called off.", n > 0);
        Crew.BoardOps.TellOff(v);
    }

    private static List<(Craft c, Flaw f)> Open(Vehicle v) => Fleet.In(v.Id).SelectMany(c => c.Flaws.Where(f => f.FixedAt <= 0).Select(f => (c, f))).ToList();

    // ------------------------------------------------------------------ every frame, main thread
    public static void Update(Vehicle v)
    {
        if (!Runs.TryGetValue(v, out Run? r)) return;
        if (r.Stage != "passed" && !Asked.Contains(v)) Asked.Add(v);
        double now = KsaBridge.Now;
        if (r.Stage == "passed") { if (!KsaBridge.OnGround(v)) Runs.Remove(v); return; }
        // one long frame does not jump over the checks
        if (!double.IsNaN(r.Last) && PadLaunch.Behind(r.Last, now) is > 0 and var late) { r.T += late; r.At += late; }
        double dt = double.IsNaN(r.Last) ? 0 : Math.Clamp(now - r.Last, 0, PadLaunch.MaxStep);
        r.Last = now;
        if (r.Stage == "checks") PadLaunch.StopWarp(v);
        double t = now - r.T;
        Move(v, r, t, dt);
        if (r.Stage == "checks" && t >= End && (PadLaunch.ArmsClear(v) || t > End + 25))
        {
            r.At = now;
            r.SeenAt = now;
            r.Stage = Green(v, r, t) ? "go" : "hold";
            if (r.Stage == "go") Radio.RadioOps.Say("green");
            var seen = GimbalTest.Seen.Values.ToArray();
            Log.Info(FormattableString.Invariant($"'{v.Id}': checks done, {(r.Stage == "go" ? "GO" : "NO GO")}: {string.Join("; ", Rows(v, r, t).Select(x => $"{x.Label}: {x.Value}"))}. Gimbals seen moving: {seen.Count(a => a > 0.01)} of {seen.Length}, up to {(seen.Length > 0 ? seen.Max() * 180 / Math.PI : 0):0.0} deg"));
            if (r.Stage == "hold" && !r.Told) { r.Told = true; Money.Say($"{v.Id}: NO GO. The launch holds.", false); }
        }
        else if (r.Stage is "go" or "hold" && Math.Abs(now - r.SeenAt) >= 1)
        {
            // it stands there for as long as the player likes: what the lines say may change meanwhile (another one flies over, the arms)
            r.SeenAt = now;
            string is_ = Green(v, r, t) ? "go" : "hold";
            if (is_ != r.Stage) Log.Info($"'{v.Id}': {(is_ == "go" ? "GO" : "NO GO")} now: {string.Join("; ", Rows(v, r, t).Where(x => x.Level is not (1 or 2)).Select(x => $"{x.Label}: {x.Value}"))}");
            r.Stage = is_;
        }
    }

    private static bool Green(Vehicle v, Run r, double t) => Rows(v, r, t).All(x => x.Level is 1 or 2);

    /// <summary>Only from the player's GO (Draw).</summary>
    private static void Fly(Vehicle v, Run r)
    {
        Rest(v, r);
        if (r.Wait) { r.Stage = "passed"; r.At = KsaBridge.Now; return; }
        Runs.Remove(v);
        PadLaunch.Start(v);
    }

    private static void Rest(Vehicle v, Run r)
    {
        foreach (GimbalController g in v.Parts.Modules.Get<GimbalController>()) GimbalTest.Asked.TryRemove(g, out _);
        if (GridFins.Get(v) is { } f) f.Deployed = f.DeployOverride ?? false;          // left open they would stay so until it is well off the pad
    }

    /// <summary>0 before, 0..1 within, 1 after.</summary>
    private static double In((double a, double b) w, double t) => Math.Clamp((t - w.a) / (w.b - w.a), 0, 1);

    /// <summary>What a thing is told while it is tried: out one way, out the other, back. x 0..1 of its time.</summary>
    internal static double Swing(double x) => x <= 0 || x >= 1 ? 0 : Math.Sin(2 * Math.PI * x) * Math.Min(1, 8 * Math.Min(x, 1 - x));

    private static void Move(Vehicle v, Run r, double t, double dt)
    {
        var by = Fleet.In(v.Id);
        Swings(v, true, In(BGim, t), t, by.Find(c => c.Booster));
        Swings(v, false, In(SGim, t), t, by.Find(c => !c.Booster));
        if (GridFins.Get(v) is { HasFins: true } g && t > FinT.a && t < FinT.b + Settle && dt > 0)
        {
            var bad = by.Find(c => c.Booster)?.Flaws;
            var to = new double[g.Deflections.Length];
            for (int i = 0; i < to.Length; i++) to[i] = Swing(In(FinT, t - 0.25 * i)) * g.Fins[i].MaxDeflection * (Has(bad, "fin", i) ? 0.2 : 0.95);
            g.Deployed = true;
            GridFins.MarkAutopilot(g);
            GridFins.Command(g, to, dt);
        }
        else if (t >= FinT.b + Settle && r.Stage == "checks" && GridFins.Get(v) is { } still) still.Deployed = still.DeployOverride ?? false;
        if (Flaps.Get(v) is { } p && t > FlapT.a && t < FlapT.b)
        {
            var bad = by.Find(c => !c.Booster)?.Flaws;
            var to = new double[p.Units.Length];
            double each = (FlapT.b - FlapT.a) * 0.55, gap = (FlapT.b - FlapT.a - each) / Math.Max(to.Length - 1, 1);
            for (int i = 0; i < to.Length; i++)
            {
                double x = Math.Clamp((t - FlapT.a - gap * i) / each, 0, 1);
                var d = p.Units[i].Def;
                to[i] = d.Lo + (d.Hi - d.Lo) * 0.45 * Math.Sin(Math.PI * x) * (Has(bad, "flap", i) ? 0.25 : 1);
            }
            Flaps.Command(p, to);
        }
    }

    private static bool Has(List<Flaw>? l, string kind, int at) => l != null && l.Exists(f => f.Kind == kind && f.At == at);

    private static void Swings(Vehicle v, bool booster, double x, double t, Craft? c)
    {
        if (x <= 0) return;
        double end = booster ? BGim.b : SGim.b;
        if (t > end + Settle) { foreach (var (g, _) in Gimbals(v, booster, c)) GimbalTest.Asked.TryRemove(g, out _); return; }
        double turn = 4 * Math.PI * x, big = Math.Min(1, 6 * Math.Min(x, 1 - x)) * 0.75;
        foreach (var (g, at) in Gimbals(v, booster, c))
        {
            double k = Has(c?.Flaws, "gimbal", at) ? big * 0.2 : big;
            GimbalTest.Asked[g] = x >= 1 ? (0, 0) : ((float)(Math.Cos(turn) * k), (float)(Math.Sin(turn) * k));
        }
    }

    /// <summary>The engines that swing, each with its place in the craft (-1: not known).</summary>
    private static List<(GimbalController g, int at)> Gimbals(Vehicle v, bool booster, Craft? c)
    {
        var mine = EngineModes.Raptors(v, booster).Select(e => e.r).ToHashSet<Rocket>(ReferenceEqualityComparer.Instance);
        Rocket?[] at = c != null ? EngineBook.Rockets(v, c) : Array.Empty<Rocket?>();
        var l = new List<(GimbalController, int)>();
        foreach (GimbalController g in v.Parts.Modules.Get<GimbalController>())
            foreach (RocketNozzle n in g.Data.Nozzles)
                if (n.Rocket is { } r && mine.Contains(r)) { l.Add((g, Array.IndexOf(at, r))); break; }
        return l;
    }

    // ------------------------------------------------------------------ the lines
    private static PollRow Row(string label, (double a, double b) w, double t, Func<(string, int)> read)
        => t < w.a ? new PollRow(label, "", -1) : t < w.b ? new PollRow(label, "checking", 0) : read() is var (s, k) ? new PollRow(label, s, k) : default;

    private static List<PollRow> Rows(Vehicle v, Run r, double t)
    {
        var l = new List<PollRow>();
        var by = Fleet.In(v.Id);
        (string, int) Look(Craft? c, string kind, string fine)
        {
            var bad = c?.Flaws.Where(f => f.Kind == kind && f.FixedAt <= 0).ToList();
            return bad is not { Count: > 0 } ? (fine, 1) : (bad.Count == 1 ? Flaws.Name(bad[0], c!) : $"{bad.Count} found bad", 3);
        }
        void Engines(bool booster, (double, double) e, (double, double) g)
        {
            Craft? c = by.Find(x => x.Booster == booster);
            int n = EngineModes.Raptors(v, booster).Count, dead = c?.Out.Count ?? 0;
            if (n == 0) return;
            string who = booster ? "Booster" : "Ship";
            l.Add(Row(who + " engines", e, t, () => Look(c, "raptor", dead > 0 ? $"{n - dead} of {n} work" : $"all {n} ready") is var (s, k) ? (s, k == 1 && dead > 0 ? 2 : k) : default));
            l.Add(Row(who + " engines swing", g, t, () => Look(c, "gimbal", $"{(booster ? 13 : 3)} moved")));
        }
        Engines(true, BEng, BGim);
        if (GridFins.Get(v) is { HasFins: true } fins) l.Add(Row("Grid fins", FinT, t, () => Look(by.Find(c => c.Booster), "fin", $"{fins.Fins.Length} moved")));
        Engines(false, SEng, SGim);
        if (Flaps.Get(v) is { } flaps) l.Add(Row("Flaps", FlapT, t, () => Look(by.Find(c => !c.Booster), "flap", $"{flaps.Units.Length} moved")));
        l.Add(Row("Propellant", PadT, t, () =>
        {
            var (b, s) = Fill(v);
            double low = Math.Min(double.IsNaN(b) ? 1 : b, double.IsNaN(s) ? 1 : s);
            string say = double.IsNaN(b) ? $"ship {s * 100:0} %" : double.IsNaN(s) ? $"booster {b * 100:0} %" : $"booster {b * 100:0} %, ship {s * 100:0} %";
            return (say, low < 0.6 ? 3 : low < 0.9 ? 2 : 1);
        }));
        l.Add(Row("Tower and mount", PadT, t, () => PadLaunch.ArmsClear(v) ? ("arms open, held down", 1) : t < End + 25 ? ("the arms are opening", 0) : ("the arms are not open", 3)));
        l.Add(Row("Sky over the pad", PadT, t, () => Near(v) is { } o ? ($"{o} is in the air", 3) : ("clear", 1)));
        return l;
    }

    private static (double b, double s) Fill(Vehicle v)
    {
        var i = new Hud.FlightHud.Info();
        Hud.FlightHud.Propellant(v, i);
        return (i.Booster, i.Ship);
    }

    /// <summary>Another vehicle of ours in the air within 25 km.</summary>
    private static string? Near(Vehicle v)
    {
        double3 at = v.Orbit.StateVectors.PositionCci;
        foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!ReferenceEquals(o, v) && !o.IsDisposed && o is not KittenEva && ReferenceEquals(o.Orbit?.Parent, v.Orbit.Parent) && (o.Orbit!.StateVectors.PositionCci - at).Length() < 25_000
                && o.GetRadarAltitude() > 300 && o.GetSurfaceSpeed() > 5 && (StarshipControl.IsBooster(o) || StarshipControl.IsShipStage(o))) return o.Id;
        return null;
    }

    private static List<PollDot> Dots(Vehicle v, bool booster, double t)
    {
        var l = new List<PollDot>();
        Craft? c = Fleet.In(v.Id).Find(x => x.Booster == booster);
        Rocket?[] at = c != null ? EngineBook.Rockets(v, c) : Array.Empty<Rocket?>();
        var lay = c != null ? PlantSite.Layout(c.Hull) : Array.Empty<(double, double, bool Vac)>();
        var all = EngineModes.Raptors(v, booster);
        double x = In(booster ? BEng : SEng, t), sw = In(booster ? BGim : SGim, t);
        // from the middle outwards
        var order = all.OrderBy(e => (e.y - all.Average(q => q.y)) * (e.y - all.Average(q => q.y)) + (e.z - all.Average(q => q.z)) * (e.z - all.Average(q => q.z))).Select(e => e.r).ToList();
        foreach (var (r, y, z) in all)
        {
            int i = Array.IndexOf(at, r), k = order.IndexOf(r);
            bool vac = i >= 0 && i < lay.Length && lay[i].Vac, done = x * all.Count > k, swings = booster ? k < 13 : !vac;
            int level = EngineModes.HealthOf(r) <= 0 ? 3 : !done ? x > 0 && x * all.Count > k - 2 ? 0 : -1
                : Has(c?.Flaws, "raptor", i) ? 4 : swings && sw is > 0 and < 1 ? 0 : swings && sw >= 1 && Has(c?.Flaws, "gimbal", i) ? 4 : 1;
            l.Add(new PollDot((float)y, (float)z, vac ? 1.13f : 0.6f, level));
        }
        return l;
    }

    // ------------------------------------------------------------------ drawn
    /// <summary>The windows of all launches being asked about. Gives how many are open.</summary>
    public static int Draw(IGameViewport vp, int place)
    {
        if (Universe.CurrentSystem == null) return place;
        double now = KsaBridge.Now;
        Asked.RemoveAll(v => v.IsDisposed || !Running(v));
        foreach (Vehicle v in Asked.ToArray())
        {
            if (!Runs.TryGetValue(v, out Run? r)) continue;
            PollPanel p = Panels.GetValue(v, static _ => new PollPanel());
            Fill(p, v, r, now - r.T);
            if (Control.ControlRoom.On) continue;          // there the consoles and the director's desk have it
            Press(v, p.Draw(vp, v.Id, place++));
        }
        return place;
    }

    /// <summary>One of the buttons, from its window or from mission control.</summary>
    internal static void Press(Vehicle v, string key)
    {
        if (key.Length == 0 || !Runs.TryGetValue(v, out Run? r)) return;
        double now = KsaBridge.Now;
        switch (key)
        {
            case "again":
                foreach (Craft c in Fleet.In(v.Id)) Flaws.Again(c.Flaws, EngineRisk.Dice);
                r.T = now; r.Stage = "checks"; r.Times++; r.Last = double.NaN;
                Log.Info($"'{v.Id}': the checks once more");
                break;
            case "go":
                if (r.Stage != "go" || !Green(v, r, now - r.T)) { r.Stage = "hold"; break; }          // turned red as it was pressed
                Log.Info($"'{v.Id}': GO, by the pilot");
                Fly(v, r);
                break;
            case "fly":
                Log.Warn($"'{v.Id}': NO GO, and the pilot flies: {string.Join(", ", Open(v).Select(x => $"{x.c.Name} {Flaws.Name(x.f, x.c)} ({(x.f.Real ? "real" : "the sensor")})"))}");
                foreach (var (c, f) in Open(v)) Fleet.Tell(c, $"flies with it: {Flaws.Name(f, c)}");
                Fly(v, r);
                break;
            case "mend": CallOff(v, true); break;
            case "off": Log.Info($"'{v.Id}': NO GO, by the pilot"); CallOff(v, false); break;
        }
    }

    /// <summary>What its window says now, null: nothing is asked about it.</summary>
    internal static PollPanel? Seen(Vehicle v)
    {
        if (!Runs.TryGetValue(v, out Run? r) || r.Stage == "passed") return null;
        var p = new PollPanel();
        Fill(p, v, r, KsaBridge.Now - r.T);
        return p;
    }

    private static void Fill(PollPanel p, Vehicle v, Run r, double t)
    {
        var bad = Open(v);
        p.Title = "GO / NO GO: " + string.Join(" + ", Fleet.In(v.Id).OrderBy(c => c.Booster).Select(c => c.Name).DefaultIfEmpty(v.Id));
        p.Left = r.Stage == "checks" ? $"{Math.Max(End - t, 0):0} s" : "";
        double risk = 1 - bad.Aggregate(1.0, (a, x) => a * (1 - Flaws.Risk(x.f)));
        p.Text = r.Stage == "go" ? new[] { r.Wait ? "All is ready. With your GO it leaves in its launch second." : "All is ready. It waits for your word." }
            : r.Stage != "hold" ? new[] { r.Times > 0 ? "They look at everything once more." : "Everything is looked at and moved before it flies." }
            : bad.Count > 0 ? new[] { $"Flown like this, it goes wrong with a chance of {risk * 100:0} %.", r.Times == 0 ? "It may be the sensor: a second look tells more." : $"Looked at {r.Times + 1} times." }
            : new[] { "It is not ready to fly." };
        p.Rows = Rows(v, r, t);
        p.Dots = Dots(v, true, t);
        p.Dots2 = Dots(v, false, t);
        int no = p.Rows.Count(x => x.Level == 3);
        p.Verdict = r.Stage == "hold" ? ($"NO GO: {no} {(no == 1 ? "line" : "lines")} in red", 3) : r.Stage == "go" ? ("ALL GREEN: YOUR CALL", 1) : no > 0 ? ("checking, something is wrong", 3) : ("checking", 0);
        // what the crew can put right where it stands; a Raptor is changed in the Gigabay, and NO GO says so
        Ask(p, r.Stage, bad.Count > 0, bad.Exists(x => x.f.Kind != "raptor") || bad.Count > 0 && PlantOps.Works == null);
    }

    /// <summary>The buttons: always a GO and a NO GO; GO cannot be pressed before everything was looked at.</summary>
    internal static void Ask(PollPanel p, string stage, bool bad, bool here)
    {
        p.Buttons.Clear();
        if (stage == "hold")
        {
            p.Buttons.Add(("GO, FLY LIKE THIS", "fly", 2));
            p.Buttons.Add(("NO GO", bad && !here ? "mend" : "off", 1));
            p.Buttons.Add(("LOOK AGAIN", "again", 0));
            if (here) p.Buttons.Add(("NO GO, MEND IT", "mend", 0));
            return;
        }
        p.Buttons.Add(("GO", "go", stage == "go" ? 1 : -1));
        p.Buttons.Add(("NO GO", "off", 0));
    }

    /// <summary>For the look of it: something is wrong with the vehicle on the pad (KittenJeb window, STARSHIP).</summary>
    public static string PutFlaw(Vehicle v)
    {
        var by = Fleet.In(v.Id);
        if (by.Count == 0) return "";
        Craft c = by[EngineRisk.Dice.Next(by.Count)];
        var at = PlantSite.Layout(c.Hull);
        int moving = c.Booster ? GridFins.Get(v)?.Fins.Length ?? 0 : Flaps.Get(v)?.Units.Length ?? 0;
        var kinds = new List<string>();
        if (at.Length > 0) { kinds.Add("raptor"); kinds.Add("gimbal"); }
        if (moving > 0) kinds.Add(c.Booster ? "fin" : "flap");
        if (kinds.Count == 0) return "";
        string k = kinds[EngineRisk.Dice.Next(kinds.Count)];
        int[] sw = Flaws.Swinging(c.Booster, at);
        var f = new Flaw { Kind = k, Real = EngineRisk.Dice.NextDouble() < Flaws.HalfReal, At = k == "raptor" ? EngineRisk.Dice.Next(at.Length) : k == "gimbal" ? sw[EngineRisk.Dice.Next(sw.Length)] : EngineRisk.Dice.Next(moving) };
        if (c.Flaws.Exists(o => o.At == f.At && o.Kind == k)) return "";
        c.CheckedFor = c.Flights;
        c.Flaws.Add(f);
        return $"{c.Name}: {Flaws.Name(f, c)}";
    }
}
