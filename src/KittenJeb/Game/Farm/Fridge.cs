using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

internal sealed class Fridge
{
    public const double CapMeals = 12000, RangeM = 5000, PowerW = 1500;
    public int SiteId;
    public double Hold;                      // s its doors stay open by hand
    public double Meals;
    public double In, Eaten;                 // meals that ever came in, that were eaten
    public int Eaters;                       // kittens eating from it now
    public int LastEaters;                   // and the last time it had food
    public readonly List<(string name, int n, double m)> Who = new();
    public double Open;                      // its doors 0..1 (somebody putting food in)
    public double DaysLeft => Eaters > 0 ? Meals / (Eaters * Fridges.MealsDay) : double.PositiveInfinity;
}

/// <summary>
/// The cold stores feed every kitten within 5 km: walking about in its suit, in a ship or in a rover, on the same body. KSA's life support takes a meal out of
/// the vehicle's own storage each time a zone owes one (LifeSupport.Draw, 3 a kitten a day); while a store feeds the vehicle that debt is paid here instead, so
/// it keeps its own rations for the trip, and the forecast shows what the store holds. Nobody has to go and get anything.
/// </summary>
internal static class Fridges
{
    public const double MealsDay = 3;
    public static readonly Dictionary<int, Fridge> All = new();
    /// <summary>The vehicles fed now and the meals their store holds. Read by KSA's physics threads: replaced whole, never changed.</summary>
    private static volatile Dictionary<PartTree, double> _fed = new(ReferenceEqualityComparer.Instance);
    private static readonly List<(int fridge, int kittens)> _eat = new();
    private static double _at;
    private static bool _logged;

    public static Fridge? Of(Site s) => s.Bp.Id == "fridge" ? (All.TryGetValue(s.Id, out Fridge? f) ? f : All[s.Id] = new Fridge { SiteId = s.Id }) : null;
    public static Fridge? Ready(Site s) => s.Complete && !s.Demolish ? Of(s) : null;
    public static int FedKittens => _eat.Sum(x => x.kittens);
    /// <summary>Meals that ever came in: the goal counts these. What is left inside goes down with every meal, and four kittens eat more than one farm gives (12-25).</summary>
    public static double TotalIn => Sites.Sum(s => Ready(s)?.In ?? 0);
    public static double TotalMeals => Sites.Sum(s => Ready(s)?.Meals ?? 0);

    /// <summary>Its delivery shelf: where the robots set the crates down.</summary>
    public static Slot Shelf(Site s)
    {
        if (!s.Slots.Any(x => !x.Yard)) s.Slots.Insert(0, new Slot { At = new double3(FridgeLayout.Deliver.X, FridgeLayout.Deliver.Y, 0) });
        Slot sl = s.Slots.First(x => !x.Yard);
        sl.At = new double3(FridgeLayout.Deliver.X, FridgeLayout.Deliver.Y, 0);                  // where it is now, also in a save from before it moved (301)
        return sl;
    }

    public static bool HasRoom(Site s) => Ready(s) is Fridge f && Shelf(s) is Slot sl && (sl.Item is Item.None or Item.FoodCrate)
        && sl.Count + sl.Incoming < BaseCatalog.Of(Item.FoodCrate).PerSlot && f.Meals + (sl.Count + sl.Incoming + 1) * Farm.CrateMeals <= Fridge.CapMeals;

    /// <summary>The nearest cold store with room for a crate.</summary>
    public static Site? Nearest(string body, double3 from, double within)
    {
        Site? best = null;
        double bd = within;
        foreach (Site s in Sites)
        {
            if (s.Bp.Id != "fridge" || s.Body != body || !HasRoom(s)) continue;
            double d = (s.Origin - from).Length();
            if (d < bd) { bd = d; best = s; }
        }
        return best;
    }

    /// <summary>Food carried there unseen (high warp).</summary>
    public static bool Deliver(Site from, double meals)
    {
        if (Nearest(from.Body, from.Origin, Fridge.RangeM) is not Site s) return false;
        Fridge f = Of(s)!;
        f.Meals += meals; f.In += meals;
        return true;
    }

    /// <summary>A kitten opens the doors by hand: six seconds.</summary>
    public static void OpenUp(Site s) { if (Of(s) is Fridge f) f.Hold = 6; }

