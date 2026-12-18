using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The colony's research (user 11-18: "plantas de investigación lunares que hacen que puedas mejorar muchísimo las estadísticas de las
/// máquinas ... un árbol de habilidades con diversos requisitos ... que se les vea hacer el experimento"; docs/PROGRESION.md).
/// What is finished, what each lab is working on, the factors the machines read (M), the colony's tier (its gates), the milestones a gate
/// needs. The labs (Labs.cs) do the work: a research advances only while its experiments run.
/// </summary>
internal static class Research
{
    public static readonly HashSet<string> Finished = new();
    /// <summary>The repeatable lines' levels done (11-20).</summary>
    public static readonly Dictionary<string, int> Levels = new();
    public static int Level(string id) => Levels.TryGetValue(id, out int l) ? l : 0;
    /// <summary>Progress kept per research, whether a lab works on it now or not: lab-days done, materials used up.</summary>
    public sealed class Progress { public double Days; public int Used; }
    public static readonly Dictionary<string, Progress> Prog = new();
    /// <summary>The player's order of work: the labs take the first available research of their kind from it.</summary>
    public static readonly List<string> Queue = new();
    /// <summary>One-off messages already shown (the nuclear warning).</summary>
    public static readonly HashSet<string> Flags = new();
    /// <summary>Debug (BASE window): every research done at once / labs 100 x faster.</summary>
    public static bool DebugFast = false;

    private static double[]? _m;

    public static bool Done(string id) => Finished.Contains(id);

    /// <summary>The factors to be worked out again (an upgrade bought outside the tree).</summary>
    public static void Invalidate() => _m = null;

    /// <summary>A machine's number's factor from the finished researches (1 none).</summary>
    public static double M(Stat s)
    {
        if (_m == null)
        {
            var m = Enumerable.Repeat(1.0, Enum.GetValues<Stat>().Length).ToArray();
            foreach (string id in Finished)
                if (ResearchTree.All.TryGetValue(id, out ResearchNode? n))
                    foreach (Fx f in n.Fx) m[(int)f.S] *= f.M;
            // the repeatable lines: +5 % a level, added up (lower-better stats divided by it: never down to nothing)
            foreach (var (id, lv) in Levels)
                if (lv > 0 && ResearchTree.All.TryGetValue(id, out ResearchNode? rn))
                    foreach (Fx f in rn.Fx) m[(int)f.S] *= LowerBetter(f.S) ? 1 / (1 + 0.05 * lv) : 1 + 0.05 * lv;
            m[(int)Stat.LabSpeed] *= KittenJeb.Game.Sci.SciLedger.SpeedMul;      // the HLS science's faster-labs upgrade
            _m = m;
        }
        return _m[(int)s];
    }

    /// <summary>The colony's tier: 1 + the gates passed.</summary>
    public static int Tier => 1 + ResearchTree.List.Count(n => n.Gate > 0 && Done(n.Id));

    public static Progress Of(string id) => Prog.TryGetValue(id, out Progress? p) ? p : Prog[id] = new Progress();

    /// <summary>The items a research needs, less the HLS science's cheaper-research upgrade (Sci.SciLedger.CostMul).</summary>
    public static int CostItems(ResearchNode n) => (int)Math.Ceiling(n.Cost.Sum(c => c.n) * KittenJeb.Game.Sci.SciLedger.CostMul - 1e-9);

    /// <summary>The items a research still needs brought (in order), counting what it used up already.</summary>
    public static Item NextCost(ResearchNode n)
    {
        int used = Of(n.Id).Used;
        if (used >= CostItems(n)) return Item.None;
        foreach (var (it, k) in n.Cost)
        {
            if (used < k) return it;
            used -= k;
        }
        return Item.None;
    }

    public static bool PreDone(ResearchNode n) => n.Pre.All(Done);

