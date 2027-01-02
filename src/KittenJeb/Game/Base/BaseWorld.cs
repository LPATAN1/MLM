using System;
using System.Collections.Generic;
using System.Linq;
using BepuPhysics;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Base;

/// <summary>
/// The lunar base's data (user 11-10, docs/BASE_BUILDING.md): sites (stockpile zones and buildings, each from a blueprint, stage by stage, element by element),
/// what lies in the stockpiles, the tools on the crates' racks, the habitats' air and power, the debug switches. Everything sits on the ground of one body,
/// in its planet-fixed frame (CCF), so it stays put and saves as numbers. Not KSA vehicles: drawn by BaseDraw, worked by BaseJobs.
/// The ground: a building's compacted pad is real for physics (KSA's ground collisions sample Celestial.GetTerrainHeightFromDirCcf: a postfix raises it);
/// the habitat's walls hold kittens and robots out or in (as the HLS cage does).
/// </summary>
internal static class BaseWorld
{
    public sealed class Element
    {
        public bool Done;
        public Optimus.Bot? By;          // the robot on it now
        public bool Delivered;           // its part lies ready at its foot (brought by a hauler, user 11-10: all hands busy)
        public Optimus.Bot? HauledBy;    // a hauler bringing its part
    }

    public sealed class Slot
    {
        public double3 At;               // local (zone frame), on the ground
        // Item and Count bump SlotVersion when they change: the stockpile index (FindItem/FindRoom/CountItem) is rebuilt only then (11-19)
        private Item _item;
        private int _count;
        public Item Item { get => _item; set { if (_item != value) { _item = value; SlotVersion++; } } }
        public int Count { get => _count; set { if (_count != value) { _count = value; SlotVersion++; } } }
        public int Reserved;             // reserved: robots on their way to take one
        public bool Yard;                // beside a building being taken apart (Dismantle)
        public bool Lifted;              // the colony store's lift brought it up (Warehouse): not sent down again until taken
        public int Incoming;             // robots on their way to put one here
    }

    private static long _levelAt;

    /// <summary>A loaded colony against today's ground: the sites keep the heights they were built at, and KSA has changed the terrain between
    /// versions (6067: "centimetre differences in physical vs visual terrain", a new Moon). Written to the log once, a moment after loading.</summary>
    private static void LevelReport()
    {
        if (_levelAt == 0 || Environment.TickCount64 < _levelAt) return;
        _levelAt = 0;
        var d = new List<(double over, string name)>();
        foreach (Site s in Sites)
            if (BodyOf(s) is Celestial b) d.Add((s.Origin.Length() - b.MeanRadius - b.GetTerrainHeightFromDirCcf(double3.Normalize(s.Origin), true), s.Name));
        if (d.Count == 0) return;
        d.Sort((x, y) => x.over.CompareTo(y.over));
        Log.Info($"Base: the sites over today's natural ground: lowest {d[0].over:0.00} m ({d[0].name}), middle {d[d.Count / 2].over:0.00} m, highest {d[^1].over:0.00} m ({d[^1].name})");
    }

    public sealed class Site
    {
        public int Id;
        public string Kind = "";         // "zone" or a blueprint id
        public string Body = "";
        public double3 Origin;           // CCF, on the floor / pad top at the middle
        public double3 Fwd;              // CCF unit, the site's +Y
        public int Stage;
        public int Priority = 3;         // 1 (first) .. 5 (last)
        public bool Paused;
        /// <summary>Being taken apart by the robots (Dismantle, user 12-24): the stage goes backwards.</summary>
        public bool Demolish;
        public List<Element[]> Elements = new();
        public Blueprint Bp = null!;
        // the pad
        public double PadTop, PadLow;    // heights over the mean radius: level top, lowest natural point
        public double PadProgress;       // 0..1 (the ground stage's lanes done)
        // a zone
        public ZoneKind Zone;
        public double ZoneHx, ZoneHy;
        public List<Slot> Slots = new();
        // a habitat
        public Hab? Hab;
        /// <summary>The colony starter cargo's supply container (ColonyKit): what it still holds.</summary>
        public Dictionary<Item, int>? Kit;
        // a battery bank
        public double StoredJ;
        // a landing pad
        public string PadName = "";

        public bool Complete => Stage >= Bp.Stages.Count;
        /// <summary>Going up: it asks for parts and hands (not one being taken apart).</summary>
        public bool Building => !Complete && !Demolish;
        public StageDef? Current => Complete ? null : Bp.Stages[Stage];
        public string Name => Kind == "zone" ? $"{Zone} stockpile {Id}" : PadName.Length > 0 ? PadName : Kind == CrateLink.BpId ? $"Crate power link {Id}" : Kind == "drill_t1" ? $"Drill T1 {Id}" : Kind == "drill_t2" ? $"Drill T2 {Id}" : Kind == "splitter" ? $"Splitter {Id}" : Kind == "mars_plant" ? $"Propellant plant {Id}" : Kind == MarsBase.MarsWorks.FarmId ? $"Fuel farm {Id}" : Kind == "mars_sqd" ? $"Refuelling robot {Id}" : Kind == "mars_rtg" ? $"RTG {Id}" : Kind == "farm" ? $"Hydroponic farm {Id}" : Kind == "fridge" ? $"Cold store {Id}" : Kind == "robot_factory" ? $"Robot factory {Id}" : Kind == RobotChargers.BpId ? $"Robot charger {Id}" : BaseCatalog.IsAsm(Kind) ? $"{Bp.Name[..Bp.Name.IndexOf(" (")]} (site {Id})" : $"{Bp.Name.Split(' ')[0]} {Id}";
        public double3 Up => double3.Normalize(Origin);
        public double3 Right => double3.Normalize(double3.Cross(Fwd, Up));
        public double3 ToCcf(double3 l) => Origin + Right * l.X + Fwd * l.Y + Up * l.Z;
        public double3 ToLocal(double3 ccf) { double3 d = ccf - Origin; return new double3(double3.Dot(d, Right), double3.Dot(d, Fwd), double3.Dot(d, Up)); }
        /// <summary>Local to CCF for directions / rotations: the site's axes.</summary>
        public doubleQuat Rot => KittenJeb.Modules.DockJets.FromAxes(Right, Fwd, Up);
        public bool PadUp => Bp.HasPad && Stage > StageIndex(s => s.Ground);
        public int StageIndex(Func<StageDef, bool> f) { for (int i = 0; i < Bp.Stages.Count; i++) if (f(Bp.Stages[i])) return i; return -1; }
        /// <summary>The shell is closed (walls hold kittens in and out).</summary>
        public bool Closed => Bp.Habitat && Stage > StageIndex(s => s.Name == "Shell");
    }

    /// <summary>A habitat's air, power and airlock (ours until KSA's own life support arrives; then a KSA habitat zone - docs/BASE_BUILDING.md).</summary>
    public sealed class Hab
    {
        public double Kpa;               // cabin pressure (70 kPa target, 30 % O2)
        public double O2Kg = 0, Co2Ppm = 400, TempC = -20;
        public double O2StoreKg = 120;   // the bottles
        public double BatteryJ = 20 * 3.6e6, BatteryCapJ = 20 * 3.6e6;
        public bool Lights = true, ScrubberOn = true, HeaterOn = true, Powered;
        public int Airlock;              // 0 open to the outside (outer door open), 1 cycling in, 2 open to the cabin (inner open), 3 cycling out
        public double CycleT;
        public double OuterOpen = 1, InnerOpen = 1;     // 0 shut .. 1 open (drawn sliding)
        public int Crew;                 // kittens inside now
        public double PowerIn, PowerUse, GridStoredJ, GridCapJ, GridLoad;
        public double AutoCycleAt;       // the airlock cycling by itself for the robots
        public string Status = "";
    }

