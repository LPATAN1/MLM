using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The video-game touches of the colony HUD (user 11-18: "haz los menús más intuitivos y fáciles de entender ... tipo videojuego"):
/// - OBJECTIVES, a quest tracker under the RESEARCH button: the colony's next steps in order (habitat, power, refinery, stockpiles, mine,
///   printer, lab, research, the tiers, the T2, the reactor...), each with its progress bar, the done ones ticked; a click takes you there
///   (the build menu's category, the research tree);
/// - each machine's problem in plain words with what to do about it (MachineHint), under its card in PRODUCTION;
/// - the build cards lead with big numbers (power given or used, crew, what it makes) before the text (BuildStats).</summary>
internal static partial class GameHud
{
    private sealed record Goal(string Title, string Hint, double Have, double Need, Action? Go);

    private static int Done(string bp) => Sites.Count(s => s.Bp.Id == bp && s.Complete);
    private static int Placed(string bp) => Sites.Count(s => s.Bp.Id == bp);

    /// <summary>The colony's chain of objectives (the first ones not done are shown).</summary>
    private static List<Goal> Goals()
    {
        Action Build(string cat) => () => { _open = cat; _research = false; };
        // (428: on Mars, its own: the way home. It asked there for the Moon's refinery and drill)
        if (OnMars) return MarsBase.MarsGoals.Steps(MarsBase.MarsGoals.Read("Mars")).Select(m => new Goal(m.Title, m.Hint, m.Have, m.Need, m.Build.Length > 0 ? Build(m.Build) : null)).ToList();
        Action Res(string id = "") => () => { _research = true; if (ResearchTree.All.TryGetValue(id, out ResearchNode? n)) { _rSel = id; _rBranch = n.Branch; } };
        int zones(ZoneKind k) => Sites.Count(s => s.Kind == "zone" && s.Zone == k && s.Complete);
        // 12-24: the better ones count too (a colony with towers or a reactor was asked for four small arrays)
        int solarT1 = Done("solar") + 4 * (Done("solar_t2") + Done("solar_t3") + Done("nuke_mini") + Done("nuke_t4")), batteries = Done("battery") + Done("battery_t2") + Done("battery_t3");
        bool drilling = Done("drill_t1") + Done("drill_t2") > 0;
        bool mine = MiningWorld.Areas.Any(a => a.Kind == "mine");
        int diggers = MiningMachines.All.Count;
        bool anyProject = Sites.Any(s => Labs.IsLab(s) && Labs.ProjectOf(s).Length > 0) || Research.Finished.Count > 0;
        double o2 = Research.O2MadeKg / 1000;
        var g = new List<Goal>
        {
            new("Build a habitat", "the crew's home: BUILD > HABITATION", Done("habitat"), 1, Build("HABITATION")),
            new("Power: 4 solar arrays and a battery", "BUILD > POWER, then cable them (the robots lay the cables)", Math.Min(solarT1, 4) + Math.Min(batteries, 1), 5, Build("POWER")),
            new("Stake out the three stockpiles", "BUILD > STOCKPILES: raw, processed, parts", Math.Min(zones(ZoneKind.Raw), 1) + Math.Min(zones(ZoneKind.Processed), 1) + Math.Min(zones(ZoneKind.Parts), 1), 3, Build("STOCKPILES")),
            new("Build the refinery T1", "BUILD > INDUSTRY > Refinery: regolith in, oxygen and metals out", Done("plant"), 1, Build("INDUSTRY")),
            new("Start mining", "MINING: drag a mine zone, then build an excavator", (mine || drilling ? 1 : 0) + (diggers > 0 || drilling ? 1 : 0), 2, Build("MINING")),
            new("Build the 3D printer", "BUILD > INDUSTRY > Printer: it makes the parts from the ingots", Done("printer"), 1, Build("INDUSTRY")),
            new("Build a process research lab", "BUILD > SCIENCE: two Optimus run its experiments", Done("lab_process"), 1, Build("SCIENCE")),
            new("Start a research", "RESEARCH: click a glowing card, then START", anyProject ? 1 : 0, 1, Res()),
            new("Take a deep core of the ground", "a kitten carries the lunar drill, stands where you want a drill and presses TAKE A DEEP CORE", Math.Min(Drills.Spots.Count, 1), 1, null),
            new("Study the core", "carry it to the desk of a habitat or the science module", Drills.Spots.Any(s => s.Studied) ? 1 : 0, 1, null),
            new("Build a surface drill", "BUILD > MINING > Surface drill T1, on the marked hole; then print a mini hauler", Done("drill_t1") + Done("drill_t2"), 1, Build("MINING")),
        };
        // the tiers' gates and their milestones
        foreach (ResearchNode gate in ResearchTree.List.Where(n => n.Gate > 0))
        {
            var ms = Research.Milestone(gate.Needs);
            double have = ms.Sum(m => Math.Min(1, m.need > 0 ? m.have / m.need : 1)) + (Research.Done(gate.Id) ? 1 : Research.Fraction(gate));
            string next = Research.Done(gate.Id) ? "" : ms.Where(m => m.have < m.need).Select(m => $"{m.label} {Math.Min(m.have, m.need):#,0.#}/{m.need:#,0}").FirstOrDefault() ?? $"research '{gate.Name}'";
            g.Add(new($"Reach tier {gate.Gate}", next, have, ms.Length + 1, Res(gate.Id)));
            if (gate.Gate == 2)
            {
                g.Add(new("Build the MRE refinery T2", "BUILD > INDUSTRY: tonnes of oxygen a day (it needs megawatts)", Done("refinery_t2"), 1, Build("INDUSTRY")));
                g.Add(new("Build a science module", "BUILD > SCIENCE: two kittens, their own researches", Done("lab_science"), 1, Build("SCIENCE")));
            }
            if (gate.Gate == 3 && (Research.Done("c_industrial") || Placed("farm") > 0))
            {
                g.Add(new("Build a hydroponic farm", "BUILD > HABITATION: food out of washed regolith", Done("farm"), 1, Build("HABITATION")));
                g.Add(new("Build a cold store", "BUILD > HABITATION: the kittens within 5 km eat from it", Done("fridge"), 1, Build("HABITATION")));
                g.Add(new("Put 200 meals in it", "all the food brought in counts, also what was eaten: the farm packs the cases, the Optimus carry them", Math.Min(Fridges.TotalIn, 200), 200, null));
            }
            if (gate.Gate == 3) g.Add(new("50 t of oxygen", "all the oxygen made so far, in tanks or in bottles", Math.Min(o2, 50), 50, null));
            if (gate.Gate == 4)
            {
                bool atPower = Sites.Any(s => s.Bp.Id == "nuke_t4" && Nuclear.Of(s) is Reactor r && r.NetW > 20e6);
                g.Add(new("Bring a reactor to power", "BUILD > POWER > T4, its module, then START in its CONTROL ROOM", Math.Min(Placed("nuke_t4"), 1) + (Sites.Any(s => s.Bp.Id == "nuke_t4" && Nuclear.Of(s) is Reactor r && r.Delivered) ? 1 : 0) + (atPower ? 1 : 0), 3, Build("POWER")));
            }
        }
        // the colony's goal (docs/PROGRESION.md, user 11-18: "1500 t de LOX al día, o cada 2 días como mucho"): first every 2 days (750 t/day:
        // ~4 reactors, the T2s with their research, 2 bucket wheels), then every day
        double o2Day = O2DayAvg() * 24 / 1000;
        if (o2Day * 2 < 1500 || !_twoDayDone) { if (o2Day * 2 >= 1500) _twoDayDone = true;
            g.Add(new("1500 t of LOX every 2 days", $"now {o2Day * 2:0} t in 2 days: refineries T2, reactors, research", Math.Min(o2Day * 2, 1500), 1500, Res())); }
        else g.Add(new("1500 t of LOX a day", $"now {o2Day:0} t a day: more T2s, a third ship of modules", Math.Min(o2Day, 1500), 1500, Res()));
        return g;
    }

