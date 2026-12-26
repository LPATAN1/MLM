using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The farm, the cold store and the robot factory in the game HUD (user 12-25): the farm's racks with what grows in each and what comes next, who runs
/// it; the factory's order (+1, +4, -1), its line and its docks; the cold store's meals, how long they last and who eats from it.</summary>
internal static partial class GameHud
{
    private static readonly Col ColFarm = new(120, 214, 110), ColFood = new(250, 170, 80), ColRobot = new(150, 190, 230);
    private static readonly Col[] CropCol = { new(130, 220, 110), new(214, 172, 110), new(236, 206, 96), new(240, 96, 78) };

    private static float FarmExtraH(Works wk) => wk is Farm ? 40 + 4 * 46 + 50 : wk is RobotFactory ? 44 + 84 + 60 : 0;

    private static float FarmBody(ImDrawListPtr dl, Site site, Works wk, float2 a, float2 b, float y)
    {
        if (wk is Farm f) FarmRacks(dl, site, f, a, b, y);
        else if (wk is RobotFactory rf) FactoryBody(dl, site, rf, a, b, y);
        return FarmExtraH(wk);
    }

    private static string RackText(Farm f, int k)
    {
        Farm.Bed b = f.Beds[k];
        return b.State switch
        {
            Farm.BedState.Empty => f.Batch > 0 && f.BatchBed == k ? f.Batch switch { 1 => "waiting for regolith", 2 => "its regolith is being washed", 3 or 4 => "minerals going in", _ => "substrate ready to lay" } : "no substrate yet",
            Farm.BedState.Laid => "ready to plant",
            Farm.BedState.Seedlings => "seedlings on their way",
            Farm.BedState.Ripe => "RIPE: to harvest",
            _ => f.Supply < 0.3 ? "no power: waiting" : f.WaterKg < 1 ? "no water: waiting" : $"{Dur.Of((1 - b.Grow) * Farm.Crops[b.Crop].Days / f.Speed * 86400)} to the harvest",
        };
    }

    private static void FarmRacks(ImDrawListPtr dl, Site site, Farm f, float2 a, float2 b, float y)
    {
        float x = a.X + 12, r = b.X - 12;
        Txt(dl, V(x + 2, y + 8), A(Text, 220), "WHO RUNS IT", 13);
        if (Btn(dl, V(x + 112, y + 2), V(x + 228, y + 28), "2 OPTIMUS", ColRobot, f.Mode == 0)) f.SetMode(0);
        if (Btn(dl, V(x + 236, y + 2), V(x + 352, y + 28), "1 KITTEN", ColFarm, f.Mode == 1)) f.SetMode(1);
        Txt(dl, V(x + 362, y + 8), Muted, f.Mode == 0 ? "by themselves, slower" : Farm.Habitat ? "by hand, faster" : "needs a habitat", 12);
        y += 36;
        for (int k = 0; k < 4; k++)
        {
            Farm.Bed bed = f.Beds[k];
            bool planted = bed.State is Farm.BedState.Growing or Farm.BedState.Ripe or Farm.BedState.Seedlings;
            CropDef c = Farm.Crops[planted ? bed.Crop : bed.Next];
            Col col = CropCol[planted ? bed.Crop : bed.Next];
            Box(dl, V(x, y), V(r, y + 42), new Col(14, 21, 32, 235), 6);
            Box(dl, V(x, y), V(x + 5, y + 42), col, 3);
            Txt(dl, V(x + 14, y + 4), Text, $"RACK {k + 1}   {c.Name}", 13);
            string t = RackText(f, k);
            Txt(dl, V(x + 14, y + 21), bed.State == Farm.BedState.Ripe ? Good : Muted, t, 12);
            float bx = x + 236, bw = 120;
            Bar(dl, V(bx, y + 10), bw, 8, bed.State == Farm.BedState.Ripe ? 1 : bed.State == Farm.BedState.Growing ? bed.Grow : 0, col);
            Txt(dl, V(bx, y + 23), Muted, $"gives {c.Crates * Farm.CrateMeals} meals", 12);
            float2 ba = V(r - 158, y + 8), bb = V(r - 8, y + 34);
            if (Btn(dl, ba, bb, "NEXT: " + Farm.Crops[bed.Next].Name.ToUpperInvariant(), CropCol[bed.Next])) bed.Next = (bed.Next + 1) % Farm.Crops.Length;
            if (In(ba, bb)) _farmTip = (Farm.Crops[bed.Next].Name.ToUpperInvariant(), $"{Farm.Crops[bed.Next].Info}\nclick: another crop, planted after this harvest", V(r + 8, y));
            y += 46;
        }
        float hw = (r - x) / 2 - 8;
        Txt(dl, V(x + 2, y + 4), Muted, f.PipeOk ? "WATER (by pipe)" : "WATER (in bottles)", 12);
        string ws = $"{f.WaterKg:0} / {Farm.TankCap:0} kg";
        Txt(dl, V(x + hw - W(ws, 12), y + 4), Text, ws, 12);
        Bar(dl, V(x, y + 21), hw, 8, f.WaterKg / Farm.TankCap, ColWater);
        float x2 = x + hw + 16;
        Txt(dl, V(x2, y + 4), Muted, "FOOD MADE", 12);
        string fs = $"{f.Packed * Farm.CrateMeals:#,0} meals   about {f.MealsDay:0.0} a day";
        Txt(dl, V(r - W(fs, 12), y + 4), Text, fs, 12);
        string who = $"feeds {Math.Max(0, f.MealsDay / Fridges.MealsDay):0.0} kittens for good";
        Txt(dl, V(x2, y + 21), ColFood, who, 12);
    }

