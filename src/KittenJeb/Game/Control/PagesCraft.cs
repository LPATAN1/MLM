using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Poll;
using KittenJeb.Util;
using static KittenJeb.Game.Control.Glassboard;
using Col = Brutal.ImGuiApi.ImColor8;

namespace KittenJeb.Game.Control;

/// <summary>A craft's own screen: how it is, and all that can be asked of it (CraftOrders); the GO / NO GO of its catch.</summary>
internal static partial class Pages
{
    private static string _pane = "";
    /// <summary>For the tests' photographs: every desk turned to the ship's orders of this name.</summary>
    internal static string TestTab = "";
    /// <summary>What a pane was turned to: "" its own page, "ship", "boost".</summary>
    internal static readonly Dictionary<string, string> _view = new(), _tab = new();
    private static readonly HashSet<string> _rang = new();
    private static string _sure = "";
    private static long _sureTill;
    /// <summary>When somebody last looked at the satellites (s).</summary>
    public static double SatsWanted = double.NegativeInfinity;
    internal static void Forget() { _profile = false; _view.Clear(); _tab.Clear(); _rang.Clear(); _sure = ""; }

    /// <summary>Whose catch is asked about: the booster's comes first.</summary>
    internal static Side? Asked(RoomData d) => d.Boost.Call != null ? d.Boost : d.Ship.Call != null ? d.Ship : null;

    /// <summary>The buttons of the head of a desk's page: the clock's speed, always at hand.</summary>
    private static void Speed(RoomData d, float x)
    {
        string s = d.Warp == 0 ? "PAUSE" : d.Warp < 10 && d.Warp != Math.Floor(d.Warp) ? $"x{d.Warp:0.##}" : $"x{d.Warp:#,0}";
        if (Button(x, 6, 44, 40, "-", d.Warp <= 1 ? -1 : 0, false, 26)) Pressed = "warp -";
        Text(x + 44 + 42, 14, 23, s, d.Warp > 1 ? Blue : White, 0);
        if (Button(x + 128, 6, 44, 40, "+", 0, false, 26)) Pressed = "warp +";
    }

    /// <summary>One order: a button with a word under it, or a value between - and +. What cannot be undone asks twice.</summary>
    private static void Ask(float x, float y, float w, float h, Order o, string whom)
    {
        string id = whom + " " + o.Key;
        if (o.Value != null)
        {
            bool live = o.Style >= 0;
            Fill(x, y, w, h, Deep); Frame(x, y, w, h, Rule, 2);
            if (Button(x, y, 40, h, "-", live ? 0 : -1, false, 26)) Pressed = $"order {id} -";
            if (Button(x + w - 40, y, 40, h, "+", live ? 0 : -1, false, 26)) Pressed = $"order {id} +";
            Text(x + w / 2, y + 7, Into(o.Label, 18, w - 92), o.Label, Dim, 0); float vs = Into(o.Value, 21, w - 88); Text(x + w / 2, y + h - 17 - vs * .56f, vs, o.Value, White, 0);
            return;
        }
        bool sure = o.Sure && _sure == id && Environment.TickCount64 < _sureTill;
        bool hit = Button(x, y, w, h, "", sure ? 2 : o.Style == 3 ? 0 : o.Style, o.Style == 3, 20);
        string note = sure ? o.Label : o.Note, label = sure ? "PRESS ONCE MORE" : o.Label;
        const float ns = 19; bool two = h > 58 && W(note, 15) > w - 10;          // a long reason takes two lines, the label goes up
        float size = Into(label, two ? 19 : 21, w - 16); Text(x + w / 2, y + (note.Length > 0 ? h * (two ? .21f : .32f) : h * .5f) - size * .56f, size, label, o.Style < 0 ? Dim : White, 0);
        if (note.Length > 0) Say(x + w / 2, y + h * (two ? .67f : .73f) - ns * .56f, w - 10, ns, note, o.Style < 0 ? Dim : Grey, 0, two ? 2 : 1);
        if (!hit || o.Key == "none") return;
        if (o.Sure && !sure) { _sure = id; _sureTill = Environment.TickCount64 + 5000; return; }
        _sure = "";
        Pressed = "order " + id;
    }

