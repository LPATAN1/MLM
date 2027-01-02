using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.MarsBase;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The fuel farm's panel (431): its tanks, its power, and the works as a drawing: what goes from where to where, moving while it moves, each with its kilos an hour.</summary>
internal static partial class GameHud
{
    private static readonly Col ColCo2 = new(190, 176, 160), ColFarmWater = new(96, 176, 255), ColFarmH2 = new(240, 96, 96), ColSteam = new(226, 232, 240), ColHot = new(255, 138, 48);

    private static bool FarmBody(ImDrawListPtr dl, Site site, MarsWorks.Plant p, float2 a, float2 b, float x, float y, float iw)
    {
        if (Btn(dl, V(b.X - 126, a.Y + 12), V(b.X - 48, a.Y + 36), p.On ? "RUNNING" : "STOPPED", p.On ? Good : Bad, p.On)) p.On = !p.On;
        Txt(dl, V(x, y), MarsState(site).Item2, Wrap(p.Status, iw).FirstOrDefault() ?? "", 13);
        y += 24;
        double r = p.WorkKgH, run = r / (1 + MarsWorks.Mix), ch4 = p.Ch4KgH, lox = p.LoxKgH, co2 = ch4 * 2.75, water = run * 2.25, h2 = run * 0.5, o2 = run * 4, over = o2 - lox;
        float tw = (iw - 16) / 2;
        for (int i = 0; i < 2; i++)
        {
            float tx = x + i * (tw + 16); double kg = i == 0 ? p.LoxKg : p.Ch4Kg, cap = i == 0 ? p.LoxCap : p.Ch4Cap; Col c = i == 0 ? ColO2 : ColCh4;
            Txt(dl, V(tx, y), c, i == 0 ? "LIQUID OXYGEN" : "LIQUID METHANE", 13);
            Bar(dl, V(tx, y + 19), tw, 9, kg / cap, c);
            Txt(dl, V(tx, y + 32), Text, $"{kg / 1000:0.0} / {cap / 1000:0.0} t", 12);
            string rate = $"+{(i == 0 ? lox : ch4):#,0} kg/h"; Txt(dl, V(tx + tw - W(rate, 12), y + 32), Muted, rate, 12);
        }
        y += 58;
        Txt(dl, V(x, y + 6), A(Text, 220), "POWER", 13);
        float mw = (iw - 62 - 16) / 3;
        for (int i = 0; i < 3; i++)
        {
            var (nm, pw) = MarsWorks.FarmModes[i]; float bx = x + 62 + i * (mw + 8); double real = Math.Min(pw, p.Lines * MarsWorks.LineW);
            if (Btn(dl, V(bx, y), V(bx + mw, y + 28), $"{nm}  {pw / 1e6:0} MW", ColMars, p.Mode == i, true, 13)) p.Mode = i;
            if (In(V(bx, y), V(bx + mw, y + 28))) Tip(dl, V(bx, y + 34), nm, $"with the {p.Lines} line{(p.Lines == 1 ? "" : "s")} it has: {real / 1e6:0} MW, up to {real / 1000 / MarsWorks.FarmKwhKg * 24 / 1000:0} t of propellant a day\nIt takes only the power the rest of the base leaves.");
        }
        y += 40;
        y = FarmFlow(dl, V(x, y), iw, r > 1, co2, water, h2, o2, ch4, lox, over) + 12;
        // its lines
        float lw = (iw - 16) / 3;
        for (int i = 0; i < 3; i++)
        {
            bool has = i < p.Lines, go = has && r > 1; Col c = go ? Good : has ? Warn : Muted; float2 p0 = V(x + i * (lw + 8), y), p1 = p0 + V(lw, 40);
            dl.AddRectFilled(p0, p1, new Col(14, 20, 30, 190), 5); Frame(dl, p0, p1, A(c, 120), 5); Dot(dl, p0 + V(15, 20), c, 4);
            Txt(dl, p0 + V(28, 5), Text, $"LINE {i + 1}", 12); Txt(dl, p0 + V(28, 21), c, go ? $"{r / p.Lines:#,0} kg/h" : has ? "waiting" : "4 modules to build", 12);
        }
        y += 52;
        void Row(string t, string v, Col c) { Txt(dl, V(x, y), Muted, t, 13); Txt(dl, V(x + iw - W(v, 13), y), c, v, 13); y += 20; }
        Row("Made so far", $"{p.MadeKg / 1000:#,0.0} t, {p.GivenKg / 1000:#,0.0} t straight into ships, {p.PipedKg / 1000:#,0.0} t into its pipes", Text);
        bool po = BaseFluids.PortConnected(site, 0), pc = BaseFluids.PortConnected(site, 1), pw2 = BaseFluids.PortConnected(site, 2);
        Row("Its pipe outlets (BUILD > FLUIDS > Pipeline)", $"oxygen {(po ? "piped" : "no")}, methane {(pc ? "piped" : "no")}, water {(pw2 ? "piped" : "no")}", po && pc ? Good : po || pc ? Warn : Muted);
        Row("Fills a ship for a low orbit (300 t) in", r > 1 ? Dur.Of(300e3 / r * 3600) : "-", r > 1 ? Good : Muted);
        int robots = Sites.Count(s => s.Bp.Id == "mars_sqd" && s.Complete && s.Body == site.Body && ((s.Origin - site.Origin).Length() < MarsWorks.Reach || MarsWorks.Piped(s, site)));
        Row("Refuelling robots in reach", robots > 0 ? robots.ToString() : $"none within {MarsWorks.Reach:0} m, none piped", robots > 0 ? Text : Warn);
        return false;
    }

