using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// Which Raptor of each booster and ship is out, kept with the craft in the saved game (user 12-27): until 352 a broken one came back new and free with the next stack.
/// An engine's place is its number in PlantSite.Layout, the order it was put in; the real rocket of a place is found by where it stands across the hull.
/// </summary>
internal static class EngineBook
{
    /// <summary>A booster flies with this many out, none of its centre three; a ship with none.</summary>
    public const int BoosterMayMiss = 2;
    private const double Off = 0.35;

    private sealed class Found { public int Parts; public Rocket?[] At = Array.Empty<Rocket?>(); }
    private static readonly ConditionalWeakTable<Vehicle, Dictionary<bool, Found>> Known = new();
    private static readonly HashSet<string> Told = new();
    private static double _next;

    /// <summary>
    /// The same whichever quarter turn the vehicle's axes have to the drawing's: a stack takes them from its first part, a booster that flew alone from its own, a quarter turn from it (B33, 12-27:
    /// 11 of its 33 not found). Neither pattern looks the same after a quarter turn, so only one fits.
    /// </summary>
    internal static int[] Match((double y, double z)[] places, (double y, double z)[] engines, double off)
    {
        int[] best = MatchAs(places, engines, off);
        for (int t = 1; t < 4 && best.Contains(-1); t++)
        {
            int[] to = MatchAs(places, engines.Select(e => t == 1 ? (-e.z, e.y) : t == 2 ? (-e.y, -e.z) : (e.z, -e.y)).ToArray(), off);
            if (to.Count(i => i < 0) < best.Count(i => i < 0)) best = to;
        }
        return best;
    }

    /// <summary>For every place the nearest engine across the hull, each once, both seen from their own middle. -1 where none stands within `off`.</summary>
    private static int[] MatchAs((double y, double z)[] places, (double y, double z)[] engines, double off)
    {
        var to = Enumerable.Repeat(-1, places.Length).ToArray();
        if (places.Length == 0 || engines.Length != places.Length) return to;
        double py = places.Average(p => p.y), pz = places.Average(p => p.z), ey = engines.Average(p => p.y), ez = engines.Average(p => p.z);
        var used = new bool[engines.Length];
        for (int i = 0; i < places.Length; i++)
        {
            double best = off * off;
            for (int k = 0; k < engines.Length; k++)
            {
                double y = places[i].y - py - engines[k].y + ey, z = places[i].z - pz - engines[k].z + ez, d = y * y + z * z;
                if (!used[k] && d < best) { best = d; to[i] = k; }
            }
            if (to[i] >= 0) used[to[i]] = true;
        }
        return to;
    }

    /// <summary>The craft's rockets by place; empty when they cannot be told.</summary>
    public static Rocket?[] Rockets(Vehicle v, Craft c)
    {
        var by = Known.GetValue(v, _ => new());
        int parts = v.Parts.Count;
        if (by.TryGetValue(c.Booster, out Found? f) && f.Parts == parts) return f.At;
        f = new Found { Parts = parts };
        var places = PlantSite.Layout((int)c.Kind).Select(p => (p.Y, p.Z)).ToArray();
        var mine = EngineModes.Raptors(v, c.Booster);
        int[] to = Match(places, mine.Select(m => (m.y, m.z)).ToArray(), Off);
        if (to.Length > 0 && !to.Contains(-1)) f.At = to.Select(i => (Rocket?)mine[i].r).ToArray();
        else if (Told.Add($"{c.Name} {mine.Count}")) Log.Warn($"engines: {c.Name} has {mine.Count} for {places.Length} places, {to.Count(i => i < 0)} not found: nothing is kept of them");
        by[c.Booster] = f;
        return f.At;
    }

    /// <summary>Serial numbers for a craft made before there were any.</summary>
    public static List<int> Numbers(Craft c, PlantWorks w)
    {
        int n = PlantWorks.EnginesOf(c.Booster);
        while (c.Engines.Count < n) c.Engines.Add(w.NextEngine++);
        return c.Engines;
    }
    public static int NumberAt(string name, int place) => Fleet.Named(name) is { } c && place >= 0 && place < c.Engines.Count ? c.Engines[place] : 0;