    /// <summary>The GO / NO GO of a catch: what was looked at, line by line.</summary>
    private static void CallRows(PollPanel p, float x, float y, float w, float h)
    {
        Text(x, y, 24, p.Verdict.text, Of(p.Verdict.level)); if (p.Left.Length > 0) Text(x + w, y, 24, p.Left + " left", p.Verdict.level == 3 ? No : White, 1);
        float ty = y + 32;
        foreach (string s in p.Text) if (s.Length > 0) { float q = Into(s, 19, w); Text(x, ty, q, s, Grey); ty += 24; }
        ty += 6;
        float rh = Math.Min(38, (y + h - ty) / Math.Max(1, p.Rows.Count));
        foreach (PollRow r in p.Rows)
        {
            Fill(x, ty, w, rh - 4, Card); Fill(x, ty, 7, rh - 4, Of(r.Level));
            float q = Math.Min(20, rh * .62f); Text(x + 18, ty + (rh - 4) / 2 - q * .56f, q, r.Label, White); Say(x + w - 10, ty + (rh - 4) / 2 - q * .56f, w - 44 - W(r.Label, q), q, r.Value, r.Level <= 1 ? Grey : Of(r.Level), 1);
            ty += rh;
        }
    }

    /// <summary>At the foot of every desk: the launch's GO / NO GO, or a catch's. False: nothing is asked.</summary>
    private static bool Foot(RoomData d, float y)
    {
        if (d.Buttons.Count > 0 || d.Counting || d.CanLaunch) { Verdict(d, y); return true; }
        if (Asked(d) is not { Call: { } p } s) return false;
        float w = (928f - (p.Buttons.Count - 1) * 10) / p.Buttons.Count;
        for (int i = 0; i < p.Buttons.Count; i++) if (Button(16 + i * (w + 10), y, w, 62, $"{s.Name}: {p.Buttons[i].label}", p.Buttons[i].style, false, 24)) Pressed = $"call {(s.Booster ? "boost" : "ship")} {p.Buttons[i].key}";
        return true;
    }

