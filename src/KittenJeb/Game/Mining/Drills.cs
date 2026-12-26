using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>The material a drill works for (its slider): the seams it follows, its magnets and its sorter set for it.</summary>
internal enum Mat { Iron, Titanium, Aluminium, Water }

/// <summary>Where everything stands on a drill's pad (tools/hls/blender/drill_props.py; site frame, the hole at the origin).</summary>
internal static class DrillLayout
{
    // T1
    public static readonly double2 T1Pad = new(0.7, 0), T1PadHalf = new(3.8, 2.6), T1Bin = new(2.0, 0), T1Power = new(-1.95, 1.45), T1Water = new(-1.95, -0.10), T1Disp = new(-1.95, -1.55),
        T1Junction = new(-0.85, 1.95), T1Port = new(-2.75, -0.10), T1Slot = new(-0.80, -2.15), T1Load = new(3.35, 0.15), T1Chute = new(3.35, 0);
    public const double T1HeadLow = 0.95, T1HeadHigh = 3.55, T1ChuteZ = 0.95;
    // T2
    public static readonly double2 T2Pad = new(2.1, 0), T2PadHalf = new(7.3, 4.4), T2Elev = new(2.95, 0), T2Silo = new(5.1, 0), T2Power = new(-3.75, 2.1), T2Water = new(-3.75, -1.1),
        T2Disp = new(-3.75, -2.95), T2Junction = new(-1.7, 3.3), T2Port = new(-5.35, -1.1), T2Slot = new(-2.55, -3.7), T2Load = new(8.0, 0.85), T2Chute = new(8.0, 0);
    public const double T2HeadLow = 2.0, T2HeadHigh = 8.5, T2ChuteZ = 3.1;
    // the water splitter
    public static readonly double2 SpPad = new(0, -0.35), SpPadHalf = new(3.7, 2.9), SpFeed = new(-2.05, 0.15), SpStack = new(-0.30, 0.10), SpGas = new(1.05, 0.10), SpCold = new(1.98, 0.10),
        SpJunction = new(0, 2.05);
    public static readonly double2[] SpDisp = { new(-1.75, -2.25), new(0.15, -2.25), new(2.05, -2.25) };
    public static readonly double2[] SpSlot = { new(-0.80, -3.0), new(1.10, -3.0), new(3.00, -3.0) };
    /// <summary>The bottle on a dispenser's cradle, from the dispenser.</summary>
    public static readonly double3 Cradle = new(-0.04, -0.20, 0.08);
}

/// <summary>
/// The surface drills T1 and T2, the core holes they stand on, and the water splitter (user 12-23, docs/DRILLS.md):
/// - a kitten takes a deep CORE with the lunar drill (SciGames.Core): the hole is marked, and a drill can only be built on such a hole;
/// - the core is STUDIED in a habitat or the science module (SciGames.Assay): only then are the ground's exact numbers known here;
/// - the drill brings up everything the ground holds, richer than an excavator's scoop (it sorts the stones out and works the deep, undisturbed
///   seams) and all the ice under it. Its SLIDER gives one material up to half of the output: each step adds less of it and costs more of the rest;
/// - the ore waits in its own bin for the mini haulers (T1) or the haul trucks (T2); the ice goes to its water tank: out by the pipe, or in bottles;
/// - the SPLITTER turns water into liquid oxygen and liquid hydrogen (electrolysis), each with its pipe and its bottle dispenser.
/// </summary>
internal static class Drills
{
    // ------------------------------------------------------------------ the core holes
    public sealed class Spot
    {
        public int Id;
        public string Body = "";
        public double3 At;                    // CCF, on the ground
        public double Quality;                // how well the core was taken (0-1)
        public bool Studied;
        public Comp C;                        // the ground here (known to the player once studied)
        public string Name => $"Core {Id}";
    }

    public static readonly List<Spot> Spots = new();
    public static int NextSpot = 1;
    public const double SnapM = 9;

    public static bool IsDrill(string bp) => bp is "drill_t1" or "drill_t2";
    public static bool IsT2(Site s) => s.Bp.Id == "drill_t2";

    /// <summary>A kitten's core came out whole: its hole marked for good.</summary>
    public static Spot Cored(Celestial body, double3 at, double quality)
    {
        double3 g = MiningWorld.Ground(body, at);
        var sp = new Spot { Id = NextSpot++, Body = body.Id, At = g, Quality = quality, C = Geology.At(body, double3.Normalize(g)) };
        Spots.Add(sp);
        Log.Info(FormattableString.Invariant($"Drills: {sp.Name} taken (quality {quality * 100:0} %)"));
        return sp;
    }