    public static readonly List<Site> Sites = new();
    /// <summary>The tools on each crate's racks (by crate vehicle id): what is there now (the rest are in robots' hands).</summary>
    public static readonly Dictionary<string, int[]> Racks = new();
    public static bool DebugFree, DebugInstant;
    public static bool AutoDeploy = true;
    public static int NextId = 1;
    private static bool _terrainDirty;

    // ------------------------------------------------------------------ making sites
    public static Site NewSite(Blueprint bp, Celestial body, double3 originDirCcf, double3 fwd)
    {
        Site s = MakeSite(bp, body, originDirCcf, fwd, NextId++);
        Sites.Add(s);
        return s;
    }

    /// <summary>The placing preview (user 11-11: "dónde está cada cosa cuando la voy a poner"): the site as it will be when finished, every piece
    /// in place, not in the site list (no jobs, no physics, no power).</summary>
    public static Site PreviewSite(Blueprint bp, Celestial body, double3 originDirCcf, double3 fwd, int id)
    {
        Site s = MakeSite(bp, body, originDirCcf, fwd, id);
        foreach (Element[] st in s.Elements) foreach (Element e in st) e.Done = true;
        s.Stage = bp.Stages.Count;
        s.PadProgress = 1;
        return s;
    }

    private static Site MakeSite(Blueprint bp, Celestial body, double3 originDirCcf, double3 fwd, int id)
    {
        var s = new Site { Id = id, Kind = bp.Id, Bp = bp, Body = body.Id, Fwd = fwd };
        double3 up = double3.Normalize(originDirCcf);
        s.Fwd = double3.Normalize(fwd - up * double3.Dot(fwd, up));
        double h = body.GetTerrainHeightFromDirCcf(up, true);
        s.Origin = up * (body.MeanRadius + h);
        foreach (StageDef st in bp.Stages) s.Elements.Add(st.Elements.Select(_ => new Element()).ToArray());
        if (bp.HasPad) FitPad(s, body);
        else s.PadTop = s.PadLow = h;
        if (bp.Habitat) s.Hab = new Hab();
        return s;
    }

    /// <summary>The pad's level: the highest natural point under it (a pad is filled and compacted up, never cut: the drawn ground could not show a cut).</summary>
    private static void FitPad(Site s, Celestial body)
    {
        double hi = double.MinValue, lo = double.MaxValue;
        foreach (double2 q in PadSamples(s.Bp, 0.5))
            {
                double3 p = s.ToCcf(new double3(q.X, q.Y, 0));
                double hgt = body.GetTerrainHeightFromDirCcf(double3.Normalize(p), true);
                hi = Math.Max(hi, hgt);
                lo = Math.Min(lo, hgt);
            }
        s.PadTop = hi + 0.05 + s.Bp.PadRaise;
        s.PadLow = lo;
        // the floor of the building on the pad
        s.Origin = s.Up * (body.MeanRadius + s.PadTop);
    }

    public static Site NewZone(ZoneKind kind, Celestial body, double3 a, double3 b, double3 fwd)
    {
        double3 up = double3.Normalize((a + b) / 2);
        fwd = double3.Normalize(fwd - up * double3.Dot(fwd, up));
        double3 right = double3.Normalize(double3.Cross(fwd, up));
        double3 d = b - a;
        // up to 150 x 150 m (user 11-18: "aunque las haga grandes se vuelven pequeñas como si tuvieran un máximo" - it was 30 x 30 m)
        double hx = Math.Clamp(Math.Abs(double3.Dot(d, right)) / 2, 1.0, ZoneMaxHalf), hy = Math.Clamp(Math.Abs(double3.Dot(d, fwd)) / 2, 1.0, ZoneMaxHalf);
        Blueprint bp = BaseCatalog.Zone(hx, hy);
        Site s = NewSite(bp, body, (a + b) / 2, fwd);
        s.Kind = "zone";
        s.Zone = kind;
        s.ZoneHx = hx;
        s.ZoneHy = hy;
        MakeSlots(s);
        return s;
    }

    /// <summary>A zone's slots: 1.0 x 1.9 m (a beam is 1.6 m), a row clear along its edges.</summary>
    public static void MakeSlots(Site s)
    {
        s.Slots.Clear();
        double sx = 1.1, sy = 1.9;
        int nx = Math.Max(1, (int)((2 * s.ZoneHx - 0.4) / sx)), ny = Math.Max(1, (int)((2 * s.ZoneHy - 0.4) / sy));
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
                s.Slots.Add(new Slot { At = new double3(-(nx - 1) * sx / 2 + i * sx, -(ny - 1) * sy / 2 + j * sy, 0) });
    }

    public static void Remove(Site s)
    {
        BaseJobs.ReleaseSite(s);
        Sites.Remove(s);
        _terrainDirty = true;
    }

    /// <summary>A site changed shape: the ground and the obstacles are looked at again.</summary>
    public static void Touch() => _terrainDirty = true;

    // ------------------------------------------------------------------ stockpiles
    public const double ZoneMaxHalf = 75;
    public static bool ZoneReady(Site s) => s.Kind == "zone" && s.Complete;

    // ------------------------------------------------------------------ the stockpile index (11-19: a 150 x 150 m stockpile has ~10 600 slots and
    // the robots' AI searched them all, with a CCF transform each, dozens of times every half second: 22 ms a frame and 85 ms stutters)
    public static int SlotVersion;

    /// <summary>The colony store (user 11-19: the T1 stopped with its Processed stockpiles full of the warp's ~30 000 ingots and bottles): what does
    /// not fit in the stockpiles is counted here instead of stopping the plants - CatchUp's production and the operators' racks when no slot has
    /// room. It counts in CountItem (the HUD, the build costs); when the robots look for an item and none is stacked, one slot's worth comes out
    /// of the store into a stockpile slot with room (FindItem), so everything is still fetched by hand.</summary>
    public static readonly Dictionary<Item, int> Store = new();
    public static int Stored(Item item) => Store.GetValueOrDefault(item);
    public static void ToStore(Item item, int n) { if (n > 0) Store[item] = Store.GetValueOrDefault(item) + n; }
    private static int _idxVer = -1, _idxShape = -1;
    private static readonly Dictionary<Item, List<(Site z, Slot sl)>> ByItem = new();
    private static readonly Dictionary<Item, int> ItemCount = new();
    private static readonly List<Site> ReadyZones = new();

    private static void Index()
    {
        // the zones that are ready and their slots: a cheap fingerprint (a zone finished, removed or re-staked)
        int shape = 17;
        foreach (Site z in Sites) if (ZoneReady(z) || Warehouse.IsStore(z) && z.Complete) shape = shape * 31 + z.Id * 7 + z.Slots.Count;
        if (shape == _idxShape && SlotVersion == _idxVer) return;
        _idxShape = shape; _idxVer = SlotVersion;
        foreach (var l in ByItem.Values) l.Clear();
        ItemCount.Clear();
        ReadyZones.Clear();
        foreach (Site z in Sites)
        {
            bool store = Warehouse.IsStore(z) && z.Complete;
            if (!ZoneReady(z) && !store) continue;
            if (!store) ReadyZones.Add(z);
            foreach (Slot sl in z.Slots)
            {
                if (sl.Item == Item.None) continue;
                if (!ByItem.TryGetValue(sl.Item, out var l)) ByItem[sl.Item] = l = new();
                l.Add((z, sl));
                ItemCount[sl.Item] = ItemCount.GetValueOrDefault(sl.Item) + sl.Count;
            }
        }
    }

