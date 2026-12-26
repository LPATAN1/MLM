using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using G = KittenJeb.Game.Base.BaseGeo;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The base's power grid (user 11-10: "un sistema de cableado... con total sentido entre todos los habitats"): every power building (solar arrays, battery
/// banks, habitats) has a junction pedestal; cables join them. The cables are planned by themselves - the shortest network that joins every junction
/// (a minimum spanning tree), each line routed round the obstacles by the robots' own way-finding (Nav) - and laid by the Optimus on foot from a reel,
/// metre by metre, drawn on the ground as far as laid. Power flows only through finished cables: each connected network adds its generation, feeds its
/// loads and charges or drains its batteries (the banks and the habitats' own).
/// </summary>
internal static class BasePower
{
    public sealed class Cable
    {
        public int Id, A, B;                // the two sites
        public List<double3> Route = new(); // CCF, a point every ~0.5 m, junction to junction
        public double Length, Laid;          // m
        public Optimus.Bot? By;
        public bool Done => Laid >= Length - 0.05;
    }

    public const double ReelM = 25;          // one reel of cable lays 25 m
    public static readonly List<Cable> Cables = new();
    /// <summary>What is left on the used reels (m), for the next cables (12-23: every cable threw its last reel's rest away; the starter cargo's 12 ran out
    /// with the printer - the one that makes more - not yet cabled).</summary>
    public static double SpareM;
    public static int NextCable = 1;

    // ------------------------------------------------------------------ power buildings and their junctions
    public static bool IsPower(Site s) => s.Kind != "zone" && (s.Bp.Power > 0 || s.Bp.Habitat || s.Bp.StorageJ > 0 || s.Bp.Consumer);

    /// <summary>The junction element of a site (the cable's end), if it has one.</summary>
    public static (int stage, int index)? Junction(Site s)
    {
        for (int i = 0; i < s.Bp.Stages.Count; i++)
            for (int j = 0; j < s.Bp.Stages[i].Elements.Count; j++)
                if (s.Bp.Stages[i].Elements[j].Model == G.Junction) return (i, j);
        return null;
    }

    /// <summary>To be wound up: one of its ends is being taken apart (Dismantle).</summary>
    public static bool TakeUp(Cable c) => Sites.Any(s => s.Demolish && (s.Id == c.A || s.Id == c.B));

    public static bool JunctionUp(Site s) => Junction(s) is (int st, int ix) && (s.Stage > st || s.Elements[st][ix].Done);

    public static double3 JunctionCcf(Site s) => Junction(s) is (int st, int ix) ? s.ToCcf(s.Bp.Stages[st].Elements[ix].At) : s.Origin;

    // ------------------------------------------------------------------ planning the network (when a junction goes up, or a site is removed)
    private static int _plannedFor = -1;

    /// <summary>Minimum spanning tree over the junctions that are up (Prim): every cable not yet there is planned; cables to sites gone are dropped.</summary>
    public static void Replan()
    {
        Cables.RemoveAll(c => Sites.All(s => s.Id != c.A) || Sites.All(s => s.Id != c.B));
        var nodes = Sites.Where(s => IsPower(s) && JunctionUp(s) && !s.Demolish).ToList();
        if (nodes.Count < 2) return;
        var inTree = new HashSet<int> { 0 };
        while (inTree.Count < nodes.Count)
        {
            double best = double.MaxValue;
            int bi = -1, bj = -1;
            foreach (int i in inTree)
                for (int j = 0; j < nodes.Count; j++)
                {
                    if (inTree.Contains(j)) continue;
                    double d = (JunctionCcf(nodes[i]) - JunctionCcf(nodes[j])).Length();
                    // a cable already there between them costs nothing (keep what is laid)
                    if (Cables.Any(c => c.A == nodes[i].Id && c.B == nodes[j].Id || c.A == nodes[j].Id && c.B == nodes[i].Id)) d = 0;
                    if (d < best) { best = d; bi = i; bj = j; }
                }
            if (bj < 0) break;
            inTree.Add(bj);
            Site a = nodes[bi], b = nodes[bj];
            if (Cables.Any(c => c.A == a.Id && c.B == b.Id || c.A == b.Id && c.B == a.Id)) continue;
            if ((JunctionCcf(a) - JunctionCcf(b)).Length() > 400) continue;
            var cab = new Cable { Id = NextCable++, A = a.Id, B = b.Id };
            Route(cab, JunctionCcf(a), JunctionCcf(b));
            Cables.Add(cab);
            Log.Info($"Base: cable {cab.Id} planned {a.Name} -> {b.Name}, {cab.Length:0} m ({Math.Ceiling(cab.Length / ReelM):0} reel(s))");
        }
    }

