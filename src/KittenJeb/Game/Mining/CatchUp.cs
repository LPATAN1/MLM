using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// Production at high warp (user 11-14: "han estado 1 año minando" and only 15 t came out). The colony's real simulation - excavators, refinery,
/// printer, Optimus - runs at most RealCapS of game time a frame (exact motion, nothing walks through anything); above ~x3600 it falls behind the
/// clock (x2.6 M: ~700 times). The real simulation keeps running as it is (the robots still come and go); this adds, for the game time it could not
/// cover, what the colony really produces per simulated second: every refinery's finished products (ingots, bottles, feedstock crates) measured as
/// they are made, and the regolith its excavators deliver (that ground taken from their mine zones, so a zone empties as it would). The products go
/// straight into the Processed stockpiles near the refinery (no room: they stop). Rates over the last ~2 h of real simulation; nothing is added
/// until 1 h of it has been seen, nor for a refinery whose zones are dug out.
/// </summary>
internal static class CatchUp
{
    public const double RealCapS = 60, TauS = 7200, WarmS = 3600;

    private sealed class Rec
    {
        public double SimS, DugR, DugFrame, AddedKg;
        public readonly Dictionary<Item, double> R = new(), Acc = new(), Frame = new();
        public readonly Dictionary<Item, int> Added = new();
        public bool Full, DugOut;
        // the T1 plant's metals and oxygen by the kg (11-18: counting the lumpy taps gave 492 Si bars and no Fe/Ti/Al): Fe, Al, Si, Ti, O2
        public readonly double[] Last = new double[6], Kg = new double[6], KgAcc = new double[6];     // and Cu (434)
        public bool Seen;
        // what went down the pipes instead (LOX, water), kg; the water not piped, kg (40 kg bottles)
        public readonly double[] PipedKg = new double[2];
        public double WaterAcc, FeedAcc, ConcAcc;
    }

    private static readonly (Item it, double kg)[] KgItems = { (Item.IngotFe, 20), (Item.IngotAl, 15), (Item.IngotSi, 8), (Item.IngotTi, 10), (Item.O2Bottle, 10), (Item.IngotCu, MarsRecipes.CuIngotKg) };
    private static bool ByKg(Item it) => it is Item.IngotCu or Item.IngotFe or Item.IngotAl or Item.IngotSi or Item.IngotTi or Item.O2Bottle;

    private static readonly Dictionary<int, Rec> Recs = new();
    private static double _logAt;
    public static double ClockS, RealS;

    private static Rec Of(int site) { if (!Recs.TryGetValue(site, out var r)) Recs[site] = r = new Rec(); return r; }

    public static bool IsProduct(Item it) => it is Item.IngotCu or Item.IngotFe or Item.IngotAl or Item.IngotTi or Item.IngotSi or Item.O2Bottle or Item.H2Bottle or Item.WaterBottle or Item.FeedCrate;

    /// <summary>A refinery made a finished product (real simulation).</summary>
    public static void Made(int plantSite, Item it)
    {
        if (!IsProduct(it)) return;
        var r = Of(plantSite);
        r.Frame[it] = r.Frame.GetValueOrDefault(it) + 1;
    }

    /// <summary>An excavator emptied regolith into a refinery's hopper (real simulation).</summary>
    public static void Dug(int plantSite, double kg) => Of(plantSite).DugFrame += kg;

    /// <summary>Of what was just emptied, this came from a drill, not from the mine zones (the drills are counted by themselves: Drills.FeedKgH).</summary>
    public static void NotDug(int plantSite, double kg) => Of(plantSite).DugFrame -= kg;

