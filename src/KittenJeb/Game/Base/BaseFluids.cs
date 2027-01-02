using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using G = KittenJeb.Game.Base.BaseGeo;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>The fluids the pipes and tanks carry (user 11-17: "no puede haber oxígeno y CH4 en la misma, cada uno es independiente").</summary>
internal enum Fluid { None, LOX, LCH4, LH2, Water }

internal enum PortDir { Out, In, Both }

/// <summary>A building's pipe port: where its stub rises out of the ground (local), the way the buried line leaves it, its fluid (None: whatever
/// the network carries - a tank), out / in / both, the stage that brings it.</summary>
internal sealed record PortDef(string Name, double3 At, double Yaw, Fluid Fixed, PortDir Dir, string Stage);

/// <summary>
/// The pipe network and the tanks (user 11-17, docs/INDUSTRY_T2.md: "un sistema de tuberías que irá por debajo del suelo, se conectarán como en
/// un videojuego... cada edificio... por su propia tubería... las tuberías se tendrán que fabricar y los Optimus tendrán que ponerlas... muy
/// importante que sea fácil").
/// - Every building that makes or takes a fluid has its PORT: a stub rising out of the ground with its valve (the refineries' LOX outlets, the
///   habitats' oxygen inlet, the tanks' fill-and-draw).
/// - The player draws a PIPELINE in the PIPES tool: click a port (or a pipe: a tee, or the ground: a junction vault to go on from later), click
///   the corners, click the other end. It snaps to ports and pipes; it turns red if the fluids would mix.
/// - A pipeline is a building site of its own (BaseWorld): for each 4 m section the Optimus dig the trench, lay a vacuum-jacketed section (a
///   printed item) and weld it; then they backfill and compact the trench. Buried, only its marker posts show (the PIPES tool shows the lines).
/// - The finished pipelines join their ports and junctions into NETWORKS; each carries one fluid (from its ports, or the first that comes into
///   its tanks). What a producer offers goes to the network's consumers first (the habitats' oxygen), then into its tanks one after the other
///   (the next only when the one before is full: "siempre se llena una antes que empezar otra"); consumers draw from the last filled first.
/// - TANKS (the T1 sphere): one fluid at a time (chosen in its panel, or AUTO: the first that comes), a cryocooler (its power by the fluid's
///   temperature) holds the heat leak; without power, or switched off, it boils off and vents.
/// </summary>
internal static class BaseFluids
{
    // ------------------------------------------------------------------ the fluids
    public static string Name(Fluid f) => f switch { Fluid.LOX => "LOX", Fluid.LCH4 => "LCH4", Fluid.LH2 => "LH2", Fluid.Water => "water", _ => "any" };
    public static string Long(Fluid f) => f switch { Fluid.LOX => "liquid oxygen", Fluid.LCH4 => "liquid methane", Fluid.LH2 => "liquid hydrogen", Fluid.Water => "water", _ => "no fluid yet" };
    /// <summary>kg/m3 at its storage temperature.</summary>
    public static double Density(Fluid f) => f switch { Fluid.LOX => 1141, Fluid.LCH4 => 422.6, Fluid.LH2 => 70.8, Fluid.Water => 1000, _ => 1000 };
    /// <summary>J/kg to boil it.</summary>
    public static double Latent(Fluid f) => f switch { Fluid.LOX => 213e3, Fluid.LCH4 => 510e3, Fluid.LH2 => 446e3, _ => double.PositiveInfinity };
    public static ImColor8 Colour(Fluid f, byte a = 255) => f switch
    {
        Fluid.LOX => new ImColor8(90, 170, 255, a), Fluid.LCH4 => new ImColor8(255, 150, 50, a), Fluid.LH2 => new ImColor8(255, 120, 200, a),
        Fluid.Water => new ImColor8(80, 230, 230, a), _ => new ImColor8(200, 205, 210, a),
    };

    public static Col Hud(Fluid f) => f switch
    {
        Fluid.LOX => new Col(90, 170, 255, 255), Fluid.LCH4 => new Col(255, 150, 50, 255), Fluid.LH2 => new Col(255, 120, 200, 255),
        Fluid.Water => new Col(80, 230, 230, 255), _ => new Col(200, 205, 210, 255),
    };

    // ------------------------------------------------------------------ nodes and pipelines
    /// <summary>A pipe's end: a building's port (Site, Port) or a junction vault on the ground (Free id). A vault on a pipeline (a tee) belongs to it.</summary>
    public readonly record struct NodeRef(int Site, int Port, int Free)
    {
        public bool IsPort => Free == 0;
        public string Key => IsPort ? $"p{Site}:{Port}" : $"n{Free}";
    }

    public sealed class Vault { public int Id; public string Body = ""; public double3 Ccf; public int OnLine; }

    public sealed class Line
    {
        public int SiteId;
        public NodeRef A, B;
        public List<double3> Pts = new();      // CCF corners, on the ground
        public double Length;
        public Fluid Fluid;                     // the network's, kept for the drawing
    }

