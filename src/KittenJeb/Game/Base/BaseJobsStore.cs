using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>The stockpiles carried down into the colony store (user 12-23: "una opción que sea llevar materiales de las stockpiles al almacenaje
/// subterráneo, y cuando se necesitan que sepan ir al ascensor y coger lo que necesiten"). The way back was there already (FindItem -> Warehouse.Request).
/// - Last of all the work: only hands with nothing else to do.
/// - What the open sites, the planned cables and the machines are waiting for stays up: it is never carried down just to be asked for again.
/// - By hand 30 kg a trip; for a big heap a couple of robots fetch a pallet jack (250 kg).</summary>
internal static partial class BaseJobs
{
    private const int StowMax = 6, StowPerPlace = 2, StowJacks = 2;
    /// <summary>There is something to carry down: a robot with a pallet jack keeps it while the lift is away.</summary>
    private static bool _stowMore;
    public static int Stowing => Jobs.Count(j => j.Stow);

    /// <summary>How many of an item stay in the stockpiles.</summary>
    private static Dictionary<Item, int> KeptUp()
    {
        var keep = new Dictionary<Item, int>();
        void Add(Item it, int n) { if (it != Item.None && n > 0) keep[it] = keep.GetValueOrDefault(it) + n; }
        foreach (Site s in Sites)
        {
            if (!s.Building || s.Paused || s.Kind is "zone" or "pipe") continue;
            for (int si = s.Stage; si < s.Bp.Stages.Count; si++)
                for (int i = 0; i < s.Bp.Stages[si].Elements.Count; i++)
                    if (!s.Elements[si][i].Done && !s.Elements[si][i].Delivered) Add(s.Bp.Stages[si].Elements[i].Needs, 1);
        }
        foreach (Site s in Sites)
            if (s.Building && !s.Paused && s.Kind == "pipe")
                for (int si = s.Stage; si < s.Bp.Stages.Count; si++) foreach (ElementDef e in s.Bp.Stages[si].Elements) Add(e.Needs, 1);
        double cable = BasePower.Cables.Where(c => !c.Done && !BasePower.TakeUp(c)).Sum(c => Math.Max(0, c.Length - c.Laid));
        Add(Item.Cable, (int)Math.Ceiling(cable / BasePower.ReelM));
        foreach (var (_, w) in Crews.All())
        {
            for (int k = 0; k < w.St.Length; k++)
                if (w.St[k].Kind == StationKind.In && w.SourceOf(k) < 0 && w.WantAt(k) is var it && it != Item.None) Add(it, BaseCatalog.Of(it).PerSlot);
            if (w is Printer p) foreach (Item q in p.Queue.Take(8)) if (Printer.RecipeOf(q) is Recipe r) foreach (var (it, n) in r.In) Add(it, n);
        }
        return keep;
    }

    /// <summary>What can go down, item by item: free in the stockpiles, over what stays up.</summary>
    private static List<(Item it, int n)> Surplus()
    {
        var keep = KeptUp();
        var l = new List<(Item, int)>();
        foreach (Item it in StackedItems())
        {
            if (it == Item.Hauler) continue;                                    // put on its wheels from its stockpile place (Drills)
            int free = Stacks(it).Where(x => !Warehouse.IsStore(x.z)).Sum(x => Math.Max(0, x.sl.Count - x.sl.Reserved));
            int n = free - keep.GetValueOrDefault(it) - (Warehouse.Mode == Warehouse.Stow.KeepStack ? BaseCatalog.Of(it).PerSlot : 0);
            if (n > 0) l.Add((it, n));
        }
        return l.OrderByDescending(x => x.Item2 / (double)BaseCatalog.Of(x.Item1).PerSlot).ToList();
    }

    private static void Stowers(List<Optimus.Bot> free)
    {
        _stowMore = false;
        if (DebugFree || free.Count == 0 || Warehouse.Mode == Warehouse.Stow.Off || !Warehouse.Any()) return;
        var up = Surplus();
        if (up.Count == 0) return;
        _stowMore = true;
        int busy = Stowing;
        foreach (Site w in Warehouse.Ready())
        {
            // asked to bring something up: it goes first, nothing more is put on the deck
            if (!Warehouse.Open(w) || Warehouse.Of(w).Requests.Count > 0) continue;
            // the places already begun first
            foreach (Slot drop in w.Slots.OrderByDescending(x => x.Item != Item.None).ToList())
                while (free.Count > 0 && busy < StowMax && !drop.Lifted && Jobs.Count(j => j.DropSlot == drop) < StowPerPlace)
                {
                    int k = drop.Item != Item.None ? up.FindIndex(x => x.it == drop.Item) : up.FindIndex(x => !w.Slots.Any(o => o != drop && o.Item == x.it && o.Count + o.Incoming < BaseCatalog.Of(x.it).PerSlot));
                    if (k < 0) break;
                    Item item = up[k].it;
                    ItemDef d = BaseCatalog.Of(item);
                    int room = d.PerSlot - drop.Count - drop.Incoming;
                    if (room <= 0) break;
                    double3 at = w.ToCcf(drop.At);
                    var from = Stacks(item).Where(x => !Warehouse.IsStore(x.z) && x.z.Body == w.Body && x.sl.Count - x.sl.Reserved > 0)
                                           .OrderBy(x => (x.z.ToCcf(x.sl.At) - at).Length() + x.sl.Reserved * 2.5).FirstOrDefault();
                    if (from.z == null) { up.RemoveAt(k); if (drop.Item != Item.None) break; continue; }
                    double3 src = from.z.ToCcf(from.sl.At);
                    int most = Math.Min(Math.Min(room, up[k].n), from.sl.Count - from.sl.Reserved);
                    int byHand = Math.Max(1, (int)(HandKg / Math.Max(1, d.MassKg))), byJack = Math.Max(1, (int)(JackKg / Math.Max(1, d.MassKg)));
                    bool heavy = BaseCatalog.Heavy(item);
                    int jacks = Optimus.AllBots().Count(b => b.HasJack) + Jobs.Count(j => j.Step == 5 && !j.Bot.HasJack);
                    bool fetch = !heavy && Math.Min(most, byJack) >= 3 * byHand && jacks < StowJacks;
                    Optimus.Bot? best = null;
                    double bd = double.MaxValue;
                    foreach (Optimus.Bot b in free)
                    {
                        if (b.AssignedSite != 0) continue;
                        if (heavy && !JackAvailable(b)) continue;
                        if (Keeping.Contains(b)) continue;
                        double dist = (Optimus.CcfOf(b.Body!) - src).Length() - (b.HasJack ? 80 : 0);
                        if (dist < bd) { bd = dist; best = b; }
                    }
                    if (best == null) { up.RemoveAt(k); if (drop.Item != Item.None) break; continue; }
                    bool jack = best.HasJack || heavy || fetch && JackAvailable(best);
                    int n = Math.Clamp(jack ? byJack : byHand, 1, Math.Max(1, most));
                    free.Remove(best);
                    var job = new Job { Bot = best, Store = true, Stow = true, StoreItem = item, N = n, Step = jack && !best.HasJack ? 5 : 1, PickZone = from.z, PickSlot = from.sl, DropZone = w, DropSlot = drop };
                    from.sl.Reserved += n;
                    drop.Incoming += n;
                    if (drop.Item == Item.None) drop.Item = item;
                    if (jack && !best.HasJack && Optimus.CrateOf(best) is Vehicle jc) Promised[(jc.Id, Tool.PalletJack)] = Promised.GetValueOrDefault((jc.Id, Tool.PalletJack)) + 1;
                    up[k] = (item, up[k].n - n);
                    if (up[k].n <= 0) up.RemoveAt(k);
                    Jobs.Add(job);
                    busy++;
                    IdleSince.Remove(best);
                    Log.Info($"Base: Optimus {best.Name} -> {n} x {d.Name} down to {w.Name}");
                }
        }
    }

    private const double SkippedLoadS = 150;
    private static double _skipped;

    /// <summary>High warp: the game time the robots could not work (CatchUp), a deck-load every SkippedLoadS of it.</summary>
    public static void StowSkipped(double seconds)
    {
        if (Warehouse.Mode == Warehouse.Stow.Off || DebugFree || !Warehouse.Any() || !Optimus.AllBots().Any(b => b.At == Optimus.Where.Out)) { _skipped = 0; return; }
        _skipped += seconds;
        int places = (int)Math.Min(1e6, Math.Floor(_skipped / SkippedLoadS) * WarehouseLayout.SlotAt.Length);
        if (places <= 0) return;
        _skipped %= SkippedLoadS;
        foreach (var (it, n) in Surplus())
        {
            int per = BaseCatalog.Of(it).PerSlot, left = Math.Min(n, places * per);
            if (left <= 0) break;
            places -= (left + per - 1) / per;
            foreach (var (z, sl) in Stacks(it).ToList())
            {
                if (left <= 0) break;
                if (Warehouse.IsStore(z)) continue;
                int k = Math.Min(left, sl.Count - sl.Reserved);
                if (k <= 0) continue;
                sl.Count -= k; left -= k;
                ToStore(it, k);
                if (sl.Count == 0 && sl.Reserved == 0 && sl.Incoming == 0) sl.Item = Item.None;
            }
        }
    }

    /// <summary>What the robots have in their hands (a save counts it into the store: it was lost).</summary>
    public static IEnumerable<(Item it, int n)> InHand()
    {
        foreach (Job j in Jobs) if (j.Cab == null && j.Bot.Carry != Item.None) yield return (j.Bot.Carry, j.Store ? Math.Max(1, j.N) : 1);
    }
}
