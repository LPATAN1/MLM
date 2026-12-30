using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace KittenJeb.Game.GroundCrew;

/// <summary>Strip: its engines come out in the Gigabay (cryo). Fetch: the crane sets it on its test stand. Road, Set (everybody leaves, it is joined to the ground), Ready (waits for
/// the player), Load, then Hold (cryo) or Count and Burn (static fire), Drain, Repair (a leak), Back to the Gigabay, Over (without engines after a cryo: the player mounts them). Refit: only in older games. (The saved games keep the numbers.)</summary>
internal enum TestStage { Strip, Fetch, Road, Set, Ready, Load, Hold, Count, Burn, Drain, Repair, Back, Refit, Over }

/// <summary>One test of one vehicle, from the button to its place in the Gigabay again.</summary>
internal sealed class TestJob
{
    public string Name { get; set; } = "";
    public string Vehicle { get; set; } = "";
    /// <summary>Fleet.Upper as a number; 0: a booster.</summary>
    public int Kind { get; set; }
    /// <summary>A static fire, else a cryo test.</summary>
    public bool Fire { get; set; }
    /// <summary>A booster's static fire on this launch pad; -1: at Massey's.</summary>
    public int Pad { get; set; } = -1;
    public TestStage Stage { get; set; }
    /// <summary>Seconds in this stage.</summary>
    public double T { get; set; }
    /// <summary>Seconds its engines have burned in this firing, and how many are lit in it.</summary>
    public double Lit { get; set; }
    public int Shot { get; set; }
    /// <summary>One engine by itself has been fired well.</summary>
    public bool Single { get; set; }
    /// <summary>The share of the tanks at which it will spring a leak, over 1: so many hundredths of the hold; -1 it holds.</summary>
    public double LeakAt { get; set; } = -1;
    public bool Leaks { get; set; }
    /// <summary>How the last run ended: "", passed, leak, broke, dark (nothing lit), abort.</summary>
    public string Result { get; set; } = "";
    /// <summary>It has passed what it was brought for; the player sent it home.</summary>
    public bool Passed { get; set; }
    public bool Home { get; set; }
    /// <summary>What the player has just asked for: go1, go (all), abort.</summary>
    [JsonIgnore] public string Ask = "";
    [JsonIgnore] public string Why = "";
    /// <summary>When every engine that should burn was last seen to (game time).</summary>
    [JsonIgnore] public double FullAt = double.NaN;
    [JsonIgnore] public bool Booster => Kind == 0;
    [JsonIgnore] public int All => Booster ? 33 : 6;
    [JsonIgnore] public string Spot => Fire ? MasseyAt.Fire : Booster ? MasseyAt.Boost : MasseyAt.Ship;
    [JsonIgnore] public StandKind Stand => Fire ? StandKind.Fire : Booster ? StandKind.BoostCryo : StandKind.ShipCryo;
    /// <summary>Something is in its tanks, or is about to be: nobody moves it.</summary>
    [JsonIgnore] public bool Live => Stage is TestStage.Load or TestStage.Hold or TestStage.Count or TestStage.Burn or TestStage.Drain or TestStage.Repair;
}

/// <summary>Who does what a test asks for: the game (TestOps), or a bench.</summary>
internal interface ITestCrew
{
    /// <summary>Its engines are all out. Ask for it: "" done or nothing in the way, else what it waits for.</summary>
    bool Bare(TestJob j);
    string Strip(TestJob j);
    bool InBay(TestJob j);
    /// <summary>The stand it is on, null: none.</summary>
    Stand? On(TestJob j);
    string FromBay(TestJob j);
    string ToPlace(TestJob j, Stand s);
    string ToBay(TestJob j, Stand s);
    /// <summary>No transporter near it any more: "" gone, else who leaves.</summary>
    string Alone(TestJob j);
    /// <summary>Joined to the ground (or let go): true when it is so.</summary>
    bool Join(TestJob j, bool on);
    /// <summary>How full its tanks are, 0..1, and that they are filled or emptied to a share in about so long.</summary>
    double Level(TestJob j);
    void Fill(TestJob j, double to, double seconds);
    void Still(TestJob j);
    void Water(TestJob j, bool on);
    /// <summary>So many engines lit, 0 none. Gives how many burn.</summary>
    int Engines(TestJob j, int n);
    /// <summary>How many broke in this moment of burning.</summary>
    int Broke(TestJob j, double dt);
    /// <summary>No more time acceleration than this now.</summary>
    void Slow(double most);
    void Ended(TestJob j, string how);
    double Dice();
}