    // 11-20 (user: "porque se generan de manera tan irregular"): the refineries' oxygen rate jumps (a crew walking back, a big warp step) - the
    // objective follows its average over ~3 game hours instead of the rate of this very moment
    private static double _o2Avg = double.NaN, _o2AvgT = double.NaN;
    private static bool _twoDayDone;
    private static double O2DayAvg()
    {
        double now = KsaBridge.Now, rate = MiningWorld.T2s.Values.Sum(t => t.O2RateKgH);
        if (double.IsNaN(_o2Avg) || double.IsNaN(_o2AvgT) || now < _o2AvgT) { _o2Avg = rate; _o2AvgT = now; return rate; }
        double k = 1 - Math.Exp(-Math.Min(now - _o2AvgT, 1e6) / 10800);
        _o2Avg += (rate - _o2Avg) * k;
        _o2AvgT = now;
        return _o2Avg;
    }

    private static string _goalsJust = "";
    private static double _goalsJustAt;
    private static readonly HashSet<string> _goalsDone = new();
    private static bool _goalsInit, _goalsMars;

    /// <summary>The OBJECTIVES panel under the RESEARCH button: the next three, the one just done ticked for a few seconds.</summary>
    private static bool GoalsPanel(IGameViewport vp, ImDrawListPtr dl)
    {
        if (!Rects.TryGetValue(PResources, out var rr)) return false;
        var all = Goals();
        double wall = Environment.TickCount64 / 1000.0;
        if (_goalsMars != OnMars) { _goalsMars = OnMars; _goalsInit = false; }          // another world, other goals: what was done there is no news
        // the ones already done when the colony is loaded: ticked quietly; the ones done from then on: announced
        foreach (Goal g in all.Where(x => x.Have >= x.Need))
            if (_goalsDone.Add(g.Title) && _goalsInit) { _goalsJust = g.Title; _goalsJustAt = wall; BaseUi.Say($"OBJECTIVE DONE: {g.Title}"); }
        _goalsInit = true;
        var open = all.Where(x => x.Have < x.Need).Take(3).ToList();
        int doneN = all.Count(x => x.Have >= x.Need);
        const float w = 310;
        float x0 = rr.a.X, y0 = rr.b.Y + 54;
        float h = 34 + open.Count * 54 + (wall - _goalsJustAt < 6 && _goalsJust.Length > 0 ? 26 : 0);
        float2 a = Float("goals", V(x0, y0), V(w, h), 28), b = a + V(w, h);
        _goalsRect = (a, b);
        Glass(dl, a, b, 10, RRun);
        bool over = In(a, b);
        Header(dl, a, b, OnMars ? "MARS: THE WAY HOME" : "OBJECTIVES", RRun, "star", $"{doneN}/{all.Count}", 12, 28);
        float y = a.Y + 32;
        if (wall - _goalsJustAt < 6 && _goalsJust.Length > 0)
        {
            Icon(dl, "star", V(a.X + 18, y + 9), 7 + 2 * Pulse(2), new Col(255, 210, 90));
            Txt(dl, V(a.X + 32, y + 2), RDone, $"DONE: {_goalsJust}", 13);
            y += 26;
        }
        for (int i = 0; i < open.Count; i++)
        {
            Goal g = open[i];
            float2 ga = V(a.X + 8, y), gb = V(b.X - 8, y + 48);
            bool hov = In(ga, gb);
            CutFill(dl, ga, gb, 7, hov ? new Col(36, 52, 72, 245) : i == 0 ? new Col(28, 42, 30, 238) : new Col(15, 22, 33, 235));
            if (i == 0) Box(dl, V(ga.X, ga.Y + 8), V(ga.X + 3, gb.Y), RRun, 0);
            if (hov) CutEdge(dl, ga, gb, 7, A(RRun, 170), 1);
            Txt(dl, ga + V(12, 4), i == 0 ? Text : A(Text, 200), g.Title, 13);
            string hint = g.Hint.Length > 44 ? g.Hint[..43] + "." : g.Hint;
            Txt(dl, ga + V(12, 21), Muted, hint, 12);
            Bar(dl, V(ga.X + 12, gb.Y - 7), gb.X - ga.X - 24, 3, g.Need > 0 ? g.Have / g.Need : 0, i == 0 ? RRun : Teal);
            if (hov) Tip(dl, V(gb.X + 8, ga.Y), g.Title.ToUpperInvariant(), $"{g.Hint}\n{CB(g.Need > 0 ? g.Have / g.Need : 0, RRun, "progress", $"{g.Have:#,0.#} / {g.Need:#,0.#}")}" + (g.Go != null ? "\nclick: take me there" : ""));
            if (hov && Clickable && g.Go != null) g.Go();
            y += 54;
        }
        return over;
    }

    /// <summary>A machine's problem in plain words, and what to do about it ("" when it runs fine).</summary>
    private static string MachineHint(Site s, Works w)
    {
        if (!s.Complete) return "";
        if (w is Farm fa)
        {
            if (fa.Status.StartsWith("NO HABITAT")) return "needs a finished habitat";
            if (fa.Need.StartsWith("NO WATER")) return "no water: a pipe, or bottles";
            if (fa.Need.Contains("REGOLITH")) return "needs regolith feedstock crates";
            if (fa.Need.Length > 0) return "needs more water";
            if (fa.Status.StartsWith("ITS FOOD SHELF")) return "shelf full: build a cold store";
            if (fa.Mode == 1) return fa.Supply < 0.3 ? "no power: cable it to the grid" : "";
        }
        if (w is RobotFactory rf && rf.Need.Length > 0) return rf.Need.ToLowerInvariant();
        if (w is RobotFactory { Ordered: 0 }) return "no order: open it and press +1";
        if (w.Status.Contains("NO CREW") || w.Present == 0) return "needs 2 Optimus: deploy more from a crate";
        if (w.Supply < 0.05) return "no power: cable it to the grid, add solar";
        if (w.Supply < 0.6) return $"power {w.Supply * 100:0} %: add solar or batteries";
        if (w.Acts.Any(a => a.By == null && a.Hand.Length == 0)) return "an operator is needed at a panel";
        if (w is MiningWorld.Plant p && p.RawKg < 1 && p.ScreenRate < 1) return "no regolith: mark a mine zone + an excavator";
        if (w is Printer { Waiting.Length: > 0 } pw) return $"needs {pw.Waiting}";
        if (w is Printer pr && pr.Current == null) return pr.Auto ? "idle: nothing the sites need" : "idle: add parts to its queue";
        if (w is ProcessLab pl && pl.Node == null) return "idle: RESEARCH > pick a card > START";
        if (w is ProcessLab pl2 && pl2.Status.StartsWith("WAITING FOR")) return "waiting for a material in the stockpiles";
        if (w is RefineryT2 t2 && t2.O2RateKgH < 1 && t2.RawKg < 50) return "no regolith: haul trucks + bucket-wheel";
        return "";
    }

    /// <summary>A building's headline numbers for its build card: power (given +, used -), crew, what it makes.</summary>
    private static (string label, string value, Col col)[] BuildStats(string id) => id switch
    {
        "solar" => new[] { ("POWER", "+5 kW", Good), ("CREW", "none", Muted) },
        "solar_t2" => new[] { ("POWER", "+15 kW", Good), ("CREW", "none", Muted) },
        "solar_t3" => new[] { ("POWER", "+125 kW", Good), ("CREW", "none", Muted) },
        "battery" => new[] { ("STORES", "400 kWh", Good), ("CREW", "none", Muted) },
        "battery_t2" => new[] { ("STORES", "2 MWh", Good), ("CREW", "none", Muted) },
        "battery_t3" => new[] { ("RESERVE", "36 MWh", Good), ("FOR", "the reactor", Teal) },
        "nuke_mini" => new[] { ("POWER", "+175 kW steady", Good), ("FUEL", "10 years", Teal), ("FROM", "the starter cargo", Muted) },
        "habitat" => new[] { ("POWER", "-2 kW", Warn), ("HOUSES", "the crew", Good) },
        "plant" => new[] { ("POWER", "-85 kW", Warn), ("CREW", "2 Optimus", Teal), ("MAKES", "O2, Fe, Al, Si, Ti", Good) },
        "cells" => new[] { ("POWER", "-240 kW spare", Warn), ("MAKES", "60 kg/h oxide", Good) },
        "printer" => new[] { ("POWER", "-9 kW", Warn), ("CREW", "2 Optimus", Teal), ("MAKES", "every part", Good) },
        "refinery_t2" => new[] { ("POWER", "-27 MW", Bad), ("CREW", "4 Optimus", Teal), ("MAKES", "60 t O2/day", Good) },
        "tank_sphere" => new[] { ("HOLDS", "one fluid, 14 m", Good) },
        "drill_t1" => new[] { ("POWER", "-15 kW", Warn), ("ORE", "500 kg/h", Good), ("NEEDS", "a core hole", Teal) },
        "drill_t2" => new[] { ("POWER", "-260 kW", Warn), ("ORE", "24 t/h", Good), ("NEEDS", "a core hole", Teal) },
        "splitter" => new[] { ("POWER", "-50 to 400 kW", Warn), ("MAKES", "O2 and H2", Good) },
        MarsBase.MarsWorks.FarmId => new[] { ("POWER", "-20 MW a line, spare", Warn), ("MAKES", "96 t a day a line, 3 lines", Good), ("NEEDS", "13 modules, 4 more a line", Teal) },
        "mars_plant" => new[] { ("POWER", "-0.25 to 2.5 MW spare", Warn), ("MAKES", "1 to 9 t a day", Good), ("NEEDS", "5 units from Earth", Teal) },
        "mars_sqd" => new[] { ("POWER", "-1.5 to 25 kW", Warn), ("FILLS", "any ship V3", Good), ("FROM", "the Earth", Muted) },
        "mars_pad" => new[] { ("NEEDS", "only robots", Good), ("DECK", "28 m", Teal) },
        "mars_rtg" => new[] { ("POWER", "+2.4 kW steady", Good), ("FROM", "the Earth", Muted) },
        "asm_prospector" => new[] { ("MAPS", "ice and ores", Good), ("BATTERY", "6 kWh + sun", Teal) },
        "asm_excavator" => new[] { ("CARRIES", "90 kg", Good), ("BATTERY", "8 kWh", Warn) },
        "asm_truck" => new[] { ("CARRIES", "20 t", Good), ("NEEDS", "a big digger or drill T2", Teal) },
        "asm_bwe" => new[] { ("DIGS", "240 t/h", Good), ("POWER", "from the grid", Warn), ("NEEDS", "haul trucks", Teal) },
        "deploy:hauler" => new[] { ("CARRIES", "300 kg", Good), ("BATTERY", "3 kWh", Warn) },
        "warehouse" => new[] { ("HOLDS", "no limit", Good), ("CREW", "none", Muted), ("LIFT", "8 s a cycle", Teal) },
        "lab_process" => new[] { ("POWER", "-60..300 kW", Warn), ("CREW", "2 Optimus", Teal), ("DOES", "research", Good) },
        "farm" => new[] { ("POWER", "-1.5..14 kW", Warn), ("CREW", "2 Optimus or 1 kitten", Teal), ("MAKES", "food", Good) },
        "fridge" => new[] { ("POWER", "-1.5 kW", Warn), ("HOLDS", "12,000 meals", Good), ("REACH", "5 km", Teal) },
        "robot_charger" => new[] { ("POWER", "-2.5 kW a robot", Warn), ("PLACES", "4", Good), ("ROOM", "+8 robots", Teal) },
        "robot_factory" => new[] { ("POWER", "-4..40 kW", Warn), ("CREW", "2 Optimus", Teal), ("MAKES", "robots", Good) },
        "lab_science" => new[] { ("POWER", "-75 kW", Warn), ("CREW", "2 kittens", Teal), ("DOES", "research", Good) },
        "nuke_t4" => new[] { ("POWER", "+58 MW", Good), ("CREW", "remote", Muted), ("NEEDS", "module from Earth", Warn) },
        "fuel_plant" => new[] { ("POWER", "-1.6 MW", Warn), ("MAKES", "fuel canisters", Good) },
        "charger" => new[] { ("POWER", "-3 kW a machine", Warn) },
        "lamp" => new[] { ("POWER", "-0.4 kW", Warn) },
        _ => Array.Empty<(string, string, Col)>(),
    };
}
