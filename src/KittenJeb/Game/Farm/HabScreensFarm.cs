using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using L = KittenJeb.Game.Base.FarmLayout;
using F = KittenJeb.Game.Base.FactoryLayout;

namespace KittenJeb.Game.Base;

/// <summary>The working screens of the farm (user 12-25: "ordenadores con sus pantallas, 1 pantalla altura kitten, otra pantalla altura Optimus"), the cold store
/// and the robot factory, drawn and touched as the labs'. The kitten's desk: the four racks, what grows and what comes next. The Optimus' console: water,
/// substrate, power, who runs it, what is being done. Positions from FarmLayout / FactoryLayout and the desks' glass in farm_props.py.</summary>
internal static partial class HabScreens
{
    private const double KTilt = 0.12, OTilt = 0.05;

    private static readonly Glass[] FarmGlasses =
    {
        G("farm_k", new(L.DeskK.X + 0.055, L.DeskK.Y, L.FZ + 0.93), new(0, 1, 0), new(-Math.Sin(KTilt), 0, Math.Cos(KTilt)), new(Math.Cos(KTilt), 0, Math.Sin(KTilt)), 0.72, 0.42, 960, 560),
        G("farm_o", new(L.DeskO.X + 0.055, L.DeskO.Y, L.FZ + 1.30), new(0, 1, 0), new(-Math.Sin(OTilt), 0, Math.Cos(OTilt)), new(Math.Cos(OTilt), 0, Math.Sin(OTilt)), 0.72, 0.42, 960, 560),
    };

    private static readonly Glass[] FactoryGlasses =
    {
        G("fac_k", new(F.DeskK.X, F.DeskK.Y - 0.055, F.FZ + 0.93), new(1, 0, 0), new(0, Math.Sin(KTilt), Math.Cos(KTilt)), new(0, -Math.Cos(KTilt), Math.Sin(KTilt)), 0.72, 0.42, 960, 560),
        G("fac_o", new(F.DeskO.X, F.DeskO.Y - 0.055, F.FZ + 1.30), new(1, 0, 0), new(0, Math.Sin(OTilt), Math.Cos(OTilt)), new(0, -Math.Cos(OTilt), Math.Sin(OTilt)), 0.72, 0.42, 960, 560),
    };

    private static readonly Glass[] FridgeGlasses = { G("fridge", FridgeLayout.Glass, new(1, 0, 0), new(0, 0, 1), new(0, -1, 0), 0.50, 0.36, 500, 360) };
    private static readonly Glass[] ChargerGlasses = { G("rob_charger", RobotChargers.Glass, new(0, 1, 0), new(0, 0, 1), new(1, 0, 0), 0.34, 0.26, 476, 364) };
    private static readonly ImColor8[] CropInk = { new(130, 220, 110, 255), new(214, 172, 110, 255), new(236, 206, 96, 255), new(240, 96, 78, 255) };

    private static void FarmScreens(Camera cam, float2 origin, float2 mouse, bool clickRaw, ref bool fontReady)
    {
        foreach (Site s in Sites)
        {
            if (!FarmFx.Is(s) || !s.Complete || BodyOf(s) is not Celestial body) continue;
            if (BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w || !double4x4.Invert(w, out double4x4 inv)) continue;
            double3 camL = double3.Transform(double3.Zero, inv);
            if (camL.Length() > 30) continue;
            bool farm = s.Bp.Id == "farm";
            bool inside = Math.Abs(camL.X - L.M.X) < L.HalfX + 0.05 && Math.Abs(camL.Y - L.M.Y) < L.HalfY && camL.Z < L.Crown;
            if (farm && !inside) continue;
            foreach (Glass g in farm ? FarmGlasses : s.Bp.Id == "fridge" ? FridgeGlasses : RobotChargers.Is(s) ? ChargerGlasses : FactoryGlasses)
            {
                if (double3.Dot(camL - g.C, g.N) < 0.03 || (camL - g.C).Length() > 8) continue;
                if (!fontReady) { _font = HlsScreens.UiFont(); _tex = _font.ContainerAtlas.TexRef; fontReady = true; }
                if (!MapGlass(g, w, cam, origin, mouse, clickRaw, camL)) continue;
                Fill(-6, -6, g.VW + 12, g.VH + 12, Bezel);
                Fill(0, 0, g.VW, g.VH, Bg);
                try
                {
                    switch (g.Kind)
                    {
                        case "farm_k": FarmPlants(g, Farms.Of(s)!); break;
                        case "farm_o": FarmSystems(g, s, Farms.Of(s)!); break;
                        case "fridge": FridgeScreen(g, Fridges.Of(s)!); break;
                        case "rob_charger": ChargerScreen(g, s); break;
                        case "fac_k": FactoryOrder(g, Factories.Of(s)!); break;
                        case "fac_o": FactoryLine(g, s, Factories.Of(s)!); break;
                    }
                }
                catch (Exception ex) { Log.Debug($"farm screen {g.Kind}: {ex.Message}"); }
            }
        }
    }

