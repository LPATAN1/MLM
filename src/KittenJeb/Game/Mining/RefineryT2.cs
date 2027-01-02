using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>Where the MRE refinery T2's modules stand on its pad (its frame; tools/hls/blender/industry_props.py uses the same numbers).</summary>
internal static class RefineryT2Layout
{
    public const double PadHx = 24.5, PadHy = 15.0;
    public static readonly double2 Dump = new(-19.5, -9.0), Feeder = new(-16.9, -9.0), Elev = new(-14.6, -9.0), Pre = new(-10.8, -9.0);
    public static readonly double[] CellsX = { -5.5, -0.5, 4.5, 9.5 };
    public const double CellY = -3.0, CellPlinth = 0.9, CellHx = 1.9, CellHy = 1.6, CellH = 2.6;
    public const double LadleY = 0.75, SlagY = -6.9, RailX0 = -8.6, RailX1 = 13.4, SlagX1 = 16.6, LadlePark = -7.4, SlagPark = -7.2;
    public static readonly double2 Refiner = new(11.6, 3.9), Caster = new(14.2, 8.6), SlagPit = new(19.6, -10.2);
    public static readonly double2[] Rect = { new(-18.6, 1.2), new(-18.6, 5.8) };
    public const double BusY = -5.35, ScrewZ = 5.9, HeadY = -4.15, HeadZ = 7.3;
    /// <summary>The water outlet: by the preheater (its cold trap), at the pad's -Y edge.</summary>
    public static readonly double2 WaterPort = new(-10.8, -14.0);
    /// <summary>The run-of-mine stockpile's middle (off the pad, past the truck dump).</summary>
    public static readonly double2 Rom = new(-44.0, 6.0);
    public static readonly double2 Cooler = new(20.2, -4.2), Comp = new(21.0, 0.7), Cold = new(21.2, 5.4), Lox = new(20.6, 10.9), Port = new(23.4, 13.0),
        Control = new(-3.5, 10.2), Sows = new(4.5, 9.2), Junction = new(-23.2, 13.6), AnodeRack = new(-8.0, 3.4), FeedOut = new(22.6, -6.6);
    public static readonly double[] RadsY = { -13.4, -10.9, -8.4 };
    public const double RadX = 23.3, TrunnionZ = 1.42, SlagPotZ = 1.25;
    /// <summary>The ladle over the refiner's pour cup (x on its rail), the slag car over the pit (x on its rail).</summary>
    public static double LadlePour => Refiner.X;
    public const double SlagTip = 16.0;
    public static readonly double2[] RackAt = { new(5.0, 13.6), new(6.3, 13.6), new(7.6, 13.6), new(8.9, 13.6), new(10.2, 13.6), new(11.5, 13.6) };
}

/// <summary>
/// The MRE refinery T2 (user 11-17: "refinería T2 industrial, súper realista y funcional (animaciones y necesita 4 Optimus)"; docs/INDUSTRY_T2.md).
/// Molten regolith electrolysis as NASA and Lunar Resources / Helios develop it, at an industrial scale:
/// - the trucks tip into its 200 t bunker; the apron feeder and the bucket elevator (20 t/h) lift it into the cyclone preheater (the cells' hot
///   oxygen heats it to ~900 C), the feed gallery shares it out to the four cells;
/// - each cell: ~30 t of melt kept at ~1600 C by its own current (6.6 MW at full rate; ~0.9 MW only to keep it molten); the oxide melt splits:
///   oxygen at the inert anodes, metal pooling on the cathode (all the FeO, ~90 % of the TiO2, half the SiO2, ~12 % of the Al2O3: Fe-Si with
///   some Ti and Al), slag (Ca-Al-Mg oxides) floating over it; ~10 kWh a kg of oxygen in the cells, 0.6 more to liquefy it;
/// - a cold cell takes hours to heat up (43.5 MJ a degree); without power it freezes;
/// - the metal is tapped into the 2 t ladle (operator: the tap hole lanced), carried on its rail and poured into the vacuum refiner (the
///   lunar vacuum for free: the metals split by their vapour pressure), then kept as 500 kg sows; standard ingots are cast from them on the chain
///   caster when the stockpiles are short (the operator at the caster's console);
/// - the slag is tapped into the 4 t pot, its car tips it in the pit; crushed slag glass is the sinter feedstock;
/// - the oxygen: header, gas cooler and filter, compressor, cold box (reverse Brayton liquefier), the 60 t LOX day tank, the pipe port
///   (BaseFluids). No pipe, or no room: vented;
/// - the inert anodes wear (1200 h at full current): a set brought from the stockpile and changed by the operator, else the cell runs at 30 %.
/// Four Optimus: 0 logistics (ingots and feedstock out, anode sets in), 1 control (casting, the control rounds), 2 metal (taps, the pour into
/// the refiner), 3 slag and maintenance (slag taps, anode changes). Each covers the others when it has nothing of its own.
/// </summary>
internal sealed class RefineryT2 : Works
{
    public const int CasterTable = 0, AnodeRackSt = 1, FeedOutSt = 2;
    private static double2 A(double2 m, double x, double y) => new(m.X + x, m.Y + y);
    private static double3 A3(double2 m, double x, double y, double z) => new(m.X + x, m.Y + y, z);
    private static readonly double2 TableAt = new(RefineryT2Layout.Caster.X + 3.9, RefineryT2Layout.Caster.Y);

