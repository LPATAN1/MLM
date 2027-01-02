using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

namespace KittenJeb.Game;

/// <summary>
/// The mission menu's look (user 12-17: "que tenga su estilo y no una ventana así rara"): the game HUD's kit - cut-corner glass panels,
/// spaced capitals, cards for the builds, a gauge for the depot's tanks - drawn on a borderless window that only takes the mouse
/// over the panel. A MISSIONS tab on the left of the screen opens it without the map.
/// </summary>
internal static partial class MissionMenu
{
    private const float PW = 1180, PH = 756, RowH = 46;
    private static readonly float[] Scroll = { 0, 0 };
    private static bool _dragFill, _dragPanel, _mini;
    private static float2 _off;               // where the pilot dragged it, from the screen's centre
    private const float TitleH = 62;

    private static float2 _m;
    private static bool _hover, _clicked;

    private static bool In(float2 a, float2 b) => _hover && _m.X >= a.X && _m.X <= b.X && _m.Y >= a.Y && _m.Y <= b.Y;
    private static bool Hit(float2 a, float2 b) => _clicked && In(a, b);

    public static void Draw()
    {
        if (Program.MainViewport is not IGameViewport vp || Universe.CurrentSystem == null) return;
        if (!Program.DrawUI) return;            // F2 hides it and its tab, whatever 'Keep KittenJeb visible' says (user 12-25)
        // one way of writing numbers in all of it: 1,234.5 (a Spanish Windows writes 1.234,5, and the money is always the first)
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try { DrawAll(vp); }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    private static void DrawAll(IGameViewport vp)
    {
        float under = float.NaN;
        if (InEditor()) Hud.FlightHud.Rest();
        else try { under = Hud.FlightHud.Draw(vp); } catch (Exception ex) { Util.Log.Debug($"hud: {ex.Message}"); }
        try { Econ.ContractView.Draw(vp, under); } catch (Exception ex) { Util.Log.Debug($"contract marks: {ex.Message}"); }
        _hoverPanel = false;
        if (!Visible) { Launcher(vp); TestBar(vp); GroundBar(vp); return; }
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _scanAt > 15) { _scanAt = wall; Scan(); }
        float ph = _mini ? TitleH : PH;
        float2 a = vp.Position + V((float)Math.Round((vp.Size.X - PW) / 2), (float)Math.Round((vp.Size.Y - PH) / 2)) + _off;
        // never off the screen: its title stays where it can be caught again
        float2 lo = vp.Position - a + V(-PW + 160, 0), hi = vp.Position + V(vp.Size.X, vp.Size.Y) - a - V(160, TitleH);
        float2 fix = V(Math.Clamp(0, lo.X, hi.X), Math.Clamp(0, lo.Y, hi.Y));
        _off += fix; a += fix;
        ImGui.SetNextWindowPos(a - V(14, 14));
        ImGui.SetNextWindowSize(V(PW + 28, ph + 28));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_missions", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings
                                     | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar(2);
        try
        {
            _m = ImGui.GetIO().MousePos;
            _hover = ImGui.IsWindowHovered();
            _clicked = _hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            Panel(ImGui.GetWindowDrawList(), a);
        }
        catch (Exception ex) { Util.Log.Debug($"mission menu draw: {ex.Message}"); }
        finally { ImGui.End(); }
        _hoverPanel = _hover;
        if (_mini) TestBar(vp);
        GroundBar(vp);
    }

    // ------------------------------------------------------------------ the look: flat, quiet, one accent (user 12-17: "que no parezca tan IA")
    // black glass, hairlines, white type, a cool blue used only for what is chosen and for the one thing to press. No glow, no pulse, no gradients.
    private static readonly Col Ink = new(9, 11, 14, 242), Card = new(255, 255, 255, 10), CardHi = new(255, 255, 255, 22), Line = new(255, 255, 255, 34),
        LineHi = new(255, 255, 255, 90), White = new(236, 239, 242, 255), Grey = new(150, 157, 166, 255), Dim = new(98, 104, 112, 255),
        Blue = new(78, 160, 255, 255);

    private static void Rect(ImDrawListPtr dl, float2 a, float2 b, Col c) => dl.AddRectFilled(a, b, c, 0);
    private static void Hair(ImDrawListPtr dl, float2 a, float2 b, Col c) => dl.AddRect(a, b, c, 0, ImDrawFlags.None, 1);