    private static string BedText(Farm f, Farm.Bed b) => b.State switch
    {
        Farm.BedState.Empty => "waits for substrate",
        Farm.BedState.Laid => "ready to plant",
        Farm.BedState.Seedlings => "seedlings out",
        Farm.BedState.Ripe => "RIPE: harvest it",
        _ => f.Supply < 0.3 ? "no power" : f.WaterKg < 1 ? "no water" : $"{Dur.Of((1 - b.Grow) * Farm.Crops[b.Crop].Days / f.Speed * 86400)} left",
    };

    /// <summary>A plant drawn as it stands: stem and leaves by its growth, its fruit when it is near.</summary>
    private static void Plant(float cx, float baseY, float h, double g, int crop)
    {
        ImColor8 leaf = new(86, 190, 92, 255), stem = new(60, 140, 72, 255), ink = CropInk[crop];
        float top = baseY - (float)(h * (0.12 + 0.88 * g));
        Line(cx, baseY, cx, top, stem, 3);
        int n = 2 + (int)(g * 5);
        for (int i = 0; i < n; i++)
        {
            float y = baseY - (baseY - top) * (i + 1) / (n + 0.4f), r = (float)(6 + 16 * g) * (1 - 0.35f * i / n), sd = i % 2 == 0 ? 1 : -1;
            _dl.AddTriangleFilled(P(cx, y), P(cx + sd * r, y - r * 0.55f), P(cx + sd * r * 0.75f, y + r * 0.25f), crop == 2 && g > 0.7 ? ink : leaf);
        }
        if (g > 0.65) for (int i = 0; i < 3; i++) { float y = crop == 1 ? baseY + 6 : baseY - (baseY - top) * (0.35f + 0.25f * i), x = cx + (i - 1) * (crop == 1 ? 14 : 9); Fill(x - 4, y - 4, 8, 8, ink); }
    }

    private static void FarmPlants(Glass g, Farm f)
    {
        Header(g, "THE RACKS", $"about {f.MealsDay:0.0} meals a day", Green);
        for (int k = 0; k < 4; k++)
        {
            Farm.Bed b = f.Beds[k];
            bool up = b.State is Farm.BedState.Growing or Farm.BedState.Ripe or Farm.BedState.Seedlings;
            int crop = up ? b.Crop : b.Next;
            float x = 14 + k * 235, w = 225;
            Fill(x, 54, w, 420, Card);
            Fill(x, 54, w, 4, CropInk[crop]);
            Text(x + 12, 68, 15, $"RACK {k + 1}", Grey);
            Text(x + 12, 88, 24, Farm.Crops[crop].Name, White);
            double gr = b.State == Farm.BedState.Ripe ? 1 : b.State == Farm.BedState.Growing ? b.Grow : 0;
            Fill(x + 14, 290, w - 28, 12, b.State == Farm.BedState.Empty ? Rule : new ImColor8(92, 74, 58, 255));
            if (up) for (int i = 0; i < 4; i++) Plant(x + 38 + i * 50, 290, 150, Math.Clamp(gr * (0.94 + 0.04 * i), 0.03, 1), crop);
            Bar(x + 14, 318, w - 28, 10, gr, CropInk[crop]);
            Text(x + 14, 336, 16, up && b.State != Farm.BedState.Seedlings ? $"{gr * 100:0} % grown" : "-", White);
            Text(x + 14, 358, 15, BedText(f, b), b.State == Farm.BedState.Ripe ? Green : Grey);
            Text(x + 14, 380, 14, $"{Farm.Crops[crop].Crates * Farm.CrateMeals} meals a harvest", Grey);
            Text(x + 14, 402, 13, "AFTER THIS ONE", Grey);
            if (Button(x + 14, 422, w - 28, 42, Farm.Crops[b.Next].Name.ToUpperInvariant() + "  >", true, false, 17)) { b.Next = (b.Next + 1) % Farm.Crops.Length; Toast($"rack {k + 1}: next {Farm.Crops[b.Next].Name}"); }
        }
        Text(14, 492, 17, Cut(f.Status, 78), f.Need.Length > 0 || f.Status.StartsWith("NO ") ? Amber : Green);
        Text(14, 522, 15, Fresh ? _toast : f.Notes.Count > 0 ? $"{Dur.Of(KsaBridge.Now - f.Notes[0].t)} ago: {Cut(f.Notes[0].m, 78)}" : "", Fresh ? Amber : Grey);
    }