    public static void Update(double dt, double clock)
    {
        // the crates on the delivery shelves go in
        foreach (Site s in Sites)
        {
            if (Ready(s) is not Fridge f) continue;
            Slot sl = Shelf(s);
            if (sl.Count > 0 && sl.Item == Item.FoodCrate)
            {
                int n = Math.Min(sl.Count, (int)((Fridge.CapMeals - f.Meals) / Farm.CrateMeals));
                f.Meals += n * Farm.CrateMeals; f.In += n * Farm.CrateMeals;
                sl.Count -= n;
                if (sl.Count == 0 && sl.Incoming == 0) sl.Item = Item.None;
                if (n > 0) Log.Info($"Cold store {s.Id}: {n} food crate(s) in, {f.Meals:0} meals");
            }
            bool door = BaseJobs.Jobs.Any(j => j.DropZone == s && j.T > 0.01) || (f.Hold -= dt) > 0;
            f.Open = Math.Clamp(f.Open + (door ? 1 : -1) * dt / 0.8, 0, 1);
        }
        // the kittens eat
        if (clock > 0)
            foreach (var (id, k) in _eat)
                if (All.TryGetValue(id, out Fridge? f))
                {
                    double m = Math.Min(f.Meals, k * MealsDay * clock / 86400);
                    f.Meals -= m; f.Eaten += m;
                }
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _at < 2 && !(_eat.Count > 0 && _eat.Any(x => !All.TryGetValue(x.fridge, out Fridge? f) || f.Meals <= 0))) return;
        _at = wall;
        Look();
    }

    private static void Look()
    {
        var fed = new Dictionary<PartTree, double>(ReferenceEqualityComparer.Instance);
        _eat.Clear();
        var open = new List<(Site s, Fridge f)>();
        foreach (Site s in Sites)
            if (Of(s) is Fridge f) { f.Eaters = 0; f.Who.Clear(); if (s.Complete && !s.Demolish && f.Meals > 0) open.Add((s, f)); }
        if (open.Count > 0)
            foreach (Vehicle v in Vehicles())
            {
                try
                {
                    if (Optimus.Is(v) || CabinAir.Aboard(v) || v.Parent is not Celestial body) continue;      // on its feet in a ship: counted with the ship's crew
                    double3 at = Optimus.CcfOf(v);
                    Fridge? best = null;
                    double bd = Fridge.RangeM;
                    foreach (var (s, f) in open)
                    {
                        if (s.Body != body.Id) continue;
                        double d = (s.Origin - at).Length();
                        if (d < bd) { bd = d; best = f; }
                    }
                    if (best == null) continue;
                    int k = Kittens(v);
                    if (k <= 0) continue;
                    fed[v.Parts] = best.Meals;
                    best.Eaters += k;
                    best.Who.Add((v.Id, k, bd));
                }
                catch (Exception ex) { Log.Debug($"cold store: {v.Id}: {ex.Message}"); }
            }
        foreach (var (s, f) in open) if (f.Eaters > 0) { f.LastEaters = f.Eaters; _eat.Add((s.Id, f.Eaters)); }
        _fed = fed;
        if (!_logged && fed.Count > 0) { _logged = true; Log.Info($"Cold stores: feeding {FedKittens} kitten(s) in {fed.Count} vehicle(s) within 5 km"); }
    }

    /// <summary>Kittens aboard (its own suit counts as one).</summary>
    public static int Kittens(Vehicle v)
    {
        int n = 0;
        foreach (HabitatZone z in v.Parts.EnsureHabitatZones()) n += z.CountKittens();
        return n == 0 && v is KittenEva ? 1 : n;
    }

    // ------------------------------------------------------------------ KSA's life support
    public static void Apply(Harmony h)
    {
        try
        {
            var draw = AccessTools.Method(typeof(LifeSupport), "Draw");
            var fc = AccessTools.Method(typeof(LifeSupport), nameof(LifeSupport.ComputeZoneForecasts));
            if (draw == null || fc == null) { Log.Info("Cold stores: KSA life support not found"); return; }
            h.Patch(draw, prefix: new HarmonyMethod(typeof(Fridges), nameof(DrawPrefix)), postfix: new HarmonyMethod(typeof(Fridges), nameof(DrawPostfix)));
            h.Patch(fc, prefix: new HarmonyMethod(typeof(Fridges), nameof(ForecastPrefix)), postfix: new HarmonyMethod(typeof(Fridges), nameof(ForecastPostfix)));
            Log.Info("Cold stores: feed the kittens within 5 km");
        }
        catch (Exception ex) { Log.Error("Cold stores: hook failed", ex); }
    }

    private static PartTree? TreeOf(Habitat h) => h.FullPart?.Tree ?? h.Parent?.Tree;
    private static bool Fed(PartTree? t, out double meals) { meals = 0; var fed = _fed; return fed.Count > 0 && t != null && fed.TryGetValue(t, out meals); }

    /// <summary>The meals this step will owe are paid by the store: taken off beforehand, so that KSA never sees a whole one owed.</summary>
    private static void DrawPrefix(Habitat lead, ref LifeSupportState state, double deltaTime, out bool __state)
    {
        __state = Fed(TreeOf(lead), out _);
        if (!__state) return;
        int k = 0;
        try { k = lead.Zone?.CountKittens() ?? 0; } catch { }
        state.MealsOwed = Math.Min(0, state.MealsOwed) - k * deltaTime / 86400 * MealsDay;
    }

    private static void DrawPostfix(ref LifeSupportState state, bool __state)
    {
        if (!__state) return;
        state.MealsOwed = 0;
        state.IsFoodShort = false;
    }

    private static void ForecastPrefix(List<LifeSupportForecast> results, out int __state) => __state = results.Count;

    private static void ForecastPostfix(PartTree tree, List<LifeSupportForecast> results, int __state)
    {
        if (!Fed(tree, out double meals)) return;
        for (int i = __state; i < results.Count; i++)
        {
            var f = results[i];
            if (f.Meals == int.MaxValue) continue;
            results[i] = new LifeSupportForecast(f.Kittens, f.AirMass, f.WaterMass, f.Meals + (int)meals, f.ScrubberKittenDays, f.AssumesAllSeats, f.Outside, f.IsSuit) { Zone = f.Zone, CrewedZones = f.CrewedZones };
        }
    }

    // ------------------------------------------------------------------ saved
    public static List<double[]> Save() => All.Values.Select(f => new[] { f.SiteId, f.Meals, f.In, f.Eaten }).ToList();

    public static void Load(List<double[]>? rows)
    {
        Reset();
        foreach (double[] r in rows ?? new()) if (r.Length >= 4) All[(int)r[0]] = new Fridge { SiteId = (int)r[0], Meals = r[1], In = r[2], Eaten = r[3] };
    }

    public static void Reset() { All.Clear(); _eat.Clear(); _fed = new(ReferenceEqualityComparer.Instance); _logged = false; }
}
