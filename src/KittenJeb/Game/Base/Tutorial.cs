using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Base;

/// <summary>
/// The first base, step by step (user 12-25: "me molaria eso del mini tutorial interactivo cuando llegas con la HLS Cargo"): from the cargo ship just landed
/// to the first oxygen. Each step is seen done in the world itself, never by a "next" button: a game saved half way goes on where it was, and what the
/// player did on their own is not asked again. GameHudTutorial draws it: the card, and the arrow on the button that comes next.
/// </summary>
internal static class Tutorial
{
    /// <summary>What the steps look at, read once a frame.</summary>
    internal sealed class Facts
    {
        public bool ShipDown, LiftBusy, Rts, Moved, Zoomed, Turned;
        public string LiftText = "";
        public int CratesOut;
        /// <summary>The Optimus crate and the supply crate: 0 not seen, 1 on the lift or coming off it, 2 held and waiting for its place, 3 on its way or being set down, 4 put.</summary>
        public int Robots, Supply;
        public bool Kit, RobotsPicked, SupplyPicked;
        public int RobotsOut;
        public bool Raw, Processed, Parts;
        public int Solar, Battery;
        public bool Plant, Charger, MineZone;
        public int Built;
        public double O2Kg;
        public bool Old;                    // a colony past all this (a habitat, a lab, a T2)
        public string Open = "", Placing = "";
    }

    /// <summary>What the card says now: the thing to point at ("" nothing), how far it is.</summary>
    internal sealed record View(string Title, string Text, string Mark, double Have, double Need);

    private sealed record Step(string Id, Func<Facts, bool> Done, Func<Facts, View> Show);

    private const int Buildings = 5;        // two solar arrays, a battery, the refinery, the charging pad

    private static bool Settled(Facts f) => f.Kit || f.Plant || f.Old;

    private static readonly Step[] Steps =
    {
        new("rts", f => f.Rts || f.RobotsOut > 0 || Settled(f),
            f => new("Open the base view", "Your cargo ship is down. Everything in a base is done from above: click RTS OFF at the top of the screen.", "rts", 0, 1)),
        new("look", f => f.Moved && f.Zoomed && f.Turned || f.CratesOut > 0 || f.LiftBusy || Settled(f),
            f => new("Look around", $"{Tick(f.Moved)}W A S D: move\n{Tick(f.Zoomed)}mouse wheel: closer, farther\n{Tick(f.Turned)}Q / E: turn", "", (f.Moved ? 1 : 0) + (f.Zoomed ? 1 : 0) + (f.Turned ? 1 : 0), 3)),
        new("robots down", f => f.Robots >= 2 || f.RobotsOut > 0 || Settled(f), f => Down(f, f.Robots, f.CratesOut < 1, "Unload the robots", "The first crate holds your Optimus robots.")),
        new("robots put", f => f.Robots >= 4 || f.RobotsOut > 0 || Settled(f), f => Put(f.Robots, f.RobotsPicked, "Put the robots' crate down", "crate", "It will be the robots' home: leave room around it.")),
        new("robots out", f => f.RobotsOut > 0 || Settled(f), f => new("Wake up the robots", "Click ALL OUT. From now on they look for work by themselves.", "ALL OUT", 0, 1)),
        new("supplies down", f => f.Supply >= 2 || Settled(f), f => Down(f, f.Supply, f.CratesOut < 2, "Unload the supplies", "The second crate brings the parts of your first base and four machines.")),
        new("supplies put", Settled, f => f.Supply >= 4
            ? new("The supply crate opens", "The movers step aside and it opens by itself.", "", 0, 1)
            : Put(f.Supply, f.SupplyPicked, "Put the supplies near the robots", "crate 2", "It opens where you leave it.")),
        new("stockpiles", f => f.Raw && f.Processed && f.Parts, Piles),
        new("power", f => f.Solar >= 2 && f.Battery >= 1, f => f.Solar < 2
            ? Place(f, "POWER", "solar", "Give it power", "Two solar arrays to begin with.", f.Solar + f.Battery, 3)
            : Place(f, "POWER", "battery", "Give it power", "Now a battery, for when there is no sun.", f.Solar + Math.Min(f.Battery, 1), 3)),
        new("refinery", f => f.Plant, f => Place(f, "INDUSTRY", "plant", "Build the refinery", "It turns Moon soil into oxygen and metal.", 0, 1)),
        new("charger", f => f.Charger, f => Place(f, "INDUSTRY", "charger", "A charging pad", "Your excavators charge there.", 0, 1)),
        new("mine", f => f.MineZone, f => f.Placing == "area:mine"
            ? new("Mark where to dig", "Hold the LEFT button on the ground, drag about 20 x 20 m and let go. Keep it away from the buildings.", "", 0, 1)
            : Place(f, "MINING", "area:mine", "Mark where to dig", "The two excavators that came in the crate go there by themselves.", 0, 1)),
        new("first oxygen", f => f.O2Kg > 0.5, f => f.Built < Buildings
            ? new("The robots build your base", "They carry the parts, build and lay the cables. Speed up time if you like, and watch them work.", "", f.Built, Buildings + 1)
            : new("Wait for the first oxygen", "The excavators bring soil and the refinery starts by itself.", "", f.Built, Buildings + 1)),
    };

