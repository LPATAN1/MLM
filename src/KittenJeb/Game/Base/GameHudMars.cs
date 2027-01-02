using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.MarsBase;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The colony panel's rows and the panels of Mars' propellant plant and of its refuelling robot (MarsWorks, MarsSqd).</summary>
internal static partial class GameHud
{
    private static readonly Col ColMars = new(226, 112, 62), ColCh4 = new(120, 214, 170);
    private static string _marsSaid = ""; private static double _marsSaidAt;

    private static (string, Col) MarsState(Site s)
    {
        if (MarsWorks.Of(s) is { } p)
            return !p.On ? ("STOPPED", Muted) : p.Full ? ("TANKS FULL", Warn) : p.RateKgH > 0.5 ? ("MAKING", Good) : MiningWorld.SupplyOf(s) <= 0.005 ? ("NO SPARE POWER", Bad) : ("STARTING", Warn);
        MarsSqd.Robot r = MarsSqd.Of(s)!;
        return r.Phase switch
        {
            MarsSqd.Phase.Rest => MiningWorld.SupplyOf(s) < 0.03 ? ("NO POWER", Bad) : ("READY", Good),
            MarsSqd.Phase.Out => ("GOING", Accent), MarsSqd.Phase.SetUp => ("PLUGGING IN", Accent),
            MarsSqd.Phase.Joined => r.Stop ? ("SHIP READY", Good) : r.RateKgH > 1 ? ("PUMPING", Good) : ("CONNECTED", Warn),
            MarsSqd.Phase.PackUp => ("UNPLUGGING", Accent), _ => ("COMING BACK", Accent),
        };
    }

    /// <summary>The bars of its row; what its tip says.</summary>
    private static string MarsRow(ImDrawListPtr dl, Site s, float2 a, float bw)
    {
        if (MarsWorks.Of(s) is { } p)
        {
            Bar(dl, V(a.X + 58, a.Y + 29), bw, 6, p.LoxKg / p.LoxCap, ColO2);
            Bar(dl, V(a.X + 64 + bw, a.Y + 29), bw, 6, p.Ch4Kg / p.Ch4Cap, ColCh4);
            return $"{p.Status}\noxygen {p.LoxKg / 1000:0.0} / {p.LoxCap / 1000:0.0} t   -   methane {p.Ch4Kg / 1000:0.00} / {p.Ch4Cap / 1000:0.0} t";
        }
        MarsSqd.Robot r = MarsSqd.Of(s)!;
        var (has, goal) = Aboard(s, r);
        Bar(dl, V(a.X + 58, a.Y + 29), 2 * bw + 6, 6, goal > 0 ? has / goal : 0, ColMars);
        return r.Status + (goal > 0 ? $"\n{has:0} of {goal:0} t aboard {r.Ship}" : "");
    }

    private static (double has, double goal) Aboard(Site s, MarsSqd.Robot r) => r.Ship.Length > 0 && MarsSqd.ShipsFor(s).FirstOrDefault(v => v.Id == r.Ship) is { } v ? (Vent.TankPropellant(v) / 1000, MarsSqd.Goal(v, r)) : (0, 0);