    /// <summary>The cable's way: round the obstacles (Nav), every 0.5 m.</summary>
    /// <summary>The part not laid yet planned again from where the cable stops (11-11: buildings placed after the plan stood on its route; the robot
    /// circled its next point for minutes). The laid part stays as it is.</summary>
    public static void Reroute(Cable c)
    {
        if (c.Route.Count < 2 || c.Done) return;
        var (at, next) = Along(c, c.Laid);
        var kept = c.Route.Take(next).ToList();
        kept.Add(at);
        var tmp = new Cable { Id = c.Id, A = c.A, B = c.B };
        Route(tmp, at, c.Route[^1]);
        kept.AddRange(tmp.Route.Skip(1));
        c.Route = kept;
        c.Length = 0;
        for (int i = 1; i < c.Route.Count; i++) c.Length += (c.Route[i] - c.Route[i - 1]).Length();
        Log.Info($"Base: cable {c.Id} planned again from {c.Laid:0} m: {c.Length:0} m now");
    }

    private static void Route(Cable c, double3 from, double3 to)
    {
        List<double3> corners = Nav.PlanPoints(from, to) ?? new List<double3> { to };
        var pts = new List<double3> { from };
        double3 last = from;
        foreach (double3 p in corners)
        {
            double d = (p - last).Length();
            int n = Math.Max(1, (int)Math.Ceiling(d / 0.5));
            for (int k = 1; k <= n; k++) pts.Add(last + (p - last) * (k / (double)n));
            last = p;
        }
        c.Route = pts;
        c.Length = 0;
        for (int i = 1; i < pts.Count; i++) c.Length += (pts[i] - pts[i - 1]).Length();
    }

    /// <summary>The point at a distance along a cable, and the index of the route point after it.</summary>
    public static (double3 at, int next) Along(Cable c, double s)
    {
        double acc = 0;
        for (int i = 1; i < c.Route.Count; i++)
        {
            double seg = (c.Route[i] - c.Route[i - 1]).Length();
            if (acc + seg >= s) return (c.Route[i - 1] + (c.Route[i] - c.Route[i - 1]) * ((s - acc) / Math.Max(seg, 1e-6)), i);
            acc += seg;
        }
        return (c.Route[^1], c.Route.Count - 1);
    }

    /// <summary>How far along the cable the point nearest to p is (for the robot laying it).</summary>
    public static double Progress(Cable c, double3 p, double from, double to)
    {
        // projected on each piece of the route (11-10: only its corners counted - on a long straight piece the robot stood at its goal, the cable
        // never grew, and it turned on the spot)
        double acc = 0, best = from, bd = double.MaxValue;
        for (int i = 1; i < c.Route.Count; i++)
        {
            double3 a = c.Route[i - 1], ab = c.Route[i] - a;
            double seg = ab.Length();
            if (acc + seg >= from - 1 && acc <= to + 1 && seg > 1e-6)
            {
                // measured flat (11-11: the route lies on a plane, the robot walks the real ground and the pads metres over it: never "near" it)
                double3 up = double3.Normalize(a);
                double3 abH = ab - up * double3.Dot(ab, up), apH = (p - a) - up * double3.Dot(p - a, up);
                double segH = Math.Max(1e-6, abH.LengthSquared());
                double t = Math.Clamp(double3.Dot(apH, abH) / segH, 0, 1);
                double d = (abH * t - apH).Length();
                if (d < 1.2 && acc + t * seg >= best - 1e-6 && d < bd + 0.3) { bd = Math.Min(bd, d); best = acc + t * seg; }
            }
            acc += seg;
        }
        return Math.Clamp(best, from, to);
    }