    /// <summary>What is out by the book goes out on the vehicle (a new stack, a loaded game), what went out in flight is written down.</summary>
    public static void Tick(PlantWorks w, double wall)
    {
        if (wall < _next && _next - wall < 2) return;
        _next = wall + 0.5;
        foreach (Craft c in Fleet.Crafts.ToArray())
        {
            c.Out ??= new(); c.Gone ??= new();
            if (c.Vehicle.Length == 0 || GroundOps.Find(c.Vehicle) is not { IsDisposed: false } v) continue;
            Rocket?[] at = Rockets(v, c);
            for (int i = 0; i < at.Length; i++)
            {
                if (at[i] is not { } r) continue;
                bool dead = EngineModes.HealthOf(r) <= 0, book = c.Out.Contains(i);
                if (c.Gone.Contains(i)) { c.Out.Remove(i); if (!dead) EngineModes.Out(v, r); continue; }
                if (dead == book) continue;
                if (book) { EngineModes.Out(v, r); continue; }
                c.Out.Add(i);
                int no = Numbers(c, w)[i];
                Fleet.Tell(c, $"Raptor {no} is out");
                Money.Say($"{c.Name}: Raptor {no} is out.", false);
            }
        }
    }

    /// <summary>A vehicle leaves the works without engines (user 12-28: "de normal sin motores"): they are mounted by the player's order, in the Gigabay.</summary>
    public static void Unfitted(Craft c)
    {
        int n = PlantWorks.EnginesOf(c.Booster);
        c.Engines = Enumerable.Repeat(0, n).ToList();
        c.Gone = Enumerable.Range(0, n).ToList();
        c.Out.Clear();
        c.Fired = false;
    }

    /// <summary>In one line how a craft's engines are.</summary>
    public static string State(Craft c, PlantWorks w)
    {
        int n = c.Out?.Count ?? 0;
        if (c.Gone is { Count: > 0 } g) return g.Count == PlantSite.Layout((int)c.Kind).Length ? "It has no engines. They go in when you say so." : $"{g.Count} engine{(g.Count == 1 ? " is" : "s are")} not in.";
        return n == 0 ? "Every engine works, ready to fly." : n == 1 ? $"Raptor {Numbers(c, w)[c.Out![0]]} is out." : $"{n} Raptors are out: {PlantWorks.Runs(c.Out!.Select(i => Numbers(c, w)[i]))}.";
    }

    /// <summary>Why this stack must stay on the ground for its engines, "" when it may fly.</summary>
    public static string WhyNot(string vehicle)
    {
        foreach (Craft c in Fleet.In(vehicle)) if (c.Gone is { Count: > 0 }) return $"{c.Name} has no engines{(c.Gone.Count < PlantSite.Layout((int)c.Kind).Length ? $" in {c.Gone.Count} places" : "")}, mount them in the Gigabay";
        foreach (Craft c in Fleet.In(vehicle)) if (WhyNot(c.Booster, c.Out ?? new(), PlantSite.Layout((int)c.Kind)) is { Length: > 0 } no) return $"{c.Name} {no}, change it in the Gigabay";
        return "";
    }
    internal static string WhyNot(bool booster, List<int> out_, (double Y, double Z, bool Vac)[] at)
    {
        if (out_.Count == 0) return "";
        if (!booster) return out_.Count == 1 ? "has a broken engine" : $"has {out_.Count} broken engines";
        if (out_.Count > BoosterMayMiss) return $"has {out_.Count} broken engines";
        return out_.Exists(i => i < at.Length && Math.Sqrt(at[i].Y * at[i].Y + at[i].Z * at[i].Z) < 1.5) ? "has a broken centre engine" : "";
    }

    // ------------------------------------------------------------------ changed in the bay
    /// <summary>The old one is on the lift: a good one goes back to the store, a broken one is scrapped and never flies again (user 12-27: "se desmantela y ya").</summary>
    public static int Pulled(PJob j, int place)
    {
        if (Fleet.Named(j.Name) is not { } c || Money.S.Works is not { } w) return 0;
        int no = Numbers(c, w)[place];
        c.Fired = false;
        if (j.Strip)
        {
            bool good = c.Out.RemoveAll(i => i == place) == 0;
            if (!c.Gone.Contains(place)) c.Gone.Add(place);
            c.Engines[place] = 0;
            c.Flaws.RemoveAll(f => f.At == place && f.Kind is "raptor" or "gimbal" && f.At == place);
            if (GroundOps.Find(j.Real) is { } v && Rockets(v, c) is { Length: > 0 } at && at[place] is { } r) EngineModes.Out(v, r);
            if (!good) Fleet.Tell(c, $"Raptor {no} taken out, scrapped");
            return good ? no : 0;
        }
        if (!c.Out.Contains(place)) return no;
        Fleet.Tell(c, $"Raptor {no} taken out, scrapped");
        return 0;
    }

