using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>What a kitten does by hand at the drills (user 12-23): the deep core with the lunar drill, its study on the desk of a habitat or the
/// science module, and the bottles - filled at a dispenser, carried, emptied into the splitter, a habitat or an air station, or left in a stockpile.</summary>
internal static partial class SciInteract
{
    private static bool IsBottle(Kind k) => k is Kind.WaterBottle or Kind.O2Bottle or Kind.H2Bottle;
    private static Item ItemOf(Kind k) => k switch { Kind.WaterBottle => Item.WaterBottle, Kind.O2Bottle => Item.O2Bottle, _ => Item.H2Bottle };
    private static Kind KindOf(Item i) => i switch { Item.WaterBottle => Kind.WaterBottle, Item.O2Bottle => Kind.O2Bottle, _ => Kind.H2Bottle };
    private static string Fluid(Item i) => i switch { Item.WaterBottle => "water", Item.O2Bottle => "oxygen", _ => "hydrogen" };

    private static void GiveBottle(KittenEva k, Celestial body, Item it)
    {
        Thing t = SciWorld.Make(KindOf(it), body, SciFrames.Ccf(k), 0);
        t.O2 = Drills.KgOf(it);                                        // what it holds (kg), whatever the fluid
        SciWorld.Take(t, k);
    }

    /// <summary>kg poured out of the held bottle; empty, it is gone (the dispensers have their own).</summary>
    private static void Pour(Thing t, double kg)
    {
        t.O2 -= kg;
        if (t.O2 > 0.05) return;
        SciWorld.Things.Remove(t);
    }

