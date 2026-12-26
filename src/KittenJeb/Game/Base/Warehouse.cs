using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>Where the colony store's headhouse has its parts (tools/hls/blender/store_props.py): X right, Y forward (the door on -Y), Z up, origin
/// on the floor at the shed's middle.</summary>
internal static class WarehouseLayout
{
    public const double HouseHx = 3.3, HouseHy = 3.0, Eave = 4.0, DoorHx = 2.5, DoorH = 3.4, SheaveZ = 8.6, DeckZ = 0.11, SpreaderTop = 3.32;
    public const double ShaftY0 = -2.35, ShaftY1 = 2.35, ShaftHx = 2.3;
    public static readonly double2 PadC = new(0, -1.0), PadH = new(4.6, 5.2);
    /// <summary>The deck's front row, where the Optimus set the loads down and take them (they stand at the shaft's edge, 1.25 m in front).</summary>
    public static readonly double3[] SlotAt = { new(-1.35, -1.35, 0), new(0, -1.35, 0), new(1.35, -1.35, 0) };
}

/// <summary>
/// The colony store's shaft head (user 11-19: "un ascensor grande para bajar y subir materiales ... rápido y solo una animación sin tener que
/// simular por debajo todos los materiales"): the store under the ground is a count (BaseWorld.Store); this is its door to the colony.
/// - The Optimus carry the products to its deck's front row (FindRoom offers it while the lift is up) and take from there what the colony asked
///   for (FindItem: nothing stacked in the stockpiles, some in the store -> a request).
/// - The cycle: a loaded deck (its three places full, or nothing more coming for 12 s) or a request waiting: the roller door rolls down (2.5 s),
///   the deck goes down with its load - into the store - and comes back (8 s, the sheave turning on the headframe) with what was asked for, the
///   door rolls up. Loads brought up are not sent down again until taken (or 3 min, if nobody comes for them).
/// - Any warp: the cycle runs in game time; at high warp a frame does a whole cycle.
/// </summary>
internal static class Warehouse
{
    public enum Phase { Up, Closing, Away, Opening }

    /// <summary>What the idle Optimus carry down from the stockpiles (12-23, BaseJobsStore): nothing, all but a stack of each, all.</summary>
    public enum Stow { Off, KeepStack, All }
    public static Stow Mode;

    public sealed class Lift
    {
        public Phase Phase;
        public double T, Door, Sheave, LastChange, UpAt;
        public int LastVersion = -1;
        public readonly List<Item> Requests = new();
        public string Status = "";
    }

    public const double DoorS = 2.5, AwayS = 8.0, IdleS = 12, KeepUpS = 180, KeepUpBusyS = 45;
    private static double _frameS;
    private static readonly Dictionary<int, Lift> Lifts = new();

    public static bool IsStore(Site s) => s.Bp.Id == "warehouse";
    public static Lift Of(Site s) => Lifts.TryGetValue(s.Id, out Lift? l) ? l : Lifts[s.Id] = new Lift();
    public static IEnumerable<Site> Ready() => Sites.Where(s => IsStore(s) && s.Complete);
    public static bool Any() => Sites.Any(s => IsStore(s) && s.Complete);
    public static bool Open(Site s) => s.Complete && Of(s).Phase == Phase.Up;

    public static void MakeSlots(Site s)
    {
        s.Slots.Clear();
        foreach (double3 a in WarehouseLayout.SlotAt) s.Slots.Add(new Slot { At = a });
    }

    /// <summary>The colony asks for an item from the store: the nearest lift brings a place's worth up on its next cycle.</summary>
    public static bool Request(Item item, double3 near)
    {
        Site? best = Ready().OrderBy(s => (s.Origin - near).Length()).FirstOrDefault();
        if (best == null) return false;
        Lift l = Of(best);
        if (!l.Requests.Contains(item) && !best.Slots.Any(x => x.Lifted && x.Item == item && x.Count > 0)) l.Requests.Add(item);
        return true;
    }

    public static void Forget() { Lifts.Clear(); Mode = Stow.Off; }

    /// <summary>Every frame (game seconds).</summary>
    public static void Update(double dt)
    {
        if (dt <= 0) return;
        double now = KsaBridge.Now;
        _frameS = dt;
        foreach (Site s in Sites)
        {
            if (!IsStore(s) || !s.Complete) continue;
            if (s.Slots.Count == 0) MakeSlots(s);
            Lift l = Of(s);
            int ver = s.Slots.Sum(x => x.Count * 7 + x.Incoming * 3 + x.Reserved);
            if (ver != l.LastVersion) { l.LastVersion = ver; l.LastChange = now; }
            double left = dt;
            for (int guard = 0; guard < 64 && left > 0; guard++) left = Step(s, l, left, now);
        }
    }

