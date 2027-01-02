using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Base;
using KittenJeb.Util;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The science account (user 12-14, phase 5 prepared, NOT played yet): every point of science the surface kit earns (data sent home, laser
/// ranging, samples on Earth), with a log of events and the missions an agency would set. Phase 5 (money, contracts, the RTS) is to read it:
/// Points / ByWhat / ReturnedKg, Events, and Missions (each with its goal and progress); nothing pays out yet - Enabled stays false.
/// </summary>
internal static class SciLedger
{
    /// <summary>Phase 5 (user 12-14: "sí, mete mejoras etc. para poder ir más rápido en investigaciones, más baratas, incluso ya investigar alguna
    /// parte"): the science sent home goes into a bank the colony spends - lab-days on a research, permanent upgrades - and missions pay.</summary>
    public const bool Enabled = true;

    /// <summary>Unspent science points (what reached the Earth, less what was spent).</summary>
    public static double Bank;
    /// <summary>Points that go by themselves into the first queued research (as lab-days) when Auto is on.</summary>
    public static bool Auto = true;
    public static int SpeedLv, CostLv;
    public static readonly HashSet<string> Paid = new();
    // balance: a full ALSEP sends ~120 pts / game hour = ~2900 a day = ~3 lab-days a day (a lab gives 1 lab-day a day): it helps, it does not
    // replace the labs; upgrades cost about a day (and then several) of a full station's data
    public const double PtsPerLabDay = 1000;
    public const int SpeedMax = 5, CostMax = 3;
    public static double SpeedMul => (1 + 0.10 * SpeedLv) * BigSats.ScopeOps.LabBonus;
    public static double CostMul => 1 - 0.10 * CostLv;
    public static double SpeedPrice => 2000 * Math.Pow(2, SpeedLv);
    public static double CostPrice => 5000 * Math.Pow(2.5, CostLv);

    public static double Points;
    public static double ReturnedKg;
    public static readonly Dictionary<string, double> ByWhat = new();
    public static readonly List<(double t, string what, double pts)> Events = new();

    public static void Add(double pts, string what)
    {
        if (pts <= 0 || double.IsNaN(pts)) return;
        Points += pts;
        // (12-25) and money: what is home already is paid at once, the rest when somebody sends it to NASA
        if (what.StartsWith("samples on Earth", StringComparison.Ordinal)) Econ.Money.Gain(pts * 5 * Econ.Findings.PerPoint, "Samples brought to the Earth");
        else Econ.Findings.Add(char.ToUpperInvariant(what[0]) + what[1..], pts * Econ.Findings.PerPoint);
        if (Enabled) { Bank += pts; if (Auto) Spend(Bank, ""); }
        ByWhat[what] = (ByWhat.TryGetValue(what, out double v) ? v : 0) + pts;
        // the log keeps one line per kind of event per game hour (the data trickle in every second)
        double now = KsaBridge.Now;
        int last = Events.FindLastIndex(e => e.what == what);
        if (last >= 0 && now - Events[last].t < 3600) Events[last] = (Events[last].t, what, Events[last].pts + pts);
        else Events.Add((now, what, pts));
        if (Events.Count > 300) Events.RemoveAt(0);
    }

    // ------------------------------------------------------------------ the missions phase 5 will pay for (goals and progress only)
    public sealed record Mission(string Id, string Name, string Goal, Func<double> Progress, double Credits, double Research);

    public static readonly Mission[] Missions =
    {
        new("alsep", "Complete science station", "Central station deployed and aimed, RTG fuelled, and seismometer, magnetometer, spectrometer and heat flow wired and working.",
            () => Frac(new[] { Kind.Station, Kind.Rtg, Kind.Seismo, Kind.Magneto, Kind.SolarWind, Kind.HeatFlow }.Count(k => SciWorld.Things.Any(t => t.K == k && t.W == Where.Ground && (t.Deployed || t.Fuelled) && (k == Kind.Station || k == Kind.Rtg || t.Powered))), 6), 120, 40),
        new("ranging", "Measure the distance to the Earth", "Retroreflector aimed at the Earth with a quality of 80 % or more.",
            () => SciWorld.Things.Where(t => t.K == Kind.Retro && t.Deployed).Select(t => t.Quality / 0.8).DefaultIfEmpty(0).Max(), 30, 10),
        new("samples5", "5 kg of samples", "Bring 5 kg of documented samples to Earth.", () => ReturnedKg / 5, 80, 30),
        new("ice", "Polar ice", "Bring icy regolith to Earth in the cold container without it sublimating.",
            () => SciWorld.Samples.Any(s => s.Type == SciCatalog.Rock.Ice && s.Returned && s.WarmS < 3600) ? 1 : 0, 150, 60),
        new("core", "Deep core", "Take a core of 30 cm or more with the hammer and bring it home.",
            () => SciWorld.Samples.Any(s => s.Type == SciCatalog.Rock.Core && s.Kg >= 0.6 && s.Returned) ? 1 : 0, 50, 25),
        new("plants", "Plants on the Moon", "The plants of the LEAF chamber complete their growth.",
            () => SciWorld.Things.Where(t => t.K == Kind.Leaf).Select(t => t.Growth).DefaultIfEmpty(0).Max(), 60, 30),
        new("lda", "Dielectric map", "Ten dielectric probe measurements at different spots (more than 5 m apart).",
            () => SciWorld.Things.Where(t => t.K == Kind.LdaBox).Select(t => t.Spots.Count / 10.0).DefaultIfEmpty(0).Max(), 40, 20),
    };

    private static double Frac(int n, int of) => (double)n / of;

    // ------------------------------------------------------------------ phase 5: the colony spends the science
    /// <summary>The research the points go to: the one named, else the first queued one that is available (any lab), else "".</summary>
    public static ResearchNode? Target(string id = "")
    {
        if (id.Length > 0) return ResearchTree.All.TryGetValue(id, out ResearchNode? n) && Research.Available(n) ? n : null;
        foreach (string q in Research.Queue)
            if (ResearchTree.All.TryGetValue(q, out ResearchNode? n) && Research.Available(n) && Research.Of(q).Days < n.Days) return n;
        return null;
    }

    /// <summary>Spends up to 'pts' of the bank as lab-days on a research (its days only: its materials still come by robot). Returns the points spent.</summary>
    public static double Spend(double pts, string id)
    {
        if (Target(id) is not ResearchNode n) return 0;
        double left = Math.Max(0, n.Days - Research.Of(n.Id).Days) * PtsPerLabDay;
        double use = Math.Min(Math.Min(pts, Bank), left);
        if (use <= 1e-9) return 0;
        Bank -= use;
        bool was = Research.Done(n.Id);
        Research.Add(n.Id, use / PtsPerLabDay);
        if (!was && Research.Done(n.Id)) Log.Info($"science: the HLS's science finished the research '{n.Name}'");
        return use;
    }

    public static bool BuySpeed()
    {
        if (SpeedLv >= SpeedMax || Bank < SpeedPrice) return false;
        Bank -= SpeedPrice;
        SpeedLv++;
        Research.Invalidate();
        SciWorld.Say($"Upgrade bought: labs +{SpeedLv * 10} % faster.");
        return true;
    }

    public static bool BuyCost()
    {
        if (CostLv >= CostMax || Bank < CostPrice) return false;
        Bank -= CostPrice;
        CostLv++;
        SciWorld.Say($"Upgrade bought: research asks for {CostLv * 10} % less material.");
        return true;
    }

    /// <summary>Every few seconds: a mission done pays its research once (as points: Research x 100 into the bank, 1 to 6 lab-days).</summary>
    public static void PayMissions()
    {
        if (!Enabled) return;
        foreach (Mission m in Missions)
        {
            if (Paid.Contains(m.Id)) continue;
            double p = 0;
            try { p = m.Progress(); } catch { }
            if (p < 1) continue;
            Paid.Add(m.Id);
            double pts = m.Research * 100;
            Bank += pts;
            Events.Add((KsaBridge.Now, $"mission: {m.Name}", pts));
            SciWorld.Say($"Mission accomplished: {m.Name}! +{pts:0} points for the colony's research.");
            Log.Info($"science: mission '{m.Id}' done, {pts:0} points to the bank");
            if (Auto) Spend(Bank, "");
        }
    }

    // ------------------------------------------------------------------ save
    public sealed class Saved
    {
        public double Points { get; set; }
        public double ReturnedKg { get; set; }
        public Dictionary<string, double> ByWhat { get; set; } = new();
        public List<double> EventT { get; set; } = new();
        public List<string> EventWhat { get; set; } = new();
        public List<double> EventPts { get; set; } = new();
        public double Bank { get; set; }
        public bool Auto { get; set; } = true;
        public int SpeedLv { get; set; }
        public int CostLv { get; set; }
        public List<string> Paid { get; set; } = new();
    }

    public static Saved Save() => new()
    {
        Points = Points, ReturnedKg = ReturnedKg, ByWhat = new Dictionary<string, double>(ByWhat),
        EventT = Events.Select(e => e.t).ToList(), EventWhat = Events.Select(e => e.what).ToList(), EventPts = Events.Select(e => e.pts).ToList(),
        Bank = Bank, Auto = Auto, SpeedLv = SpeedLv, CostLv = CostLv, Paid = Paid.ToList(),
    };

    public static void Reset() { Points = 0; ReturnedKg = 0; ByWhat.Clear(); Events.Clear(); Bank = 0; Auto = true; SpeedLv = 0; CostLv = 0; Paid.Clear(); Research.Invalidate(); }

    public static void Load(Saved? s)
    {
        if (s == null) return;
        Points = s.Points;
        ReturnedKg = s.ReturnedKg;
        foreach (var kv in s.ByWhat) ByWhat[kv.Key] = kv.Value;
        for (int i = 0; i < s.EventT.Count && i < s.EventWhat.Count && i < s.EventPts.Count; i++) Events.Add((s.EventT[i], s.EventWhat[i], s.EventPts[i]));
        Bank = s.Bank;
        Auto = s.Auto;
        SpeedLv = Math.Clamp(s.SpeedLv, 0, SpeedMax);
        CostLv = Math.Clamp(s.CostLv, 0, CostMax);
        foreach (string id in s.Paid ?? new()) Paid.Add(id);
        Research.Invalidate();
    }
}
