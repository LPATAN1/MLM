using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// Lunar mining (user 11-11, docs/MINING.md): prospecting areas swept by prospector rovers, the composition map they build (what is known, cell by cell,
/// with each instrument's error), mine zones dug by drum excavators, and the processing plant they deliver to (screen, separators, hydrogen reduction,
/// electrolysis, sintering), its outputs laid in its output bay for the Optimus. Our own machines (not KSA vehicles): no physics, no warp cost.
/// </summary>
internal static class MiningWorld
{
    public const double CellM = 2.0;                  // the map's cells
    public const double DensityKgM3 = 1600;           // loose regolith, top metre (Apollo cores: 1.5-1.8 t/m3)

    // ------------------------------------------------------------------ what is known
    /// <summary>One cell of the map as measured: the instruments' values (with their errors); drilled: as the core showed it.</summary>
    public sealed class Known
    {
        public double3 At;               // CCF, on the ground at the cell's middle
        public int Level;                // 1 scanned (neutrons, GPR, LIBS/XRF), 2 drilled (a core to 1 m)
        public float FeO, TiO2, Al2O3, SiO2, FeMetal, H2O, IceTop, Regolith, Rocks, Lit;
        public bool Psr;
    }

    public static readonly Dictionary<(long, long, long), Known> Map = new();

    /// <summary>The map's key of a place: its point on a sphere of 1737 km (11-11: on the ground's height, the zones' points - on their flat plane -
    /// never found the cells the rover had mapped on the real ground metres above or below: 0 % mapped).</summary>
    private const double KeyR = 1737400;
    private static double3 OnSphere(double3 ccf) => double3.Normalize(ccf) * KeyR;
    // 1 m keys (11-11: in 2 m keys two neighbouring cells, 2 m apart on the ground, could fall in one key - one overwrote the other: holes in the map)
    private const double KeyM = 1.0;
    public static (long, long, long) Key(double3 ccf) { double3 p = OnSphere(ccf); return ((long)Math.Floor(p.X / KeyM), (long)Math.Floor(p.Y / KeyM), (long)Math.Floor(p.Z / KeyM)); }

    /// <summary>The map's cell nearest a place (any height over it), if one is known within 1.45 m (half a cell's diagonal: 11-11 at 3 m whole lanes counted as mapped).</summary>
    public static Known? KnownAt(double3 ccf)
    {
        double3 p = OnSphere(ccf);
        var (x, y, z) = Key(ccf);
        Known? best = null;
        double bd = 1.45;
        for (long a = x - 2; a <= x + 2; a++)
            for (long b = y - 2; b <= y + 2; b++)
                for (long c = z - 2; c <= z + 2; c++)
                    if (Map.TryGetValue((a, b, c), out Known? k))
                    {
                        double d = (OnSphere(k.At) - p).Length();
                        if (d < bd) { bd = d; best = k; }
                    }
        return best;
    }

    /// <summary>A measurement: the true value with the instrument's error (fixed for the place: measuring again gives the same).</summary>
    private static float Meas(double truth, double rel, double abs, double3 at, int seed)
    {
        double u = Geology.Value(at, 0.7, seed) * 2 - 1;
        return (float)Math.Max(0, truth * (1 + rel * u) + abs * u);
    }

    /// <summary>The prospector's instruments over a cell (level 1), or its drill (level 2: the core, exact).</summary>
    public static Known Record(Celestial body, double3 groundCcf, int level)
    {
        // the cell already on the map here (a core upgrades the scanned cell itself: 11-11 cores made new cells beside the old ones)
        Known? k = KnownAt(groundCcf);
        if (k != null && k.Level >= level) return k;
        if (k != null) groundCcf = k.At;
        var key = Key(groundCcf);
        Comp t = Geology.At(body, double3.Normalize(groundCcf));
        k ??= new Known { At = groundCcf };
        k.Level = level;
        if (level >= 2)
        {
            k.FeO = (float)t.FeO; k.TiO2 = (float)t.TiO2; k.Al2O3 = (float)t.Al2O3; k.SiO2 = (float)t.SiO2; k.FeMetal = (float)t.FeMetal;
            k.H2O = (float)t.H2O; k.IceTop = (float)t.IceTop; k.Regolith = (float)t.Regolith; k.Rocks = (float)t.Rocks;
        }
        else
        {
            // LIBS / XRF: elements +-10 %; neutron spectrometer: hydrogen +-25 %, nothing under 0.05 % and it only sees the top ~0.8 m;
            // GPR: the regolith's depth +-20 %, stones +-0.08
            k.FeO = Meas(t.FeO, 0.10, 0.2, groundCcf, 1); k.TiO2 = Meas(t.TiO2, 0.12, 0.05, groundCcf, 2); k.Al2O3 = Meas(t.Al2O3, 0.08, 0.3, groundCcf, 3);
            k.SiO2 = Meas(t.SiO2, 0.05, 0.3, groundCcf, 4); k.FeMetal = Meas(t.FeMetal, 0.25, 0.03, groundCcf, 5);
            // (Mars: its ground radar tells clean ice from dry ground down to 5 m)
            double to = body.Id == "Mars" ? 5 : 0.8, seen = t.IceTop < to ? t.H2O * (body.Id == "Mars" ? 1 : 1 - t.IceTop / to) : 0;
            k.H2O = seen < 0.05 ? 0 : Meas(seen, 0.25, 0.02, groundCcf, 6);
            k.IceTop = Meas(t.IceTop, 0.3, 0.05, groundCcf, 7);
            k.Regolith = Meas(t.Regolith, 0.20, 0.2, groundCcf, 8);
            k.Rocks = (float)Math.Clamp(t.Rocks + (Geology.Value(groundCcf, 0.7, 9) - 0.5) * 0.16, 0, 1);
        }
        k.Lit = (float)t.Lit; k.Psr = t.Psr;
        Map[key] = k;
        return k;
    }

    // ------------------------------------------------------------------ areas (a prospecting area, a mine zone): a rectangle on the ground
    public sealed class Area
    {
        public int Id;
        public string Kind = "";         // "prospect" or "mine"
        public string Body = "";
        public double3 Origin, Fwd;      // CCF on the ground at its middle; its +Y
        public double Hx, Hy;
        public double[] Mined = Array.Empty<double>();   // mine: m dug from each cell
        public int Nx, Ny;
        public int Priority = 3;
        public bool Paused;
        // a mine: dug layer by layer (PassM each), its lanes in order, both ways (MiningMachines)
        public int Layer, NextLane;
        public HashSet<int> LanesDone = new();
        /// <summary>11-15 deep mining: the panel being dug (PanelLanes lanes wide, down to its cells' limits before the next) and each cell's depth limit (m).</summary>
        public int Panel;
        public double[] Cap = Array.Empty<double>();
        public string Name => Kind == "mine" ? $"Mine zone {Id}" : $"Prospect area {Id}";
        public double3 Up => double3.Normalize(Origin);
        public double3 Right => double3.Normalize(double3.Cross(Fwd, Up));
        public double3 ToCcf(double3 l) => Origin + Right * l.X + Fwd * l.Y + Up * l.Z;
        public double3 ToLocal(double3 ccf) { double3 d = ccf - Origin; return new double3(double3.Dot(d, Right), double3.Dot(d, Fwd), double3.Dot(d, Up)); }
        public double3 CellLocal(int i, int j) => new(-Hx + (i + 0.5) * CellM, -Hy + (j + 0.5) * CellM, 0);
        public bool Contains(double3 ccf, double margin = 0) { var l = ToLocal(ccf); return Math.Abs(l.X) <= Hx + margin && Math.Abs(l.Y) <= Hy + margin && Math.Abs(l.Z) < 40; }
    }

    public static readonly List<Area> Areas = new();
    public static int NextArea = 1;
    public const double MaxDigM = 12.0;               // 11-15: deep mining - no cell deeper than this (its own limit: its regolith, the pit's walls)
    public const double WallSlope = 0.70;             // the pit's walls: loose regolith stands at ~35 deg - a cell this far below the zone's edge per m in from it
    public const double FloorMargin = 0.3;            // the drums stop this far above the loose regolith's base (the fractured rock under it)

    /// <summary>Each cell's depth limit (m): its loose regolith less a margin, the wall slope from the zone's edge, at most MaxDigM. Computed once.</summary>
    public static double[] Caps(Area a)
    {
        if (a.Cap.Length == a.Nx * a.Ny) return a.Cap;
        var cap = new double[a.Nx * a.Ny];
        Celestial? body = Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(a.Body, out Astronomical? ab) ? ab as Celestial : null;
        for (int i = 0; i < a.Nx; i++)
            for (int j = 0; j < a.Ny; j++)
            {
                double edge = Math.Min(Math.Min(i + 0.5, a.Nx - i - 0.5), Math.Min(j + 0.5, a.Ny - j - 0.5)) * CellM;
                double reg = body != null ? Geology.RegolithDepth(body, double3.Normalize(a.ToCcf(a.CellLocal(i, j)))) : 6;
                cap[j * a.Nx + i] = Math.Max(0, Math.Min(MaxDigM, Math.Min(reg - FloorMargin, edge * WallSlope)));
            }
        a.Cap = cap;
        return cap;
    }