    /// <summary>The stacks of an item (stockpiles and the lift's deck), and the items there are.</summary>
    public static IReadOnlyList<(Site z, Slot sl)> Stacks(Item item) { Index(); return ByItem.TryGetValue(item, out var l) ? l : Array.Empty<(Site, Slot)>(); }
    public static List<Item> StackedItems() { Index(); return ItemCount.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList(); }

    /// <summary>There is one, stacked or in the colony store (for the cards and bars: it asks the lift for nothing, FindItem does).</summary>
    public static bool InStock(Item item) => Stored(item) > 0 || Stacks(item).Any(x => x.sl.Count - x.sl.Reserved > 0);

    /// <summary>The nearest stockpile slot holding one free item of this kind (not reserved).</summary>
    public static (Site zone, Slot slot)? FindItem(Item item, double3 near)
    {
        var hit = FindStacked(item, near);
        if (hit != null || Stored(item) <= 0) return hit;
        // none stacked: the colony store's lift brings it up (its next cycle), or, with no lift built, a slot's worth into the nearest slot with room
        if (Warehouse.Request(item, near)) return null;
        if (FindRoom(item, near) is not (Site _, Slot room)) return null;
        int k = Math.Min(Stored(item), BaseCatalog.Of(item).PerSlot - room.Count - room.Incoming);
        if (k <= 0) return null;
        room.Item = item;
        room.Count += k;
        Store[item] -= k;
        return FindStacked(item, near);
    }

    private static (Site zone, Slot slot)? FindStacked(Item item, double3 near)
    {
        Index();
        (Site, Slot)? best = null;
        double bd = double.MaxValue;
        if (!ByItem.TryGetValue(item, out var list)) return null;
        foreach (var (z, sl) in list)
            if (sl.Item == item && sl.Count - sl.Reserved > 0)
            {
                double d = (z.ToCcf(sl.At) - near).Length() + sl.Reserved * 2.5;     // spread over the slots: not all at the same one
                if (d < bd) { bd = d; best = (z, sl); }
            }
        return best;
    }

    /// <summary>A slot to put one item in: one already holding that item with room, else an empty one, in a zone of the item's kind.</summary>
    public static (Site zone, Slot slot)? FindRoom(Item item, double3 near)
    {
        Index();
        ItemDef d = BaseCatalog.Of(item);
        (Site, Slot)? best = null;
        double bd = double.MaxValue;
        if (ByItem.TryGetValue(item, out var list))
            foreach (var (z, sl) in list)
            {
                if (Warehouse.IsStore(z) || z.Zone != d.Zone || sl.Item != item || sl.Count + sl.Incoming >= d.PerSlot) continue;
                double dist = (z.ToCcf(sl.At) - near).Length();
                if (dist < bd) { bd = dist; best = (z, sl); }
            }
        // the colony store's lift deck while it is up (any item; a little behind a stack of the same item)
        foreach (Site w in Sites)
        {
            if (!Warehouse.IsStore(w) || !Warehouse.Open(w) || Warehouse.Of(w).Requests.Count > 0) continue;     // asked for something: that goes first
            foreach (Slot sl in w.Slots)
            {
                bool fits = !sl.Lifted && (sl.Item == item && sl.Count + sl.Incoming < d.PerSlot || sl.Item == Item.None && sl.Count == 0 && sl.Incoming == 0);
                if (!fits) continue;
                double dist = (w.ToCcf(sl.At) - near).Length() + 3;
                if (dist < bd) { bd = dist; best = (w, sl); }
            }
        }
        // the empty slots: distances in the zone's own frame (rigid: the same lengths), no transform per slot
        foreach (Site z in ReadyZones)
        {
            if (z.Zone != d.Zone) continue;
            double3 ln = z.ToLocal(near);
            double reach = Math.Sqrt(z.ZoneHx * z.ZoneHx + z.ZoneHy * z.ZoneHy) + 2;
            if (new double2(ln.X, ln.Y).Length() - reach + 5 > bd) continue;        // nothing in this zone can be nearer
            foreach (Slot sl in z.Slots)
            {
                if (sl.Item != Item.None || sl.Count != 0 || sl.Incoming != 0) continue;
                double dist = (sl.At - ln).Length() + 5;
                if (dist < bd) { bd = dist; best = (z, sl); }
            }
        }
        return best;
    }

    /// <summary>n items taken out of the colony (the store first, then the stockpile stacks not reserved): all or nothing (CatchUp's printers).</summary>
    public static bool Take(Item item, int n)
    {
        if (CountItem(item) < n) return false;
        int fromStore = Math.Min(n, Stored(item));
        int left = n - fromStore;
        Index();
        int free = 0;
        if (left > 0 && ByItem.TryGetValue(item, out var l0)) foreach (var (_, sl) in l0) if (sl.Item == item) free += Math.Max(0, sl.Count - sl.Reserved);
        if (free < left) return false;
        if (fromStore > 0) Store[item] -= fromStore;
        if (left > 0 && ByItem.TryGetValue(item, out var list))
            foreach (var (_, sl) in list.ToList())
            {
                if (left <= 0) break;
                if (sl.Item != item) continue;
                int k = Math.Min(left, sl.Count - sl.Reserved);
                if (k <= 0) continue;
                sl.Count -= k; left -= k;
                if (sl.Count == 0 && sl.Reserved == 0 && sl.Incoming == 0) sl.Item = Item.None;
            }
        return true;
    }

    public static int CountItem(Item item) { Index(); return ItemCount.GetValueOrDefault(item) + Stored(item) + ColonyKit.Left(item); }
    public static int CountStacked(Item item) { Index(); return ItemCount.GetValueOrDefault(item); }

    /// <summary>Debug: n items put straight into the stockpiles (where they fit): each slot found filled as far as it takes.</summary>
    public static int Spawn(Item item, int n, double3 near)
    {
        int put = 0, per = BaseCatalog.Of(item).PerSlot;
        while (put < n)
        {
            if (FindRoom(item, near) is not (Site _, Slot sl)) break;
            sl.Item = item;
            int k = Math.Max(1, Math.Min(n - put, per - sl.Count - sl.Incoming));
            sl.Count += k;
            put += k;
        }
        // what does not fit: the colony store (never "full")
        ToStore(item, n - put);
        return n;
    }

    // ------------------------------------------------------------------ progress
    /// <summary>An element done: the stage moves on when all of its are; the pad rises with its lanes.</summary>
    public static void Finish(Site s, int stage, int idx)
    {
        if (stage != s.Stage || s.Complete || s.Demolish) return;
        Element[] els = s.Elements[stage];
        els[idx].Done = true;
        els[idx].By = null;
        StageDef st = s.Bp.Stages[stage];
        if (st.Ground)
        {
            s.PadProgress = els.Count(e => e.Done) / (double)els.Length;
            _terrainDirty = true;
        }
        if (els.All(e => e.Done)) NextStage(s);
    }