    /// <summary>Can be worked on now: not done, its researches before it done, its milestone reached.</summary>
    public static bool Available(ResearchNode n) => !Done(n.Id) && PreDone(n) && MilestoneMet(n.Needs);

    /// <summary>What the labs of this kind work on next (the queue first, then the cheapest available of the lowest tier), "" none.</summary>
    public static string Pick(LabKind kind, string avoid = "")
    {
        foreach (string id in Queue)
            if (ResearchTree.All.TryGetValue(id, out ResearchNode? n) && n.Lab == kind && Available(n) && id != avoid) return id;
        return "";
    }

    public static void Enqueue(string id)
    {
        if (Done(id) || Queue.Contains(id)) return;
        // its researches before it first (the player clicks a far one: the path to it is queued)
        if (ResearchTree.All.TryGetValue(id, out ResearchNode? n))
            foreach (string p in n.Pre) Enqueue(p);
        Queue.Add(id);
    }

    public static void Dequeue(string id) => Queue.Remove(id);

    /// <summary>A lab put dt lab-days into a research (its rate already in): done when it reaches its days.</summary>
    public static void Add(string id, double days)
    {
        if (!ResearchTree.All.TryGetValue(id, out ResearchNode? n) || Done(id)) return;
        Progress p = Of(id);
        p.Days += days;
        if (p.Days >= n.Days && p.Used >= (DebugFree ? 0 : CostItems(n))) Complete(n);
    }

    public static double Fraction(ResearchNode n) => Math.Clamp(Of(n.Id).Days / n.Days, 0, 1);

    // ------------------------------------------------------------------ debug (user 11-18: "opciones en el debug para poder desbloquear todos los tiers")
    /// <summary>Every research up to tier t done at once (its gates too: the colony becomes tier t); 99: everything.</summary>
    public static void DebugUnlockTier(int t)
    {
        int n = 0;
        foreach (ResearchNode x in ResearchTree.List)
            if (!x.Repeat && (x.Tier < t || x.Gate > 0 && x.Gate <= t || t >= 99) && Finished.Add(x.Id)) { Of(x.Id).Days = x.Days; Queue.Remove(x.Id); n++; }
        _m = null;
        Log.Info($"Research: DEBUG {n} researches done (up to tier {t}), the colony is tier {Tier}");
        BaseUi.Say($"DEBUG: {n} researches done - the colony is tier {Tier}");
    }

    public static void DebugReset()
    {
        Finished.Clear(); Prog.Clear(); Queue.Clear(); Flags.Clear(); Levels.Clear(); _m = null;
        foreach (ResearchNode rn in ResearchTree.List) ResearchTree.Relevel(rn, 0);
        foreach (ProcessLab p in Labs.Process.Values) { p.Project = ""; p.Acts.Clear(); p.Phase = 0; }
        foreach (ScienceLab x in Labs.Science.Values) x.Project = "";
        Log.Info("Research: DEBUG reset");
        BaseUi.Say("DEBUG: research reset to tier 1");
    }

    public static void Complete(ResearchNode n)
    {
        if (n.Repeat)
        {
            // a level done: the line's next level, at the back of the queue (the labs go on to the next thing queued, round and round)
            int lv = Level(n.Id) + 1;
            Levels[n.Id] = lv;
            _m = null;
            string done = n.Name;
            Prog[n.Id] = new Progress();
            ResearchTree.Relevel(n, lv);
            if (Queue.Remove(n.Id)) Queue.Add(n.Id);
            string fx = string.Join(", ", n.Fx.Select(f => $"{StatName(f.S)} {(LowerBetter(f.S) ? "-" : "+")}{5 * lv} % in all"));
            Log.Info($"Research: UPGRADE DONE: {done} - {fx}");
            BaseUi.Say($"UPGRADE DONE: {done}  -  {fx}");
            return;
        }
        if (!Finished.Add(n.Id)) return;
        _m = null;
        Queue.Remove(n.Id);
        Of(n.Id).Days = n.Days;
        string what = n.Fx.Length > 0 ? string.Join(", ", n.Fx.Select(Describe)) : "";
        string unl = n.Unlock.Length > 0 ? "unlocks " + string.Join(", ", n.Unlock.Select(UnlockName)) : "";
        string gate = n.Gate > 0 ? $"THE COLONY IS NOW TIER {n.Gate}" : "";
        string msg = string.Join("  -  ", new[] { $"RESEARCH DONE: {n.Name}", what, unl, gate }.Where(x => x.Length > 0));
        Log.Info($"Research: {msg}");
        BaseUi.Say(msg);
    }