    private static bool MarsPanel(ImDrawListPtr dl, Site site, (float2 a, float2 b) cr)
    {
        bool plant = MarsWorks.IsPlant(site), farm = site.Bp.Id == MarsWorks.FarmId;
        float w = farm ? 660 : 560, h = farm ? 448 : plant ? 338 : 330;
        float2 p0 = VP0;
        float x0 = cr.a.X - w - 12 >= p0.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12, y0 = Math.Clamp(cr.a.Y, p0.Y + 2, Math.Max(p0.Y + 2, p0.Y + VS.Y - h - 2));
        float2 a = Float("drill", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        Glass(dl, a, b, 12, ColMars);
        Header(dl, a, b, "", ColMars, "", "", 12, 50);
        bool over = In(a, b);
        if (!Image(dl, "bp_" + site.Bp.Id, a + V(10, 8), a + V(66, 46), 255, 5)) Icon(dl, plant ? "factory" : "charger", a + V(38, 28), 12, ColMars);
        Caps(dl, a + V(76, 9), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        Txt(dl, a + V(76, 29), Muted, farm ? "three lines of 20 MW: its own ice wells, air, cells, reactors and cold box" : plant ? "air and ice in, liquid oxygen and methane out" : "plugs into a ship and fills it from the plants near it", 13);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _drill = 0; return true; }
        float x = a.X + 16, y = a.Y + 57, iw = w - 32;
        return farm ? FarmBody(dl, site, MarsWorks.Of(site)!, a, b, x, y, iw) || over : plant ? PlantBody(dl, site, MarsWorks.Of(site)!, a, b, x, y, iw) || over : RobotBody(dl, site, MarsSqd.Of(site)!, x, y, iw) || over;
    }

    private static bool PlantBody(ImDrawListPtr dl, Site site, MarsWorks.Plant p, float2 a, float2 b, float x, float y, float iw)
    {
        if (Btn(dl, V(b.X - 126, a.Y + 12), V(b.X - 48, a.Y + 36), p.On ? "RUNNING" : "STOPPED", p.On ? Good : Bad, p.On)) p.On = !p.On;
        Txt(dl, V(x, y), MarsState(site).Item2, Wrap(p.Status, iw).FirstOrDefault() ?? "", 13);
        y += 24;
        float tw = (iw - 16) / 2;
        for (int i = 0; i < 2; i++)
        {
            float tx = x + i * (tw + 16); double kg = i == 0 ? p.LoxKg : p.Ch4Kg, cap = i == 0 ? MarsWorks.LoxCap : MarsWorks.Ch4Cap;
            Col c = i == 0 ? ColO2 : ColCh4;
            Txt(dl, V(tx, y), c, i == 0 ? "LIQUID OXYGEN" : "LIQUID METHANE", 13);
            Bar(dl, V(tx, y + 19), tw, 9, kg / cap, c);
            Txt(dl, V(tx, y + 32), Text, $"{kg:#,0} / {cap:#,0} kg", 12);
            string rate = $"+{(i == 0 ? p.LoxKgH : p.Ch4KgH):#,0} kg/h";
            Txt(dl, V(tx + tw - W(rate, 12), y + 32), Muted, rate, 12);
        }
        y += 58;
        Txt(dl, V(x, y + 6), A(Text, 220), "POWER", 13);
        for (int i = 0; i < 3; i++)
        {
            var (nm, pw) = MarsWorks.Modes[i];
            float bx = x + 62 + i * 156;
            if (Btn(dl, V(bx, y), V(bx + 148, y + 28), pw >= 1e6 ? $"{nm}  {pw / 1e6:0.0} MW" : $"{nm}  {pw / 1000:0} kW", ColMars, p.Mode == i, true, 13)) p.Mode = i;
            if (In(V(bx, y), V(bx + 148, y + 28))) Tip(dl, V(bx, y + 34), nm, $"up to {MarsWorks.KgH(pw) * 24 / 1000:0.0} t of propellant a day\nIt takes only the power the rest of the base leaves.");
        }
        y += 40;
        dl.AddLine(V(x, y), V(x + iw, y), new Col(255, 255, 255, 30), 1);
        y += 10;
        void Row(string t, string v, Col c) { Txt(dl, V(x, y), Muted, t, 13); Txt(dl, V(x + iw - W(v, 13), y), c, v, 13); y += 20; }
        Row("From the air and the ice", $"{p.Ch4KgH * 2.75:#,0} kg/h of carbon dioxide, {p.WorkKgH * MarsWorks.WaterPerKg:#,0} kg/h of water", Text);
        Row("Made so far", $"{p.MadeKg / 1000:#,0.0} t, {p.GivenKg / 1000:#,0.0} t straight into ships, {p.PipedKg / 1000:#,0.0} t into its pipes", Text);
        bool po = BaseFluids.PortConnected(site, 0), pc = BaseFluids.PortConnected(site, 1);
        Row("Its pipe outlets (BUILD > FLUIDS > Pipeline)", $"oxygen {(po ? "piped" : "not piped")}, methane {(pc ? "piped" : "not piped")}", po && pc ? Good : po || pc ? Warn : Muted);
        Row("Fills a ship for a low orbit (300 t) in", p.WorkKgH > 1 ? Dur.Of(300e3 / p.WorkKgH * 3600) : "-", p.WorkKgH > 1 ? Good : Muted);
        int robots = Sites.Count(s => s.Bp.Id == "mars_sqd" && s.Complete && s.Body == site.Body && (s.Origin - site.Origin).Length() < MarsWorks.Reach);
        Row("Refuelling robots in reach", robots > 0 ? robots.ToString() : $"none within {MarsWorks.Reach:0} m: build one", robots > 0 ? Text : Warn);
        return false;
    }

    private static int _shipPage;

    private static bool RobotBody(ImDrawListPtr dl, Site site, MarsSqd.Robot r, float x, float y, float iw)
    {
        var (_, col) = MarsState(site);
        double wall = Environment.TickCount64 / 1000.0;
        bool said = wall - _marsSaidAt < 9 && _marsSaid.Length > 0;
        foreach (string l in Wrap(said ? _marsSaid : r.Status, iw).Take(2)) { Txt(dl, V(x, y), said ? Warn : col, l, 13); y += 18; }
        y = Math.Max(y, 0) + 6;
        // how much: what takes her to an orbit, or to the brim
        Txt(dl, V(x, y + 6), A(Text, 220), "FILL", 13);
        string[] nm = { "TO A LOW ORBIT", "FULL, FOR THE EARTH" };
        for (int i = 0; i < 2; i++)
        {
            float bx = x + 52 + i * 186;
            if (Btn(dl, V(bx, y), V(bx + 178, y + 28), nm[i], ColMars, r.ToFull == (i == 1), true, 13)) { r.ToFull = i == 1; r.Stop = false; }
        }
        y += 38;
        int plants = MarsWorks.Fed(site).Count(); double big = MarsWorks.InPipes(site) / 1000; bool io = BaseFluids.PortConnected(site, 0), ic = BaseFluids.PortConnected(site, 1);
        Txt(dl, V(x, y), Muted, "Takes it from", 13); string ps = (plants > 0 ? $"{plants} plant{(plants == 1 ? "" : "s")}" : io && ic ? "no plant" : $"no plant within {MarsWorks.Reach:0} m, none piped") + (io && ic ? $", {big:0.0} t in the tanks on its pipes" : io ? ", METHANE NOT PIPED" : ic ? ", OXYGEN NOT PIPED" : ""); Txt(dl, V(x + iw - W(ps, 13), y), io != ic || plants == 0 && big < 0.1 ? Warn : Text, ps, 13);
        y += 24;
        dl.AddLine(V(x, y), V(x + iw, y), new Col(255, 255, 255, 30), 1);
        y += 10;
        var all = MarsSqd.ShipsFor(site);
        int pages = Math.Max(1, (all.Count + 1) / 2); _shipPage = Math.Clamp(_shipPage, 0, pages - 1);
        string title = all.Count > 1 ? $"CHOOSE THE SHIP TO FILL: {all.Count} in reach" : "THE SHIP TO FILL";
        Txt(dl, V(x, y), A(Text, 220), title, 13);
        if (pages > 1 && Btn(dl, V(x + iw - 136, y - 5), V(x + iw, y + 17), $"MORE  {_shipPage + 1}/{pages}", ColMars, false, true, 12)) _shipPage = (_shipPage + 1) % pages;
        y += 24;
        var ships = all.Skip(_shipPage * 2).Take(2).ToList();
        if (ships.Count == 0) { foreach (string l in Wrap($"No ship stands within {MarsSqd.MaxWay:0} m. Land one near, best on a Mars landing pad.", iw)) { Txt(dl, V(x, y), Muted, l, 13); y += 18; } return false; }
        foreach (Vehicle v in ships)
        {
            bool mine = r.Ship == v.Id && r.Phase != MarsSqd.Phase.Rest;
            if (In(V(x, y), V(x + iw, y + 48))) RtsGround.Mark(v, mine ? "THIS ONE, JOINED" : "THIS SHIP");
            double has = Vent.TankPropellant(v) / 1000, goal = MarsSqd.Goal(v, r);
            Txt(dl, V(x, y), Text, v.Id.Length > 34 ? v.Id[..34] : v.Id, 13);
            Bar(dl, V(x, y + 20), iw - 148, 8, goal > 0 ? has / goal : 0, has >= goal ? Good : ColMars);
            Txt(dl, V(x, y + 31), Muted, $"{has:#,0} of {goal:#,0} t" + (mine && r.RateKgH > 1 && goal > has ? $", {Dur.Of((goal - has) * 1000 / r.RateKgH * 3600)} left" : ""), 12);
            bool away = r.Phase is MarsSqd.Phase.PackUp or MarsSqd.Phase.Back;
            if (Btn(dl, V(x + iw - 136, y + 4), V(x + iw, y + 34), mine ? away ? "COMING BACK" : "DISCONNECT" : "CONNECT", mine ? Warn : Good, mine, mine ? !away : r.Phase == MarsSqd.Phase.Rest, 13))
            {
                if (mine) { MarsSqd.Disconnect(r); _marsSaid = ""; }
                else { _marsSaid = MarsSqd.Connect(site, v); _marsSaidAt = wall; if (_marsSaid.Length > 0) _marsSaid = char.ToUpperInvariant(_marsSaid[0]) + _marsSaid[1..] + "."; }
            }
            y += 54;
        }
        return false;
    }
}