    public static Spot? ById(int id) => Spots.FirstOrDefault(x => x.Id == id);

    /// <summary>The core studied: the exact numbers of its ground are known from now on.</summary>
    public static void Study(int id)
    {
        if (ById(id) is not Spot sp) return;
        sp.Studied = true;
        Log.Info($"Drills: {sp.Name} studied: {Numbers(sp)}");
        BaseUi.Say($"{sp.Name} studied: {Numbers(sp)}");
    }

    public static string Numbers(Spot sp)
    {
        Mix m = Yield(sp.C, false, Mat.Iron, 0);
        return FormattableString.Invariant($"iron {(m.FeO + m.Fe) * 100:0.0} %, titanium oxide {m.TiO2 * 100:0.0} %, alumina {m.Al * 100:0.0} %, water {m.H2O * 100:0.0} %");
    }

    public static Site? DrillOn(Spot sp) => Sites.FirstOrDefault(s => IsDrill(s.Bp.Id) && Of(s) is Drill d && d.SpotId == sp.Id);

    /// <summary>The nearest free core hole within SnapM (null: a drill cannot go here).</summary>
    public static Spot? FreeSpot(Celestial body, double3 at)
    {
        Spot? best = null;
        double bd = SnapM;
        foreach (Spot sp in Spots)
        {
            if (sp.Body != body.Id || DrillOn(sp) != null) continue;
            double d = (sp.At - at).Length();
            if (d < bd) { bd = d; best = sp; }
        }
        return best;
    }

    public static string WhyNot(Celestial body)
    {
        if (!Spots.Any(x => x.Body == body.Id)) return "a drill needs a core hole first: a kitten takes a deep core with the lunar drill";
        return Spots.Any(x => x.Body == body.Id && DrillOn(x) == null) ? "drills only go on a core hole: point at a marked one" : "every core hole has its drill: take another core";
    }

    // ------------------------------------------------------------------ what comes up
    /// <summary>A drill's output: the share of each species in what it brings up (0-1), and how much of it an hour (kg, at full power).</summary>
    public struct Mix
    {
        public double FeO, TiO2, Al, Fe, H2O, KgH;
        public readonly double Of(Mat m) => m switch { Mat.Iron => FeO + Fe, Mat.Titanium => TiO2, Mat.Aluminium => Al, _ => H2O };
        /// <summary>kg an hour of the finished material in it: iron, titanium, aluminium metal, or water.</summary>
        public readonly double Metal(Mat m) => KgH * (m switch { Mat.Iron => FeO * 55.85 / 71.84 + Fe, Mat.Titanium => TiO2 * 47.87 / 79.87, Mat.Aluminium => Al * 53.96 / 101.96, _ => H2O });
        public readonly double Silicon => KgH * Al / 0.366 * 0.202;
    }

    public const double T1KgH = 500, T2KgH = 24000;
    public static double RateKgH(bool t2) => t2 ? T2KgH : T1KgH;
    /// <summary>A drill reaches 10 m (T1) or 30 m (T2): the ice an excavator's scoop never gets to.</summary>
    private static double DepthM(bool t2) => t2 ? 30 : 10;
    private const double Rich = 1.35, RichAl = 1.08, IceBonus = 1.5, MaxTimes = 8;
    private static double Cap(Mat m) => m switch { Mat.Titanium => 0.42, Mat.Aluminium => 0.345, _ => 0.50 };     // no ore is richer than its own mineral (ilmenite, plagioclase)