    public static readonly Dictionary<int, Line> Lines = new();
    public static readonly Dictionary<int, Vault> Vaults = new();
    private static readonly Dictionary<int, Blueprint> PipeBps = new();
    public static int NextVault = 1;

    public const double SectionM = 4.0;

    public static Blueprint? PipeBlueprint(int siteId) => PipeBps.GetValueOrDefault(siteId);

    /// <summary>The ports of a site that are up (their stage built), with where they stand (CCF).</summary>
    public static IEnumerable<(int i, PortDef p, double3 ccf)> PortsOf(Site s)
    {
        for (int i = 0; i < s.Bp.Ports.Count; i++)
        {
            PortDef p = s.Bp.Ports[i];
            if (s.Complete || MiningWorld.StageBuilt(s, p.Stage)) yield return (i, p, s.ToCcf(p.At));
        }
    }

    public static double3? NodeCcf(NodeRef n)
    {
        if (n.IsPort) return Sites.FirstOrDefault(x => x.Id == n.Site) is Site s && n.Port < s.Bp.Ports.Count ? s.ToCcf(s.Bp.Ports[n.Port].At) : null;
        return Vaults.TryGetValue(n.Free, out Vault? v) ? v.Ccf : null;
    }

    /// <summary>A pipeline: its blueprint made from its route (a section every 4 m, split at the corners: lay and weld it, then backfill each
    /// section's trench), its site placed on the ground at its first point.</summary>
    public static Site NewLine(Celestial body, List<double3> pts, NodeRef a, NodeRef b, Fluid fluid)
    {
        double3 up = double3.Normalize(pts[0]);
        double3 fwd = pts[1] - pts[0];
        fwd -= up * double3.Dot(fwd, up);
        fwd = fwd.LengthSquared() > 1e-8 ? double3.Normalize(fwd) : double3.Normalize(double3.Cross(up, new double3(0, 0, 1)));
        int id = NextId;
        Blueprint bp = MakeBlueprint(body, pts, up, fwd, fluid);
        PipeBps[id] = bp;
        Site s = NewSite(bp, body, pts[0], fwd);
        var line = new Line { SiteId = s.Id, A = a, B = b, Pts = pts.ToList(), Fluid = fluid };
        for (int i = 1; i < pts.Count; i++) line.Length += (pts[i] - pts[i - 1]).Length();
        Lines[s.Id] = line;
        _dirty = true;
        Log.Info($"Base: {s.Name} planned: {line.Length:0} m, {bp.Stages[0].Elements.Count} section(s), {a.Key} -> {b.Key} ({Name(fluid)})");
        return s;
    }