    // ------------------------------------------------------------------ the flow of power, every frame
    public sealed class Net
    {
        public List<Site> Sites = new();
        public double Gen, Load, StoredJ, CapJ;
        /// <summary>The loads served first (11-17 test: the LOX boiled off at night when the grid ran short): the tanks' cryocoolers and the habitats.</summary>
        public double Crit, Flex, FlexGot, CritRatio = 1, Ratio = 1, NukeGen;
        /// <summary>Who makes and who uses it (W), for the HUD's power card: by name.</summary>
        public readonly List<(string name, double w, int kind)> Parts = new();      // kind 0 generation, 1 critical, 2 ordinary, 3 spare-only
    }

    public static readonly List<Net> Nets = new();

    public static void Step(double dt, Func<Site, double> sun)
    {
        if (Sites.Count == 0) { Nets.Clear(); return; }
        int junctionsUp = Sites.Count(s => IsPower(s) && JunctionUp(s) && !s.Demolish);
        if (junctionsUp != _plannedFor) { _plannedFor = junctionsUp; Replan(); }
        // the networks: sites joined by finished cables (each power site on its own otherwise)
        var parent = new Dictionary<int, int>();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        foreach (Site s in Sites.Where(IsPower)) parent[s.Id] = s.Id;
        foreach (Cable c in Cables.Where(c => c.Done && !TakeUp(c)))
            if (parent.ContainsKey(c.A) && parent.ContainsKey(c.B)) parent[Find(c.A)] = Find(c.B);
        Nets.Clear();
        foreach (var grp in Sites.Where(IsPower).GroupBy(s => Find(s.Id)))
        {
            var n = new Net { Sites = grp.ToList() };
            double flex = 0;
            foreach (Site s in n.Sites)
            {
                // the processing plant (docs/MINING.md): what it runs as far as it is built, once its junction is cabled
                if (s.Bp.Consumer && JunctionUp(s))
                {
                    double d = MiningWorld.DemandW(s);
                    // 11-20 (user: the reactor's salt "congelado"): the reactor's heaters, pumps and controls are critical too - on a short network they
                    // fell under 30 % with the refineries and the salt froze back in its tank; now they come first, like the cryocoolers
                    bool crit = s.Bp.Id is "tank_sphere" or CrateLink.BpId || s.Bp.Nuclear;       // (the robots' charge too: without them nothing is ever repaired)
                    if (s.Bp.Flexible) { flex += d; n.Parts.Add((s.Bp.Name, d, 3)); }
                    else { n.Load += d; if (crit) n.Crit += d; n.Parts.Add((s.Bp.Name, d, crit ? 1 : 2)); }
                    if (s.Bp.FlexPart) { double fd = MiningWorld.FlexDemandW(s); flex += fd; n.Parts.Add((s.Bp.Name + " - cells", fd, 3)); }
                }
                if (s.Bp.Nuclear)
                {
                    // the T4 reactor (11-18): what it sends out once its switchyard is up, before the radiator field is finished
                    double gn = Nuclear.GenW(s);
                    n.Gen += gn; n.NukeGen += gn;
                    if (Nuclear.Online(s)) n.Parts.Add((s.Bp.Name, gn, 0));
                    continue;
                }
                if (!s.Complete) continue;
                double g = s.Bp.Steady ? (s.StoredJ < BaseCatalog.MiniLifeJ ? s.Bp.Power : 0) : s.Bp.Power * sun(s) * Research.M(Stat.Solar);
                if (s.Bp.Steady) s.StoredJ += g * dt;              // the mini reactor's fuel: ten full-power years (it gives its rating whatever is drawn)
                n.Gen += g;
                if (s.Bp.Power > 0) n.Parts.Add((s.Bp.Name, g, 0));
                if (s.Hab is Hab h) { n.Load += h.PowerUse; n.Crit += h.PowerUse; n.Parts.Add((s.Bp.Name, h.PowerUse, 1)); n.StoredJ += h.BatteryJ; n.CapJ += h.BatteryCapJ; }
                if (s.Bp.StorageJ > 0) { n.StoredJ += s.StoredJ; n.CapJ += s.Bp.StorageJ * Research.M(Stat.BatteryCap); }
            }
            // the cell banks on the spare power (user 11-13): the sun the rest does not use, or all they want while the batteries are over half full
            // the T3 reserve battery (11-20): its energy is for the critical loads only - not counted for the cells' "over half full"
            double resCap = 0, resSt = 0;
            foreach (Site s in n.Sites)
                if (s.Complete && s.Bp.Reserve) { resCap += s.Bp.StorageJ * Research.M(Stat.BatteryCap); resSt += s.StoredJ; }
            double nCap = n.CapJ - resCap, nSt = n.StoredJ - resSt;
            double spare = nCap > 0 && nSt > 0.5 * nCap ? double.MaxValue : Math.Max(0, n.Gen - n.Load);
            double flexRatio = flex > 0 ? Math.Min(1, spare / flex) : 0;
            n.Load += flex * flexRatio;
            n.Flex = flex; n.FlexGot = flex * flexRatio;
            // what a reactor on LOAD FOLLOW should send: the loads, the cells' want, the batteries' charge (to full in ~2 h), less the other sources
            double charge = n.CapJ > 0 ? Math.Max(0, n.CapJ - n.StoredJ) / 7200 : 0;
            double want = n.Load - flex * flexRatio + flex + charge - (n.Gen - n.NukeGen);
            foreach (Site s in n.Sites) if (Nuclear.Of(s) is Reactor rr) rr.FollowW = Math.Max(0, want);
            // the balance into (or out of) every store on the network, by its share of the capacity
            double flow = (n.Gen - n.Load) * dt;
            if (resCap > 0 && flow < 0)
            {
                // short with a reserve on the network: the ordinary stores give first; the reserve gives only what the critical loads still lack
                double need = -flow, fromNorm = Math.Min(need, Math.Max(0, nSt));
                double critShort = Math.Max(0, n.Crit - n.Gen) * dt;
                double fromRes = Math.Min(Math.Min(need - fromNorm, critShort), Math.Max(0, resSt));
                foreach (Site s in n.Sites.Where(x => x.Complete))
                {
                    double cap = s.Hab?.BatteryCapJ ?? s.Bp.StorageJ * Research.M(Stat.BatteryCap);
                    if (cap <= 0) continue;
                    if (s.Bp.Reserve) s.StoredJ = Math.Clamp(s.StoredJ - fromRes * cap / resCap, 0, cap);
                    else if (nCap > 0)
                    {
                        double share = fromNorm * cap / nCap;
                        if (s.Hab is Hab h) h.BatteryJ = Math.Clamp(h.BatteryJ - share, 0, h.BatteryCapJ);
                        else s.StoredJ = Math.Clamp(s.StoredJ - share, 0, cap);
                    }
                }
            }
            else if (n.CapJ > 0)
                foreach (Site s in n.Sites.Where(x => x.Complete))
                {
                    double cap = s.Hab?.BatteryCapJ ?? s.Bp.StorageJ * Research.M(Stat.BatteryCap);
                    if (cap <= 0) continue;
                    double share = flow * cap / n.CapJ;
                    if (s.Hab is Hab h) h.BatteryJ = Math.Clamp(h.BatteryJ + share, 0, h.BatteryCapJ);
                    else s.StoredJ = Math.Clamp(s.StoredJ + share, 0, s.Bp.StorageJ * Research.M(Stat.BatteryCap));
                }
            n.StoredJ = n.Sites.Where(x => x.Complete).Sum(s => s.Hab?.BatteryJ ?? (s.Bp.StorageJ > 0 ? s.StoredJ : 0));
            foreach (Site s in n.Sites) if (s.Hab is Hab h) { h.PowerIn = n.Gen; h.GridStoredJ = n.StoredJ; h.GridCapJ = n.CapJ; h.GridLoad = n.Load; }
            // a consumer gets what the network has: all of it while there is stored energy or enough sun, else its share
            // short (no stored energy, not enough sun): the critical loads first (the cryocoolers: else the LOX boils off), the rest share what is left
            // (with a reserve: the ordinary stores make it "plenty"; the reserve keeps only the critical loads whole)
            double resNow = resCap > 0 ? n.Sites.Where(x => x.Complete && x.Bp.Reserve).Sum(x => x.StoredJ) : 0;
            bool plenty = n.StoredJ - resNow > 1000 || n.Gen >= n.Load;
            double critRatio = plenty || n.Gen >= n.Crit || resNow > 1000 ? 1 : n.Crit > 0 ? n.Gen / n.Crit : 0;
            double ratio = plenty ? 1 : n.Load - n.Crit > 1 ? Math.Max(0, n.Gen - n.Crit) / (n.Load - n.Crit) : 0;
            n.CritRatio = critRatio; n.Ratio = ratio;
            foreach (Site s in n.Sites)
                if (s.Bp.Consumer)
                {
                    MiningWorld.SetSupply(s, JunctionUp(s) ? (s.Bp.Flexible ? flexRatio : s.Bp.Id is "tank_sphere" or CrateLink.BpId || s.Bp.Nuclear ? critRatio : ratio) : 0);
                    if (s.Bp.FlexPart) MiningWorld.SetFlexSupply(s, JunctionUp(s) ? flexRatio : 0);
                }
            Nets.Add(n);
        }
        Diary();
    }