    public static void NextStage(Site s)
    {
        if (s.Complete) return;
        foreach (Element e in s.Elements[s.Stage]) { e.Done = true; e.By = null; }
        if (s.Bp.Stages[s.Stage].Ground) { s.PadProgress = 1; _terrainDirty = true; }
        Log.Info($"Base: {s.Name}: stage '{s.Bp.Stages[s.Stage].Name}' done");
        s.Stage++;
        if (s.Complete)
        {
            Log.Info($"Base: {s.Name} complete");
            if (s.Hab is Hab h) { h.Airlock = 2; h.OuterOpen = 0; h.InnerOpen = 1; h.Kpa = 70; h.O2Kg = 0.3 * 70e3 / 101.3e3 * 1.3 * 95; h.TempC = 18; }
        }
        _terrainDirty = true;
    }

    /// <summary>Debug: everything up to the end at once.</summary>
    public static void CompleteNow(Site s)
    {
        BaseJobs.ReleaseSite(s);
        while (!s.Complete) NextStage(s);
    }

    /// <summary>The element of the current stage free to be worked: not done, nobody on it, every element of a lower order done.</summary>
    public static IEnumerable<int> Open(Site s)
    {
        if (s.Demolish) { foreach (int i in Dismantle.Open(s)) yield return i; yield break; }
        if (s.Complete || s.Paused) yield break;
        StageDef st = s.Current!;
        Element[] els = s.Elements[s.Stage];
        int low = int.MaxValue;
        for (int i = 0; i < els.Length; i++) if (!els[i].Done) low = Math.Min(low, st.Elements[i].Order);
        for (int i = 0; i < els.Length; i++)
            if (!els[i].Done && els[i].By == null && st.Elements[i].Order == low && !st.Elements[i].Delivery) yield return i;
    }

    // ------------------------------------------------------------------ every frame
    private static readonly GameClock Clock = new();
    private static double _lastSave;

    public static void FrameUpdate()
    {
        if (Universe.CurrentSystem == null) return;
        double now = KsaBridge.Now, clock = Clock.Step(), dt = Math.Min(clock, 30);
        LevelReport();
        using (Perf.T("base.habs"))
            foreach (Site s in Sites)
                if (s.Hab != null && s.Complete) HabStep(s, dt, clock);
        _bigWarp = clock > 3600;
        try { Dismantle.Update(); } catch (Exception ex) { Log.Debug($"dismantle: {ex.Message}"); }
        try { CrateLink.Update(); } catch (Exception ex) { Log.Debug($"crate link: {ex.Message}"); }
        using (Perf.T("base.power")) BasePower.Step(dt, SunPower);
        using (Perf.T("base.habs"))
            foreach (Site s in Sites)
                if (s.Hab != null && s.Complete) AirlockForRobots(s);
        using (Perf.T("base.jobs")) if (!Optimus.Working) BaseJobs.Update(dt);          // under warp Optimus steps the jobs with the robots, 0.25 s at a time
        MiningWorld.Update();
        using (Perf.T("base.overlay")) BaseUi.Overlay();
        using (Perf.T("base.habscreens")) HabScreens.Update();
        using (Perf.T("base.pads")) BasePads.Update();
        using (Perf.T("base.store")) Warehouse.Update(dt);
        ColonyKit.Update();
        using (Perf.T("base.solids")) Solids.Update();
    }

    // ------------------------------------------------------------------ the habitat working (user 11-10: "despues quedaria como 1 casa sola funcional")
    private const double CycleS = 12, ScrubW = 300, LightW = 180, HeatW = 600, BaseW = 120;
    private const double O2PerKittenKgS = 0.84 / 86400, Co2PerKittenPpmS = 6.0 / 3600;      // a crew member: 0.84 kg O2 a day; CO2 rises ~6 ppm/h each in this volume unscrubbed

    /// <summary>A game saved with the ten years' CO2 (302 and 303): nobody can have breathed that out, it starts clean.</summary>
    internal static double SaneCo2(double ppm) => ppm > 100000 || !double.IsFinite(ppm) ? 400 : ppm;

    private static void HabStep(Site s, double dt, double clock)
    {
        Hab h = s.Hab!;
        // power: the solar arrays within 60 m share their output among the habitats they reach; the battery takes the difference
        double sun = SunFactor(s);
        h.Crew = KittensInside(s, out _);
        bool pressed = h.Kpa > 50;
        h.PowerUse = BaseW + (h.Lights ? LightW : 0) + (h.ScrubberOn && pressed ? ScrubW : 0) + (h.HeaterOn ? HeatW : 0) + (h.Airlock is 1 or 3 ? 900 : 0);
        // (the battery's balance is the grid's: BasePower.Step)
        bool powered = h.GridStoredJ > 1000 || h.PowerIn >= h.PowerUse;
        h.Powered = powered;
        // air: the crew breathes, the scrubber (powered) holds CO2 down, the bottles top the oxygen up
        if (pressed)
        {
            // on the game's clock, also under warp (dt stops at 30 s a frame: a month there cost them next to nothing, 12-25)
            h.O2Kg = Math.Max(0, h.O2Kg - h.Crew * O2PerKittenKgS * clock);
            h.Co2Ppm += h.Crew * Co2PerKittenPpmS * clock;
            if (powered && h.ScrubberOn) h.Co2Ppm += (400 - h.Co2Ppm) * Math.Min(1, clock / 600);
            double want = 0.3 * 70e3 / 101.3e3 * 1.3 * 95;          // ~25 kg of O2 in 95 m3 at 70 kPa, 30 %
            if (h.O2Kg < want && h.O2StoreKg > 0) { double add = Math.Min(Math.Min(want - h.O2Kg, h.O2StoreKg), 0.01 * clock); h.O2Kg += add; h.O2StoreKg -= add; }
        }
        h.TempC += ((powered && h.HeaterOn && pressed ? 21 : sun > 0.05 ? 40 : -60) - h.TempC) * Math.Min(1, dt / 3600);
        // the airlock: open to one side at a time; a cycle pumps down or up
        if (h.Airlock is 1 or 3)
        {
            h.CycleT += dt;
            if (h.CycleT >= CycleS) { h.Airlock = h.Airlock == 1 ? 2 : 0; h.CycleT = 0; }
        }
        double outerGoal = h.Airlock == 0 ? 1 : 0, innerGoal = h.Airlock == 2 ? 1 : 0;
        h.OuterOpen = Math.Clamp(h.OuterOpen + Math.Sign(outerGoal - h.OuterOpen) * dt / 1.5, 0, 1);
        h.InnerOpen = Math.Clamp(h.InnerOpen + Math.Sign(innerGoal - h.InnerOpen) * dt / 1.5, 0, 1);
        h.Status = !powered ? "NO POWER" : h.Co2Ppm > 5000 ? "CO2 HIGH" : h.O2StoreKg <= 0 && h.O2Kg < 15 ? "O2 LOW" : "NOMINAL";
    }