    /// <summary>One phase of the cycle as far as dt goes: the time left over.</summary>
    private static double Step(Site s, Lift l, double dt, double now)
    {
        switch (l.Phase)
        {
            case Phase.Up:
            {
                l.Door = 0;
                // left over on the deck and nobody coming for it: back down, sooner when the lift is wanted for something else
                double keepUp = l.Requests.Count > 0 || Mode != Stow.Off ? Math.Max(KeepUpBusyS, 4 * _frameS) : KeepUpS;
                foreach (Slot x in s.Slots)
                {
                    if (x.Count <= 0 && x.Incoming == 0 && x.Reserved == 0) { x.Lifted = false; if (x.Count <= 0) x.Item = Item.None; }
                    if (x.Lifted && now - Math.Max(l.UpAt, l.LastChange) > keepUp && x.Reserved == 0) x.Lifted = false;        // nobody came for it: it goes back down
                }
                bool busy = s.Slots.Any(x => x.Incoming > 0 || x.Reserved > 0);
                bool waiting = s.Slots.Any(x => x.Lifted && x.Count > 0);
                int loaded = s.Slots.Count(x => x.Count > 0 && !x.Lifted);
                bool full = s.Slots.All(x => x.Count > 0 && !x.Lifted && x.Count >= BaseCatalog.Of(x.Item).PerSlot);
                bool go = !busy && !waiting && (loaded > 0 && (full || now - l.LastChange > IdleS) || l.Requests.Count > 0);
                l.Status = waiting ? "UP: waiting for the Optimus to take what came up" : busy ? "UP: being loaded" : loaded > 0 ? $"UP: {loaded} place(s) loaded, going down soon" : "UP: ready";
                if (!go) return 0;
                l.Phase = Phase.Closing; l.T = 0;
                return dt;
            }
            case Phase.Closing:
            {
                double take = Math.Min(dt, (1 - l.Door) * DoorS);
                l.Door += take / DoorS;
                l.Status = "door closing";
                if (l.Door < 0.999) return 0;
                l.Door = 1;
                // the deck goes down: its load into the store
                int n = 0;
                foreach (Slot x in s.Slots)
                    if (x.Count > 0 && x.Reserved == 0 && x.Incoming == 0) { ToStore(x.Item, x.Count); n += x.Count; x.Count = 0; x.Item = Item.None; x.Lifted = false; }
                if (n > 0) Log.Info($"Base: {s.Name}: the lift took {n} item(s) down into the colony store");
                l.Phase = Phase.Away; l.T = 0;
                return dt - take;
            }
            case Phase.Away:
            {
                double take = Math.Min(dt, AwayS - l.T);
                l.T += take;
                l.Sheave += take * 2.2 * (l.T < AwayS / 2 ? 1 : -1);          // ~2 m/s of rope on a 0.9 m wheel
                l.Status = l.T < AwayS / 2 ? "going down" : "coming up";
                if (l.T < AwayS - 1e-6) return 0;
                // back up with what was asked for, a place each
                foreach (Slot x in s.Slots)
                {
                    if (l.Requests.Count == 0) break;
                    if (x.Count > 0 || x.Incoming > 0) continue;
                    Item it = l.Requests[0];
                    l.Requests.RemoveAt(0);
                    int k = Math.Min(Stored(it), BaseCatalog.Of(it).PerSlot);
                    if (k <= 0) continue;
                    Store[it] -= k;
                    x.Item = it; x.Count = k; x.Lifted = true;
                    Log.Info($"Base: {s.Name}: the lift brought up {k} {BaseCatalog.Of(it).Name}");
                }
                l.Requests.RemoveAll(it => Stored(it) <= 0);
                l.UpAt = now;
                l.Phase = Phase.Opening;
                return dt - take;
            }
            case Phase.Opening:
            {
                double take = Math.Min(dt, l.Door * DoorS);
                l.Door -= take / DoorS;
                l.Status = "door opening";
                if (l.Door > 0.001) return 0;
                l.Door = 0;
                l.Phase = Phase.Up;
                l.LastChange = now;
                return dt - take;
            }
        }
        return 0;
    }

    /// <summary>The deck's height over the floor (drawn only while the door is not shut).</summary>
    public static double DeckZ(Lift l) => WarehouseLayout.DeckZ;
}