    public static readonly Station[] Stations =
    {
        new("the caster's ingot table", StationKind.Out, new[] { Item.IngotFe, Item.IngotAl, Item.IngotTi, Item.IngotSi, Item.IngotCu },
            new[] { A3(TableAt, -0.35, -0.6, 0.82), A3(TableAt, 0.35, -0.6, 0.82), A3(TableAt, -0.35, 0, 0.82), A3(TableAt, 0.35, 0, 0.82), A3(TableAt, -0.35, 0.6, 0.82), A3(TableAt, 0.35, 0.6, 0.82) },
            A(TableAt, 0, -1.6), TableAt, Yaw: Math.PI / 2),
        new("the anode rack", StationKind.In, new[] { Item.AnodeSet }, new[] { A3(RefineryT2Layout.AnodeRack, -0.6, 0, 0), A3(RefineryT2Layout.AnodeRack, 0.6, 0, 0) },
            A(RefineryT2Layout.AnodeRack, 0, 1.3), RefineryT2Layout.AnodeRack),
        new("the slag crusher's feedstock bin", StationKind.Out, new[] { Item.FeedCrate }, new[] { A3(RefineryT2Layout.FeedOut, 0, 0, 0), A3(RefineryT2Layout.FeedOut, 0, -0.75, 0) },
            A(RefineryT2Layout.FeedOut, -1.1, 0), RefineryT2Layout.FeedOut),
    };

    // ------------------------------------------------------------------ the numbers (real ones, docs/INDUSTRY_T2.md)
    public const double HopperCapKg = 200000, ElevW = 90000;
    /// <summary>Research (docs/PROGRESION.md) makes these better: Research.M of each.</summary>
    public static double ElevKgH => 20000 * Research.M(Stat.Elevator);
    public static double CellFullW => 6.6e6 * Research.M(Stat.CellCurrent);
    // game balance (user 11-18: "las plantas consumen muchísima energía"): 7.5 kWh/kg (9.4 before) and 0.6 MW to keep a cell molten (0.9);
    // the research never takes it under ~4.5 (the oxides' thermodynamic floor is ~4-5)
    public static double CellKeepW => Math.Max(0.15e6, 0.6e6 * Research.M(Stat.CellKeep));      // (11-20: floors for the endless upgrades)
    public static double CellKWhPerKgO2 => Math.Max(4.5, 7.5 * Research.M(Stat.MreEnergy));
    public static double LiqKWhPerKgO2 => Math.Max(0.22, 0.6 * Research.M(Stat.Liquefy));
    public const double CellHeatJK = 43.5e6, CellOpC = 1600, CellMinC = 1550, CellFrozenC = 1150;
    public const double CellMetalCapKg = 4000, CellSlagCapKg = 10000, TapMetalAtKg = 1800, TapSlagAtKg = 3500, LadleCapKg = 2200, PotCapKg = 4000;
    /// <summary>The ice's water: its day tank (kg, 20 m3 by the preheater), made and lost (tank full, not piped) so far.</summary>
    public double WaterKg, WaterMadeKg, WaterLostKg;
    /// <summary>The run-of-mine stockpile (kg, and of each species): the trucks tip there when the bunker is full; the reclaim feeder (a 60 t/h
    /// apron feeder under the pile's toe, 45 kW) puts it back into the bunker as room frees (11-17).</summary>
    public double RomKg, RomFeO, RomTiO2, RomAl2O3, RomFeMetal, RomH2O, RomRocks;
    public const double RomCapKg = 2.0e6, RomReclaimKgH = 60000, RomReclaimW = 45000;

    public void DeliverRom(double kg, double feo, double tio2, double al2o3, double fe, double h2o, double rocks)
    {
        RomKg += kg; RomFeO += feo; RomTiO2 += tio2; RomAl2O3 += al2o3; RomFeMetal += fe; RomH2O += h2o; RomRocks += rocks;
        DeliveredKg += kg;
        CatchUp.Dug(SiteId, kg);
    }
    public const double WaterCapKg = 20000;
    public const double RefinerW = 1.2e6, LoxCapKg = 60000, SowKg = 500;
    public static double RefineH => 0.75 / Research.M(Stat.CastSpeed);
    public static double CastMin => 4 / Research.M(Stat.CastSpeed);
    public static double AnodeLifeH => 1200 * Research.M(Stat.AnodeLife);
    public const double RailSpeed = 0.6;
    public const int IngotKeep = 30;

    public sealed class Cell
    {
        public double TempC = -20, MetalKg, Fe, Si, Al, Ti, SlagKg, AnodeH, PowerW, O2KgH;
        public bool Frozen = true;
        public string State = "cold";
    }

    public readonly Cell[] Cells = Enumerable.Range(0, RefineryT2Layout.CellsX.Length).Select(_ => new Cell()).ToArray();
    // the bunker
    public double RawKg, RawFeO, RawTiO2, RawAl2O3, RawFeMetal, RawH2O, RawRocks, DeliveredKg;
    public bool Saturated;
    // the cars: 0 parked, 1 to its job, 2 at it (tapping), 3 to the refiner / pit, 4 pouring / tipping, 5 back
    public int LadleState, LadleCell = -1, SlagState, SlagCell = -1;
    public double LadleX = RefineryT2Layout.LadlePark, LadleTilt, SlagX = RefineryT2Layout.SlagPark, SlagTilt, LadleT, SlagT;
    public double LadleKg, LFe, LSi, LAl, LTi, PotKg;
    // the refiner, the metal store (sows), the caster
    public int Refiner;                                   // 0 empty, 1 refining, 2 done
    public double RefKg, RFe, RSi, RAl, RTi, RefineT;
    public double StoreFe, StoreSi, StoreAl, StoreTi, StoreCu;
    public int Casting;                                   // 0 idle, 1 asked, 2 casting
    public Item CastItem;
    public int CastLeft;
    public double CastT;
    // the slag pit, the oxygen
    public double PitKg, LoxKg, O2MadeKg, VentedKg, O2RateKgH, FeedKgH, LiqRate = 1, AuxSupply = 1, FlexSupply, FlexWant, AuxWant;
    public double MetalMadeKg, IngotsCast;
    /// <summary>High-warp production (CatchUp): the taps done unseen, the metal straight into the sows, the slag into the pit.</summary>
    private bool _virtual;