/// <summary>
/// The tests of Starbase (user 12-28): cryo of ship and booster at Massey's without engines, static fire of the ship in Massey's trench, of the booster on its launch pad.
/// Every moment asks again for what its stage needs, so a loaded game goes on by itself. No KSA in here.
/// </summary>
internal static class TestLogic
{
    public const double LeakChance = 0.02;
    /// <summary>The count begins at x1, not to be missed; from there the player may speed it up to this (user 12-28: "warp hasta x4 o igual algo más a los SF").</summary>
    public const double MostWarp = 10;
    public const double CryoLoadS = 540, HoldS = 300, FireLoadS = 300, DrainS = 270, CountS = 20, WaterS = 13, RepairS = 1800, JoinS = 45;
    /// <summary>A static fire's tanks (user 12-28: "el tanque de oxigeno a tope y el de metano con lo necesario"): of methane what it burns and a fifth more. A full booster has 740 t and its 33 burn
    /// about 6 t a second, a ship 340 t and its six about 1.1.</summary>
    public static double Fuel(TestJob j) => j.Booster ? 0.16 : j.Shot == 1 ? 0.04 : 0.24;
    /// <summary>Of a full load, the oxygen's part. Levels here are made of both so, whatever a craft's own tanks hold.</summary>
    public const double Oxygen = 0.78;
    public static double Both(double lox, double fuel) => Oxygen * lox + (1 - Oxygen) * fuel;
    public static double FireLevel(TestJob j) => Both(1, Fuel(j));
    /// <summary>User 12-28: one sea-level engine for 15 s, the six for a minute; the booster's 33 for 15 s.</summary>
    public static double BurnS(TestJob j) => j.Booster ? 15 : j.Shot == 1 ? 15 : 60;

    private static void To(TestJob j, TestStage s) { j.Stage = s; j.T = 0; j.Why = ""; }

    /// <summary>One moment of one test. False: it is over.</summary>
    public static bool Step(TestJob j, ITestCrew c, double dt)
    {
        if (!(dt >= 0)) dt = 0;
        string ask = j.Ask;
        j.Ask = "";
        if (ask == "abort") Abort(j, c);
        j.T += dt;
        switch (j.Stage)
        {
            case TestStage.Strip:
                if (j.Home) { To(j, TestStage.Over); return false; }
                if (j.Fire || c.Bare(j)) { To(j, TestStage.Fetch); break; }
                j.Why = c.Strip(j);
                break;
            case TestStage.Fetch:
                if (c.On(j) is { } on && on.Kind == j.Stand) { To(j, j.Home ? TestStage.Back : TestStage.Road); break; }
                if (j.Home && c.InBay(j)) { To(j, TestStage.Over); return false; }
                j.Why = c.FromBay(j);
                break;
            case TestStage.Road:
                if (j.Home) { To(j, TestStage.Back); break; }
                if (c.On(j) is not { } s) { To(j, TestStage.Fetch); break; }
                if (s.Spot == j.Spot && s.Up <= 0) { To(j, TestStage.Set); break; }
                j.Why = c.ToPlace(j, s);
                break;
            case TestStage.Set:
                if (j.Home) { To(j, TestStage.Back); break; }
                j.Why = c.Alone(j);
                if (j.Why.Length > 0) { j.T = 0; break; }
                if (c.Join(j, true) && j.T >= JoinS) To(j, TestStage.Ready);
                break;
            case TestStage.Ready:
                if (j.Home) { To(j, TestStage.Back); break; }
                c.Join(j, true);
                if (ask is not ("go" or "go1")) break;
                Begin(j, c, ask == "go1" ? 1 : j.All);
                break;
            case TestStage.Load:
            {
                double want = j.Fire ? FireLevel(j) : 1, now = c.Level(j);
                if (j.Fire && j.Pad < 0) c.Join(j, true);
                if (j.LeakAt is >= 0 and <= 1 && now >= j.LeakAt * want) { Leak(j, c); break; }
                if (now >= want - 0.012) { c.Still(j); if (j.Fire) c.Slow(1); To(j, j.Fire ? TestStage.Count : TestStage.Hold); break; }
                c.Fill(j, want, j.Fire ? FireLoadS : CryoLoadS);
                break;
            }
            case TestStage.Hold:
                if (j.LeakAt > 1 && j.T >= (j.LeakAt - 1) * HoldS) { Leak(j, c); break; }
                if (j.T < HoldS) break;
                End(j, c, "passed");
                break;
            case TestStage.Count:
                c.Slow(MostWarp);
                if (j.Pad < 0) c.Join(j, true);
                if (j.T >= WaterS) c.Water(j, true);
                if (j.T >= CountS) { j.Lit = 0; To(j, TestStage.Burn); }
                break;
            case TestStage.Burn:
            {
                c.Slow(MostWarp);
                c.Water(j, true);
                int n = c.Engines(j, j.Shot);
                if (n == 0) { if (j.Lit > 0 || j.T > 8) End(j, c, j.Lit > 0 ? "broke" : "dark"); break; }
                j.Lit += dt;
                if (c.Broke(j, dt) > 0) { End(j, c, "broke"); break; }
                if (j.Lit >= BurnS(j)) End(j, c, "passed");
                break;
            }
            case TestStage.Drain:
                // the water goes on a little over what still burns there
                if (j.T >= 6) c.Water(j, false);
                if (j.Fire && j.T < 8) { c.Engines(j, 0); break; }
                if (c.Level(j) > 0.0005) { c.Fill(j, 0, DrainS); break; }
                c.Still(j);
                if (j.Pad >= 0) { To(j, TestStage.Over); return false; }
                To(j, j.Leaks ? TestStage.Repair : j.Passed || j.Home || j.Result == "broke" ? TestStage.Back : TestStage.Ready);
                break;
            case TestStage.Repair:
                if (j.T < RepairS) break;
                j.Leaks = false;
                To(j, j.Home ? TestStage.Back : TestStage.Ready);
                break;
            case TestStage.Back:
                if (c.InBay(j)) { To(j, TestStage.Over); return false; }
                if (c.On(j) is not { } b) { j.Why = c.ToBay(j, null!); break; }
                if (b.Spot == j.Spot && !c.Join(j, false)) break;
                j.Why = c.ToBay(j, b);
                break;
            case TestStage.Refit:
                // a game from before 374: they went in again by themselves. Now the player mounts them, and changes what a static fire broke
                To(j, TestStage.Over);
                return false;
            case TestStage.Over: return false;
        }
        return true;
    }

