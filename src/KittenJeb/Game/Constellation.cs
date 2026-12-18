using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The Starlink constellation (docs/STARLINK_CONSTELLATION.md). Every launch is a group Starlink3-N, its satellites
/// Starlink3-N-01, -02... (named as they leave the PEZ). N is taken from what exists in the save: a launch that is
/// reverted, quit or recovered leaves no satellite behind and its number is used again (user 10-14).
/// A satellite is IN SERVICE when it is open (deployed and settled) and on one of the service shells.
/// </summary>
internal static class Constellation
{
    public const string Prefix = "Starlink3-";
    private static readonly Regex NameRx = new(@"^Starlink3-(\d+)-(\d+)$", RegexOptions.Compiled);

    /// <summary>A service shell: circular orbit at AltKm, inclined InclDeg. The real Starlink shells (FCC filings; Gen1
    /// 550 km is being lowered to ~480 km in 2026).</summary>
    public readonly record struct Shell(string Name, double AltKm, double InclDeg);

    public static readonly Shell[] Shells =
    {
        new("480 km / 53.0 deg", 480, 53.0),
        new("530 km / 43.0 deg", 530, 43.0),
        new("540 km / 53.2 deg", 540, 53.2),
        new("550 km / 53.0 deg", 550, 53.0),
        new("560 km / 97.6 deg", 560, 97.6),
        new("570 km / 70.0 deg", 570, 70.0),
    };

    /// <summary>How close to a shell counts as on it: altitude (both apsides) and inclination.</summary>
    public const double ShellAltTolKm = 15, ShellInclTolDeg = 1.0;

    /// <summary>The group a ship's satellites go into, fixed when its first one leaves (session only).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, System.Runtime.CompilerServices.StrongBox<int>> ShipGroup = new();

    public static bool TryParse(string? id, out int group, out int index)
    {
        group = index = 0;
        if (id == null) return false;
        var m = NameRx.Match(id);
        if (!m.Success) return false;
        group = int.Parse(m.Groups[1].Value);
        index = int.Parse(m.Groups[2].Value);
        return true;
    }

    private static List<Vehicle> Vehicles()
    {
        var list = new List<Vehicle>();
        var system = Universe.CurrentSystem;
        if (system == null) return list;
        foreach (Vehicle v in system.All.OfType<Vehicle>())
            if (v is not KittenEva && !v.IsDisposed) list.Add(v);
        return list;
    }

    /// <summary>The name for the next satellite leaving this ship: its group (the next free number the first time),
    /// then the next index in that group.</summary>
    public static string NameFor(Vehicle ship)
    {
        int group;
        if (ShipGroup.TryGetValue(ship, out var box)) group = box.Value;
        else
        {
            int max = 0;
            foreach (string id in AllIds()) if (TryParse(id, out int g, out _)) max = Math.Max(max, g);
            group = max + 1;
            ShipGroup.Add(ship, new System.Runtime.CompilerServices.StrongBox<int>(group));
            Log.Info($"CONSTELLATION: '{ship.Id}' launches group {Prefix}{group}");
            ConstellationPlanner.OnNewGroup(group);
        }
        int index = 0;
        foreach (string id in AllIds()) if (TryParse(id, out int g, out int i) && g == group) index = Math.Max(index, i);
        string name;
        var system = Universe.CurrentSystem;
        do { index++; name = $"{Prefix}{group}-{index:00}"; }
        while (system != null && system.All.TryGet(name, out Astronomical _) || VirtualConstellation.Find(name) != null);
        return name;
    }

    /// <summary>Every satellite name in the save: the real vehicles, the virtual ones, those being made real.</summary>
    public static IEnumerable<string> AllIds()
    {
        foreach (Vehicle v in Vehicles()) yield return v.Id;
        foreach (var vs in VirtualConstellation.All) yield return vs.Id;
        foreach (var id in VirtualConstellation.Materializing) yield return id;
    }

    /// <summary>The real vehicle of that name, if it is one now.</summary>
    public static Vehicle? Real(string id)
    {
        var system = Universe.CurrentSystem;
        return system != null && system.All.TryGet(id, out Astronomical? a) && a is Vehicle v && !v.IsDisposed ? v : null;
    }

    /// <summary>A satellite's orbit, real or virtual (null: gone, or being created by KSA).</summary>
    public static Orbit? OrbitOf(string id) => Real(id)?.Orbit ?? VirtualConstellation.Find(id)?.Orbit;

    // ---- what a satellite is doing

    public enum State { Folded, Opening, Open, InService }

    public sealed class Sat
    {
        /// <summary>The real vehicle, or null when the satellite is virtual (VS).</summary>
        public Vehicle? V;
        public VirtualConstellation.VSat? VS;
        public string Id = "";
        public Orbit Orbit = null!;
        public int Group, Index;
        public State State;
        public double PeKm, ApKm, InclDeg;
        public Shell? On;
    }

