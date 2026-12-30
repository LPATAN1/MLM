using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Starfactory;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Poll;

/// <summary>Something the checks before a launch found on a booster or a ship. It may be the sensor only; looking again tells more, never all.</summary>
internal sealed class Flaw
{
    /// <summary>raptor (it may break at any moment it burns), gimbal (the engine may go out as it lands), fin, flap (it may stick on the way down).</summary>
    public string Kind { get; set; } = "";
    /// <summary>The engine's place in the craft (PlantSite.Layout), the fin or the flap.</summary>
    public int At { get; set; }
    public bool Real { get; set; }
    /// <summary>How often it has been looked at again and was still there.</summary>
    public int Looks { get; set; }
    /// <summary>The ground crew works on it until then (game s); 0: nobody does.</summary>
    public double FixedAt { get; set; }
    /// <summary>This flight it sticks below that height (m); 0 not drawn yet, below 0: it holds.</summary>
    public double SticksAt { get; set; }
    public bool Stuck { get; set; }
    public double Angle { get; set; }
}

/// <summary>
/// What the checks find, and what comes of flying with it (user 12-27: "si hay cosas en rojo y te arriesgas... tiene chances más altas de que pete ese raptor"). An engine nothing was found on
/// keeps its 1 % a flight (EngineRisk).
/// </summary>
internal static class Flaws
{
    /// <summary>The chance per thing and launch that the checks find something: about one launch in five has a line in red.</summary>
    public const double Raptor = 0.0025, Gimbal = 0.003, Fin = 0.012, Flap = 0.012;
    /// <summary>A real one does its harm with this chance; half of those found are real; one that is not goes away with this chance each time they look again.</summary>
    public const double Harm = 0.7, HalfReal = 0.5, Clears = 0.75;
    public const double RepairSeconds = 1800, RepairUsd = 0.3 * Money.M;

    /// <summary>How sure they are that it is real, and the chance that it goes wrong in flight, as far as anybody can tell.</summary>
    public static double Sure(int looks) => HalfReal / (HalfReal + (1 - HalfReal) * Math.Pow(1 - Clears, looks));
    public static double Risk(Flaw f) => f.Stuck ? 1 : Harm * Sure(f.Looks);

    // ------------------------------------------------------------------ found
    /// <summary>The engines of a craft that swing, by place: the booster's inner 13, the ship's sea-level ones.</summary>
    public static int[] Swinging(bool booster, (double Y, double Z, bool Vac)[] at)
        => booster ? Enumerable.Range(0, at.Length).OrderBy(i => at[i].Y * at[i].Y + at[i].Z * at[i].Z).Take(13).OrderBy(i => i).ToArray() : Enumerable.Range(0, at.Length).Where(i => !at[i].Vac).ToArray();

    /// <summary>What the checks of this flight will find on a craft, besides what was found and not mended before.</summary>
    internal static List<Flaw> Draw(int engines, int[] swinging, int fins, int flaps, Random rnd)
    {
        var l = new List<Flaw>();
        void Roll(string kind, int at, double chance) { if (rnd.NextDouble() < chance) l.Add(new Flaw { Kind = kind, At = at, Real = rnd.NextDouble() < HalfReal }); }
        for (int i = 0; i < engines; i++) Roll("raptor", i, Raptor);
        foreach (int i in swinging) if (!l.Exists(f => f.Kind == "raptor" && f.At == i)) Roll("gimbal", i, Gimbal);
        for (int i = 0; i < fins; i++) Roll("fin", i, Fin);
        for (int i = 0; i < flaps; i++) Roll("flap", i, Flap);
        return l;
    }

    /// <summary>They look at everything again.</summary>
    internal static void Again(List<Flaw> l, Random rnd)
    {
        l.RemoveAll(f => !f.Real && !f.Stuck && f.FixedAt <= 0 && rnd.NextDouble() < Clears);
        foreach (Flaw f in l) if (f.FixedAt <= 0) f.Looks++;
    }

    public static string Name(Flaw f, Craft c) => f.Kind switch
    {
        "raptor" => $"Raptor {No(f, c)} is slow to spin up",
        "gimbal" => $"Raptor {No(f, c)} swings badly",
        "fin" => f.Stuck ? $"fin {f.At + 1} is stuck" : $"fin {f.At + 1} answers late",
        _ => f.Stuck ? $"flap {f.At + 1} is stuck" : $"flap {f.At + 1} answers late",
    };
    private static string No(Flaw f, Craft c) => f.At < c.Engines.Count ? c.Engines[f.At].ToString() : (f.At + 1).ToString();

    /// <summary>The same in a few letters, for the vehicle's card.</summary>
    public static string Short(Flaw f, Craft c) => f.Kind switch { "raptor" => $"{No(f, c)}: slow to spin up", "gimbal" => $"{No(f, c)}: swings badly", _ => Name(f, c) };

    private static readonly HashSet<Rocket> None = new();
    /// <summary>The engines of this vehicle the checks found something on and that still work: orange in every picture.</summary>
    public static HashSet<Rocket> Doubted(Vehicle v)
    {
        HashSet<Rocket>? l = null;
        try
        {
            foreach (Craft c in Fleet.In(v.Id))
                foreach (Flaw f in c.Flaws)
                    if (f.Kind is "raptor" or "gimbal" && f.FixedAt <= 0 && !c.Out.Contains(f.At) && EngineBook.Rockets(v, c) is var at && f.At < at.Length && at[f.At] is { } r) (l ??= new()).Add(r);
        }
        catch (Exception ex) { Log.Debug($"doubted engines: {ex.Message}"); }
        return l ?? None;
    }

