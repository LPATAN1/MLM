using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

internal static partial class GameHud
{
    private static bool _crew;

    /// <summary>The CREW panel (11-19, user: "no sé qué están haciendo"): every robot and machine in one list - its state dot, what it does, its
    /// battery - the stuck ones first. Opened from the ROBOTS chip; the mouse over a line tells the whole story.</summary>
    private static bool CrewPanel(IGameViewport vp, ImDrawListPtr dl)
    {
        if (!_crew) return false;
        var rows = new List<(string name, WorkTags.Tag t, double bat, int rank)>();
        foreach (Optimus.Bot b in Optimus.AllBots())
        {
            var t = WorkTags.Of(b);
            rows.Add(($"Optimus {b.Name}", t, b.Battery, Rank(t.Col)));
        }
        int bots = rows.Count;
        foreach (MiningMachines.Machine m in MiningMachines.All)
        {
            var t = WorkTags.Of(m);
            rows.Add((m.Name, t, m.BatteryJ / Math.Max(1, m.CapJ), Rank(t.Col)));
        }
        int stuck = rows.Count(r => r.rank == 0), working = rows.Count(r => r.rank == 3), moving = rows.Count(r => r.rank == 2), idle = rows.Count(r => r.rank == 1);
        var show = rows.Take(bots).OrderBy(r => r.rank).ThenBy(r => r.name).Take(16).ToList();
        var mach = rows.Skip(bots).OrderBy(r => r.rank).ThenBy(r => r.name).Take(8).ToList();
        const float w = 330, rowH = 24;
        float h = 70 + (show.Count + mach.Count) * rowH + (mach.Count > 0 ? 26 : 0) + 26;
        float x0 = VP0.X + VS.X - w - 14 - 280 - 12, y0 = VP0.Y + 130;          // left of the production panel (280 wide on the right)
        if (Rects.TryGetValue(PColony, out var pc)) { x0 = pc.a.X - w - 12; y0 = pc.a.Y; if (x0 < VP0.X + 2) x0 = pc.b.X + 12; }
        // 11-20 (user: menus on top of each other): clear of an open machine/tank/reactor panel - beside it, else on the other side of PRODUCTION
        if (_sideRect is var (sa, sb) && x0 < sb.X && x0 + w > sa.X && y0 < sb.Y && y0 + h > sa.Y)
        {
            float left = sa.X - w - 12;
            float minX = _goalsRect is var (ga, gb) && y0 < gb.Y && y0 + h > ga.Y && gb.X < sa.X ? gb.X + 12 : VP0.X + 2;
            x0 = left >= minX ? left : Math.Min(sb.X + 12, VP0.X + VS.X - w - 2);
        }
        y0 = Math.Clamp(y0, VP0.Y + 2, Math.Max(VP0.Y + 2, VP0.Y + VS.Y - h - 2));
        float2 a = Float("crew", V(x0, y0), V(w, h), 28), b2 = a + V(w, h);
        Glass(dl, a, b2, 10, Teal);
        bool over = In(a, b2);
        Header(dl, a, b2, "CREW", Teal, "crew", "", 12, 28);
        if (Btn(dl, V(b2.X - 34, a.Y + 4), V(b2.X - 10, a.Y + 24), "X", Muted)) _crew = false;
        // the summary: four counts in their colours
        float sx = a.X + 14, sy = a.Y + 36;
        foreach (var (n, lbl, c) in new[] { (working, "working", RowCol(3)), (moving, "moving", RowCol(2)), (idle, "idle", RowCol(1)), (stuck, "stuck", RowCol(0)) })
        {
            Dot(dl, V(sx + 5, sy + 8), c, 4);
            string s = $"{n} {lbl}";
            Txt(dl, V(sx + 14, sy), n > 0 || lbl != "stuck" ? Text : Muted, s, 12);
            sx += W(s, 12) + 30;
        }
        float y = a.Y + 62;
        (string, string)? tip = null;
        float2 tipAt = default;
        void Row((string name, WorkTags.Tag t, double bat, int rank) r)
        {
            float2 ra = V(a.X + 8, y), rb = V(b2.X - 8, y + rowH - 2);
            bool hov = In(ra, rb);
            if (hov) CutFill(dl, ra, rb, 5, new Col(36, 52, 72, 235));
            if (r.rank == 0) Box(dl, V(ra.X, ra.Y + 3), V(ra.X + 2, rb.Y - 3), A(RowCol(0), (byte)(120 + 135 * Pulse(1.3))), 0);
            if (r.rank == 0) Beacon(dl, V(ra.X + 10, ra.Y + 11), r.t.Col, 3.5f); else Dot(dl, V(ra.X + 10, ra.Y + 11), r.t.Col, 4);
            string nm = r.name.StartsWith("Optimus ") ? r.name[8..] : r.name.Replace("Bucket-wheel excavator", "Wheel exc.").Replace("Haul truck", "Truck");
            Txt(dl, V(ra.X + 22, ra.Y + 4), Muted, nm, 12);
            Txt(dl, V(ra.X + 110, ra.Y + 4), r.rank == 0 ? RowCol(0) : Text, r.t.Label, 12);
            Bar(dl, V(rb.X - 48, ra.Y + 8), 40, 6, r.bat, r.bat < 0.25 ? Bad : r.bat < 0.5 ? Warn : Good);
            if (hov) { tip = (r.name.ToUpperInvariant(), r.t.Detail); tipAt = V(SideTipX(vp, a.X, b2.X), ra.Y); }
            y += rowH;
        }
        foreach (var r in show) Row(r);
        if (bots > show.Count) { Txt(dl, V(a.X + 30, y + 2), Muted, $"... {bots - show.Count} more", 12); y += rowH; }
        if (mach.Count > 0)
        {
            Txt(dl, V(a.X + 14, y + 6), Muted, "MACHINES", 12);
            y += 26;
            foreach (var r in mach) Row(r);
        }
        if (tip is var (tt, tb)) Tip(dl, tipAt, tt, tb);
        return over;
    }

    private static int Rank(Col c) => c.R == 244 && c.G == 86 ? 0 : c.R == 250 && c.G == 192 ? 1 : c.R == 96 && c.G == 222 ? 3 : 2;
    private static Col RowCol(int rank) => rank switch { 0 => new Col(244, 86, 72, 255), 1 => new Col(250, 192, 64, 255), 3 => new Col(96, 222, 128, 255), _ => new Col(90, 170, 255, 255) };
}
