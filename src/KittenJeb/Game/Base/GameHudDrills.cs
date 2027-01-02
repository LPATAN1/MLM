using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The drills and the water splitter in the game HUD (user 12-23: "un simple menú (de nuestro estilo) que tenga un slider del 0 %-100 %"):
/// their rows in the colony panel, and a panel each. The drill's: the material it works for, the slider, and what every material gives at that
/// setting against the ground as it is - unknown until the core of its hole has been studied.</summary>
internal static partial class GameHud
{
    private static int _drill, _drillWas;
    private static readonly Col ColDrill = new(236, 150, 60), ColWater = new(90, 190, 255), ColO2 = new(120, 200, 255), ColH2 = new(255, 120, 110);

    private static List<Site> DrillRows() => Sites.Where(s => MarsBase.MarsWorks.Ready(s) || s.Complete && (Drills.IsDrill(s.Bp.Id) || s.Bp.Id is "splitter" or "fridge" or "mars_plant" or "mars_sqd" or RobotChargers.BpId || Warehouse.IsStore(s))).OrderBy(s => Warehouse.IsStore(s) ? 2 : s.Bp.Id == "splitter" ? 1 : 0).ThenBy(s => s.Id).ToList();
    private static float DrillsH(int n) => n > 0 ? 30 + n * 48 + 10 : 0;

    private static (string, Col) DrillState(Site s)
    {
        if (Warehouse.IsStore(s)) return StoreState(s);
        if (MarsBase.MarsWorks.Is(s)) return MarsState(s);
        if (s.Bp.Id == "fridge") return FridgeState(s);
        if (RobotChargers.Is(s)) return ChargerState(s);
        if (Drills.Of(s) is Drills.Drill d)
            return !d.On ? ("STOPPED", Muted) : d.Running ? ("DRILLING", Good) : MiningWorld.SupplyOf(s) <= 0.03 ? ("NO POWER", Bad) : ("BIN FULL", Warn);
        Drills.Splitter p = Drills.SplitterOf(s)!;
        return !p.On ? ("STOPPED", Muted) : p.RateKgH > 0.01 ? ("SPLITTING", Good) : MiningWorld.SupplyOf(s) <= 0.03 ? ("NO POWER", Bad) : p.Stuck ? ("TANK FULL", Warn) : ("NO WATER", Warn);
    }

