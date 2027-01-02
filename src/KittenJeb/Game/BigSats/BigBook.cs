using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Payload;
using KittenJeb.Game.Rideshare;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.BigSats;

/// <summary>
/// The big satellites' missions (user 01-01-2027: "se pilla una mision y te sale el craft directamente en lo de la bay"): one big craft that comes ready in the bay of a ship V3 Cargo. Chosen by its
/// name, "Horizon 2" being the second Horizon ever made, and it flies once. Out there it is a vehicle like any other: it can be flown, looked at, fetched back.
/// </summary>
internal static class BigBook
{
    /// <summary>Of a kind: the word it goes by, whose it is, what for, the orbit the ship takes it to, what they pay.</summary>
    private sealed record Kin(string Word, string Client, string Wares, double Km, double Incl, double Usd, bool Ready);
    private static readonly Kin[] Kins =
    {
        new("Horizon", "The Deep Field Trust", "A space telescope, 2.8 m of mirror under a lid", 300, 28, 165e6, true),
        new("Ember", "The Deep Field Trust", "An infrared telescope behind five films of shade", 300, 28, 240e6, true),
        new("Petal", "The Universities' Launch", "It reads the air of other worlds from inside a flower", 300, 28, 190e6, true),
        new("Longwire", "Long Wire Networks", "A relay with two great umbrellas", 35786, 0, 260e6, false),
        new("Terrace", "Harbour & Coast", "A radar 24 m long that sees through clouds", 300, 53, 140e6, true),
        new("Orchid", "The United States", "Black. They do not say, and you do not ask", 300, 53, 225e6, true),
        new("Toolbox", "The Deep Field Trust", "Arm, spares and tools to mend another one", 300, 28, 95e6, false),
    };

    public sealed record Mission(int K, int S)
    {
        public string Name => $"{Kins[K].Word} {S}";
        public BigGeo.Sat Geo => BigGeo.All[K];
        public string Client => Kins[K].Client;
        public string Wares => Kins[K].Wares;
        public double ShipKm => Kins[K].Km;
        public double Incl => Kins[K].Incl;
        public double Kg => Geo.Kg;
        public double Usd => Kins[K].Usd;
        public string Orbit => FormattableString.Invariant($"{ShipKm:0} km at {Incl:0} deg");
    }
    /// <summary>Missions of that kind are given out: the ship can take it there and come home (the high ones wait for the refuelling flights).</summary>
    public static bool Ready(int k) => Kins[k].Ready;
    public static string Word(int k) => Kins[k].Word;

    public static Mission? Of(string? name)
    {
        if (name == null || name.LastIndexOf(' ') is not (> 0 and var at) || !int.TryParse(name.AsSpan(at + 1), System.Globalization.NumberStyles.None, null, out int s) || s is < 1 or > 9999) return null;
        int k = Array.FindIndex(Kins, q => name.AsSpan(0, at).Equals(q.Word, StringComparison.OrdinalIgnoreCase));
        return k < 0 ? null : new Mission(k, s);
    }
    public static bool Is(string? name) => Of(name) != null;
    /// <summary>Someone else's, not the player's own payload: a rideshare or a big satellite.</summary>
    public static bool Theirs(string? name) => Is(name) || RideBook.Is(name);

    // ------------------------------------------------------------------ as a payload
    private static readonly PayloadBook.Entry?[] Shapes = new PayloadBook.Entry?[BigGeo.All.Length];
    public static PayloadBook.Entry? Entry(string? name)
    {
        if (Of(name) is not { } m) return null;
        var had = Shapes[m.K];
        if (had == null)
        {
            var g = m.Geo; int top = 0;
            static double Wide(int[] l) => (l.Where((x, i) => i % 2 == 1 && x != int.MinValue).Max() - l.Where((x, i) => i % 2 == 0 && x != int.MinValue).Min()) / 100.0;
            for (int i = 0; i < PayloadRoom.N; i++) if (g.Front[2 * i] != int.MinValue) top = i;
            Shapes[m.K] = had = new PayloadBook.Entry { Dry = g.Kg - g.Prop, Prop = g.Prop, Parts = 1, Connector = 0, Front = g.Front, Side = g.Side, Width = Wide(g.Front), Depth = Wide(g.Side), Height = PayloadRoom.HeightOf(top) + (V3CargoGeo.Roof - V3CargoGeo.Deck) / PayloadRoom.N / 2 - BigGeo.NodeX };
        }
        return new PayloadBook.Entry { Name = m.Name, Save = "", Connector = 0, Dry = had.Dry, Prop = had.Prop, Parts = 1, Front = had.Front, Side = had.Side, Width = had.Width, Depth = had.Depth, Height = had.Height };
    }

    internal static bool ForBench;
    public static bool Installed => ForBench || RideBook.Template(BigGeo.Part + BigGeo.All[0].Id) != null;
    /// <summary>A new one, folded, its tank full.</summary>
    public static PartTree? Make(Mission m)
    {
        if (RideBook.Template(BigGeo.Part + m.Geo.Id) is not { } tpl) { Log.Warn($"big satellites: the part {BigGeo.Part + m.Geo.Id} is not in the pack (tools/bigsats/install.py)"); return null; }
        var tree = new Part(tpl.Id, tpl).CreateOwnTree();
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        try { tree.ApplyTankAssignments(); } catch (Exception ex) { Log.Error($"big satellites: {m.Name}'s tank was not filled", ex); }
        return tree;
    }

