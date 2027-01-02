using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// The propellant plant of Mars (user 01-01-2027: "alguna maquina de extracion para hacer metano y oxigeno liquidos y poder recargarlos en la ship"). Carbon dioxide out of the air and
/// water out of the ice: CO2 + 2 H2O -> CH4 + 2 O2 (electrolysis and Sabatier). Only power limits it. Its own two tanks are small, between one ship and the next:
/// the big tank is the ship, by way of a refuelling robot (MarsSqd).
/// </summary>
internal static class MarsWorks
{
    public sealed class Plant
    {
        public int SiteId;
        public bool On = true;
        public int Mode = 1;
        public double LoxKg, Ch4Kg, MadeKg, GivenKg, PipedKg;
        public double RateKgH;
        /// <summary>Of it, the oxygen; and what its machines do: with one tank full they run as hard for the other alone (433).</summary>
        public double LoxKgH, WorkKgH;
        public double Ch4KgH => Math.Max(0, RateKgH - LoxKgH);
        public bool Full;
        public string Status = "";
        /// <summary>The big one (431), and how many of its three lines are in: both follow its site (Of).</summary>
        public bool Farm; public int Lines = 1;
        public double WaterSentKg;
        public double LoxCap => Farm ? FarmLoxCap : MarsWorks.LoxCap;
        public double Ch4Cap => LoxCap / Mix;
        public double KwhKg => Farm ? FarmKwhKg : MarsWorks.KwhKg;
        /// <summary>What it asks for: its mode, or all its lines can take.</summary>
        public double WantW => Farm ? Math.Min(FarmModes[Math.Clamp(Mode, 0, 2)].w, Lines * LineW) : Modes[Math.Clamp(Mode, 0, 2)].w;
        /// <summary>How hard it works, of what its lines can do (what moves and smokes goes by it).</summary>
        public double Load => Farm ? Lines > 0 ? Math.Clamp(WorkKgH / (Lines * LineW / 1000 / FarmKwhKg), 0, 1) : 0 : Math.Clamp(WorkKgH / KgH(Modes[2].w), 0, 1);
    }

    // ------------------------------------------------------------------ the fuel farm, level 2 (431)
    public const string FarmId = "mars_plant_t2";
    /// <summary>A kilo of propellant there: hot cells fed with the reactors' own steam split water with less electricity (36 kWh a kilo of hydrogen), and big machines lose less.</summary>
    public const double FarmKwhKg = 5.0, LineW = 20e6, FarmLoxCap = 80e3, FarmIdleW = 150e3;
    /// <summary>Water a line's well gives over what its cells use (kg/h), for whoever is piped to it.</summary>
    public const double WaterOverKgH = 600;
    public static readonly (string name, double w)[] FarmModes = { ("ECO", 10e6), ("NORMAL", 30e6), ("MAX", 60e6) };
    /// <summary>Lines of machines that are in, piped and wired.</summary>
    public static int LinesUp(Site s)
    {
        if (s.Bp.Id != FarmId) return s.Complete ? 1 : 0;
        int n = 0;
        foreach (string st in new[] { BaseCatalog.FarmWired, BaseCatalog.FarmSecond, BaseCatalog.FarmThird }) { if (s.Stage <= s.StageIndex(x => x.Name == st)) break; n++; }
        return n;
    }
    public static bool IsPlant(Site s) => s.Bp.Id is "mars_plant" or FarmId;
    /// <summary>It can work: finished, or the farm with its first line wired, the others still going in.</summary>
    public static bool Ready(Site s) => IsPlant(s) && !s.Demolish && LinesUp(s) > 0;

    /// <summary>Energy for a kilo of propellant: nearly all of it splits water (50 kWh a kilo of hydrogen); the rest is the air's compressors, the well's heat and making both liquid.</summary>
    public const double KwhKg = 6.5;
    /// <summary>Oxygen to methane by mass, as the Raptors burn them. The reaction gives 4.0: what is over is let out.</summary>
    public const double Mix = 3.6;
    public const double LoxCap = 5000, Ch4Cap = LoxCap / Mix, IdleW = 3000, Reach = 150;
    /// <summary>What it takes of each for a kilo of propellant.</summary>
    public const double WaterPerKg = 2.25 / (1 + Mix), Co2PerKg = 2.75 / (1 + Mix);
    public static readonly (string name, double w)[] Modes = { ("ECO", 250e3), ("NORMAL", 1e6), ("MAX", 2.5e6) };
    public static double KgH(double w) => w / 1000 / KwhKg;

    public static readonly Dictionary<int, Plant> Plants = new();
    public static Plant? Of(Site s)
    {
        if (!IsPlant(s)) return null;
        if (!Plants.TryGetValue(s.Id, out Plant? p)) Plants[s.Id] = p = new Plant { SiteId = s.Id };
        p.Farm = s.Bp.Id == FarmId; p.Lines = p.Farm ? LinesUp(s) : 1;
        return p;
    }
    public static bool Is(Site s) => IsPlant(s) || s.Bp.Id == "mars_sqd";

