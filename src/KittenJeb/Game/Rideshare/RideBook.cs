using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Payload;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rideshare;

/// <summary>
/// The rideshare missions (user 12-31: "Rideshare 1 Mission"): a column that comes loaded with other people's satellites. Its number says everything: what is on it, whose it is, where they want it, what
/// they pay. It is chosen like any payload, by its name, and flies once.
/// </summary>
internal static class RideBook
{
    public const string Prefix = "Rideshare ";

    /// <summary>What a mission is, from its number.</summary>
    public sealed record Ride(int N, int Kind, double ShipKm, double FinalKm, double Incl)
    {
        public string Name => Prefix + N;
        public int Count => RideClock.Count(Kind);
        public double Kg => RideClock.LoadKg(Kind);
        /// <summary>1500 $ a kilo to 500 km, a little more higher up.</summary>
        public double Usd => Math.Round(Kg * UsdPerKg * (1 + (FinalKm - 500) / 1000) / 1e5) * 1e5;
        public string Orbit => FormattableString.Invariant($"{FinalKm:0} km at {Incl:0} deg");
    }
    public const double UsdPerKg = 1500;

    public static Ride Of(int n)
    {
        uint h = (uint)n * 2654435761u; h ^= h >> 13;
        int kind = n <= 3 ? n - 1 : (int)(h % 3);
        // the ship's own orbit is one that has been flown and caught many times: 300 km at 53 deg, or at 28; the satellites climb the rest by themselves
        return new Ride(n, kind, 300, n switch { 1 => 550, 2 => 600, 3 => 650, _ => 500 + 50 * (h / 3 % 4) }, n <= 2 ? 53 : n == 3 || h / 12 % 3 == 0 ? 28 : 53);
    }