    /// <summary>The airlock works itself for the robots, as an operator would (user 11-10: two robots wanting opposite sides made it cycle back and
    /// forth and neither got through). Those in the chamber first: the side they want opened (the first one's, if they differ). An empty chamber: the one
    /// waiting longest outside or in the cabin gets its side opened. An opened door stays open at least 8 s (real) and never shuts on someone in the doorway.</summary>
    private static void AirlockForRobots(Site s)
    {
        Hab h = s.Hab!;
        double wall = Optimus.Clock;          // the robots' clock (game seconds under warp, Optimus.Working)
        if (h.Airlock is 1 or 3 || wall < h.AutoCycleAt) return;
        double hl = BaseCatalog.HalfLen, outerY = BaseCatalog.AlY + BaseCatalog.AlL / 2;
        int wantChamber = -1;                 // the side the chamber's first occupant wants (0 out, 2 in)
        bool inDoorway = false;
        (int side, double since)? waiting = null;
        foreach (Optimus.Bot b in Optimus.AllBots())
        {
            if (b.At != Optimus.Where.Out || b.Body is not KittenEva k || k.IsDisposed) continue;
            double3 p = s.ToLocal(Optimus.CcfOf(k));
            if (Math.Abs(p.X) < BaseCatalog.DoorW && (Math.Abs(p.Y - hl) < 0.7 || Math.Abs(p.Y - outerY) < 0.7)) inDoorway = true;
            if (b.Goal is not double3 g) { b.AirlockWait = 0; continue; }
            double3 q = s.ToLocal(g);
            int from = Zone(p), to = Zone(q);
            if (from == to || from < 0) { b.AirlockWait = 0; continue; }
            if (from == 1) { if (wantChamber < 0) wantChamber = to == 0 ? 0 : 2; continue; }
            // outside or in the cabin, wanting through: near its door, it waits for its side to open
            bool near = from == 0 ? (p - new double3(0, outerY, 0)).Length() < 5 : (p - new double3(0, hl, 0)).Length() < 5;
            if (!near) continue;
            if (b.AirlockWait <= 0) b.AirlockWait = wall;
            int side = from == 0 ? 0 : 2;
            if (waiting == null || b.AirlockWait < waiting.Value.since) waiting = (side, b.AirlockWait);
        }
        if (inDoorway) return;
        int target = wantChamber >= 0 ? wantChamber : waiting?.side ?? -1;
        if (target < 0 || h.Airlock == target) return;
        Cycle(s);
        h.AutoCycleAt = wall + 8;            // once open, held open a while for them to go through
        Log.Info($"Base: {s.Name}: airlock cycling to the {(target == 0 ? "surface" : "cabin")} for the robots ({(wantChamber >= 0 ? "someone in the chamber" : "someone waiting")})");
    }

    /// <summary>0 outside, 1 in the airlock, 2 in the cabin (local point).</summary>
    public static int Zone(double3 l)
    {
        if (Math.Abs(l.X) < BaseCatalog.RIn && l.Y > -BaseCatalog.HalfLen && l.Y < BaseCatalog.HalfLen) return 2;
        if (Math.Abs(l.X) < BaseCatalog.AlW / 2 && l.Y >= BaseCatalog.HalfLen && l.Y < BaseCatalog.HalfLen + BaseCatalog.AlL + 0.04) return 1;
        return 0;
    }

    /// <summary>Cycle the airlock: to the cabin side if open outside, to the outside if open to the cabin.</summary>
    public static void Cycle(Site s)
    {
        if (s.Hab is not Hab h || !s.Complete) return;
        if (h.Airlock == 0) { h.Airlock = 1; h.CycleT = 0; }
        else if (h.Airlock == 2) { h.Airlock = 3; h.CycleT = 0; }
    }

    /// <summary>The solar output factor the grid uses. At enormous warp (hours or years a frame) the Sun's place on each frame is a random moment
    /// of the day (11-17 test at x3,153,600,000: the cells melted and froze every 3 s, the grid day or night by luck): there each site's samples
    /// are averaged (each frame a new random moment: ~40 of them give the day's mean), so the grid sees its average day.</summary>
    private static readonly Dictionary<int, double> SunMean = new();
    private static bool _bigWarp;

    public static double SunPower(Site s)
    {
        double now = SunFactor(s);
        if (!_bigWarp) return now;
        double m = SunMean.TryGetValue(s.Id, out double v) ? v + (now - v) / 40 : now;
        SunMean[s.Id] = m;
        return m;
    }

    /// <summary>The Sun's strength farther out (1 about the Earth and the Moon): by the square of the distance; Mars' dust takes a quarter of what is left.</summary>
    internal static double SunFar(string body, double metres)
    {
        if (body is "Luna" or "Earth" || !(metres > 1e9)) return 1;
        double au = 1.496e11 / metres;
        return Math.Min(2, au * au) * (body == "Mars" ? 0.75 : 1);
    }

    public static double SunFactor(Site s)
    {
        try
        {
            if (BodyOf(s) is not Celestial body || !Universe.CurrentSystem!.All.TryGet("Sol", out Astronomical? sol) || sol == null) return 0.5;
            double3 sunCcf = body.GetPositionCceFromEcl(sol.GetPositionEcl()).Transform(body.GetCcf2Cce().Inverse()) - s.Origin;
            double el = double3.Dot(double3.Normalize(sunCcf), s.Up);
            return el < -0.02 ? 0 : (0.85 + 0.15 * Math.Max(0, el)) * SunFar(body.Id, sunCcf.Length());          // trackers face the Sun: near full output while it is up
        }
        catch { return 0.5; }
    }

    /// <summary>The Sun's direction in a site's frame (X right, Y forward, Z up), or null.</summary>
    public static double3? SunLocal(Site s)
    {
        try
        {
            if (BodyOf(s) is not Celestial body || !Universe.CurrentSystem!.All.TryGet("Sol", out Astronomical? sol) || sol == null) return null;
            double3 sunCcf = body.GetPositionCceFromEcl(sol.GetPositionEcl()).Transform(body.GetCcf2Cce().Inverse()) - s.Origin;
            return s.ToLocal(s.Origin + double3.Normalize(sunCcf));
        }
        catch { return null; }
    }

    public static List<Vehicle> Vehicles() { var l = new List<Vehicle>(); if (Universe.CurrentSystem == null) return l; foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>()) l.Add(v); return l; }

    public static Celestial? BodyOf(Site s) => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(s.Body, out Astronomical? a) ? a as Celestial : null;