    /// <summary>A run begins: what will come of it is decided now.</summary>
    public static void Begin(TestJob j, ITestCrew c, int shot)
    {
        j.Shot = shot; j.Result = ""; j.Lit = 0; j.Leaks = false;
        j.LeakAt = !j.Fire && c.Dice() < LeakChance ? 0.35 + 1.6 * c.Dice() : -1;
        To(j, TestStage.Load);
    }

    private static void Leak(TestJob j, ITestCrew c) { j.LeakAt = -1; j.Leaks = true; End(j, c, "leak"); }

    private static void End(TestJob j, ITestCrew c, string how)
    {
        if (j.Fire) c.Engines(j, 0);
        j.Result = how;
        if (how == "passed" && j.Fire && j.Shot < j.All) j.Single = true;
        else if (how == "passed") j.Passed = true;
        c.Ended(j, how);
        To(j, TestStage.Drain);
    }

    private static void Abort(TestJob j, ITestCrew c) { if (j.Stage is TestStage.Load or TestStage.Hold or TestStage.Count or TestStage.Burn) End(j, c, "abort"); }

    /// <summary>After a load, or from a file written by hand.</summary>
    public static bool Sound(TestJob? j) => j != null && j.Name.Length > 0 && double.IsFinite(j.T + j.Lit + j.LeakAt) && Enum.IsDefined(j.Stage) && j.Pad is >= -1 and <= 1 && !(j.Pad >= 0 && !j.Fire);

    /// <summary>The numbers of the count as they are said: T-12, T+3.</summary>
    public static string Clock(TestJob j) => j.Stage == TestStage.Count ? $"T-{Math.Max(0, Math.Ceiling(CountS - j.T)):0}" : j.Stage == TestStage.Burn ? $"T+{Math.Floor(j.Lit):0}" : "";

    /// <summary>What goes on, in a few words.</summary>
    public static string Says(TestJob j, double level)
    {
        string why = j.Why.Length > 0 ? ": " + j.Why : "", pc = $"{Math.Round(level * 100):0} %", m = j.Shot == 1 ? "one sea-level engine" : j.Booster ? "all 33 engines" : "all six engines";
        return j.Stage switch
        {
            TestStage.Strip => "its engines come out for the cryo test" + why,
            TestStage.Fetch => $"goes onto the {(j.Fire ? "static-fire" : "cryo")} stand{why}",
            TestStage.Road => "on its way to Massey's" + why,
            TestStage.Set => j.Why.Length > 0 ? j.Why : "is joined to the ground lines",
            TestStage.Ready => j.Result switch { "abort" => "stopped, ready to go again", "dark" => "no engine lit, ready to go again", "leak" => "leak welded, ready to go again", _ => j.Single ? "one engine fired well, ready for all six" : "ready for the test" },
            TestStage.Load => j.Fire ? $"oxygen to the brim and methane for the burn, {Math.Min(100, Math.Round(level / FireLevel(j) * 100)):0} %" : $"liquid nitrogen going in, {pc}",
            TestStage.Hold => $"full and under pressure, {Math.Min(100, j.T / HoldS * 100):0} % of the hold",
            TestStage.Count => j.T < WaterS ? $"{m}, the count runs" : $"{m}, water on",
            TestStage.Burn => $"{m} burning",
            TestStage.Drain => $"{j.Result switch { "passed" => "passed", "leak" => "it leaks", "broke" => "an engine broke", "dark" => "no engine lit", _ => "stopped" }}, tanks being emptied, {pc} left",
            TestStage.Repair => $"the leak is welded, {Math.Min(100, j.T / RepairS * 100):0} %",
            TestStage.Back => "goes back to the Gigabay" + why,
            _ => "done"
        };
    }
}