    /// <summary>What is wrong with a vehicle, as far as the checks know, for its card. "" nothing.</summary>
    public static string Doubts(Vehicle v)
    {
        var l = Fleet.In(v.Id).SelectMany(c => c.Flaws.Where(f => f.FixedAt <= 0 && !(f.Kind is "raptor" or "gimbal" && c.Out.Contains(f.At))).Select(f => Short(f, c))).ToList();
        return l.Count == 0 ? "" : l.Count == 1 ? l[0] : $"{l[0]}, {l.Count - 1} more";
    }

    /// <summary>The checks found this engine bad and it is still in.</summary>
    public static bool Suspect(Craft c, int place) => c.Flaws.Exists(f => f.At == place && f.Kind is "raptor" or "gimbal" && f.At == place && !c.Out.Contains(place));
    public static int Suspects(Craft c) => c.Flaws.Where(f => f.Kind is "raptor" or "gimbal" && !c.Out.Contains(f.At)).Select(f => f.At).Distinct().Count();

    // ------------------------------------------------------------------ mended
    /// <summary>The crew mends on the pad what can be reached there; a Raptor is changed in the Gigabay. How many it takes on.</summary>
    public static int Mend(List<Flaw> l, double now, bool engines)
    {
        int n = 0;
        foreach (Flaw f in l) if (f.FixedAt <= 0 && (engines || f.Kind is not "raptor")) { f.FixedAt = now + RepairSeconds; n++; }
        return n;
    }

    private static double _next;
    public static void Tick(double wall)
    {
        if (wall < _next && _next - wall < 2) return;
        _next = wall + 1;
        double now = Money.Now;
        foreach (Craft c in Fleet.Crafts)
        {
            if (c.Flaws.Count == 0 || c.State == "lost") continue;
            // that engine is another one since, or it is out for good: the book has it
            c.Flaws.RemoveAll(f => f.Kind is "raptor" or "gimbal" && c.Out.Contains(f.At));
            if (c.State is "arms" or "ground" or "hangar") foreach (Flaw f in c.Flaws) { f.SticksAt = 0; f.Stuck = false; }
            if (!c.Flaws.Exists(f => f.FixedAt > 0 && now >= f.FixedAt)) continue;
            foreach (Flaw f in c.Flaws) if (f.FixedAt > 0 && now >= f.FixedAt) Fleet.Tell(c, "mended on the pad: " + Name(f, c));
            c.Flaws.RemoveAll(f => f.FixedAt > 0 && now >= f.FixedAt);
            Money.Say($"{c.Name}: the crew is done.");
        }
    }

    // ------------------------------------------------------------------ what comes of it
    /// <summary>The chance that this engine breaks now: `normal` of a sound one. landing: it is lit to land.</summary>
    internal static double Chance(Flaw? f, double normal, bool landing)
        => f is not { Real: true } || f.FixedAt > 0 ? normal : f.Kind == "gimbal" ? landing ? Harm : normal : Math.Max(normal, Harm * normal / EngineRisk.PerFlight);

    public static double Chance(Vehicle v, Rocket r, double normal, bool landing)
    {
        try
        {
            foreach (Craft c in Fleet.In(v.Id))
            {
                if (c.Flaws.Count == 0 && !c.Cryo && !c.Fired) continue;
                int at = Array.IndexOf(EngineBook.Rockets(v, c), r);
                // what the checks found stays as bad as it is, tested or not
                if (at >= 0) return c.Flaws.Find(f => f.At == at && f.Kind is "raptor" or "gimbal" && f.At == at) is { Real: true, FixedAt: <= 0 } bad ? Chance(bad, normal, landing) : normal * EngineRisk.Tested(c.Cryo, c.Fired);
            }
        }
        catch (Exception ex) { Log.Debug($"flaw chance: {ex.Message}"); }
        return normal;
    }

    /// <summary>On the way down: a fin or a flap that was found bad sticks where it stands, at some height below 12 km, or holds.</summary>
    public static void Stick(Vehicle v, double height)
    {
        foreach (Craft c in Fleet.In(v.Id))
            foreach (Flaw f in c.Flaws)
            {
                if (f.Kind is not ("fin" or "flap")) continue;
                if (f.SticksAt == 0) f.SticksAt = f.Real && EngineRisk.Dice.NextDouble() < Harm ? 2500 + 9500 * EngineRisk.Dice.NextDouble() : -1;
                if (!f.Stuck)
                {
                    if (!(height < f.SticksAt)) continue;
                    f.Stuck = true;
                    f.Angle = f.Kind == "fin" ? GridFins.Get(v) is { } g && f.At < g.Deflections.Length ? g.Deflections[f.At] : 0 : Flaps.Get(v) is { } p && f.At < p.Units.Length ? p.Units[f.At].Command : 0;
                    Fleet.Tell(c, Name(f, c));
                    Money.Say($"{c.Name}: {Name(f, c)}.", false);
                }
                if (f.Kind == "fin") { if (GridFins.Get(v) is { } g) g.Held[f.At] = f.Angle; }
                else if (Flaps.Get(v) is { } p) p.Held[f.At] = f.Angle;
            }
    }
}