    /// <summary>Kittens (not robots) inside a habitat's vault or airlock.</summary>
    public static int KittensInside(Site s, out List<KittenEva> list)
    {
        list = new List<KittenEva>();
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (v is not KittenEva k || k.IsDisposed || Optimus.Is(k)) continue;
            double3 l = s.ToLocal(Optimus.CcfOf(k));
            if (Math.Abs(l.X) < BaseCatalog.RIn && l.Y > -BaseCatalog.HalfLen && l.Y < BaseCatalog.HalfLen && l.Z < 3) list.Add(k);
        }
        return list.Count;
    }

    // ------------------------------------------------------------------ the ground: compacted pads, real for KSA's collisions
    /// <summary>KSA samples the ground here (its physics terrain blocks, our robots, the RTS ground pick): a pad, as far as it is done, raises it.</summary>
    private static void TerrainPostfix(Celestial __instance, double3 positionDirCcf, ref double __result)
    {
        if (RawTerrain) return;
        try
        {
            for (int i = 0; i < Sites.Count; i++)
            {
                Site s = Sites[i];
                if (!s.Bp.HasPad || s.PadProgress <= 0 || s.Body != __instance.Id) continue;
                double3 u = s.Up;
                double c = double3.Dot(positionDirCcf, u);
                if (c < 0.999999) { double ang = Math.Acos(Math.Min(1, c)); if (ang * __instance.MeanRadius > 130) continue; /* the banks and ramp reach the ground further out now (11-11) */ }
                double r = s.Origin.Length();
                double3 p = positionDirCcf * r;
                double3 d = p - s.Origin;
                double h = PadSurface(s, double3.Dot(d, s.Right), double3.Dot(d, s.Fwd));
                if (h > __result) __result = h;
            }
        }
        catch { }
    }

    /// <summary>The natural ground (BaseDraw samples it under its pad mesh).</summary>
    [ThreadStatic] public static bool RawTerrain;

    /// <summary>A pad's surface at a point of its frame (x, y from the site's origin), as a height over the mean radius; -inf off it. The physics and
    /// the drawn ground both come from here (11-10: "no separation between layers").</summary>
    public static double PadSurface(Site s, double x, double y)
    {
        double lx = x - s.Bp.PadCentre.X, ly = y - s.Bp.PadCentre.Y;
        double ox = Math.Max(0, Math.Abs(lx) - s.Bp.PadHalf.X), oy = Math.Max(0, Math.Abs(ly) - s.Bp.PadHalf.Y);
        if (s.Bp.PadRound)
        {
            double R = s.Bp.PadHalf.X, rr = Math.Sqrt(lx * lx + ly * ly);
            ox = 0;
            oy = Math.Max(0, rr - R);
        }
        double top = PadTopNow(s);
        double depth = top - s.PadLow + 0.3, berm = Berm(s);
        double dist = Math.Sqrt(ox * ox + oy * oy);
        double best = double.NegativeInfinity;
        // the banks and the ramp keep their slope until they meet the ground, wherever it is (11-11: they stopped at the depth under the pad's lowest
        // point - where the ground fell away beyond the pad they ended in a wall); under the ground they do not count (the physics takes the higher)
        double bank = depth / berm;                              // the bank's slope (1 in 1.6 at most)
        if (s.Bp.LandingPad && ly < 0 && Math.Abs(lx) < Blueprint.RampHalfW + 4 * berm && ox <= 0)
        {
            // the cargo ramp: 1 in RampRun down from the pad's edge, its sides falling as the banks do
            double run = RampRunFor(depth, berm);
            double R0 = s.Bp.PadRound ? Math.Sqrt(Math.Max(0, s.Bp.PadHalf.X * s.Bp.PadHalf.X - Math.Min(lx * lx, Blueprint.RampHalfW * Blueprint.RampHalfW))) : s.Bp.PadHalf.Y;
            double along = Math.Max(0, -ly - R0);
            if (along <= 3 * run + 10) best = top - depth * (along / run) - Math.Max(0, Math.Abs(lx) - Blueprint.RampHalfW) * bank;
            if (Math.Abs(lx) < Blueprint.RampHalfW) return best;
        }
        if (dist > 4 * berm + 10) return best;
        return Math.Max(best, top - dist * bank);
    }

    public static double PadTopNow(Site s) => s.PadLow + (s.PadTop - s.PadLow) * s.PadProgress;
    /// <summary>How far a pad's sloped side runs out: a round pad's is its cone (0.25 x its radius: tools/hls/blender/base_props.py BERM_RATIO).</summary>
    public static double Berm(Site s) => BermFor(s.Bp, PadTopNow(s) - s.PadLow + 0.3);

    /// <summary>A pad's sloped side for a fill this deep (m): a round pad's at least its cone (0.25 R), and never steeper than 1 in 1.6 (user 11-11:
    /// "más fácil adaptarlo a desniveles grandes" - a deep fill a gentle bank, not a wall).</summary>
    // 1 in 3 (18 deg) at most (11-11: at 1 in 1.6 - 32 deg - the Optimus could not walk up to the plant's rack)
    public static double BermFor(Blueprint bp, double depth) => bp.PadRound ? Math.Max(0.25 * bp.PadHalf.X, depth * 3.0) : Math.Max(0.8, depth * 3.0);

    /// <summary>A landing pad's cargo ramp's run: 1 in RampRun, at most 35 m (then steeper), never shorter than the bank.</summary>
    public static double RampRunFor(double depth, double berm) => Math.Max(berm, Math.Min(35, depth * Blueprint.RampRun));

    /// <summary>Points under a pad (its centre's frame offsets) to find its ground's highest and lowest: a round pad's inside its circle only
    /// (11-11: the square's corners, out of the pad, counted as relief).</summary>
    public static IEnumerable<double2> PadSamples(Blueprint bp, double step)
    {
        double2 hh = bp.PadHalf;
        for (double x = -hh.X; x <= hh.X + 1e-6; x += step)
            for (double y = -hh.Y; y <= hh.Y + 1e-6; y += step)
                if (!bp.PadRound || x * x + y * y <= hh.X * hh.X + 1e-6) yield return new double2(bp.PadCentre.X + x, bp.PadCentre.Y + y);
    }

    /// <summary>KSA keeps the ground it sampled (tiles); a pad changed: sampled again.</summary>
    private static void TerrainStepPrefix(PhysicsBubble __instance)
    {
        if (!_terrainDirty) return;
        _terrainDirty = false;
        BaseDraw.ForgetGround();
        try { __instance.TerrainGrid.Invalidate(); } catch { }
    }

    // ------------------------------------------------------------------ the habitat's walls (kittens and robots)
    private const double BodyR = 0.30;

    /// <summary>A closed habitat: who is inside stays inside (the vault's sides and ends, the airlock), who is outside stays outside, the doors let through
    /// only when open. Done on the bodies before each physics step (as the HLS cage's walls).</summary>
    private static void SimulatePrefix(ConstraintSim __instance)
    {
        if (Sites.Count == 0) return;
        try
        {
            var sim = __instance.Simulation;
            foreach (var kv in __instance.HandleToState)
            {
                if (kv.Value.ReadOnlyVehicle is not KittenEva) continue;
                BodyReference kb = sim.Bodies[kv.Key];
                if (!kb.Exists) continue;
                double3 abs = kv.Value.Origin.PositionBub + new double3(kb.Pose.Position.X, kb.Pose.Position.Y, kb.Pose.Position.Z);
                foreach (Site s in Sites)
                {
                    if (!s.Closed || (abs - s.Origin).LengthSquared() > 400) continue;
                    double3 l = s.ToLocal(abs);
                    if (l.Z > 3.4 || l.Z < -1.5) continue;
                    double3 n = Hold(s, l);
                    if (n.X == l.X && n.Y == l.Y) continue;
                    double3 na = s.ToCcf(new double3(n.X, n.Y, l.Z)) - kv.Value.Origin.PositionBub;
                    kb.Pose.Position = new System.Numerics.Vector3((float)na.X, (float)na.Y, (float)na.Z);
                    // no speed through the wall
                    double3 v = new(kb.Velocity.Linear.X, kb.Velocity.Linear.Y, kb.Velocity.Linear.Z);
                    double vx = double3.Dot(v, s.Right), vy = double3.Dot(v, s.Fwd);
                    if (n.X != l.X) v -= s.Right * vx;
                    if (n.Y != l.Y) v -= s.Fwd * vy;
                    kb.Velocity.Linear = new System.Numerics.Vector3((float)v.X, (float)v.Y, (float)v.Z);
                    kb.Awake = true;
                }
            }
            Solids.Constrain(__instance);        // every other wall, and the floors (12-23)
        }
        catch { }
    }

    /// <summary>Where a body at local l may be (local X, Y; Z unchanged).</summary>
    private static double3 Hold(Site s, double3 l)
    {
        double rIn = BaseCatalog.RIn, hl = BaseCatalog.HalfLen, alY0 = hl, alY1 = hl + BaseCatalog.AlL + 0.04, alHw = BaseCatalog.AlW / 2, dw = BaseCatalog.DoorW / 2 - 0.12;
        Hab h = s.Hab!;
        bool innerOpen = h.InnerOpen > 0.9 || !s.Complete, outerOpen = h.OuterOpen > 0.9 || !s.Complete;
        double vaultX = Math.Sqrt(rIn * rIn - 0.8 * 0.8) - BodyR;        // the arch at shoulder height
        bool inVault = Math.Abs(l.X) < rIn && l.Y > -hl - 0.1 && l.Y < hl;
        bool inLock = Math.Abs(l.X) < alHw + 0.05 && l.Y >= hl && l.Y < alY1 + 0.05;
        double3 n = l;
        if (inVault)
        {
            n.X = Math.Clamp(l.X, -vaultX, vaultX);
            if (n.Y < -hl + BodyR) n.Y = -hl + BodyR;
            if (n.Y > hl - BodyR && !(innerOpen && Math.Abs(l.X) < dw)) n.Y = hl - BodyR;
            if (n.Y > hl - BodyR && innerOpen && Math.Abs(l.X) < dw) n.X = Math.Clamp(l.X, -dw, dw);
            return n;
        }
        if (inLock)
        {
            n.X = Math.Clamp(l.X, -(alHw - BodyR), alHw - BodyR);
            bool atInner = l.Y < hl + BodyR, atOuter = l.Y > alY1 - BodyR;
            if (atInner && !(innerOpen && Math.Abs(l.X) < dw)) n.Y = hl + BodyR;
            if (atOuter && !(outerOpen && Math.Abs(l.X) < dw)) n.Y = alY1 - BodyR;
            if ((atInner && innerOpen || atOuter && outerOpen) && Math.Abs(l.X) < dw + 0.2) n.X = Math.Clamp(l.X, -dw, dw);
            return n;
        }
        // outside: kept off the shell (a box round the vault, the airlock's sides)
        double ex = rIn + 0.25 + BodyR, ey0 = -hl - 0.15 - BodyR;
        if (Math.Abs(l.X) < ex && l.Y > ey0 && l.Y < hl)
        {
            double dx = ex - Math.Abs(l.X), dy0 = l.Y - ey0;
            if (dx < dy0) n.X = Math.Sign(l.X == 0 ? 1 : l.X) * ex; else n.Y = ey0;
            return n;
        }
        double ax = alHw + 0.1 + BodyR, ay1 = alY1 + 0.1 + BodyR;
        if (Math.Abs(l.X) < ax && l.Y >= hl && l.Y < ay1)
        {
            if (outerOpen && Math.Abs(l.X) < dw && l.Y > alY1 - 0.2) return n;        // coming in through the open door
            double dx = ax - Math.Abs(l.X), dy = ay1 - l.Y;
            if (dx < dy) n.X = Math.Sign(l.X == 0 ? 1 : l.X) * ax; else n.Y = ay1;
        }
        return n;
    }

    /// <summary>For the robots' way-finding (Optimus.Steer): the buildings to walk round (local box, and its frame).</summary>
    public static IEnumerable<(Site s, double hx, double hy0, double hy1)> Obstacles()
    {
        foreach (Site s in Sites)
            if (s.Bp.Habitat && s.Stage >= s.StageIndex(st => st.Name == "Frame"))
                yield return (s, BaseCatalog.ROut + 0.3, -BaseCatalog.HalfLen - 0.3, BaseCatalog.HalfLen + BaseCatalog.AlL + 0.3);
    }

    public static void Apply(Harmony h)
    {
        try
        {
            h.Patch(AccessTools.Method(typeof(Celestial), nameof(Celestial.GetTerrainHeightFromDirCcf)), postfix: new HarmonyMethod(typeof(BaseWorld), nameof(TerrainPostfix)));
            h.Patch(AccessTools.Method(typeof(PhysicsBubble), "BeginBubbleTerrainStep"), prefix: new HarmonyMethod(typeof(BaseWorld), nameof(TerrainStepPrefix)));
            h.Patch(AccessTools.Method(typeof(ConstraintSim), "Simulate"), prefix: new HarmonyMethod(typeof(BaseWorld), nameof(SimulatePrefix)), postfix: new HarmonyMethod(typeof(Solids), nameof(Solids.SimulatePostfix)));
            BaseDraw.Apply(h);
            HabScreens.Apply(h);
        }
        catch (Exception ex) { Log.Error("Base: hooks failed", ex); }
    }

    // ------------------------------------------------------------------ saved with the game (StarAntSave's file)
    public sealed class SavedSite
    {
        public int Id { get; set; }
        public string Kind { get; set; } = "";
        public string Body { get; set; } = "";
        public double[] Origin { get; set; } = new double[3];
        public double[] Fwd { get; set; } = new double[3];
        public int Stage { get; set; }
        public int Priority { get; set; }
        public bool Paused { get; set; }
        public bool Demolish { get; set; }
        public List<bool[]> Done { get; set; } = new();
        public double PadTop { get; set; }
        public double PadLow { get; set; }
        public double PadProgress { get; set; }
        public int Zone { get; set; }
        public double ZoneHx { get; set; }
        public double ZoneHy { get; set; }
        public List<int[]> Slots { get; set; } = new();          // item, count
        public double[]? Hab { get; set; }                       // kpa, o2, co2, temp, o2store, battery, airlock, lights, scrubber, heater
        public double StoredJ { get; set; }
        public string PadName { get; set; } = "";
        public Dictionary<int, int>? Kit { get; set; }
    }

    public sealed class Saved
    {
        public List<SavedSite> Sites { get; set; } = new();
        public Dictionary<string, int[]> Racks { get; set; } = new();
        public bool DebugFree { get; set; }
        public bool DebugInstant { get; set; }
        public bool AutoDeploy { get; set; } = true;
        public int NextId { get; set; } = 1;
        public List<BasePower.SavedCable> Cables { get; set; } = new();
        public double? CableSpareM { get; set; }
        public MiningWorld.Saved? Mining { get; set; }
        public BaseFluids.Saved? Fluids { get; set; }
        public Dictionary<int, int> Store { get; set; } = new();
        public int Stow { get; set; }
        /// <summary>The crates kept off the grid, about to be moved (CrateLink).</summary>
        public List<string>? Unplugged { get; set; }
    }

    private static double[] A(double3 v) => new[] { v.X, v.Y, v.Z };
    private static double3 V(double[] a) => new(a[0], a[1], a[2]);

    public static Saved Save()
    {
        var f = new Saved { Racks = new Dictionary<string, int[]>(Racks), DebugFree = DebugFree, DebugInstant = DebugInstant, AutoDeploy = AutoDeploy, NextId = NextId, Cables = BasePower.Save(), CableSpareM = BasePower.SpareM + BaseJobs.Jobs.Sum(j => j.RestLeft), Mining = MiningWorld.Save(), Fluids = BaseFluids.Save(), Store = Store.Where(kv => kv.Value > 0).ToDictionary(kv => (int)kv.Key, kv => kv.Value) };
        f.Stow = (int)Warehouse.Mode;
        f.Unplugged = CrateLink.Unplugged.ToList();
        foreach (var (it, n) in BaseJobs.InHand()) f.Store[(int)it] = f.Store.GetValueOrDefault((int)it) + n;
        foreach (Site s in Sites)
        {
            var r = new SavedSite
            {
                Id = s.Id, Kind = s.Kind, Body = s.Body, Origin = A(s.Origin), Fwd = A(s.Fwd), Stage = s.Stage, Priority = s.Priority, Paused = s.Paused, Demolish = s.Demolish,
                Done = s.Elements.Select(e => e.Select(x => x.Done).ToArray()).ToList(), PadTop = s.PadTop, PadLow = s.PadLow, PadProgress = s.PadProgress,
                Zone = (int)s.Zone, ZoneHx = s.ZoneHx, ZoneHy = s.ZoneHy, Slots = s.Slots.Select(x => new[] { (int)x.Item, x.Count }).ToList(), StoredJ = s.StoredJ, PadName = s.PadName,
                Kit = s.Kit?.Where(kv => kv.Value > 0).ToDictionary(kv => (int)kv.Key, kv => kv.Value),
            };
            if (s.Hab is Hab h) r.Hab = new[] { h.Kpa, h.O2Kg, h.Co2Ppm, h.TempC, h.O2StoreKg, h.BatteryJ, h.Airlock, h.Lights ? 1 : 0, h.ScrubberOn ? 1 : 0, h.HeaterOn ? 1 : 0 };
            f.Sites.Add(r);
        }
        return f;
    }

    public static void ResetForLoad()
    {
        Clock.Reset();
        CabinAir.Reset();
        HlsLights.ResetClock();
        BaseJobs.Reset();
        BasePower.Reset();
        MiningWorld.Reset();
        BaseFluids.Reset();
        Sites.Clear();
        Racks.Clear();
        Store.Clear();
        Warehouse.Forget();
        CrateLink.Reset();
        Solids.Reset();
        Tutorial.Reset();
        NextId = 1;
        _terrainDirty = true;
    }

    public static void Load(Saved? f)
    {
        Clock.Reset(); CabinAir.Reset(); HlsLights.ResetClock();         // the clocks start here (MiningWorld's too, in its Reset): the jump to this game's date is not time gone by
        if (f == null) return;
        DebugFree = f.DebugFree; DebugInstant = f.DebugInstant; AutoDeploy = f.AutoDeploy; NextId = f.NextId;
        MiningWorld.Load(f.Mining);
        BaseFluids.Load(f.Fluids, id => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(id, out Astronomical? ab) ? ab as Celestial : null,
            sid => f.Sites.FirstOrDefault(x => x.Id == sid)?.Body ?? "");
        // a robot comes back from a save with empty hands (Optimus.LoadAll): every tool is on its rack again. Taken as saved, what the robots held was lost at each
        // load: base5 came back with 0 of 6 welders and 1 of 8 drivers, and the robot factory waited for "no free E-beam welder" for ever (12-25)
        foreach (string k in f.Racks.Keys) Racks[k] = BaseCatalog.Tools.Select(t => t.PerCrate).ToArray();
        Store.Clear();
        if (f.Store != null) foreach (var (k, v) in f.Store) Store[(Item)k] = v;
        Warehouse.Mode = (Warehouse.Stow)Math.Clamp(f.Stow, 0, 2);
        foreach (SavedSite r in f.Sites)
        {
            Blueprint? bp = r.Kind == "zone" ? BaseCatalog.Zone(r.ZoneHx, r.ZoneHy) : r.Kind == "pipe" ? BaseFluids.PipeBlueprint(r.Id) : BaseCatalog.Blueprints.GetValueOrDefault(r.Kind);
            if (bp == null) continue;
            var s = new Site
            {
                Id = r.Id, Kind = r.Kind, Body = r.Body, Origin = V(r.Origin), Fwd = V(r.Fwd), Stage = r.Stage, Priority = r.Priority, Paused = r.Paused, Demolish = r.Demolish, Bp = bp,
                PadTop = r.PadTop, PadLow = r.PadLow, PadProgress = r.PadProgress, Zone = (ZoneKind)r.Zone, ZoneHx = r.ZoneHx, ZoneHy = r.ZoneHy, StoredJ = r.StoredJ, PadName = r.PadName ?? "",
            };
            // a charging pad saved before it had its Ground stage (11-12: Survey, Pad): the Ground stage put in as done, the stage after it moved on one
            var done = r.Done;
            if (r.Kind == "charger" && done.Count == bp.Stages.Count - 1 && done.Count >= 1)
            {
                done = new List<bool[]>(done);
                done.Insert(1, Enumerable.Repeat(true, bp.Stages[1].Elements.Count).ToArray());
                if (s.Stage >= 1) s.Stage++;
            }
            for (int i = 0; i < bp.Stages.Count; i++)
            {
                var els = bp.Stages[i].Elements.Select(_ => new Element()).ToArray();
                if (i < done.Count) for (int j = 0; j < els.Length && j < done[i].Length; j++) els[j].Done = done[i][j];
                s.Elements.Add(els);
            }
            if (s.Kind == ColonyKit.BpId)
            {
                s.Kit = (r.Kit ?? new()).ToDictionary(kv => (Item)kv.Key, kv => kv.Value);
                ColonyKit.MakeSlots(s);
                for (int i = 0; i < s.Slots.Count && i < r.Slots.Count; i++) { s.Slots[i].Item = (Item)r.Slots[i][0]; s.Slots[i].Count = r.Slots[i][1]; }
            }
            if (s.Kind is "zone" or "plant" or "printer" or "refinery_t2" or "drill_t1" or "drill_t2" or "splitter" or "fuel_plant" or "nuke_t4" or "fridge")
            {
                if (s.Kind == "zone") MakeSlots(s); else MiningWorld.MakeSlotsFor(s);
                for (int i = 0; i < s.Slots.Count && i < r.Slots.Count; i++) { s.Slots[i].Item = (Item)r.Slots[i][0]; s.Slots[i].Count = r.Slots[i][1]; }
            }
            if (r.Demolish)
            {
                // the yard with the parts taken off so far
                int had = s.Slots.Count;
                Dismantle.AddYard(s);
                for (int i = had; i < s.Slots.Count && i < r.Slots.Count; i++) { s.Slots[i].Item = (Item)r.Slots[i][0]; s.Slots[i].Count = r.Slots[i][1]; }
            }
            if (bp.Habitat)
            {
                var h = new Hab();
                if (r.Hab is { Length: >= 10 } a)
                {
                    h.Kpa = a[0]; h.O2Kg = a[1]; h.Co2Ppm = SaneCo2(a[2]); h.TempC = a[3]; h.O2StoreKg = a[4]; h.BatteryJ = a[5]; h.Airlock = (int)a[6];
                    h.Lights = a[7] > 0; h.ScrubberOn = a[8] > 0; h.HeaterOn = a[9] > 0;
                    h.OuterOpen = h.Airlock == 0 ? 1 : 0; h.InnerOpen = h.Airlock == 2 ? 1 : 0;
                }
                s.Hab = h;
            }
            Sites.Add(s);
        }
        _terrainDirty = true;
        BasePower.Load(f.Cables, f.CableSpareM);
        foreach (string id in f.Unplugged ?? new()) CrateLink.Unplugged.Add(id);
        Log.Info($"Base: {Sites.Count} site(s) back as saved, {BasePower.Cables.Count} cable(s)");
        _levelAt = Environment.TickCount64 + 4000;
    }
}