    public static void Step(double gameDt, double realDt)
    {
        if (gameDt <= 0) return;
        ClockS += gameDt;
        RealS += realDt;
        double deficit = Math.Max(0, gameDt - realDt);
        foreach (Site s in Sites)
        {
            if (MiningWorld.T2Of(s) is RefineryT2 t2 && s.Complete) { StepT2(s, t2, realDt, deficit); continue; }
            if (s.Bp.Id == "printer" && s.Complete && MiningWorld.PrinterOf(s) is Printer pr) { if (deficit > 0) StepPrinter(s, pr, deficit); continue; }
            if (s.Bp.Id != "plant" || !s.Complete) continue;
            var r = Of(s.Id);
            if (realDt > 0)
            {
                double k = Math.Min(1, realDt / TauS);
                // the metals and oxygen by their kg made this frame (continuous, unlike the taps)
                if (MiningWorld.PlantOf(s) is MiningWorld.Plant pl)
                {
                    double[] cum = { pl.CumFe, pl.CumAl, pl.CumSi, pl.CumTi, pl.CumO2, pl.CumCu };
                    for (int i = 0; i < 6; i++)
                    {
                        double made = r.Seen ? Math.Max(0, cum[i] - r.Last[i]) : 0;
                        r.Last[i] = cum[i];
                        if (i == 4) Research.O2T1Kg += made;
                        r.Kg[i] += (made / realDt - r.Kg[i]) * k;
                    }
                    r.Seen = true;
                }
                foreach (Item it in r.R.Keys.Union(r.Frame.Keys).ToList())
                    r.R[it] = r.R.GetValueOrDefault(it) + (r.Frame.GetValueOrDefault(it) / realDt - r.R.GetValueOrDefault(it)) * k;
                r.DugR += (r.DugFrame / realDt - r.DugR) * k;
                r.Frame.Clear();
                r.DugFrame = 0;
                r.SimS += realDt;
            }
            // the T1 plant (11-18): its metals and oxygen from its own process model, no warm-up, no measuring (PlantSteady)
            if (deficit > 0 && MiningWorld.PlantOf(s) is MiningWorld.Plant ps)
            {
                var st = MiningWorld.PlantSteady(s, ps);
                if (st.regolith > 0)
                {
                    // the part its drills send comes from under them, not out of the mine zones
                    double drilled = Drills.FeedKgH(s), dug = MiningMachines.All.Count(m => m.Kind == "excavator" && m.Body == s.Body && (m.Pos - s.Origin).Length() < 2000) * 300.0;
                    double dshare = drilled + dug > 0 ? drilled / (drilled + dug) : 0;
                    double want = st.regolith * deficit / 3600, got = want * dshare + (dshare < 1 ? DigZones(s, want * (1 - dshare)) : 0);
                    double sc = want > 0 ? got / want : 0;
                    r.AddedKg += got;
                    if (got < want * 0.01) { if (!r.DugOut) Log.Info($"CatchUp: {s.Name}'s mine zones are dug out - no production added under warp"); r.DugOut = true; }
                    else
                    {
                        r.DugOut = false;
                        double[] kgh = { st.fe, st.al, st.si, st.ti, st.o2, st.cu };
                        for (int i = 0; i < 6; i++) r.Kg[i] = kgh[i] / 3600 * sc;            // kg/s, for the loop below
                        // 11-19 (user: "el LOX y el agua no van por las tuberías, solo a los stockpiles"): as the real plant, the oxygen goes into
                        // the pipe network first when its LOX outlet is piped (its tanks), only the rest into bottles; the ice's water the same
                        double o2Pipe = 0;
                        Research.O2T1Kg += r.Kg[4] * deficit;
                        if (MiningWorld.StageBuilt(s, "Reduction") && BaseFluids.PortConnected(s, 0))
                        {
                            o2Pipe = BaseFluids.Offer(s, 0, Fluid.LOX, r.Kg[4] * deficit, deficit);
                            r.PipedKg[0] += o2Pipe;
                        }
                        double water = st.water / 3600 * sc * deficit;
                        if (water > 0 && MiningWorld.StageBuilt(s, "Beneficiation"))
                        {
                            double wp = BaseFluids.PortConnected(s, 1) ? BaseFluids.Offer(s, 1, Fluid.Water, water, deficit) : 0;
                            r.PipedKg[1] += wp;
                            r.WaterAcc += water - wp;
                            int nb = (int)Math.Floor(r.WaterAcc / 40);
                            if (nb > 0)
                            {
                                int putW = Spawn(Item.WaterBottle, nb, s.Origin);
                                r.WaterAcc = putW < nb ? Math.Min(r.WaterAcc, 40) : r.WaterAcc - putW * 40;
                                if (putW > 0) r.Added[Item.WaterBottle] = r.Added.GetValueOrDefault(Item.WaterBottle) + putW;
                            }
                        }
                        // 12-23 (user: "por qué cuesta tanto crear sinter feedstock"): the crates were not in this model at all - thousands of ingots under
                        // warp and not one crate, the printer waiting. As the real plant: from the tailings, while fewer than FeedKeep are in hand
                        if (st.tail > 0)
                        {
                            r.FeedAcc += st.tail / 3600 * sc * deficit;
                            int room = Math.Max(0, MiningWorld.FeedWant - MiningWorld.FeedInHand()), nf = Math.Min(room, (int)Math.Min(1e6, Math.Floor(r.FeedAcc / MiningWorld.CrateKg)));
                            int putF = nf > 0 ? Spawn(Item.FeedCrate, nf, s.Origin) : 0;
                            r.FeedAcc = Math.Min(r.FeedAcc - putF * MiningWorld.CrateKg, MiningWorld.CrateKg);      // what is not wanted goes to the reject pile
                            if (putF > 0) r.Added[Item.FeedCrate] = r.Added.GetValueOrDefault(Item.FeedCrate) + putF;
                        }
                        // the plagioclase the labs take (12-23): the same, up to ConcWant crates
                        int concRoom = MiningWorld.ConcWant - CountItem(Item.AnorthiteCrate);
                        if (st.conc > 0 && concRoom > 0)
                        {
                            r.ConcAcc += st.conc / 3600 * sc * deficit;
                            int nc = Math.Min(concRoom, (int)Math.Min(1e6, Math.Floor(r.ConcAcc / MiningWorld.CrateKg))), putC = nc > 0 ? Spawn(Item.AnorthiteCrate, nc, s.Origin) : 0;
                            r.ConcAcc = Math.Min(r.ConcAcc - putC * MiningWorld.CrateKg, MiningWorld.CrateKg);
                            if (putC > 0) r.Added[Item.AnorthiteCrate] = r.Added.GetValueOrDefault(Item.AnorthiteCrate) + putC;
                        }
                        for (int i = 0; i < 6; i++)
                        {
                            r.KgAcc[i] += r.Kg[i] * deficit - (i == 4 ? o2Pipe : 0);
                            var (kit, per) = KgItems[i];
                            int n = (int)Math.Floor(r.KgAcc[i] / per);
                            if (n <= 0) continue;
                            int put = Spawn(kit, n, s.Origin);
                            r.KgAcc[i] -= put * per;
                            if (i != 4) ps.IngotsMade += put;                       // 12-24: the tier 2 gate counts them, they were left out
                            r.Added[kit] = r.Added.GetValueOrDefault(kit) + put;
                            if (put < n) { r.KgAcc[i] = Math.Min(r.KgAcc[i], per); if (!r.Full) Log.Info($"CatchUp: {s.Name}: Processed stockpiles full - {BaseCatalog.Of(kit).Name} stops piling up under warp"); r.Full = true; }
                        }
                    }
                }
                continue;
            }
            if (deficit <= 0 || r.SimS < WarmS) continue;
            // the ground it would have dug in that time, out of its excavators' zones (none left: nothing more is made from new regolith)
            double scale = 1;
            if (r.DugR > 1e-6)
            {
                double want = r.DugR * deficit, got = DigZones(s, want);
                scale = got / want;
                r.AddedKg += got;
                if (got < want * 0.01) { if (!r.DugOut) Log.Info($"CatchUp: {s.Name}'s mine zones are dug out - no production added under warp"); r.DugOut = true; continue; }
                r.DugOut = false;
            }
            for (int i = 0; i < 6; i++)
            {
                if (r.Kg[i] <= 0) continue;
                r.KgAcc[i] += r.Kg[i] * deficit * scale;
                var (kit, per) = KgItems[i];
                int n = (int)Math.Floor(r.KgAcc[i] / per);
                if (n <= 0) continue;
                int put = Spawn(kit, n, s.Origin);
                r.KgAcc[i] -= put * per;
                r.Added[kit] = r.Added.GetValueOrDefault(kit) + put;
                if (put < n) { r.KgAcc[i] = Math.Min(r.KgAcc[i], per); if (!r.Full) Log.Info($"CatchUp: {s.Name}: Processed stockpiles full - {BaseCatalog.Of(kit).Name} stops piling up under warp"); r.Full = true; }
            }
            foreach (var (it, rate) in r.R)
            {
                if (rate <= 0 || ByKg(it)) continue;
                if (it == Item.FeedCrate && !MiningWorld.FeedWanted()) continue;                // as the real plant: only while fewer than FeedKeep are in hand
                double acc = r.Acc.GetValueOrDefault(it) + rate * deficit * scale;
                int n = (int)Math.Floor(acc);
                if (n > 0)
                {
                    int put = Spawn(it, n, s.Origin);
                    acc -= put;
                    r.Added[it] = r.Added.GetValueOrDefault(it) + put;
                    if (put < n)
                    {
                        acc = Math.Min(acc, 1);
                        if (!r.Full) Log.Info($"CatchUp: {s.Name}: Processed stockpiles full - {BaseCatalog.Of(it).Name} stops piling up under warp");
                        r.Full = true;
                    }
                    else r.Full = false;
                }
                r.Acc[it] = acc;
            }
        }
        double wall = Environment.TickCount64 / 1000.0;
        if (deficit > 0 && wall - _logAt > 10 && Recs.Count > 0)
        {
            _logAt = wall;
            foreach (var (id, r) in Recs)
                if (r.Added.Count > 0 || r.PipedKg[0] + r.PipedKg[1] > 0)
                    Log.Info($"CatchUp: site {id}: real simulation covers {RealS / Math.Max(1, ClockS) * 100:0.#} % of the clock; added so far: {string.Join(", ", r.Added.Select(x => $"{x.Value} {BaseCatalog.Of(x.Key).Name}"))}; piped {r.PipedKg[0] / 1000:0.0} t LOX, {r.PipedKg[1] / 1000:0.0} t water; {r.AddedKg / 1000:0.0} t of regolith dug");
        }
    }