    public static Ride? Of(string? name) => name != null && name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(Prefix.Length), System.Globalization.NumberStyles.None, null, out int n) && n > 0 && n < 100000 ? Of(n) : null;
    public static bool Is(string? name) => Of(name) != null;

    private static readonly string[][] Clients =
    {
        new[] { "Meadowlark Imaging", "Small Sky Weather", "The Universities' Launch", "Harbour & Coast" },
        new[] { "Night Radar", "Long Wire Networks", "Copper Relay", "Polar Lines" },
        new[] { "Atlas Communications", "The Deep Field Trust", "Big Dish", "Lynx Observatory" },
    };
    public static string Client(Ride r) => Clients[r.Kind][(r.N / 3 + r.N) % 4];
    public static string Wares(Ride r) => r.Kind switch { 0 => "60 small ones: cameras, radios and weather", 1 => "60 middle ones: radars and relays", _ => "24 big ones: telecoms and telescopes" };
    public static readonly string[] SatNames = { "Earth camera", "phone relay", "weather radiometer", "radar", "data relay", "telecom", "space telescope" };

    // ------------------------------------------------------------------ as a payload
    private static readonly Dictionary<int, PayloadBook.Entry> Entries = new();
    public static PayloadBook.Entry? Entry(string? name)
    {
        if (Of(name) is not { } r) return null;
        if (Entries.TryGetValue(r.N, out var had)) return had;
        const int n = PayloadRoom.N;
        var col = RideClock.Col(r.Kind); double top = col.X0 + col.Pitch * (col.Levels - 0.5);
        int[] Both(int[] w) { var l = new int[n * 2]; for (int i = 0; i < n; i++) (l[2 * i], l[2 * i + 1]) = w[i] < 0 ? (int.MinValue, int.MinValue) : (-w[i], w[i]); return l; }
        int[] f = RideGeo.Front[r.Kind], d = RideGeo.Side[r.Kind];
        return Entries[r.N] = new PayloadBook.Entry { Name = r.Name, Save = "", Connector = 0, Dry = RideClock.Kg(r.Kind, -1), Height = top + 0.33 - RideGeo.NodeX, Width = f.Max() / 50.0, Depth = d.Max() / 50.0, Parts = 1, Front = Both(f), Side = Both(d) };
    }

    public static string PartOf(Ride r) => RideGeo.Part + (r.Kind + 1);
    internal static bool ForBench;
    private static readonly SerializedCollection<PartTemplate>? AllParts = HarmonyLib.AccessTools.Field(typeof(ModLibrary), "AllParts")?.GetValue(null) as SerializedCollection<PartTemplate>;
    /// <summary>KSA's Get throws for a part that is not there, and its TryGet knows nothing of parts: it always says no (402: no column could be chosen).</summary>
    public static PartTemplate? Template(string id) => AllParts?.Find(KeyHash.Make(id));
    public static bool Installed => ForBench || Template(RideGeo.Part + "1") != null;
    /// <summary>A new column, full.</summary>
    public static PartTree? Make(Ride r)
    {
        PartTemplate? tpl = Template(PartOf(r));
        if (tpl == null) { Log.Warn($"rideshare: the part {PartOf(r)} is not in the pack (tools/rideshare/install.py)"); return null; }
        var tree = new Part(tpl.Id, tpl).CreateOwnTree();
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        return tree;
    }

    // ------------------------------------------------------------------ which there are
    /// <summary>What a saved game keeps of them (Money.Saved).</summary>
    public sealed class Saved
    {
        public int Next { get; set; } = 1;
        public double At { get; set; }
        public List<Flown> Flown { get; set; } = new();
    }
    /// <summary>A mission whose satellites are out, or some of them: of each its second, its place and speed and its attitude when it was let go (inertial, m and m/s).</summary>
    public sealed class Flown
    {
        public int N { get; set; }
        public string Body { get; set; } = "Earth";
        public List<double[]> Sats { get; set; } = new();
    }
    public static Saved S => Money.S.Rides ??= new Saved();
    public static Flown? FlownOf(int n) { foreach (Flown f in S.Flown) if (f.N == n) return f; return null; }
    public static int OutOf(string name) => Of(name) is { } r ? FlownOf(r.N)?.Sats.Count ?? 0 : 0;

    /// <summary>Those that can be chosen: with money, those whose contract is taken (user 12-31; there can be several), and with "offers" those on the board too; without money, the next three that have not flown.</summary>
    public static List<(Ride ride, Contract? c)> Open(bool offers = false)
    {
        var l = new List<(Ride, Contract?)>();
        if (Money.On)
        {
            foreach (Contract c in Money.S.Contracts) if (c.Kind == Contracts.Ride && (c.State == "active" || offers && c.State == "offer") && Of(c.What) is { } r && OutOf(c.What) == 0) l.Add((r, c));
            return l.OrderBy(q => q.Item1.N).ToList();
        }
        for (int n = 1; l.Count < 3 && n < 100000; n++) if (FlownOf(n) == null) l.Add((Of(n), null));
        return l;
    }

    /// <summary>Who has it already, "": nobody.</summary>
    public static string Where(string name)
    {
        bool Same(string? s) => string.Equals(s, name, StringComparison.OrdinalIgnoreCase);
        if (OutOf(name) > 0) return "it has flown";
        foreach (Craft c in Money.S.Crafts) if (Same(c.Payload)) return $"it is in {c.Name}'s bay";
        if (Money.S.Works is { } w)
        {
            if (w.Wants.Values.Any(Same)) return "the payload lift is to bring it";
            foreach (var j in w.Jobs) if (!j.Take && Same(j.Load) || Same(j.Extra.StartsWith("bay:", StringComparison.Ordinal) ? j.Extra[4..] : "")) return $"it is for {j.Name}";
        }
        return "";
    }
    /// <summary>Why it cannot be put in a bay now, "": it can.</summary>
    public static string WhyNot(string name)
    {
        if (Of(name) is not { } r) return "";
        if (!Installed) return "The rideshare columns are not in the part pack.";
        if (Where(name) is { Length: > 0 } s) return $"{r.Name}: {s}.";
        if (!Money.On || Money.S.Contracts.Any(c => c.Kind == Contracts.Ride && c.State == "active" && c.What == r.Name)) return "";
        return Money.S.Contracts.Any(c => c.Kind == Contracts.Ride && c.State == "offer" && c.What == r.Name) ? $"{r.Name}: take its contract first, on the Contracts page." : $"{r.Name} is no longer on offer.";
    }
}