    // ------------------------------------------------------------------ which there are
    /// <summary>What a saved game keeps of them (Money.Saved).</summary>
    public sealed class Saved
    {
        /// <summary>Of each kind, how many have been given out.</summary>
        public Dictionary<string, int> Made { get; set; } = new();
        public double At { get; set; }
        /// <summary>What the telescopes have read, by world: how well each of Scope.Read, 0 to 2.</summary>
        public Dictionary<string, int[]> Known { get; set; } = new();
        public List<Flown> Flown { get; set; } = new();
    }
    /// <summary>One that has been let go: the vehicle it is, since when, and whether it opened on an orbit that lasts.</summary>
    public sealed class Flown
    {
        public string Name { get; set; } = "";
        public string Vehicle { get; set; } = "";
        public double At { get; set; }
        public bool Open { get; set; }
        /// <summary>What it looks at, null: at rest.</summary>
        public ScopeOps.Set? Look { get; set; }
    }
    public static Saved S => Money.S.Big ??= new Saved();
    public static Flown? FlownOf(string? name) => S.Flown.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
    /// <summary>0: not out yet, 1: let go, 2: open and on its orbit.</summary>
    public static int Stage(string? name) => FlownOf(name) is { } f ? f.Open ? 2 : 1 : 0;

    /// <summary>A loaded game's: what cannot be right goes.</summary>
    public static void Mend(Saved s)
    {
        s.Made ??= new(); s.Flown ??= new();
        s.Flown.RemoveAll(f => f == null || !Is(f.Name) || !double.IsFinite(f.At));
        s.Known ??= new();
        foreach (string k in s.Known.Where(q => q.Value == null).Select(q => q.Key).ToList()) s.Known.Remove(k);
        foreach (string k in s.Known.Keys.ToList()) { var v = s.Known[k]; if (v.Length < 4) Array.Resize(ref v, 4); s.Known[k] = v.Select(x => Math.Clamp(x, 0, 2)).ToArray(); }
        foreach (var f in s.Flown)
        {
            f.Vehicle ??= "";
            if (f.Look is not { } l) continue;
            l.Place ??= "";
            if (string.IsNullOrEmpty(l.At) || !new[] { l.Tall, l.X, l.Y, l.Lat, l.Lon, l.Got }.All(double.IsFinite) || l.Tall < 1) f.Look = null; else l.Job = Math.Clamp(l.Job, -1, 3);
        }
        if (!double.IsFinite(s.At)) s.At = 0;
    }

    /// <summary>The next one to be offered: of the kinds that are ready the one made least, none that is on the board or under way already.</summary>
    public static Mission? Next()
    {
        int at = -1, few = int.MaxValue;
        foreach (int k in Order)
        {
            if (!Ready(k) || Money.S.Contracts.Any(c => c.Kind == Contracts.Big && c.State is "offer" or "active" && Of(c.What)?.K == k && c.Kind == Contracts.Big)) continue;
            int n = S.Made.GetValueOrDefault(Word(k));
            if (n < few) (at, few) = (k, n);
        }
        if (at < 0) return null;
        int s = few + 1;
        while (FlownOf($"{Word(at)} {s}") != null) s++;
        return new Mission(at, s);
    }
    private static readonly int[] Order = { 0, 5, 4, 1, 2, 3, 6 };

    /// <summary>Those that can be chosen: with money, those whose contract is taken; without it, the next of each kind.</summary>
    public static List<(Mission m, Contract? c)> Open()
    {
        var l = new List<(Mission, Contract?)>();
        if (Money.On) { foreach (Contract c in Money.S.Contracts) if (c.Kind == Contracts.Big && c.State == "active" && Of(c.What) is { } m && Stage(c.What) == 0) l.Add((m, c)); return l; }
        foreach (int k in Order) if (Ready(k)) for (int s = 1; ; s++) if (FlownOf($"{Word(k)} {s}") == null) { l.Add((new Mission(k, s), null)); break; }
        return l;
    }

    /// <summary>Why it cannot be put in a bay now, "": it can (or it is none of these).</summary>
    public static string WhyNot(string name)
    {
        if (Of(name) is not { } m) return RideBook.WhyNot(name);
        if (!Installed) return "The big satellites are not in the part pack.";
        if (Where(name) is { Length: > 0 } s) return $"{m.Name}: {s}.";
        if (!Money.On || Money.S.Contracts.Any(c => c.Kind == Contracts.Big && c.State == "active" && c.What == m.Name)) return "";
        return Money.S.Contracts.Any(c => c.Kind == Contracts.Big && c.State == "offer" && c.What == m.Name) ? $"{m.Name}: take its contract first, on the Contracts page." : $"{m.Name} is no longer on offer.";
    }
    /// <summary>Who has it already, "": nobody.</summary>
    public static string Where(string name) => Is(name) && Stage(name) > 0 ? "it has flown" : RideBook.Where(name);
}
