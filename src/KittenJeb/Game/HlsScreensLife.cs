using System;
using Brutal.ImGuiApi;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static partial class HlsScreens
{
    // ------------------------------------------------------------------ LIFE (user 12-13: life support on the cabin's touch screens)

    /// <summary>The crew's life support: how long it lasts and what limits it, every store, and the ECLSS systems with their
    /// switches (touch: on / off). Numbers from KSA's own life support (LifeStatus), recycling included.</summary>
    private static void Life()
    {
        LifeStatus.Read(_host);
        if (!LifeStatus.LsEnabled) { TextMid(500, 260, 22, "LIFE SUPPORT IS OFF IN THIS GAME'S RULES", GreyC, 0); return; }
        if (!LifeStatus.Has) { TextMid(500, 260, 22, "NO HABITAT ON THIS VEHICLE", GreyC, 0); return; }
        const double Scale = 86400.0 * 200;   // a bar is full at 200 days (the HLS's food)

        // outlook
        Card(16, 58, 310, 204, "CREW OUTLOOK");
        int k = LifeStatus.Kittens;
        if (k > 0)
        {
            double w = LifeStatus.WorstS;
            int lv = LifeStatus.Level(w);
            ImColor8 c = lv == 2 ? RedC : lv == 1 ? AmberC : GreenC;
            string big = LifeStatus.Span(w);
            Text(30, 96, big.Length > 9 ? 34 : 44, big, c);
            Text(30, 150, 15, "LIMITED BY " + (LifeStatus.Limit == "" ? "-" : LifeStatus.Limit), GreyC);
        }
        else Text(30, 100, 30, "NO CREW", GreyC);
        Text(30, 184, 16, F($"{k} KITTENS / {LifeStatus.Seats} SEATS"), WhiteC);
        Text(30, 208, 14, LifeStatus.Outside == OutsideAir.Breathable ? "OUTSIDE AIR: BREATHABLE" : "OUTSIDE AIR: NONE", GreyC);
        Text(30, 230, 14, F($"{LifeStatus.Zones} HABITAT ZONE{(LifeStatus.Zones == 1 ? "" : "S")}"), GreyC);

        // stores
        Card(336, 58, 648, 204, "STORES");
        float[] col = { 352, 520, 680, 800 };
        Text(col[0], 92, 13, "SUPPLY", GreyC); Text(col[1], 92, 13, "ON BOARD", GreyC); Text(col[2], 92, 13, "LASTS", GreyC);
        void Row(float y, string name, string amount, double s, bool shortNow)
        {
            int lv = shortNow ? 2 : k > 0 ? LifeStatus.Level(s) : 0;
            ImColor8 c = lv == 2 ? RedC : lv == 1 ? AmberC : GreenC;
            Text(col[0], y, 17, name, WhiteC);
            Text(col[1], y, 17, amount, WhiteC);
            Text(col[2], y, 17, shortNow ? "SHORT" : k > 0 ? LifeStatus.Span(s) : "-", k > 0 ? c : GreyC);
            Bar(col[3], y + 5, 168, 10, k > 0 ? Math.Clamp(s / Scale, 0, 1) : 0, c);
        }
        Row(118, "OXYGEN", F($"{LifeStatus.AirKg:0} KG"), LifeStatus.AirS, LifeStatus.AirShort);
        Row(152, "WATER", F($"{LifeStatus.WaterKg:0} KG"), LifeStatus.WaterS, LifeStatus.WaterShort);
        Row(186, "FOOD", F($"{LifeStatus.Meals} MEALS"), LifeStatus.FoodS, LifeStatus.FoodShort);
        Row(220, "CO2", F($"{LifeStatus.Canisters} CANISTERS"), LifeStatus.ScrubS, LifeStatus.ScrubShort);

        // systems
        Card(16, 272, 968, 206, "ECLSS SYSTEMS");
        float[] sc = { 34, 260, 610, 720 };
        Text(sc[0], 312, 13, "SYSTEM", GreyC); Text(sc[1], 312, 13, "WHAT IT DOES", GreyC); Text(sc[2], 312, 13, "POWER", GreyC); Text(sc[3], 312, 13, "STATUS", GreyC);
        int row = 0;
        foreach (var s in LifeStatus.Systems)
        {
            float y = 336 + row * 40;
            if (y > 440) break;
            string st = s.Running ? "RUNNING" : s.On ? "NO POWER" : "OFF";
            ImColor8 c = s.Running ? GreenC : s.On ? RedC : AmberC;
            Text(sc[0], y, 17, s.Name, WhiteC);
            Text(sc[1], y + 2, 13, Fit(s.What, 13, 340), GreyC);
            Text(sc[2], y, 17, s.Running ? Watts2(s.W) : "0 W", s.Running ? WhiteC : GreyC);
            Text(sc[3], y, 17, st, c);
            if (Button(860, y - 8, 108, 32, s.On ? "TURN OFF" : "TURN ON", true, s.On))
            {
                LifeStatus.Toggle(s);
                Toast(F($"{s.Name.ToLowerInvariant()}: {(s.On ? "off - the stores take over" : "on")}"));
            }
            row++;
        }
        if (row == 0) TextMid(500, 380, 18, "NO RECYCLING: STORES ONLY", GreyC, 0);
        else Text(sc[0], 458, 14, F($"TOTAL {Watts2(LifeStatus.SystemsW)}   OFF OR WITHOUT POWER: THE STORES AND CANISTERS TAKE OVER"), GreyC);
        ClipAll();
    }

    /// <summary>The life-support station's own screen on the CO2 scrubber cabinet (airlock deck, 12-13): only LIFE, compact
    /// (VW x 571 virtual px), touch to switch the systems; the four buttons beside it do the same (HlsInteract).</summary>
    private static void DrawLifePanel()
    {
        Vehicle v = _host;
        LifeStatus.Read(v);
        float H = _vh;
        ClipAll();
        Fill(0, 0, VW, H, BgC);
        TextMid(24, 34, 30, "LIFE SUPPORT", WhiteC);
        int k = LifeStatus.Kittens;
        if (!LifeStatus.LsEnabled || !LifeStatus.Has)
        {
            TextMid(500, H / 2, 30, LifeStatus.LsEnabled ? "NO HABITAT" : "LIFE SUPPORT OFF (GAME RULES)", GreyC, 0);
            return;
        }
        if (k > 0)
        {
            int lv = LifeStatus.Level(LifeStatus.WorstS);
            TextMid(VW - 24, 34, 30, LifeStatus.Span(LifeStatus.WorstS), lv == 2 ? RedC : lv == 1 ? AmberC : GreenC, 1);
        }
        else TextMid(VW - 24, 34, 26, "NO CREW", GreyC, 1);
        Line(0, 66, VW, 66, RuleC, 2);
        const double Scale = 86400.0 * 200;
        void Row(float y, string name, string amount, double s, bool sh)
        {
            int lv = sh ? 2 : k > 0 ? LifeStatus.Level(s) : 0;
            ImColor8 c = lv == 2 ? RedC : lv == 1 ? AmberC : GreenC;
            Text(24, y, 26, name, WhiteC);
            Text(230, y, 26, amount, WhiteC);
            Text(520, y, 26, sh ? "SHORT" : k > 0 ? LifeStatus.Span(s) : "-", k > 0 ? c : GreyC);
            Bar(760, y + 8, 216, 14, k > 0 ? Math.Clamp(s / Scale, 0, 1) : 0, c);
        }
        Row(80, "OXYGEN", F($"{LifeStatus.AirKg:0} KG"), LifeStatus.AirS, LifeStatus.AirShort);
        Row(122, "WATER", F($"{LifeStatus.WaterKg:0} KG"), LifeStatus.WaterS, LifeStatus.WaterShort);
        Row(164, "FOOD", F($"{LifeStatus.Meals} MEALS"), LifeStatus.FoodS, LifeStatus.FoodShort);
        Row(206, "CO2", F($"{LifeStatus.Canisters} CANISTERS"), LifeStatus.ScrubS, LifeStatus.ScrubShort);
        Line(0, 252, VW, 252, RuleC, 2);
        int row = 0;
        foreach (var s in LifeStatus.Systems)
        {
            float y = 268 + row * 74;
            if (y > H - 120) break;
            string st = s.Running ? "RUNNING  " + Watts2(s.W) : s.On ? "NO POWER" : "OFF";
            ImColor8 c = s.Running ? GreenC : s.On ? RedC : AmberC;
            Fill(16, y, VW - 32, 64, CardC);
            Fill(16, y, 6, 64, c);
            Text(36, y + 18, 26, s.Name, WhiteC);
            Text(36, y + 46, 16, Fit(s.What, 16, 560), GreyC);
            Text(640, y + 22, 24, st, c);
            if (Button(830, y + 8, 150, 48, s.On ? "TURN OFF" : "TURN ON", true, s.On))
            {
                LifeStatus.Toggle(s);
                LifeStatus.Msg = s.Name + (s.On ? ": OFF" : ": ON"); LifeStatus.MsgAt = KsaBridge.Now;
            }
            row++;
        }
        if (row == 0) TextMid(500, 360, 24, "NO RECYCLING: STORES ONLY", GreyC, 0);
        float fy = H - 34;
        if (LifeStatus.Msg != "" && KsaBridge.Now - LifeStatus.MsgAt < 4) TextMid(500, fy, 22, Fit(LifeStatus.Msg, 22, VW - 40), AmberC, 0);
        else TextMid(500, fy, 18, "BUTTONS ON THE LEFT:  ALL OFF  |  O2  |  WATER  |  CO2", GreyC, 0);
        ClipAll();
    }
}