    private static long _diaryAt;
    /// <summary>For the log, once a minute: what the biggest network makes, uses and has stored, and by whom (12-25: a base at 43 % and no way to see why).</summary>
    private static void Diary()
    {
        if (Environment.TickCount64 < _diaryAt || Nets.OrderByDescending(x => x.Sites.Count).FirstOrDefault() is not Net n || n.Sites.Count < 2) return;
        _diaryAt = Environment.TickCount64 + 60000;
        string By(bool gen) => string.Join(", ", n.Parts.Where(p => p.kind == 0 == gen && p.w > 50).GroupBy(p => p.name).Select(g => (g.Key, g.Count(), g.Sum(p => p.w))).OrderByDescending(g => g.Item3).Take(6)
            .Select(g => FormattableString.Invariant($"{(g.Item2 > 1 ? g.Item2 + "x " : "")}{g.Key} {g.Item3 / 1000:0.0}")));
        Log.Info(FormattableString.Invariant($"POWERDIAG {n.Sites.Count} sites: made {n.Gen / 1000:0.0} kW, wanted {(n.Load - n.FlexGot) / 1000:0.0} kW (+ spare-only {n.Flex / 1000:0}, got {n.FlexGot / 1000:0}), stored {n.StoredJ / 3.6e6:0.0} of {n.CapJ / 3.6e6:0.0} kWh, supply {n.Ratio * 100:0} %. Makes: {By(true)}. Uses: {By(false)}"));
    }