    public static double DemandW(Site s)
    {
        if (Of(s) is { } p) return !Ready(s) || !p.On ? 0 : p.Full ? p.Farm ? FarmIdleW : IdleW : p.WantW;
        if (!s.Complete) return 0;
        return MarsSqd.DemandW(s);
    }

    /// <summary>clock seconds of it with this share of the power it asked for. Pure but for the plant itself (bench MARSWORK=1).</summary>
    public static void Make(Plant p, double supply, double clock)
    {
        p.RateKgH = p.LoxKgH = p.WorkKgH = 0;
        if (!p.On || supply < 0.005 || clock <= 0) return;
        double want = p.WantW / 1000 / p.KwhKg * Math.Clamp(supply, 0, 1) * clock / 3600;
        // each into its own tank: with one full the other goes on, and what has no room is let out (user 01-01-2027: "si uno esta a tope el otro se para")
        double c0 = want / (1 + Mix), ch4 = Math.Clamp(p.Ch4Cap - p.Ch4Kg, 0, c0), lox = Math.Clamp(p.LoxCap - p.LoxKg, 0, c0 * Mix);
        p.Ch4Kg += ch4; p.LoxKg += lox; p.MadeKg += ch4 + lox;
        p.RateKgH = (ch4 + lox) / clock * 3600; p.LoxKgH = lox / clock * 3600;
        p.WorkKgH = Math.Max(ch4, lox / Mix) * (1 + Mix) / clock * 3600;
    }

    /// <summary>Out of its tanks, oxygen and methane as they are burnt: up to kg of both. What is given.</summary>
    public static (double lox, double ch4) Take(Plant p, double kg)
    {
        double ch4 = Math.Max(0, Math.Min(kg / (1 + Mix), Math.Min(p.Ch4Kg, p.LoxKg / Mix)));
        p.Ch4Kg -= ch4; p.LoxKg -= ch4 * Mix; p.GivenKg += ch4 * (1 + Mix);
        return (ch4 * Mix, ch4);
    }

    /// <summary>Out of its tanks, up to so much of each, whatever there is of the other.</summary>
    public static (double lox, double ch4) Give(Plant p, double lox, double ch4)
    {
        lox = Math.Clamp(lox, 0, Math.Max(0, p.LoxKg)); ch4 = Math.Clamp(ch4, 0, Math.Max(0, p.Ch4Kg));
        p.LoxKg -= lox; p.Ch4Kg -= ch4; p.GivenKg += lox + ch4;
        return (lox, ch4);
    }

    /// <summary>The plants a robot's station is fed by.</summary>
    public static IEnumerable<Site> Near(Site sqd) => Sites.Where(s => Ready(s) && s.Body == sqd.Body && (s.Origin - sqd.Origin).Length() < Reach);

    /// <summary>Both its outlets on the pipes of this station's two inlets, however far (428).</summary>
    public static bool Piped(Site sqd, Site plant) => BaseFluids.Joined(sqd, 0, plant, 0) && BaseFluids.Joined(sqd, 1, plant, 1);

    /// <summary>The plants a station draws from: those near it, by the hoses it lays itself, and those piped to it.</summary>
    public static IEnumerable<Site> Fed(Site sqd) => Sites.Where(s => Ready(s) && s.Body == sqd.Body && ((s.Origin - sqd.Origin).Length() < Reach || Piped(sqd, s)));

    /// <summary>Propellant in the big tanks piped to a station, as it is burnt (kg of both).</summary>
    public static double InPipes(Site sqd) => Math.Min(BaseFluids.Stock(sqd, 1, Fluid.LCH4), BaseFluids.Stock(sqd, 0, Fluid.LOX) / Mix) * (1 + Mix);

    /// <summary>Out of those tanks: up to kg of both.</summary>
    public static (double lox, double ch4) TakePiped(Site sqd, double kg)
    {
        double all = Math.Min(Math.Max(0, kg), InPipes(sqd));
        return all <= 0 ? (0, 0) : (BaseFluids.Draw(sqd, 0, Fluid.LOX, all * Mix / (1 + Mix)), BaseFluids.Draw(sqd, 1, Fluid.LCH4, all / (1 + Mix)));
    }

