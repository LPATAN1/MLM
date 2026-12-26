using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Game.Base;
using KittenJeb.Util;
using KSA;
using F = KittenJeb.Game.Base.FarmLayout;
using Lab = KittenJeb.Game.Base.LabLayout;

namespace KittenJeb.Game;

/// <summary>
/// Kittens breathe in every pressurised place, not only in a seat (user 12-25: "hacer que todo el recinto en el que este pueda respirar"). To KSA a kitten on
/// its feet is a vehicle of its own, its suit, and the only air it knows is the planet's. Here: where each kitten is, looked at twice a second; in a cabin
/// with air its surroundings are Breathable (Vehicle.GetOutsideAir), so its suit gives neither oxygen nor cartridge.
/// - In an HLS it counts as one more of the ship's crew (HabitatZone.CountKittens): its air, water and meals come out of the ship's stores, through the
///   ship's own scrubber, water recovery and oxygen generator. In the airlock only while the chamber holds pressure.
/// - In a habitat it breathes the vault's air (BaseWorld.HabStep keeps that account), in the science module and the farm the building's own. Water from the
///   building's recovery while it has power. Meals: the cold store's (Fridges) or the suit's.
/// The physics threads read _now: replaced whole, never changed.
/// </summary>
internal static class CabinAir
{
    public enum Room { None, Ship, Habitat, Science, Farm }

    /// <summary>What a kitten's suit need not give now; the ship it is in, for its forecast.</summary>
    internal sealed record Inside(Room Room, bool Air, bool Water, bool Food, double WaterDays, double FoodDays) { public string Why = ""; }

    internal sealed class Snapshot
    {
        public readonly Dictionary<PartTree, Inside> Suits = new(ReferenceEqualityComparer.Instance);
        /// <summary>Kittens on their feet inside, per zone of a ship (by the zone's lead).</summary>
        public readonly Dictionary<Habitat, int> Aboard = new(ReferenceEqualityComparer.Instance);
    }

    internal static volatile Snapshot _now = new();
    private static readonly GameClock Clock = new();
    private static double _at;
    /// <summary>Kitten-days breathed in a building without power since its scrubber stopped.</summary>
    private static readonly Dictionary<int, double> Stale = new();
    /// <summary>What a science module's or a farm's air is good for with the scrubber off (some 150 m3 up to 4 % of CO2).</summary>
    public const double StaleDays = 6;
    /// <summary>The vault's limits: 11 kPa of oxygen (KSA's own least, EvaSuit.MIN_OXYGEN_PRESSURE; 25 kg are 21 kPa) and 4 % of CO2.</summary>
    public const double VaultO2Kg = 13, VaultCo2Ppm = 40000, ChamberKpa = 50;

    public static bool Breathing(Vehicle v) => _now.Suits.TryGetValue(v.Parts, out Inside? i) && i.Air;
    /// <summary>On its feet inside a ship, one of its crew.</summary>
    public static bool Aboard(Vehicle v) => _now.Suits.TryGetValue(v.Parts, out Inside? i) && i.Room == Room.Ship;

    // ------------------------------------------------------------------ where: the buildings
    /// <summary>The pressurised room of a finished building at a local point (body centre), and whether its air is good.</summary>
    internal static (Room room, bool air, bool powered) At(BaseWorld.Site s, double3 l)
    {
        if (!s.Complete || s.Demolish) return default;
        if (s.Hab is BaseWorld.Hab h)
        {
            bool vault = Math.Abs(l.X) < BaseCatalog.RIn && Math.Abs(l.Y) < BaseCatalog.HalfLen && l.Z < 3;
            bool lockIn = Math.Abs(l.X) < BaseCatalog.AlW / 2 && l.Y >= BaseCatalog.HalfLen && l.Y < BaseCatalog.AlY + BaseCatalog.AlL / 2 && l.Z < 3;
            if (!vault && !lockIn) return default;
            return (Room.Habitat, h.Kpa > ChamberKpa && h.O2Kg > VaultO2Kg && h.Co2Ppm < VaultCo2Ppm && (vault || h.Airlock == 2), h.Powered);
        }
        Room r = s.Bp.Id == "lab_science" && Math.Abs(l.X - Lab.Module.X) < Lab.ModHx && Math.Abs(l.Y - Lab.Module.Y) < Lab.ModHy && l.Z < Lab.ModH + Lab.FloorZ ? Room.Science
               : s.Bp.Id == "farm" && Math.Abs(l.X - F.M.X) < F.HalfX + 0.1 && Math.Abs(l.Y - F.M.Y) < F.HalfY && l.Z < F.Crown + F.FZ ? Room.Farm : Room.None;
        if (r == Room.None) return default;
        bool power = (Farms.Of(s)?.Supply ?? MiningWorld.SupplyOf(s)) > 0.05;
        return (r, power || Stale.GetValueOrDefault(s.Id) < StaleDays, power);
    }