    /// <summary>Winding it up: the laid end as far back as the robot has walked along it (at most 1.5 m at a time).</summary>
    public static double Back(Cable c, double3 p, double to)
    {
        double3 up = double3.Normalize(p);
        for (double s = Math.Max(to, c.Laid - 1.5); s < c.Laid; s += 0.1)
        {
            double3 d = Along(c, s).at - p;
            if ((d - up * double3.Dot(d, up)).Length() < 0.9) return s;
        }
        return c.Laid;
    }

    public static Net? NetOf(Site s) => Nets.FirstOrDefault(n => n.Sites.Contains(s));

    // ------------------------------------------------------------------ saved
    public sealed class SavedCable
    {
        public int Id { get; set; }
        public int A { get; set; }
        public int B { get; set; }
        public List<double[]> Route { get; set; } = new();
        public double Laid { get; set; }
    }

    public static List<SavedCable> Save() => Cables.Select(c => new SavedCable { Id = c.Id, A = c.A, B = c.B, Laid = c.Laid, Route = c.Route.Select(p => new[] { p.X, p.Y, p.Z }).ToList() }).ToList();

    public static void Load(List<SavedCable>? rows, double? spare)
    {
        // a game from before the rests were kept: what its cables left over
        SpareM = spare ?? rows?.Sum(r => Math.Ceiling(r.Laid / ReelM - 0.01) * ReelM - r.Laid) ?? 0;
        SpareM = Math.Max(0, SpareM);
        if (SpareM > 1) Log.Info($"Base: {SpareM:0} m of cable left on the used reels");
        Cables.Clear();
        _plannedFor = -1;
        if (rows == null) return;
        foreach (SavedCable r in rows)
        {
            var c = new Cable { Id = r.Id, A = r.A, B = r.B, Laid = r.Laid, Route = r.Route.Select(a => new double3(a[0], a[1], a[2])).ToList() };
            for (int i = 1; i < c.Route.Count; i++) c.Length += (c.Route[i] - c.Route[i - 1]).Length();
            Cables.Add(c);
            NextCable = Math.Max(NextCable, c.Id + 1);
        }
    }

    public static void Reset() { SpareM = 0; Cables.Clear(); Nets.Clear(); _plannedFor = -1; NextCable = 1; }
}