    /// <summary>The time the real simulation could not cover at high warp (user 11-15: "CatchUp no debe gastar suelo que la planta no procesa"):
    /// the process run for it with its taps done unseen.</summary>
    public void CatchUpRun(Site s, double seconds)
    {
        _virtual = true;
        try { Step(s, seconds, KsaBridge.Now); }
        finally { _virtual = false; }
    }

    public RefineryT2() : base(Stations) { }

    public override int CrewSize => 4;
    public override int RoleKind(int role) => role == 0 ? 0 : 1;
    public override string RoleName(int role) => role switch { 0 => "OPERATOR 1 (logistics)", 1 => "OPERATOR 2 (control)", 2 => "OPERATOR 3 (metal)", _ => "OPERATOR 4 (slag and anodes)" };
    public override string RoleShort(int role) => role switch { 0 => "logistics", 1 => "control", 2 => "metal: taps and pours", _ => "slag and anodes" };
    public override bool Running => Cells.Any(c => c.O2KgH > 1) || FeedKgH > 1;
    public override bool Staffed(Site s) => s.Complete;
    public override double2 Post(int role) => role switch
    {
        0 => new(16.4, 11.2),
        1 => new(RefineryT2Layout.Control.X, RefineryT2Layout.Control.Y + 1.7),
        2 => new(2.0, 2.3),
        _ => new(2.0, -8.6),
    };

    public override (string name, double2 spot, double2 face)[] Panels => PanelList;
    private static readonly (string, double2, double2)[] PanelList =
    {
        ("the control consoles", A(RefineryT2Layout.Control, -1.2, 1.5), A(RefineryT2Layout.Control, -1.2, 0.5)),
        ("the rectifiers", A(RefineryT2Layout.Rect[0], 2.6, 0.45), A(RefineryT2Layout.Rect[0], 1.8, 0.45)),
        ("the elevator's drive", A(RefineryT2Layout.Elev, 1.6, -1.6), RefineryT2Layout.Elev),
        ("the cells' probes", new double2(2.0, RefineryT2Layout.CellY + RefineryT2Layout.CellHy + 1.1), new double2(2.0, RefineryT2Layout.CellY)),
        ("the cold box's panel", A(RefineryT2Layout.Cold, -2.0, -1.6), A(RefineryT2Layout.Cold, 0, -1.6)),
        ("the LOX day tank's gauge", A(RefineryT2Layout.Lox, -2.6, 0), A(RefineryT2Layout.Lox, -1.9, 0)),
    };

    /// <summary>The anode rack wants a set while any cell's anodes are past 80 % of their life (two kept in hand).</summary>
    public override Item WantAt(int k) => k == AnodeRackSt && Cells.Any(c => c.AnodeH > 0.8 * AnodeLifeH) && Held[k].Count + Incoming[k].Count < 2 ? Item.AnodeSet : Item.None;

    public double StoreKg => StoreFe + StoreSi + StoreAl + StoreTi + StoreCu;

    // ------------------------------------------------------------------ the acts' places
    public static double2 TapSpot(int k) => new(RefineryT2Layout.CellsX[k] + 1.35, RefineryT2Layout.CellY + RefineryT2Layout.CellHy + 0.75);
    public static double2 TapFace(int k) => new(RefineryT2Layout.CellsX[k], RefineryT2Layout.CellY + RefineryT2Layout.CellHy + 0.2);
    public static double2 SlagSpot(int k) => new(RefineryT2Layout.CellsX[k] - 2.2, RefineryT2Layout.CellY - RefineryT2Layout.CellHy - 0.75);
    public static double2 SlagFace(int k) => new(RefineryT2Layout.CellsX[k] - 0.9, RefineryT2Layout.CellY - RefineryT2Layout.CellHy - 1.0);
    public static double2 AnodeSpot(int k) => new(RefineryT2Layout.CellsX[k] - 1.35, RefineryT2Layout.CellY + RefineryT2Layout.CellHy + 0.75);
    public static readonly double2 PourSpot = A(RefineryT2Layout.Refiner, 2.3, -0.9), PourFace = A(RefineryT2Layout.Refiner, 1.4, -0.9);
    public static readonly double2 CastSpot = A(RefineryT2Layout.Caster, 0.6, -1.9), CastFace = A(RefineryT2Layout.Caster, 0.6, -1.25);

    // ------------------------------------------------------------------ fed by the trucks
    public bool Deliver(double kg, double feo, double tio2, double al2o3, double fe, double h2o, double rocks)
    {
        if (RawKg + kg > HopperCapKg) return false;
        RawKg += kg; RawFeO += feo; RawTiO2 += tio2; RawAl2O3 += al2o3; RawFeMetal += fe; RawH2O += h2o; RawRocks += rocks;
        DeliveredKg += kg;
        CatchUp.Dug(SiteId, kg);
        return true;
    }