    private static Blueprint MakeBlueprint(Celestial body, List<double3> pts, double3 up, double3 fwd, Fluid fluid)
    {
        var tmp = new Site { Origin = double3.Normalize(pts[0]) * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(up, true)), Fwd = fwd };
        var bp = new Blueprint
        {
            Id = "pipe", Name = "Pipeline (buried, vacuum-jacketed)", HasPad = false, PadCentre = new double2(0, 0), PadHalf = new double2(0.5, 0.5),
            Info = "A buried, vacuum-jacketed line: each 4 m section laid in its trench and welded, then the trench backfilled and compacted.",
        };
        var lay = new StageDef { Name = "Lay", Info = "the trench dug, a pipe section laid in it and welded to the last" };
        var fill = new StageDef { Name = "Backfill", Info = "the trench backfilled and compacted (plate compactor)" };
        foreach (var (a, b) in Sections(pts))
        {
            double3 la = tmp.ToLocal(a), lb = tmp.ToLocal(b);
            la.Z = lb.Z = 0;
            double3 mid = (la + lb) * 0.5, d = lb - la;
            double3 perp = d.LengthSquared() > 1e-8 ? double3.Normalize(new double3(-d.Y, d.X, 0)) : new double3(1, 0, 0);
            lay.Elements.Add(new ElementDef { Name = "pipe section", Model = -1, At = mid, Needs = Item.PipeSection, Tool = Tool.Welder, Work = Work.Weld, Seconds = 14, Spot = mid + perp * 1.1 });
            fill.Elements.Add(new ElementDef { Name = "backfill", Model = -1, At = mid, Tool = Tool.Compactor, Work = Work.Compact, Spot = la, To = lb, Seconds = 0 });
        }
        bp.Stages.Add(lay);
        bp.Stages.Add(fill);
        return bp;
    }

    /// <summary>The route cut into sections of at most 4 m, never across a corner (CCF ends).</summary>
    public static List<(double3 a, double3 b)> Sections(List<double3> pts)
    {
        var l = new List<(double3, double3)>();
        for (int i = 1; i < pts.Count; i++)
        {
            double3 a = pts[i - 1], b = pts[i];
            double len = (b - a).Length();
            int n = Math.Max(1, (int)Math.Ceiling(len / SectionM - 1e-6));
            for (int k = 0; k < n; k++) l.Add((a + (b - a) * (k / (double)n), a + (b - a) * ((k + 1) / (double)n)));
        }
        return l;
    }

    // ------------------------------------------------------------------ tanks
    public sealed class Tank
    {
        public Fluid Mode;                 // None: AUTO (takes the first fluid that comes)
        public Fluid Fluid;
        public double Kg, VentedKg, BoilKgH;
        public int Order;                  // fill order within its network (lower first)
        public bool Cooler = true;
        public string Status = "";
    }

    public static readonly Dictionary<int, Tank> Tanks = new();
    public const double TankVolM3 = 4.0 / 3 * Math.PI * BaseCatalog.TankRIn * BaseCatalog.TankRIn * BaseCatalog.TankRIn;
    public static Tank? TankOf(Site s) => s.Bp.Id == "tank_sphere" ? (Tanks.TryGetValue(s.Id, out Tank? t) ? t : Tanks[s.Id] = new Tank { Order = s.Id }) : null;
    public static double Capacity(Fluid f) => TankVolM3 * 0.95 * Density(f);
    /// <summary>The heat leak through the glass-bubble jacket (W): ~0.6 W/m2 over the outer shell, more for the colder hydrogen.</summary>
    public static double HeatLeakW(Fluid f) => f == Fluid.LH2 ? 650 : f == Fluid.Water ? 0 : 450;
    /// <summary>The cryocooler's power to hold it (W): a reverse Brayton cooler at ~20 % of Carnot (90 K: COP 0.08; 112 K: 0.12; 20 K: 0.0125);
    /// water: its freeze-protection heater.</summary>
    public static double CoolerW(Fluid f) => f switch { Fluid.LOX => 5600, Fluid.LCH4 => 3800, Fluid.LH2 => 52000, Fluid.Water => 1000, _ => 0 };

    public static double TankDemandW(Site s) => TankOf(s) is Tank t && s.Complete && t.Kg > 1 && t.Cooler ? CoolerW(t.Fluid) : 0;

    // ------------------------------------------------------------------ the networks
    public sealed class Net
    {
        public readonly List<NodeRef> Ports = new();
        public Fluid Fluid;
        public bool Conflict;
    }

    private static readonly Dictionary<string, Net> NetOf = new();
    public static readonly List<Net> Nets = new();
    private static bool _dirty = true;
    private static int _sitesSeen = -1, _doneSeen = -1;

    public static void MarkDirty() => _dirty = true;

    private static void Rebuild()
    {
        int done = Lines.Keys.Count(id => Sites.FirstOrDefault(x => x.Id == id) is { Complete: true });
        int portsUp = Sites.Sum(s => PortsOf(s).Count());
        if (!_dirty && done == _doneSeen && portsUp == _sitesSeen) return;
        _dirty = false; _doneSeen = done; _sitesSeen = portsUp;
        var parent = new Dictionary<string, string>();
        string Find(string x) { if (!parent.ContainsKey(x)) parent[x] = x; while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Join(string a, string b) => parent[Find(a)] = Find(b);
        // the ports that are up
        var ports = new List<NodeRef>();
        foreach (Site s in Sites) foreach (var (i, _, _) in PortsOf(s)) { var n = new NodeRef(s.Id, i, 0); ports.Add(n); Find(n.Key); }
        foreach (var (id, l) in Lines)
        {
            if (Sites.FirstOrDefault(x => x.Id == id) is not { Complete: true }) continue;
            Join(l.A.Key, l.B.Key);
            foreach (Vault v in Vaults.Values) if (v.OnLine == id) Join($"n{v.Id}", l.A.Key);
        }
        NetOf.Clear();
        Nets.Clear();
        foreach (var grp in ports.GroupBy(p => Find(p.Key)))
        {
            var n = new Net();
            n.Ports.AddRange(grp);
            var fluids = new HashSet<Fluid>();
            foreach (NodeRef p in n.Ports)
            {
                Site? s = Sites.FirstOrDefault(x => x.Id == p.Site);
                if (s == null) continue;
                Fluid f = s.Bp.Ports[p.Port].Fixed;
                if (f == Fluid.None && TankOf(s) is Tank t) f = t.Mode != Fluid.None ? t.Mode : t.Kg > 1 ? t.Fluid : Fluid.None;
                if (f != Fluid.None) fluids.Add(f);
            }
            n.Conflict = fluids.Count > 1;
            n.Fluid = fluids.Count == 1 ? fluids.First() : Fluid.None;
            Nets.Add(n);
            foreach (NodeRef p in n.Ports) NetOf[p.Key] = n;
        }
        // the lines' fluid, for the drawing
        foreach (Line l in Lines.Values) l.Fluid = NetOf.TryGetValue(l.A.Key, out Net? ln) ? ln.Fluid : FluidAt(l.A) is Fluid fa && fa != Fluid.None ? fa : FluidAt(l.B) ?? Fluid.None;
    }

    public static Net? NetworkOf(Site s, int port) { Rebuild(); return NetOf.GetValueOrDefault(new NodeRef(s.Id, port, 0).Key); }

    /// <summary>A port piped to something (its network has another port on it).</summary>
    public static bool PortConnected(Site s, int port) => NetworkOf(s, port) is Net n && n.Ports.Count > 1;

    private static IEnumerable<(Site s, Tank t)> TanksOn(Net n, Fluid f)
    {
        foreach (NodeRef p in n.Ports)
            if (Sites.FirstOrDefault(x => x.Id == p.Site) is Site s && s.Complete && TankOf(s) is Tank t && (t.Mode == Fluid.None || t.Mode == f) && (t.Kg < 1 || t.Fluid == f))
                yield return (s, t);
    }

    /// <summary>A producer offers kg of a fluid at one of its ports: the network's consumers take it first (a habitat's oxygen), then its tanks in
    /// their fill order (the next only when the one before is full). Returns what was taken; the rest stays with the producer. The line carries
    /// at most 15 kg/s (a DN100 vacuum-jacketed line: ~54 t/h of LOX).</summary>
    public static double Offer(Site from, int port, Fluid f, double kg, double dt)
    {
        if (kg <= 0 || NetworkOf(from, port) is not Net n || n.Conflict || n.Fluid != Fluid.None && n.Fluid != f) return 0;
        double left = Math.Min(kg, 15 * Math.Max(dt, 0.02));
        double start = left;
        // consumers: the habitats' oxygen store (vaporised from the LOX)
        if (f == Fluid.LOX)
            foreach (NodeRef p in n.Ports)
                if (Sites.FirstOrDefault(x => x.Id == p.Site) is Site hs && hs.Hab is Hab h && hs.Complete && left > 0)
                {
                    double take = Math.Min(left, Math.Max(0, HabO2Cap - h.O2StoreKg));
                    h.O2StoreKg += take; left -= take;
                }
        // the water splitters: their feed tank (12-23)
        if (f == Fluid.Water)
            foreach (NodeRef p in n.Ports)
                if (left > 0 && Sites.FirstOrDefault(x => x.Id == p.Site) is Site ws && ws.Bp.Id == "splitter" && ws != from) left -= Drills.TakeWater(ws, left);
        foreach (var (s, t) in TanksOn(n, f).OrderBy(x => x.t.Order).ThenBy(x => x.s.Id))
        {
            if (left <= 0) break;
            double room = Capacity(f) - t.Kg;
            if (room <= 0.5) continue;
            double put = Math.Min(left, room);
            if (t.Kg < 1) { if (t.Fluid != f) Log.Info($"Base: {s.Name} starts filling with {Long(f)}"); t.Fluid = f; _dirty = true; }
            t.Kg += put; left -= put;
            break;                                                         // one tank at a time
        }
        return start - left;
    }

    /// <summary>A consumer draws kg of a fluid from its network's tanks (the last filled first, so the earlier ones stay full).</summary>
    public static double Draw(Site at, int port, Fluid f, double kg)
    {
        if (kg <= 0 || NetworkOf(at, port) is not Net n || n.Conflict) return 0;
        double got = 0;
        foreach (var (_, t) in TanksOn(n, f).Where(x => x.t.Kg > 0 && x.t.Fluid == f).OrderByDescending(x => x.t.Order).ThenByDescending(x => x.s.Id))
        {
            double take = Math.Min(kg - got, t.Kg);
            t.Kg -= take; got += take;
            if (got >= kg) break;
        }
        return got;
    }

    /// <summary>What a port could draw of a fluid: all its network's tanks hold of it (kg).</summary>
    public static double Stock(Site at, int port, Fluid f) => NetworkOf(at, port) is { Conflict: false } n ? TanksOn(n, f).Where(x => x.t.Fluid == f).Sum(x => x.t.Kg) : 0;

    /// <summary>Two ports on one pipe network, of one fluid.</summary>
    public static bool Joined(Site a, int pa, Site b, int pb) => NetworkOf(a, pa) is { Conflict: false } n && n == NetworkOf(b, pb);

    public const double HabO2Cap = 120;

    /// <summary>Every frame (game seconds, any warp): the tanks' heat leak and cryocoolers (boil-off vented), the habitats drawing their oxygen.</summary>
    public static void Step(double dt)
    {
        if (dt <= 0) return;
        Rebuild();
        foreach (Site s in Sites)
        {
            if (TankOf(s) is Tank t)
            {
                if (!s.Complete) { t.Status = "being built"; continue; }
                if (t.Kg <= 1) { t.Kg = 0; t.BoilKgH = 0; if (t.Mode != Fluid.None) t.Fluid = t.Mode; t.Status = t.Mode == Fluid.None ? "EMPTY: takes the first fluid piped to it" : $"EMPTY: kept for {Long(t.Mode)}"; continue; }
                double supply = t.Cooler ? MiningWorld.SupplyOf(s) : 0;
                double leak = HeatLeakW(t.Fluid);
                double boil = double.IsInfinity(Latent(t.Fluid)) ? 0 : leak * (1 - supply) / Latent(t.Fluid);      // kg/s
                double lost = Math.Min(t.Kg, boil * dt);
                t.Kg -= lost; t.VentedKg += lost; t.BoilKgH = boil * 3600;
                double cap = Capacity(t.Fluid);
                t.Status = $"{t.Kg / 1000:0.0} of {cap / 1000:0} t {Name(t.Fluid)} ({t.Kg / cap * 100:0} %)"
                           + (!t.Cooler ? $" - COOLER OFF: boiling off {t.BoilKgH:0.0} kg/h" : supply < 0.99 ? $" - cooler at {supply * 100:0} %: boiling off {t.BoilKgH:0.0} kg/h" : " - cryocooler holding it");
            }
            // a habitat with its oxygen inlet piped tops its store up from the tanks
            if (s.Hab is Hab h && s.Complete && h.O2StoreKg < HabO2Cap - 5 && s.Bp.Ports.Count > 0 && PortConnected(s, 0))
                h.O2StoreKg += Draw(s, 0, Fluid.LOX, Math.Min(HabO2Cap - h.O2StoreKg, 0.5 * dt));
        }
    }

    // ------------------------------------------------------------------ the PIPES tool (BaseUi while placing "pipe")
    private static readonly List<double3> _route = new();
    private static NodeRef? _from;
    private static double _lastClickW;
    private static double3 _lastClickAt;

    public static void CancelTool() { _route.Clear(); _from = null; }
    public static bool Drawing => _from != null;

    /// <summary>What a point snaps to: a port within 3 m, a pipeline within 2 m (a tee), a vault within 2 m, or the ground.</summary>
    private static (NodeRef? node, double3 at, string label, int teeLine) Snap(double3 at, string body)
    {
        double best = 3.0;
        (NodeRef?, double3, string, int) hit = (null, at, "", 0);
        foreach (Site s in Sites.Where(x => x.Body == body))
            foreach (var (i, p, ccf) in PortsOf(s))
            {
                double d = Flat(ccf - at, at);
                if (d < best) { best = d; hit = (new NodeRef(s.Id, i, 0), ccf, $"{p.Name} of {s.Name}", 0); }
            }
        if (hit.Item1 != null) return hit;
        best = 2.0;
        foreach (Vault v in Vaults.Values.Where(x => x.Body == body))
        {
            double d = Flat(v.Ccf - at, at);
            if (d < best) { best = d; hit = (new NodeRef(0, 0, v.Id), v.Ccf, $"junction vault {v.Id}", 0); }
        }
        if (hit.Item1 != null) return hit;
        foreach (var (id, l) in Lines)
        {
            if (Sites.FirstOrDefault(x => x.Id == id)?.Body != body) continue;
            for (int i = 1; i < l.Pts.Count; i++)
            {
                double3 a = l.Pts[i - 1], ab = l.Pts[i] - a;
                double t = Math.Clamp(double3.Dot(at - a, ab) / Math.Max(1e-9, ab.LengthSquared()), 0, 1);
                double3 q = a + ab * t;
                double d = Flat(q - at, at);
                if (d < best) { best = d; hit = (null, q, $"a tee on Pipeline {id}", id); }
            }
        }
        return hit;
    }

    private static double Flat(double3 v, double3 at) { double3 u = double3.Normalize(at); return (v - u * double3.Dot(v, u)).Length(); }

    private static Fluid? FluidAt(NodeRef n)
    {
        if (!n.IsPort) return null;
        if (Sites.FirstOrDefault(x => x.Id == n.Site) is not Site s || n.Port >= s.Bp.Ports.Count) return null;
        if (NetOf.TryGetValue(n.Key, out Net? net) && net.Fluid != Fluid.None) return net.Fluid;
        Fluid f = s.Bp.Ports[n.Port].Fixed;
        if (f == Fluid.None && TankOf(s) is Tank t) f = t.Mode != Fluid.None ? t.Mode : t.Kg > 1 ? t.Fluid : Fluid.None;
        return f;
    }

    private static Fluid LineFluid(int lineId) => Lines.TryGetValue(lineId, out Line? l) ? l.Fluid : Fluid.None;

    /// <summary>The tool's frame: the ports and the lines drawn over the ground, the route being drawn to the mouse, the clicks. Returns the
    /// message for the cursor.</summary>
    public static string ToolFrame(Camera cam, Celestial body, ImDrawListPtr dl, float2 mouse, double3 at, Func<double3, float2?> screen)
    {
        Rebuild();
        Overlay(body, dl, screen, true);
        var (node, snapAt, label, tee) = Snap(at, body.Id);
        // the fluid the new line would carry: the start's and the end's (red if they differ)
        Fluid fa = _from is NodeRef f0 ? (FluidAt(f0) ?? (f0.IsPort ? Fluid.None : VaultFluid(f0.Free))) : Fluid.None;
        Fluid fb = node is NodeRef n1 ? (FluidAt(n1) ?? VaultFluid(n1.Free)) : tee > 0 ? LineFluid(tee) : Fluid.None;
        bool clash = fa != Fluid.None && fb != Fluid.None && fa != fb;
        Fluid fl = fa != Fluid.None ? fa : fb;
        ImColor8 col = clash ? new ImColor8(255, 70, 60, 255) : Colour(fl);
        if (screen(snapAt) is float2 sp)
        {
            dl.AddCircle(sp, label.Length > 0 ? 11 : 5, col, 20, 2.5f);
            if (label.Length > 0) dl.AddCircleFilled(sp, 4, col);
        }
        // the route so far and the next piece to the mouse
        var pts = _route.ToList();
        if (_from != null) pts.Add(snapAt);
        for (int i = 1; i < pts.Count; i++)
            if (screen(pts[i - 1]) is float2 a && screen(pts[i]) is float2 b) dl.AddLine(a, b, col, 4f);
        double len = 0;
        for (int i = 1; i < pts.Count; i++) len += (pts[i] - pts[i - 1]).Length();
        int secs = pts.Count > 1 ? Sections(pts).Count : 0;
        int stock = CountItem(Item.PipeSection);
        string msg = _from == null
            ? (label.Length > 0 ? $"click: start at the {label}" : "click a building's pipe port (or a pipe, or the ground) to start a pipeline   -   right click: leave the tool")
            : clash ? $"{Name(fa)} and {Name(fb)} cannot share a pipe: end it somewhere else"
            : $"{len:0} m, {secs} section(s) of 4 m ({stock} in the stockpiles)   -   {(label.Length > 0 ? $"click: end at the {label}" : "click: a corner, click it again: end here (a junction vault)")}   -   Backspace: undo a corner, right click: drop it";
        if (ImGui.IsKeyPressed(ImGuiKey.Backspace) && _route.Count > 1) _route.RemoveAt(_route.Count - 1);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            double wall = Environment.TickCount64 / 1000.0;
            bool again = wall - _lastClickW < 0.6 && Flat(at - _lastClickAt, at) < 1.0;
            _lastClickW = wall; _lastClickAt = at;
            if (_from == null)
            {
                NodeRef start = node ?? NewVault(body, snapAt, tee);
                _from = start;
                _route.Clear();
                _route.Add(snapAt);
            }
            else if (clash) BaseUi.Say(msg);
            else if (node != null || tee > 0 || again)
            {
                // the end: a port, a vault, a tee on a pipe, or here on the ground (a click twice on the same spot)
                if (Flat(snapAt - _route[^1], snapAt) > 0.5) _route.Add(snapAt);
                if (_route.Count < 2 || len < 1.0) { BaseUi.Say("a pipeline needs at least a metre"); return msg; }
                NodeRef end = node ?? NewVault(body, snapAt, tee);
                if (end.Key == _from.Value.Key) { BaseUi.Say("a pipeline cannot end where it starts"); return msg; }
                Site ps = NewLine(body, _route.ToList(), _from.Value, end, fl);
                BaseUi.Say($"{ps.Name} planned: {Lines[ps.Id].Length:0} m, {ps.Bp.Stages[0].Elements.Count} sections - the Optimus dig, lay and weld it, then backfill it");
                _route.Clear();
                _from = null;
            }
            else _route.Add(snapAt);
        }
        return msg;
    }

    private static Fluid VaultFluid(int id)
    {
        foreach (Line l in Lines.Values) if (l.A.Free == id || l.B.Free == id) return l.Fluid;
        return Vaults.TryGetValue(id, out Vault? v) && v.OnLine > 0 ? LineFluid(v.OnLine) : Fluid.None;
    }

    private static NodeRef NewVault(Celestial body, double3 at, int onLine)
    {
        var v = new Vault { Id = NextVault++, Body = body.Id, Ccf = MiningWorld.Ground(body, at), OnLine = onLine };
        Vaults[v.Id] = v;
        _dirty = true;
        return new NodeRef(0, 0, v.Id);
    }

    /// <summary>The lines and ports drawn over the ground (the PIPES tool, and the BASE view): each line in its fluid's colour, solid where it is
    /// finished, faint where planned; the ports as rings with their fluid.</summary>
    public static void Overlay(Celestial body, ImDrawListPtr dl, Func<double3, float2?> screen, bool labels)
    {
        foreach (var (id, l) in Lines)
        {
            Site? s = Sites.FirstOrDefault(x => x.Id == id);
            if (s == null || s.Body != body.Id) continue;
            bool done = s.Complete;
            double laid = s.Elements.Count > 0 ? s.Elements[0].Count(e => e.Done) / (double)Math.Max(1, s.Elements[0].Length) : 0;
            ImColor8 c = Colour(l.Fluid, done ? (byte)235 : (byte)120);
            for (int i = 1; i < l.Pts.Count; i++)
                if (screen(l.Pts[i - 1]) is float2 a && screen(l.Pts[i]) is float2 b) dl.AddLine(a, b, c, done ? 3.5f : 2f);
            if (labels && screen(l.Pts[l.Pts.Count / 2]) is float2 m)
                dl.AddText(m + new float2(6, -16), c, done ? $"{s.Name} {Name(l.Fluid)}" : $"{s.Name}: {(s.Stage == 0 ? $"laying {laid * 100:0} %" : "backfilling")}");
        }
        foreach (Vault v in Vaults.Values)
            if (v.Body == body.Id && screen(v.Ccf) is float2 p) dl.AddRect(p - new float2(5, 5), p + new float2(5, 5), new ImColor8(220, 220, 220, 220), 1, ImDrawFlags.None, 2);
        foreach (Site s in Sites.Where(x => x.Body == body.Id))
            foreach (var (i, p, ccf) in PortsOf(s))
            {
                if (screen(ccf) is not float2 sp) continue;
                Fluid f = FluidAt(new NodeRef(s.Id, i, 0)) ?? Fluid.None;
                bool con = PortConnected(s, i);
                dl.AddCircle(sp, 8, Colour(f), 20, con ? 3f : 1.5f);
                if (labels) dl.AddText(sp + new float2(10, -6), Colour(f, 230), $"{p.Name}{(f != Fluid.None ? $" ({Name(f)})" : "")}{(con ? "" : "  - not piped")}");
            }
    }

    // ------------------------------------------------------------------ the world: trenches, buried lines, markers, ports, vaults (BaseDraw)
    private static readonly Dictionary<int, List<(double3 a, double3 b, double za, double zb)>> SecCache = new();

    /// <summary>A pipeline site: each section open (its trench and its pipe) once laid, backfilled once compacted; a marker post every ~12 m and
    /// at the corners once buried. Ground-following (each section from the ground under its start to the ground under its end).</summary>
    public static void DrawLine(Site s, Celestial body, double4x4 w, IViewport vp, int frame)
    {
        if (!Lines.TryGetValue(s.Id, out Line? l)) return;
        if (!SecCache.TryGetValue(s.Id, out var secs))
        {
            secs = new();
            foreach (var (a, b) in Sections(l.Pts))
            {
                double3 la = s.ToLocal(MiningWorld.Ground(body, a)), lb = s.ToLocal(MiningWorld.Ground(body, b));
                secs.Add((la, lb, la.Z, lb.Z));
            }
            SecCache[s.Id] = secs;
        }
        bool laidAll = s.Stage >= 1, filledAll = s.Complete;
        double run = 0;
        for (int i = 0; i < secs.Count; i++)
        {
            var (a, b, _, _) = secs[i];
            bool laid = laidAll || s.Elements[0][i].Done;
            bool working = !laid && s.Elements[0][i].By is Optimus.Bot bw && BaseJobs.Of(bw) is { Step: 3 };
            bool filled = filledAll || s.Stage == 1 && s.Elements[1][i].Done;
            double3 d = b - a;
            double len = d.Length();
            run += len;
            if (len < 1e-3) continue;
            double yaw = Math.Atan2(-d.X, d.Y), pitch = Math.Atan2(d.Z, Math.Sqrt(d.X * d.X + d.Y * d.Y));
            doubleQuat q = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), pitch), doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), yaw));
            var sc = new double3(1, len / SectionM, 1);
            // backfilled on Mars: its own ground is back on top, whatever its colour there; the posts say where the line goes
            if (filled && s.Body == "Mars") { }
            else if (filled) BaseDraw.PutModel(G.PipeBuried, BaseDraw.Local(a + new double3(0, 0, 0.01), q, sc) * w, vp, frame);
            else if (laid || working) BaseDraw.PutModel(G.PipeTrench, BaseDraw.Local(a + new double3(0, 0, 0.02), q, sc) * w, vp, frame);
            // the marker posts, once buried: at each corner and every ~12 m
            if (filled && (i == 0 || (int)(run / 12) != (int)((run - len) / 12)))
                BaseDraw.PutModel(G.PipeMarker, BaseDraw.Local(a + new double3(Math.Cos(yaw) * 0.9, Math.Sin(yaw) * 0.9, 0), doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), yaw), new double3(1, 1, 1)) * w, vp, frame);
        }
    }

    public static void ForgetLine(int siteId) => SecCache.Remove(siteId);

    /// <summary>A building's ports (their stubs out of the ground), as built.</summary>
    public static void DrawPorts(Site s, Celestial body, double4x4 w, IViewport vp, int frame, Func<double3, double> groundZ)
    {
        foreach (var (_, p, _) in PortsOf(s))
        {
            double3 at = p.At;
            if (!s.Bp.HasPad) at.Z += groundZ(at);
            BaseDraw.PutModel(G.PipePort, BaseDraw.Local(at, doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), p.Yaw), new double3(1, 1, 1)) * w, vp, frame);
        }
    }

    /// <summary>The junction vaults on the ground.</summary>
    public static void DrawVaults(Camera cam, IViewport vp, int frame)
    {
        foreach (Vault v in Vaults.Values)
        {
            if (Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet(v.Body, out Astronomical? a) || a is not Celestial body) continue;
            double3 up = double3.Normalize(v.Ccf);
            double3 e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
            doubleQuat rot = KittenJeb.Modules.DockJets.FromAxes(e, double3.Cross(up, e), up);
            if (BaseDraw.FrameToEgo(cam, body, v.Ccf, rot) is double4x4 w) BaseDraw.PutModel(G.PipeVault, BaseDraw.Local(double3.Zero, doubleQuat.Identity, new double3(1, 1, 1)) * w, vp, frame);
        }
    }

    // ------------------------------------------------------------------ saved
    public sealed class SavedLine { public int Site { get; set; } public int[] A { get; set; } = new int[3]; public int[] B { get; set; } = new int[3]; public List<double[]> Pts { get; set; } = new(); public int Fluid { get; set; } }
    public sealed class SavedTank { public int Site { get; set; } public int Mode { get; set; } public int Fluid { get; set; } public double Kg { get; set; } public double Vented { get; set; } public int Order { get; set; } public bool Cooler { get; set; } = true; }
    public sealed class SavedVault { public int Id { get; set; } public string Body { get; set; } = ""; public double[] At { get; set; } = new double[3]; public int OnLine { get; set; } }
    public sealed class Saved
    {
        public List<SavedLine> Lines { get; set; } = new();
        public List<SavedTank> Tanks { get; set; } = new();
        public List<SavedVault> Vaults { get; set; } = new();
        public int NextVault { get; set; } = 1;
    }

    public static Saved Save()
    {
        var f = new Saved { NextVault = NextVault };
        foreach (Line l in Lines.Values)
            f.Lines.Add(new SavedLine { Site = l.SiteId, A = new[] { l.A.Site, l.A.Port, l.A.Free }, B = new[] { l.B.Site, l.B.Port, l.B.Free }, Pts = l.Pts.Select(p => new[] { p.X, p.Y, p.Z }).ToList(), Fluid = (int)l.Fluid });
        foreach (var (id, t) in Tanks) f.Tanks.Add(new SavedTank { Site = id, Mode = (int)t.Mode, Fluid = (int)t.Fluid, Kg = t.Kg, Vented = t.VentedKg, Order = t.Order, Cooler = t.Cooler });
        foreach (Vault v in Vaults.Values) f.Vaults.Add(new SavedVault { Id = v.Id, Body = v.Body, At = new[] { v.Ccf.X, v.Ccf.Y, v.Ccf.Z }, OnLine = v.OnLine });
        return f;
    }

    public static void Reset() { Lines.Clear(); Tanks.Clear(); Vaults.Clear(); PipeBps.Clear(); SecCache.Clear(); NetOf.Clear(); Nets.Clear(); NextVault = 1; _dirty = true; CancelTool(); }

    /// <summary>Before the sites (their pipelines' blueprints are made from the routes saved here).</summary>
    public static void Load(Saved? f, Func<string, Celestial?> bodyOf, Func<int, string> bodyOfSite)
    {
        Reset();
        if (f == null) return;
        NextVault = f.NextVault;
        foreach (SavedVault v in f.Vaults) Vaults[v.Id] = new Vault { Id = v.Id, Body = v.Body, Ccf = new double3(v.At[0], v.At[1], v.At[2]), OnLine = v.OnLine };
        foreach (SavedTank t in f.Tanks) Tanks[t.Site] = new Tank { Mode = (Fluid)t.Mode, Fluid = (Fluid)t.Fluid, Kg = t.Kg, VentedKg = t.Vented, Order = t.Order, Cooler = t.Cooler };
        foreach (SavedLine r in f.Lines)
        {
            var l = new Line { SiteId = r.Site, A = new NodeRef(r.A[0], r.A[1], r.A[2]), B = new NodeRef(r.B[0], r.B[1], r.B[2]), Pts = r.Pts.Select(a => new double3(a[0], a[1], a[2])).ToList(), Fluid = (Fluid)r.Fluid };
            for (int i = 1; i < l.Pts.Count; i++) l.Length += (l.Pts[i] - l.Pts[i - 1]).Length();
            Lines[l.SiteId] = l;
            if (l.Pts.Count >= 2 && bodyOf(bodyOfSite(l.SiteId)) is Celestial body)
            {
                double3 up = double3.Normalize(l.Pts[0]);
                double3 fwd = l.Pts[1] - l.Pts[0];
                fwd -= up * double3.Dot(fwd, up);
                fwd = fwd.LengthSquared() > 1e-8 ? double3.Normalize(fwd) : double3.Normalize(double3.Cross(up, new double3(0, 0, 1)));
                PipeBps[l.SiteId] = MakeBlueprint(body, l.Pts, up, fwd, l.Fluid);
            }
        }
        _dirty = true;
    }
}