    private static void FarmSystems(Glass g, Site s, Farm f)
    {
        Header(g, "FARM SYSTEMS", f.Supply < 0.3 ? "NO POWER" : $"power {f.DemandW / 1000:0.0} kW", f.Supply < 0.3 ? Red : Green);
        Tile(14, 56, 300, 92, "WATER TANK", $"{f.WaterKg:0} kg", f.WaterKg < 30 ? Amber : White, f.PipeOk ? "by pipe" : $"in bottles: {f.Count(Farm.Bottles, Item.WaterBottle)} waiting");
        Tile(328, 56, 300, 92, "FOOD MADE", $"{f.Packed * Farm.CrateMeals:#,0} meals", White, $"{f.Count(Farm.Food, Item.FoodCrate)} case(s) on the shelf");
        Tile(642, 56, 304, 92, "LAMPS ON", $"{f.Growing} of 4 racks", White, $"growing at {f.Speed * 100:0} %");
        Text(14, 164, 15, "THE SUBSTRATE: FROM REGOLITH TO SOIL", Grey);
        string[] steps = { "LOAD", "WASH", "CARRY", "MINERALS", "LAY" };
        for (int i = 0; i < 5; i++)
        {
            bool now = f.Batch == i + 1, past = f.Batch > i + 1;
            float x = 14 + i * 187;
            Fill(x, 188, 180, 62, now ? new ImColor8(22, 52, 34, 255) : Card);
            Text(x + 12, 196, 17, steps[i], now ? Green : past ? White : Grey);
            if (now && i is 1 or 3 && f.Batch == i + 1) Bar(x + 12, 226, 156, 8, f.BatchT * 60 / (i == 1 ? Farm.WashMin : Farm.MixMin), Green);
            else Text(x + 12, 222, 14, past ? "done" : now ? $"for rack {f.BatchBed + 1}" : "-", Grey);
        }
        Text(14, 266, 15, "BEING DONE", Grey);
        float y = 290;
        foreach (Act a in f.Acts.Take(4))
        {
            Text(14, y, 17, Cut(a.Name, 64), a.By != null || a.Hand.Length > 0 ? White : Grey);
            Text(946, y, 15, a.By != null ? "Optimus " + a.By.Name : a.Hand == "kitten" ? FarmHand.Names[Math.Abs(f.SiteId) % FarmHand.Names.Length].name : a.Hand == "you" ? "you" : "waiting", a.By != null || a.Hand.Length > 0 ? Green : Amber, 1);
            y += 26;
        }
        if (f.Acts.Count == 0) Text(14, y, 17, "nothing: the plants grow", Grey);
        Text(14, 404, 15, "WHO RUNS THE FARM", Grey);
        if (Button(14, 428, 300, 48, "2 OPTIMUS", true, f.Mode == 0, 20)) { f.SetMode(0); Toast("two Optimus run the farm"); }
        if (Button(328, 428, 300, 48, "1 KITTEN", true, f.Mode == 1, 20)) { f.SetMode(1); Toast("a kitten runs the farm"); }
        Text(14, 492, 17, Cut(f.Status, 78), f.Need.Length > 0 || f.Status.StartsWith("NO ") ? Amber : Green);
        Text(14, 522, 15, Fresh ? _toast : "", Amber);
    }

