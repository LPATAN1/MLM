using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The robots' work (user 11-10: "la IA ya lo reconozca... si lo necesita lo coge del almacen correspondiente"): every open element of every site is a job;
/// the free Optimus take them by the site's priority and by distance. A job: fetch the tool from the crate's rack (swap the one in hand), take the part from
/// the nearest stockpile holding it, walk to the element (through the airlock if the vault is closed), work it with that tool's motion, done.
/// Idle with a tool for a while: it puts it back. Low battery: it lets the job go (the part goes back to its slot) and charges (Optimus).
/// Not enough robots out: one more comes out of a crate (AutoDeploy).
/// </summary>
internal static partial class BaseJobs
{
    public sealed class Job
    {
        public Optimus.Bot Bot = null!;
        public Site? Site;
        public int Stage, Index;
        public ElementDef? E;
        public int Step;                 // 0 tool, 5 pallet jack, 1 part, 2 go, 3 work; 8 fetching the next stage's tool, 9 putting a tool back, 10 the jack back
        public bool Haul;                // only bringing the element's part to its foot (Step 5 -> 1 -> 2 -> drop)
        public BasePower.Cable? Cab;     // laying a cable: 1 the reel, 2 to where it stops, 3 unrolling it along its route
        public double CabLaid, CabAt;
        public bool Rerouted;
        public bool TakeUp;                    // winding the cable up instead (its building is being taken apart)
        public int Pushes;                     // the cable pushed on without the robot reaching its point          // a cable's progress and when it last grew (wall clock)
        public double ReelEnd, ReelFrom;
        public double RestM;                   // laid from the used reels' rests (m taken from BasePower.SpareM)
        public double RestLeft => RestM > 0 && Cab != null ? Math.Max(0, ReelEnd - Math.Max(Cab.Laid, ReelFrom)) : 0;
        public Tool WantTool;
        public double3 Target;
        public bool Going;
        public double T;
        public int Tries;
        public Site? PickZone;
        public Slot? PickSlot;
        // storing (11-11): a product from the plant's rack to a stockpile (PickZone/PickSlot: the rack; DropZone/DropSlot: where it goes)
        public bool Store;
        public Item StoreItem;
        public int N = 1;                      // storing (11-19): how many of StoreItem in one trip (HandKg by hand, JackKg on a pallet jack)
        public bool Stow;                      // from a stockpile down to the colony store (BaseJobsStore, 12-23)
        public int PickStation = -1;           // operating: the machine's station it takes the item from (Works.St); -2 once taken
        public int FromStation = -1;           // operating: the station it came from (where it goes back if let go)
        public int DropStation = -1;           // operating: the machine's input station it brings it to
        public Works? W;                       // operating: the machine (the refinery, the printer)
        public Act? Act;                       // operating: a panel to work (charging, pouring, tapping, starting a print)
        public bool Round;                     // operating: the control round of the plant's panels
        public int RoundStop;
        public Site? DropZone;
        public Slot? DropSlot;
        public List<double3> Way = new();
        public int LastStep = -1;
        public double StepAt = Optimus.Clock;                               // when its step began (robots' clock): a step longer than 15 min is let go
        public double LastProgress = Optimus.Clock;      // the robots' clock: a job going nowhere for 90 s is let go (watchdog)
        public string What => Act != null ? $"{Act.Name} ({PickZone?.Name})" : Round ? $"control round of {PickZone?.Name}" : W != null && Store ? $"{BaseCatalog.Of(StoreItem).Name}: {(FromStation >= 0 ? W.St[FromStation].Name : PickZone?.Name)} -> {(DropStation >= 0 ? W.St[DropStation].Name : "the rack")}" : Store ? $"carrying {BaseCatalog.Of(StoreItem).Name} to {DropZone?.Name}" : Cab != null ? $"{(TakeUp ? "taking up" : "laying")} cable {Cab.Id} ({Cab.Laid:0}/{Cab.Length:0} m)" : E != null ? (Haul ? $"bringing {BaseCatalog.Of(E.Needs).Name} for the {E.Name} ({Site?.Name})" : $"{(Site is { Demolish: true } ? "taking apart: " : "")}{E.Name} ({Site?.Name})") : Step == 8 ? $"getting ready: {BaseCatalog.Of(WantTool).Name}" : Step == 10 ? "putting the pallet jack back" : "putting a tool back";
        public bool HeavyPart => (E != null && BaseCatalog.Heavy(E.Needs) || Store && BaseCatalog.Heavy(StoreItem)) && PickSlot != null;
        public Item Part => Store ? StoreItem : E?.Needs ?? Item.None;
    }

    public static readonly List<Job> Jobs = new();
    private static readonly Dictionary<Optimus.Bot, double> IdleSince = new();
    private static double _assignAt, _deployAt;

    public static Job? Of(Optimus.Bot b) => Jobs.FirstOrDefault(j => j.Bot == b);

    public static void Reset() { Jobs.Clear(); IdleSince.Clear(); }

    // ------------------------------------------------------------------ the racks
    public static int[] RackOf(Vehicle crate)
    {
        if (!Racks.TryGetValue(crate.Id, out int[]? r)) { r = BaseCatalog.Tools.Select(t => t.PerCrate).ToArray(); Racks[crate.Id] = r; }
        if (r.Length < BaseCatalog.Tools.Length)                  // a rack from before a new tool (the pallet jacks, 11-10): the new ones are there
        {
            var n = BaseCatalog.Tools.Select(t => t.PerCrate).ToArray();
            Array.Copy(r, n, r.Length);
            Racks[crate.Id] = r = n;
        }
        return r;
    }

    /// <summary>Tools promised to robots on their way to the rack (not yet off it): (crate, tool) -> count. Without this 8 robots went for 2 compactors (11-10).</summary>
    private static readonly Dictionary<(string, Tool), int> Promised = new();

    private static bool JackAvailable(Optimus.Bot b)
    {
        if (b.HasJack || DebugFree) return true;
        if (Optimus.CrateOf(b) is not Vehicle c) return false;
        return RackOf(c)[(int)Tool.PalletJack] - Promised.GetValueOrDefault((c.Id, Tool.PalletJack)) > 0;
    }

    private static bool ToolAvailable(Optimus.Bot b, Tool t)
    {
        if (t == Tool.None || b.Tool == t || DebugFree) return true;
        if (Optimus.CrateOf(b) is not Vehicle c) return false;
        return RackOf(c)[(int)t] - Promised.GetValueOrDefault((c.Id, t)) > 0;
    }

    private static void CountPromised()
    {
        Promised.Clear();
        foreach (Job j in Jobs)
        {
            if (Optimus.CrateOf(j.Bot) is not Vehicle c) continue;
            Tool t = j.Step == 8 ? j.WantTool : j.E?.Tool ?? Tool.None;
            if ((j.Step == 0 || j.Step == 8) && t != Tool.None && j.Bot.Tool != t) Promised[(c.Id, t)] = Promised.GetValueOrDefault((c.Id, t)) + 1;
            if ((j.Step == 0 && j.HeavyPart || j.Step == 5) && !j.Bot.HasJack) Promised[(c.Id, Tool.PalletJack)] = Promised.GetValueOrDefault((c.Id, Tool.PalletJack)) + 1;
        }
    }

    /// <summary>Why a site's open work waits (for its card and the bar over it): parts, tools, hands.</summary>
    public static string Waiting(Site s)
    {
        if (s.Complete) return "";
        if (s.Paused) return "paused";
        if (s.Demolish) return "";
        if (s.Current!.Elements.Where((e, i) => e.Delivery && !s.Elements[s.Stage][i].Done).Any()) return "waiting for the reactor module (BUILD > POWER > Reactor module)";
        var open = Open(s).Select(i => s.Current!.Elements[i]).ToList();
        if (open.Count == 0) return "";
        var parts = open.Where(e => e.Needs != Item.None && !DebugFree && !InStock(e.Needs)).Select(e => BaseCatalog.Of(e.Needs).Name).Distinct().ToList();
        if (parts.Count == open.Count(e => e.Needs != Item.None && !DebugFree) && parts.Count > 0 && open.All(e => e.Needs != Item.None))
            return "waiting for " + string.Join(", ", parts);
        var tools = open.Where(e => e.Tool != Tool.None).Select(e => e.Tool).Distinct()
            .Where(t => !DebugFree && !Optimus.AllBots().Any(b => b.Tool == t) && !Racks.Values.Any(r => r[(int)t] > 0)).Select(t => BaseCatalog.Of(t).Name).ToList();
        if (tools.Count > 0) return "no free " + string.Join(", ", tools);
        if (parts.Count > 0) return "short of " + string.Join(", ", parts);
        return "";
    }

    public static int WorkingOn(Site s) => Jobs.Count(j => j.Site == s);

    private static double Progress01(Site s) => s.Complete ? 1 : s.Elements[s.Stage].Count(x => x.Done) / (double)Math.Max(1, s.Elements[s.Stage].Length);

    // ------------------------------------------------------------------ every frame
    public static void Update(double dt)
    {
        if (Optimus.Frozen && !Optimus.Working)
        {
            // held by the button: every job waits as it is; its watchdog's clock does not run
            double w = Optimus.Clock;
            foreach (Job fj in Jobs) { fj.LastProgress = w; fj.CabAt = w; }
            return;
        }
        if (DebugInstant)
            foreach (Site s in Sites.ToList()) if (s.Building) CompleteNow(s);
        using (Perf.T("j.step")) foreach (Job j in Jobs.ToList()) Step(j, dt);
        double now = KsaBridge.Now;
        if (now - _assignAt > 0.5) { _assignAt = now; using (Perf.T("j.assign")) Assign(); }
    }

    /// <summary>A job on the Optimus crate's power link or its cable.</summary>
    private static bool ForLink(Job j) => j.Site != null && CrateLink.Is(j.Site) || j.Cab != null && CrateLink.Touches(j.Cab);

    /// <summary>The free robots outside, by their crates.</summary>
    private static List<Optimus.Bot> Free()
    {
        var list = new List<Optimus.Bot>();
        foreach (Optimus.Bot b in Optimus.AllBots())
        {
            if (b.At != Optimus.Where.Out || b.Body is not KittenEva k || k.IsDisposed || Of(b) != null) continue;
            if (b.Hold || b.Fall != Optimus.FallState.None || b.Goal != null || b.Battery < 0.30 || Program.ControlledVehicle == k) continue;
            if (Crews.IsCrew(b) && b.AssignedSite == 0) continue;         // a machine's crew works there (CrewWork); sent to a site by the player, it goes
            // (12-25: let go by its machine it kept standing "on duty" for ever: no work, and AUTO WORK did nothing)
            if (b.Task.StartsWith("ON DUTY")) { b.Task = "IDLE"; b.FaceCcf = null; }
            if (b.Task is not ("IDLE" or "STANDBY" or "WALKING" or "BLOCKED")) continue;
            list.Add(b);
        }
        return list;
    }

    /// <summary>12-25 (user: "no los veo hacer lo que les digo"): 14 robots, 14 of them operators - the last four of a refinery without a gram of regolith - and nobody
    /// to survey the new tank. Operators with nothing to do for a minute help with the building work, one job at a time; a machine that runs keeps half its crew.</summary>
    private static readonly Dictionary<Optimus.Bot, double> DutySince = new();
    private const double DutyWaitS = 60;
    /// <summary>Operators lent this round, and those back from a lent job that their machine has not looked at yet.</summary>
    private static readonly HashSet<Optimus.Bot> Lent = new(), Back = new();