    private static void DrillTargets(KittenEva k, Thing? held, Celestial body, Func<double3, double3> ego, Func<double3, bool> near)
    {
        bool free = held == null;
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (s.Body != body.Id || !s.Complete) continue;
            // the study of a core
            double3? desk = s.Bp.Id == "habitat" ? new double3(-1.95, -0.3, 0.95) : s.Bp.Id == "lab_science" ? new double3(-0.6, 4.4, 1.38) : null;
            if (desk is double3 dk && held is { K: Kind.DeepCore })
            {
                double3 c = s.ToCcf(dk), e = ego(c);
                if (near(e))
                {
                    var acts = new List<Act>();
                    Drills.Spot? sp = Drills.ById(held.Number);
                    acts.Add(new("Study the core", () => SciGames.Start(new SciGames.Assay(held, sp!), k, c), sp is { Studied: false }, "its hole is already known"));
                    Targets.Add(new Target($"desk{s.Id}", e, "Lab bench", $"core {held.Number}: ready to study", acts));
                }
            }
            if (s.Bp.Id == "habitat" && held is { K: Kind.O2Bottle } && s.Hab is BaseWorld.Hab hab)
            {
                double3 e = ego(s.ToCcf(new double3(1.75, 1.6, 0.7)));
                if (near(e))
                    Targets.Add(new Target($"habo2{s.Id}", e, "Habitat oxygen store", $"{hab.O2StoreKg:0} / {BaseFluids.HabO2Cap:0} kg", new()
                    {
                        new("Empty the bottle into it", () => ReachThen(k, new double3(0, 0.45, 0.35), 1.2, () => { double kg = Math.Min(held.O2, BaseFluids.HabO2Cap - hab.O2StoreKg); hab.O2StoreKg += kg; Pour(held, kg); SciWorld.Say($"{kg:0.0} kg of oxygen into the habitat."); }), hab.O2StoreKg < BaseFluids.HabO2Cap - 0.5, "it is full"),
                    }));
            }
            // the dispensers of the drills and the splitters
            Drills.Drill? d = Drills.Of(s);
            Drills.Splitter? p = d == null ? Drills.SplitterOf(s) : null;
            if (d == null && p == null) continue;
            int n = p != null ? 3 : 1;
            for (int i = 0; i < n; i++)
            {
                Drills.Disp q = p != null ? p.Disps[i] : d!.Water;
                double2 at = p != null ? DrillLayout.SpDisp[i] : Drills.IsT2(s) ? DrillLayout.T2Disp : DrillLayout.T1Disp;
                double3 e = ego(s.ToCcf(new double3(at.X, at.Y - 0.25, 0.62)));
                if (!near(e)) continue;
                Item it = q.Bottle;
                double per = Drills.KgOf(it), store = Drills.StoreOf(s, it);
                BaseWorld.Slot? sl = s.Slots.Count > i ? s.Slots[i] : null;
                var acts = new List<Act>();
                int ready = sl != null && sl.Item == it ? sl.Count - sl.Reserved : 0;
                if (ready > 0) acts.Add(new($"Take a full bottle of {Fluid(it)}", () => ReachThen(k, new double3(0.2, 0.45, 0.2), 1.0, () =>
                {
                    if (sl!.Item != it || sl.Count - sl.Reserved <= 0) { SciWorld.Say("A robot took it first."); return; }
                    if (--sl.Count == 0 && sl.Reserved == 0 && sl.Incoming == 0) sl.Item = Item.None;
                    GiveBottle(k, body, it);
                }), free, "your hands are full"));
                acts.Add(new($"Fill a bottle of {Fluid(it)} ({per:0.#} kg)", () => ReachThen(k, new double3(0, 0.45, 0.35), 3.0, () =>
                {
                    if (Drills.TakeBottle(s, it)) GiveBottle(k, body, it); else SciWorld.Say($"Not enough {Fluid(it)} in its tank.");
                }), free && store >= per, !free ? "your hands are full" : $"only {store:0.0} kg in its tank"));
                acts.Add(new("Fill one for the robots", () => ReachThen(k, new double3(0.1, 0.45, 0.4), 0.6, () => q.Want = Math.Min(99, q.Want + 1), false)));
                if (held is { K: Kind.WaterBottle } && it == Item.WaterBottle)
                {
                    double cap = p != null ? Drills.Splitter.FeedCap : Drills.WaterCap(Drills.IsT2(s));
                    acts.Add(new("Pour the bottle in", () => ReachThen(k, new double3(0, 0.45, 0.4), 1.6, () =>
                    {
                        double kg = Math.Min(held.O2, cap - Drills.StoreOf(s, it));
                        if (p != null) p.FeedKg += kg; else d!.WaterKg += kg;
                        Pour(held, kg);
                    }), store < cap - 0.5, "its tank is full"));
                }
                string nm = Fluid(it);
                Targets.Add(new Target($"disp{s.Id}_{i}", e, $"{char.ToUpperInvariant(nm[0])}{nm[1..]} dispenser", $"{store:0.0} kg in the tank, {Math.Max(0, ready)} bottles ready", acts));
            }
        }
    }

    /// <summary>An air and water station refilled from a bottle (its own target's list).</summary>
    private static void BottleToAir(KittenEva k, Thing air, Thing? held, double3 at, List<Act> acts)
    {
        if (held == null || held.K is not (Kind.O2Bottle or Kind.WaterBottle)) return;
        bool o2 = held.K == Kind.O2Bottle;
        double room = o2 ? SciAir.O2Full - air.O2 : SciAir.H2OFull - air.H2O;
        acts.Add(new($"Top up its {(o2 ? "oxygen" : "water")} from the bottle", () => ReachThen(k, at, 1.4, () =>
        {
            double kg = Math.Min(held.O2, room);
            if (o2) air.O2 += kg; else air.H2O += kg;
            Pour(held, kg);
        }), room > 0.01, "it is full"));
    }

    /// <summary>The deep core with the drill in the hands: where a drill will be able to stand. True if it was pressed.</summary>
    private static bool CoreButton(KittenEva k, Thing drill, Celestial body, double3 front, Func<string, bool> b)
    {
        double3 at = SciFrames.Ground(body, front);
        // an open hole whose core was lost: taken again there
        Drills.Spot? here = Drills.Spots.Where(s => s.Body == body.Id && (s.At - at).Length() < 3 && Drills.DrillOn(s) == null).OrderBy(s => (s.At - at).Length()).FirstOrDefault();
        bool again = here != null && !here.Studied && !SciWorld.Things.Any(t => t.K == Kind.DeepCore && t.Number == here.Id);
        if (!b(again ? $"TAKE CORE {here!.Id} AGAIN" : "TAKE A DEEP CORE")) return false;
        if (again) { SciGames.Start(new SciGames.Core(body, here!.At, drill, here.Id), k, front); return true; }
        if (here != null) { SciWorld.Say($"Core {here.Id} is already from here: move 12 m away for another."); return true; }
        if (Drills.Spots.FirstOrDefault(s => s.Body == body.Id && (s.At - at).Length() < 12) is Drills.Spot near) { SciWorld.Say($"Too close to core {near.Id}: a drill needs 12 m to itself."); return true; }
        if (BaseUi.RoomFor("drill_t1", body, at) is string why) { SciWorld.Say($"A drill could not stand here: {why}."); return true; }
        SciGames.Start(new SciGames.Core(body, at, drill, 0), k, front);
        return true;
    }

    /// <summary>A bottle in the hands near a stockpile with room for it.</summary>
    private static bool StockButton(KittenEva k, Thing held, double3 feet, Func<string, bool> b)
    {
        if (!IsBottle(held.K) || held.O2 < Drills.KgOf(ItemOf(held.K)) * 0.98) return false;
        Item it = ItemOf(held.K);
        if (BaseWorld.FindRoom(it, feet) is not (BaseWorld.Site z, BaseWorld.Slot sl) || (z.ToCcf(sl.At) - feet).Length() > 4.5 || !b("PUT IT IN THE STOCKPILE")) return false;
        ReachThen(k, new double3(0, 0.55, 0.15), 0.9, () =>
        {
            if (sl.Item != Item.None && sl.Item != it) return;
            sl.Item = it;
            sl.Count++;
            SciWorld.Things.Remove(held);
        });
        return true;
    }
}