    /// <summary>The slider (s 0-1): the chosen material goes from its natural share to at most half of the output (8 times richer at most), fast at
    /// first and slower and slower; the others are lost faster and faster. At 0 the ground as it is.</summary>
    public static Mix Yield(Comp c, bool t2, Mat boost, double s)
    {
        s = Math.Clamp(s, 0, 1);
        Comp d = Geology.AtDepth(c, 2);
        double ice = d.H2O <= 0 ? 0 : d.H2O / 100 * IceBonus * Math.Clamp((DepthM(t2) - c.IceTop) / DepthM(t2), 0, 1);
        double feo = d.FeO / 100 * Rich, fe = d.FeMetal / 100 * Rich, ti = d.TiO2 / 100 * Rich, al = Math.Min(0.33, d.Al2O3 / 100 * RichAl);
        double t = boost switch { Mat.Iron => feo + fe, Mat.Titanium => ti, Mat.Aluminium => al, _ => ice };
        double max = Math.Max(t, Math.Min(Cap(boost), t * MaxTimes));
        double T = t + (max - t) * (1 - Math.Pow(1 - s, 1.5)), keep = 1 - 0.88 * Math.Pow(s, 1.3);
        double k = t > 1e-9 ? T / t : 1;
        double kFe = boost == Mat.Iron ? k : keep, kTi = boost == Mat.Titanium ? k : keep, kAl = boost == Mat.Aluminium ? k : keep, kW = boost == Mat.Water ? k : keep;
        feo *= kFe; fe *= kFe; ti *= kTi; al *= kAl; ice *= kW;
        // titanium comes as ilmenite: the iron bound in it comes too
        feo = Math.Max(feo, 0.9 * ti);
        double Minerals() => ti / 0.526 + Math.Max(0, feo - 0.9 * ti) + fe + al / 0.366 + ice;
        double over = Minerals();
        if (over > 0.98)
        {
            // more than the rock can hold: the others give way
            double own = boost switch { Mat.Iron => feo + fe, Mat.Titanium => ti / 0.526, Mat.Aluminium => al / 0.366, _ => ice };
            double f = Math.Clamp((0.98 - own) / Math.Max(1e-6, over - own), 0, 1);
            if (boost != Mat.Iron) { fe *= f; feo = Math.Max(feo * f, 0.9 * ti); }
            if (boost != Mat.Titanium) ti *= f;
            if (boost != Mat.Aluminium) al *= f;
            if (boost != Mat.Water) ice *= f;
        }
        // the rest of the kilo is barren rock: the tonnes brought up are always the same, so the chosen share is never over its half (user 12-23)
        const double total = 1;
        return new Mix { FeO = feo / total, Fe = fe / total, TiO2 = ti / total, Al = al / total, H2O = ice / total, KgH = RateKgH(t2) * total };
    }

    // ------------------------------------------------------------------ the drills
    /// <summary>A bottle dispenser: bottles asked for, one filled at a time, set down beside it for the robots (or handed to a kitten).</summary>
    public sealed class Disp
    {
        public Item Bottle;
        public int Want;
        public double Fill;                    // 0-1 of the bottle on the cradle
        public bool Auto;                      // keeps filling while there is something to fill
        public int Filled;
        public bool Busy => Want > 0 || Auto || Fill > 0;
    }

    public const double FillS = 12;
    public static double KgOf(Item b) => b switch { Item.WaterBottle => MiningWorld.WaterPerBottle, Item.O2Bottle => MiningWorld.O2PerBottle, _ => MiningWorld.H2PerBottle };

    /// <summary>One dispenser for dt real seconds from a store of kg: true when it took a bottle's fill.</summary>
    private static void StepDisp(Site s, Disp d, int slot, ref double store, double dt)
    {
        if (s.Slots.Count <= slot) MiningWorld.MakeSlotsFor(s);
        double per = KgOf(d.Bottle);
        if (d.Fill <= 0)
        {
            if (d.Want <= 0 && !d.Auto || store < per) return;
            store -= per;
            d.Fill = 1e-6;
        }
        if (d.Fill < 1) { d.Fill = Math.Min(1, d.Fill + dt / FillS); return; }
        // full: set down beside it, as far as its place takes (the robots carry them to the stockpiles)
        Slot sl = s.Slots[slot];
        if (sl.Item != Item.None && sl.Item != d.Bottle || sl.Count + sl.Incoming >= BaseCatalog.Of(d.Bottle).PerSlot) return;
        sl.Item = d.Bottle;
        sl.Count++;
        d.Fill = 0;
        d.Filled++;
        if (d.Want > 0) d.Want--;
    }

    /// <summary>A kitten takes a bottle straight from a store (its hands on the valve): false if there is not enough for one.</summary>
    public static bool TakeBottle(Site s, Item bottle)
    {
        double per = KgOf(bottle);
        if (Of(s) is Drill d && bottle == Item.WaterBottle) { if (d.WaterKg < per) return false; d.WaterKg -= per; return true; }
        if (SplitterOf(s) is not Splitter p) return false;
        switch (bottle)
        {
            case Item.WaterBottle: if (p.FeedKg < per) return false; p.FeedKg -= per; return true;
            case Item.O2Bottle: if (p.O2Kg < per) return false; p.O2Kg -= per; return true;
            default: if (p.H2Kg < per) return false; p.H2Kg -= per; return true;
        }
    }

