using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>The robots' errands for the farms (user 12-25): the food crates off their shelf to the cold stores (or a stockpile), those of the stockpiles to a
/// cold store with room, and, for a farm run by a kitten, its regolith and its water bottles in.</summary>
internal static partial class BaseJobs
{
    private const double FoodWalkM = 800;

    /// <summary>A food crate from the farm's shelf, or null: none, or nowhere to take it.</summary>
    private static Job? FoodTrip(Site site, Farm w, Optimus.Bot b)
    {
        if (w.Count(Farm.Food, Item.FoodCrate) - w.Reserved[Farm.Food] <= 0) return null;
        (Site z, Slot sl)? to = Fridges.Nearest(site.Body, site.Origin, FoodWalkM) is Site f ? (f, Fridges.Shelf(f)) : FindRoom(Item.FoodCrate, site.Origin);
        if (to is not (Site z, Slot drop)) return null;
        w.Reserved[Farm.Food]++;
        drop.Incoming++;
        if (drop.Item == Item.None) drop.Item = Item.FoodCrate;
        return new Job { Bot = b, W = w, Store = true, StoreItem = Item.FoodCrate, Step = 1, PickStation = Farm.Food, FromStation = Farm.Food, PickZone = site, DropZone = z, DropSlot = drop };
    }

    private static Optimus.Bot? NearestFree(List<Optimus.Bot> free, double3 at)
    {
        Optimus.Bot? best = null;
        double bd = double.MaxValue;
        foreach (Optimus.Bot b in free)
        {
            if (b.AssignedSite != 0 || b.HasJack || Keeping.Contains(b)) continue;
            double d = (Optimus.CcfOf(b.Body!) - at).Length();
            if (d < bd) { bd = d; best = b; }
        }
        return bd < 2000 ? best : null;
    }

    private static void FarmErrands(List<Optimus.Bot> free)
    {
        if (DebugFree || free.Count == 0) return;
        double now = KsaBridge.Now;
        void Off(Optimus.Bot b, Job j) { free.Remove(b); Jobs.Add(j); IdleSince.Remove(b); Log.Info($"Base: Optimus {b.Name} -> {j.What}"); }
        foreach (Site s in Sites)
        {
            if (!s.Complete || s.Demolish || Farms.Of(s) is not Farm f) continue;
            while (f.Count(Farm.Food, Item.FoodCrate) - f.Reserved[Farm.Food] > 0)
            {
                if (NearestFree(free, s.Origin) is not Optimus.Bot b || FoodTrip(s, f, b) is not Job j) break;
                Off(b, j);
            }
            if (f.Mode != 1) continue;
            for (int guard = 0; guard < 4; guard++)
            {
                if (NearestFree(free, s.Origin) is not Optimus.Bot b || CrewTask(s, f, b, 0, now) is not Job j) break;
                Off(b, j);
            }
        }
        // from the stockpiles and the colony store
        if (CountItem(Item.FoodCrate) <= 0) return;
        foreach (Site z in Sites)
        {
            if (z.Bp.Id != "fridge") continue;
            while (HasRoomFor(z) && NearestFree(free, z.Origin) is Optimus.Bot b && FindItem(Item.FoodCrate, z.Origin) is (Site from, Slot sl) && sl.Count - sl.Reserved > 0 && (from.Origin - z.Origin).Length() < FoodWalkM)
            {
                Slot drop = Fridges.Shelf(z);
                sl.Reserved++;
                drop.Incoming++;
                drop.Item = Item.FoodCrate;
                Off(b, new Job { Bot = b, Store = true, StoreItem = Item.FoodCrate, Step = 1, PickZone = from, PickSlot = sl, DropZone = z, DropSlot = drop });
            }
        }
    }

    private static bool HasRoomFor(Site z) => z.Complete && !z.Demolish && Fridges.HasRoom(z);
}