    public static string UnlockName(string id) => id switch
    {
        "deliver:bwe" => "the bucket-wheel excavator",
        "deliver:truck" => "the haul trucks",
        "pipe" => "the pipelines",
        _ => BaseCatalog.Blueprints.TryGetValue(id, out Blueprint? b) ? GameHudNames.Short(b.Name) : id,
    };

    public static string StatName(Stat s) => s switch
    {
        Stat.MreEnergy => "MRE energy per kg O2", Stat.CellCurrent => "MRE cell current", Stat.AnodeLife => "anode life", Stat.CellKeep => "cell heat loss",
        Stat.Liquefy => "liquefaction energy", Stat.Elevator => "refinery feed", Stat.BweRate => "bucket-wheel output", Stat.TruckSpeed => "truck speed",
        Stat.TruckCap => "truck load", Stat.DrumLoad => "drum excavator load", Stat.ScanSpeed => "prospecting speed", Stat.BuildTime => "building time",
        Stat.RobotDrain => "Optimus power use", Stat.RobotBattery => "Optimus battery", Stat.PrintTime => "printing time", Stat.Solar => "solar output",
        Stat.BatteryCap => "battery capacity", Stat.ReactorEta => "reactor efficiency", Stat.Radiator => "radiator panel rejection", Stat.FuelRecovery => "fuel recovery",
        Stat.FuelSlag => "fuel plant throughput", Stat.LabSpeed => "research speed", Stat.T1Plant => "T1 plant rates", Stat.CastSpeed => "casting speed",
        _ => s.ToString(),
    };

    /// <summary>Lower is better for these (energy, time, losses).</summary>
    public static bool LowerBetter(Stat s) => s is Stat.MreEnergy or Stat.CellKeep or Stat.Liquefy or Stat.BuildTime or Stat.RobotDrain or Stat.PrintTime;

    public static string Describe(Fx f) => $"{StatName(f.S)} {(f.M >= 1 ? "+" : "")}{(f.M - 1) * 100:0} %";

    // ------------------------------------------------------------------ the milestones a gate needs (user 11-18: tiers of ~300 days)
    public static (string label, double have, double need)[] Milestone(string key)
    {
        double ingots = MiningWorld.T2s.Values.Sum(t => t.IngotsCast) + MiningWorld.Plants.Values.Sum(p => p.IngotsMade);
        double o2t = (MiningWorld.T2s.Values.Sum(t => t.O2MadeKg) + MiningWorld.Plants.Values.Sum(p => p.O2Kg)) / 1000;
        int Count(string bp) => Sites.Count(s => s.Bp.Id == bp && s.Complete);
        int reactorsAtPower = Sites.Count(s => s.Bp.Id == "nuke_t4" && Nuclear.Of(s) is Reactor r && r.NetW > 20e6);
        return key switch
        {
            "t2" => new[] { ("ingots made", ingots, 20.0), ("habitats", (double)Count("habitat"), 1.0), ("process labs", (double)Count("lab_process"), 1.0) },
            "t3" => new[] { ("refineries T2", (double)Count("refinery_t2"), 1.0), ("Na-ion battery banks", (double)Count("battery_t2"), 2.0), ("oxygen made (t)", o2t, 50.0) },
            "t4" => new[] { ("solar towers T3", (double)Count("solar_t3"), 20.0), ("oxygen made (t)", o2t, 300.0), ("science modules", (double)Count("lab_science"), 1.0) },
            "t5" => new[] { ("reactors at power (>20 MWe)", (double)reactorsAtPower, 2.0), ("oxygen made (t)", o2t, 20000.0), ("refineries T2", (double)Count("refinery_t2"), 4.0) },
            _ => Array.Empty<(string, double, double)>(),
        };
    }