    /// <summary>What it wants from the grid (W): the ordinary consumers (the elevator, the liquefier and compressor for the oxygen made, the
    /// refiner) and, apart, the cells (spare power only).</summary>
    public double Demand(Site s)
    {
        bool rec = MiningWorld.StageBuilt(s, "Receiving"), oxy = MiningWorld.StageBuilt(s, "Oxygen"), metal = MiningWorld.StageBuilt(s, "Metal and slag");
        // (12-25, base5: the elevator and the liquefier took 120 kW day and night with the cells cold and nothing to lift, in a base short of power)
        AuxWant = (rec && RawKg > 50 && FeedKgH > 1 ? ElevW : 0) + (rec && RomKg > 1 && BunkerRoom > 1 ? RomReclaimW : 0) + (oxy && (O2RateKgH > 0.1 || LoxKg > 1) ? Math.Max(30000, O2RateKgH * LiqKWhPerKgO2 * 1000) : 0) + (metal && Refiner == 1 ? RefinerW : 0)
                  + MiningMachines.BweLoadW(s);
        FlexWant = 0;
        if (MiningWorld.StageBuilt(s, "Cells"))
            foreach (Cell c in Cells) FlexWant += CellWant(c, s);
        DemandW = AuxWant + FlexWant;
        return AuxWant;
    }

    /// <summary>A cell's want: heating up (full), running (full while it has feed and room), keeping molten (keep), nothing if it has no work and is cold.</summary>
    private double CellWant(Cell c, Site s)
    {
        bool full = c.MetalKg >= CellMetalCapKg || c.SlagKg >= CellSlagCapKg;
        bool feed = RawKg > 100 && Present > 0;
        if (c.TempC < CellMinC) return feed || c.TempC > CellFrozenC ? CellFullW : 0;
        return feed && !full ? CellFullW * (c.AnodeH >= AnodeLifeH ? 0.3 : 1) : CellKeepW;
    }

    /// <summary>A cell's temperature change in one step, at most 25 K (11-17 log: at high warp one step took a cell from molten to -20 C and back:
    /// its power is shared out on the last frame's demand, so a big step overshot both ways and the cells flapped frozen / molten).</summary>
    private static double StepK(double dk) => Math.Clamp(dk, -25, 25);