    /// <summary>What a plant has into its pipes: their tanks, a habitat's oxygen.</summary>
    public static void Send(Site s, Plant p, double dt)
    {
        double o = BaseFluids.PortConnected(s, 0) ? BaseFluids.Offer(s, 0, Fluid.LOX, p.LoxKg, dt) : 0, c = BaseFluids.PortConnected(s, 1) ? BaseFluids.Offer(s, 1, Fluid.LCH4, p.Ch4Kg, dt) : 0;
        p.LoxKg -= o; p.Ch4Kg -= c; p.PipedKg += o + c;
        // its wells give more water than the cells use: to the base, if it is piped (habitats, farms, big tanks)
        if (p.Farm && p.Load > 0.02 && BaseFluids.PortConnected(s, 2)) p.WaterSentKg += BaseFluids.Offer(s, 2, Fluid.Water, WaterOverKgH * p.Lines * p.Load * dt / 3600, dt);
    }

    public static void Update(double clock)
    {
        // in slices: its little tanks fill in hours, a step of a big warp is days
        int n = Math.Clamp((int)Math.Ceiling(clock / 1800), 1, 240);
        double h = clock / n;
        var plants = Sites.Where(IsPlant).ToList();
        foreach (Site s in plants) { Plant p = Of(s)!; p.RateKgH = p.LoxKgH = p.WorkKgH = 0; }
        var made = new (double all, double lox, double work)[plants.Count];
        var piped = plants.Select(s => Ready(s) && (BaseFluids.PortConnected(s, 0) || BaseFluids.PortConnected(s, 1) || s.Bp.Ports.Count > 2 && BaseFluids.PortConnected(s, 2))).ToArray();
        for (int k = 0; k < n; k++)
        {
            for (int i = 0; i < plants.Count; i++)
                if (plants[i] is { } s && Ready(s) && Of(s) is { } p) { Make(p, Supply(s, p), h); made[i].all += p.RateKgH / n; made[i].lox += p.LoxKgH / n; made[i].work += p.WorkKgH / n; }
            MarsSqd.Flow(h);
            for (int i = 0; i < plants.Count; i++) if (piped[i]) Send(plants[i], Of(plants[i])!, h);
        }
        for (int i = 0; i < plants.Count; i++)
        {
            Site s = plants[i]; Plant p = Of(s)!; double sup = Supply(s, p);
            (p.RateKgH, p.LoxKgH, p.WorkKgH) = made[i];
            double at = p.Full ? 0.97 : 0.999; bool oFull = p.LoxKg > p.LoxCap * at, cFull = p.Ch4Kg > p.Ch4Cap * at;
            p.Full = oFull && cFull;
            p.Status = !Ready(s) ? "being built" : !p.On ? "STOPPED (player)" : p.Full ? "TANKS FULL: pipe it to bigger tanks, or connect the refuelling robot to a ship"
                : sup < 0.005 ? BasePower.JunctionUp(s) && BasePower.NetOf(s) is { Gen: > 1 } ? "NO SPARE POWER: the rest of the base uses it all" : "NO POWER: cable its junction to the grid"
                : $"MAKING {p.RateKgH:#,0} kg/h{(sup < 0.99 ? $" (power {sup * 100:0} %)" : "")}{(p.Farm && p.Lines < 3 ? $", {p.Lines} of 3 lines" : "")}{(oFull ? ": OXYGEN FULL, methane only" : cFull ? ": METHANE FULL, oxygen only" : "")}";
        }
        MarsSqd.Update(clock);
    }

    /// <summary>Full, it asks only for its coolers' power: the share of what it got says nothing of what it would get.</summary>
    private static double Supply(Site s, Plant p) => MiningWorld.SupplyOf(s);

    // ------------------------------------------------------------------ saved
    public sealed class SavedPlant { public int Site { get; set; } public double[] V { get; set; } = Array.Empty<double>(); }
    public sealed class Saved { public List<SavedPlant> Plants { get; set; } = new(); public List<MarsSqd.SavedRobot> Robots { get; set; } = new(); }

    public static Saved? Save() => Plants.Count == 0 && MarsSqd.Robots.Count == 0 ? null : new()
    {
        Plants = Plants.Values.Select(p => new SavedPlant { Site = p.SiteId, V = new[] { p.On ? 1 : 0, p.Mode, p.LoxKg, p.Ch4Kg, p.MadeKg, p.GivenKg, p.PipedKg, p.WaterSentKg } }).ToList(),
        Robots = MarsSqd.Save(),
    };

    public static void Load(Saved? f)
    {
        Reset();
        if (f == null) return;
        foreach (SavedPlant r in f.Plants)
            if (r.V is { Length: >= 6 } v) Plants[r.Site] = new Plant { SiteId = r.Site, On = v[0] > 0, Mode = (int)v[1], LoxKg = v[2], Ch4Kg = v[3], MadeKg = v[4], GivenKg = v[5], PipedKg = v.Length > 6 ? v[6] : 0, WaterSentKg = v.Length > 7 ? v[7] : 0 };
        MarsSqd.Load(f.Robots);
    }

    public static void Reset() { Plants.Clear(); MarsSqd.Reset(); FuelFarmFx.Reset(); }
}
