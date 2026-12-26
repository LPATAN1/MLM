using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// Taking a building down (user 12-24: "que cuando se le dé a destruir vayan los Optimus y lo desmonten y saquen todas las piezas para poder reutilizar"):
/// the building work backwards. Its cables are wound up, its pieces come off in the reverse order of the building, each part is laid in a yard beside it and
/// carried to the stockpiles from there (the colony store when none has room). While it lasts the site is an unfinished one: every machine stops by itself.
/// </summary>
internal static class Dismantle
{
    private const int YardN = 12;

    /// <summary>Nothing to carry away and nothing to undo by hand: surveying, stakes, the compacted ground, a pressure test.</summary>
    private static bool Trivial(StageDef st, ElementDef e) => st.Ground || e.Temporary || e.Needs == Item.None && e.Work is Work.None or Work.Survey or Work.Stake or Work.Compact or Work.Test;

    /// <summary>Why a building cannot be taken down now ("": it can).</summary>
    public static string Blocked(Site s)
    {
        if (s.Bp.LandingPad && BasePads.Incoming(s)) return "a ship is coming down on it";
        if (Nuclear.Of(s) is Reactor { InCore: true }) return "its reactor has salt in the core: shut it down and drain it first";
        return "";
    }

    /// <summary>Taken down by the robots from now on. With no robots in the colony (or the instant building of the debug menu): at once, its parts to the store.</summary>
    public static string Begin(Site s)
    {
        if (s.Demolish) return $"{s.Name} is being taken apart already";
        string why = Blocked(s);
        if (why.Length > 0) return why;
        LetGo(s);
        Contents(s);
        s.Demolish = true;
        s.Paused = false;
        Log.Info($"Base: {s.Name}: to be taken apart");
        if (s.Kind == "zone" || DebugInstant || !Optimus.AllBots().Any()) { Now(s); return $"{s.Name} removed, everything it had is in the colony store"; }
        if (s.Slots.Count == 0) MiningWorld.MakeSlotsFor(s);              // its own racks first: the yard comes after them (also when saved)
        AddYard(s);
        Settle(s);
        if (!Sites.Contains(s)) return $"{s.Name} removed";
        return $"{s.Name}: the Optimus take it apart, its parts go back to the stockpiles";
    }

    /// <summary>Kept after all: the robots build back what they had taken off.</summary>
    public static string Cancel(Site s)
    {
        if (!s.Demolish) return "";
        LetGo(s);
        s.Demolish = false;
        // the yard to the store; what a robot letting go had put back on the machine's own rack too (not every rack is emptied by the robots)
        foreach (Slot sl in s.Slots.ToList())
        {
            if (sl.Item != Item.None && (sl.Yard || sl.Item != Item.FuelCanister)) { ToStore(sl.Item, sl.Count); sl.Item = Item.None; sl.Count = sl.Reserved = sl.Incoming = 0; }
            if (sl.Yard) s.Slots.Remove(sl);
        }
        while (!s.Complete && s.Elements[s.Stage].All(e => e.Done)) NextStage(s);
        Log.Info($"Base: {s.Name}: kept, built back");
        return $"{s.Name} stays: the Optimus build back what they had taken off";
    }

    /// <summary>All of it at once, the parts to the colony store.</summary>
    public static void Now(Site s)
    {
        LetGo(s);
        if (!s.Demolish) Contents(s);
        for (int si = 0; si < s.Bp.Stages.Count; si++)
            for (int i = 0; i < s.Elements[si].Length; i++)
            {
                Element el = s.Elements[si][i];
                if (el.Done || el.Delivered) ToStore1(s.Bp.Stages[si].Elements[i].Needs);
                el.Done = el.Delivered = false;
            }
        foreach (Slot sl in s.Slots) { if (sl.Item != Item.None) ToStore(sl.Item, sl.Count); sl.Item = Item.None; sl.Count = 0; }
        foreach (BasePower.Cable c in BasePower.Cables.Where(c => c.A == s.Id || c.B == s.Id).ToList()) { BasePower.SpareM += c.Laid; BasePower.Cables.Remove(c); }
        Gone(s);
    }

    private static void ToStore1(Item it) { if (it != Item.None) ToStore(it, 1); }

    private static void Gone(Site s)
    {
        Remove(s);
        BaseDraw.ForgetGround();
        BasePower.Replan();
        Log.Info($"Base: {s.Name}: taken apart, gone");
    }

    /// <summary>Every robot on it, bringing to it, taking from it or laying its cables lets go.</summary>
    private static void LetGo(Site s)
    {
        foreach (BaseJobs.Job j in BaseJobs.Jobs.Where(x => x.Site == s || x.PickZone == s || x.DropZone == s || x.Cab != null && (x.Cab.A == s.Id || x.Cab.B == s.Id)).ToList())
            BaseJobs.Release(j.Bot, "site taken down");
    }