    public static double StoreOf(Site s, Item bottle) => Of(s) is Drill d ? d.WaterKg : SplitterOf(s) is Splitter p ? bottle == Item.WaterBottle ? p.FeedKg : bottle == Item.O2Bottle ? p.O2Kg : p.H2Kg : 0;

    public sealed class Drill
    {
        public int SiteId, SpotId;
        public Mat Boost = Mat.Iron;
        public double Slider;
        public bool On = true;
        // the bin (kg of each species)
        public double BinKg, FeO, TiO2, Al, Fe, H2O;
        public double WaterKg, WaterMadeKg, PipedKg, BroughtKg, TakenKg;
        public double RateKgH, WaterKgH, PipeKgH;
        public string Status = "";
        public bool Running;
        public readonly Disp Water = new() { Bottle = Item.WaterBottle };
        // drawn: the head's place on its mast (0 low - 1 high), going down or being drawn up for the next pipe, the strings' turn
        public double Head = 1, Spin;
        public bool Up;
        // the mix, worked out again when the slider moves
        internal Mix MixNow; internal double MixS = -1; internal Mat MixB; internal int MixSpot = -1;
    }

    public static readonly Dictionary<int, Drill> All = new();
    public static Drill? Of(Site s) => IsDrill(s.Bp.Id) ? (All.TryGetValue(s.Id, out Drill? d) ? d : All[s.Id] = new Drill { SiteId = s.Id }) : null;

    public static double BinCap(bool t2) => t2 ? 30000 : 1500;
    public static double WaterCap(bool t2) => t2 ? 3000 : 250;
    public static double PowerW(bool t2) => t2 ? 260000 : 15000;
    /// <summary>What it puts into a hauler or a truck (kg/s).</summary>
    public static double LoadKgS(bool t2) => t2 ? 200 : 15;

    public static Mix MixOf(Site s, Drill d)
    {
        if (d.MixS != d.Slider || d.MixB != d.Boost || d.MixSpot != d.SpotId)
        {
            Comp c = ById(d.SpotId)?.C ?? (BodyOf(s) is Celestial b ? Geology.At(b, double3.Normalize(s.Origin)) : default);
            d.MixNow = Yield(c, IsT2(s), d.Boost, d.Slider);
            d.MixS = d.Slider; d.MixB = d.Boost; d.MixSpot = d.SpotId;
        }
        return d.MixNow;
    }

    /// <summary>Placed (BaseUi): the hole it stands on.</summary>
    public static void OnPlaced(Site s, Spot sp) { Of(s)!.SpotId = sp.Id; MiningWorld.MakeSlotsFor(s); Log.Info($"Drills: {s.Name} placed on {sp.Name}"); }

    /// <summary>Nothing in its bin and nothing coming: no use waiting under it.</summary>
    public static bool Dry(Site s) => Of(s) is not Drill d || !s.Complete || d.BinKg < 1 && !d.Running;

    public static double DemandW(Site s)
    {
        if (!s.Complete) return 0;
        if (Of(s) is Drill d)
        {
            bool t2 = IsT2(s);
            return d.On && d.BinKg < BinCap(t2) - 1 ? PowerW(t2) : 600;
        }
        if (SplitterOf(s) is Splitter p) return p.On && p.FeedKg > 0.05 && !p.Stuck ? Splitter.Modes[p.Mode].w : 500;
        return 0;
    }

    /// <summary>The Optimus' and the plant's clock as MiningWorld runs it: real, what is simulated this frame; clock, all of the game time passed.</summary>
    public static void Update(double real, double clock)
    {
        if (clock <= 0) return;
        foreach (Site s in Sites)
        {
            if (Of(s) is Drill d) StepDrill(s, d, real, clock);
            else if (SplitterOf(s) is Splitter p) StepSplitter(s, p, real, clock);
        }
    }

