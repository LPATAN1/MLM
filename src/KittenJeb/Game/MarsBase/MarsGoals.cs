using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Base;
using KSA;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// The RTS view's own things for Mars (428, user 01-01-2027: "me faltan indicadores etc... para el RTS hechos solo para Marte"): until then it asked for the Moon's refinery and its ice drill there. What a landing on Mars is
/// for is the propellant that takes the ship home; these are the steps to it, in order.
/// </summary>
internal static class MarsGoals
{
    public readonly record struct Now(int CratesOff, int RobotsOut, int Rtgs, double PowerKw, int Plants, double MadeT, int Sqds, bool Joined, double AboardT, double HomeT, int Pads);
    public readonly record struct Step(string Title, string Hint, double Have, double Need, string Build);

    /// <summary>The steps, pure (bench MARSLIFT=1).</summary>
    public static List<Step> Steps(in Now n)
    {
        double home = Math.Max(1, n.HomeT);
        return new()
        {
            new("Both loads off the ship", "UNLOAD, then right click its place. Once the first crate is off, UNLOAD again for the second", Math.Min(n.CratesOff, 2), 2, ""),
            new("Robots out of their crate", "Click the Optimus crate, then ALL OUT. They build everything here", Math.Min(n.RobotsOut, 1), 1, ""),
            new("Power that works at night", "BUILD > POWER: radioisotope unit. Dust and night do not stop it", Math.Min(n.Rtgs, 1), 1, "POWER"),
            new("250 kW of power", "Solar arrays, all cabled together. It is what the propellant plant takes at its lowest setting", Math.Min(n.PowerKw, 250), 250, "POWER"),
            new("Build the propellant plant", "BUILD > MARS. Methane and oxygen out of the air and the ice under the ground", Math.Min(n.Plants, 1), 1, "MARS"),
            new("Make the first 10 t of propellant", "More power makes it faster. ECO 250 kW, NORMAL 1 MW, MAX 2.5 MW", Math.Min(n.MadeT, 10), 10, ""),
            new("Build the refuelling robot", "BUILD > MARS, near the ship. Within 150 m of the plant, or piped to it from any distance", Math.Min(n.Sqds, 1), 1, "MARS"),
            new("Join it to the ship", "Click the robot, then CONNECT. It drives to her port by itself", n.Joined ? 1 : 0, 1, ""),
            new("Fill her for the way up", FormattableString.Invariant($"{n.AboardT:0} of {home:0} t aboard: what the liftoff to orbit takes"), Math.Min(n.AboardT, home), home, ""),
            new("A landing pad for the next ship", "BUILD > MARS: melted ground. No dust and no stones thrown about", Math.Min(n.Pads, 1), 1, "MARS"),
        };
    }

    private static Now _now;
    private static double _at = double.NegativeInfinity;

    /// <summary>As things are on this world, looked at twice a second.</summary>
    public static Now Read(string body)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _at < 0.5) return _now;
        _at = wall;
        var here = BaseWorld.Sites.Where(s => s.Body == body && (s.Complete || MarsWorks.Ready(s)) && !s.Demolish).ToList();
        int N(string bp) => here.Count(s => s.Bp.Id == bp);
        Vehicle? ship = StarAntRts.Ship() is { IsDisposed: false } sh && sh.Parent?.Id == body ? sh : null;
        double aboard = 0, home = 0; bool joined = false; int off = 0;
        if (ship != null)
        {
            off = CargoLift.CratesOut(ship);
            aboard = Vent.TankPropellant(ship) / 1000; home = MarsAscent.Needs(ship) / 1000;
            joined = MarsSqd.Robots.Values.Any(r => r.Ship == ship.Id && (r.Phase == MarsSqd.Phase.Joined || r.SentKg > 1)) || aboard >= home;
        }
        return _now = new Now(off, Optimus.AllBots().Count(b => b.At == Optimus.Where.Out), N("mars_rtg"), BasePower.Nets.Where(n => n.Sites.Any(s => s.Body == body)).Sum(n => n.Gen) / 1000, N("mars_plant") + N(MarsWorks.FarmId),
            here.Sum(s => MarsWorks.Of(s)?.MadeKg ?? 0) / 1000, N("mars_sqd"), joined, aboard, home, N("mars_pad"));
    }

    /// <summary>Oxygen and methane in the plants' own tanks (kg), what they hold full, what they make an hour.</summary>
    public static (double lox, double ch4, double full, double rate, int plants) Tanks(string body)
    {
        double lox = 0, ch4 = 0, rate = 0, full = 0; int n = 0;
        foreach (BaseWorld.Site s in BaseWorld.Sites)
            if (s.Body == body && MarsWorks.Ready(s) && MarsWorks.Of(s) is { } p) { full += p.LoxCap + p.Ch4Cap; lox += p.LoxKg; ch4 += p.Ch4Kg; rate += p.RateKgH; n++; }
        return (lox, ch4, full, rate, n);
    }
}