    // ------------------------------------------------------------------ the process, for dt seconds (any warp: rates and states)
    public void Step(Site s, double dt, double now)
    {
        if (dt <= 0) return;
        double h = dt / 3600 * MiningWorld.Speed;
        var why = new List<string>();
        bool rec = MiningWorld.StageBuilt(s, "Receiving"), cells = MiningWorld.StageBuilt(s, "Cells"), metal = MiningWorld.StageBuilt(s, "Metal and slag"), oxy = MiningWorld.StageBuilt(s, "Oxygen");
        if (!s.Complete && !rec) { Status = "being built"; return; }
        if (s.Complete && Present == 0) why.Add("NO CREW: the control house is empty (four Optimus run it) - the cells only kept warm");
        else if (s.Complete && Present < 4) why.Add($"{Present} of 4 operators");
        // 1. the cells' power: what the spare power gives, shared out cell by cell (each takes all it wants before the next: a cell needs its
        //    whole current to stay molten - better two hot cells than four freezing)
        double budget = FlexSupply * FlexWant * (s.Complete || cells ? 1 : 0);
        double feedWant = 0;
        double yield = O2Yield(out double mFe, out double mSi, out double mAl, out double mTi);
        for (int k = 0; k < Cells.Length; k++)
        {
            Cell c = Cells[k];
            double want = cells ? CellWant(c, s) : 0;
            c.PowerW = Math.Min(want, budget);
            budget -= c.PowerW;
            double loss = CellKeepW * Math.Max(0, (c.TempC + 20) / (CellOpC + 20));
            c.O2KgH = 0;
            if (c.TempC < CellMinC)
            {
                // heating up (or cooling down): the whole power into the melt
                c.TempC = Math.Min(CellOpC, c.TempC + StepK((c.PowerW - loss) * dt * MiningWorld.Speed / CellHeatJK));
                if (c.TempC < -20) c.TempC = -20;
                if (c.TempC >= CellMinC && c.Frozen) { c.Frozen = false; Log.Info($"Mining: {s.Name} cell {k + 1} molten ({c.TempC:0} C): electrolysis can start"); }
                if (c.TempC < CellFrozenC && !c.Frozen) { c.Frozen = true; Log.Info($"Mining: {s.Name} cell {k + 1} has frozen ({c.TempC:0} C): it heats up again when power comes back"); }
                c.State = c.PowerW > loss ? $"heating {c.TempC:0} C" : c.TempC > 0 ? $"cooling {c.TempC:0} C" : "cold";
                continue;
            }
            // molten: the power over its losses goes into the electrolysis (as far as there is feed for it)
            double over = Math.Max(0, c.PowerW - loss);
            if (c.PowerW < loss) { c.TempC = Math.Max(-20, c.TempC + StepK((c.PowerW - loss) * dt * MiningWorld.Speed / CellHeatJK)); c.State = $"too little power: cooling {c.TempC:0} C"; continue; }
            c.TempC = CellOpC;
            double o2 = over / 1000 / CellKWhPerKgO2;                                      // kg/h
            if (c.MetalKg >= CellMetalCapKg) { c.State = "METAL POOL FULL: tap it"; continue; }
            if (c.SlagKg >= CellSlagCapKg) { c.State = "SLAG FULL: tap it"; continue; }
            c.O2KgH = o2;
            feedWant += yield > 1e-6 ? o2 / yield : 0;
            c.State = c.AnodeH >= AnodeLifeH ? $"ANODES WORN: {o2:0} kg/h O2 (30 %)" : $"{o2:0} kg/h O2";
        }
        // 1b. the stockpile back into the bunker as room frees
        if (rec && RomKg > 1 && BunkerRoom > 1)
        {
            double r = Math.Min(Math.Min(RomKg, BunkerRoom), RomReclaimKgH * h * AuxSupply);
            double f = r / RomKg;
            RawKg += r; RawFeO += RomFeO * f; RawTiO2 += RomTiO2 * f; RawAl2O3 += RomAl2O3 * f; RawFeMetal += RomFeMetal * f; RawH2O += RomH2O * f; RawRocks += RomRocks * f;
            RomKg -= r; RomFeO -= RomFeO * f; RomTiO2 -= RomTiO2 * f; RomAl2O3 -= RomAl2O3 * f; RomFeMetal -= RomFeMetal * f; RomH2O -= RomH2O * f; RomRocks -= RomRocks * f;
        }
        // 2. the feed: the elevator lifts what the cells want (its limit, its power, a crew in the control house), out of the bunker
        double feedCap = rec ? ElevKgH * AuxSupply * (Present > 0 || !s.Complete ? 1 : 0) : 0;
        double take = Math.Min(Math.Min(feedWant, feedCap) * h, RawKg);
        FeedKgH = take / Math.Max(1e-9, h);
        double scale = feedWant * h > 1e-9 ? take / (feedWant * h) : 0;
        if (feedWant > 1 && RawKg < 1) why.Add("bunker empty: no regolith (trucks)");
        else if (feedWant > feedCap + 1) why.Add($"feed limited to {feedCap / 1000:0.0} t/h");
        if (take > 0)
        {
            double f = take / RawKg;
            double rocks = RawRocks * f;
            double ice = RawH2O * f;
            // Mars (434): the copper of its sulphides, the first metal to come out of the melt, straight to its own sow
            if (MarsRecipes.Here(s)) { double cu = RawFeO * f * MarsRecipes.CuPerFeO * 0.9; StoreCu += cu; MetalMadeKg += cu; }
            RawKg -= take; RawFeO -= RawFeO * f; RawTiO2 -= RawTiO2 * f; RawAl2O3 -= RawAl2O3 * f; RawFeMetal -= RawFeMetal * f; RawH2O -= ice; RawRocks -= rocks;
            PitKg += rocks;                                                                 // the grizzly's and the screen's rejects
            // the ice sublimes in the preheater and freezes out on its cold trap (95 %); melted into the water day tank (11-17)
            double w = ice * 0.95, wRoom = WaterCapKg - WaterKg, wIn = Math.Min(w, Math.Max(0, wRoom));
            WaterKg += wIn; WaterMadeKg += w; WaterLostKg += w - wIn;
            if (w - wIn > 1e-6) why.Add("water day tank full: the ice's water lost (pipe it to a tank)");
        }
        if (rec && WaterKg > 0.01 && BaseFluids.PortConnected(s, 1)) WaterKg -= BaseFluids.Offer(s, 1, Fluid.Water, WaterKg, dt);
        // 3. the products of each cell (scaled by the feed it got): oxygen, metal on the cathode, slag
        double o2Now = 0;
        foreach (Cell c in Cells)
        {
            if (c.O2KgH <= 0) continue;
            c.O2KgH *= scale;
            double o2 = c.O2KgH * h;
            double reg = yield > 1e-6 ? o2 / yield : 0;
            o2Now += o2;
            double m = reg * (mFe + mSi + mAl + mTi);
            c.Fe += reg * mFe; c.Si += reg * mSi; c.Al += reg * mAl; c.Ti += reg * mTi;
            c.MetalKg += m;
            c.SlagKg += Math.Max(0, reg - o2 - m);
            c.AnodeH += h * Math.Min(1, c.O2KgH / (CellFullW / 1000 / CellKWhPerKgO2));
            MetalMadeKg += m;
        }
        O2RateKgH = o2Now / Math.Max(1e-9, h);
        // 4. the oxygen to LOX (the liquefier's power), the day tank, the pipe port
        if (o2Now > 0)
        {
            double liq = oxy ? o2Now * AuxSupply : 0;
            O2MadeKg += o2Now;
            double room = LoxCapKg - LoxKg;
            double into = Math.Min(liq, room);
            LoxKg += into;
            if (o2Now - into > 1e-6) { VentedKg += o2Now - into; why.Add(!oxy ? "oxygen vented (the oxygen train is not built)" : room <= 1 ? "LOX day tank full: oxygen vented (pipe it to the tanks)" : "liquefier short of power: oxygen vented"); }
        }
        if (oxy && LoxKg > 0.01)
        {
            double sent = BaseFluids.Offer(s, 0, Fluid.LOX, LoxKg, dt);
            LoxKg -= sent;
        }
        if (oxy && !BaseFluids.PortConnected(s, 0)) why.Add("LOX outlet not piped");
        // 5. the metal: the ladle to a cell with a full pool, the tap, to the refiner, the pour, back
        if (_virtual)
            foreach (Cell c in Cells)
            {
                StoreFe += c.Fe * 0.97; StoreSi += c.Si * 0.97; StoreAl += c.Al * 0.97; StoreTi += c.Ti * 0.97; PitKg += c.SlagKg;
                c.MetalKg = c.Fe = c.Si = c.Al = c.Ti = c.SlagKg = 0;
            }
        else
        {
            if (metal) Ladle(s, dt, now, why);
            if (metal) Slag(s, dt, now, why);
        }
        // 6. the refiner: refining, then into the sows (the store), split by its metals (3 % to the condensers)
        if (Refiner == 1)
        {
            RefineT += h * AuxSupply;
            if (RefineT >= RefineH)
            {
                StoreFe += RFe * 0.97; StoreSi += RSi * 0.97; StoreAl += RAl * 0.97; StoreTi += RTi * 0.97;
                Log.Info($"Mining: {s.Name} refined {RefKg:0} kg of metal: Fe {RFe:0}, Si {RSi:0}, Al {RAl:0}, Ti {RTi:0} kg into the sows");
                RefKg = RFe = RSi = RAl = RTi = 0; Refiner = 0; RefineT = 0;
            }
        }
        // 7. casting: ingots for the stockpiles while they are short (else the metal stays in the sows)
        if (!_virtual) Cast(s, dt, now, why);
        if (_virtual) return;
        // 8. the slag glass crushed into feedstock crates (as many as are wanted), from the pit
        if (metal && PitKg >= MiningWorld.CrateKg && MiningWorld.FeedWanted() && Room(FeedOutSt) > 0 && Lay(FeedOutSt, Item.FeedCrate, now)) PitKg -= MiningWorld.CrateKg;
        // 9. anode changes: a cell past its anodes' life, a set in the rack
        if (cells)
            for (int k = 0; k < Cells.Length; k++)
                if (Cells[k].AnodeH >= AnodeLifeH && Count(AnodeRackSt, Item.AnodeSet) > 0)
                    Ask($"anode{k}", $"changing the anodes of cell {k + 1}", AnodeSpot(k), new double2(RefineryT2Layout.CellsX[k], RefineryT2Layout.CellY), Work.Bolt, 40).Role = 3;
        for (int k = 0; k < Cells.Length; k++)
            if (Finished($"anode{k}"))
            {
                int i = Held[AnodeRackSt].IndexOf(Item.AnodeSet);
                if (i >= 0) TakeAt(AnodeRackSt, i);
                Cells[k].AnodeH = 0;
                Log.Info($"Mining: {s.Name} cell {k + 1}: anodes changed");
            }
        if (Cells.Any(c => c.AnodeH >= AnodeLifeH) && Count(AnodeRackSt, Item.AnodeSet) == 0) why.Add("ANODES WORN: anode sets needed (printer)");
        if (FlexSupply < 0.99 && FlexWant > 0) why.Add($"cells: {FlexSupply * FlexWant / 1e6:0.0} of {FlexWant / 1e6:0.0} MW (spare power only)");
        if (AuxSupply < 0.99) why.Add($"power {AuxSupply * 100:0} %");
        // cells that cannot melt on the power there is (11-17 test: 8 small solar arrays, ~40 kW spare - the cells sat at ~35 C and nothing said why):
        // a cell loses up to 0.9 MW hot, so it settles where its losses eat what it gets; it melts only above ~1 MW
        double spare = FlexSupply * FlexWant;
        if (cells && Cells.All(c => c.TempC < CellMinC) && (RawKg > 100 || DeliveredKg > 0))
        {
            double settle = spare / CellKeepW * (CellOpC + 20) - 20;
            why.Add(spare < CellKeepW * 1.05
                ? $"CELLS CANNOT MELT: {spare / 1000:0} kW spare power, a cell settles at {Math.Min(settle, CellOpC):0} C (it loses 0.9 MW hot: it needs over 1 MW, ~1.5 MW to melt in a day, 6.6 MW to run) - build T3 solar towers (125 kW each)"
                : $"cells heating on {spare / 1e6:0.0} MW spare");
        }
        Status = (why.Count == 0 ? (Running ? $"RUNNING: {O2RateKgH:0} kg/h O2" : "IDLE") : string.Join(", ", why));
    }