    public static bool MilestoneMet(string key) => key.Length == 0 || DebugFree || Milestone(key).All(m => m.have >= m.need);

    /// <summary>Once a frame: the nuclear warning when the colony reaches its solar ceiling (user 11-18: "a partir de aquí si quieres avanzar con tu
    /// colonia necesitas un reactor nuclear para poder alimentar las fundidoras grandes").</summary>
    public static void Update()
    {
        if (Flags.Contains("nuclear_warning") || Done("c_nuclear")) return;
        int towers = Sites.Count(s => s.Bp.Id == "solar_t3" && s.Complete);
        if (towers >= 150 || Done("c_solar_industry") && Sites.Count(s => s.Bp.Id == "refinery_t2" && s.Complete) >= 1 && towers >= 40)
        {
            Flags.Add("nuclear_warning");
            BaseUi.Say("FROM HERE ON, TO GROW YOUR COLONY YOU NEED NUCLEAR POWER FOR THE BIG SMELTERS: research 'Lunar fission licence' and order the reactor modules from the Earth (2 cargo ships, 4 modules)");
            Log.Info("Research: the nuclear warning shown");
        }
    }

    // ------------------------------------------------------------------ saved with the colony (MiningWorld.Saved)
    public sealed class Saved
    {
        public List<string> Done { get; set; } = new();
        public Dictionary<string, double[]> Prog { get; set; } = new();
        public List<string> Queue { get; set; } = new();
        public List<string> Flags { get; set; } = new();
        public List<Labs.SavedLab> Labs { get; set; } = new();
        public Dictionary<string, int> Levels { get; set; } = new();
    }

    public static Saved Save() => new()
    {
        Done = Finished.ToList(), Queue = Queue.ToList(), Flags = Flags.ToList(),
        Prog = Prog.Where(kv => kv.Value.Days > 0 || kv.Value.Used > 0).ToDictionary(kv => kv.Key, kv => new[] { kv.Value.Days, kv.Value.Used }),
        Labs = Labs.Save(),
        Levels = Levels.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value),
    };

    public static void Reset()
    {
        Finished.Clear(); Prog.Clear(); Queue.Clear(); Flags.Clear(); Levels.Clear(); _m = null; Labs.Reset();
        foreach (ResearchNode rn in ResearchTree.List) ResearchTree.Relevel(rn, 0);
    }

    public static void Load(Saved? f)
    {
        Reset();
        if (f == null) return;
        foreach (string id in f.Done) if (ResearchTree.All.ContainsKey(id)) Finished.Add(id);
        foreach (var (id, v) in f.Prog) if (v.Length >= 2) Prog[id] = new Progress { Days = v[0], Used = (int)v[1] };
        Queue.AddRange(f.Queue.Where(ResearchTree.All.ContainsKey));
        foreach (string x in f.Flags) Flags.Add(x);
        if (f.Levels != null)
            foreach (var (id, lv) in f.Levels)
                if (ResearchTree.All.TryGetValue(id, out ResearchNode? rn) && rn.Repeat) { Levels[id] = lv; ResearchTree.Relevel(rn, lv); }
        Labs.Load(f.Labs);
        _m = null;
        Log.Info($"Research: {Finished.Count} done, {Queue.Count} queued, tier {Tier}");
    }
}

/// <summary>A blueprint's short name for messages (the HUD's helper, usable outside it).</summary>
internal static class GameHudNames
{
    public static string Short(string name) { int k = name.IndexOf(" ("); return k > 0 ? name[..k] : name; }
}