    // ------------------------------------------------------------------ the tab that opens it
    private static void Launcher(IGameViewport vp)
    {
        if (StarAntRts.On || Hud.FlightHud.On || InEditor() || GroundCrew.GroundCam.On) return;       // our own screen has them in its bar; the base view has its own button (GameHud: the money in the resource bar)
        bool map = vp.Mode == CameraMode.Map;
        // MISSIONS near the Earth or in the map; CONTRACTS anywhere (the Moon is where most are done)
        bool earth = map || Program.ControlledVehicle == null || Program.ControlledVehicle.Orbit?.Parent is Celestial { Id: "Earth" };
        const float w = 118, h = 32;
        int n = (earth ? 1 : 0) + (earth && GroundCrew.GroundOps.On ? 1 : 0) + (Econ.Money.On ? 1 : 0) + (BigSats.ScopeOps.Any ? 1 : 0) + 1;
        float2 a = vp.Position + V(0, (float)Math.Round(vp.Size.Y * 0.32f));
        ImGui.SetNextWindowPos(a);
        ImGui.SetNextWindowSize(V(w + 2, n * (h + 4)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_missions_tab", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove
                                         | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar(2);
        try
        {
            var dl = ImGui.GetWindowDrawList();
            float2 m = ImGui.GetIO().MousePos;
            void One(string label, int tab)            // -1: our own screen
            {
                float2 p = a, q = p + V(w, h);
                bool over = ImGui.IsWindowHovered() && m.X >= p.X && m.X <= q.X && m.Y >= p.Y && m.Y <= q.Y;
                Rect(dl, p, q, over ? new Col(28, 32, 38, 245) : Ink);
                Hair(dl, p, q, over ? LineHi : Line);
                Rect(dl, p, V(p.X + 2, q.Y), Blue);
                Txt(dl, V(p.X + 16, p.Y + 8), White, label, 14);
                Txt(dl, V(q.X - 18, p.Y + 7), Grey, ">", 14);
                if (over && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { if (tab < 0) Hud.FlightHud.Switch(true); else { _tab = tab; Open(); } }
                a += V(0, h + 4);
            }
            if (earth) One("LAUNCH", 0);
            if (earth && GroundCrew.GroundOps.On) One("GROUND", GroundTab);
            if (Econ.Money.On) One("CONTRACTS", 2);
            if (BigSats.ScopeOps.Any) One("TELESCOPES", ScopeTab);
            One("OUR UI", -1);
        }
        finally { ImGui.End(); }
    }

    // ------------------------------------------------------------------ the panel
    private static void Panel(ImDrawListPtr dl, float2 a)
    {
        float2 b = a + V(PW, _mini ? TitleH : PH);
        Rect(dl, a, b, Ink);
        Hair(dl, a, b, Line);
        // title row
        float tabsEnd = Tabs(dl, a);
        float2 xa = V(b.X - 46, a.Y + 16), xb = V(b.X - 18, a.Y + 44);
        bool xo = In(xa, xb);
        if (xo) Rect(dl, xa, xb, CardHi);
        dl.AddLine(xa + V(9, 9), xb - V(9, 9), xo ? White : Grey, 1.5f);
        dl.AddLine(V(xb.X - 9, xa.Y + 9), V(xa.X + 9, xb.Y - 9), xo ? White : Grey, 1.5f);
        if (Hit(xa, xb)) Visible = false;
        // fold it to its title (and back): the map behind it
        float2 ma = V(xa.X - 34, xa.Y), mb = V(xa.X - 6, xb.Y);
        bool mo = In(ma, mb);
        if (mo) Rect(dl, ma, mb, CardHi);
        if (_mini) Hair(dl, ma + V(9, 9), mb - V(9, 9), mo ? White : Grey);
        else dl.AddLine(V(ma.X + 9, (ma.Y + mb.Y) / 2), V(mb.X - 9, (ma.Y + mb.Y) / 2), mo ? White : Grey, 1.5f);
        if (Hit(ma, mb)) _mini = !_mini;
        // the title row carries it about the screen
        Balance(dl, V(ma.X - 12, a.Y + 20));
        float2 ta = V(tabsEnd, a.Y), tb = V(ma.X - 4, a.Y + TitleH);
        if (_clicked && In(ta, tb)) _dragPanel = true;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _dragPanel = false;
        if (_dragPanel) _off += ImGui.GetIO().MouseDelta;
        if (In(ta, tb) || _dragPanel) Txt(dl, V(tabsEnd + 8, a.Y + 27), Dim, "drag to move", 12);
        if (_mini) return;
        float y = a.Y + TitleH;
        dl.AddLine(V(a.X + 28, y), V(b.X - 28, y), Line, 1);

        if (_tab == GroundTab) { GroundPage(dl, V(a.X + 28, y), V(b.X - 28, b.Y)); return; }
        if (_tab == 1) { CargoPage(dl, V(a.X + 28, y), V(b.X - 28, b.Y)); return; }
        if (_tab == 2) { ContractsPage(dl, V(a.X + 28, y), V(b.X - 28, b.Y)); return; }
        if (_tab == 4) { FleetPage(dl, V(a.X + 28, y), V(b.X - 28, b.Y)); return; }
        if (_tab == ScopeTab) { ScopePage(dl, V(a.X + 28, y), V(b.X - 28, b.Y)); return; }
        if (_tab == 3) { CompanyPage(dl, V(a.X + 28, y), V(b.X - 28, b.Y)); return; }
        if (StarbasePad.PadCount < 2)
        {
            Txt(dl, V(a.X + 28, y + 24), Warn, "Starbase is not at its real place: turn it on in the KittenJeb window (STARSHIP tab) and restart the game.", 14);
            return;
        }
        LaunchPage(dl, V(a.X + 28, y), V(b.X - 28, b.Y));
    }

    private static void DepotBand(ImDrawListPtr dl, float2 a, float2 b)
    {
        Hair(dl, a, b, Line);
        Txt(dl, V(a.X + 16, a.Y + 11), White, "Propellant depot in orbit", 15);
        PriceTag(dl, V(a.X + 16 + W("Propellant depot in orbit", 15) + 12, a.Y + 12), DepotPrice);
        int dp = DockingPadIndex();
        string where = dp >= 0 ? $"300 km, plane of the Moon, waiting for the {Label(Choice[dp])} (about 700 m off at orbit)."
                               : "300 km, plane of the Moon. Choose a tanker or an HLS first to have it at their launch window.";
        if (Econ.Money.On) where += " Dearer than launching it and its tankers yourself."; Txt(dl, V(a.X + 16, a.Y + 34), Dim, Fit(where, b.X - a.X - 16 - 470, 12), 12);
        // the tanks: a thin track you drag
        float2 ga = V(b.X - 440, a.Y + 36), gb = ga + V(190, 4);
        Txt(dl, V(ga.X, a.Y + 12), Grey, "Tanks", 12);
        string pct = $"{_depotFill * 100:0} %";
        Txt(dl, V(gb.X - W(pct, 13), a.Y + 11), White, pct, 13);
        Rect(dl, ga, gb, new Col(255, 255, 255, 30));
        Rect(dl, ga, V(ga.X + (gb.X - ga.X) * _depotFill, gb.Y), Blue);
        float kx = ga.X + (gb.X - ga.X) * _depotFill;
        dl.AddCircleFilled(V(kx, ga.Y + 2), 6, White, 16);
        if (In(ga - V(8, 12), gb + V(8, 12)) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _dragFill = true;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _dragFill = false;
        if (_dragFill) _depotFill = (float)Math.Round(Math.Clamp((_m.X - ga.X) / (gb.X - ga.X), 0.05, 1.0) * 20) / 20;
        BigButton(dl, V(b.X - 214, a.Y + 10), V(b.X - 14, a.Y + 46), _depotFill >= 0.999 ? "Spawn full depot" : "Spawn depot", !Busy && Econ.Money.CanPay(DepotPrice), false, SpawnDepot);
    }

    /// <summary>The cargo ship already round the Moon (user 12-22): to try the colony without the whole trip.</summary>
    private static void MoonBand(ImDrawListPtr dl, float2 a, float2 b)
    {
        Hair(dl, a, b, Line);
        Txt(dl, V(a.X + 16, a.Y + 9), White, "Cargo ship delivered to Malapert", 15);
        PriceTag(dl, V(a.X + 16 + W("Cargo ship delivered to Malapert", 15) + 12, a.Y + 10), CargoPrice);
        Txt(dl, V(a.X + 16, a.Y + 31), Dim, Fit("The dear way: others launch it, fill it and take it to the Moon with the load of the CARGO page. It lands by itself, you UNLOAD.", b.X - a.X - 16 - 230, 12), 12);
        BigButton(dl, V(b.X - 214, a.Y + 10), V(b.X - 14, a.Y + 46), "Deliver to Malapert", !Busy && Econ.Money.CanPay(CargoPrice), false, SpawnCargoMoon);
    }

    // ------------------------------------------------------------------ satellites aboard, ship numbers
    private static int _dragSats = -1;
    private static double _repeatAt;

    /// <summary>In the chosen build's row, in place of its second line: how many satellites go aboard.</summary>
    private static void SatsBar(ImDrawListPtr dl, int pad, float2 p, int all, bool live)
    {
        int n = SatsOn(pad);
        float2 ga = V(p.X + 26, p.Y + 6), gb = ga + V(206, 4);
        if (Step(dl, p, false, 1 + pad * 2, live)) n--;
        if (Step(dl, V(gb.X + 10, p.Y), true, 2 + pad * 2, live)) n++;
        Rect(dl, ga, gb, new Col(255, 255, 255, 30));
        float kx = ga.X + (gb.X - ga.X) * n / all;
        Rect(dl, ga, V(kx, gb.Y), Blue);
        dl.AddCircleFilled(V(kx, ga.Y + 2), 6, White, 16);
        if (_clicked && live && In(ga - V(6, 9), gb + V(6, 9))) _dragSats = pad;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _dragSats = -1;
        if (_dragSats == pad) n = (int)Math.Round((_m.X - ga.X) / (gb.X - ga.X) * all);
        if (!Busy) Aboard[pad] = Math.Clamp(n, 0, all);
        Txt(dl, V(gb.X + 36, p.Y), new Col(170, 196, 228, 255), $"{Math.Clamp(n, 0, all)} of {all}", 12);
    }

    private static int _held;

    /// <summary>A small minus or plus; held down it goes on (only when the press began on it).</summary>
    private static bool Step(ImDrawListPtr dl, float2 a, bool plus, int id, bool live)
    {
        float2 b = a + V(16, 16);
        bool over = live && In(a, b);
        if (over) Rect(dl, a, b, CardHi);
        Hair(dl, a, b, over ? White : LineHi);
        dl.AddLine(a + V(4, 8), a + V(12, 8), over ? White : Grey, 1.5f);
        if (plus) dl.AddLine(a + V(8, 4), a + V(8, 12), over ? White : Grey, 1.5f);
        double wall = Environment.TickCount64 / 1000.0;
        if (over && _clicked) { _held = id; _repeatAt = wall + 0.4; return true; }
        if (_held == id && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) _held = 0;
        if (!over || _held != id || wall < _repeatAt) return false;
        _repeatAt = wall + 0.05;
        return true;
    }

    private static void SmallButton(ImDrawListPtr dl, float2 a, float2 b, string label, bool on, Action act)
    {
        bool over = on && In(a, b);
        if (over) Rect(dl, a, b, CardHi);
        Hair(dl, a, b, on ? (over ? White : LineHi) : Line);
        Txt(dl, V((a.X + b.X - W(label, 12)) / 2, a.Y + 5), on ? White : Dim, label, 12);
        if (on && Hit(a, b)) act();
    }

    // ------------------------------------------------------------------ pieces
    /// <summary>primary: filled blue (the one thing to press); else outlined.</summary>
    private static void BigButton(ImDrawListPtr dl, float2 a, float2 b, string label, bool on, bool primary, Action act)
    {
        bool over = on && In(a, b);
        if (primary && on) Rect(dl, a, b, over ? new Col(110, 178, 255, 255) : Blue);
        else
        {
            if (over) Rect(dl, a, b, CardHi);
            Hair(dl, a, b, on ? (over ? White : LineHi) : Line);
        }
        Col tc = !on ? Dim : primary ? new Col(6, 12, 22, 255) : White;
        float w = W(label, 14);
        Txt(dl, V((a.X + b.X - w) / 2, (a.Y + b.Y) / 2 - 8), tc, label, 14);
        if (on && Hit(a, b)) act();
    }

    private static void Toggle(ImDrawListPtr dl, float2 p, string label, ref bool v)
    {
        float2 a = p, b = p + V(16, 16);
        Hair(dl, a, b, v ? Blue : LineHi);
        if (v)
        {
            Rect(dl, a + V(1, 1), b - V(1, 1), Blue);
            dl.AddLine(a + V(4, 8), a + V(7, 11), new Col(6, 12, 22, 255), 2);
            dl.AddLine(a + V(7, 11), a + V(12, 5), new Col(6, 12, 22, 255), 2);
        }
        Txt(dl, V(b.X + 10, a.Y), v ? White : Grey, label, 13);
        if (Hit(a, V(b.X + 14 + W(label, 13), b.Y))) v = !v;
    }

    internal static string Fit(string s, float w, float size)
    {
        if (W(s, size) <= w) return s;
        while (s.Length > 4 && W(s + "...", size) > w) s = s[..^1];
        return s + "...";
    }

    private static string Sub(Build b) => b.Craft switch
    {
        "HLS_FULL_STACK" => "Lands on the Moon - fills up at a depot first",
        "FULLSTACKACTIVE" => "Carries propellant up and fills a depot",
        BayStack => "Big doors, up to 110 t of your own in its bay",
        CargoStack => "Two crates for the base - fills up at a depot first",
        "KJ_DEPOT_STACK" => "Puts a new propellant depot in orbit",
        StarlinkCraft => $"0 to {b.Sats} satellites, you choose - 53 deg orbit",
        var c when c.StartsWith("STARLINK", StringComparison.Ordinal) => "Deploys its satellites in a 53 deg orbit",
        _ => b.Docks ? "Saved build - docks with a depot" : "Saved build",
    };

    private static string IconFor(Build b) =>
        b.Craft.StartsWith("STARLINK", StringComparison.Ordinal) ? "star" : b.Craft.Contains("DEPOT") ? "drop" : b.Craft.Contains("HLS") ? "home" : "ship";
}