    /// <summary>The oxygen a kg of the bunker's regolith gives in the cells, and the metal (kg a kg): FeO all, TiO2 90 %, SiO2 half, Al2O3 12 %.
    /// SiO2 is not measured by the prospector's map: ~45 % of the fines, as in every lunar soil.</summary>
    public double O2Yield(out double fe, out double si, out double al, out double ti)
    {
        double kg = Math.Max(1e-9, RawKg - RawRocks);
        double feo = RawKg > 1 ? RawFeO / kg : 0.06, tio2 = RawKg > 1 ? RawTiO2 / kg : 0.005, al2o3 = RawKg > 1 ? RawAl2O3 / kg : 0.26, feM = RawKg > 1 ? RawFeMetal / kg : 0.001;
        const double sio2 = 0.45;
        fe = feo * 55.85 / 71.85 + feM;
        ti = tio2 * 0.9 * 47.87 / 79.87;
        si = sio2 * 0.5 * 28.09 / 60.08;
        al = al2o3 * 0.12 * 53.96 / 101.96;
        return feo * 16.0 / 71.85 + tio2 * 0.9 * 32.0 / 79.87 + sio2 * 0.5 * 32.0 / 60.08 + al2o3 * 0.12 * 48.0 / 101.96;
    }

    private static double Toward(double x, double to, double v, double dt) => x + Math.Clamp(to - x, -v * dt, v * dt);