    private static (string t, string s, float2 at)? _farmTip;
    private static void FarmTip(ImDrawListPtr dl) { if (_farmTip is var (t, s, at)) Tip(dl, at, t, s); _farmTip = null; }

    private static void FactoryBody(ImDrawListPtr dl, Site site, RobotFactory f, float2 a, float2 b, float y)
    {
        float x = a.X + 12, r = b.X - 12;
        Caps(dl, V(x + 2, y + 8), "ORDER ROBOTS", A(Text, 220), 13, 1.2f);
        if (Btn(dl, V(x + 150, y), V(x + 200, y + 34), "-1", Bad, false, f.Ordered > f.Line.Count, 16)) f.Order(-1);
        string n = f.Ordered.ToString();
        Txt(dl, V(x + 226 - W(n, 26) / 2, y + 1), f.Ordered > 0 ? Good : Muted, n, 26);
        if (Btn(dl, V(x + 252, y), V(x + 312, y + 34), "+1", Good, false, f.CanOrder > 0, 16)) f.Order(1);
        if (Btn(dl, V(x + 320, y), V(x + 380, y + 34), "+4", Good, false, f.CanOrder > 0, 16)) f.Order(4);
        Txt(dl, V(x + 392, y + 2), Muted, f.Ordered > 0 ? "all out in about" : $"{f.Made} made so far", 12);
        if (f.Ordered > 0) Txt(dl, V(x + 392, y + 17), Text, Dur.Of(f.HoursLeft() * 3600 / Math.Max(0.1, f.Supply)), 13);
        y += 44;
        float bw = (r - x - 3 * 10) / 4;
        for (int st = 0; st < 4; st++)
        {
            float2 p = V(x + st * (bw + 10), y), q = p + V(bw, 76);
            RobotFactory.Unit? u = f.Line.FirstOrDefault(o => o.St == st);
            bool work = u is { Loaded: true };
            Box(dl, p, q, new Col(14, 21, 32, 235), 6);
            Frame(dl, p, q, u != null ? A(work ? Good : Warn, 190) : new Col(90, 112, 138, 90), 6, 1);
            Txt(dl, p + V(8, 5), Text, FactoryLayout.StationName[st], 13);
            if (u != null) Icon(dl, "robot", V(q.X - 14, p.Y + 13), 7, work ? Good : Warn);
            string line = u == null ? "free" : !work ? (u.Move < RobotFactory.MoveS ? "arriving" : "waits for parts") : u.Done >= 1 ? "waits for the next" : $"{u.Done * 100:0} %";
            Txt(dl, p + V(8, 23), Muted, line, 12);
            Bar(dl, p + V(8, 41), bw - 16, 6, u is { Loaded: true } ? u.Done : 0, Good);
            float ix = p.X + 8;
            foreach (var (it, k) in RobotFactory.Parts[st])
            {
                if (!Image(dl, PicOf(it), V(ix, p.Y + 51), V(ix + 26, p.Y + 71), 255, 3)) Icon(dl, IconOf(it), V(ix + 12, p.Y + 61), 7, ColourOf(it));
                if (k > 1) Txt(dl, V(ix + 18, p.Y + 60), Text, k.ToString(), 12);
                if (In(V(ix, p.Y + 51), V(ix + 26, p.Y + 71))) _farmTip = (Short(BaseCatalog.Of(it).Name).ToUpperInvariant(), $"{k} for each robot   -   {CountItem(it)} in stock", V(ix, q.Y + 6));
                ix += 32;
            }
            if (st == 3) Txt(dl, p + V(8, 56), Muted, "no parts", 12);
        }
        y += 84;
        int slots = f.Slots;
        Txt(dl, V(x + 2, y + 2), Muted, slots <= FactoryLayout.Docks ? $"ROBOTS: {f.Robots} of {slots}   -   a robot charging station gives room for {Factories.PerCharger} more" : $"ROBOTS: {f.Robots} of {slots}", 12);
        if (slots > FactoryLayout.Docks || f.Robots > FactoryLayout.Docks)
        {
            // more than its docks: one small robot each, green charged, its name under the mouse
            var all = Optimus.LunarOf(site.Id).ToList();
            const int perRow = 24, most = 48;
            int places = Math.Min(most, Math.Max(slots, all.Count));
            for (int k = 0; k < places; k++)
            {
                Optimus.Bot? bot = k < all.Count ? all[k] : null;
                float2 c = V(x + 12 + k % perRow * 22, y + 28 + k / perRow * 20);
                Icon(dl, "robot", c, 7, bot == null ? A(Muted, 80) : bot.Battery < 0.25 ? Warn : Good);
                if (bot != null && In(c - V(10, 9), c + V(10, 9))) _farmTip = ($"LUNAR {bot.Name}", $"{bot.Battery * 100:0} %   -   {bot.Task.ToLowerInvariant()}", c + V(-10, 14));
            }
            if (all.Count > most) Txt(dl, V(r - 70, y + 2), Text, $"+{all.Count - most} more", 12);
            return;
        }
        for (int k = 0; k < FactoryLayout.Docks; k++)
        {
            Optimus.Bot? bot = Optimus.LunarOf(site.Id).FirstOrDefault(o => o.Seat == k);
            float2 c = V(x + 14 + k * 66, y + 30);
            Icon(dl, "robot", c, 8, bot == null ? A(Muted, 80) : bot.Battery < 0.25 ? Warn : Good);
            Txt(dl, c + V(12, -8), bot == null ? A(Muted, 120) : Text, bot == null ? "-" : bot.Name, 12);
            if (bot != null) Bar(dl, c + V(12, 8), 40, 4, bot.Battery, bot.Battery < 0.25 ? Warn : Good);
        }
    }