    /// <summary>A 3D printer at high warp (user 11-19: "las impresoras no funcionan con el warp ... se hacen como si tuvieran un máximo"): the real
    /// simulation gives it at most RealCapS of game time a frame; for the rest, its queue (then AUTO, as the real one: what the sites are short of)
    /// printed back to back from the colony's materials, each print its recipe's time (at its power and research) plus HandleMin for the operators'
    /// loading and unloading. Only with its crew there (two Optimus). The part on the plate comes first (user 12-24: "por mucho que haga warp va al
    /// mismo ratio": past ~x3600 it kept its own pace while the rest of the queue was made unseen), the queue gets what is left.</summary>
    private const double HandleMin = 3;
    private static readonly Dictionary<int, double> PrintBudget = new();

    private static void StepPrinter(Site s, Printer pr, double deficit)
    {
        if (pr.Supply < 0.05) return;
        double t = pr.Advance(deficit * pr.Supply * MiningWorld.Speed);      // game seconds of printing
        if (pr.Present == 0 || t <= 0) return;
        t += PrintBudget.GetValueOrDefault(s.Id);
        var r = Of(s.Id);
        for (int guard = 0; guard < 2000; guard++)
        {
            Item next = MiningWorld.NextPrint(pr, out int qa);
            if (next == Item.None || pr.Of(next) is not Recipe rc) { t = 0; break; }          // nothing to print: the time is not banked
            double need = (rc.Minutes * Research.M(Stat.PrintTime) + HandleMin) * 60;
            if (t < need) break;
            if (!rc.In.All(x => CountItem(x.item) >= x.n)) { t = 0; break; }   // short of materials: waits
            foreach (var (it, n) in rc.In) Take(it, n);
            if (qa >= 0) pr.Queue.RemoveAt(qa);
            Spawn(next, 1, s.Origin);
            pr.Made++;
            r.Added[next] = r.Added.GetValueOrDefault(next) + 1;
            t -= need;
        }
        PrintBudget[s.Id] = t;
    }