    private static List<Optimus.Bot> Lend()
    {
        var list = new List<Optimus.Bot>();
        if (DebugFree || !Sites.Any(s => !s.Complete && !s.Paused && Open(s).Any()) && !BasePower.Cables.Any(c => !c.Done)) return list;
        double now = KsaBridge.Now;
        var bots = Optimus.AllBots().GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First());
        foreach (var (_, w) in Crews.All())
        {
            var here = w.Crew.Where(bots.ContainsKey).Select(n => bots[n]).Where(b => b.At == Optimus.Where.Out && b.Body is KittenEva k && !k.IsDisposed && !b.Hold && b.AssignedSite == 0 && !Away(b)).ToList();
            int can = w.Running ? here.Count - (w.CrewSize + 1) / 2 : here.Count;
            foreach (Optimus.Bot b in here)
            {
                if (can <= 0) break;
                if (Of(b) != null || b.Fall != Optimus.FallState.None || b.Battery < 0.30 || b.ToolWant != null || Program.ControlledVehicle == b.Body) continue;
                if (!(b.Task.StartsWith("ON DUTY") || b.Task.StartsWith("TO ITS POST") || b.Goal == null && b.Task == "IDLE")) continue;
                if (Back.Contains(b)) continue;                            // just back from a job: its machine first (CrewWork)
                if (!DutySince.TryGetValue(b, out double since) || now - since < DutyWaitS) continue;
                list.Add(b);
                can--;
            }
        }
        return list;
    }

    /// <summary>An operator away from its machine: at a building job or a cable, or sent to a site.</summary>
    private static bool Away(Optimus.Bot b) => b.AssignedSite != 0 || Of(b) is Job j && j.W == null && (j.Site != null || j.Cab != null);

    /// <summary>The robots whose tool has work they can do NOW (or whose part is on its way to it): they keep to it, no swapping back and forth (user 11-10).
    /// 12-24 (base4): the rule was "its tool is wanted by any open work" - six robots with a driver waited for a kit that lay finished in the printers' racks and
    /// none of them could fetch it: the refinery, both printers, a survey and the cables stood still. Now an element without its part keeps nobody, and a
    /// tool keeps no more robots than it has elements ready.</summary>
    private static readonly HashSet<Optimus.Bot> Keeping = new();

    private static void CountKeeping()
    {
        Keeping.Clear();
        var ready = new Dictionary<Tool, int>();
        foreach (Site s in Sites)
            foreach (int i in Open(s))
            {
                ElementDef e = s.Current!.Elements[i];
                Element el = s.Elements[s.Stage][i];
                if (e.Tool == Tool.None) continue;
                if (e.Needs == Item.None || DebugFree || s.Demolish || el.Delivered || el.HauledBy != null) ready[e.Tool] = ready.GetValueOrDefault(e.Tool) + 1;
            }
        if (ready.Count == 0) return;
        foreach (Optimus.Bot b in Optimus.AllBots().Where(b => b.Tool != Tool.None && b.At == Optimus.Where.Out && Of(b) == null && (!Crews.IsCrew(b) || b.AssignedSite != 0 || Lent.Contains(b))).OrderByDescending(b => b.Battery))
            if (ready.GetValueOrDefault(b.Tool) is var n && n > 0) { ready[b.Tool] = n - 1; Keeping.Add(b); }
    }

    /// <summary>The lift was asked for something, or it stands on its deck: hands for that first (a robot with a pallet jack puts it back).</summary>
    private static bool LiftWaits() => Warehouse.Ready().Any(w => Warehouse.Of(w).Requests.Count > 0 || w.Slots.Any(x => x.Lifted && x.Count > x.Reserved));

    private static void Assign()
    {
        // assignments to sites that are done (or gone) end
        foreach (Optimus.Bot b in Optimus.AllBots())
            if (b.AssignedSite != 0 && Sites.FirstOrDefault(x => x.Id == b.AssignedSite) is not { Complete: false }) b.AssignedSite = 0;
        CountPromised();
        List<Optimus.Bot> free = Free();
        // everyone flat and the crate off the grid (12-23): two of them, on their reserve, for its link and its cable only
        bool rescue = free.Count == 0 && CrateLink.Emergency;
        if (rescue)
        {
            int busy = Jobs.Count(ForLink);
            free = Optimus.AllBots().Where(b => b.At == Optimus.Where.Out && b.Body is KittenEva k && !k.IsDisposed && Of(b) == null && !b.Hold && b.Fall == Optimus.FallState.None
                && !b.HasJack && b.Carry == Item.None && b.Battery < 0.30 && Program.ControlledVehicle != k).OrderByDescending(b => b.Battery).Take(Math.Max(0, 2 - busy)).ToList();
        }
        int open = 0;
        Lent.Clear();
        if (!rescue) foreach (Optimus.Bot b in Lend()) { Lent.Add(b); free.Add(b); }
        CountKeeping();
        // two passes: the tool work first (parts ready or none needed); then, if no free hands are left to haul, workers fetch their own parts
        for (int pass = 0; pass < 2; pass++)
        {
        bool selfFetch = pass == 1;
        if (selfFetch && free.Any(b => !Keeping.Contains(b))) break;     // haulers there: they bring the parts
        foreach (Site s in Sites.Where(x => !x.Complete && !x.Paused && (!rescue || CrateLink.Is(x))).OrderBy(x => x.Priority).ThenBy(x => x.Id))
        {
            StageDef st = s.Current!;
            foreach (int i in Open(s).ToList())
            {
                ElementDef e = st.Elements[i];
                open++;
                if (free.Count == 0) continue;
                if (BasePads.Pads.Where(BasePads.Incoming).Any(pd => InZone(pd, s.ToCcf(e.Spot), 3))) continue;     // not under a landing ship
                if (!s.Demolish && e.Work == Work.Test && Optimus.AllBots().Any(o => o.At == Optimus.Where.Out && o.Body is KittenEva ko && Zone(s.ToLocal(Optimus.CcfOf(ko))) != 0)) continue;
                // two robots never work side by side on top of each other: a spot within 1.2 m of another job's waits its turn
                double3 spotCcf = s.ToCcf(e.Spot);
                if (Jobs.Any(o => o.E != null && !o.Haul && o.Site != null && (o.Site.ToCcf(o.E.Spot) - spotCcf).Length() < 1.2)) continue;
                // the part: lying ready at its foot (a hauler brought it), or fetched from a stockpile by the worker itself - only when no hauler can
                Element el = s.Elements[s.Stage][i];
                (Site, Slot)? pick = null;
                if (e.Needs != Item.None && !DebugFree && !el.Delivered && !s.Demolish)
                {
                    if (el.HauledBy != null) continue;                                       // on its way
                    if (!selfFetch) continue;                                                // the haulers bring it (below)
                    pick = FindItem(e.Needs, s.ToCcf(e.Spot));
                    if (pick == null) continue;
                }
                double3 at = s.ToCcf(e.Spot);
                Optimus.Bot? best = null;
                double bd = double.MaxValue;
                foreach (Optimus.Bot b in free)
                {
                    if (b.AssignedSite != 0 && b.AssignedSite != s.Id) continue;          // sent to another site (RTS)
                    if (b.Tool != e.Tool && Keeping.Contains(b)) continue;   // its tool is still wanted: it keeps to that work
                    if (!ToolAvailable(b, e.Tool)) continue;
                    bool heavy = pick != null && BaseCatalog.Heavy(e.Needs);
                    if (heavy && !JackAvailable(b)) continue;                                 // a heavy part: only with a pallet jack
                    if (b.HasJack && !heavy) continue;                                        // with a pallet jack: only heavy parts (11-10: jack and a beam on the shoulder)
                    double d = (Optimus.CcfOf(b.Body!) - at).Length() + (b.Tool == e.Tool && e.Tool != Tool.None ? -15 : 0)   // one with the tool in hand first
                               + (b.AssignedSite == s.Id ? -200 : 0)                      // then the ones sent here
                               + (Lent.Contains(b) ? 500 : 0);                            // the operators last
                    if (d < bd) { bd = d; best = b; }
                }
                if (best == null) continue;
                free.Remove(best);
                if (e.Tool != Tool.None && best.Tool != e.Tool && !DebugFree && Optimus.CrateOf(best) is Vehicle pc)
                    Promised[(pc.Id, e.Tool)] = Promised.GetValueOrDefault((pc.Id, e.Tool)) + 1;
                if (pick != null && BaseCatalog.Heavy(e.Needs) && !best.HasJack && !DebugFree && Optimus.CrateOf(best) is Vehicle jc)
                    Promised[(jc.Id, Tool.PalletJack)] = Promised.GetValueOrDefault((jc.Id, Tool.PalletJack)) + 1;
                var j = new Job { Bot = best, Site = s, Stage = s.Stage, Index = i, E = e, Step = 0 };
                if (pick is (Site z, Slot sl)) { j.PickZone = z; j.PickSlot = sl; sl.Reserved++; }
                s.Elements[s.Stage][i].By = best;
                Jobs.Add(j);
                IdleSince.Remove(best);
                Log.Info($"Base: Optimus {best.Name} -> {j.What}");
            }
        }
        }
        if (rescue) { CableLayers(free, true); free.Clear(); }
        // haulers: the free hands bring the parts of the open elements (and of the next ones, once a stage is half done) to their feet
        CountKeeping();
        Haulers(free);
        if (Lent.Count > 0)
        {
            var left = free.Where(Lent.Contains).ToList();
            free.RemoveAll(Lent.Contains);
            if (free.Count == 0 && left.Count > 0) CableLayers(left);
            foreach (Optimus.Bot b in Lent)
                if (Of(b) != null) { Back.Add(b); if (b.Task.StartsWith("ON DUTY") || b.Task.StartsWith("TO ITS POST")) { b.Goal = null; b.Task = "IDLE"; } b.FaceCcf = null; }
        }
        // the plant's operators: products off its stations onto its rack, the control rounds; then off the rack to the stockpiles
        CrewWork(free);
        Storers(free);
        FuelCouriers(free);
        FarmErrands(free);
        // a ship coming down to a pad: everyone off the pad and its slopes (and no work there)
        foreach (Site pad in BasePads.Pads.Where(BasePads.Incoming))
            foreach (Optimus.Bot b in Optimus.AllBots())
            {
                if (b.At != Optimus.Where.Out || b.Body is not KittenEva kb) continue;
                if (!InZone(pad, Optimus.CcfOf(kb), 3)) continue;
                if (Of(b) != null) Release(b, "clear of " + pad.PadName + ": a ship is landing");
                double3 away = StandbyPoint(pad, b);
                if (b.Goal == null || (b.Goal.Value - away).Length() > 1) Optimus.GoTo(b, away, "CLEAR OF " + pad.PadName + " (SHIP LANDING)");
            }
        // the cables between the power buildings, laid by free hands from reels
        CableLayers(free);
        // nothing else to do: the stockpiles down to the colony store
        Stowers(free);
        // a habitat's pressure test waits for every robot out of it: those inside are sent out
        foreach (Site s in Sites.Where(x => x.Building && x.Current!.Elements.Any(e => e.Work == Work.Test)))
            foreach (Optimus.Bot b in Optimus.AllBots())
            {
                if (b.At != Optimus.Where.Out || b.Body is not KittenEva kb || Of(b) is { E.Work: Work.Test }) continue;
                if (Zone(s.ToLocal(Optimus.CcfOf(kb))) == 0) continue;
                if (Of(b) != null) Release(b, "out for the pressure test");
                double3 outside = s.ToCcf(new double3(-s.Bp.PadHalf.X - 5 - b.Place / 22, s.Bp.PadCentre.Y - s.Bp.PadHalf.Y + 1 + b.Place % 22, 0));
                if (b.Goal == null || (b.Goal.Value - outside).Length() > 1) Optimus.GoTo(b, outside, "OUT FOR THE PRESSURE TEST");
            }
        // not enough hands: one more out of its crate (one every 4 s)
        double now = KsaBridge.Now;
        if (AutoDeploy && open > Jobs.Count(x => x.E != null) && free.Count == 0 && now - _deployAt > 4)
        {
            foreach (Vehicle crate in BaseWorld.Vehicles().Where(v => !v.IsDisposed && OptimusCrate.Is(v)))
            {
                if (!Sites.Any(s => !s.Complete && (s.Origin - Optimus.CcfOf(crate)).Length() < 400)) continue;
                Optimus.Bot? next = Optimus.BotsOf(crate).FirstOrDefault(b => b.At == Optimus.Where.Seat && b.Battery > 0.4);
                if (next == null) continue;
                Optimus.DeployOne(crate, next.Seat);
                _deployAt = now;
                break;
            }
        }
        // sent to a site with nothing for them there now: they wait at its edge, not by the crate
        foreach (Optimus.Bot b in free)
        {
            if (b.AssignedSite == 0 || Sites.FirstOrDefault(x => x.Id == b.AssignedSite) is not Site site) continue;
            // a row 5 m off the pad's -X side, one place per robot (11-10: bunched at a corner they blocked the way in)
            double3 edge = StandbyPoint(site, b);
            if ((Optimus.CcfOf(b.Body!) - edge).Length() > 2) Optimus.GoTo(b, edge, "WAITING AT " + site.Name.ToUpperInvariant());
        }
        // done here and nothing new yet: out of the way, at the edge of the site, ready (user 11-10: they stood about inside)
        foreach (Optimus.Bot b in free)
        {
            if (b.AssignedSite != 0 || b.LastSite == 0 || Sites.FirstOrDefault(x => x.Id == b.LastSite) is not { Complete: false } ls) continue;
            double3 l = ls.ToLocal(Optimus.CcfOf(b.Body!));
            double2 pc2 = ls.Bp.PadCentre, ph = ls.Bp.PadHalf;
            if (Math.Abs(l.X - pc2.X) > ph.X + 1.5 || Math.Abs(l.Y - pc2.Y) > ph.Y + 1.5) continue;
            Optimus.GoTo(b, StandbyPoint(ls, b), "STANDING BY AT " + ls.Name.ToUpperInvariant());
        }
        // getting ready: a stage nearly done, the next one's tool fetched by those free now
        foreach (Site s in Sites.Where(x => x.Building && !x.Paused && x.Stage + 1 < x.Bp.Stages.Count))
        {
            if (Progress01(s) < 0.7) continue;
            var next = s.Bp.Stages[s.Stage + 1].Elements.Where(e => e.Tool != Tool.None).GroupBy(e => e.Tool).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (next == null) continue;
            Tool t = next.Key;
            int want = Math.Min(next.Count(), 6) - Optimus.AllBots().Count(b => b.Tool == t && b.At == Optimus.Where.Out) - Jobs.Count(j => j.Step == 8 && j.WantTool == t);
            foreach (Optimus.Bot b in free.ToList())
            {
                if (want <= 0) break;
                if (Of(b) != null || b.Tool == t || Keeping.Contains(b) || !ToolAvailable(b, t)) continue;
                if (b.AssignedSite != 0 && b.AssignedSite != s.Id) continue;
                Jobs.Add(new Job { Bot = b, Step = 8, WantTool = t, Site = null });
                if (Optimus.CrateOf(b) is Vehicle cc) Promised[(cc.Id, t)] = Promised.GetValueOrDefault((cc.Id, t)) + 1;
                free.Remove(b);
                want--;
                Log.Info($"Base: Optimus {b.Name} gets ready for '{s.Bp.Stages[s.Stage + 1].Name}': {BaseCatalog.Of(t).Name}");
            }
        }
        // a pallet jack no open work needs: back in its crate
        // (a heavy part open AND in a stockpile now: else the jack only gets in the way)
        bool heavyOpen = !DebugFree && Sites.Any(s => !s.Complete && Open(s).Any(i => BaseCatalog.Heavy(s.Current!.Elements[i].Needs) && FindItem(s.Current!.Elements[i].Needs, s.Origin) != null));
        foreach (Optimus.Bot b in free.ToList())
            if (b.HasJack && !heavyOpen && (!_stowMore || LiftWaits()) && Of(b) == null) { Jobs.Add(new Job { Bot = b, Step = 10 }); free.Remove(b); }
        // idle with a tool nobody's work needs: put it back
        foreach (Optimus.Bot b in free)
        {
            if (b.Tool == Tool.None) { IdleSince.Remove(b); continue; }
            if (!IdleSince.TryGetValue(b, out double since)) { IdleSince[b] = now; continue; }
            if (now - since < 20) continue;
            bool needed = Sites.Any(s => !s.Complete && Open(s).Any(i => s.Current!.Elements[i].Tool == b.Tool));
            if (needed) continue;
            IdleSince.Remove(b);
            Jobs.Add(new Job { Bot = b, Step = 9 });
        }
    }

    /// <summary>Free robots without tool work bring parts to where they go: the element's part laid at its foot, ready for the one who fits it.</summary>
    private static void Haulers(List<Optimus.Bot> free)
    {
        if (DebugFree) return;
        foreach (Site s in Sites.Where(x => x.Building && !x.Paused).OrderBy(x => x.Priority).ThenBy(x => x.Id))
        {
            for (int si = s.Stage; si < Math.Min(s.Bp.Stages.Count, s.Stage + 2); si++)
            {
                if (si > s.Stage && s.Elements[s.Stage].Count(x => x.Done) * 2 < s.Elements[s.Stage].Length) break;   // the next stage's parts once this one is half done
                StageDef st = s.Bp.Stages[si];
                for (int i = 0; i < st.Elements.Count; i++)
                {
                    if (free.Count == 0) return;
                    ElementDef e = st.Elements[i];
                    Element el = s.Elements[si][i];
                    if (e.Needs == Item.None || el.Done || el.Delivered || el.HauledBy != null || el.By != null) continue;
                    bool heavy = BaseCatalog.Heavy(e.Needs);
                    // hands for it first: FindItem asks the colony store's lift for what is not stacked (12-24: it went up and down with loads nobody could take)
                    if (!free.Any(b => (b.AssignedSite == 0 || b.AssignedSite == s.Id) && (heavy ? JackAvailable(b) : !b.HasJack || _stowMore) && !Keeping.Contains(b))) continue;
                    // not over the next stage's own work (inside the vault before it is closed is fine)
                    if (FindItem(e.Needs, s.ToCcf(e.Spot)) is not (Site z, Slot sl)) continue;
                    double3 at = s.ToCcf(e.Spot);
                    Optimus.Bot? best = null;
                    double bd = double.MaxValue;
                    foreach (Optimus.Bot b in free)
                    {
                        if (b.AssignedSite != 0 && b.AssignedSite != s.Id) continue;
                        if (heavy ? !JackAvailable(b) : b.HasJack) continue;
                        if (Keeping.Contains(b)) continue;   // its tool has work: it does that
                        double d = (Optimus.CcfOf(b.Body!) - z.ToCcf(sl.At)).Length() + (b.AssignedSite == s.Id ? -200 : 0) + (Lent.Contains(b) ? 500 : 0);
                        if (d < bd) { bd = d; best = b; }
                    }
                    if (best == null) continue;
                    free.Remove(best);
                    var j = new Job { Bot = best, Site = s, Stage = si, Index = i, E = e, Haul = true, Step = heavy && !best.HasJack ? 5 : 1, PickZone = z, PickSlot = sl };
                    sl.Reserved++;
                    el.HauledBy = best;
                    if (heavy && !best.HasJack && Optimus.CrateOf(best) is Vehicle jc) Promised[(jc.Id, Tool.PalletJack)] = Promised.GetValueOrDefault((jc.Id, Tool.PalletJack)) + 1;
                    Jobs.Add(j);
                    IdleSince.Remove(best);
                    Log.Info($"Base: Optimus {best.Name} -> {j.What}");
                }
            }
        }
    }

    /// <summary>
    /// The machines' crews (user 11-12: "unos 2 Optimus por máquina ... que se les vea llevar material de un sitio a otro, los lingotes a la zona de
    /// descarga, ver que tocan botones"). Each machine built far enough picks two free robots (nearest, empty handed) unless the player manages its crew.
    /// Operator 1 (logistics): products off the stations - to another station of the machine (the reactor's iron to the furnace) or to its rack -, the
    /// printer's materials in from the stockpiles. Operator 2 (control): the machine's acts (its panels), loading the crucible / hopper, the control rounds.
    /// Each takes the other's work when it has none of its own. Idle, they wait at their posts.
    /// </summary>
    private static void CrewWork(List<Optimus.Bot> free)
    {
        if (DebugFree) return;
        double now = KsaBridge.Now;
        var bots = Optimus.AllBots().GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First());
        foreach (var (site, w) in Crews.All().ToList())
        {
            // the crew: gone robots dropped, the missing ones picked
            w.Crew.RemoveAll(n => !bots.ContainsKey(n));
            if (!w.Staffed(site)) { w.Present = 0; continue; }
            while (w.AutoCrew && w.Crew.Count < w.CrewSize)
            {
                double3 c = site.Origin;
                Optimus.Bot? pick = free.Where(b => b.Tool == Tool.None && !b.HasJack && b.AssignedSite == 0 && (Optimus.CcfOf(b.Body!) - c).Length() < 600)
                                        .OrderBy(b => (Optimus.CcfOf(b.Body!) - c).Length()).FirstOrDefault();
                if (pick == null) break;
                free.Remove(pick);
                w.Crew.Add(pick.Name);
                Crews.Forget();
                Log.Info($"Base: Optimus {pick.Name} joins the crew of {site.Name} as {w.RoleName(w.Crew.Count - 1)}");
            }
            var crew = w.Crew.Select(n => bots[n]).ToList();
            w.Present = crew.Count(b => !Away(b) && b.At == Optimus.Where.Out && b.Body is KittenEva kb && !kb.IsDisposed && b.Fall == Optimus.FallState.None && b.Battery > 0.05
                                         && (Optimus.CcfOf(kb) - site.Origin).Length() < 60);
            // a fresh act that lost its operator (let go): asked again
            foreach (Act a in w.Acts) if (a.By != null && Of(a.By)?.Act != a) { a.By = null; a.T = 0; }
            for (int role = 0; role < crew.Count; role++)
            {
                Optimus.Bot b = crew[role];
                // charged in its crate: back out to its machine (the crates only send robots out for building work by themselves)
                if (!b.Lunar && b.At == Optimus.Where.Seat && b.Battery > 0.95 && now - _crewDeployAt > 4 && Optimus.CrateOf(b) is Vehicle cv && !b.Hold)
                {
                    _crewDeployAt = now;
                    Optimus.DeployOne(cv, b.Seat);
                    Log.Info($"Base: Optimus {b.Name} charged, back out to {site.Name}");
                    continue;
                }
                if (b.At != Optimus.Where.Out || b.Body is not KittenEva k || k.IsDisposed || Of(b) != null) continue;
                if (b.Hold || b.Fall != Optimus.FallState.None || b.Battery < 0.22 || Program.ControlledVehicle == k || b.ToolWant != null) continue;
                if (b.Task.Contains("CHARG")) continue;
                if (b.AssignedSite != 0) continue;                              // sent to a site by the player: back here when it is done
                if (b.HasJack && !HeavyWaiting(w, now) && !(!free.Any(f => !Keeping.Contains(f)) && HeavyRack(site, w))) { Jobs.Add(new Job { Bot = b, Step = 10 }); continue; }
                // its own work first (its role's acts), then anything of its kind, then the others' (user 11-12: they cover each other)
                Job? j = CrewTask(site, w, b, role, now, true) ?? CrewTask(site, w, b, role, now, false);
                for (int r2 = 0; j == null && r2 < w.CrewSize; r2++) if (w.RoleKind(r2) != w.RoleKind(role)) j = CrewTask(site, w, b, r2, now, false);
                if (j == null && !free.Any(f => !Keeping.Contains(f))) j = EmptyRack(site, w, b, now);
                if (j != null) { DutySince.Remove(b); Back.Remove(b); }
                else if (Back.Remove(b)) DutySince[b] = now - DutyWaitS;                 // its machine has nothing for it: on with the building work
                else DutySince.TryAdd(b, now);
                // back from building work with a tool: on its rack first
                if (b.Tool != Tool.None)
                {
                    if (j != null) { Jobs.Add(j); Release(b, "its tool back on its rack first"); }
                    else if (!IdleSince.TryGetValue(b, out double held)) { IdleSince[b] = now; continue; }
                    else if (now - held < 20) continue;
                    IdleSince.Remove(b);
                    b.Goal = null; b.Task = "IDLE"; b.FaceCcf = null;
                    Jobs.Add(new Job { Bot = b, Step = 9 });
                    continue;
                }
                if (j != null)
                {
                    if (b.Goal != null) { b.Goal = null; b.Task = "IDLE"; }
                    b.FaceCcf = null;
                    Jobs.Add(j);
                    IdleSince.Remove(b);
                    if (!j.Round || !Optimus.Frozen) Log.Info($"Base: Optimus {b.Name} ({w.RoleName(role)}) -> {j.What}");     // (11-20: under warp a round every frame flooded the log)
                    continue;
                }
                // nothing to do: at its post, facing the machine
                double3 post = site.ToCcf(new double3(w.Post(role).X, w.Post(role).Y, 0));
                if (b.Goal == null && (Optimus.CcfOf(k) - post).Length() > 1.5) Optimus.GoTo(b, post, $"TO ITS POST AT {site.Name.ToUpperInvariant()}");
                else if (b.Goal == null) { b.Task = $"ON DUTY: {site.Name.ToUpperInvariant()}"; b.FaceCcf = site.ToCcf(new double3(site.Bp.PadCentre.X, site.Bp.PadCentre.Y, 0)); }
            }
        }
    }

    private static double _crewDeployAt;

    /// <summary>12-25 (user: "tengo hierro y no lo están usando los printer 3d para hacer beams"): every robot was some machine's operator, so nobody emptied the
    /// printers' output racks: full, each with a part waiting on its plate, they stood still for 40 minutes with the beams the site was asking for in them. With no
    /// free hands an operator with nothing to do takes its machine's products to the stockpiles; one of a machine that stands idle, any machine's.</summary>
    private static Job? EmptyRack(Site own, Works w, Optimus.Bot b, double now)
    {
        if (b.Tool != Tool.None) return null;
        if (w.Running && Jobs.Any(o => o.W == null && o.Store && w.Crew.Contains(o.Bot.Name))) return null;      // one at a time: the machine keeps the other
        bool idle = !w.Running && DutySince.TryGetValue(b, out double since) && now - since > 5;
        foreach (Site s in Sites.Where(x => x == own || idle && RackSite(x) && x.Body == own.Body && (x.Origin - own.Origin).Length() < 600).OrderBy(x => x == own ? 0 : 1).ThenByDescending(x => x.Slots.Count(sl => sl.Item != Item.None)))
        {
            if (!RackSite(s)) continue;
            foreach (Slot sl in s.Slots)
            {
                if (sl.Item == Item.None || sl.Count - sl.Reserved <= 0) continue;
                if (BaseCatalog.Heavy(sl.Item) && !JackAvailable(b)) continue;
                if (FindRoom(sl.Item, s.ToCcf(sl.At)) is not (Site z, Slot drop)) continue;
                return StoreJob(s, sl, z, drop, b);
            }
        }
        return null;
    }

    private static bool RackSite(Site x) => x.Bp.Id is "plant" or "printer" or "refinery_t2" or "drill_t1" or "drill_t2" or "splitter" or ColonyKit.BpId || x.Demolish;

    private static bool HeavyRack(Site own, Works w) => Sites.Any(x => (x == own || !w.Running && RackSite(x) && x.Body == own.Body && (x.Origin - own.Origin).Length() < 600)
        && x.Slots.Any(sl => sl.Count - sl.Reserved > 0 && BaseCatalog.Heavy(sl.Item)));

    private static bool HeavyWaiting(Works w, double now)
    {
        for (int k = 0; k < w.St.Length; k++)
            if (w.St[k].Kind == StationKind.Out) for (int i = 0; i < w.Held[k].Count; i++) if (BaseCatalog.Heavy(w.Held[k][i]) && w.ReadyAt(k, i, now)) return true;
        return false;
    }

    /// <summary>The next thing for a crew member, of a role's kind (0 carrying, 1 running the machine), or null.</summary>
    private static Job? CrewTask(Site site, Works w, Optimus.Bot b, int role, double now, bool own = false)
    {
        if (w.RoleKind(role) == 1)
        {
            // the panels the machine waits on (its own role's first: the refinery T2's metal and slag operators, 11-17)
            foreach (Act a in w.Acts)
                if (a.By == null && !a.Done && a.Hand.Length == 0 && (!own || a.Role < 0 || a.Role == role)) { a.By = b; a.T = 0; return new Job { Bot = b, W = w, Act = a, PickZone = site, Step = 21 }; }
            if (own && w.Acts.Any(a => a.By == null && !a.Done && a.Hand.Length == 0)) return null;
            // loading: the printer's crucible / hopper from its rack / pallet
            for (int k = 0; k < w.St.Length; k++)
            {
                int src = w.SourceOf(k);
                if (w.St[k].Kind != StationKind.In || src < 0) continue;
                Item want = w.WantAt(k);
                if (want == Item.None || w.ReadyIndex(src, want, now) < 0 || w.Count(src, want) - w.Reserved[src] <= 0) continue;
                return Carry(site, w, b, want, src, k, null, null);
            }
            // the control round
            if (w.Running && now - w.RoundAt > RefineryStations.RoundEvery && !Jobs.Any(o => o.Round && o.W == w))
            {
                w.RoundAt = now;
                return new Job { Bot = b, W = w, Round = true, PickZone = site, Step = 20, RoundStop = 0 };
            }
            return null;
        }
        if (w is Farm farm && FoodTrip(site, farm, b) is Job food) return food;
        // carrying: products off the output stations, to the machine's own input or to its rack
        for (int k = 0; k < w.St.Length; k++)
        {
            Station st = w.St[k];
            if (st.Kind != StationKind.Out || w is Farm) continue;
            for (int i = 0; i < w.Held[k].Count; i++)
            {
                Item it = w.Held[k][i];
                if (!w.ReadyAt(k, i, now) || w.Held[k].Take(i + 1).Count(x => x == it) <= w.Reserved[k]) continue;
                if (BaseCatalog.Heavy(it) && !b.HasJack && !JackAvailable(b)) continue;
                // 12-23 (user: "plagioclase concentrate, porque no tengo"): every crate went on to the cells and none was ever in stock - the research that takes it
                // (sodium-ion cells) waited for ever: the first ConcWant go to the stockpiles
                if (st.To >= 0 && !(it == Item.AnorthiteCrate && CountItem(it) < MiningWorld.ConcWant))
                {
                    if (w.Room(st.To) <= 0) continue;
                    return Carry(site, w, b, it, k, st.To, null, null);
                }
                if (site.Slots.Count == 0) MiningWorld.MakeSlotsFor(site);
                ItemDef d = BaseCatalog.Of(it);
                Slot? drop = site.Slots.FirstOrDefault(x => x.Item == it && x.Count + x.Incoming < d.PerSlot) ?? site.Slots.FirstOrDefault(x => x.Item == Item.None && x.Count == 0 && x.Incoming == 0);
                if (drop == null) continue;                                   // its rack is full: the free hands empty it first
                return Carry(site, w, b, it, k, -1, null, drop);
            }
        }
        // materials in from the stockpiles (the printer's ingot rack and feedstock pallet)
        for (int k = 0; k < w.St.Length; k++)
        {
            if (w.St[k].Kind != StationKind.In || w.SourceOf(k) >= 0) continue;
            Item want = w.WantAt(k);
            if (want == Item.None) continue;
            if (BaseCatalog.Heavy(want) && !b.HasJack && !JackAvailable(b)) continue;       // (12-25: taken and let go twice a second, the lift up and down for it)
            if (FindItem(want, site.ToCcf(new double3(w.St[k].Spot.X, w.St[k].Spot.Y, 0))) is not (Site z, Slot sl)) continue;
            return Carry(site, w, b, want, -1, k, (z, sl), null);
        }
        return null;
    }

    /// <summary>A crew carry: from a station (or a stockpile's place) to a station (or the machine's rack).</summary>
    private static Job Carry(Site site, Works w, Optimus.Bot b, Item it, int from, int to, (Site z, Slot sl)? pick, Slot? rack)
    {
        bool heavy = BaseCatalog.Heavy(it);
        var j = new Job { Bot = b, W = w, Store = true, StoreItem = it, Step = heavy && !b.HasJack ? 5 : 1, PickStation = from, FromStation = from, DropStation = to };
        if (from >= 0) { j.PickZone = site; w.Reserved[from]++; }
        else if (pick is (Site z, Slot sl)) { j.PickZone = z; j.PickSlot = sl; sl.Reserved++; }
        if (to >= 0) { j.DropZone = site; w.Incoming[to].Add(it); }
        else if (rack != null) { j.DropZone = site; j.DropSlot = rack; rack.Incoming++; if (rack.Item == Item.None) rack.Item = it; }
        if (heavy && !b.HasJack && Optimus.CrateOf(b) is Vehicle jc) Promised[(jc.Id, Tool.PalletJack)] = Promised.GetValueOrDefault((jc.Id, Tool.PalletJack)) + 1;
        return j;
    }

    /// <summary>Free hands carry the processing plant's products from its output rack to the stockpiles of their kind (user 11-11: "como si
    /// cargasen una caja"): crates in both arms, pad tiles and blocks on a pallet jack. The nearest stockpile place with room; one robot a crate.</summary>
    private static readonly HashSet<Item> _storeLogged = new();
    public const double HandKg = 30, JackKg = 250;

    private static void Storers(List<Optimus.Bot> free)
    {
        if (DebugFree) return;
        foreach (Site plant in Sites.Where(RackSite))
            foreach (Slot sl in plant.Slots)
            {
                // 11-19: no stockpile slot has room for it: into the colony store (the plant never stops for room)
                if (plant.Bp.Id != ColonyKit.BpId && !Warehouse.Any() && sl.Item != Item.None && sl.Count - sl.Reserved > 0 && FindRoom(sl.Item, plant.ToCcf(sl.At)) == null)
                {
                    Item it = sl.Item;
                    int k = sl.Count - sl.Reserved;
                    ToStore(it, k);
                    sl.Count -= k;
                    if (sl.Count == 0 && sl.Reserved == 0 && sl.Incoming == 0) sl.Item = Item.None;
                    if (_storeLogged.Add(it)) Log.Info($"Base: no stockpile room for {BaseCatalog.Of(it).Name}: into the colony store ({Stored(it)} there)");
                    continue;
                }
                while (free.Count > 0 && sl.Item != Item.None && sl.Count - sl.Reserved > 0)
                {
                    Item item = sl.Item;
                    double3 at = plant.ToCcf(sl.At);
                    if (FindRoom(item, at) is not (Site z, Slot drop)) break;
                    bool heavy = BaseCatalog.Heavy(item);
                    Optimus.Bot? best = null;
                    double bd = double.MaxValue;
                    foreach (Optimus.Bot b in free)
                    {
                        if (b.AssignedSite != 0 && b.AssignedSite != plant.Id) continue;
                        if (heavy && !JackAvailable(b)) continue;                                   // 11-19: a robot with a jack takes light loads too (a pallet of them)
                        if (Keeping.Contains(b)) continue;
                        double d = (Optimus.CcfOf(b.Body!) - at).Length();
                        if (d < bd) { bd = d; best = b; }
                    }
                    if (best == null) break;
                    free.Remove(best);
                    Job j = StoreJob(plant, sl, z, drop, best);
                    Jobs.Add(j);
                    IdleSince.Remove(best);
                    Log.Info($"Base: Optimus {best.Name} -> {j.What}");
                }
            }
    }

    /// <summary>A robot's trip from a machine's rack to a stockpile place. 11-19 (user: "trabajan lento"): as many as it can carry in one trip - by hand up to
    /// HandKg, on a pallet jack up to JackKg - as far as the place it goes to has room.</summary>
    private static Job StoreJob(Site plant, Slot sl, Site z, Slot drop, Optimus.Bot best)
    {
        Item item = sl.Item;
        bool heavy = BaseCatalog.Heavy(item);
        ItemDef idf = BaseCatalog.Of(item);
        int n = Math.Max(1, (int)((heavy || best.HasJack ? JackKg : HandKg) * (best.Lunar ? Optimus.LunarLoad : 1) / Math.Max(1, idf.MassKg)));
        n = Math.Max(1, Math.Min(n, Math.Min(sl.Count - sl.Reserved, idf.PerSlot - drop.Count - drop.Incoming)));
        var j = new Job { Bot = best, Store = true, StoreItem = item, N = n, Step = heavy && !best.HasJack ? 5 : 1, PickZone = plant, PickSlot = sl, DropZone = z, DropSlot = drop };
        sl.Reserved += n;
        drop.Incoming += n;
        if (drop.Item == Item.None) drop.Item = item;          // kept for it (no other item goes there meanwhile)
        if (heavy && !best.HasJack && Optimus.CrateOf(best) is Vehicle jc) Promised[(jc.Id, Tool.PalletJack)] = Promised.GetValueOrDefault((jc.Id, Tool.PalletJack)) + 1;
        return j;
    }

    /// <summary>The T4's fuel from the Moon (user 11-18: "algo físico que se traiga directamente y se inyecte a la central nuclear"): a free hand
    /// takes a fuel salt canister from a fuel plant's yard on a pallet jack to the fuel port of a reactor that has room for its thorium (the
    /// nearest), one canister a reactor at a time; the reactor melts it into its salt when it is set down (Reactor.Fuel).</summary>
    private static void FuelCouriers(List<Optimus.Bot> free)
    {
        if (free.Count == 0) return;
        foreach (Site plant in Sites.Where(x => x.Bp.Id == "fuel_plant" && x.Complete))
            foreach (Slot sl in plant.Slots)
            {
                if (free.Count == 0 || sl.Item != Item.FuelCanister || sl.Count - sl.Reserved <= 0) continue;
                double3 at = plant.ToCcf(sl.At);
                Site? reactor = Sites.Where(r => r.Bp.Id == "nuke_t4" && r.Body == plant.Body && Nuclear.Of(r) is Reactor rx && rx.Delivered
                                                 && rx.ThKg < Reactor.ThCapKg - FuelPlant.CanThKg && (r.Origin - plant.Origin).Length() < 5000)
                                     .OrderBy(r => (r.Origin - plant.Origin).Length()).FirstOrDefault();
                if (reactor == null) return;
                if (reactor.Slots.Count == 0) MiningWorld.MakeSlotsFor(reactor);
                Slot port = reactor.Slots[0];
                if (port.Incoming > 0 || port.Count > 0) continue;           // one on its way (or not melted yet): the next after it
                Optimus.Bot? best = null;
                double bd = double.MaxValue;
                foreach (Optimus.Bot b in free)
                {
                    if (b.AssignedSite != 0 && b.AssignedSite != plant.Id) continue;
                    if (!JackAvailable(b)) continue;
                    if (Keeping.Contains(b)) continue;
                    double d = (Optimus.CcfOf(b.Body!) - at).Length();
                    if (d < bd) { bd = d; best = b; }
                }
                if (best == null) return;
                free.Remove(best);
                var j = new Job { Bot = best, Store = true, StoreItem = Item.FuelCanister, Step = best.HasJack ? 1 : 5, PickZone = plant, PickSlot = sl, DropZone = reactor, DropSlot = port };
                sl.Reserved++;
                port.Incoming++;
                port.Item = Item.FuelCanister;
                if (!best.HasJack && Optimus.CrateOf(best) is Vehicle jc) Promised[(jc.Id, Tool.PalletJack)] = Promised.GetValueOrDefault((jc.Id, Tool.PalletJack)) + 1;
                Jobs.Add(j);
                IdleSince.Remove(best);
                Log.Info($"Base: Optimus {best.Name} -> a fuel salt canister from {plant.Name} to {reactor.Name}'s fuel port");
            }
    }

    /// <summary>Free hands lay the planned cables: a reel from the stockpile (25 m), unrolled walking the route from where the last one stopped.</summary>
    private static long _noReelAt = -100000;

    private static void CableLayers(List<Optimus.Bot> free, bool linkOnly = false)
    {
        if (DebugInstant) foreach (BasePower.Cable c in BasePower.Cables) if (!BasePower.TakeUp(c)) c.Laid = c.Length;
        BasePower.Cables.RemoveAll(c => c.By == null && c.Laid <= 0.05 && BasePower.TakeUp(c));
        // the printer's cable first: it makes the next reels
        bool Prints(int id) => Sites.Any(x => x.Id == id && x.Bp.Id == "printer");
        foreach (BasePower.Cable c in BasePower.Cables.OrderByDescending(c => CrateLink.Touches(c) ? 2 : Prints(c.A) || Prints(c.B) ? 1 : 0).ToList())
        {
            if (free.Count == 0) return;
            if (linkOnly && !CrateLink.Touches(c)) continue;
            bool up = BasePower.TakeUp(c);
            if (c.Done && !up || c.By != null || c.Route.Count < 2) continue;
            (Site, Slot)? reel = null;
            double want = Math.Min(BasePower.ReelM, c.Length - c.Laid);
            bool rests = !up && !DebugFree && BasePower.SpareM >= want;         // the used reels' rests do it
            if (!DebugFree && !rests && !up)
            {
                if (!free.Any(b => (!b.HasJack || _stowMore) && b.AssignedSite == 0 && !Keeping.Contains(b))) return;     // nobody for it: the lift is not asked for reels
                reel = FindItem(Item.Cable, c.Route[0]);
                if (reel == null)
                {
                    if (Environment.TickCount64 - _noReelAt > 60000) { _noReelAt = Environment.TickCount64; BaseUi.Say("cables are waiting: no cable reels left - print some (PRINTER: Cable reel)"); }
                    continue;
                }
            }
            double3 start = BasePower.Along(c, c.Laid).at;
            Optimus.Bot? best = null;
            double bd = double.MaxValue;
            foreach (Optimus.Bot b in free)
            {
                if (b.HasJack || b.AssignedSite != 0) continue;
                if (Keeping.Contains(b)) continue;
                double d = (Optimus.CcfOf(b.Body!) - start).Length();
                if (d < bd) { bd = d; best = b; }
            }
            if (best == null) continue;
            free.Remove(best);
            var j = new Job { Bot = best, Cab = c, Step = 1, ReelEnd = Math.Min(c.Length, c.Laid + BasePower.ReelM) };
            if (up) { j.TakeUp = true; j.Step = 2; j.ReelEnd = Math.Max(0, c.Laid - BasePower.ReelM); j.CabLaid = c.Laid; j.CabAt = Optimus.Clock; }
            if (rests) { BasePower.SpareM -= want; j.RestM = want; best.Carry = Item.Cable; }
            j.ReelFrom = c.Laid;
            if (reel is (Site z, Slot sl)) { j.PickZone = z; j.PickSlot = sl; sl.Reserved++; }
            c.By = best;
            Jobs.Add(j);
            IdleSince.Remove(best);
            Log.Info($"Base: Optimus {best.Name} -> {j.What}");
        }
    }

    /// <summary>A distance measured flat (along the ground, not through it): cable routes lie on a plane, the robots on the real ground.</summary>
    private static double Flat(double3 v, double3 at) { double3 u = double3.Normalize(at); return (v - u * double3.Dot(v, u)).Length(); }

    private static void CableStep(Job j, double dt)
    {
        Optimus.Bot b = j.Bot;
        BasePower.Cable c = j.Cab!;
        switch (j.Step)
        {
            case 1:     // the reel
            {
                if (j.PickSlot == null) { if (DebugFree || b.Carry == Item.Cable) { b.Carry = Item.Cable; j.Step = 2; j.Going = false; } else Release(b, "no reel"); break; }
                if (!j.Going)
                {
                    double3 slot = j.PickZone!.ToCcf(j.PickSlot.At), here = Optimus.CcfOf(b.Body!);
                    double3 d0 = here - slot;
                    d0 -= double3.Normalize(slot) * double3.Dot(d0, double3.Normalize(slot));
                    j.Target = slot + (d0.LengthSquared() > 1e-4 ? double3.Normalize(d0) : j.PickZone.Right) * 1.0;
                }
                if (!Arrive(j, j.Target, "FETCHING A CABLE REEL")) break;
                b.WorkKind = Work.Place;
                j.T += dt;
                if (j.T < 1.2) break;
                Slot sl = j.PickSlot;
                sl.Reserved = Math.Max(0, sl.Reserved - 1);
                if (sl.Count <= 0 || sl.Item != Item.Cable) { b.WorkKind = Work.None; Release(b, "reel gone"); break; }
                sl.Count--;
                if (sl.Count == 0) sl.Item = Item.None;
                b.Carry = Item.Cable;
                b.WorkKind = Work.None;
                j.PickSlot = null;
                j.Step = 2; j.Going = false; j.T = 0;
                break;
            }
            case 2:     // to where the cable stops
                if (!Arrive(j, BasePower.Along(c, c.Laid).at, "TO CABLE " + c.Id)) break;
                j.Step = 3; j.Going = false; j.T = 0;
                break;
            case 3:     // unrolling it, walking the route
            {
                b.WorkKind = Work.Cable;
                b.WalkScale = 0.55;
                if (j.TakeUp) { TakeUpStep(j, c); break; }
                b.Task = $"LAYING CABLE {c.Id}";
                double3 here = Optimus.CcfOf(b.Body!);
                c.Laid = Math.Max(c.Laid, BasePower.Progress(c, here, c.Laid, Math.Min(j.ReelEnd, c.Laid + 1.5)));      // never ahead of the robot (11-10: 10 m "laid" in 3 s)
                // the reel's end by a junction the robot cannot stand on: close enough is there
                if (j.ReelEnd - c.Laid < 1.5 && Flat(here - BasePower.Along(c, j.ReelEnd).at, here) < 1.6) c.Laid = j.ReelEnd;
                // standing at its goal and the cable not growing (3 s): it reaches to where the robot stands
                if (c.Laid > j.CabLaid + 0.05) { j.CabLaid = c.Laid; j.CabAt = Optimus.Clock; j.Pushes = 0; }
                else
                {
                    // not growing: at its goal for 3 s, or anywhere for 5 s (its next point unreachable: something built on the route since it was
                    // planned, 11-11) - the cable goes on to where the robot is going (laid over it, as a real cable on the ground); stuck 12 s, the
                    // rest of the route is planned again from here
                    double still = Optimus.Clock - j.CabAt;
                    bool atGoal = b.Goal is double3 gl && Flat(gl - here, here) < 1.2;
                    if (j.Pushes >= 3 && !j.Rerouted) { BasePower.Reroute(c); j.Rerouted = true; j.ReelEnd = Math.Min(j.ReelEnd, c.Length); j.CabAt = Optimus.Clock; b.Goal = null; }
                    else if (still > 3 && atGoal || still > 5)
                    {
                        c.Laid = Math.Min(j.ReelEnd, c.Laid + 1.0);
                        j.CabLaid = c.Laid; j.CabAt = Optimus.Clock;
                        if (!atGoal) j.Pushes++;
                    }
                }
                if (c.Laid >= j.ReelEnd - 0.3)
                {
                    c.Laid = j.ReelEnd;
                    b.WorkKind = Work.None; b.WalkScale = 1; b.Carry = Item.None; b.Goal = null; b.Task = "IDLE";
                    c.By = null;
                    if (j.RestM <= 0 && !DebugFree) BasePower.SpareM += Math.Clamp(BasePower.ReelM - (j.ReelEnd - j.ReelFrom), 0, BasePower.ReelM);
                    Jobs.Remove(j);
                    Log.Info($"Base: Optimus {b.Name}: cable {c.Id} laid to {c.Laid:0}/{c.Length:0} m{(c.Done ? " - connected" : "")}");
                    break;
                }
                // a few metres ahead along the route, all the time
                double3 ahead = BasePower.Along(c, Math.Min(j.ReelEnd, c.Laid + 3.0)).at;
                if (b.Goal == null || (b.Goal.Value - ahead).Length() > 0.8) Optimus.GoTo(b, ahead, b.Task);
                break;
            }
        }
    }

    /// <summary>Winding a cable up, walking back along it: its metres go to the used reels, for the next cables (user 12-24).</summary>
    private static void TakeUpStep(Job j, BasePower.Cable c)
    {
        Optimus.Bot b = j.Bot;
        b.Task = $"TAKING UP CABLE {c.Id}";
        double3 here = Optimus.CcfOf(b.Body!);
        double was = c.Laid, to = BasePower.Back(c, here, j.ReelEnd);
        // its end by a junction the robot cannot stand on; or its way shut (5 s): it pulls the cable in from where it is
        if (c.Laid - j.ReelEnd < 1.5 && Flat(here - BasePower.Along(c, j.ReelEnd).at, here) < 1.6) to = j.ReelEnd;
        else if (Optimus.Clock - j.CabAt > 5) to = Math.Min(to, c.Laid - 1.0);
        c.Laid = Math.Max(j.ReelEnd, Math.Min(c.Laid, to));
        if (was - c.Laid > 1e-6) { j.CabAt = Optimus.Clock; if (!DebugFree) BasePower.SpareM += was - c.Laid; }
        if (c.Laid <= j.ReelEnd + 0.3)
        {
            if (!DebugFree) BasePower.SpareM += c.Laid - j.ReelEnd;
            c.Laid = j.ReelEnd;
            b.WorkKind = Work.None; b.WalkScale = 1; b.Carry = Item.None; b.Goal = null; b.Task = "IDLE";
            c.By = null;
            Jobs.Remove(j);
            Log.Info($"Base: Optimus {b.Name}: cable {c.Id} taken up to {c.Laid:0} m{(c.Laid <= 0.05 ? " - gone" : "")}, {BasePower.SpareM:0} m on the used reels");
            if (c.Laid <= 0.05) BasePower.Cables.Remove(c);
            return;
        }
        double3 back = BasePower.Along(c, Math.Max(j.ReelEnd, c.Laid - 3.0)).at;
        if (b.Goal == null || (b.Goal.Value - back).Length() > 0.8) Optimus.GoTo(b, back, b.Task);
    }

    public static double BermOf(Site s) => Berm(s);

    /// <summary>Within a site's footprint and slopes, plus a margin (m)?</summary>
    public static bool InZone(Site s, double3 ccf, double margin)
    {
        double3 l = s.ToLocal(ccf);
        double hx = (s.Kind == "zone" ? s.ZoneHx : s.Bp.PadHalf.X) + (s.Bp.HasPad ? Berm(s) : 0) + margin;
        double hy = (s.Kind == "zone" ? s.ZoneHy : s.Bp.PadHalf.Y) + (s.Bp.HasPad ? Berm(s) : 0) + margin;
        double2 c = s.Kind == "zone" ? new double2(0, 0) : s.Bp.PadCentre;
        return Math.Abs(l.X - c.X) < hx && Math.Abs(l.Y - c.Y) < hy && Math.Abs(l.Z) < 30;
    }

    /// <summary>Where a robot waits by a site: a row beside it, on the first side (of four) that is clear of every other site and its slopes
    /// (11-10: two pads side by side, the waiting row fell on the other pad's barriers).</summary>
    public static double3 StandbyPoint(Site s, Optimus.Bot b)
    {
        double2 c = s.Kind == "zone" ? new double2(0, 0) : s.Bp.PadCentre;
        double hx = (s.Kind == "zone" ? s.ZoneHx : s.Bp.PadHalf.X) + (s.Bp.HasPad ? Berm(s) : 0) + 2.5;
        double hy = (s.Kind == "zone" ? s.ZoneHy : s.Bp.PadHalf.Y) + (s.Bp.HasPad ? Berm(s) : 0) + 2.5;
        double off = b.Lunar ? b.Seat % 8 + 8.5 : b.Seat - 6.5;
        if (b.Lunar) { hx += b.Seat / 8; hy += b.Seat / 8; }        // eight a row, the next eight behind
        var sides = new[] { new double3(c.X - hx, c.Y + off, 0), new double3(c.X + hx, c.Y + off, 0), new double3(c.X + off, c.Y - hy, 0), new double3(c.X + off, c.Y + hy, 0) };
        foreach (double3 l in sides)
        {
            double3 p = s.ToCcf(l);
            if (Sites.All(o => o == s || !InZone(o, p, 1.5))) return p;
        }
        return s.ToCcf(sides[0] + new double3(-6, 0, 0));
    }

    /// <summary>Where a hauler lays an element's part: beside the worker's spot, a little out of its way.</summary>
    public static double3 DropLocal(ElementDef e) => e.Spot + new double3(0.55, -0.45, 0);

    // ------------------------------------------------------------------ one job, step by step
    private static void Step(Job j, double dt)
    {
        Optimus.Bot b = j.Bot;
        if (b.Lunar) dt *= Optimus.LunarWork;
        // a trip to the rack lost on the way (its goal gone): called off, the job asks again (11-10: three robots stood 3.5 min holding the shell's panels)
        if (b.ToolWant != null && b.At == Optimus.Where.Out && b.Goal == null) { b.ToolWant = null; b.Returning = false; j.T = 0; }
        if (b.ToolWant != null || b.At == Optimus.Where.Inside) return;        // in its crate at the rack, or walking back out with the tool: on when it is out
        double wallNow = Optimus.Clock;
        // the watchdog counts only time standing still (11-12 test: at x3600 a frame is 60 s - a 100 m walk to a stockpile was let go before it got there, every frame)
        if (j.Step != j.LastStep || j.Step == 3) { j.LastStep = j.Step; j.LastProgress = wallNow; j.StepAt = wallNow; }
        else if (b.Speed > 0.25) j.LastProgress = wallNow;
        if (wallNow - j.LastProgress > 90) { b.NavReplan = true; Release(b, "no progress for 90 s"); return; }
        if (j.Step != 3 && wallNow - j.StepAt > 900) { b.NavReplan = true; Release(b, "one step for 15 min"); return; }
        if (b.At != Optimus.Where.Out || b.Body is not KittenEva k || k.IsDisposed) { Release(b, "gone"); return; }
        if (j.Site != null && (!Sites.Contains(j.Site) || (j.Haul ? j.Site.Stage > j.Stage : j.Site.Stage != j.Stage))) { Release(b, "stage over"); return; }
        if (b.Battery < 0.20 && j.Step != 3 && !(CrateLink.Emergency && ForLink(j))) { Release(b, "battery low: to charge"); return; }       // 20 %: off to charge (user 11-11)
        if (b.Fall != Optimus.FallState.None) { j.Going = false; return; }        // getting up: carries on after
        if (Program.ControlledVehicle == k) { Release(b, "taken by hand"); return; }
        Vehicle? crate = Optimus.CrateOf(b);
        if (j.Cab != null) { CableStep(j, dt); return; }
        switch (j.Step)
        {
            case 5:     // the pallet jack, for a heavy part
            case 10:    // the pallet jack back
            {
                bool take = j.Step == 5;
                if (b.HasJack == take) { if (take) { j.Step = 1; j.Going = false; j.T = 0; } else Jobs.Remove(j); break; }
                if (crate == null) { if (DebugFree && take) { b.HasJack = true; j.Step = 1; } else Release(b, "no crate"); break; }
                if (take && RackOf(crate)[(int)Tool.PalletJack] <= 0 && !DebugFree) { Release(b, "no pallet jack free"); break; }
                if (j.T > 0) { Release(b, "could not get the pallet jack"); break; }
                j.T = 1;
                Optimus.FetchTool(b, Tool.PalletJack);
                break;
            }
            case 0:     // the tool
            case 8:
            case 9:
            {
                Tool want = j.Step == 9 ? Tool.None : j.Step == 8 ? j.WantTool : j.E!.Tool;
                if (j.Step == 8 && b.Tool == want) { Jobs.Remove(j); break; }
                if (want == Tool.None && j.Step == 0 || b.Tool == want) { j.Step = j.HeavyPart && !b.HasJack ? 5 : 1; j.Going = false; j.T = 0; break; }
                if (crate == null) { if (DebugFree && j.Step == 0) { b.Tool = want; j.Step = 1; } else Release(b, "no crate"); break; }
                if (want != Tool.None && RackOf(crate)[(int)want] <= 0 && !DebugFree) { Release(b, "tool taken"); break; }
                if (j.T > 0) { Release(b, "could not get its tool"); break; }       // came back without it
                j.T = 1;
                Optimus.FetchTool(b, want);                                         // into the crate to the rack and back out (Optimus)
                break;
            }
            case 21:    // an act: the machine's panel worked (user 11-12: "ver que tocan botones")
            {
                Site ms = j.PickZone!;
                Act a = j.Act!;
                if (j.W == null || !j.W.Acts.Contains(a) || a.Done) { b.WorkKind = Work.None; b.FaceCcf = null; b.Task = "IDLE"; Jobs.Remove(j); break; }
                if (j.T < 0.01)
                {
                    if (!Arrive(j, ms.ToCcf(new double3(a.Spot.X, a.Spot.Y, 0)), "TO " + a.Name.ToUpperInvariant())) break;
                    b.FaceCcf = ms.ToCcf(new double3(a.Face.X, a.Face.Y, 0));
                    j.T = 0.02;
                }
                b.Task = a.Name.ToUpperInvariant();
                b.WorkKind = j.T > 0.8 ? a.Kind : Work.None;            // turned to it first, then at work
                j.T += dt;
                a.T = Math.Clamp((j.T - 0.8) / a.Secs, 0, 1);
                if (j.T < a.Secs + 0.8) break;
                a.Done = true;
                b.WorkKind = Work.None; b.FaceCcf = null; b.Task = "IDLE";
                Jobs.Remove(j);
                Log.Info($"Base: Optimus {b.Name} done: {a.Name} ({ms.Name})");
                break;
            }
            case 20:    // the control round: each panel in turn
            {
                Site plant = j.PickZone!;
                var panels = j.W?.Panels ?? RefineryStations.Panels;
                if (j.RoundStop >= panels.Length) { b.WorkKind = Work.None; b.FaceCcf = null; b.Task = "IDLE"; Jobs.Remove(j); if (!Optimus.Frozen) Log.Info($"Base: Optimus {b.Name} finished the control round of {plant.Name}"); break; }
                var (pname, spot, face) = panels[j.RoundStop];
                if (j.T < 0.01)
                {
                    if (!Arrive(j, plant.ToCcf(new double3(spot.X, spot.Y, 0)), "ROUND: " + pname.ToUpperInvariant())) break;
                    b.FaceCcf = plant.ToCcf(new double3(face.X, face.Y, 0));
                    j.T = 0.02;
                }
                b.Task = "ROUND: CHECKING " + pname.ToUpperInvariant();
                b.WorkKind = j.T > 0.8 ? Work.Test : Work.None;         // turned to it first, then keying
                j.T += dt;
                if (j.T < 6) break;
                b.WorkKind = Work.None;
                j.RoundStop++;
                j.T = 0;
                j.Going = false;
                break;
            }
            case 1:     // the part
            {
                // operating: the product from its station (not a rack's place)
                if (j.PickStation >= 0 && b.Carry == Item.None && j.W != null)
                {
                    Site plant = j.PickZone!;
                    Works pl = j.W;
                    var st = pl.St[j.PickStation];
                    if (pl.ReadyIndex(j.PickStation, j.StoreItem, KsaBridge.Now) < 0) { Release(b, "product gone"); break; }
                    if (j.T < 0.01 && !Arrive(j, plant.ToCcf(new double3(st.Spot.X, st.Spot.Y, 0)), "TO " + st.Name.ToUpperInvariant())) break;
                    if (j.T < 0.01) { b.FaceCcf = plant.ToCcf(new double3(st.Face.X, st.Face.Y, 0)); j.T = 0.02; }
                    b.Task = "TAKING " + BaseCatalog.Of(j.StoreItem).Name.ToUpperInvariant();
                    b.WorkKind = Work.Place;
                    j.T += dt;
                    if (j.T < 1.4) break;
                    int at = pl.ReadyIndex(j.PickStation, j.StoreItem, KsaBridge.Now);
                    if (at < 0) { Release(b, "product gone"); break; }
                    pl.TakeAt(j.PickStation, at);
                    pl.Reserved[j.PickStation] = Math.Max(0, pl.Reserved[j.PickStation] - 1);
                    b.Carry = j.StoreItem;
                    b.WorkKind = Work.None;
                    b.FaceCcf = null;
                    j.PickStation = -2;                                   // taken (Release puts it back on the rack if it lets go)
                    j.Step = 2; j.Going = false; j.T = 0;
                    break;
                }
                if (b.HasJack && Optimus.Clock - b.JackOutAt < 1.6) { b.WorkKind = Work.Place; break; }     // unfolding the jack
                if (b.WorkKind == Work.Place && j.PickSlot != null && !j.Going) b.WorkKind = Work.None;
                if (j.PickSlot == null || b.Carry != Item.None) { j.Step = 2; j.Going = false; break; }
                // at the edge of the stack, on the side it comes from (not into its middle)
                if (!j.Going)
                {
                    double3 slot = j.PickZone!.ToCcf(j.PickSlot.At), here = Optimus.CcfOf(k);
                    double3 d0 = here - slot;
                    double3 up0 = double3.Normalize(slot);
                    d0 -= up0 * double3.Dot(d0, up0);
                    double3 side = double3.Dot(d0, j.PickZone.Right) >= 0 ? j.PickZone.Right : -j.PickZone.Right;
                    // the plant's rack stands on its pad's edge: always picked from beside the stack, on the pad (not from its bank, 11-11)
                    if (j.PickZone.Bp.Id != "plant" && Math.Abs(double3.Dot(d0, j.PickZone.Fwd)) > Math.Abs(double3.Dot(d0, j.PickZone.Right)) * 1.5) side = double3.Dot(d0, j.PickZone.Fwd) >= 0 ? j.PickZone.Fwd : -j.PickZone.Fwd;
                    if (Warehouse.IsStore(j.PickZone) || ColonyKit.Is(j.PickZone)) side = -j.PickZone.Fwd;   // the lift's deck: always from the shaft's front edge (the starter container's deck: from its front)
                    j.Target = slot + side * (side == j.PickZone.Fwd || side == -j.PickZone.Fwd ? 1.25 : 0.85);
                }
                if (!Arrive(j, j.Target, "FETCHING " + BaseCatalog.Of(j.Part).Name.ToUpperInvariant())) break;
                b.WorkKind = Work.Place;
                j.T += dt;
                if (j.T < 1.2) break;
                Slot sl = j.PickSlot;
                sl.Reserved = Math.Max(0, sl.Reserved - j.N);
                if (sl.Count <= 0 || sl.Item != j.Part) { j.PickSlot = null; b.WorkKind = Work.None; Release(b, "part gone"); break; }
                int took = Math.Min(j.N, sl.Count);
                if (took < j.N && j.DropSlot is Slot shortDrop) shortDrop.Incoming = Math.Max(0, shortDrop.Incoming - (j.N - took));
                j.N = took;
                sl.Count -= took;
                if (sl.Count == 0) sl.Item = Item.None;
                b.Carry = j.Part;
                b.WorkKind = Work.None;
                j.PickSlot = null;
                j.Step = 2;
                j.Going = false;
                j.T = 0;
                break;
            }
            case 2:     // to the element (or, storing, to its stockpile place)
            {
                if (j.Store && j.DropStation >= 0 && j.W != null)
                {
                    // into a machine's input station: the furnace's charging table, the cells' feeder, the printer's rack / pallet / crucible / hopper
                    Site ms = j.DropZone!;
                    Station st = j.W.St[j.DropStation];
                    if (!Sites.Contains(ms)) { Release(b, "machine gone"); break; }
                    if (j.T < 0.01)
                    {
                        if (!Arrive(j, ms.ToCcf(new double3(st.Spot.X, st.Spot.Y, 0)), "CARRYING " + BaseCatalog.Of(j.StoreItem).Name.ToUpperInvariant() + " TO " + st.Name.ToUpperInvariant())) break;
                        b.FaceCcf = ms.ToCcf(new double3(st.Face.X, st.Face.Y, 0));
                        j.T = 0.02;
                    }
                    b.Task = (st.Hidden ? "LOADING " : "PUTTING DOWN ") + BaseCatalog.Of(j.StoreItem).Name.ToUpperInvariant();
                    b.WorkKind = Work.Place;
                    j.T += dt;
                    if (j.T < (st.Hidden ? 2.4 : 1.4)) break;
                    b.WorkKind = Work.None;
                    b.FaceCcf = null;
                    b.Carry = Item.None;
                    j.W.Incoming[j.DropStation].Remove(j.StoreItem);
                    j.W.Lay(j.DropStation, j.StoreItem, KsaBridge.Now);
                    b.Task = "IDLE";
                    Jobs.Remove(j);
                    Log.Info($"Base: Optimus {b.Name} put {BaseCatalog.Of(j.StoreItem).Name} on {st.Name}");
                    break;
                }
                if (j.Store)
                {
                    Site z = j.DropZone!;
                    Slot ds = j.DropSlot!;
                    if (!Sites.Contains(z)) { Release(b, "stockpile gone"); break; }
                    if (!j.Going && j.T < 0.01)
                    {
                        // at the edge of the place, on the side it comes from
                        double3 slot = z.ToCcf(ds.At), here = Optimus.CcfOf(k);
                        double3 d0 = here - slot;
                        double3 up0 = double3.Normalize(slot);
                        d0 -= up0 * double3.Dot(d0, up0);
                        double3 side = Math.Abs(double3.Dot(d0, z.Fwd)) > Math.Abs(double3.Dot(d0, z.Right)) * 1.5 ? (double3.Dot(d0, z.Fwd) >= 0 ? z.Fwd : -z.Fwd) : (double3.Dot(d0, z.Right) >= 0 ? z.Right : -z.Right);
                        if (Warehouse.IsStore(z) || z.Bp.Id == "fridge") side = -z.Fwd;                                   // the lift's deck: from the shaft's front edge
                        j.Target = slot + side * (side == z.Fwd || side == -z.Fwd ? 1.25 : 0.85);
                    }
                    if (j.T < 0.01)
                    {
                        if (!Arrive(j, j.Target, "CARRYING " + BaseCatalog.Of(j.StoreItem).Name.ToUpperInvariant() + " TO " + z.Name.ToUpperInvariant())) break;
                        b.FaceCcf = z.ToCcf(ds.At);
                        j.T = 0.02;
                    }
                    // setting it down on the stack
                    b.WorkKind = Work.Place;
                    j.T += dt;
                    if (j.T < 1.4) break;
                    b.WorkKind = Work.None;
                    b.FaceCcf = null;
                    b.Carry = Item.None;
                    ds.Incoming = Math.Max(0, ds.Incoming - j.N);
                    ds.Item = j.StoreItem;
                    ds.Count += j.N;
                    b.Task = "IDLE";
                    Jobs.Remove(j);
                    Log.Info($"Base: Optimus {b.Name} put {(j.N > 1 ? j.N + " x " : "")}{BaseCatalog.Of(j.StoreItem).Name} in {z.Name}");
                    break;
                }
                Site s = j.Site!;
                if (j.Haul && j.Way.Count == 0 && !j.Going && j.T < 0.01) j.Way = Route(s, Optimus.CcfOf(k), s.ToCcf(DropLocal(j.E!)));
                if (j.Haul && j.Way.Count == 0 && j.T >= 0.01)
                {
                    // laying it down
                    b.WorkKind = Work.Place;
                    j.T += dt;
                    if (j.T < 1.4) break;
                    b.WorkKind = Work.None;
                    b.Carry = Item.None;
                    Element del = s.Elements[j.Stage][j.Index];
                    del.Delivered = true;
                    del.HauledBy = null;
                    b.Task = "IDLE";
                    b.LastSite = s.Id;
                    Jobs.Remove(j);
                    Log.Info($"Base: Optimus {b.Name} laid the {BaseCatalog.Of(j.E!.Needs).Name} ready for the {j.E.Name}");
                    break;
                }
                if (j.Way.Count == 0 && !j.Going) j.Way = Route(s, Optimus.CcfOf(k), s.ToCcf(j.E!.Spot));
                if (j.Way.Count == 0) { j.Step = 3; j.T = 0; break; }
                if (!Arrive(j, j.Way[0], j.Haul ? "BRINGING " + BaseCatalog.Of(j.E!.Needs).Name.ToUpperInvariant() : "TO " + j.E!.Name.ToUpperInvariant())) break;
                j.Way.RemoveAt(0);
                if (j.Way.Count > 0) { j.Going = false; break; }
                if (j.Haul) { j.T = 0.02; j.Going = false; break; }                  // there: lay it down (above)
                j.Step = 3;
                j.T = 0;
                j.Going = false;
                break;
            }
            case 3:     // the work
            {
                Site s = j.Site!;
                ElementDef e = j.E!;
                b.Task = $"{(s.Demolish ? "WORK: TAKING APART" : "WORK:")} {e.Name.ToUpperInvariant()}";
                b.WorkKind = e.Work;
                b.WorkHigh = e.High;
                if (e.To is double3 to)
                {
                    // a compaction lane: it walks it slowly behind the compactor
                    b.WalkScale = 0.4;
                    b.FaceCcf = null;
                    if (!j.Going) { Optimus.GoTo(b, s.ToCcf(to), b.Task); j.Going = true; break; }
                    if (b.Goal != null) break;
                    b.WalkScale = 1;
                }
                else
                {
                    b.FaceCcf = s.ToCcf(e.At + new double3(0, 0, 0));
                    j.T += dt;
                    if (j.T < Math.Max(2, e.Seconds * (s.Demolish ? 0.6 : 1)) * Research.M(Stat.BuildTime)) break;
                }
                // done
                b.WorkKind = Work.None;
                b.WorkHigh = false;
                b.FaceCcf = null;
                b.Carry = Item.None;
                b.Task = "IDLE";
                b.LastSite = s.Id;
                Jobs.Remove(j);
                s.Elements[j.Stage][j.Index].Delivered = false;
                if (s.Demolish) Dismantle.Off(s, j.Stage, j.Index); else Finish(s, j.Stage, j.Index);
                break;
            }
        }
    }

    /// <summary>At the rack in its crate (Optimus): the tool in hand goes back on the rack, the wanted one comes off it.</summary>
    public static void SwapTool(Optimus.Bot b, Vehicle crate, Tool want)
    {
        int[] r = RackOf(crate);
        Job? j = Of(b);
        if (want == Tool.PalletJack)
        {
            // the pallet jacks stand folded by the crate's doors
            if (b.HasJack) { r[(int)Tool.PalletJack]++; b.HasJack = false; Log.Info($"Base: Optimus {b.Name} put the pallet jack back"); if (j != null && j.Step == 10) Jobs.Remove(j); return; }
            if (r[(int)Tool.PalletJack] <= 0 && !DebugFree) { Log.Info($"Base: Optimus {b.Name}: no pallet jack left"); return; }
            r[(int)Tool.PalletJack] = Math.Max(0, r[(int)Tool.PalletJack] - 1);
            b.HasJack = true;
            Log.Info($"Base: Optimus {b.Name} took a pallet jack (folded; it unfolds it outside)");
            if (j != null) { j.Step = 1; j.Going = false; j.T = 0; }
            return;
        }
        if (want != Tool.None && r[(int)want] <= 0 && !DebugFree) { Log.Info($"Base: Optimus {b.Name}: no {BaseCatalog.Of(want).Name} left on the rack"); return; }
        if (b.Tool != Tool.None) r[(int)b.Tool]++;
        if (want != Tool.None) r[(int)want] = Math.Max(0, r[(int)want] - 1);
        b.Tool = want;
        Log.Info($"Base: Optimus {b.Name} took {(want == Tool.None ? "nothing (put its tool back)" : BaseCatalog.Of(want).Name)} from the rack");
        if (j != null && (j.Step == 9 || j.Step == 8)) Jobs.Remove(j);
        else if (j != null) { j.Step = j.HeavyPart && !b.HasJack ? 5 : 1; j.Going = false; j.T = 0; }
    }

    /// <summary>Walking to a point: true once there (within 1.6 m, KSA's walk stops short when the spot is taken).</summary>
    private static bool Arrive(Job j, double3 at, string task)
    {
        Optimus.Bot b = j.Bot;
        double3 here = Optimus.CcfOf(b.Body!);
        double3 d = at - here;
        double3 up = double3.Normalize(here);
        d -= up * double3.Dot(d, up);
        if (!j.Going)
        {
            j.T = 0;
            if (d.Length() < 0.6) { j.Going = true; return true; }
            Optimus.GoTo(b, at, task);
            j.Going = true;
            return false;
        }
        if (b.Goal != null) return false;
        if (d.Length() < 1.6) return true;
        // stopped short: blocked, or given up
        if (++j.Tries > 4) { Release(b, "could not get there"); return false; }
        j.Going = false;
        return false;
    }

    /// <summary>The way in: through the airlock when the vault is closed and the spot is inside (and back out).</summary>
    private static List<double3> Route(Site s, double3 from, double3 to)
    {
        var way = new List<double3>();
        if (s.Closed)
        {
            double3 lf = s.ToLocal(from), lt = s.ToLocal(to);
            bool fin = Inside(lf), tin = Inside(lt);
            double outY = BaseCatalog.AlY + BaseCatalog.AlL / 2 + 1.0, inY = BaseCatalog.HalfLen - 0.9;
            if (!fin && tin) { way.Add(s.ToCcf(new double3(0, outY, 0))); way.Add(s.ToCcf(new double3(0, BaseCatalog.AlY, 0.05))); way.Add(s.ToCcf(new double3(0, inY, 0.05))); }
            if (fin && !tin) { way.Add(s.ToCcf(new double3(0, inY, 0.05))); way.Add(s.ToCcf(new double3(0, BaseCatalog.AlY, 0.05))); way.Add(s.ToCcf(new double3(0, outY, 0))); }
        }
        way.Add(to);
        return way;
    }

    private static bool Inside(double3 l) => Math.Abs(l.X) < BaseCatalog.RIn && l.Y > -BaseCatalog.HalfLen && l.Y < BaseCatalog.AlY + BaseCatalog.AlL / 2;

    /// <summary>The robot lets its job go: the element free again, the part back in its slot (or the reservation off).</summary>
    public static void Release(Optimus.Bot b, string why)
    {
        Job? j = Of(b);
        if (j == null) return;
        // on its way to the rack still outside: the trip is called off with the job (inside the crate it finishes and comes back out)
        if (b.ToolWant != null && b.At == Optimus.Where.Out) { b.ToolWant = null; b.Returning = false; b.Goal = null; }
        Jobs.Remove(j);
        if (j.W != null)
        {
            if (j.DropStation >= 0) j.W.Incoming[j.DropStation].Remove(j.StoreItem);
            if (j.PickStation >= 0) j.W.Reserved[j.PickStation] = Math.Max(0, j.W.Reserved[j.PickStation] - 1);
            if (j.Act != null && j.Act.By == b) { j.Act.By = null; j.Act.T = 0; }
            if (b.Carry != Item.None && j.FromStation >= 0) { j.W.Held[j.FromStation].Add(b.Carry); j.W.HeldAt[j.FromStation].Add(KsaBridge.Now - Works.CoolS); b.Carry = Item.None; }
        }
        int jn = j.Store ? Math.Max(1, j.N) : 1;
        if (j.DropSlot is Slot ds)
        {
            ds.Incoming = Math.Max(0, ds.Incoming - jn);
            if (ds.Count == 0 && ds.Incoming == 0) ds.Item = Item.None;
        }
        if (j.PickSlot != null) j.PickSlot.Reserved = Math.Max(0, j.PickSlot.Reserved - jn);
        else if (b.Carry != Item.None && j.PickZone != null)
        {
            Slot? back = j.PickZone.Slots.FirstOrDefault(x => x.Item == b.Carry) ?? j.PickZone.Slots.FirstOrDefault(x => x.Item == Item.None);
            if (back != null) { back.Item = b.Carry; back.Count += jn; }
        }
        b.Carry = Item.None;
        BasePower.SpareM += j.RestLeft;
        if (j.Cab != null && j.Cab.By == b) j.Cab.By = null;
        if (j.Cab != null && j.PickSlot != null) j.PickSlot.Reserved = Math.Max(0, j.PickSlot.Reserved - 1);
        if (j.Site != null && j.Stage < j.Site.Elements.Count && j.Index < j.Site.Elements[j.Stage].Length)
        {
            Element el = j.Site.Elements[j.Stage][j.Index];
            if (el.By == b) el.By = null;
            if (el.HauledBy == b) el.HauledBy = null;
        }
        b.WorkKind = Work.None;
        b.WorkHigh = false;
        b.FaceCcf = null;
        b.WalkScale = 1;
        if (b.Task.StartsWith("WORK") || b.Task.StartsWith("TO ") || b.Task.StartsWith("FETCH")) { b.Task = "IDLE"; b.Goal = null; }
        Log.Info($"Base: Optimus {b.Name} let go of {j.What}: {why}");
    }

    /// <summary>RTS: these robots work only on this site until it is done.</summary>
    public static int AssignTo(Site s, IEnumerable<Optimus.Bot> bots)
    {
        int n = 0;
        foreach (Optimus.Bot b in bots)
        {
            if (Of(b) is Job j && j.Site != s) Release(b, "sent to " + s.Name);
            b.AssignedSite = s.Id;
            b.Hold = false;
            if (b.Task.StartsWith("WALKING") || b.Task.StartsWith("WAITING") || b.Task.StartsWith("TO ITS POST") || b.Task.StartsWith("ON DUTY")) { b.Goal = null; b.Task = "IDLE"; b.FaceCcf = null; }
            n++;
        }
        return n;
    }

    /// <summary>RTS STOP WORK: they drop what they do and stand by (on hold) until AUTO WORK.</summary>
    public static int Stop(IEnumerable<Optimus.Bot> bots)
    {
        int n = 0;
        foreach (Optimus.Bot b in bots)
        {
            Release(b, "stop work");
            b.Hold = true;
            b.AssignedSite = 0;
            if (b.Task.StartsWith("WAITING") || b.Task.StartsWith("WALKING")) { b.Goal = null; b.Task = "IDLE"; }
            n++;
        }
        return n;
    }

    /// <summary>RTS AUTO WORK: back to the base's AI (any site).</summary>
    public static int Auto(IEnumerable<Optimus.Bot> bots)
    {
        int n = 0;
        foreach (Optimus.Bot b in bots) { b.Hold = false; b.AssignedSite = 0; n++; }
        return n;
    }

    public static void ReleaseSite(Site s)
    {
        foreach (Job j in Jobs.Where(x => x.Site == s).ToList()) Release(j.Bot, "site changed");
    }
}