    /// <summary>Its air going stale while the scrubber has no power; fresh again within the hour once it has.</summary>
    internal static void Age(BaseWorld.Site s, int kittens, bool power, double days)
    {
        double a = Stale.GetValueOrDefault(s.Id);
        Stale[s.Id] = power ? Math.Max(0, a - StaleDays * days * 24) : a + kittens * days;
    }

    // ------------------------------------------------------------------ twice a second
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (Universe.CurrentSystem == null) { Reset(); return; }
        if (wall - _at < 0.5) return;
        double days = Clock.Step() / 86400;
        _at = wall;
        var next = new Snapshot();
        if (Universe.Rules.LifeSupport)
        {
            var kittens = new List<KittenEva>();
            var ships = new List<(Vehicle v, double3 nose)>();
            foreach (Vehicle v in BaseWorld.Vehicles())
            {
                if (v.IsDisposed) continue;
                if (v is KittenEva k) { if (!Optimus.Is(k)) kittens.Add(k); }
                else if (HlsElevator.Has(v)) ships.Add((v, HlsElevator.NoseCci(v)));
            }
            var inside = new Dictionary<int, int>();
            foreach (KittenEva k in kittens)
                try { if (Look(k, ships, inside, next) is Inside i) next.Suits[k.Parts] = i; }
                catch (Exception ex) { Log.Debug($"cabin air: '{k.Id}': {ex.Message}"); }
            foreach (BaseWorld.Site s in BaseWorld.Sites)
                if (s.Complete && s.Bp.Id is "lab_science" or "farm") Age(s, inside.GetValueOrDefault(s.Id), (Farms.Of(s)?.Supply ?? MiningWorld.SupplyOf(s)) > 0.05, days);
            foreach (KittenEva k in kittens) Tell(k, _now.Suits.GetValueOrDefault(k.Parts), next.Suits.GetValueOrDefault(k.Parts));
        }
        _now = next;
    }

    private static void Tell(KittenEva k, Inside? was, Inside? now)
    {
        if ((was?.Room ?? Room.None) == (now?.Room ?? Room.None) && (was?.Air ?? false) == (now?.Air ?? false) && (was?.Water ?? false) == (now?.Water ?? false)) return;
        Log.Info(now == null ? $"cabin air: '{k.Id}' outside, on its suit" : $"cabin air: '{k.Id}' in the {now.Room}: {(now.Air ? "breathes the cabin's air" : "NO good air, on its suit")}, water {(now.Water ? "from here" : "its own")}, food {(now.Food ? "from here" : "its own")}{now.Why}");
    }

    private static Inside? Look(KittenEva k, List<(Vehicle v, double3 nose)> ships, Dictionary<int, int> inside, Snapshot next)
    {
        double3 me = k.Orbit.StateVectors.PositionCci;
        foreach (var (v, nose) in ships.OrderBy(s => (s.nose - me).Length()))
        {
            if (v.Orbit.Parent != k.Orbit.Parent || (nose - me).Length() > 60) continue;
            bool chamber = HlsDecks.InChamberOf(v, k);
            if (!chamber && !(HlsDecks.NoseLocal(v, k) is var (h, y, z) && HlsDecks.Inside(h, y, z))) continue;
            return InShip(v, !chamber || HlsAirlock.Pressure(v) > ChamberKpa, next);
        }
        if (k.Parent is not Celestial body || BaseWorld.Sites.Count == 0) return null;
        double3 at = Optimus.CcfOf(k);
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (s.Body != body.Id || !s.Complete || (s.Origin - at).Length() > 25) continue;
            var (room, air, power) = At(s, s.ToLocal(at));
            if (room == Room.None) continue;
            inside[s.Id] = inside.GetValueOrDefault(s.Id) + 1;
            return new Inside(room, air, air && power, false, 1e4, 0) { Why = s.Hab is BaseWorld.Hab h ? $" ({s.Name}: {h.Kpa:0} kPa, O2 {h.O2Kg:0.0} kg, CO2 {h.Co2Ppm:0} ppm, airlock {h.Airlock}, power {(power ? "yes" : "no")})" : $" ({s.Name}: power {(power ? "yes" : "no")})" };
        }
        return null;
    }

    private static Inside InShip(Vehicle v, bool pressed, Snapshot next)
    {
        var none = new Inside(Room.Ship, false, false, false, 0, 0);
        if (!pressed) return none;
        PartTree tree = v.Parts;
        var zones = tree.EnsureHabitatZones();
        HabitatZone? zone = HlsElevator.NosePart(v) is Part nose ? HabitatZone.FindZone(tree, nose) : null;
        if (zone == null) foreach (HabitatZone z in zones) if (z.Wearers == 0 && z.Habitats.Count > 0) { zone = z; break; }
        if (zone == null || zone.Habitats.Count == 0) return none;
        next.Aboard[zone.Lead] = next.Aboard.GetValueOrDefault(zone.Lead) + 1;            // one of the crew, also while something is short: the ship tries again
        if (!ModuleStateful<Habitat, LifeSupportState, EmptyStruct, EmptyStruct>.TryGetFrom(tree.States, out var hs)) return none;
        LifeSupportState st = hs.States[zone.Lead.StatesIdx];
        LifeSupportForecast f = v.LifeSupportForecast;                                    // with those on their feet in it (ForecastPostfix)
        double Days(UniverseTime t) => Math.Min(1e4, LifeSupportForecast.ToSeconds(t) / 86400);
        double water = f.Kittens > 0 ? Days(f.WaterRemaining) : 1, food = f.Kittens > 0 ? Days(f.FoodRemaining) : 1;
        return new Inside(Room.Ship, !st.IsAirShort && !st.IsScrubberShort, !st.IsWaterShort && water > 0, !st.IsFoodShort && food > 0, water, food);
    }

    public static void Reset() { _now = new(); _at = 0; Clock.Reset(); Stale.Clear(); }

    // ------------------------------------------------------------------ KSA's life support
    public static void Apply(Harmony h)
    {
        try
        {
            var air = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.GetOutsideAir));
            var count = AccessTools.Method(typeof(HabitatZone), nameof(HabitatZone.CountKittens));
            var draw = AccessTools.Method(typeof(LifeSupport), "Draw");
            var fc = AccessTools.Method(typeof(LifeSupport), nameof(LifeSupport.ComputeZoneForecasts));
            if (air == null || count == null || draw == null || fc == null) { Log.Info("Cabin air: KSA life support not found"); return; }
            h.Patch(air, postfix: new HarmonyMethod(typeof(CabinAir), nameof(AirPostfix)));
            h.Patch(count, postfix: new HarmonyMethod(typeof(CabinAir), nameof(CountPostfix)));
            h.Patch(draw, prefix: new HarmonyMethod(typeof(CabinAir), nameof(DrawPrefix)), postfix: new HarmonyMethod(typeof(CabinAir), nameof(DrawPostfix)));
            // before the scrubbers' and the cold stores': they work on the crew counted here
            h.Patch(fc, prefix: new HarmonyMethod(typeof(CabinAir), nameof(ForecastPrefix)), postfix: new HarmonyMethod(typeof(CabinAir), nameof(ForecastPostfix)) { priority = Priority.First });
            Log.Info("Cabin air: kittens on their feet breathe in ships, habitats, science modules and farms");
        }
        catch (Exception ex) { Log.Error("Cabin air: hook failed", ex); }
    }

    private static PartTree? TreeOf(Habitat h) => h.FullPart?.Tree ?? h.Parent?.Tree;

    private static void AirPostfix(Vehicle __instance, ref OutsideAir __result)
    {
        if (__instance is KittenEva && Breathing(__instance)) __result = OutsideAir.Breathable;
    }

    private static void CountPostfix(HabitatZone __instance, ref int __result)
    {
        var a = _now.Aboard;
        if (a.Count > 0 && __instance.Habitats.Count > 0 && a.TryGetValue(__instance.Lead, out int n)) __result += n;
    }

    /// <summary>A suit inside: the water and the meals this step will owe are taken off beforehand (the ship's crew count or the building pays them).</summary>
    private static void DrawPrefix(Habitat lead, ref LifeSupportState state, double deltaTime, ref OutsideAir outside, out Inside? __state)
    {
        __state = null;
        var suits = _now.Suits;
        if (suits.Count == 0 || TreeOf(lead) is not PartTree t || !suits.TryGetValue(t, out __state)) return;
        Before(__state, ref state, lead.Zone?.Wearers ?? 1, deltaTime, ref outside);
    }

    internal static void Before(Inside i, ref LifeSupportState state, int kittens, double dt, ref OutsideAir outside)
    {
        double days = kittens * dt / 86400;
        if (i.Air) { outside = OutsideAir.Breathable; state.OwedKittenSeconds = 0; }
        if (i.Water) state.WaterOwed = Math.Min(0, state.WaterOwed) - days * LifeSupport.WATER_PER_DAY;
        if (i.Food) state.MealsOwed = Math.Min(0, state.MealsOwed) - days * LifeSupport.MEALS_PER_DAY;
    }

    private static void DrawPostfix(ref LifeSupportState state, Inside? __state)
    {
        if (__state == null) return;
        if (__state.Water) { state.WaterOwed = 0; state.IsWaterShort = false; }
        if (__state.Food) { state.MealsOwed = 0; state.IsFoodShort = false; }
    }

    private static void ForecastPrefix(List<LifeSupportForecast> results, out int __state) => __state = results.Count;

    private static void ForecastPostfix(PartTree tree, bool seatsWhenUnassigned, List<LifeSupportForecast> results, int __state)
    {
        Snapshot now = _now;
        if (now.Suits.Count == 0 || seatsWhenUnassigned) return;
        if (now.Suits.TryGetValue(tree, out Inside? me))
        {
            for (int i = __state; i < results.Count; i++)
            {
                var f = results[i];
                results[i] = new LifeSupportForecast(f.Kittens, f.AirMass, me.Water ? (float)(f.Kittens * LifeSupport.WATER_PER_DAY * me.WaterDays) : f.WaterMass,
                    me.Food && f.Meals != int.MaxValue ? (int)(f.Kittens * LifeSupport.MEALS_PER_DAY * me.FoodDays) : f.Meals, f.ScrubberKittenDays, f.AssumesAllSeats, me.Air ? OutsideAir.Breathable : f.Outside, f.IsSuit)
                { Zone = f.Zone, CrewedZones = f.CrewedZones };
            }
            return;
        }
        if (now.Aboard.Count == 0) return;
        // a ship: KSA shares the tanks out by the kittens in the seats; again, with those on their feet
        var zones = tree.HabitatZones;
        int n = Math.Min(zones.Length, results.Count - __state), all = 0, extra = 0;
        var add = new int[Math.Max(0, n)];
        for (int i = 0; i < n; i++)
        {
            if (zones[i].Habitats.Count > 0 && now.Aboard.TryGetValue(zones[i].Lead, out int a)) add[i] = a;
            extra += add[i];
            all += results[__state + i].Kittens + add[i];
        }
        if (extra == 0) return;
        LifeSupport.SumCrewTanks(tree, tree.Moles.States, null, out float air, out float water);
        for (int i = 0; i < n; i++)
        {
            var f = results[__state + i];
            int k = f.Kittens + add[i];
            results[__state + i] = new LifeSupportForecast(k, air * k / all, water * k / all, f.Meals, f.ScrubberKittenDays, f.AssumesAllSeats, f.Outside, f.IsSuit) { Zone = f.Zone, CrewedZones = f.CrewedZones };
        }
    }
}