    /// <summary>The colony panel's section: a row for each, its bin (or its two gases) as bars; a click opens its panel.</summary>
    private static bool DrillsSection(ImDrawListPtr dl, float x0, ref float y, float w, float tipX, List<Site> rows)
    {
        float h = 30 + rows.Count * 48;
        Glass(dl, V(x0, y), V(x0 + w, y + h), 10, ColDrill);
        Header(dl, V(x0, y), V(x0 + w, y + h), rows.All(MarsBase.MarsWorks.Is) ? "PROPELLANT" : rows.All(Warehouse.IsStore) ? "COLONY STORE" : rows.Any(Warehouse.IsStore) ? "DRILLS, WATER, STORE" : rows.All(r => Drills.IsDrill(r.Bp.Id) || r.Bp.Id == "splitter") ? "DRILLS AND WATER" : "SYSTEMS", ColDrill, "mine", rows.All(Warehouse.IsStore) ? "" : $"{rows.Count(r => !Warehouse.IsStore(r) && DrillState(r).Item2 == Good)}/{rows.Count(r => !Warehouse.IsStore(r))} running");
        bool over = In(V(x0, y), V(x0 + w, y + h));
        float yy = y + 30;
        foreach (Site s in rows)
        {
            float2 a = V(x0 + 8, yy), b = V(x0 + w - 8, yy + 42);
            bool hov = In(a, b);
            CutFill(dl, a, b, 6, hov ? new Col(32, 46, 64, 242) : new Col(13, 20, 31, 232));
            float2 ia = a + V(5, 4), ib = ia + V(46, 34);
            if (!Image(dl, "bp_" + s.Bp.Id, ia, ib, 255, 4)) Icon(dl, "mine", (ia + ib) * 0.5f, 10, ColDrill);
            var (st, col) = DrillState(s);
            Txt(dl, V(a.X + 58, a.Y + 4), Text, s.Name, 13);
            Pill(dl, V(b.X - W(st) - 22, a.Y + 3), st, col);
            float bw = (b.X - a.X - 58 - 14) / 2 - 3;
            string tip;
            if (Warehouse.IsStore(s))
            {
                Txt(dl, V(a.X + 58, a.Y + 23), Muted, $"{StoreTotal():#,0} items   -   {(Warehouse.Mode == Warehouse.Stow.Off ? "stockpiles stay up" : BaseJobs.Stowing > 0 ? $"{BaseJobs.Stowing} carrying down" : "carrying down: on")}", 12);
                tip = $"{Warehouse.Of(s).Status}\n{StowSays[(int)Warehouse.Mode]}";
            }
            else if (MarsBase.MarsWorks.Is(s)) tip = MarsRow(dl, s, a, bw);
            else if (Fridges.Of(s) is Fridge cold)
            {
                Bar(dl, V(a.X + 58, a.Y + 29), 2 * bw + 6, 6, cold.Meals / Fridge.CapMeals, ColFood);
                tip = $"{cold.Meals:#,0} / {Fridge.CapMeals:#,0} meals\n{FridgeSays(cold)}";
            }
            else if (RobotChargers.Is(s))
            {
                float q = (2 * bw + 6 - 9) / 4;
                for (int k = 0; k < RobotChargers.Places; k++) Bar(dl, V(a.X + 58 + k * (q + 3), a.Y + 29), q, 6, RobotChargers.At(s, k)?.Battery ?? 0, Good);
                tip = ChargerSays(s);
            }
            else if (Drills.Of(s) is Drills.Drill d)
            {
                bool t2 = Drills.IsT2(s);
                Bar(dl, V(a.X + 58, a.Y + 29), bw, 6, d.BinKg / Drills.BinCap(t2), ColDrill);
                Bar(dl, V(a.X + 64 + bw, a.Y + 29), bw, 6, d.WaterKg / Drills.WaterCap(t2), ColWater);
                tip = $"{d.Status}\nbin {d.BinKg:#,0} / {Drills.BinCap(t2):#,0} kg   -   water {d.WaterKg:0} / {Drills.WaterCap(t2):0} kg";
            }
            else
            {
                Drills.Splitter p = Drills.SplitterOf(s)!;
                Bar(dl, V(a.X + 58, a.Y + 29), bw, 6, p.O2Kg / Drills.Splitter.O2Cap, ColO2);
                Bar(dl, V(a.X + 64 + bw, a.Y + 29), bw, 6, p.H2Kg / Drills.Splitter.H2Cap, ColH2);
                tip = $"{p.Status}\noxygen {p.O2Kg:0} / {Drills.Splitter.O2Cap:0} kg   -   hydrogen {p.H2Kg:0.0} / {Drills.Splitter.H2Cap:0} kg";
            }
            if (hov) Tip(dl, V(tipX, yy), s.Name.ToUpperInvariant(), string.Join("\n", tip.Split('\n').SelectMany(l => Wrap(l, 280))) + "\nclick: its panel");
            if (hov && _click) _drill = _drill == s.Id ? 0 : s.Id;
            if (_drill == s.Id) CutEdge(dl, a, b, 6, Accent, 2);
            yy += 48;
        }
        y += h + 10;
        return over;
    }

    // ------------------------------------------------------------------ the slider
    private static string _slide = "";