    /// <summary>All of one craft. own: the pane's page is this one, so there is no way back.</summary>
    private static void CraftPage(RoomData d, Side s, bool own, string title)
    {
        string whom = s.Booster ? "boost" : "ship", key = _pane + whom;
        Col c = s.Booster ? Mind : Blue;
        if (own) Head(title, Clock(d.T), White);
        else
        {
            Head("", Clock(d.T), White);
            if (_pane.EndsWith('1')) Desks(d); else if (Button(16, 6, 120, 40, "< BACK", 0, false, 22)) { _view[_pane] = ""; return; }
        }
        Speed(d, 560);

        // how it is
        Area(16, 62, 300, 416);
        Fill(16, 62, 300, 416, Card); Fill(16, 62, 300, 4, s.There ? c : Rule);
        string kind = s.Booster ? "BOOSTER" : "SHIP";
        Text(30, 77, 21, kind, s.There ? c : Dim); Text(30 + W(kind, 21) + 12, 71, 31, s.Name, White);
        if (!s.There) { Craft(s.Kind, 166, 274, 4.4f, 0, 0, Shade); Area(); Text(630, 250, 26, "It is not in this flight.", Grey, 0); Foot(d, 486); return; }
        Fill(30, 110, 272, 28, s.Ground ? CardHi : s.Burns ? new Col(60, 34, 12, 255) : new Col(18, 46, 82, 255)); Say(166, 113, 260, 20, Short(s.Caught ? "in the tower's arms" : s.Say.Length > 0 ? s.Say : "on the ground", 260, 20), White, 0);
        Stands(s, 166, 229, 84);
        Text(166, 317, 20, Nose(s), Grey, 0);
        Fact(26, 344, 136, "SPEED", s.Speed < 1000 ? $"{s.Speed:0} m/s" : $"{s.Speed / 1000:0.00} km/s"); Fact(170, 344, 136, "HEIGHT", Dist(s.Alt));
        Fact(26, 410, 136, "UP / DOWN", $"{s.Vert:+#,0;-#,0;0} m/s", s.Vert < -1 ? Mind : null);
        Fill(170, 410, 136, 60, Deep); Fill(170, 410, 136, 2, Rule); Text(178, 417, 19, "LOX", Dim); Text(298, 417, 19, $"{s.Lox * 100:0} %", White, 1); Text(178, 442, 19, "CH4", Dim); Text(298, 442, 19, $"{s.Ch4 * 100:0} %", White, 1); Fill(222, 427, (float)(24 * Math.Clamp(s.Lox, 0, 1)), 4, Lox); Fill(222, 452, (float)(24 * Math.Clamp(s.Ch4, 0, 1)), 4, Ch4);
        Area();

        // what can be asked of it
        var tabs = s.Orders.Select(o => o.Tab).Distinct().ToList();
        tabs.Add("ENGINES");
        if (s.Call != null) tabs.Insert(0, "CATCH");
        if (s.Call == null) _rang.Remove(key); else if (_rang.Add(key)) _tab[key] = "CATCH";          // it comes to the front once; the player may look elsewhere
        if (TestTab.Length > 0) _tab[key] = TestTab;
        if (s.Ride != null && s.Orders.Exists(o => o.Tab == "RIDESHARE") && _rang.Add(key + s.Ride.Name) && s.Call == null) _tab[key] = "RIDESHARE";          // a rideshare mission: its own page first
        if (!_tab.TryGetValue(key, out string? tab) || !tabs.Contains(tab)) tab = d.Rows.Count > 0 && s.Ground ? "ENGINES" : tabs[0];
        const float x = 326, w = 618;
        float tw = (w - (tabs.Count - 1) * 6) / tabs.Count;
        for (int i = 0; i < tabs.Count; i++)
        {
            float tx = x + i * (tw + 6);
            if (Button(tx, 62, tw, 40, tabs[i] == "CATCH" ? "GO?" : tabs[i], tabs[i] == "CATCH" ? 1 : 0, tabs[i] == tab, Math.Min(20, tw * .16f + 4))) { _tab[key] = tab = tabs[i]; }
            if (tabs[i] == tab) Fill(tx, 98, tw, 4, c);
        }
        string doing = s.Doing.Length > 0 ? s.Doing : s.Ground ? s.Where.Length > 0 ? s.Where : "on the ground" : "nothing flies it";
        if (tab == "MARS") doing = "EXPERIMENTAL, save first: " + doing;
        Say(x + 2, 111, w - 4, 20, doing, s.Doing.Length > 0 ? Go : Grey, -1, 2);
        float y = 142;
        if (tab == "CATCH" && s.Call != null) CallRows(s.Call, x, y, w, 334);
        else if (tab == "ENGINES")
        {
            var poll = s.Booster ? d.Dots : d.Dots2;
            Bay(s.Kind, s.Dots, x + 170, y + 168, 160, poll.Count > 0 ? poll : null);
            int ready = s.Dots.Count(q => q.State != 0);
            Value(x + 356, y + 6, "BURNING", s.Burns ? $"{s.Lit} of {s.Engines}" : "none"); Value(x + 356, y + 84, "THRUST", s.Burns ? $"{s.Thrust / 1e6:0.0} MN" : "0 MN"); Value(x + 356, y + 162, "THROTTLE", s.Burns ? $"{s.Throttle * 100:0} %" : "0 %");
            Value(x + 356, y + 240, "GOOD", s.Engines == 0 ? "none aboard" : $"{ready} of {s.Engines}", s.Engines == 0 ? Grey : ready < s.Engines ? Mind : Go);
        }
        else
        {
            if (tab == "STARLINK") { SatsWanted = Environment.TickCount64 / 1000.0; Rack(s, x, y, w); y += 92; }
            if (tab == "RIDESHARE" && s.Ride is { } ride) { Column(ride, x, y, w); y += 214; }
            var l = s.Orders.Where(o => o.Tab == tab).ToList();
            float step = Math.Min(67, (478 - y) / ((l.Count + 1) / 2));
            for (int i = 0; i < l.Count; i++) Ask(x + i % 2 * 314, y + i / 2 * step, 304, step - 7, l[i], whom);
        }
        if (Foot(d, 486)) return;
        Fill(16, 486, 928, 60, Card); Fill(16, 486, 5, 60, s.Answer.StartsWith("Not", StringComparison.Ordinal) ? No : s.Answer.Length > 0 ? Go : Rule);
        Say(34, 503, 890, 24, s.Answer.Length > 0 ? s.Answer : $"{(s.Name.Length > 0 ? s.Name : s.Booster ? "The booster" : "The ship")} waits for your orders.", s.Answer.Length > 0 ? White : Dim, -1, 2);
    }