    private static void FridgeScreen(Glass g, Fridge f)
    {
        Header(g, "COLD STORE", "-18 C", Blue);
        Text(16, 58, 58, $"{f.Meals:#,0}", f.Meals > 0 ? White : Amber);
        Text(16, 126, 17, $"meals of {Fridge.CapMeals:#,0}", Grey);
        Bar(16, 154, g.VW - 32, 14, f.Meals / Fridge.CapMeals, Green);
        Text(16, 188, 20, f.Eaters > 0 ? $"feeds {f.Eaters} kitten(s) within 5 km" : "nobody within 5 km", f.Eaters > 0 ? Green : Grey);
        Text(16, 218, 20, f.Meals <= 0 ? "EMPTY: a farm fills it" : f.Eaters > 0 ? $"lasts {Dur.Of(f.DaysLeft * 86400)}" : "", f.Meals <= 0 ? Amber : White);
        float y = 254;
        foreach (var (name, n, m) in f.Who.OrderBy(o => o.m).Take(4)) { Text(16, y, 15, Cut(name, 34), Grey); Text(g.VW - 16, y, 15, m >= 1000 ? $"{m / 1000:0.0} km" : $"{m:0} m", Grey, 1); y += 23; }
    }

    /// <summary>The charging station's: a row a place, who is on it and how full.</summary>
    private static void ChargerScreen(Glass g, Site s)
    {
        double kw = RobotChargers.DemandW(s) * MiningWorld.SupplyOf(s) / 1000;
        bool dead = MiningWorld.SupplyOf(s) < 0.05;
        Header(g, "ROBOT CHARGING", dead ? "NO POWER" : $"{kw:0.0} kW", dead ? Amber : Blue);
        for (int k = 0; k < RobotChargers.Places; k++)
        {
            float y = 58 + k * 74;
            Text(16, y + 6, 40, $"{k + 1}", Grey);
            Optimus.Bot? b = RobotChargers.At(s, k);
            if (b == null) { Text(62, y + 14, 24, "FREE", Green); continue; }
            Text(62, y, 24, Cut((b.Lunar ? "Lunar " : "Optimus ") + b.Name, 20), White);
            Text(g.VW - 16, y, 24, RobotChargers.Charging(b) ? $"{b.Battery * 100:0} %" : "coming", RobotChargers.Charging(b) ? Green : Grey, 1);
            Bar(62, y + 36, g.VW - 78, 12, (float)b.Battery, b.Battery < 0.3 ? Amber : Green);
        }
    }

    private static void FactoryOrder(Glass g, RobotFactory f)
    {
        Header(g, "ORDER ROBOTS", $"{f.Robots} of {f.Slots} robots", Green);
        Text(480, 66, 110, f.Ordered.ToString(), f.Ordered > 0 ? Green : Grey, 0);
        Text(480, 194, 18, f.Ordered > 0 ? $"to come out: about {Dur.Of(f.HoursLeft() * 3600 / Math.Max(0.1, f.Supply))}" : f.CanOrder > 0 ? "how many?" : "no room: a charging station adds eight", Grey, 0);
        if (Button(60, 86, 150, 90, "-1", f.Ordered > f.Line.Count, false, 40)) f.Order(-1);
        if (Button(620, 86, 130, 90, "+1", f.CanOrder > 0, false, 40)) f.Order(1);
        if (Button(766, 86, 134, 90, "+4", f.CanOrder > 0, false, 40)) f.Order(4);
        StationTiles(f, 240);
        Text(14, 492, 17, Cut(f.Status, 78), f.Need.Length > 0 || f.Status.StartsWith("NO ") ? Amber : Green);
        Text(14, 522, 15, $"{f.Made} robots made here", Grey);
    }