    /// <summary>The ground point (CCF) under a direction: natural ground with our pads (what the wheels roll on).</summary>
    public static double3 Ground(Celestial body, double3 ccfNear) { double3 d = double3.Normalize(ccfNear); return d * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(d, true)); }

    public static Area NewArea(string kind, Celestial body, double3 a, double3 b, double3 fwd)
    {
        double3 up = double3.Normalize((a + b) / 2);
        fwd = double3.Normalize(fwd - up * double3.Dot(fwd, up));
        double3 right = double3.Normalize(double3.Cross(fwd, up));
        double3 d = b - a;
        double hx = Math.Clamp(Math.Abs(double3.Dot(d, right)) / 2, 2, 1000);      // any size (user 11-11), up to 2 x 2 km
        double hy = Math.Clamp(Math.Abs(double3.Dot(d, fwd)) / 2, 2, 1000);
        hx = Math.Ceiling(hx / CellM) * CellM; hy = Math.Ceiling(hy / CellM) * CellM;
        var ar = new Area { Id = NextArea++, Kind = kind, Body = body.Id, Origin = Ground(body, (a + b) / 2), Fwd = fwd, Hx = hx, Hy = hy };
        ar.Nx = (int)Math.Round(2 * hx / CellM); ar.Ny = (int)Math.Round(2 * hy / CellM);
        if (kind == "mine") ar.Mined = new double[ar.Nx * ar.Ny];
        Areas.Add(ar);
        Log.Info($"Mining: {ar.Name} marked, {2 * hx:0} x {2 * hy:0} m");
        return ar;
    }

    /// <summary>A mine zone over exactly a prospecting area (user 11-11: "la misma zona donde se ha hecho prospect"): its place, turn and size
    /// (up to the mine's 80 x 80 m).</summary>
    public static Area MineFrom(Area p)
    {
        var ar = new Area { Id = NextArea++, Kind = "mine", Body = p.Body, Origin = p.Origin, Fwd = p.Fwd, Hx = p.Hx, Hy = p.Hy, Priority = p.Priority };   // exactly its size (user 11-11)
        ar.Nx = (int)Math.Round(2 * ar.Hx / CellM); ar.Ny = (int)Math.Round(2 * ar.Hy / CellM);
        ar.Mined = new double[ar.Nx * ar.Ny];
        Areas.Add(ar);
        Log.Info($"Mining: {ar.Name} marked over {p.Name}, {2 * ar.Hx:0} x {2 * ar.Hy:0} m");
        return ar;
    }

    /// <summary>A prospecting area becomes a mine zone, exactly as it is (its map stays: the map is of the ground); its rovers are free again.</summary>
    public static string TurnIntoMine(Area a)
    {
        Area mz = MineFrom(a);
        Areas.Remove(a);
        foreach (MiningMachines.Machine m in MiningMachines.All) if (m.AreaId == a.Id) m.AreaId = 0;
        return $"{a.Name} is now {mz.Name}: the excavators dig it, lane by lane";
    }

    public static Celestial? BodyOf(Area a) => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(a.Body, out Astronomical? x) ? x as Celestial : null;

    private static readonly Dictionary<int, (double at, double cov)> CovCache = new();
    private static readonly Dictionary<int, (double at, Estimate e)> EstCache = new();

    /// <summary>How much of a prospecting area is mapped (0..1); worked out at most once a second.</summary>
    public static double Coverage(Area a)
    {
        double w = Environment.TickCount64 / 1000.0;
        if (CovCache.TryGetValue(a.Id, out var c) && w - c.at < 1) return c.cov;
        double v = CoverageNow(a);
        CovCache[a.Id] = (w, v);
        return v;
    }

    private static double CoverageNow(Area a)
    {
        if (BodyOf(a) is not Celestial body) return 0;
        // a sample of ~4000 cells, spread evenly (a 1 x 1 km area has 250 000)
        int st = Stride(a);
        int n = 0, k = 0;
        for (int i = st / 2; i < a.Nx; i += st)
            for (int j = st / 2; j < a.Ny; j += st) { n++; if (KnownAt(a.ToCcf(a.CellLocal(i, j))) != null) k++; }
        return n == 0 ? 0 : (double)k / n;
    }

    /// <summary>A mine zone's estimate from the map (the known cells; the rest unknown): tonnes in the top MaxDigM, and of each product.</summary>
    public sealed class Estimate { public double Known, Tonnes, Left, Ice, Ilmenite, Iron, Anorthite, Rocks; }

    public static Estimate EstimateOf(Area a)
    {
        double w = Environment.TickCount64 / 1000.0;
        if (EstCache.TryGetValue(a.Id, out var c) && w - c.at < 1) return c.e;
        Estimate e = EstimateNow(a);
        EstCache[a.Id] = (w, e);
        return e;
    }

    /// <summary>The step between sampled cells for an area's estimates: about 4000 of them, whatever its size.</summary>
    private static int Stride(Area a) => Math.Max(1, (int)Math.Ceiling(Math.Sqrt(a.Nx * (double)a.Ny / 4000)));

    private static Estimate EstimateNow(Area a)
    {
        var e = new Estimate();
        int known = 0, sampled = 0;
        int st = Stride(a);
        double[] caps = Caps(a);
        for (int i = st / 2; i < a.Nx; i += st)
            for (int j = st / 2; j < a.Ny; j += st)
            {
                sampled++;
                double capM = Math.Max(1e-3, caps[j * a.Nx + i]);
                double cellT = CellM * CellM * capM * DensityKgM3 / 1000 * st * st;    // each sampled cell stands for st x st cells, down to its limit
                double left = Math.Max(0, capM - a.Mined[j * a.Nx + i]) / capM;
                Known? k = KnownAt(a.ToCcf(a.CellLocal(i, j)));
                if (k == null) continue;
                known++;
                double t = cellT * (1 - k.Rocks);
                e.Tonnes += t; e.Left += t * left;
                double iceShare = Math.Clamp((capM - k.IceTop) / capM, 0, 1);
                e.Ice += t * left * k.H2O / 100 * iceShare;
                e.Ilmenite += t * left * k.TiO2 / 0.526 / 100;
                e.Iron += t * left * k.FeMetal / 100;
                e.Anorthite += t * left * Math.Min(95, k.Al2O3 / 0.366) / 100;
                e.Rocks += cellT * k.Rocks;
            }
        e.Known = sampled == 0 ? 0 : (double)known / sampled;
        return e;
    }

    // ------------------------------------------------------------------ the processing plant (a base site: blueprint "plant")
    /// <summary>What the plant holds and does. Masses in kg; the raw feed's make-up as kg of each species.</summary>
    public sealed class Plant : Works
    {
        public Plant() : base(RefineryStations.All) { }
        public override (string name, double2 spot, double2 face)[] Panels => RefineryStations.Panels;
        public override bool Running => ScreenRate + ReactorRate + ElectroRate + CellRate > 0.1 || Furnace == 2;
        public override bool Staffed(Site s) => s.Complete;      // its crew once it is finished (while it is built, the builders keep its first stages going)
        public override double2 Post(int role) => role == 0 ? new double2(-1.4, 1.55) : new double2(2.2, 1.45);
        // smelting (user 11-12): the induction furnace (0 idle, 1 its charge asked for, 2 melting, 3 the pour asked for / pouring) and the cells' metal pools
        public int Furnace;
        public double MeltKg, MeltT, HeelKg;                         // kg in the crucible, hours melted, iron left in it from the last pour
        public double CellTiO2, CellAn, PoolAl, PoolTi, PoolSi, PoolCu, CellRate, FurnaceRate;
        /// <summary>FeO carried in TailingsKg; the silicate tailings in the cells' bath and their FeO; the cells' iron pool (11-14: iron from FeO).</summary>
        public double TailFeOKg, CellSilKg, CellSilFeO, PoolFe;
        public bool IronLogged;
        public int LastTap = -1;
        /// <summary>The cells' feed priority: 0 balanced, 1 iron (FeO) first, 2 aluminium/silicon (plagioclase, TiO2) first.</summary>
        public int CellMode;
        /// <summary>Balanced mode: the cells' share for the tailings' FeO, from the ground's composition (11-15).</summary>
        public double FeShare = 0.06;
        public double IngotsMade;
        /// <summary>Metal and oxygen made so far (kg, the cells' pools, the furnace's iron, the electrolysis): CatchUp's rates at high warp (11-18).</summary>
        public double CumFe, CumAl, CumSi, CumTi, CumO2, CumCu;
        public double MixKg, MixFeO, MixTiO2, MixAl, MixFe, MixH2O, MixRocks;
        public double RawKg;                                         // in the receiving hopper
        public bool Saturated;                                       // the hopper too full: the excavators stand by (MiningMachines.HopperFull)
        public double RawFeO, RawTiO2, RawAl2O3, RawFeMetal, RawH2O, RawRocks;
        public double CoarseKg, IlmeniteKg, IronKg, AnorthiteKg, TailingsKg, WaterKg, O2Kg, H2Kg, TiO2Kg;
        public double IceWaterKg;
        public bool SplitIce = false;                                // the ice's water: split for O2 + H2 (true) or bottled as water (false)
        public double TilesMade, BlocksMade, BagsMade, DeliveredKg;
        public double ScreenRate, ReactorRate, ElectroRate, SinterRate; // kg/h now (for the screens)
        public double SinterT;
        public int BaySite;                                           // its output bay (a Processed stockpile zone)
        public const double HopperCapKg = 40000;                     // 11-15: a receiving hopper a 20 t haul truck can tip into (was 3 t)
    }

    public static readonly Dictionary<int, Plant> Plants = new();

    public static Plant? PlantOf(Site s) => s.Bp.Id == "plant" ? (Plants.TryGetValue(s.Id, out Plant? p) ? p : Plants[s.Id] = new Plant { SiteId = s.Id }) : null;

    public static readonly Dictionary<int, Printer> Printers = new();
    /// <summary>DEBUG (to try the chain): every process 20 times faster. Off, the rates are the real ones (docs/MINING.md).</summary>
    public static bool FastProduction;
    public static double Speed => FastProduction ? 20 : 1;
    public static Printer? PrinterOf(Site s) => s.Bp.Id == "printer" ? (Printers.TryGetValue(s.Id, out Printer? p) ? p : Printers[s.Id] = new Printer { SiteId = s.Id }).On(s.Body) : null;
    /// <summary>The MRE refineries T2 (user 11-17, RefineryT2.cs).</summary>
    public static readonly Dictionary<int, RefineryT2> T2s = new();
    public static RefineryT2? T2Of(Site s) => s.Bp.Id == "refinery_t2" ? (T2s.TryGetValue(s.Id, out RefineryT2? p) ? p : T2s[s.Id] = new RefineryT2 { SiteId = s.Id }) : null;
    /// <summary>A machine with a crew (the refinery, the printer, the refinery T2), or null.</summary>
    public static Works? WorksOf(Site s) => s.Bp.Id == "plant" ? PlantOf(s) : s.Bp.Id == "printer" ? PrinterOf(s) : s.Bp.Id == "refinery_t2" ? T2Of(s) : s.Bp.Id == "lab_process" ? Labs.ProcOf(s) : s.Bp.Id == "farm" ? Farms.Of(s) : s.Bp.Id == "robot_factory" ? Factories.Of(s) : null;

    /// <summary>A machine's output rack, made for its kind.</summary>
    public static void MakeSlotsFor(Site s)
    {
        if (s.Bp.Id == "plant") MakePlantSlots(s);
        else if (s.Bp.Id == "printer") MakePrinterSlots(s);
        else if (s.Bp.Id == "refinery_t2") { s.Slots.Clear(); foreach (double2 r in RefineryT2Layout.RackAt) s.Slots.Add(new Slot { At = new double3(r.X, r.Y, 0) }); }
        else if (s.Bp.Id == "fuel_plant") { s.Slots.Clear(); for (int k = 0; k < 8; k++) s.Slots.Add(new Slot { At = new double3(NukeLayout.FpYard.X + (k % 4) * 1.1, NukeLayout.FpYard.Y + (k / 4) * 1.1, 0) }); }
        else if (s.Bp.Id == "warehouse") Warehouse.MakeSlots(s);
        else if (s.Bp.Id == "fridge") { s.Slots.Clear(); Fridges.Shelf(s); }
        else if (s.Bp.Id is "drill_t1" or "drill_t2") { s.Slots.Clear(); double2 b = s.Bp.Id == "drill_t2" ? DrillLayout.T2Slot : DrillLayout.T1Slot; s.Slots.Add(new Slot { At = new double3(b.X, b.Y, 0) }); }
        else if (s.Bp.Id == "splitter") { s.Slots.Clear(); foreach (double2 b in DrillLayout.SpSlot) s.Slots.Add(new Slot { At = new double3(b.X, b.Y, 0) }); }
        else if (s.Bp.Id == "nuke_t4") { s.Slots.Clear(); s.Slots.Add(new Slot { At = new double3(NukeLayout.FuelPort.X, NukeLayout.FuelPort.Y, 0) }); }
    }

    /// <summary>More sinter feedstock wanted (fewer than FeedKeep crates in hand).</summary>
    public static bool FeedWanted() => FeedInHand() < FeedWant;
    /// <summary>12-23 (user: "una opción en la refinería como balanced, iron first y feedstock"): with a refinery on FEEDSTOCK first, a stock of 48 crates
    /// instead of 8; its fines go to the filler before the cells' bath, and the plagioclase the cells cannot take is bagged too, not dumped.</summary>
    public const int FeedFirst = 3, FeedKeepFirst = 48;
    /// <summary>12-23 (user: "una opción ... que si necesitamos ese material justo podamos construirlo a cantidades industriales"): PLAGIOCLASE first: 48 crates
    /// of it in stock instead of ConcStock, crated before the cells' bath takes any.</summary>
    public const int PlagFirst = 4, PlagKeepFirst = 48;
    public static int ConcWant => Plants.Values.Any(x => x.CellMode == PlagFirst) ? PlagKeepFirst : ConcStock;
    public static bool PlagWanted(Plant p) => p.CellMode == PlagFirst && CountItem(Item.AnorthiteCrate) < PlagKeepFirst;
    public static int FeedWant => Plants.Values.Any(x => x.CellMode == FeedFirst) ? FeedKeepFirst : FeedKeep;

    /// <summary>Placed (BaseUi): its output rack.</summary>
    public static void OnPrinterPlaced(Site s) { MakePrinterSlots(s); Log.Info($"Mining: {s.Name} placed, its output rack of {s.Slots.Count} places"); }
    public static void MakePrinterSlots(Site s)
    {
        s.Slots.Clear();
        foreach (double2 r in PrinterLayout.RackAt) s.Slots.Add(new Slot { At = new double3(r.X, r.Y, 0) });
    }

    public static bool StageBuilt(Site s, string name) { int i = s.StageIndex(st => st.Name == name); return i >= 0 && s.Stage > i; }

    /// <summary>Placed (BaseUi): its output rack, four places on its pad's +Y edge where the products are set down for the Optimus to carry away to
    /// the stockpiles (user 11-11: "los Optimus tienen que coger los minerales ya hechos y dejarlos en la zona de minerales hechos").</summary>
    public static void OnPlantPlaced(Site s)
    {
        MakePlantSlots(s);
        Log.Info($"Mining: {s.Name} placed, its output rack of {s.Slots.Count} places");
    }

    public static readonly double2[] RackAt = { new(-5.2, 4.4), new(-4.0, 4.4), new(-2.8, 4.4), new(-1.6, 4.4), new(3.4, 4.4), new(4.6, 4.4), new(5.8, 4.4), new(7.0, 4.4) };

    public static void MakePlantSlots(Site s)
    {
        s.Slots.Clear();
        foreach (double2 r in RackAt) s.Slots.Add(new Slot { At = new double3(r.X, r.Y, 0) });
    }

    /// <summary>Where an excavator stops to empty its drums into the hopper, and the way it faces (CCF).</summary>
    public static (double3 at, double3 face) DumpPoint(Site s) => (s.ToCcf(new double3(PlantLayout.Hopper.X - 1.50, PlantLayout.Hopper.Y, 0)), s.Right);
    public static double3 ChargePoint(Site s) => s.ToCcf(new double3(PlantLayout.Charge.X, PlantLayout.Charge.Y, 0));

    /// <summary>An excavator empties into the hopper: false if it is full.</summary>
    public static bool Deliver(Site s, double kg, double feo, double tio2, double al2o3, double fe, double h2o, double rocks)
    {
        Plant p = PlantOf(s)!;
        if (p.RawKg + kg > Plant.HopperCapKg) return false;
        p.RawKg += kg; p.RawFeO += feo; p.RawTiO2 += tio2; p.RawAl2O3 += al2o3; p.RawFeMetal += fe; p.RawH2O += h2o; p.RawRocks += rocks;
        p.DeliveredKg += kg;
        // what its ground is made of, on average (the high-warp model's feed: PlantSteady)
        p.MixKg += kg; p.MixFeO += feo; p.MixTiO2 += tio2; p.MixAl += al2o3; p.MixFe += fe; p.MixH2O += h2o; p.MixRocks += rocks;
        CatchUp.Dug(s.Id, kg);
        return true;
    }

    /// <summary>The T1 plant's steady output (kg/h) from its own process model (11-18: at high warp CatchUp measured the lumpy taps over too short
    /// a real time - 492 Si bars, no Fe/Ti/Al - and nothing at all before it had seen an hour): the regolith its excavators can bring (~300 kg/h
    /// each, the screen's rate at most) through the screen and separators, the hydrogen reactor, the electrolyser and the cells (its own and its
    /// banks', the TiO2 at least a quarter of them), at the power and crew it has. Composition: the average of what its excavators brought (the
    /// colony's ground at Malapert if nothing yet).</summary>
    public static (double regolith, double o2, double fe, double al, double si, double ti, double water, double tail, double conc, double cu) PlantSteady(Site s, Plant p)
    {
        if (!s.Complete || !StageBuilt(s, "Beneficiation")) return default;
        // its drum excavators: the ones on its body within 2 km (their PlantId is the charging pad's while they charge)
        int diggers = MiningMachines.All.Count(m => m.Kind == "excavator" && m.Body == s.Body && (m.Pos - s.Origin).Length() < 2000);
        double feed = Math.Min(ScreenKgH, diggers * 300.0 + Drills.FeedKgH(s)) * p.Supply * p.CrewFactor;
        if (feed <= 0) return default;
        double k = p.MixKg > 500 ? 1 / p.MixKg : 0;
        double fFeO = k > 0 ? p.MixFeO * k : 0.062, fTi = k > 0 ? p.MixTiO2 * k : 0.015, fAl = k > 0 ? p.MixAl * k : 0.268, fFe = k > 0 ? p.MixFe * k : 0.0045,
               fW = k > 0 ? p.MixH2O * k : 0, fR = k > 0 ? p.MixRocks * k : 0.05;
        double coarse = fR + 0.08 * (1 - fR), share = 1 - coarse;
        double ilm = feed * fTi * share / 0.526 * 0.85, iron = feed * fFe * share * 0.95, an = feed * fAl * share / 0.366 * 0.80, ice = feed * fW * 0.95;
        double red = StageBuilt(s, "Reduction") ? Math.Min(ilm, ReactorKgH) : 0;
        double feR = red * 0.85 * 55.85 / 151.7, tio2 = red * 0.85 * 79.87 / 151.7 + red * 0.15, water = red * 0.85 * 18.02 / 151.7;
        double o2 = StageBuilt(s, "Reduction") ? Math.Min(water + (p.SplitIce ? ice : 0), ElectroKgH) * 16.0 / 18.02 : 0;
        double fe = 0, al = 0, si = 0, ti = 0, spare = an;
        if (StageBuilt(s, "Smelting"))
        {
            fe = (feR + iron) * 0.97;
            var (_, _, bankKgH) = BanksOf(s);
            double cap = CellKgH * p.Supply + bankKgH;
            double t = Math.Min(tio2, cap * (an > 0.01 ? TiShare(tio2 / (tio2 + an)) : 1));
            double a = Math.Min(PlagWanted(p) ? an * 0.25 : an, cap - t);
            spare = an - a;
            ti = t * 47.87 / 79.87; o2 += t * 32.0 / 79.87;
            al = a * 0.194; si = a * 0.202; o2 += a * 0.40;
        }
        // the ice's water, when it is not split for its oxygen (it goes to the water port, or into bottles)
        double wat = !p.SplitIce ? ice : 0;
        // the sieved fines nothing took: the sinter feedstock (12-23, only once its filler is built)
        double tail = StageBuilt(s, "Smelting") ? Math.Max(0, feed * share - ilm - iron - an - feed * fW * share * 0.95) + (p.CellMode == FeedFirst ? spare : 0) : 0;
        double cu = MarsRecipes.Here(s) && StageBuilt(s, "Smelting") ? feed * (k > 0 ? fFeO : 0.17) * share * MarsRecipes.CuPerFeO * 0.85 : 0;
        return (feed, o2, fe, al, si, ti, wat, tail, Math.Max(spare, an * 0.1), cu);
    }

    // power (W at full rate) of each part, and its rate (kg/h of feed)
    // game balance (user 11-18: "más friendly ... que gasten bastante menos y que pueda procesar todos los materiales a la vez"): a bigger screen,
    // reactor, electrolyser and cells than the first pilot numbers, each at a better (optimistic, not impossible) energy per kg
    private const double ScreenW = 3000;
    private static double ScreenKgH => 600 * Research.M(Stat.T1Plant);            // feeder, conveyor, screen, separators (and the heated feeder for ice: 0.8 kWh/kg of water)
    private const double ReactorW = 8000;
    private static double ReactorKgH => 40 * Research.M(Stat.T1Plant);           // ilmenite through the fluidised bed at ~1000 C
    private const double ElectroKgH = 6, ElectroW = 28000;           // ~4.7 kWh a kg of water (the theoretical floor ~4.4; PEM stacks today ~5.5)          // water through the PEM stacks (~5.6 kWh/kg of water)
    private const double FurnaceW = 15000, FurnaceKWhKg = 0.55;     // the induction furnace: ~0.55 kWh a kg to melt iron (1540 C) with its losses
    private const double CellW = 48000;                               // ~4 kWh a kg of oxide (optimistic: the bath's own heat recovered)
    private static double CellKgH => 12.0 * Research.M(Stat.T1Plant);               // molten salt electrolysis (CaCl2 bath ~900 C): ~6 kWh a kg of oxide
    private const double BankCellKgH = 15.0, BankCellW = 60000;      // ~4 kWh a kg, as the plant's cell      // a cell bank's industrial cell (user 11-13), the same ~6 kWh a kg

    /// <summary>The refinery a cell bank works for: the nearest on its body within BaseCatalog.BankReach.</summary>
    public static Site? BankPlant(Site bank) => BaseWorld.Sites.Where(x => x.Bp.Id == "plant" && x.Body == bank.Body && (x.Origin - bank.Origin).Length() < BaseCatalog.BankReach)
        .OrderBy(x => (x.Origin - bank.Origin).Length()).FirstOrDefault();

    /// <summary>A bank's cells that are up (each works as soon as its shell is welded).</summary>
    public static int BankCellsUp(Site bank)
    {
        int ci = bank.StageIndex(st => st.Name == "Cells");
        if (ci < 0 || bank.Stage < ci) return 0;
        if (bank.Stage > ci) return BaseCatalog.BankCells;
        int n = 0;
        for (int i = 0; i < bank.Bp.Stages[ci].Elements.Count; i++) if (bank.Bp.Stages[ci].Elements[i].Name == "cell" && bank.Elements[ci][i].Done) n++;
        return n;
    }

    /// <summary>The banks of a refinery: their cells up, and the kg/h they give at the power they get now.</summary>
    public static (int banks, int cells, double kgH) BanksOf(Site plant)
    {
        int banks = 0, cells = 0; double kgH = 0;
        foreach (Site b in BaseWorld.Sites)
        {
            if (b.Bp.Id != "cells" || BankPlant(b) != plant) continue;
            int up = BankCellsUp(b);
            if (up == 0) continue;
            banks++; cells += up;
            kgH += up * BankCellKgH * SupplyOf(b);
        }
        return (banks, cells, kgH);
    }
    /// <summary>The TiO2's share of the cells (11-20, user: "sale tan poco aluminio"): a quarter at least while the colony has few titanium ingots,
    /// a tenth at most once it has some - the rest for the plagioclase (aluminium and silicon), which nearly everything is made of.</summary>
    public const int TiLowIngots = 20;
    public static double TiShare(double ratio) => BaseWorld.CountItem(Item.IngotTi) < TiLowIngots ? Math.Max(0.25, ratio) : Math.Min(0.10, ratio);
    public const double FeIngotKg = 20, AlIngotKg = 15, TiIngotKg = 10, SiIngotKg = 8, CrateKg = 40;
    public const double CellSilKeep = 120;                           // kg of silicate tailings kept in the cells' bath for their FeO (11-14)
    public const int ConcStock = 4;                                // plagioclase crates kept in the stockpiles for the labs, before the cells' feeder
    public const int FeedKeep = 8, ConcKeep = 12;                  // concentrate crates (plagioclase, TiO2) kept in hand: the cells' reserve                                   // feedstock crates kept in hand (stockpiles, racks, printers): the rest of the tailings is dumped
    public const double ChargeW = 3000;
    public const double O2PerBottle = 10, H2PerBottle = 1, WaterPerBottle = 40;                              // a machine on the charging pad

    /// <summary>What the plant wants from the grid now (W): what it will run, as built (BasePower).</summary>
    /// <summary>What a charging pad (or the plant's) gets from its network now (0..1).</summary>
    public static readonly Dictionary<int, double> SiteSupply = new();

    public static double SupplyOf(Site s) => SiteSupply.TryGetValue(s.Id, out double v) ? v : 0;

    public static double DemandW(Site s)
    {
        if (CrateLink.Is(s)) return CrateLink.DemandW(s);
        if (s.Bp.Id == "lamp") return s.Complete ? 360 : 0;
        if (s.Bp.Id is "nuke_t4" or "fuel_plant") return Nuclear.DemandW(s);
        if (Labs.IsLab(s)) return Labs.DemandW(s);
        if (T2Of(s) is RefineryT2 t2) return t2.Demand(s);
        if (s.Bp.Id == "tank_sphere") return BaseFluids.TankDemandW(s);
        if (Farms.Of(s) is Farm fm) return s.Complete ? fm.Demand() : 0;
        if (s.Bp.Id == "fridge") return s.Complete ? Fridge.PowerW : 0;
        if (Factories.Of(s) is RobotFactory rf) return rf.Demand(s);
        if (RobotChargers.Is(s)) return RobotChargers.DemandW(s);
        if (s.Bp.Id is "drill_t1" or "drill_t2" or "splitter") return Drills.DemandW(s);
        if (MarsBase.MarsWorks.Is(s)) return MarsBase.MarsWorks.DemandW(s);
        if (s.Bp.Id == "charger") return MiningMachines.All.Count(m => m.Charging && m.PlantId == s.Id) * ChargeW;
        if (s.Bp.Id == "cells") return BankPlant(s) is Site ps && PlantOf(ps) is Plant pp && ps.Complete && pp.Present > 0 && pp.CellTiO2 + pp.CellAn + pp.CellSilFeO > 0.05 ? BankCellsUp(s) * BankCellW : 0;
        if (PrinterOf(s) is Printer pr) { pr.DemandW = pr.Phase == 2 && pr.Current is Recipe rc ? rc.PowerW : pr.Phase <= 1 && pr.Held[Printer.Crucible].Count > 0 ? 1500 : 200; return pr.DemandW; }   // printing; the crucible holding its metal molten; standby
        if (PlantOf(s) is not Plant p) return 0;
        double w = 0;
        if (StageBuilt(s, "Beneficiation") && p.RawKg > 1) w += ScreenW;
        if (StageBuilt(s, "Reduction") && p.IlmeniteKg > 0.5) w += ReactorW;
        if (StageBuilt(s, "Reduction") && (p.WaterKg > 0.05 || p.SplitIce && p.IceWaterKg > 0.05)) w += ElectroW;
        if (StageBuilt(s, "Smelting") && p.Furnace == 2) w += FurnaceW;
        if (StageBuilt(s, "Smelting") && p.CellTiO2 + p.CellAn + p.CellSilFeO > 0.05) w += CellW;
        w += MiningMachines.All.Count(m => m.Charging && m.PlantId == s.Id) * ChargeW;
        w += MiningMachines.BweLoadW(s);
        if (BaseFluids.PortConnected(s, 0) && p.ElectroRate > 0.01) w += 1000;            // its small liquefier when the LOX outlet is piped (11-17)
        p.DemandW = w;
        return w;
    }

    /// <summary>The flexible part of a consumer (spare power only): the refinery T2's cells (its Demand works it out with the rest).</summary>
    public static double FlexDemandW(Site s) => T2Of(s) is RefineryT2 t2 ? t2.FlexWant : 0;

    public static void SetFlexSupply(Site s, double ratio) { if (T2Of(s) is RefineryT2 t2) t2.FlexSupply = Math.Clamp(ratio, 0, 1); }

    public static void SetSupply(Site s, double ratio)
    {
        if (T2Of(s) is RefineryT2 t2) t2.AuxSupply = t2.Supply = Math.Clamp(ratio, 0, 1);
        if (s.Bp.Id is "nuke_t4" or "fuel_plant") Nuclear.SetSupply(s, Math.Clamp(ratio, 0, 1));
        if (Labs.IsLab(s)) Labs.SetSupply(s, Math.Clamp(ratio, 0, 1));
        SiteSupply[s.Id] = Math.Clamp(ratio, 0, 1);
        if (Farms.Of(s) is Farm fm) fm.Supply = Math.Clamp(ratio, 0, 1);
        if (Factories.Of(s) is RobotFactory rf) rf.Supply = Math.Clamp(ratio, 0, 1);
        if (PlantOf(s) is Plant p) p.Supply = Math.Clamp(ratio, 0, 1);
        // off the grid it still prints cable reels, slowly, on its own backup battery: else without a reel it could never be cabled (12-23)
        if (PrinterOf(s) is Printer pr) pr.Supply = Math.Clamp(ratio < 0.05 && pr.Order == Item.Cable ? 0.4 : ratio, 0, 1);
    }

    /// <summary>The plant's processes for dt seconds (any warp: rates only), as far as it is built and powered.</summary>
    private static void StepPlant(Site s, Plant p, double dt)
    {
        if (dt <= 0) return;
        double now = KsaBridge.Now;
        double hp = dt / 3600 * p.Supply * Speed;                    // hours at the power given (the furnace: its operators only start and pour)
        double h = hp * (s.Complete ? p.CrewFactor : 1);             // and the steady processes run as fast as the crew keeps them (user 11-12)
        var why = new List<string>();
        if (p.Supply < 0.99) why.Add($"power {p.Supply * 100:0} %");
        if (s.Complete && p.Present == 0) why.Add("NO CREW: stopped (two Optimus run it)");
        else if (s.Complete && p.Present == 1) why.Add("one operator: half speed");
        // 1. the screen and the separators: stones out, ice boiled off in the heated feeder, then the magnetic and electrostatic cuts
        p.ScreenRate = 0;
        if (StageBuilt(s, "Beneficiation") && p.RawKg > 0.01)
        {
            double take = Math.Min(p.RawKg, ScreenKgH * h);
            double f = take / p.RawKg;
            double feo = p.RawFeO * f, tio2 = p.RawTiO2 * f, al = p.RawAl2O3 * f, fe = p.RawFeMetal * f, w = p.RawH2O * f, rocks = p.RawRocks * f;
            p.RawKg -= take; p.RawFeO -= feo; p.RawTiO2 -= tio2; p.RawAl2O3 -= al; p.RawFeMetal -= fe; p.RawH2O -= w; p.RawRocks -= rocks;
            double coarse = Math.Min(take, rocks + 0.08 * (take - rocks));                 // stones and the > 1 mm fraction
            double fines = take - coarse;
            double share = take > 0 ? fines / take : 0;
            p.CoarseKg += coarse;
            p.IceWaterKg += w * 0.95;                                                   // sublimated and caught on the cold trap
            double ilm = tio2 * share / 0.526 * 0.85;                                    // magnetic cut: ilmenite 85 % recovered (game balance; 70 % before)
            double iron = fe * share * 0.95;                                             // and the native iron grains
            double an = Math.Min(fines * 0.95, al * share / 0.366 * 0.80);               // electrostatic cut: plagioclase 80 % (game balance; 60 % before)
            p.IlmeniteKg += ilm; p.IronKg += iron; p.CumFe += 0.97 * (iron); p.AnorthiteKg += an;
            double cu = MarsRecipes.Here(s) && StageBuilt(s, "Smelting") ? feo * share * MarsRecipes.CuPerFeO * 0.85 : 0;      // Mars: its copper sulphides, won in the cells (434)
            p.PoolCu += cu; p.CumCu += cu;
            p.TailingsKg += Math.Max(0, fines - ilm - iron - an - cu - w * share * 0.95);
            p.TailFeOKg += Math.Max(0, feo * share - ilm * 71.85 / 151.7);              // the pyroxene/olivine/glass FeO stays in the tailings
            p.ScreenRate = take / Math.Max(1e-9, dt / 3600);
        }
        else if (p.RawKg > 0.01 && !StageBuilt(s, "Beneficiation")) why.Add("hopper filling: the screen and separators are not built");
        // 2. hydrogen reduction: FeTiO3 + H2 -> Fe + TiO2 + H2O (85 % conversion)
        p.ReactorRate = 0;
        if (StageBuilt(s, "Reduction") && p.IlmeniteKg > 0.01)
        {
            double k = Math.Min(p.IlmeniteKg, ReactorKgH * h);
            p.IlmeniteKg -= k;
            double conv = 0.85;
            p.IronKg += k * conv * 55.85 / 151.7; p.CumFe += 0.97 * (k * conv * 55.85 / 151.7);
            p.TiO2Kg += k * conv * 79.87 / 151.7 + k * (1 - conv);
            p.WaterKg += k * conv * 18.02 / 151.7;
            p.ReactorRate = k / Math.Max(1e-9, dt / 3600);
        }
        // 3. electrolysis: 2 H2O -> 2 H2 + O2 (the reactor's hydrogen goes back to it; the ice's is kept: propellant)
        p.ElectroRate = 0;
        if (StageBuilt(s, "Reduction") && (p.WaterKg > 0.001 || p.SplitIce && p.IceWaterKg > 0.001))
        {
            // the reactor's water first (its hydrogen back to the reactor); then the ice's, if it is to be split (its hydrogen kept: propellant)
            double cap = ElectroKgH * h;
            double w = Math.Min(p.WaterKg, cap);
            p.WaterKg -= w;
            double wi = p.SplitIce ? Math.Min(p.IceWaterKg, cap - w) : 0;
            p.IceWaterKg -= wi;
            p.O2Kg += (w + wi) * 16.0 / 18.02; p.CumO2 += ((w + wi) * 16.0 / 18.02);
            p.H2Kg += wi * 2.016 / 18.02;
            p.ElectroRate = (w + wi) / Math.Max(1e-9, dt / 3600);
        }
        bool smelt = StageBuilt(s, "Smelting");
        // 4. the induction furnace (user 11-12): its operator tips the iron crates on its charging table into the crucible, it melts them, he pours the
        // melt into the moulds (20 kg ingots; the rest stays in the crucible as its heel for the next melt)
        const int ct = RefineryStations.ChargeTable, fm = RefineryStations.FurnaceMoulds, cm = RefineryStations.CellMoulds, cf = RefineryStations.CellFeeder;
        p.FurnaceRate = 0;
        if (smelt)
        {
            if (p.Furnace == 0 && p.Held[ct].Count > 0)
            {
                p.Ask("charge", "charging the furnace", RefineryStations.ChargeSpot, RefineryStations.ChargeFace, Work.Place, 8);
                p.Furnace = 1;
            }
            if (p.Furnace == 1 && p.Finished("charge"))
            {
                p.MeltKg += p.Held[ct].Count * CrateKg * 0.97;              // the slag skimmed off
                p.Held[ct].Clear(); p.HeldAt[ct].Clear();
                p.MeltT = 0;
                p.Furnace = 2;
                Log.Info($"Mining: {s.Name}'s furnace charged, {p.MeltKg:0} kg melting");
            }
            if (p.Furnace == 2)
            {
                double need = (p.MeltKg + p.HeelKg) * FurnaceKWhKg / (FurnaceW / 1000);
                p.MeltT += hp;
                p.FurnaceRate = need > 0 ? p.MeltT / need : 1;
                int n = (int)Math.Floor((p.MeltKg + p.HeelKg) / FeIngotKg);
                if (p.MeltT >= need)
                {
                    if (n > 0 && p.Room(fm) >= Math.Min(n, p.St[fm].Cap)) { p.Ask("pour", "pouring the melt into the moulds", RefineryStations.FurnaceConsoleSpot, RefineryStations.FurnaceConsole, Work.Test, 14); p.Furnace = 3; }
                    else if (n == 0) { p.HeelKg += p.MeltKg; p.MeltKg = 0; p.Furnace = 0; }
                    else why.Add("furnace: molten, the moulds full (ingots waiting for an operator)");
                }
            }
            if (p.Furnace == 3 && p.Finished("pour"))
            {
                double kg = p.MeltKg + p.HeelKg;
                int n = Math.Min((int)Math.Floor(kg / FeIngotKg), p.St[fm].Cap - p.Held[fm].Count);
                for (int i = 0; i < n; i++) p.Lay(fm, Item.IngotFe, now);
                p.HeelKg = kg - n * FeIngotKg; p.MeltKg = 0;
                p.IngotsMade += n;
                p.Furnace = 0;
                Log.Info($"Mining: {s.Name} poured {n} iron ingot(s), {p.HeelKg:0} kg left in the crucible");
            }
            // 5. the molten salt cells (FFC / molten regolith electrolysis): the crates on their feeder emptied into the bath one at a time, the oxides
            // reduced at the cathode (titanium; aluminium and silicon), oxygen off the anode; a metal pool enough for an ingot: its operator taps it
            // the refinery's own cell and its banks' (user 11-13), fed from its feeder: the bath kept at two hours of what they all take
            var (banks, bankCells, bankKgH) = BanksOf(s);
            double crew = s.Complete ? p.CrewFactor : 1;
            double cellCap = CellKgH * h + bankKgH * dt / 3600 * Speed * crew;
            // the plant's own plagioclase and TiO2 straight into the bath by the feed auger (11-18: the cells were starved waiting for crates carried
            // one by one - now everything is processed at once); crates still go in when they are brought
            double bath = Math.Max(8, (CellKgH + bankCells * BankCellKgH) * 2);
            // shared (11-18: the plagioclase always filled the bath first - ~300 kg/h of it against an 8 kg/h cell - and the TiO2 never got in: no
            // titanium): the TiO2 at least a quarter of the room when there is some, the plagioclase the rest
            double room = bath - p.CellTiO2 - p.CellAn;
            if (room > 0.01 && p.TiO2Kg > 0.01)
            {
                double share = TiShare(p.TiO2Kg / Math.Max(1e-9, p.TiO2Kg + p.AnorthiteKg));
                double k = Math.Min(p.TiO2Kg, room * (p.AnorthiteKg > 0.01 ? share : 1));
                p.TiO2Kg -= k; p.CellTiO2 += k; room -= k;
            }
            double anFree = p.AnorthiteKg - (PlagWanted(p) ? CrateKg : 0);                 // a crate's worth left for its filler
            if (room > 0.01 && anFree > 0.01) { double k = Math.Min(anFree, room); p.AnorthiteKg -= k; p.CellAn += k; }
            if (p.CellTiO2 + p.CellAn < bath && p.Held[cf].Count > 0)
            {
                Item c = p.Held[cf][0];
                p.TakeAt(cf, 0);
                if (c == Item.TiO2Crate) p.CellTiO2 += CrateKg; else p.CellAn += CrateKg;
            }
            p.CellRate = 0;
            // the tailings' FeO (11-14): the silicate fed straight from the tailings auger; FeO is the first oxide molten-oxide / molten-salt
            // electrolysis reduces (lowest decomposition voltage) and takes half the charge a kg of Al2O3/SiO2 does (2 e- per 71.85 g), so a kg of
            // FeO costs half a kg of the cell's capacity. Shared with the TiO2/plagioclase: half each when both wait, all of it when one does.
            bool oxides = p.CellTiO2 + p.CellAn > 0.001, feoIn = p.CellSilFeO > 0.01;
            if (feoIn && !(p.CellMode == 2 && oxides))
            {
                // the operator's choice (11-14: ~300 Fe and no Al): 0 balanced (half each when both wait), 1 iron first, 2 aluminium/silicon first
                // balanced (11-15): the capacity split as the ground's own oxides are - the FeO's cost (half a kg a kg) against the plagioclase the
                // separator makes of its Al2O3 - from what is in the hopper (Malapert ~6 % to the FeO, a mare ~1/3); what the oxides leave goes to
                // the FeO after them (below). Before: half each, and the fast FeO made ~7 Fe for each Al (user: 1077 Fe, 148 Al, 33 Si)
                if (p.RawKg > 50) { double fc = 0.5 * p.RawFeO, ac = p.RawAl2O3 / 0.366 * 0.6; if (fc + ac > 0) p.FeShare = fc / (fc + ac); }
                double capFe = !oxides ? cellCap : p.CellMode == 1 ? cellCap : p.CellMode == 2 ? 0 : cellCap * p.FeShare;
                double feo = Math.Min(p.CellSilFeO, capFe * 2);
                double silOut = p.CellSilFeO > 0 ? feo / p.CellSilFeO * p.CellSilKg : 0;
                p.CellSilFeO -= feo;
                p.CellSilKg = Math.Max(0, p.CellSilKg - silOut);
                p.PoolFe += feo * 55.85 / 71.85; p.CumFe += (feo * 55.85 / 71.85);
                p.O2Kg += feo * 16.0 / 71.85; p.CumO2 += (feo * 16.0 / 71.85);
                p.CoarseKg += Math.Max(0, silOut - feo);                                  // the iron-free silicate melt tapped off as slag
                cellCap -= feo / 2;
                p.CellRate += feo / 2 / Math.Max(1e-9, dt / 3600);
            }
            if (oxides)
            {
                double k = Math.Min(p.CellTiO2 + p.CellAn, cellCap);
                double ft = p.CellTiO2 / (p.CellTiO2 + p.CellAn);
                double t2 = k * ft, an = k - t2;
                p.CellTiO2 -= t2; p.CellAn -= an;
                p.PoolTi += t2 * 47.87 / 79.87; p.CumTi += (t2 * 47.87 / 79.87); p.O2Kg += t2 * 32.0 / 79.87; p.CumO2 += (t2 * 32.0 / 79.87);
                p.PoolAl += an * 0.194; p.CumAl += (an * 0.194); p.PoolSi += an * 0.202; p.CumSi += (an * 0.202); p.O2Kg += an * 0.40; p.CumO2 += (an * 0.40); p.CoarseKg += an * 0.204;   // CaO slag to the pile
                p.CellRate += k / Math.Max(1e-9, dt / 3600);
                cellCap -= k;
            }
            // what the oxides left goes to the FeO (aluminium/silicon first, and balanced)
            if (p.CellMode != 1 && oxides && p.CellSilFeO > 0.01 && cellCap > 1e-9)
            {
                double feo = Math.Min(p.CellSilFeO, cellCap * 2);
                double silOut = feo / p.CellSilFeO * p.CellSilKg;
                p.CellSilFeO -= feo;
                p.CellSilKg = Math.Max(0, p.CellSilKg - silOut);
                p.PoolFe += feo * 55.85 / 71.85; p.CumFe += (feo * 55.85 / 71.85);
                p.O2Kg += feo * 16.0 / 71.85; p.CumO2 += (feo * 16.0 / 71.85);
                p.CoarseKg += Math.Max(0, silOut - feo);
                p.CellRate += feo / 2 / Math.Max(1e-9, dt / 3600);
            }
            (Item it, double kg, double pool)[] pools = { (Item.IngotFe, FeIngotKg, p.PoolFe), (Item.IngotAl, AlIngotKg, p.PoolAl), (Item.IngotTi, TiIngotKg, p.PoolTi), (Item.IngotSi, SiIngotKg, p.PoolSi), (Item.IngotCu, MarsRecipes.CuIngotKg, p.PoolCu) };
            // tapped in turn (11-14: the iron pool, fed by the tailings' FeO, always had the most and the Al/Si waited): the next metal after the last one tapped
            (Item it, double kg, double pool) NextReady() { for (int k = 1; k <= pools.Length; k++) { var c = pools[(p.LastTap + k) % pools.Length]; if (c.pool >= c.kg) return c; } return default; }
            var ready = NextReady();
            if (ready.it != Item.None && p.Room(cm) > 0) p.Ask("tap", "tapping the cell into a mould", RefineryStations.CellConsoleSpot, RefineryStations.CellConsole, Work.Test, 10);
            else if (ready.it != Item.None) why.Add("cells: a metal pool ready, the moulds full");
            if (banks > 0) why.Add($"cells {CellKgH * p.Supply + bankKgH:0.#} of {CellKgH + bankCells * BankCellKgH:0} kg/h ({1 + bankCells} cells, {banks} bank{(banks > 1 ? "s" : "")}){(bankKgH < bankCells * BankCellKgH * 0.99 ? " - banks short of spare power" : "")}");
            if (p.Finished("tap"))
            {
                var r2 = NextReady();
                if (r2.it != Item.None && p.Lay(cm, r2.it, now))
                {
                    if (r2.it == Item.IngotFe) p.PoolFe -= FeIngotKg; else if (r2.it == Item.IngotAl) p.PoolAl -= AlIngotKg; else if (r2.it == Item.IngotTi) p.PoolTi -= TiIngotKg; else if (r2.it == Item.IngotCu) p.PoolCu -= MarsRecipes.CuIngotKg; else p.PoolSi -= SiIngotKg;
                    p.IngotsMade++;
                    p.LastTap = Array.FindIndex(pools, x => x.it == r2.it);
                    Log.Info($"Mining: {s.Name} tapped a {BaseCatalog.Of(r2.it).Name}");
                }
            }
        }
        // 6. the tailings: sieved fines bagged as sinter feedstock (as many as are wanted), the rest dumped on the reject pile
        double TakeTail(double kg)
        {
            kg = Math.Min(kg, p.TailingsKg);
            double fe = p.TailingsKg > 0 ? p.TailFeOKg * kg / p.TailingsKg : 0;
            p.TailingsKg -= kg; p.TailFeOKg = Math.Max(0, p.TailFeOKg - fe);
            return fe;
        }
        if (smelt && p.TailingsKg >= CrateKg && FeedWanted() && Lay(p, Item.FeedCrate)) { TakeTail(CrateKg); p.BagsMade++; }
        // the rest to the cells' bath (its iron), kept at CellSilKeep kg; only past that to the reject pile
        // (12-23: with regolith coming slowly the bath took every kilo before a crate's 40 were together - no feedstock, the printer stood for hours:
        // while few crates are in hand, enough for the recipe that takes most, a crate's worth is left for the filler)
        double forCells = p.TailingsKg - (FeedInHand() < 4 || p.CellMode == FeedFirst && FeedWanted() ? CrateKg : 0);
        if (smelt && forCells > 1 && p.CellSilKg < CellSilKeep)
        {
            double kg = Math.Min(forCells, CellSilKeep - p.CellSilKg);
            bool first = !p.IronLogged;
            p.IronLogged = true;
            double feIn = TakeTail(kg);
            p.CellSilFeO += feIn;
            p.CellSilKg += kg;
            if (first) Log.Info($"Mining: {s.Name}: tailings into the cells' bath for their iron ({kg:0} kg, {feIn:0.0} kg FeO; iron pool {p.PoolFe:0.0} / {FeIngotKg:0} kg)");
        }
        if (p.TailingsKg > 200) { p.CoarseKg += p.TailingsKg - 200; TakeTail(p.TailingsKg - 200); }
        // the concentrates, in 40 kg crates at their stations (the operators take them on to the furnace and the cells)
        if (p.IronKg >= CrateKg && Lay(p, Item.IronCrate)) p.IronKg -= CrateKg;
        // the concentrates crated only while few are in hand (11-18: the plagioclase the cells cannot take - most of it - filled every stockpile with
        // crates and left no room for the ingots); past that the surplus goes back to the tailings (dumped)
        if (p.TiO2Kg >= CrateKg) { if (CountItem(Item.TiO2Crate) < ConcKeep && Lay(p, Item.TiO2Crate)) p.TiO2Kg -= CrateKg; else if (p.TiO2Kg > 4 * CrateKg) { p.TailingsKg += p.TiO2Kg - 4 * CrateKg; p.TiO2Kg = 4 * CrateKg; } }
        if (p.AnorthiteKg >= CrateKg) { if (CountItem(Item.AnorthiteCrate) < Math.Max(ConcKeep, ConcWant) && Lay(p, Item.AnorthiteCrate)) p.AnorthiteKg -= CrateKg; else if (p.AnorthiteKg > 4 * CrateKg) { if (p.CellMode == FeedFirst && FeedWanted()) p.TailingsKg += p.AnorthiteKg - 4 * CrateKg; else p.CoarseKg += p.AnorthiteKg - 4 * CrateKg; p.AnorthiteKg = 4 * CrateKg; } }
        // its oxygen liquefied into the pipe network when its LOX outlet is piped (11-17), else bottled
        if (StageBuilt(s, "Reduction") && p.O2Kg > 0.01 && BaseFluids.PortConnected(s, 0)) p.O2Kg -= BaseFluids.Offer(s, 0, Fluid.LOX, p.O2Kg, dt);
        // and the fluids in pressurised bottles: oxygen (10 kg), hydrogen (1 kg), the ice's water (40 kg) when it is not split
        if (StageBuilt(s, "Reduction"))
        {
            if (p.O2Kg >= O2PerBottle && Lay(p, Item.O2Bottle)) p.O2Kg -= O2PerBottle;
            if (p.H2Kg >= H2PerBottle && Lay(p, Item.H2Bottle)) p.H2Kg -= H2PerBottle;
        }
        if (!p.SplitIce && p.IceWaterKg > 0.01 && StageBuilt(s, "Beneficiation") && BaseFluids.PortConnected(s, 1)) p.IceWaterKg -= BaseFluids.Offer(s, 1, Fluid.Water, p.IceWaterKg, dt);
        if (!p.SplitIce && p.IceWaterKg >= WaterPerBottle && !BaseFluids.PortConnected(s, 1) && Lay(p, Item.WaterBottle)) p.IceWaterKg -= WaterPerBottle;
        p.Status = why.Count == 0 ? (p.Running ? "RUNNING" : "IDLE") : string.Join(", ", why);
    }

    /// <summary>A product set down at its output station (user 11-11: operators take it from there): false while the station is full (that line waits).</summary>
    private static bool Lay(Plant p, Item item)
    {
        int k = RefineryStations.For(item);
        return k >= 0 ? p.Lay(k, item, KsaBridge.Now) : LayOnRack(p, item);
    }

    /// <summary>Sinter feedstock crates in hand: in the stockpiles, on the racks and stations, in the printers.</summary>
    internal static int FeedInHand()
    {
        int n = CountItem(Item.FeedCrate);
        foreach (Site s in Sites) foreach (Slot sl in s.Kind == "zone" ? Enumerable.Empty<Slot>() : s.Slots) if (sl.Item == Item.FeedCrate) n += sl.Count;
        foreach (Works w in Plants.Values.Cast<Works>().Concat(Printers.Values))
            for (int k = 0; k < w.St.Length; k++) n += w.Count(k, Item.FeedCrate) + w.Incoming[k].Count(x => x == Item.FeedCrate);
        return n;
    }

    private static bool LayOnRack(Plant p, Item item)
    {
        Site? plant = Sites.FirstOrDefault(z => z.Id == p.SiteId);
        if (plant == null || !StageBuilt(plant, "Receiving")) return false;
        if (plant.Slots.Count == 0) MakePlantSlots(plant);
        ItemDef d = BaseCatalog.Of(item);
        Slot? sl = plant.Slots.FirstOrDefault(x => x.Item == item && x.Count < d.PerSlot) ?? plant.Slots.FirstOrDefault(x => x.Item == Item.None && x.Count == 0);
        if (sl == null) return false;
        sl.Item = item;
        sl.Count++;
        CatchUp.Made(p.SiteId, item);
        return true;
    }

    /// <summary>The printer (user 11-12) for dt seconds: the next order, its inputs loaded by the crew, the print started at the console, the part grown on
    /// the plate, lifted off by the crew.</summary>
    /// <summary>What a recipe still lacks: neither at the printer, nor on its way to it, nor in the stockpiles.</summary>
    internal static List<string> Missing(Printer pr, Recipe r)
    {
        int ld = r.Sinter ? Printer.Hopper : Printer.Crucible, st = r.Sinter ? Printer.Pallet : Printer.Rack;
        return r.In.Where(x => pr.Count(ld, x.item) + pr.Count(st, x.item) + pr.Incoming[st].Count(y => y == x.item) + pr.Incoming[ld].Count(y => y == x.item) + CountItem(x.item) < x.n)
                   .Select(x => BaseCatalog.Of(x.item).Name.Split(" (")[0]).ToList();
    }

    /// <summary>The next of the queue whose materials are there (12-23: one part short of something held up all the others), else what AUTO asks for.</summary>
    internal static Item NextPrint(Printer pr, out int queueAt)
    {
        Item before = Item.None;
        HashSet<Item>? tried = null, kept = null;
        for (queueAt = 0; queueAt < pr.Queue.Count; queueAt++)
        {
            Item it = pr.Queue[queueAt];
            if (it == before || tried != null && tried.Contains(it) || pr.Of(it) is not Recipe q) continue;
            if (Missing(pr, q).Count == 0) return it;
            before = it;
            (tried ??= new()).Add(it);
            foreach (var x in q.In) (kept ??= new()).Add(x.item);
        }
        queueAt = -1;
        // 12-24: AUTO does not spend what the queue is waiting to have enough of (its pad tiles took every feedstock crate, and the queue never went on)
        return pr.Auto && AutoOrder(pr, kept) is Item a ? a : Item.None;
    }

    private static void StepPrinter(Site s, Printer pr, double dt)
    {
        if (!s.Complete) { pr.Status = "being built"; return; }
        var why = new List<string>();
        if (pr.Present == 0) why.Add("NO CREW (two Optimus run it)");
        if (pr.Supply < 0.99 && pr.Phase == 2) why.Add($"power {pr.Supply * 100:0} %");
        if (pr.Order == Item.None)
        {
            pr.Order = NextPrint(pr, out int qa);
            if (qa >= 0) pr.Queue.RemoveAt(qa);
            if (pr.Order != Item.None) { pr.Phase = 0; pr.PrintT = 0; Log.Info($"Mining: {s.Name} next: {BaseCatalog.Of(pr.Order).Name}"); }
        }
        else if (pr.Phase == 0 && pr.Current is Recipe held && pr.Incoming.All(x => x.Count == 0) && Missing(pr, held).Count > 0)
        {
            // begun and then short of something: another that can be made goes first; what was loaded goes back to the stockpiles
            Item next = NextPrint(pr, out int qa);
            if (next != Item.None && next != pr.Order)
            {
                if (qa >= 0) pr.Queue.RemoveAt(qa);
                pr.Queue.Insert(0, pr.Order);
                int ld = held.Sinter ? Printer.Hopper : Printer.Crucible;
                int sr = held.Sinter ? Printer.Pallet : Printer.Rack;
                foreach (int k in pr.Held[sr].Count > 3 ? new[] { ld, sr } : new[] { ld })          // (its rack too when it is filling up: room for the next one's)
                    while (pr.Held[k].Count > 0) { Item it = pr.Held[k][0]; pr.TakeAt(k, 0); if (Spawn(it, 1, s.Origin) == 0) ToStore(it, 1); }
                Log.Info($"Mining: {s.Name}: {BaseCatalog.Of(pr.Order).Name} waits for {string.Join(", ", Missing(pr, held))}; {BaseCatalog.Of(next).Name} first");
                pr.Order = next; pr.PrintT = 0;
            }
        }
        Recipe? r = pr.Current;
        Recipe? asked = r ?? (pr.Queue.Count > 0 ? pr.Of(pr.Queue[0]) : null);
        pr.Waiting = asked != null && pr.Phase == 0 ? string.Join(", ", Missing(pr, asked)) : "";
        if (r == null && pr.Waiting.Length > 0) why.Add($"{BaseCatalog.Of(asked!.Out).Name}: waiting for {pr.Waiting} (none in the stockpiles)");
        if (r != null && pr.Phase == 0)
        {
            pr.Clear(r, s.Origin);
            if (pr.Waiting.Length > 0) why.Add("waiting for " + pr.Waiting + " (none in the stockpiles)");
            if (pr.Loaded && pr.Held[Printer.Plate].Count == 0)
            {
                pr.Ask("start", "starting the print", new double2(PrinterLayout.Console.X, PrinterLayout.Console.Y - 0.75), PrinterLayout.Console, Work.Test, 8);
                pr.Phase = 1;
            }
        }
        if (r != null && pr.Phase == 1 && pr.Finished("start"))
        {
            int ls = r.Sinter ? Printer.Hopper : Printer.Crucible;
            foreach (var (it, n) in r.In) for (int i = 0; i < n; i++) { int j = pr.Held[ls].IndexOf(it); if (j >= 0) pr.TakeAt(ls, j); }
            pr.Phase = 2; pr.PrintT = 0;
            Log.Info($"Mining: {s.Name} printing {BaseCatalog.Of(r.Out).Name} ({r.Minutes:0} min)");
        }
        if (r != null && pr.Phase == 2)
        {
            pr.PrintT += dt / 3600 * pr.Supply * Speed;
            if (pr.PrintT >= r.Minutes * Research.M(Stat.PrintTime) / 60 && pr.Lay(Printer.Plate, r.Out, KsaBridge.Now)) { pr.Phase = 3; pr.Made++; Log.Info($"Mining: {s.Name} printed a {BaseCatalog.Of(r.Out).Name}"); }
        }
        if (pr.Phase == 3)
        {
            if (pr.Held[Printer.Plate].Count == 0) { pr.Order = Item.None; pr.Phase = 0; pr.PrintT = 0; }
            else why.Add(s.Slots.Count > 0 && s.Slots.All(x => x.Item != Item.None) ? "its output rack is full: no free hands or no room in the stockpiles" : "the part waits on the plate for an operator");
        }
        pr.Status = why.Count > 0 ? string.Join(", ", why) : r == null ? "IDLE: nothing ordered" : pr.Phase switch
        {
            0 => $"loading for {BaseCatalog.Of(r.Out).Name}",
            1 => "waiting for the operator to start the print",
            2 => $"PRINTING {BaseCatalog.Of(r.Out).Name} {pr.Progress * 100:0} %",
            _ => "done",
        };
    }

    /// <summary>AUTO: a part the building sites are short of (open elements needing it, none in the stockpiles) whose materials are in the stockpiles.</summary>
    internal static Item? AutoOrder(Printer pr, HashSet<Item>? kept = null)
    {
        var want = new Dictionary<Item, int>();
        foreach (Site s in Sites.Where(x => x.Building && !x.Paused && x.Kind != "zone"))
            for (int si = s.Stage; si < Math.Min(s.Bp.Stages.Count, s.Stage + 2); si++)
                for (int i = 0; i < s.Bp.Stages[si].Elements.Count; i++)
                {
                    ElementDef e = s.Bp.Stages[si].Elements[i];
                    Element el = s.Elements[si][i];
                    if (e.Needs == Item.None || el.Done || el.Delivered || pr.Of(e.Needs) == null) continue;
                    want[e.Needs] = want.GetValueOrDefault(e.Needs) + 1;
                }
        // 11-20 (user: "los optimus no estan tirando cable"): the planned cables' reels too - nobody ordered them, so with none in stock no cable was
        // ever laid and the network stayed in pieces; one reel per 25 m still to lay (the reel a robot is unrolling not counted twice)
        int reels = 0;
        foreach (BasePower.Cable c in BasePower.Cables)
            if (!c.Done) reels += (int)Math.Ceiling(Math.Max(0, c.Length - c.Laid - (c.By != null ? BasePower.ReelM : 0)) / BasePower.ReelM);
        if (reels > 0) want[Item.Cable] = want.GetValueOrDefault(Item.Cable) + reels;
        // 12-24: the parts the labs' researches use up and the refineries' worn anodes: nobody ordered them, the lab waited for ever
        foreach (ProcessLab lab in Labs.Process.Values)
            if (lab.Node is ResearchNode rn && !DebugFree && Sites.Any(x => x.Id == lab.SiteId && x.Complete && !x.Demolish))
                foreach (var (it, k) in Research.CostLeft(rn))
                {
                    int m = k - lab.Held[ProcessLab.SampleRack].Count(x => x == it) - lab.Incoming[ProcessLab.SampleRack].Count(x => x == it);
                    if (m > 0 && pr.Of(it) != null) want[it] = want.GetValueOrDefault(it) + m;
                }
        // 12-25: what the robot factories' line lacks
        foreach (RobotFactory rf in Factories.All.Values)
            foreach (var (it, k) in rf.Missing()) if (pr.Of(it) != null) want[it] = want.GetValueOrDefault(it) + k;
        foreach (RefineryT2 t in T2s.Values)
            for (int k = 0; k < t.St.Length; k++)
                if (t.St[k].Kind == StationKind.In && t.WantAt(k) is Item wi && wi != Item.None && pr.Of(wi) != null) want[wi] = want.GetValueOrDefault(wi) + 1;
        foreach (var (it, n) in want.OrderByDescending(x => x.Value))
        {
            if (CountItem(it) + Printers.Values.Count(x => x.Order == it) + OnRacks(it) >= n) continue;
            Recipe r = pr.Of(it)!;
            if (kept != null && r.In.Any(x => kept.Contains(x.item))) continue;
            if (r.In.All(x => CountItem(x.item) + pr.Count(Printer.Rack, x.item) + pr.Count(Printer.Pallet, x.item) >= x.n)) return it;
            // 12-23: an input that is printed itself (the Al-Si alloy of the airlock and interior kits) first: AUTO never asked for it, and the kit waited for ever
            foreach (var (sub, m) in r.In)
                if (CountItem(sub) + pr.Count(Printer.Rack, sub) + Printers.Values.Count(x => x.Order == sub) < m && pr.Of(sub) is Recipe sr
                    && sr.In.All(x => CountItem(x.item) + pr.Count(Printer.Rack, x.item) + pr.Count(Printer.Pallet, x.item) >= x.n)) return sub;
        }
        return null;
    }

    /// <summary>Printed and still on a printer's rack (12-25: AUTO went on making what lay there already).</summary>
    private static int OnRacks(Item it)
    {
        int n = 0;
        foreach (Site s in Sites) if (s.Bp.Id == "printer") foreach (Slot sl in s.Slots) if (sl.Item == it && !sl.Yard) n += sl.Count;
        return n;
    }

    // ------------------------------------------------------------------ every frame
    private static readonly GameClock Clock = new();
    private static double _t2LogAt;

    public static void Update()
    {
        if (Universe.CurrentSystem == null) return;
        double now = KsaBridge.Now;
        // the real simulation (machines, refinery, printer, as the Optimus) at most CatchUp.RealCapS of game time a frame; the rest of the clock:
        // the colony's measured production added by CatchUp (user 11-14: a year of warp gave a few hours of work)
        double clock = Math.Min(Clock.Step(), 1e8);
        double dt = Math.Min(clock, CatchUp.RealCapS);
        using (Perf.T("sim.plants"))
            foreach (Site s in Sites)
                if (s.Bp.Id == "plant" && PlantOf(s) is Plant p) StepPlant(s, p, dt);
                else if (s.Bp.Id == "printer" && PrinterOf(s) is Printer pr) StepPrinter(s, pr, dt);
                else if (T2Of(s) is RefineryT2 t2) t2.Step(s, dt, now);
        // 11-19 (user: "el T2 tampoco apenas sacó"): the T2's state in the log every 30 s, to see what holds it back
        double wallT2 = Environment.TickCount64 / 1000.0;
        if (wallT2 - _t2LogAt > 30)
        {
            _t2LogAt = wallT2;
            foreach (Site ts in Sites)
                if (ts.Complete && T2Of(ts) is RefineryT2 tr)
                    Log.Info(FormattableString.Invariant($"T2DIAG {ts.Name}: bunker {tr.RawKg / 1000:0.0} t, delivered {tr.DeliveredKg / 1000:0.0} t, feed {tr.FeedKgH:0} kg/h, O2 {tr.O2RateKgH:0} kg/h (made {tr.O2MadeKg / 1000:0.0} t, vented {tr.VentedKg / 1000:0.0} t), aux power {tr.AuxSupply * 100:0} %, cells power {tr.FlexSupply * 100:0} %, status: {tr.Status}"));
        }
        using (Perf.T("sim.drills")) try { Drills.Update(dt, clock); } catch (Exception ex) { Log.Debug($"drills: {ex.Message}"); }
        using (Perf.T("sim.mars")) try { MarsBase.MarsWorks.Update(clock); } catch (Exception ex) { Log.Debug($"mars: {ex.Message}"); }
        try { MiningMachines.UpdateAssembly(); } catch (Exception ex) { Log.Debug($"assembly: {ex.Message}"); }
        using (Perf.T("sim.machines")) MiningMachines.Update(dt);
        using (Perf.T("sim.nuclear")) Nuclear.Update(clock, now);
        using (Perf.T("sim.labs")) try { Labs.Update(dt, clock); } catch (Exception ex) { Log.Debug($"labs: {ex.Message}"); }
        using (Perf.T("sim.farm"))
        {
            Farms.Update(dt, clock);
            try { Fridges.Update(dt, clock); } catch (Exception ex) { Log.Debug($"cold stores: {ex.Message}"); }
            Factories.Update(dt, clock);
        }
        using (Perf.T("sim.catchup")) try { CatchUp.Step(clock, dt); if (clock > dt) BaseJobs.StowSkipped(clock - dt); } catch (Exception ex) { Log.Debug($"catch-up: {ex.Message}"); }
        using (Perf.T("sim.fluids")) try { BaseFluids.Step(clock); } catch (Exception ex) { Log.Debug($"fluids: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ saved with the base
    public sealed class SavedKnown { public double[] At { get; set; } = new double[3]; public int L { get; set; } public float[] V { get; set; } = Array.Empty<float>(); public bool P { get; set; } }
    public sealed class SavedArea
    {
        public int Id { get; set; }
        public string Kind { get; set; } = "";
        public string Body { get; set; } = "";
        public double[] Origin { get; set; } = new double[3];
        public double[] Fwd { get; set; } = new double[3];
        public double Hx { get; set; }
        public double Hy { get; set; }
        public double[] Mined { get; set; } = Array.Empty<double>();
        public int Priority { get; set; }
        public bool Paused { get; set; }
        public int Layer { get; set; }
        public int Panel { get; set; }
        public int NextLane { get; set; }
        public List<int> LanesDone { get; set; } = new();
    }
    public sealed class SavedPlant { public int Site { get; set; } public double[] V { get; set; } = Array.Empty<double>(); public int Bay { get; set; } public int Ver { get; set; } public Works.SavedWorks? W { get; set; } }
    public sealed class SavedPrinter
    {
        public int Site { get; set; }
        public Works.SavedWorks? W { get; set; }
        public List<int> Queue { get; set; } = new();
        public bool Auto { get; set; } = true;
        public int Order { get; set; }
        public int Phase { get; set; }
        public double T { get; set; }
        public int Made { get; set; }
    }
    public sealed class SavedT2 { public int Site { get; set; } public double[] V { get; set; } = Array.Empty<double>(); public Works.SavedWorks? W { get; set; } }
    public sealed class Saved
    {
        public List<SavedT2> T2 { get; set; } = new();
        public List<Nuclear.SavedNuke> Nuke { get; set; } = new();
        public Research.Saved? Research { get; set; }
        public Drills.Saved? Drills { get; set; }
        public MarsBase.MarsWorks.Saved? Mars { get; set; }
        public List<Farm.Saved> Farms { get; set; } = new();
        public List<double[]> Fridges { get; set; } = new();
        public List<RobotFactory.Saved> Factories { get; set; } = new();
        public List<SavedKnown> Map { get; set; } = new();
        public List<SavedArea> Areas { get; set; } = new();
        public List<SavedPlant> Plants { get; set; } = new();
        public List<SavedPrinter> Printers { get; set; } = new();
        public List<MiningMachines.SavedMachine> Machines { get; set; } = new();
        public int NextArea { get; set; } = 1;
        public int NextMachine { get; set; } = 1;
    }

    private static double[] A(double3 v) => new[] { v.X, v.Y, v.Z };
    private static double3 V(double[] a) => new(a[0], a[1], a[2]);

    public static Saved Save()
    {
        var f = new Saved { NextArea = NextArea, NextMachine = MiningMachines.NextId, Machines = MiningMachines.Save() };
        foreach (Known k in Map.Values)
            f.Map.Add(new SavedKnown { At = A(k.At), L = k.Level, P = k.Psr, V = new[] { k.FeO, k.TiO2, k.Al2O3, k.SiO2, k.FeMetal, k.H2O, k.IceTop, k.Regolith, k.Rocks, k.Lit } });
        foreach (Area a in Areas)
            f.Areas.Add(new SavedArea { Id = a.Id, Kind = a.Kind, Body = a.Body, Origin = A(a.Origin), Fwd = A(a.Fwd), Hx = a.Hx, Hy = a.Hy, Mined = a.Mined, Priority = a.Priority, Paused = a.Paused,
                Layer = a.Layer, NextLane = a.NextLane, LanesDone = a.LanesDone.ToList() });
        foreach (Plant p in Plants.Values)
            f.Plants.Add(new SavedPlant { Site = p.SiteId, Bay = p.BaySite, V = new[] { p.RawKg, p.RawFeO, p.RawTiO2, p.RawAl2O3, p.RawFeMetal, p.RawH2O, p.RawRocks, p.CoarseKg, p.IlmeniteKg, p.IronKg,
                p.AnorthiteKg, p.TailingsKg, p.WaterKg, p.O2Kg, p.H2Kg, p.TiO2Kg, p.TilesMade, p.BlocksMade, p.BagsMade, p.DeliveredKg, p.SinterT, p.IceWaterKg, p.SplitIce ? 1 : 0,
                p.Furnace, p.MeltKg, p.MeltT, p.HeelKg, p.CellTiO2, p.CellAn, p.PoolAl, p.PoolTi, p.PoolSi, p.IngotsMade, p.RoundAt, p.TailFeOKg, p.CellSilKg, p.CellSilFeO, p.PoolFe, p.CellMode, p.PoolCu }, Ver = 3, W = p.SaveWorks() });
        foreach (RefineryT2 t in T2s.Values) f.T2.Add(new SavedT2 { Site = t.SiteId, V = t.SaveV(), W = t.SaveWorks() });
        f.Nuke = Nuclear.Save();
        f.Research = Base.Research.Save();
        f.Drills = Base.Drills.Save();
        f.Mars = MarsBase.MarsWorks.Save();
        f.Farms = Base.Farms.All.Values.Select(x => x.Save()).ToList();
        f.Fridges = Base.Fridges.Save();
        f.Factories = Base.Factories.All.Values.Select(x => x.Save()).ToList();
        foreach (Printer pr in Printers.Values)
            f.Printers.Add(new SavedPrinter { Site = pr.SiteId, W = pr.SaveWorks(), Queue = pr.Queue.Select(x => (int)x).ToList(), Auto = pr.Auto, Order = (int)pr.Order, Phase = pr.Phase, T = pr.PrintT, Made = pr.Made });
        return f;
    }

    public static void Reset() { Clock.Reset(); Base.Farms.All.Clear(); Base.Fridges.Reset(); Base.Factories.All.Clear(); Base.Drills.Reset(); MarsBase.MarsWorks.Reset(); Map.Clear(); Areas.Clear(); Plants.Clear(); Printers.Clear(); T2s.Clear(); Nuclear.Reactors.Clear(); Nuclear.FuelPlants.Clear(); MiningMachines.All.Clear(); NextArea = 1; MiningMachines.NextId = 1; Base.Research.Reset(); }

    public static void Load(Saved? f)
    {
        Reset();
        if (f == null) return;
        NextArea = f.NextArea;
        foreach (SavedKnown r in f.Map)
        {
            if (r.V.Length < 10) continue;
            var k = new Known { At = V(r.At), Level = r.L, Psr = r.P, FeO = r.V[0], TiO2 = r.V[1], Al2O3 = r.V[2], SiO2 = r.V[3], FeMetal = r.V[4], H2O = r.V[5], IceTop = r.V[6], Regolith = r.V[7], Rocks = r.V[8], Lit = r.V[9] };
            Map[Key(k.At)] = k;
        }
        foreach (SavedArea r in f.Areas)
        {
            var a = new Area { Id = r.Id, Kind = r.Kind, Body = r.Body, Origin = V(r.Origin), Fwd = V(r.Fwd), Hx = r.Hx, Hy = r.Hy, Priority = r.Priority, Paused = r.Paused,
                Layer = r.Layer, Panel = r.Panel, NextLane = 0, LanesDone = new HashSet<int>(r.LanesDone ?? new List<int>()) };
            a.Nx = (int)Math.Round(2 * a.Hx / CellM); a.Ny = (int)Math.Round(2 * a.Hy / CellM);
            a.Mined = a.Kind == "mine" ? (r.Mined.Length == a.Nx * a.Ny ? r.Mined : new double[a.Nx * a.Ny]) : Array.Empty<double>();
            Areas.Add(a);
        }
        foreach (SavedPlant r in f.Plants)
        {
            var p = new Plant { SiteId = r.Site, BaySite = r.Bay };
            double[] v = r.V;
            if (v.Length >= 21)
            {
                p.RawKg = v[0]; p.RawFeO = v[1]; p.RawTiO2 = v[2]; p.RawAl2O3 = v[3]; p.RawFeMetal = v[4]; p.RawH2O = v[5]; p.RawRocks = v[6]; p.CoarseKg = v[7]; p.IlmeniteKg = v[8];
                p.IronKg = v[9]; p.AnorthiteKg = v[10]; p.TailingsKg = v[11]; p.WaterKg = v[12]; p.O2Kg = v[13]; p.H2Kg = v[14]; p.TiO2Kg = v[15]; p.TilesMade = v[16]; p.BlocksMade = v[17];
                p.BagsMade = v[18]; p.DeliveredKg = v[19]; p.SinterT = v[20];
                if (v.Length >= 23) { p.IceWaterKg = v[21]; p.SplitIce = v[22] > 0.5; }
                if (r.Ver >= 2 && v.Length >= 34)
                {
                    p.Furnace = (int)v[23]; p.MeltKg = v[24]; p.MeltT = v[25]; p.HeelKg = v[26]; p.CellTiO2 = v[27]; p.CellAn = v[28]; p.PoolAl = v[29]; p.PoolTi = v[30]; p.PoolSi = v[31];
                    p.IngotsMade = v[32]; p.RoundAt = v[33];
                }
                if (r.Ver >= 3 && v.Length >= 38) { p.TailFeOKg = v[34]; p.CellSilKg = v[35]; p.CellSilFeO = v[36]; p.PoolFe = v[37]; }
                if (v.Length >= 39) p.CellMode = (int)v[38];
                if (v.Length >= 40) p.PoolCu = v[39];
            }
            p.LoadWorks(r.W, KsaBridge.Now);
            if (p.Furnace == 1) p.Ask("charge", "charging the furnace", RefineryStations.ChargeSpot, RefineryStations.ChargeFace, Work.Place, 8);
            if (p.Furnace == 3) p.Ask("pour", "pouring the melt into the moulds", RefineryStations.FurnaceConsoleSpot, RefineryStations.FurnaceConsole, Work.Test, 14);
            Plants[p.SiteId] = p;
        }
        foreach (SavedPrinter r in f.Printers ?? new List<SavedPrinter>())
        {
            var pr = new Printer { SiteId = r.Site, Auto = r.Auto, Order = (Item)r.Order, Phase = r.Phase, PrintT = r.T, Made = r.Made };
            pr.Queue.AddRange(r.Queue.Select(x => (Item)x));
            pr.LoadWorks(r.W, KsaBridge.Now);
            if (pr.Phase == 1) pr.Phase = 0;                       // the start asked again
            Printers[pr.SiteId] = pr;
        }
        foreach (SavedT2 r in f.T2 ?? new List<SavedT2>())
        {
            var t = new RefineryT2 { SiteId = r.Site };
            t.LoadWorks(r.W, KsaBridge.Now);
            t.LoadV(r.V);
            T2s[t.SiteId] = t;
        }
        Nuclear.Load(f.Nuke);
        Base.Research.Load(f.Research);
        Base.Drills.Load(f.Drills);
        MarsBase.MarsWorks.Load(f.Mars);
        foreach (Farm.Saved r in f.Farms ?? new()) Base.Farms.All[r.Site] = Farm.Load(r);
        Base.Fridges.Load(f.Fridges);
        foreach (RobotFactory.Saved r in f.Factories ?? new()) Base.Factories.All[r.Site] = RobotFactory.Load(r);
        MiningMachines.Load(f.Machines, f.NextMachine);
    }
}

/// <summary>Where the plant's modules stand on its pad (its frame; BaseCatalog's blueprint and the machines' stops).</summary>
internal static class PlantLayout
{
    public static readonly double2 Hopper = new(-5.2, 0.0), Conveyor = new(-3.9, 0.0), Sieve = new(0.1, 0.0), MagSep = new(1.9, 0.0), ESep = new(3.4, 1.8),
        Reactor = new(3.8, -2.4), Electro = new(6.1, -2.2), O2Tank = new(5.9, 2.7), Sinter = new(1.4, 3.3), Charge = new(-5.0, -3.6), Pile = new(0.8, -2.1), Junction = new(7.6, -4.3),
        Furnace = new(0.6, 3.1), Cell = new(-2.4, -2.9), Bagger = new(5.0, 0.9);
}