    private void Ladle(Site s, double dt, double now, List<string> why)
    {
        double rt = Math.Min(dt, 60) * MiningWorld.Speed;
        switch (LadleState)
        {
            case 0:
            {
                LadleX = Toward(LadleX, RefineryT2Layout.LadlePark, RailSpeed, rt);
                if (Refiner != 0) break;                                                      // the refiner busy: the ladle waits
                int k = Array.FindIndex(Cells, c => c.MetalKg >= TapMetalAtKg);
                if (k < 0) k = Enumerable.Range(0, Cells.Length).Where(i => Cells[i].MetalKg >= CellMetalCapKg * 0.9).DefaultIfEmpty(-1).First();
                if (k >= 0) { LadleCell = k; LadleState = 1; Log.Info($"Mining: {s.Name}: the ladle to cell {k + 1} ({Cells[k].MetalKg:0} kg of metal)"); }
                break;
            }
            case 1:
                LadleX = Toward(LadleX, RefineryT2Layout.CellsX[LadleCell], RailSpeed, rt);
                if (Math.Abs(LadleX - RefineryT2Layout.CellsX[LadleCell]) < 0.02) { LadleState = 2; Ask("tap", $"tapping cell {LadleCell + 1}'s metal into the ladle", TapSpot(LadleCell), TapFace(LadleCell), Work.Test, 30).Role = 2; }
                break;
            case 2:
                if (Finished("tap"))
                {
                    Cell c = Cells[LadleCell];
                    double kg = Math.Min(c.MetalKg, LadleCapKg), f = c.MetalKg > 0 ? kg / c.MetalKg : 0;
                    LadleKg = kg; LFe = c.Fe * f; LSi = c.Si * f; LAl = c.Al * f; LTi = c.Ti * f;
                    c.MetalKg -= kg; c.Fe -= LFe; c.Si -= LSi; c.Al -= LAl; c.Ti -= LTi;
                    LadleState = 3;
                    Log.Info($"Mining: {s.Name}: cell {LadleCell + 1} tapped, {kg:0} kg of metal in the ladle");
                }
                else if (ActOf("tap") is { By: null }) why.Add("the ladle waits at a cell for the metal operator");
                break;
            case 3:
                LadleX = Toward(LadleX, RefineryT2Layout.LadlePour, RailSpeed, rt);
                if (Math.Abs(LadleX - RefineryT2Layout.LadlePour) < 0.02 && Refiner == 0) { LadleState = 4; Ask("pour", "pouring the ladle into the vacuum refiner", PourSpot, PourFace, Work.Test, 24).Role = 2; }
                break;
            case 4:
            {
                Act? a = ActOf("pour");
                LadleTilt = a is { By: not null } ? Math.Sin(Math.Clamp(a.T, 0, 1) * Math.PI) * 1.35 : 0;
                if (Finished("pour"))
                {
                    RefKg = LadleKg; RFe = LFe; RSi = LSi; RAl = LAl; RTi = LTi;
                    LadleKg = LFe = LSi = LAl = LTi = 0;
                    Refiner = 1; RefineT = 0; LadleTilt = 0;
                    LadleState = 5;
                    Log.Info($"Mining: {s.Name}: the ladle poured into the vacuum refiner ({RefKg:0} kg)");
                }
                break;
            }
            case 5:
                LadleX = Toward(LadleX, RefineryT2Layout.LadlePark, RailSpeed, rt);
                if (Math.Abs(LadleX - RefineryT2Layout.LadlePark) < 0.02) { LadleState = 0; LadleCell = -1; }
                break;
        }
    }

    private void Slag(Site s, double dt, double now, List<string> why)
    {
        double rt = Math.Min(dt, 60) * MiningWorld.Speed;
        switch (SlagState)
        {
            case 0:
            {
                SlagX = Toward(SlagX, RefineryT2Layout.SlagPark, RailSpeed, rt);
                int k = -1;
                double most = TapSlagAtKg;
                for (int i = 0; i < Cells.Length; i++) if (Cells[i].SlagKg >= most) { most = Cells[i].SlagKg; k = i; }
                if (k >= 0) { SlagCell = k; SlagState = 1; }
                break;
            }
            case 1:
            {
                double x = RefineryT2Layout.CellsX[SlagCell] - 0.9;
                SlagX = Toward(SlagX, x, RailSpeed, rt);
                if (Math.Abs(SlagX - x) < 0.02) { SlagState = 2; Ask("slag", $"tapping cell {SlagCell + 1}'s slag into the pot", SlagSpot(SlagCell), SlagFace(SlagCell), Work.Test, 24).Role = 3; }
                break;
            }
            case 2:
                if (Finished("slag"))
                {
                    Cell c = Cells[SlagCell];
                    double kg = Math.Min(c.SlagKg, PotCapKg);
                    c.SlagKg -= kg; PotKg = kg;
                    SlagState = 3;
                    Log.Info($"Mining: {s.Name}: cell {SlagCell + 1}'s slag tapped ({kg:0} kg)");
                }
                else if (ActOf("slag") is { By: null }) why.Add("the slag pot waits at a cell for its operator");
                break;
            case 3:
                SlagX = Toward(SlagX, RefineryT2Layout.SlagTip, RailSpeed, rt);
                if (Math.Abs(SlagX - RefineryT2Layout.SlagTip) < 0.02) { SlagState = 4; SlagT = 0; }
                break;
            case 4:
                // tipped sideways into the pit by the car itself (16 s: up, emptied, down)
                SlagT += rt;
                SlagTilt = Math.Sin(Math.Clamp(SlagT / 16, 0, 1) * Math.PI) * 1.9;
                if (SlagT >= 16) { PitKg += PotKg; PotKg = 0; SlagTilt = 0; SlagState = 5; }
                break;
            case 5:
                SlagX = Toward(SlagX, RefineryT2Layout.SlagPark, RailSpeed, rt);
                if (Math.Abs(SlagX - RefineryT2Layout.SlagPark) < 0.02) { SlagState = 0; SlagCell = -1; }
                break;
        }
    }

    /// <summary>The ingot most wanted (the fewest in the stockpiles, under IngotKeep, its metal in the sows), or None.</summary>
    private Item WantedIngot()
    {
        Item best = Item.None;
        int fewest = IngotKeep;
        foreach (var (it, store, kg) in new[] { (Item.IngotFe, StoreFe, MiningWorld.FeIngotKg), (Item.IngotAl, StoreAl, MiningWorld.AlIngotKg), (Item.IngotSi, StoreSi, MiningWorld.SiIngotKg), (Item.IngotTi, StoreTi, MiningWorld.TiIngotKg), (Item.IngotCu, StoreCu, MarsRecipes.CuIngotKg) })
        {
            if (store < kg) continue;
            int have = CountItem(it) + Count(CasterTable, it);
            if (have < fewest) { fewest = have; best = it; }
        }
        return best;
    }