    private static void StepDrill(Site s, Drill d, double real, double clock)
    {
        d.Running = false; d.RateKgH = d.WaterKgH = d.PipeKgH = 0;
        if (!s.Complete) { d.Status = "being built"; return; }
        bool t2 = IsT2(s);
        double sup = MiningWorld.SupplyOf(s);
        double room = BinCap(t2) - d.BinKg;
        if (d.On && sup > 0.03 && room > 1)
        {
            Mix m = MixOf(s, d);
            // its own water goes to the tank; what the tank has no room for stays in the ore
            double kg = Math.Min(m.KgH / 3600 * sup * real, room / Math.Max(0.05, 1 - m.H2O));
            // at high warp the rest of the clock: its bin filled, and what the haulers would have carried off (CatchUp gives the refinery that ore)
            double more = clock > real ? Math.Min(m.KgH / 3600 * sup, WarpKgH(s) / 3600) * (clock - real) : 0;
            double fill = clock > real ? Math.Max(0, Math.Min(m.KgH / 3600 * sup * (clock - real) - more, room - kg)) : 0;
            double water = (kg + more + fill) * m.H2O, w = Math.Min(water, Math.Max(0, WaterCap(t2) - d.WaterKg) + (BaseFluids.PortConnected(s, 0) ? 15 * clock : 0));
            d.WaterKg += w; d.WaterMadeKg += w;
            double wet = water > 1e-12 ? 1 - w / water : 0;
            double ore = kg + fill;
            d.FeO += ore * m.FeO; d.TiO2 += ore * m.TiO2; d.Al += ore * m.Al; d.Fe += ore * m.Fe; d.H2O += ore * m.H2O * wet;
            d.BinKg += ore * (1 - m.H2O * (1 - wet));
            d.BroughtKg += kg + more + fill;
            d.RateKgH = m.KgH * sup; d.WaterKgH = m.KgH * m.H2O * sup;
            d.Running = true;
            // drawn: 90 s down with the bit, 9 s up for the next pipe
            if (d.Up) { d.Head += real / 9; if (d.Head >= 1) { d.Head = 1; d.Up = false; } }
            else { d.Head -= real / 90 * sup; if (d.Head <= 0) { d.Head = 0; d.Up = true; } }
            d.Spin = (d.Spin + real * (t2 ? 5.0 : 9.0) * sup) % (2 * Math.PI);
        }
        // the water: down the pipe first, else it waits for bottles
        if (d.WaterKg > 0 && BaseFluids.PortConnected(s, 0))
        {
            double off = BaseFluids.Offer(s, 0, Fluid.Water, d.WaterKg, clock);
            d.WaterKg -= off; d.PipedKg += off;
            d.PipeKgH = clock > 0 ? off / clock * 3600 : 0;
        }
        d.WaterKg = Math.Min(d.WaterKg, WaterCap(t2));
        StepDisp(s, d.Water, 0, ref d.WaterKg, Math.Min(clock, 60));
        d.Status = !d.On ? "STOPPED (player)"
            : sup <= 0.03 ? "NO POWER: cable its junction to the grid"
            : !d.Running ? $"BIN FULL ({d.BinKg / 1000:0.0} t): waiting for {(t2 ? "a haul truck" : "a mini hauler")}"
            : $"DRILLING {d.RateKgH:0} kg/h{(sup < 0.99 ? $" (power {sup * 100:0} %)" : "")}, {d.BinKg / 1000:0.00} of {BinCap(t2) / 1000:0.0} t in the bin";
    }

    /// <summary>Ore out of a drill's bin into a hauler or a truck.</summary>
    public static void LoadFrom(Drill d, MiningMachines.Machine m, double kg)
    {
        if (d.BinKg <= 0 || kg <= 0) return;
        double f = Math.Min(1, kg / d.BinKg), k = d.BinKg * f;
        m.LoadKg += k; m.LFeO += d.FeO * f; m.LTiO2 += d.TiO2 * f; m.LAl += d.Al * f; m.LFe += d.Fe * f; m.LH2O += d.H2O * f;
        d.BinKg -= k; d.FeO -= d.FeO * f; d.TiO2 -= d.TiO2 * f; d.Al -= d.Al * f; d.Fe -= d.Fe * f; d.H2O -= d.H2O * f;
        d.TakenKg += k;
    }