    /// <summary>A 0-1 slider: click or drag anywhere on it; it steps by 1 %. True while it is held.</summary>
    private static bool Slider(ImDrawListPtr dl, string id, float2 a, float w, ref double v, Col col, bool enabled)
    {
        float2 b = V(a.X + w, a.Y + 26);
        bool hov = In(a - V(8, 0), b + V(8, 0));
        if (hov) _onBtn = true;
        if (enabled && hov && Clickable) _slide = id;
        if (_slide == id && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) _slide = "";
        bool held = _slide == id;
        if (held) { _onBtn = true; v = Math.Round(Math.Clamp((_mouse.X - a.X) / w, 0, 1), 2); }
        float cy = a.Y + 13, kx = a.X + (float)v * w;
        Box(dl, V(a.X, cy - 5), V(b.X, cy + 5), new Col(8, 13, 20, 255), 5);
        GradR(dl, V(a.X, cy - 5), V(Math.Max(a.X + 6, kx), cy + 5), A(col, 235), A(col, 150), 5);
        Frame(dl, V(a.X, cy - 5), V(b.X, cy + 5), new Col(90, 112, 138, 170), 5, 1);
        for (int i = 0; i <= 10; i++) dl.AddLine(V(a.X + w * i / 10, cy + 8), V(a.X + w * i / 10, cy + (i % 5 == 0 ? 14 : 11)), A(Muted, 170), 1);
        dl.AddCircleFilled(V(kx, cy), held ? 12 : 10.5f, new Col(12, 18, 27, 255), 24);
        dl.AddCircleFilled(V(kx, cy), held ? 9 : 7.5f, enabled ? held || hov ? Lighter(col) : col : Muted, 24);
        dl.AddCircle(V(kx, cy), held ? 12 : 10.5f, new Col(230, 238, 246, 220), 24, 1.6f);
        return held;
    }

    private static readonly (Mat m, string name, Item pic, Col col)[] Mats =
    {
        (Mat.Iron, "IRON", Item.IngotFe, new Col(214, 132, 92)), (Mat.Titanium, "TITANIUM", Item.IngotTi, new Col(170, 184, 220)),
        (Mat.Aluminium, "ALUMINIUM + SILICON", Item.IngotAl, new Col(200, 214, 226)), (Mat.Water, "WATER", Item.WaterBottle, new Col(90, 190, 255)),
    };

    private static string KgH(double k) => k >= 1000 ? $"{k / 1000:0.00} t/h" : k >= 10 ? $"{k:0} kg/h" : $"{k:0.0} kg/h";