    private void Cast(Site s, double dt, double now, List<string> why)
    {
        if (!MiningWorld.StageBuilt(s, "Metal and slag")) return;
        if (Casting == 0)
        {
            Item it = WantedIngot();
            if (it == Item.None || Room(CasterTable) < Stations[CasterTable].Cap) return;
            CastItem = it;
            Casting = 1;
            Ask("cast", $"starting the caster: {BaseCatalog.Of(it).Name}", CastSpot, CastFace, Work.Test, 14).Role = 1;
        }
        if (Casting == 1 && Finished("cast")) { Casting = 2; CastT = 0; CastLeft = Stations[CasterTable].Cap; Log.Info($"Mining: {s.Name}: casting {CastLeft} x {BaseCatalog.Of(CastItem).Name} from the sows"); }
        if (Casting == 2)
        {
            CastT += Math.Min(dt, 60) * MiningWorld.Speed;
            double each = CastMin * 60 / Stations[CasterTable].Cap;
            double kg = CastItem switch { Item.IngotFe => MiningWorld.FeIngotKg, Item.IngotAl => MiningWorld.AlIngotKg, Item.IngotSi => MiningWorld.SiIngotKg, Item.IngotCu => MarsRecipes.CuIngotKg, _ => MiningWorld.TiIngotKg };
            while (CastT >= each && CastLeft > 0)
            {
                ref double st = ref StoreFe;
                if (CastItem == Item.IngotAl) st = ref StoreAl; else if (CastItem == Item.IngotSi) st = ref StoreSi; else if (CastItem == Item.IngotTi) st = ref StoreTi; else if (CastItem == Item.IngotCu) st = ref StoreCu;
                if (st < kg || !Lay(CasterTable, CastItem, now)) { CastLeft = 0; break; }
                st -= kg;
                IngotsCast++;
                CastT -= each;
                CastLeft--;
            }
            if (CastLeft <= 0) Casting = 0;
        }
    }

    // ------------------------------------------------------------------ saved
    public double[] SaveV()
    {
        var v = new List<double> { RawKg, RawFeO, RawTiO2, RawAl2O3, RawFeMetal, RawH2O, RawRocks, DeliveredKg, LadleState, LadleCell, SlagState, SlagCell, LadleX, SlagX, LadleKg, LFe, LSi, LAl, LTi, PotKg,
            Refiner, RefKg, RFe, RSi, RAl, RTi, RefineT, StoreFe, StoreSi, StoreAl, StoreTi, Casting, (int)CastItem, CastLeft, CastT, PitKg, LoxKg, O2MadeKg, VentedKg, MetalMadeKg, IngotsCast, RoundAt };
        foreach (Cell c in Cells) v.AddRange(new[] { c.TempC, c.MetalKg, c.Fe, c.Si, c.Al, c.Ti, c.SlagKg, c.AnodeH, c.Frozen ? 1 : 0 });
        v.AddRange(new[] { WaterKg, WaterMadeKg, WaterLostKg, RomKg, RomFeO, RomTiO2, RomAl2O3, RomFeMetal, RomH2O, RomRocks, StoreCu });
        return v.ToArray();
    }

    public void LoadV(double[] v)
    {
        if (v.Length < 42 + 9 * Cells.Length) return;
        int i = 0;
        double N() => v[i++];
        RawKg = N(); RawFeO = N(); RawTiO2 = N(); RawAl2O3 = N(); RawFeMetal = N(); RawH2O = N(); RawRocks = N(); DeliveredKg = N();
        LadleState = (int)N(); LadleCell = (int)N(); SlagState = (int)N(); SlagCell = (int)N(); LadleX = N(); SlagX = N(); LadleKg = N(); LFe = N(); LSi = N(); LAl = N(); LTi = N(); PotKg = N();
        Refiner = (int)N(); RefKg = N(); RFe = N(); RSi = N(); RAl = N(); RTi = N(); RefineT = N(); StoreFe = N(); StoreSi = N(); StoreAl = N(); StoreTi = N();
        Casting = (int)N(); CastItem = (Item)(int)N(); CastLeft = (int)N(); CastT = N(); PitKg = N(); LoxKg = N(); O2MadeKg = N(); VentedKg = N(); MetalMadeKg = N(); IngotsCast = N(); RoundAt = N();
        foreach (Cell c in Cells) { c.TempC = N(); c.MetalKg = N(); c.Fe = N(); c.Si = N(); c.Al = N(); c.Ti = N(); c.SlagKg = N(); c.AnodeH = N(); c.Frozen = N() > 0.5; }
        if (i + 3 <= v.Length) { WaterKg = N(); WaterMadeKg = N(); WaterLostKg = N(); }
        if (i + 7 <= v.Length) { RomKg = N(); RomFeO = N(); RomTiO2 = N(); RomAl2O3 = N(); RomFeMetal = N(); RomH2O = N(); RomRocks = N(); }
        if (i + 1 <= v.Length) StoreCu = N();
        // an act asked before the save: asked again (the cars stay where they were)
        if (LadleState == 2) Ask("tap", $"tapping cell {LadleCell + 1}'s metal into the ladle", TapSpot(LadleCell), TapFace(LadleCell), Work.Test, 30).Role = 2;
        if (LadleState == 4) Ask("pour", "pouring the ladle into the vacuum refiner", PourSpot, PourFace, Work.Test, 24).Role = 2;
        if (SlagState == 2) Ask("slag", $"tapping cell {SlagCell + 1}'s slag into the pot", SlagSpot(SlagCell), SlagFace(SlagCell), Work.Test, 24).Role = 3;
        if (Casting == 1) Ask("cast", $"starting the caster: {BaseCatalog.Of(CastItem).Name}", CastSpot, CastFace, Work.Test, 14).Role = 1;
    }

    /// <summary>The regolith the bunker would take now (kg).</summary>
    public double BunkerRoom => HopperCapKg - RawKg;
}