    /// <summary>A line of a list: ticked or not (GameHudTutorial draws the mark).</summary>
    private static string Tick(bool on) => on ? "+" : "-";

    private static View Down(Facts f, int crate, bool aboard, string title, string what)
    {
        if (f.LiftBusy) return new(title, $"The lift is working: {f.LiftText}.", "", 0.5, 1);
        if (aboard) return new(title, $"{what} Click UNLOAD.", "UNLOAD", 0, 1);
        return new(title, "The movers under it are taking it off the lift.", "", 0.8, 1);
    }

    private static View Put(int crate, bool picked, string title, string mark, string why)
    {
        if (crate >= 3) return new(title, "The movers are taking it there.", "", 0.7, 1);
        if (picked) return new(title, "Move the mouse to flat ground, turn it with Q / E and RIGHT CLICK to put it there.", "", 0.4, 1);
        return new(title, $"Click the crate. {why}", mark, 0, 1);
    }

    private static View Piles(Facts f)
    {
        int n = (f.Raw ? 1 : 0) + (f.Processed ? 1 : 0) + (f.Parts ? 1 : 0);
        if (f.Placing.StartsWith("zone:")) return new("Three stockpiles", "Hold the LEFT button on flat ground, drag about 15 x 15 m and let go.", "", n, 3);
        var (id, why) = !f.Parts ? ("zone:Parts", "Parts first: the robots empty the supply crate into it.") : !f.Processed ? ("zone:Processed", "Now Processed, for metal and oxygen.") : ("zone:Raw", "And Raw, for the soil you dig.");
        return Place(f, "STOCKPILES", id, "Three stockpiles", why, n, 3);
    }

    private static View Place(Facts f, string cat, string id, string title, string why, double have, double need) =>
        f.Placing == id ? new(title, "Green: it fits. Turn it with Q / E and LEFT CLICK to place it.", "", have, need)
        : f.Open == cat ? new(title, $"{why} Click its card.", "tile:" + id, have, need)
        : new(title, $"{why} Open {cat} in the BUILD bar.", "cat:" + cat, have, need);

    // ------------------------------------------------------------------ where it is
    private static readonly HashSet<string> _done = new();
    private static bool _looked, _shown;
    private static double _overAt = double.NaN;
    internal static int Count => Steps.Length;
    internal static int At { get; private set; }

    /// <summary>A step seen done stays done until another game is loaded (the base view closed, a robot back in its crate).</summary>
    internal static View? Next(Facts f, double wall)
    {
        if (!f.ShipDown && !f.Kit && !_shown) return null;
        for (int i = 0; i < Steps.Length; i++)
            if (!_done.Contains(Steps[i].Id) && Steps[i].Done(f))
            {
                _done.Add(Steps[i].Id);
                if (_shown) Log.Info($"Tutorial: '{Steps[i].Id}' done ({_done.Count}/{Steps.Length})");
            }
        // never over a colony that is already past it
        if (!_looked) { _looked = true; if (f.Old) foreach (Step s in Steps) _done.Add(s.Id); }
        At = Array.FindIndex(Steps, s => !_done.Contains(s.Id));
        if (At >= 0)
        {
            if (!_shown) { _shown = true; Log.Info($"Tutorial: shown, at '{Steps[At].Id}' ({At + 1}/{Steps.Length})"); }
            if (At > 0 && !f.Rts) return new("Back to the base view", "Click RTS OFF at the top of the screen to go on.", "rts", 0, 1);
            return Steps[At].Show(f);
        }
        At = Steps.Length;
        if (!_shown) return null;
        if (double.IsNaN(_overAt)) _overAt = wall;
        if (wall - _overAt > 45) { Finish(); return null; }
        return new("Your base is alive!", "First oxygen made on the Moon. OBJECTIVES tells you what comes next: a habitat, a printer, a lab. And save your game!", "", 1, 1);
    }