    private static bool DrillPanel(IGameViewport vp, ImDrawListPtr dl)
    {
        // one side panel at a time: the one opened last stays
        if (_drill != 0 && (_machine != 0 || _tank != 0 || _reactor != 0))
        {
            if (_drill != _drillWas) _machine = _tank = _reactor = 0;
            else _drill = 0;
        }
        _drillWas = _drill;
        if (_drill == 0) return false;
        Site? site = Sites.FirstOrDefault(x => x.Id == _drill);
        if (site == null || !Rects.TryGetValue(PColony, out var cr)) { _drill = 0; return false; }
        if (_free && ImGui.IsKeyPressed(ImGuiKey.Escape)) { _drill = 0; return false; }
        if (MarsBase.MarsWorks.Is(site)) return MarsPanel(dl, site, (cr.a, cr.b));
        if (Warehouse.IsStore(site) && site.Complete) return StorePanel(dl, site, (cr.a, cr.b));
        if (Fridges.Of(site) is Fridge fr) return FridgePanel(dl, site, fr, (cr.a, cr.b));
        if (RobotChargers.Is(site)) return ChargerPanel(dl, site, (cr.a, cr.b));
        if (Drills.SplitterOf(site) is Drills.Splitter sp) return SplitterPanel(dl, site, sp, (cr.a, cr.b));
        if (Drills.Of(site) is not Drills.Drill d) { _drill = 0; return false; }

        const float w = 560, h = 470;
        float2 p0 = VP0;
        float x0 = cr.a.X - w - 12 >= p0.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12, y0 = Math.Clamp(cr.a.Y, p0.Y + 2, Math.Max(p0.Y + 2, p0.Y + VS.Y - h - 2));
        float2 a = Float("drill", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        Glass(dl, a, b, 12, ColDrill);
        Header(dl, a, b, "", ColDrill, "", "", 12, 50);
        bool over = In(a, b), t2 = Drills.IsT2(site);
        Drills.Spot? core = Drills.ById(d.SpotId);
        bool known = core == null || core.Studied;
        if (!Image(dl, "bp_" + site.Bp.Id, a + V(10, 8), a + V(66, 46), 255, 5)) Icon(dl, "mine", a + V(38, 28), 12, ColDrill);
        Caps(dl, a + V(76, 9), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        Txt(dl, a + V(76, 29), known ? Good : Warn, known ? $"on {core?.Name ?? "its hole"}: core studied" : $"on {core!.Name}: core NOT studied, its numbers are unknown", 13);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _drill = 0; return true; }
        if (Btn(dl, V(b.X - 126, a.Y + 12), V(b.X - 48, a.Y + 36), d.On ? "RUNNING" : "STOPPED", d.On ? Good : Bad, d.On)) d.On = !d.On;
        float x = a.X + 16, y = a.Y + 57, iw = w - 32;
        var (_, stc) = DrillState(site);
        string line = Wrap(d.Status, iw).FirstOrDefault() ?? "";
        Txt(dl, V(x, y), stc, line, 13);
        y += 21;
        // its bin and its water tank
        float hw = iw / 2 - 8;
        Txt(dl, V(x, y), Muted, "ORE BIN", 12);
        string bs = $"{d.BinKg:#,0} / {Drills.BinCap(t2):#,0} kg";
        Txt(dl, V(x + hw - W(bs, 12), y), Text, bs, 12);
        Bar(dl, V(x, y + 17), hw, 8, d.BinKg / Drills.BinCap(t2), ColDrill);
        float x2 = x + hw + 16;
        Txt(dl, V(x2, y), Muted, "WATER TANK", 12);
        string wsT = $"{d.WaterKg:0} / {Drills.WaterCap(t2):#,0} kg";
        Txt(dl, V(x2 + hw - W(wsT, 12), y), Text, wsT, 12);
        Bar(dl, V(x2, y + 17), hw, 8, d.WaterKg / Drills.WaterCap(t2), ColWater);
        y += 36;
        // the material it works for
        Caps(dl, V(x, y), "MATERIAL TO FAVOUR", A(Text, 220), 13, 1.2f);
        y += 20;
        float[] bws = { 92, 116, 206, 92 };
        float bx = x;
        Comp c = core?.C ?? default;
        for (int i = 0; i < 4; i++)
        {
            var (m, nm, _, col) = Mats[i];
            bool none = known && m == Mat.Water && Drills.Yield(c, t2, Mat.Water, 0).H2O <= 0;
            if (Btn(dl, V(bx, y), V(bx + bws[i], y + 28), none ? "NO ICE" : nm, col, d.Boost == m, !none, 13)) d.Boost = m;
            bx += bws[i] + 7;
        }
        y += 38;
        var bm = Mats.First(q => q.m == d.Boost);
        double s = d.Slider;
        if (Slider(dl, "drill" + site.Id, V(x + 4, y), iw - 78, ref s, bm.col, true)) d.Slider = s;
        string pct = $"{d.Slider * 100:0} %";
        Txt(dl, V(b.X - 16 - W(pct, 22), y + 1), bm.col, pct, 22);
        y += 34;
        // what it gives: every material now, against the ground as it is
        Drills.Mix now = Drills.MixOf(site, d), zero = Drills.Yield(c, t2, d.Boost, 0);
        float cS = x + 262, cK = x + 372, cD = x + iw - 6;
        Txt(dl, V(x + 26, y), Muted, "IN THE ORE", 12);
        Txt(dl, V(cS - W("SHARE", 12), y), Muted, "SHARE", 12);
        Txt(dl, V(cK - W("AT FULL POWER", 12) + 12, y), Muted, "AT FULL POWER", 12);
        Txt(dl, V(cD - W("AGAINST 0 %", 12), y), Muted, "AGAINST 0 %", 12);
        y += 18;
        foreach (var (m, nm, pic, col) in Mats)
        {
            bool on = d.Boost == m;
            if (on) Box(dl, V(x - 4, y - 2), V(x + iw + 4, y + 20), A(col, 34), 5);
            ItemPic(dl, pic, V(x + 9, y + 9), 9);
            Txt(dl, V(x + 26, y + 1), on ? Lighter(col) : Text, nm, 13);
            string sh = known ? $"{now.Of(m) * 100:0.0} %" : "?", kg = known ? KgH(now.Metal(m)) : "?";
            double k0 = zero.Metal(m), dk = now.Metal(m) - k0;
            string df = !known ? "?" : k0 <= 0 || Math.Abs(dk) < 0.05 ? "=" : $"{(dk > 0 ? "+" : "")}{dk / k0 * 100:0} %";
            Txt(dl, V(cS - W(sh, 14), y), Text, sh, 14);
            Txt(dl, V(cK - W(kg, 14) + 12, y), Text, kg, 14);
            Txt(dl, V(cD - W(df, 14), y), df == "=" || !known ? Muted : dk > 0 ? Good : Bad, df, 14);
            y += 23;
        }
        // the next step: what it would give and what it would cost
        string next;
        if (!known) next = "Study its core in a habitat or the science module to see the numbers.";
        else if (d.Slider >= 0.995) next = "At the top: nothing more to gain.";
        else
        {
            double s1 = Math.Min(1, d.Slider + 0.1);
            Drills.Mix n = Drills.Yield(c, t2, d.Boost, s1);
            double gain = n.Metal(d.Boost) - now.Metal(d.Boost), lost = Mats.Where(q => q.m != d.Boost).Sum(q => now.Metal(q.m) - n.Metal(q.m));
            next = $"Next +10 %: {KgH(gain)} more {bm.name.ToLowerInvariant()}, {KgH(lost)} less of the rest.";
        }
        Txt(dl, V(x, y + 3), known ? A(Text, 225) : Warn, next, 13);
        y += 28;
        dl.AddLine(V(x, y), V(x + iw, y), new Col(255, 255, 255, 30), 1);
        y += 8;
        over |= DispRow(dl, site, d.Water, "WATER BOTTLES", ColWater, x, y, iw, BaseFluids.PortConnected(site, 0) ? $"pipe: {KgH(d.PipeKgH)}" : "no pipe on its outlet");
        return over;
    }

    /// <summary>A dispenser's row: how many it is filling, one more, five more, AUTO, none.</summary>
    private static bool DispRow(ImDrawListPtr dl, Site site, Drills.Disp q, string title, Col col, float x, float y, float w, string note)
    {
        ItemPic(dl, q.Bottle, V(x + 12, y + 16), 12);
        Txt(dl, V(x + 32, y), Text, title, 13);
        int ready = site.Slots.Where(z => z.Item == q.Bottle).Sum(z => z.Count);
        double per = Drills.KgOf(q.Bottle);
        string st = q.Fill > 0 ? $"filling {q.Fill * 100:0} %{(q.Want > 1 ? $", {q.Want} to go" : "")}" : q.Want > 0 || q.Auto ? Drills.StoreOf(site, q.Bottle) < per ? $"waiting for {per:0.#} kg" : ready > 0 ? "its place is full" : "starting" : $"{per:0.#} kg each";
        Txt(dl, V(x + 32, y + 17), Muted, $"{st}, {ready} ready   -   {note}", 12);
        float bx = x + w - 4 * 58;
        if (Btn(dl, V(bx, y + 1), V(bx + 52, y + 29), "+1", col, false, true, 13)) q.Want = Math.Min(99, q.Want + 1);
        if (Btn(dl, V(bx + 58, y + 1), V(bx + 110, y + 29), "+5", col, false, true, 13)) q.Want = Math.Min(99, q.Want + 5);
        if (Btn(dl, V(bx + 116, y + 1), V(bx + 168, y + 29), "AUTO", col, q.Auto, true, 13)) q.Auto = !q.Auto;
        if (Btn(dl, V(bx + 174, y + 1), V(bx + 232, y + 29), "NONE", Muted, false, q.Want > 0 || q.Auto, 13)) { q.Want = 0; q.Auto = false; }
        return false;
    }

    private static bool SplitterPanel(ImDrawListPtr dl, Site site, Drills.Splitter p, (float2 a, float2 b) cr)
    {
        const float w = 560, h = 372;
        float2 p0 = VP0;
        float x0 = cr.a.X - w - 12 >= p0.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12, y0 = Math.Clamp(cr.a.Y, p0.Y + 2, Math.Max(p0.Y + 2, p0.Y + VS.Y - h - 2));
        float2 a = Float("drill", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        Glass(dl, a, b, 12, ColWater);
        Header(dl, a, b, "", ColWater, "", "", 12, 50);
        bool over = In(a, b);
        if (!Image(dl, "bp_splitter", a + V(10, 8), a + V(66, 46), 255, 5)) Icon(dl, "drop", a + V(38, 28), 12, ColWater);
        Caps(dl, a + V(76, 9), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        Txt(dl, a + V(76, 29), Muted, "water in, liquid oxygen and liquid hydrogen out", 13);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _drill = 0; return true; }
        if (Btn(dl, V(b.X - 126, a.Y + 12), V(b.X - 48, a.Y + 36), p.On ? "RUNNING" : "STOPPED", p.On ? Good : Bad, p.On)) p.On = !p.On;
        float x = a.X + 16, y = a.Y + 57, iw = w - 32;
        Txt(dl, V(x, y), DrillState(site).Item2, Wrap(p.Status, iw).FirstOrDefault() ?? "", 13);
        y += 24;
        float tw = (iw - 32) / 3;
        (string t, double kg, double cap, Col col, string flow)[] tanks =
        {
            ("WATER IN", p.FeedKg, Drills.Splitter.FeedCap, ColWater, BaseFluids.PortConnected(site, 0) ? "piped" : "no pipe"),
            ("OXYGEN", p.O2Kg, Drills.Splitter.O2Cap, ColO2, BaseFluids.PortConnected(site, 1) ? "piped out" : "no pipe"),
            ("HYDROGEN", p.H2Kg, Drills.Splitter.H2Cap, ColH2, BaseFluids.PortConnected(site, 2) ? "piped out" : "no pipe"),
        };
        for (int i = 0; i < 3; i++)
        {
            float tx = x + i * (tw + 16);
            var t = tanks[i];
            Txt(dl, V(tx, y), t.col, t.t, 13);
            Txt(dl, V(tx + tw - W(t.flow, 12), y + 1), t.flow == "no pipe" ? Muted : Good, t.flow, 12);
            Bar(dl, V(tx, y + 19), tw, 9, t.kg / t.cap, t.col);
            string amount = $"{t.kg:0.#} / {t.cap:0} kg";
            Txt(dl, V(tx, y + 32), Text, amount, 12);
            string rate = i == 0 ? $"-{p.RateKgH:0.0} kg/h" : $"+{p.RateKgH * (i == 1 ? Drills.O2Share : Drills.H2Share):0.0} kg/h";
            Txt(dl, V(tx + tw - W(rate, 12), y + 32), Muted, rate, 12);
        }
        y += 58;
        Txt(dl, V(x, y + 6), A(Text, 220), "SPEED", 13);
        for (int i = 0; i < 3; i++)
        {
            var (nm, kgH, pw) = Drills.Splitter.Modes[i];
            float bx = x + 58 + i * 122;
            if (Btn(dl, V(bx, y), V(bx + 116, y + 28), $"{nm}  {pw / 1000:0} kW", ColWater, p.Mode == i, true, 13)) p.Mode = i;
            if (In(V(bx, y), V(bx + 116, y + 28))) Tip(dl, V(bx, y + 34), nm, $"{kgH:0} kg of water an hour:\n{kgH * Drills.O2Share:0.0} kg oxygen, {kgH * Drills.H2Share:0.0} kg hydrogen");
        }
        float vx = x + iw - 96;
        if (Btn(dl, V(vx, y), V(vx + 96, y + 28), p.Vent ? "VENTS" : "NO VENT", p.Vent ? Warn : Muted, p.Vent, true, 13)) p.Vent = !p.Vent;
        if (In(V(vx, y), V(vx + 96, y + 28))) Tip(dl, V(vx - 120, y + 34), "WHEN ONE TANK IS FULL", "NO VENT: it stops, nothing is lost\nVENTS: the full one is let out and it goes on");
        y += 40;
        dl.AddLine(V(x, y), V(x + iw, y), new Col(255, 255, 255, 30), 1);
        y += 10;
        string[] ti = { "WATER BOTTLES", "OXYGEN BOTTLES", "HYDROGEN BOTTLES" };
        for (int i = 0; i < 3; i++) { DispRow(dl, site, p.Disps[i], ti[i], tanks[i].col, x, y, iw, $"{p.Disps[i].Filled} filled"); y += 40; }
        return over;
    }
}