    // ------------------------------------------------------------------ the cold store
    private static (string, Col) FridgeState(Site s)
    {
        Fridge f = Fridges.Of(s)!;
        return f.Meals <= 0 ? ("EMPTY", Warn) : f.Eaters > 0 ? ($"FEEDS {f.Eaters}", Good) : ("STOCKED", Good);
    }

    // ------------------------------------------------------------------ the robots' charging station
    private static (string, Col) ChargerState(Site s)
    {
        int n = RobotChargers.Busy(s);
        return MiningWorld.SupplyOf(s) <= 0.05 ? ("NO POWER", Bad) : n > 0 ? ($"{n} CHARGING", Good) : ("FREE", Muted);
    }

    private static string ChargerSays(Site s) => MiningWorld.SupplyOf(s) <= 0.05
        ? "No power: join its junction to the grid with a cable. Until then the robots go to their own ports."
        : $"{RobotChargers.Busy(s)} of {RobotChargers.Places} places charging, {RobotChargers.DemandW(s) * MiningWorld.SupplyOf(s) / 1000:0.0} kW from the grid.\nA robot that runs low takes the nearest free place by itself.\nIt gives the robot factories room for {Factories.PerCharger} more robots.";

    private static bool ChargerPanel(ImDrawListPtr dl, Site site, (float2 a, float2 b) cr)
    {
        const float w = 440, h = 328;
        float2 p0 = VP0;
        float x0 = cr.a.X - w - 12 >= p0.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12, y0 = Math.Clamp(cr.a.Y, p0.Y + 2, Math.Max(p0.Y + 2, p0.Y + VS.Y - h - 2));
        float2 a = Float("robcharger", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        Glass(dl, a, b, 12, Accent);
        Header(dl, a, b, "", Accent, "", "", 12, 50);
        if (!Image(dl, "bp_robot_charger", a + V(10, 8), a + V(66, 46), 255, 5)) Icon(dl, "charger", a + V(38, 28), 12, Accent);
        Caps(dl, a + V(76, 9), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        var (st, sc) = ChargerState(site);
        Txt(dl, a + V(76, 29), sc, st, 13);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _drill = 0; return true; }
        float x = a.X + 16, y = a.Y + 60, iw = w - 32;
        double sup = MiningWorld.SupplyOf(site), kw = Optimus.ChargeW * sup / 1000;
        for (int k = 0; k < RobotChargers.Places; k++)
        {
            Optimus.Bot? r = RobotChargers.At(site, k);
            Txt(dl, V(x, y), Muted, $"{k + 1}", 13);
            if (r == null) Txt(dl, V(x + 22, y), Muted, "free", 13);
            else
            {
                bool on = RobotChargers.Charging(r);
                Txt(dl, V(x + 22, y), Text, $"{(r.Lunar ? "Lunar" : "Optimus")} {r.Name}", 13);
                string t = !on ? "on its way" : sup < 0.05 ? "no power" : $"{r.Battery * 100:0} %   full in {Dur.Of((1 - r.Battery) * Optimus.Cap(r) / (kw * 1000))}";
                Txt(dl, V(x + iw - W(t, 12), y), on ? Good : Muted, t, 12);
                Bar(dl, V(x + 22, y + 20), iw - 22, 7, r.Battery, r.Battery < 0.3 ? Warn : Good);
            }
            y += 40;
        }
        y += 4;
        foreach (string l in ChargerSays(site).Split('\n').SelectMany(l => Wrap(l, iw))) { Txt(dl, V(x, y), Muted, l, 12); y += 17; }
        return In(a, b);
    }

    private static string FridgeSays(Fridge f) => f.Meals <= 0 ? "Empty: a hydroponic farm fills it. The Optimus bring the cases." : f.Eaters > 0 ? $"Lasts {Dur.Of(f.DaysLeft * 86400)} for {f.Eaters} kitten(s)." : "Nobody within 5 km is eating from it.";

    /// <summary>What is grown against what is eaten, a day: why a store empties with the farm at full work.</summary>
    private static (string text, bool enough) FoodRate(Site site, Fridge f)
    {
        double made = Sites.Where(s => s.Body == site.Body && s.Complete && !s.Demolish && (s.Origin - site.Origin).Length() < Fridge.RangeM).Sum(s => Farms.Of(s)?.MealsDay ?? 0);
        double eaten = f.LastEaters * Fridges.MealsDay;
        return eaten <= 0 ? ($"The farms make about {made:0} meals a day.", true)
            : ($"Farms make about {made:0} a day, {f.LastEaters} kitten(s) eat {eaten:0}{(made < eaten ? ": build another farm." : ".")}", made >= eaten);
    }

    private static bool FridgePanel(ImDrawListPtr dl, Site site, Fridge f, (float2 a, float2 b) cr)
    {
        var who = f.Who.OrderBy(o => o.m).Take(6).ToList();
        const float w = 440;
        float h = 204 + Math.Max(1, who.Count) * 19;
        float2 p0 = VP0;
        float x0 = cr.a.X - w - 12 >= p0.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12, y0 = Math.Clamp(cr.a.Y, p0.Y + 2, Math.Max(p0.Y + 2, p0.Y + VS.Y - h - 2));
        float2 a = Float("fridge", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        Glass(dl, a, b, 12, ColFood);
        Header(dl, a, b, "", ColFood, "", "", 12, 50);
        if (!Image(dl, "bp_fridge", a + V(10, 8), a + V(66, 46), 255, 5)) Icon(dl, "crate", a + V(38, 28), 12, ColFood);
        Caps(dl, a + V(76, 9), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        var (st, sc) = FridgeState(site);
        Txt(dl, a + V(76, 29), sc, st, 13);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _drill = 0; return true; }
        float x = a.X + 16, y = a.Y + 60, iw = w - 32;
        Txt(dl, V(x, y), Muted, "MEALS", 12);
        string ms = $"{f.Meals:#,0} / {Fridge.CapMeals:#,0}";
        Txt(dl, V(x + iw - W(ms, 13), y - 1), Text, ms, 13);
        Bar(dl, V(x, y + 18), iw, 10, f.Meals / Fridge.CapMeals, ColFood);
        y += 36;
        Txt(dl, V(x, y), Text, FridgeSays(f), 13);
        Txt(dl, V(x, y + 19), Muted, $"{f.In:#,0} meals came in, {f.Eaten:#,0} eaten. A kitten eats 3 a day.", 12);
        var (rate, enough) = FoodRate(site, f);
        Txt(dl, V(x, y + 37), enough ? Muted : Warn, rate, 12);
        y += 64;
        Txt(dl, V(x, y), Muted, "EATING FROM IT NOW (up to 5 km)", 12);
        y += 19;
        if (who.Count == 0) Txt(dl, V(x, y), Muted, "nobody", 13);
        foreach (var (name, n, m) in who)
        {
            Icon(dl, "crew", V(x + 7, y + 8), 6, Good);
            Txt(dl, V(x + 20, y), Text, $"{(name.Length > 34 ? name[..33] + "." : name)}{(n > 1 ? $"   {n} kittens" : "")}", 13);
            string d = m >= 1000 ? $"{m / 1000:0.0} km" : $"{m:0} m";
            Txt(dl, V(x + iw - W(d, 12), y), Muted, d, 12);
            y += 19;
        }
        return In(a, b);
    }
}