    // ------------------------------------------------------------------ at high warp (CatchUp)
    /// <summary>What this drill's haulers can carry off an hour (kg): their loads over the round trip to the refinery, a fifth of the time charging.</summary>
    public static double HaulKgH(Site s)
    {
        bool t2 = IsT2(s);
        string kind = t2 ? "truck" : "hauler";
        int n = MiningMachines.All.Count(m => m.Kind == kind && m.Body == s.Body && !m.Hold && (m.Pos - s.Origin).Length() < 3000);
        if (n == 0 || RefineryOf(s) is not Site r) return 0;
        int loaders = Sites.Count(x => x.Bp.Id == s.Bp.Id && x.Complete && x.Body == s.Body) + (t2 ? MiningMachines.All.Count(m => m.Kind == "bwe" && m.Body == s.Body) : 0);
        double cap = t2 ? MiningMachines.TruckCapKg : MiningMachines.HaulerCapKg, v = t2 ? MiningMachines.TruckSpeed : MiningMachines.HaulerSpeed;
        double trip = 2 * 1.2 * (r.Origin - s.Origin).Length() / v + cap / LoadKgS(t2) + 90;
        return 0.8 * 3600 * cap / trip * n / Math.Max(1, loaders);
    }

    /// <summary>The refinery its ore goes to: as the haulers choose it.</summary>
    public static Site? RefineryOf(Site s) => Sites.Where(r => r.Body == s.Body && r.Bp.Id is "plant" or "refinery_t2" && MiningWorld.StageBuilt(r, "Receiving"))
        .OrderBy(r => (r.Origin - s.Origin).Length() + (r.Bp.Id == "refinery_t2" ? 0 : 300)).FirstOrDefault();

    public static double WarpKgH(Site s)
    {
        if (Of(s) is not Drill d || !s.Complete || !d.On) return 0;
        return Math.Min(MixOf(s, d).KgH * MiningWorld.SupplyOf(s), HaulKgH(s));
    }

    /// <summary>The ore the drills send this refinery an hour (kg), for the time the real simulation does not cover.</summary>
    public static double FeedKgH(Site refinery) => Sites.Where(s => IsDrill(s.Bp.Id) && s.Complete && RefineryOf(s) == refinery).Sum(WarpKgH);

    // ------------------------------------------------------------------ the water splitter
    public sealed class Splitter
    {
        public int SiteId;
        public bool On = true, Vent;
        public int Mode;                       // 0 eco, 1 normal, 2 max
        public double FeedKg, O2Kg, H2Kg, SplitKg, O2Piped, H2Piped, VentedKg;
        public double RateKgH;
        public bool Stuck;
        public string Status = "";
        public readonly Disp[] Disps = { new() { Bottle = Item.WaterBottle }, new() { Bottle = Item.O2Bottle }, new() { Bottle = Item.H2Bottle } };
        public const double FeedCap = 600, O2Cap = 500, H2Cap = 60;
        /// <summary>Electrolysis (~4.5 kWh a kg of water) and making the two liquids cold: 5 kWh a kg.</summary>
        public static readonly (string name, double kgH, double w)[] Modes = { ("ECO", 10, 50000), ("NORMAL", 30, 150000), ("MAX", 80, 400000) };
    }

    public static readonly Dictionary<int, Splitter> Splitters = new();
    public static Splitter? SplitterOf(Site s) => s.Bp.Id == "splitter" ? (Splitters.TryGetValue(s.Id, out Splitter? p) ? p : Splitters[s.Id] = new Splitter { SiteId = s.Id }) : null;
    public const double O2Share = 15.999 / 18.015, H2Share = 1 - O2Share;

    /// <summary>Water offered on the pipe network: into its feed tank (BaseFluids.Offer).</summary>
    public static double TakeWater(Site s, double kg)
    {
        if (!s.Complete || SplitterOf(s) is not Splitter p) return 0;
        double k = Math.Min(kg, Splitter.FeedCap - p.FeedKg);
        if (k <= 0) return 0;
        p.FeedKg += k;
        return k;
    }