    /// <summary>Inclination to the parent's equator (deg), from the angular momentum and the body's spin axis.</summary>
    public static double InclinationDeg(Vehicle v) => InclinationDeg(v.Orbit);

    public static double InclinationDeg(Orbit o)
    {
        var sv = o.GetStateVectorsAt(Universe.GetElapsedTime());
        double3 h = double3.Cross(sv.PositionCci, sv.VelocityCci);
        double3 north = new double3(0, 0, 1).Transform(o.Parent.GetCcf2Cci());
        double c = double3.Dot(double3.Normalize(h), double3.Normalize(north));
        return Math.Acos(Math.Clamp(c, -1, 1)) * 180 / Math.PI;
    }

    public static Shell? ShellOf(double peKm, double apKm, double inclDeg)
    {
        foreach (Shell s in Shells)
            if (Math.Abs(peKm - s.AltKm) <= ShellAltTolKm && Math.Abs(apKm - s.AltKm) <= ShellAltTolKm
                && Math.Abs(inclDeg - s.InclDeg) <= ShellInclTolDeg)
                return s;
        return null;
    }

    private static void Elements(Sat s)
    {
        try
        {
            s.PeKm = s.Orbit.PeriapsisAltitude / 1000;
            s.ApKm = s.Orbit.ApoapsisAltitude / 1000;
            s.InclDeg = InclinationDeg(s.Orbit);
            s.On = ShellOf(s.PeKm, s.ApKm, s.InclDeg);
        }
        catch { s.PeKm = s.ApKm = s.InclDeg = double.NaN; }
    }

    /// <summary>A virtual satellite: always open and settled (only those become virtual).</summary>
    public static Sat Describe(VirtualConstellation.VSat vs, int group, int index)
    {
        var s = new Sat { VS = vs, Id = vs.Id, Orbit = vs.Orbit, Group = group, Index = index };
        Elements(s);
        s.State = s.On != null ? State.InService : State.Open;
        return s;
    }

    public static Sat Describe(Vehicle v, int group, int index)
    {
        var s = new Sat { V = v, Id = v.Id, Orbit = v.Orbit, Group = group, Index = index };
        Elements(s);
        bool deployed = SatelliteControl.IsDeployed(v);
        bool ready = SatelliteControl.IsReady(v);
        s.State = !deployed ? (SatelliteControl.IsOrienting(v) ? State.Opening : State.Folded)
            : !ready ? State.Opening
            : s.On != null ? State.InService : State.Open;
        return s;
    }

    /// <summary>Every Starlink3-N-k in the save, by group (ascending), satellites by index.</summary>
    /// <summary>An incremental Groups(): the satellites described a few thousand at a time over several frames (12-13, a
    /// million: the whole scan at once was a 1-2 s hitch; user: "de manera escalonada").</summary>
    public sealed class GroupScan
    {
        public readonly SortedDictionary<int, List<Sat>> G = new();
        public int Next;
        public bool RealsDone;
    }

    /// <summary>Works on the scan for about budgetMs; true when it is complete (then its groups are sorted).</summary>
    public static bool Step(GroupScan sc, double budgetMs)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        long limit = (long)(budgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        if (!sc.RealsDone)
        {
            foreach (Vehicle v in Vehicles())
            {
                if (!TryParse(v.Id, out int g, out int i)) continue;
                if (!sc.G.TryGetValue(g, out var list)) sc.G[g] = list = new List<Sat>();
                list.Add(Describe(v, g, i));
            }
            sc.RealsDone = true;
        }
        var all = VirtualConstellation.All;
        while (sc.Next < all.Count)
        {
            var vs = all[sc.Next++];
            if (TryParse(vs.Id, out int g, out int i))
            {
                if (!sc.G.TryGetValue(g, out var list)) sc.G[g] = list = new List<Sat>();
                list.Add(Describe(vs, g, i));
            }
            if ((sc.Next & 255) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() - t0 > limit) return false;
        }
        foreach (var list in sc.G.Values) list.Sort((a, b) => a.Index.CompareTo(b.Index));
        return true;
    }

    public static SortedDictionary<int, List<Sat>> Groups()
    {
        var groups = new SortedDictionary<int, List<Sat>>();
        foreach (Vehicle v in Vehicles())
        {
            if (!TryParse(v.Id, out int g, out int i)) continue;
            if (!groups.TryGetValue(g, out var list)) groups[g] = list = new List<Sat>();
            list.Add(Describe(v, g, i));
        }
        foreach (var vs in VirtualConstellation.All)
        {
            if (!TryParse(vs.Id, out int g, out int i)) continue;
            if (!groups.TryGetValue(g, out var list)) groups[g] = list = new List<Sat>();
            list.Add(Describe(vs, g, i));
        }
        foreach (var list in groups.Values) list.Sort((a, b) => a.Index.CompareTo(b.Index));
        return groups;
    }
}