    internal static bool Over => At >= Steps.Length;

    /// <summary>Not again, in any game (BASE window, or skipped): the player knows.</summary>
    internal static void Finish()
    {
        Log.Info(Over ? "Tutorial: finished" : $"Tutorial: skipped at step {At + 1}");
        Config.Current.TutorialOff = true;
        Config.Save();
        Reset();
    }

    internal static void Restart() { Config.Current.TutorialOff = false; Config.Save(); Reset(); }

    internal static void Reset() { _done.Clear(); _looked = _shown = false; _overAt = double.NaN; At = 0; _read = null; StarAntRts.Moved = StarAntRts.Zoomed = StarAntRts.Turned = false; }

    // ------------------------------------------------------------------ reading the world
    private static Facts? _read;
    private static double _readAt;
    private static object? _system;

    /// <summary>The world, looked at four times a second; what the player's hands do, every frame.</summary>
    internal static Facts Read(string open)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (!ReferenceEquals(_system, Universe.CurrentSystem)) { _system = Universe.CurrentSystem; Reset(); }
        if (_read == null || wall - _readAt > 0.25 || wall < _readAt) { _read = World(); _readAt = wall; }
        Facts f = _read;
        f.Rts = StarAntRts.On; f.Moved = StarAntRts.Moved; f.Zoomed = StarAntRts.Zoomed; f.Turned = StarAntRts.Turned;
        f.RobotsPicked = StarAntRts.Picked is Vehicle p && !CargoLift.IsSupply(p);
        f.SupplyPicked = StarAntRts.Picked is Vehicle q && CargoLift.IsSupply(q);
        f.Open = open; f.Placing = BaseUi.PlacingWhat;
        return f;
    }

    private static Facts World()
    {
        var f = new Facts();
        if (StarAntRts.CargoShip() is Vehicle ship && CargoLift.IsStarterShip(ship) && Econ.Cargo.Usual(ship.Id) && ship.Orbit?.Parent is not Celestial { Id: "Earth" } && KsaBridge.OnGround(ship))
        {
            f.ShipDown = true;
            f.CratesOut = CargoLift.CratesOut(ship);
            string auto = CargoLift.AutoText(ship);
            f.LiftBusy = auto.Length > 0 || CargoLift.Moving(ship) || CargoLift.Fetching(ship);
            f.LiftText = auto.Length > 0 ? auto : CargoLift.Text(ship).TrimEnd(' ', '.');
        }
        foreach (Vehicle k in StarAntRts.AllCrates())
        {
            int at = Stage(k);
            if (CargoLift.IsSupply(k)) f.Supply = Math.Max(f.Supply, at); else f.Robots = Math.Max(f.Robots, at);
        }
        foreach (Optimus.Bot b in Optimus.AllBots()) if (b.At != Optimus.Where.Seat) f.RobotsOut++;
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (s.Kind == "zone") { if (s.Zone == ZoneKind.Raw) f.Raw = true; else if (s.Zone == ZoneKind.Processed) f.Processed = true; else f.Parts = true; continue; }
            if (ColonyKit.Is(s)) { f.Kit = true; continue; }
            switch (s.Bp.Id)
            {
                case "solar": f.Solar++; if (s.Complete && f.Solar <= 2) f.Built++; break;
                case "battery": f.Battery++; if (s.Complete && f.Battery <= 1) f.Built++; break;
                case "plant": if (!f.Plant && s.Complete) f.Built++; f.Plant = true; break;
                case "charger": if (!f.Charger && s.Complete) f.Built++; f.Charger = true; break;
                case "habitat": case "refinery_t2": case "lab_process": case "lab_science": case "solar_t2": case "solar_t3": if (s.Complete) f.Old = true; break;
            }
        }
        f.MineZone = MiningWorld.Areas.Any(a => a.Kind == "mine");
        f.O2Kg = Research.O2MadeKg;
        return f;
    }

    private static int Stage(Vehicle crate)
    {
        if (CargoLift.TakingOff(crate)) return 1;
        if (StarAntCarry.OfCrate(crate) is { } job) return job.Stage == StarAntCarry.Stage.Carry && !job.HasGoal ? 2 : 3;
        if (CargoLift.OutwardZ(StarAnt.CcfOf(crate)) != null) return 2;          // left on the lift, nobody at it: the player's click sends a team
        return KsaBridge.OnGround(crate) ? 4 : 1;
    }
}