    /// <summary>The refinery T2 at high warp (11-17): what its trucks deliver per simulated second (measured), dug out of its mine zones for the
    /// time not covered - no more than its bunker's room and what its elevator lifts (the plant never "eats" ground it could not process) - then
    /// the process run for that time (its taps unseen).</summary>
    private static void StepT2(Site s, RefineryT2 t, double realDt, double deficit)
    {
        var r = Of(s.Id);
        if (realDt > 0)
        {
            double k = Math.Min(1, realDt / TauS);
            r.DugR += (r.DugFrame / realDt - r.DugR) * k;
            r.DugFrame = 0;
            r.SimS += realDt;
        }
        if (deficit <= 0) return;
        // its drills' ore (12-23): from their own rate and their trucks', no measuring
        double lift = t.BunkerRoom + RefineryT2.ElevKgH * deficit / 3600, drill = Math.Min(Drills.FeedKgH(s) * deficit / 3600, lift);
        if (drill > 1)
        {
            double put = Math.Min(drill, t.BunkerRoom), n = t.RawKg > 100 ? t.RawKg : 0;
            bool mars = s.Body == "Mars"; double feo = n > 0 ? t.RawFeO / n : mars ? 0.18 : 0.08, ti = n > 0 ? t.RawTiO2 / n : 0.02, al = n > 0 ? t.RawAl2O3 / n : mars ? 0.10 : 0.28, fe = n > 0 ? t.RawFeMetal / n : mars ? 0.001 : 0.004, w = n > 0 ? t.RawH2O / n : mars ? 0.03 : 0;
            t.Deliver(put, put * feo, put * ti, put * al, put * fe, put * w, 0);
            r.DugFrame -= put;
            r.AddedKg += put;
        }
        if (r.SimS < WarmS) { if (drill > 1) t.CatchUpRun(s, deficit); return; }
        double want = Math.Min(r.DugR * deficit, lift - drill);
        if (want > 1)
        {
            double got = DigZones(s, want);
            if (got < want * 0.01) { if (!r.DugOut) Log.Info($"CatchUp: {s.Name}'s mine zones are dug out - only its bunker is processed under warp"); r.DugOut = true; }
            else r.DugOut = false;
            if (got > 0)
            {
                // the bunker's own make-up (else a highland soil's)
                double n = t.RawKg > 100 ? t.RawKg : 0;
                bool mars = s.Body == "Mars"; double feo = n > 0 ? t.RawFeO / n : mars ? 0.17 : 0.06, ti = n > 0 ? t.RawTiO2 / n : mars ? 0.01 : 0.005, al = n > 0 ? t.RawAl2O3 / n : mars ? 0.10 : 0.26, fe = n > 0 ? t.RawFeMetal / n : 0.001, w = n > 0 ? t.RawH2O / n : mars ? 0.03 : 0, ro = n > 0 ? t.RawRocks / n : 0.05;
                double put = Math.Min(got, t.BunkerRoom);
                t.Deliver(put, put * feo, put * ti, put * al, put * fe, put * w, put * ro);
                r.DugFrame -= put;                                           // not measured as the trucks' (it would feed itself)
                r.AddedKg += got;
            }
        }
        t.CatchUpRun(s, deficit);
    }