    private static void StationTiles(RobotFactory f, float y)
    {
        for (int st = 0; st < 4; st++)
        {
            RobotFactory.Unit? u = f.Line.FirstOrDefault(o => o.St == st);
            bool work = u is { Loaded: true };
            float x = 14 + st * 235;
            Fill(x, y, 225, 120, work ? new ImColor8(22, 52, 34, 255) : Card);
            Text(x + 12, y + 10, 20, F.StationName[st], work ? Green : u != null ? Amber : Grey);
            Text(x + 12, y + 42, 16, u == null ? "free" : !work ? (u.Move < RobotFactory.MoveS ? "arriving" : "waits for parts") : u.Done >= 1 ? "done, waits" : $"{u.Done * 100:0} %", White);
            Bar(x + 12, y + 70, 200, 10, work ? u!.Done : 0, Green);
            Text(x + 12, y + 92, 13, st == 3 ? "scan and wake up" : Cut(string.Join(", ", RobotFactory.Parts[st].Select(p => $"{p.n} {HudKit.Short(BaseCatalog.Of(p.item).Name)}")), 36), Grey);
        }
    }

    private static void FactoryLine(Glass g, Site s, RobotFactory f)
    {
        Header(g, "THE LINE", f.Supply < 0.05 ? "NO POWER" : $"power {f.DemandW / 1000:0.0} kW", f.Supply < 0.05 ? Red : Green);
        StationTiles(f, 56);
        Text(14, 192, 15, "PARTS STILL TO COME FOR THIS ORDER", Grey);
        float y = 216;
        var miss = f.Missing().ToList();
        if (miss.Count == 0) Text(14, y, 18, "none", Green);
        for (int i = 0; i < miss.Count; i++)
        {
            float x = 14 + i % 3 * 313, yy = y + i / 3 * 44;
            int have = CountItem(miss[i].it);
            Fill(x, yy, 303, 38, Card);
            Text(x + 10, yy + 10, 16, $"{miss[i].n}  {Cut(HudKit.Short(BaseCatalog.Of(miss[i].it).Name), 22)}", White);
            Text(x + 293, yy + 11, 14, $"{have} in stock", have >= miss[i].n ? Green : Amber, 1);
        }
        Text(14, 322, 15, "ITS ROBOTS", Grey);
        var bots = Optimus.LunarOf(s.Id).ToList();
        int slots = Math.Max(f.Slots, bots.Count);
        if (slots > F.Docks)
        {
            const int most = 32;
            for (int k = 0; k < Math.Min(slots, most); k++)
            {
                float x = 14 + k % 8 * 117.5f, yy = 346 + k / 8 * 35;
                Optimus.Bot? b = k < bots.Count ? bots[k] : null;
                bool rest = k == most - 1 && bots.Count > most;
                Fill(x, yy, 111, 30, Card);
                Text(x + 7, yy + 8, 14, rest ? $"+{bots.Count - most + 1} more" : b?.Name ?? "free", b != null ? White : Grey);
                if (b != null && !rest) Text(x + 105, yy + 8, 14, $"{b.Battery * 100:0} %", b.Battery < 0.25 ? Amber : Green, 1);
            }
        }
        else for (int k = 0; k < F.Docks; k++)
        {
            float x = 14 + k % 4 * 235, yy = 346 + k / 4 * 66;
            Optimus.Bot? b = bots.FirstOrDefault(o => o.Seat == k);
            Fill(x, yy, 225, 60, Card);
            Text(x + 10, yy + 8, 17, b?.Name ?? $"dock {k + 1}", b != null ? White : Grey);
            Text(x + 215, yy + 9, 15, b != null ? $"{b.Battery * 100:0} %" : "free", b == null ? Grey : b.Battery < 0.25 ? Amber : Green, 1);
            if (b != null) Text(x + 10, yy + 34, 13, Cut(b.Task.ToLowerInvariant(), 34), Grey);
        }
        Text(14, 492, 17, Cut(f.Status, 78), f.Need.Length > 0 || f.Status.StartsWith("NO ") ? Amber : Green);
    }
}