    /// <summary>What it holds, to the colony store: a stockpile's stacks, a container's parts, what lies in a machine's stations and on its plate.</summary>
    private static void Contents(Site s)
    {
        int n = 0;
        void Out(Item it, int k) { if (it == Item.None || k <= 0) return; ToStore(it, k); n += k; }
        if (s.Kind == "zone" || Warehouse.IsStore(s))
            foreach (Slot sl in s.Slots) { Out(sl.Item, sl.Count); sl.Item = Item.None; sl.Count = sl.Reserved = sl.Incoming = 0; }
        if (s.Kit != null) { foreach (var (it, k) in s.Kit) Out(it, k); s.Kit.Clear(); }
        if (MiningWorld.WorksOf(s) is Works w)
        {
            for (int k = 0; k < w.St.Length; k++)
            {
                foreach (Item it in w.Held[k]) Out(it, 1);
                w.Held[k].Clear(); w.HeldAt[k].Clear(); w.Incoming[k].Clear(); w.Reserved[k] = 0;
            }
            // a part half printed: what went into it
            if (w is Printer { Phase: 2, Current: Recipe r } p) { foreach (var (it, k) in r.In) Out(it, k); p.Order = Item.None; p.Phase = 0; p.PrintT = 0; }
            w.Acts.Clear();
            w.Crew.Clear();
            Crews.Forget();
        }
        if (Fridges.Of(s) is Fridge fr) { Out(Item.FoodCrate, (int)(fr.Meals / Farm.CrateMeals)); fr.Meals = 0; }
        if (n > 0) Log.Info($"Base: {s.Name}: {n} item(s) it held are in the colony store");
    }

    // ------------------------------------------------------------------ the yard: where the parts lie till they are carried away
    private static bool HasYard(Site s) => s.Slots.Any(x => x.Yard);

    public static void AddYard(Site s)
    {
        if (HasYard(s)) return;
        double2 c = s.Bp.PadCentre, h = s.Bp.PadHalf;
        double y = c.Y - h.Y - (s.Bp.HasPad ? BaseJobs.BermOf(s) : 0) - 2.2;
        for (int i = 0; i < YardN; i++) s.Slots.Add(new Slot { Yard = true, At = new double3(c.X + (i % 6 - 2.5) * 1.3, y - i / 6 * 2.1, 0) });
    }

    /// <summary>A part taken off: beside the building, or straight to the store when the yard is full.</summary>
    private static void Lay(Site s, Item it)
    {
        if (it == Item.None) return;
        if (DebugFree) { ToStore(it, 1); return; }                    // (nobody carries anything then)
        int per = BaseCatalog.Of(it).PerSlot;
        Slot? sl = s.Slots.FirstOrDefault(x => x.Yard && x.Item == it && x.Count < per) ?? s.Slots.FirstOrDefault(x => x.Yard && x.Item == Item.None && x.Reserved == 0);
        if (sl == null) { ToStore(it, 1); return; }
        sl.Item = it;
        sl.Count++;
    }

    // ------------------------------------------------------------------ progress
    /// <summary>The next pieces to come off: the last put on first. The junction stays till its cables are wound up.</summary>
    public static IEnumerable<int> Open(Site s)
    {
        if (s.Paused || s.Complete) yield break;
        StageDef st = s.Current!;
        Element[] els = s.Elements[s.Stage];
        int top = int.MinValue;
        for (int i = 0; i < els.Length; i++) if (els[i].Done) top = Math.Max(top, st.Elements[i].Order);
        for (int i = 0; i < els.Length; i++)
            if (els[i].Done && els[i].By == null && st.Elements[i].Order == top && !(st.Elements[i].Model == BaseGeo.Junction && Cabled(s))) yield return i;
    }

    public static bool Cabled(Site s) => BasePower.Cables.Any(c => (c.A == s.Id || c.B == s.Id) && c.Laid > 0.05);

    /// <summary>A piece is off.</summary>
    public static void Off(Site s, int stage, int idx)
    {
        Element el = s.Elements[stage][idx];
        el.By = null;
        if (stage != s.Stage || !el.Done) return;
        el.Done = false;
        Lay(s, s.Bp.Stages[stage].Elements[idx].Needs);
        Settle(s);
    }

    /// <summary>On to the stage before once nothing of this one is left; the site itself goes with its last piece and its last part carried away.</summary>
    public static void Settle(Site s)
    {
        if (!s.Demolish) return;
        bool moved = false;
        if (s.Complete) { s.Stage = s.Bp.Stages.Count - 1; moved = true; }
        while (true)
        {
            StageDef st = s.Bp.Stages[s.Stage];
            Element[] els = s.Elements[s.Stage];
            for (int i = 0; i < els.Length; i++)
            {
                if (els[i].Delivered) { els[i].Delivered = false; Lay(s, st.Elements[i].Needs); }
                if (els[i].Done && Trivial(st, st.Elements[i])) { els[i].Done = false; Lay(s, st.Elements[i].Needs); }
            }
            if (els.Any(e => e.Done) || s.Stage == 0) break;
            Log.Info($"Base: {s.Name}: stage '{st.Name}' taken apart");
            s.Stage--;
            moved = true;
        }
        if (moved) BaseWorld.Touch();
        if (s.Stage == 0 && s.Elements[0].All(e => !e.Done) && s.Slots.All(x => x.Count <= 0) && !Cabled(s) && !BaseJobs.Jobs.Any(j => j.Site == s || j.PickZone == s)) Gone(s);
    }

    private static double _at;

    /// <summary>Once a second: the sites whose last part has been carried away.</summary>
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _at < 1) return;
        _at = wall;
        foreach (Site s in Sites.Where(x => x.Demolish).ToList()) if (DebugInstant) Now(s); else Settle(s);
    }
}