    /// <summary>One line for the refinery panel.</summary>
    public static string Status(int plantSite)
    {
        if (!Recs.TryGetValue(plantSite, out var r)) return "";
        string added = r.Added.Count == 0 ? "nothing yet" : string.Join(", ", r.Added.Where(x => x.Value > 0).Select(x => $"{x.Value} {HudKit.Short(BaseCatalog.Of(x.Key).Name)}"));
        return $"high-warp production: real simulation {RealS / Math.Max(1, ClockS) * 100:0.#} % of the clock{(r.SimS < WarmS ? " (measuring its rates)" : "")}; added {added}{(r.DugOut ? " - ZONES DUG OUT" : "")}{(r.Full ? " - STOCKPILES FULL" : "")}";
    }

    /// <summary>kg of regolith taken evenly from the cells of the mine zones this refinery's excavators work (not below the strip depth).</summary>
    private static double DigZones(Site plant, double kg)
    {
        // the active mine zones within 2 km of the refinery (its excavators' AreaId is 0 between lanes or while charging)
        if (BodyOf(plant) is not KSA.Celestial body) return 0;
        var zones = MiningWorld.Areas.Where(a => a.Kind == "mine" && !a.Paused && a.Body == body.Id && a.Mined.Length > 0 && (a.Origin - plant.Origin).Length() < 2000).ToList();
        if (zones.Count == 0) return 0;
        double cellKgPerM = MiningWorld.DensityKgM3 * MiningWorld.CellM * MiningWorld.CellM;
        double got = 0;
        for (int pass = 0; pass < 4 && got < kg * 0.999; pass++)
        {
            int open = zones.Sum(a => { var cp = MiningWorld.Caps(a); int c = 0; for (int i = 0; i < a.Mined.Length; i++) if (a.Mined[i] < cp[i] - 1e-4) c++; return c; });
            if (open == 0) break;
            double depth = (kg - got) / (open * cellKgPerM);
            foreach (var a in zones)
                for (int i = 0; i < a.Mined.Length; i++)
                {
                    double room = MiningWorld.Caps(a)[i] - a.Mined[i];
                    if (room <= 1e-4) continue;
                    double d = Math.Min(depth, room);
                    a.Mined[i] += d;
                    got += d * cellKgPerM;
                }
        }
        return got;
    }
}