    private static void StepSplitter(Site s, Splitter p, double real, double clock)
    {
        p.RateKgH = 0;
        if (!s.Complete) { p.Status = "being built"; return; }
        double sup = MiningWorld.SupplyOf(s);
        // in slices of 10 min at most: its little tanks filled and emptied many times over in a big warp step
        int n = Math.Clamp((int)Math.Ceiling(clock / 600), 1, 200);
        double h = clock / n;
        bool stuck = false;
        for (int i = 0; i < n; i++)
        {
            if (p.FeedKg < Splitter.FeedCap * 0.5 && BaseFluids.PortConnected(s, 0)) p.FeedKg += BaseFluids.Draw(s, 0, Fluid.Water, Math.Min(Splitter.FeedCap - p.FeedKg, 5 * Math.Max(h, 0.02)));
            if (p.On && sup > 0.03 && p.FeedKg > 0.001)
            {
                double want = Math.Min(p.FeedKg, Splitter.Modes[p.Mode].kgH / 3600 * sup * h), kg = want;
                if (!p.Vent) kg = Math.Min(kg, Math.Min((Splitter.O2Cap - p.O2Kg) / O2Share, (Splitter.H2Cap - p.H2Kg) / H2Share));
                kg = Math.Max(0, kg);
                stuck = kg < want * 0.01;
                p.FeedKg -= kg; p.SplitKg += kg;
                p.O2Kg += kg * O2Share; p.H2Kg += kg * H2Share;
                p.RateKgH += kg / Math.Max(1e-9, clock) * 3600;
            }
            if (p.O2Kg > 0 && BaseFluids.PortConnected(s, 1)) { double k = BaseFluids.Offer(s, 1, Fluid.LOX, p.O2Kg, h); p.O2Kg -= k; p.O2Piped += k; }
            if (p.H2Kg > 0 && BaseFluids.PortConnected(s, 2)) { double k = BaseFluids.Offer(s, 2, Fluid.LH2, p.H2Kg, h); p.H2Kg -= k; p.H2Piped += k; }
            if (p.O2Kg > Splitter.O2Cap) { p.VentedKg += p.O2Kg - Splitter.O2Cap; p.O2Kg = Splitter.O2Cap; }
            if (p.H2Kg > Splitter.H2Cap) { p.VentedKg += p.H2Kg - Splitter.H2Cap; p.H2Kg = Splitter.H2Cap; }
        }
        p.Stuck = stuck;
        double dt = Math.Min(clock, 60);
        StepDisp(s, p.Disps[0], 0, ref p.FeedKg, dt);
        StepDisp(s, p.Disps[1], 1, ref p.O2Kg, dt);
        StepDisp(s, p.Disps[2], 2, ref p.H2Kg, dt);
        p.Status = !p.On ? "STOPPED (player)"
            : sup <= 0.03 ? "NO POWER: cable its junction to the grid"
            : p.Stuck ? $"{(p.O2Kg > Splitter.O2Cap - 1 ? "OXYGEN" : "HYDROGEN")} TANK FULL: pipe it away, take bottles, or let it vent"
            : p.RateKgH > 0.01 ? $"SPLITTING {p.RateKgH:0.0} kg/h of water{(sup < 0.99 ? $" (power {sup * 100:0} %)" : "")}"
            : BaseFluids.PortConnected(s, 0) ? "NO WATER: nothing in its pipe yet" : "NO WATER: pipe a drill's water outlet to it, or pour a bottle in";
    }

    // ------------------------------------------------------------------ the mini hauler printed: out of the stockpile, onto its wheels
    public static string DeployHauler()
    {
        if (CountItem(Item.Hauler) <= 0) return "no mini hauler in stock: print one first (3D printer, MINI HAULER)";
        // beside the stockpile it lies in (else the colony's store: beside the printer)
        Site? z = null; double3 at = default;
        foreach (Site s in Sites)
            if (s.Slots.FirstOrDefault(x => x.Item == Item.Hauler && x.Count - x.Reserved > 0) is Slot sl) { z = s; at = s.ToCcf(sl.At); break; }
        z ??= Sites.FirstOrDefault(s => s.Bp.Id is "printer" or "warehouse") ?? Sites.FirstOrDefault();
        if (z == null || BodyOf(z) is not Celestial body) return "no stockpile to roll it out of";
        if (at.Length() < 1) at = z.Origin;
        if (!Take(Item.Hauler, 1)) return "that mini hauler is being carried: wait a moment";
        double hx = z.Kind == "zone" ? z.ZoneHx : z.Bp.PadHalf.X;
        double3 l = z.ToLocal(at);
        int k = MiningMachines.All.Count(m => m.Kind == "hauler" && (m.Pos - z.Origin).Length() < hx + 8);
        double3 spot = z.ToCcf(new double3((l.X >= 0 ? 1 : -1) * (hx + 1.6), l.Y + k * 1.6, 0));
        return MiningMachines.Place("hauler", body, MiningWorld.Ground(body, spot), z.Fwd);
    }

    public static string DebugHauler()
    {
        Site? z = Sites.FirstOrDefault(s => s.Kind == "zone" && s.Zone == ZoneKind.Parts);
        if (z == null) return "stake out a parts stockpile first";
        return Spawn(Item.Hauler, 1, z.Origin) > 0 ? "1 mini hauler in the parts stockpile" : "no room in the parts stockpile";
    }