    public static void Fitted(PJob j, int place, int no)
    {
        if (Fleet.Named(j.Name) is not { } c || Money.S.Works is not { } w) return;
        int old = Numbers(c, w)[place];
        c.Engines[place] = no;
        c.Out.Remove(place);
        bool bare = c.Gone.RemoveAll(i => i == place) > 0;
        c.Fired = false;
        c.Flaws.RemoveAll(f => f.At == place && f.Kind is "raptor" or "gimbal" && f.At == place);
        if (GroundOps.Find(j.Real) is { } v && Rockets(v, c) is { Length: > 0 } at && at[place] is { } r) EngineModes.Mend(r, 1);
        if (!bare) Fleet.Tell(c, $"Raptor {no} in, {old} out");
    }

    // ------------------------------------------------------------------ the real engine out of sight while the lift has it
    private static readonly Dictionary<Part, double3> Away = new(ReferenceEqualityComparer.Instance as IEqualityComparer<Part>);
    /// <summary>Where a piece is put out of sight: up into the tank over it. A booster's go to the middle as well: its outer ones reach 4.86 m from the axis, the hull 4.5, and nine metres up they
    /// hung on its outside (user 12-28). A ship's pieces are moved in their own engine's frame, whose bells stay inside the hull.</summary>
    internal static double3 Stowed(double3 home, bool booster) => booster ? new double3(home.X + 9, home.Y * 0.35, home.Z * 0.35) : new double3(home.X + 9, home.Y, home.Z);

    public static void Veil(PlantWorks? w)
    {
        if (Away.Count == 0 && (w == null || !w.Jobs.Exists(j => j.Swap.Count > 0)) && !Fleet.Crafts.Exists(c => c.Gone is { Count: > 0 })) return;
        var now = new Dictionary<Part, bool>(ReferenceEqualityComparer.Instance as IEqualityComparer<Part>);
        foreach (Craft c in Fleet.Crafts)
            if (c.Gone is { Count: > 0 } && GroundOps.Find(c.Vehicle) is { } v && Rockets(v, c) is { Length: > 0 } at)
                foreach (int i in c.Gone) if (i < at.Length && at[i] is { } r) Hide(c, r);
        void Hide(Craft c, Rocket r) { if (c.Booster) now[r.Parent] = true; else foreach (Part s in r.Parent.FullPart.SubParts) now[s] = false; }
        if (w != null)
            foreach (PJob j in w.Jobs)
                if (PlantWorks.Bare(j) is >= 0 and var i && Fleet.Named(j.Name) is { } c && GroundOps.Find(j.Real) is { } v && Rockets(v, c) is { Length: > 0 } at && at[i] is { } r)
                    Hide(c, r);          // a booster's engine is one piece of its cluster, a ship's is a part of its own
        foreach (var (p, booster) in now)
        {
            if (!Away.TryGetValue(p, out double3 home)) Away[p] = home = p.PositionParentAsmb;
            double3 to = Stowed(home, booster);
            if ((p.PositionParentAsmb - to).Length() > 0.01) p.PositionParentAsmb = to;
        }
        foreach (Part p in Away.Keys.Where(p => !now.ContainsKey(p)).ToArray()) { p.PositionParentAsmb = Away[p]; Away.Remove(p); }
    }

    // ------------------------------------------------------------------ orders of the player
    public const double Work = 1e5;
    public static Craft? In(int place) => PlantOps.Works is { } w && w.Berths[place].Length > 0 ? Fleet.In(w.Berths[place]).FirstOrDefault() : null;

    /// <summary>Work for each that is changed; the first ones, and those a cryo test had out, are paid with the vehicle and the test. Besides, what the store has not.</summary>
    public static double Price(PlantWorks w, Craft c, IReadOnlyCollection<int> which)
    {
        int vac = which.Count(i => w.VacAt((int)c.Kind, i));
        return which.Count(i => !c.Gone.Contains(i)) * Work + w.Short(which.Count - vac, false) * Fleet.Raptor + w.Short(vac, true) * Fleet.RaptorVac;
    }

    public static void Change(int place, IReadOnlyCollection<int> which)
    {
        if (PlantOps.Works is not { } w || In(place) is not { } c) return;
        string no = which.Count == 0 ? "no engine chosen" : PlantOps.WhyNotFetch(place);
        double usd = Price(w, c, which);
        bool mount = which.Count > 0 && which.All(c.Gone.Contains);
        if (no.Length == 0 && !Money.CanPay(usd)) no = "not enough money";
        if (no.Length > 0) { Money.Say($"{c.Name}: {no}.", false); return; }
        Numbers(c, w);
        if (w.Change(place, c.Name, (int)c.Kind, which, usd) == null) return;
        if (usd > 0) Money.Pay(usd, $"{c.Name}: {which.Count} engine{(which.Count == 1 ? "" : "s")} {(mount ? "bought" : "changed")}");
        if (mount) Money.Note($"{c.Name}: its {(which.Count == 1 ? "engine goes" : $"{which.Count} engines go")} in now.");
    }
}