    /// <summary>The works drawn: its machines as boxes, its fluids as lines with what flows moving along them. Where it ends.</summary>
    private static float FarmFlow(ImDrawListPtr dl, float2 o, float iw, bool go, double co2, double water, double h2, double o2, double ch4, double lox, double over)
    {
        const float bw = 104, bh = 42, rowGap = 74; float step = (iw - bw) / 4, mid = bh / 2; double wall = Environment.TickCount64 / 1000.0;
        float2 P(int c, int r) => o + V(c * step, r * rowGap);
        void Flow(Col c, double kg, string what, float2 label, params float2[] pts)
        {
            for (int i = 0; i + 1 < pts.Length; i++) dl.AddLine(pts[i], pts[i + 1], A(c, 90), 3);
            if (go)
            {
                float len = 0; for (int i = 0; i + 1 < pts.Length; i++) len += Dist(pts[i], pts[i + 1]);
                for (float d = (float)(wall * 26 % 14); d < len; d += 14)
                {
                    float k = d; int i = 0; while (i + 2 < pts.Length && k > Dist(pts[i], pts[i + 1])) { k -= Dist(pts[i], pts[i + 1]); i++; }
                    dl.AddCircleFilled(pts[i] + (pts[i + 1] - pts[i]) * (k / Math.Max(0.01f, Dist(pts[i], pts[i + 1]))), 2.6f, c, 8);
                }
            }
            if (what.Length > 0) Txt(dl, label, c, what, 12);
        }
        static float Dist(float2 p, float2 q) => MathF.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));
        float2 well = P(0, 0), wat = P(1, 0), cell = P(2, 0), cold = P(4, 0), air = P(0, 1), rea = P(3, 1), fla = P(4, 1);
        // water to the cells; oxygen over the top to the cold box; hydrogen down to the reactors; the air's carbon dioxide along the bottom; methane up; the rest to the flare
        Flow(ColFarmWater, water, "", default, well + V(bw, mid), wat + V(0, mid));
        Flow(ColFarmWater, water, "", default, wat + V(bw, mid), cell + V(0, mid));
        Flow(ColO2, o2, "O2", cell + V(bw + 8, mid - 18), cell + V(bw, mid), cold + V(0, mid));
        Flow(ColFarmH2, h2, "H2", V(cell.X + bw / 2 - 22, cell.Y + bh + 6), cell + V(bw / 2, bh), V(cell.X + bw / 2, rea.Y + 12), rea + V(0, 12));
        Flow(ColCo2, co2, "CO2", air + V(bw + 8, mid - 6), air + V(bw, mid + 10), rea + V(0, mid + 10));
        Flow(ColCh4, ch4, "CH4", V(rea.X + bw / 2 - 30, cold.Y + bh + 8), rea + V(bw / 2, 0), V(rea.X + bw / 2, cold.Y + mid + 12), cold + V(0, mid + 12));
        Flow(ColHot, over, "", default, rea + V(bw, mid), fla + V(0, mid));
        Flow(ColO2, over, "", default, cold + V(bw / 2, bh), fla + V(bw / 2, 0));
        void Box(float2 p, string icon, string name, double kg, Col c)
        {
            dl.AddRectFilled(p, p + V(bw, bh), new Col(16, 24, 36, 245), 5); Frame(dl, p, p + V(bw, bh), A(c, (byte)(go ? 210 : 90)), 5);
            Icon(dl, icon, p + V(15, 15), 8, go ? c : A(c, 120)); Txt(dl, p + V(28, 6), Text, name, 12); Txt(dl, p + V(28, 22), Muted, $"{kg:#,0} kg/h", 12);
        }
        Box(well, "mine", "ICE WELLS", water, ColFarmWater); Box(wat, "drop", "WATER", water, ColFarmWater); Box(cell, "power", "HOT CELLS", h2 + o2, ColHot); Box(cold, "factory", "COLD BOX", lox + ch4, ColO2);
        Box(air, "factory", "AIR INTAKE", co2, ColCo2); Box(rea, "factory", "REACTORS", ch4, ColCh4); Box(fla, "power", "FLARE", over, ColHot);
        return o.Y + rowGap + bh;
    }
}