    /// <summary>The column: from above, turned as it is, and its six rows side by side; what has gone out is dark.</summary>
    private static void Column(RideView r, float x, float y, float w)
    {
        const float h = 206;
        Fill(x, y, w, h, Card);
        int faces = Rideshare.RideGeo.Faces, levels = r.There.Length / faces, left = r.There.Count(q => q);
        Col sat = r.Kind == 1 ? new Col(196, 204, 214, 255) : new Col(226, 172, 66, 255), edge = new Col(255, 226, 150, 255);
        // from above, the doors at the foot of the picture
        float cx = x + 92, cy = y + 96;
        for (int f = 0; f < faces; f++)
        {
            int on = 0; for (int l = 0; l < levels; l++) if (r.There[f * levels + l]) on++;
            double a = (60 * f + r.Turned) * Math.PI / 180; float sx = (float)Math.Sin(a), sy = (float)Math.Cos(a), px = sy, py = -sx;          // out from the axis, and along the face
            Quad(cx, cy, cx + sx * 34 + px * 19.6f, cy + sy * 34 + py * 19.6f, cx + sx * 34 - px * 19.6f, cy + sy * 34 - py * 19.6f, cx, cy, new Col(96, 104, 116, 255));
            float half = 15, d0 = 38, d1 = r.Kind == 0 ? 66 : 76;
            Quad(cx + sx * d0 + px * half, cy + sy * d0 + py * half, cx + sx * d1 + px * half, cy + sy * d1 + py * half, cx + sx * d1 - px * half, cy + sy * d1 - py * half, cx + sx * d0 - px * half, cy + sy * d0 - py * half, on > 0 ? sat : Rule);
            Text(cx + sx * 21, cy + sy * 21 - 9, 16, $"{f + 1}", White, 0);
        }
        Fill(cx - 46, y + h - 15, 92, 3, Blue); Text(cx, y + h - 34, 15, "DOORS", Dim, 0);
        // the rows, as they stand one over the other
        float gx = x + 196, cw = 27, top = y + 12, ch = (h - 42) / levels;
        for (int f = 0; f < faces; f++)
        {
            bool here = r.Going && f == r.Face % faces;
            if (here) Fill(gx + f * (cw + 6) - 3, top - 4, cw + 6, h - 28, CardHi);
            for (int l = 0; l < levels; l++)
            {
                float cy0 = top + (levels - 1 - l) * ch; bool on = r.There[f * levels + l];
                Fill(gx + f * (cw + 6), cy0, cw, ch - 3, on ? sat : Rule); if (on) Fill(gx + f * (cw + 6), cy0, cw, 2, edge);
            }
            Text(gx + f * (cw + 6) + cw / 2, y + h - 25, 17, $"{f + 1}", here ? White : Dim, 0);
        }
        // in words
        float tx = x + 408, tw = w - 420;
        Say(tx, y + 10, tw, 24, r.Name.ToUpperInvariant(), White);
        Say(tx, y + 38, tw, 17, r.Client, Grey);
        Text(tx, y + 62, 42, $"{left}", left > 0 ? White : Go); Say(tx + W($"{left}", 42) + 10, y + 80, tw - W($"{left}", 42) - 10, 18, left == 0 ? "aboard: all out" : $"of {r.There.Length} aboard", Grey);
        Say(tx, y + 114, tw, 18, "to " + r.Orbit, White);
        if (r.Pay > 0) Say(tx, y + 138, tw, 18, (r.Taken ? "paid " : "pays ") + Econ.Money.Str(r.Pay), r.Taken ? Go : White);
        if (r.Out > 0) Say(tx, y + 162, tw, 17, r.Last.Length == 0 ? "all of them on their orbit" : $"{r.Home} on their orbit, the last in {r.Last}", Grey, -1, 2);
    }

    /// <summary>The satellites in it: two stacks, what has gone out is dark.</summary>
    private static void Rack(Side s, float x, float y, float w)
    {
        Fill(x, y, w, 84, Card);
        Text(x + 12, y + 8, 20, "ABOARD", Dim); Text(x + 12, y + 30, 40, $"{s.Sats}", s.Sats > 0 ? White : Grey);
        if (s.Rack == 0) { Text(x + 130, y + 31, 21, "No satellites in it.", Dim); return; }
        int rows = (s.Rack + 1) / 2; float cw = Math.Min((w - 142) / rows, 26);
        for (int i = 0; i < s.Rack; i++) { bool on = i >= s.Rack - s.Sats; Fill(x + 130 + i / 2 * cw, y + 14 + i % 2 * 30, cw - 3, 25, on ? Blue : Rule); if (on) Fill(x + 130 + i / 2 * cw, y + 14 + i % 2 * 30, cw - 3, 5, new Col(170, 210, 255, 255)); }
    }

    /// <summary>The director's own row: his page, and each craft's.</summary>
    private static void Desks(RoomData d)
    {
        string at = _view.GetValueOrDefault(_pane, "");
        if (Button(16, 6, 140, 40, "DIRECTOR", 0, at.Length == 0, 22)) _view[_pane] = "";
        if (Button(162, 6, 180, 40, "SHIP " + d.Ship.Name, d.Ship.Call != null ? 1 : 0, at == "ship", 22)) _view[_pane] = "ship";
        if (Button(348, 6, 200, 40, "BOOSTER " + d.Boost.Name, d.Boost.Call != null ? 1 : 0, at == "boost", 22)) _view[_pane] = "boost";
    }
}