    // ------------------------------------------------------------------ saved with the base
    public sealed class SavedSpot { public int Id { get; set; } public string Body { get; set; } = ""; public double[] At { get; set; } = new double[3]; public double Q { get; set; } public bool S { get; set; } }
    public sealed class SavedUnit { public int Site { get; set; } public double[] V { get; set; } = Array.Empty<double>(); }
    public sealed class Saved
    {
        public int Next { get; set; } = 1;
        public List<SavedSpot> Spots { get; set; } = new();
        public List<SavedUnit> Drills { get; set; } = new();
        public List<SavedUnit> Splitters { get; set; } = new();
    }

    private static double B(bool b) => b ? 1 : 0;

    public static Saved Save()
    {
        var f = new Saved { Next = NextSpot };
        foreach (Spot x in Spots) f.Spots.Add(new SavedSpot { Id = x.Id, Body = x.Body, At = new[] { x.At.X, x.At.Y, x.At.Z }, Q = x.Quality, S = x.Studied });
        foreach (Drill d in All.Values.Where(d => Sites.Any(s => s.Id == d.SiteId)))
            f.Drills.Add(new SavedUnit { Site = d.SiteId, V = new[] { d.SpotId, (int)d.Boost, d.Slider, B(d.On), d.BinKg, d.FeO, d.TiO2, d.Al, d.Fe, d.H2O, d.WaterKg, d.WaterMadeKg, d.PipedKg, d.BroughtKg, d.TakenKg,
                d.Water.Want, B(d.Water.Auto), d.Water.Fill, d.Water.Filled } });
        foreach (Splitter p in Splitters.Values.Where(p => Sites.Any(s => s.Id == p.SiteId)))
            f.Splitters.Add(new SavedUnit { Site = p.SiteId, V = new[] { B(p.On), B(p.Vent), p.Mode, p.FeedKg, p.O2Kg, p.H2Kg, p.SplitKg, p.O2Piped, p.H2Piped, p.VentedKg }
                .Concat(p.Disps.SelectMany(x => new[] { x.Want, B(x.Auto), x.Fill, x.Filled })).ToArray() });
        return f;
    }

    public static void Reset() { Spots.Clear(); All.Clear(); Splitters.Clear(); NextSpot = 1; }

    public static void Load(Saved? f)
    {
        Reset();
        if (f == null) return;
        NextSpot = Math.Max(1, f.Next);
        foreach (SavedSpot r in f.Spots)
        {
            var sp = new Spot { Id = r.Id, Body = r.Body, At = new double3(r.At[0], r.At[1], r.At[2]), Quality = r.Q, Studied = r.S };
            if (Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(r.Body, out Astronomical? a) && a is Celestial b) sp.C = Geology.At(b, double3.Normalize(sp.At));
            Spots.Add(sp);
            NextSpot = Math.Max(NextSpot, sp.Id + 1);
        }
        foreach (SavedUnit r in f.Drills)
        {
            double[] v = r.V;
            if (v.Length < 19) continue;
            var d = new Drill { SiteId = r.Site, SpotId = (int)v[0], Boost = (Mat)(int)v[1], Slider = v[2], On = v[3] > 0, BinKg = v[4], FeO = v[5], TiO2 = v[6], Al = v[7], Fe = v[8], H2O = v[9],
                WaterKg = v[10], WaterMadeKg = v[11], PipedKg = v[12], BroughtKg = v[13], TakenKg = v[14] };
            d.Water.Want = (int)v[15]; d.Water.Auto = v[16] > 0; d.Water.Fill = v[17]; d.Water.Filled = (int)v[18];
            All[r.Site] = d;
        }
        foreach (SavedUnit r in f.Splitters)
        {
            double[] v = r.V;
            if (v.Length < 22) continue;
            var p = new Splitter { SiteId = r.Site, On = v[0] > 0, Vent = v[1] > 0, Mode = Math.Clamp((int)v[2], 0, 2), FeedKg = v[3], O2Kg = v[4], H2Kg = v[5], SplitKg = v[6], O2Piped = v[7], H2Piped = v[8], VentedKg = v[9] };
            for (int i = 0; i < 3; i++) { p.Disps[i].Want = (int)v[10 + i * 4]; p.Disps[i].Auto = v[11 + i * 4] > 0; p.Disps[i].Fill = v[12 + i * 4]; p.Disps[i].Filled = (int)v[13 + i * 4]; }
            Splitters[r.Site] = p;
        }
    }
}
