using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using KittenJeb.Game.Poll;
using KittenJeb.Util;
using static KittenJeb.Game.Control.Glassboard;
using Col = Brutal.ImGuiApi.ImColor8;

namespace KittenJeb.Game.Control;

/// <summary>One of the two crafts of a flight, as the screens show it.</summary>
/// <summary>A rideshare mission for the screens: what is still on its column (by face and level), which face looks out, what it is worth.</summary>
internal sealed record RideView(string Name, string Client, string Orbit, int Kind, bool[] There, int Face, double Turned, double Pay, bool Taken, bool Held, bool Going, int Out, int Home, string Last);

internal sealed class Side
{
    public RideView? Ride;
    public string Name = "";
    public bool Booster, There, Ground, Burns, Caught;
    public double Speed, Alt, Vert, Prop = double.NaN, PropT, Down, Ap, Pe, Throttle;
    public int Lit, Engines;
    public string Say = "", Where = "";
    public List<EngineModes.Dot> Dots = new();
    public readonly List<(float down, float alt)> Trail = new();
    /// <summary>The nose over the horizon (degrees), the air's push (Pa), the thrust (N); what is left of each propellant, 0..1 and tonnes; where it stands.</summary>
    public double Pitch = 90, Mach = double.NaN, Q, Thrust, Lox, Ch4, LoxT, Ch4T;
    public bool Filling;
    public string At = "";
    /// <summary>What it is, for its picture: ship, hls, cargo, depot, booster.</summary>
    public string Kind = "ship";
    /// <summary>What it does by itself, what it can be asked, and what it said to the last order.</summary>
    public string Doing = "", Answer = "";
    public List<Order> Orders = new();
    /// <summary>The GO / NO GO of its catch, while it is asked.</summary>
    public PollPanel? Call;
    public int Sats, Rack;
    /// <summary>The last minutes, a second apart.</summary>
    public readonly List<(float alt, float speed)> Past = new();
}

/// <summary>All that the room's screens show, read a few times a second (ControlRoom.Read).</summary>
internal sealed class RoomData
{
    public string Title = "", Status = "", Verdict = "", Pad = "", Where = "";
    public int VerdictLevel = -1;
    /// <summary>Seconds from the lift-off, NaN: none is set.</summary>
    public double T = double.NaN;
    public bool Apart, CanLaunch, Counting;
    /// <summary>The flight chosen goes to a depot.</summary>
    public bool ToDepot;
    /// <summary>What can be called off of the flight that is followed: always at hand on the flight director's page.</summary>
    public Order? Stop;
    /// <summary>Why the stack on its mount cannot be launched yet, "" when it can (or none stands there).</summary>
    public string NoLaunch = "";
    public readonly Side Ship = new(), Boost = new() { Booster = true, Kind = "booster" };
    public List<PollRow> Rows = new();
    public List<(string label, string key, int style)> Buttons = new();
    public List<PollDot> Dots = new(), Dots2 = new();
    public List<Cam> Cams = new();
    public List<(double t, string what, int level)> Events = new();
    /// <summary>All that can be followed: name, where it is, whether it is the one shown.</summary>
    public List<(string id, string name, string where, bool on)> Flights = new();
    public double[] Fins = Array.Empty<double>(), Flaps = Array.Empty<double>();
    public (double lo, double hi)[] FlapRange = Array.Empty<(double, double)>();
    public double FinMax = 0.6;
    public bool Fuelling, ArmsOpen, ArmsThere;
    /// <summary>How fast the clock goes.</summary>
    public double Warp = 1;
    /// <summary>Where each fin and each flap is, as seen from above (Y, Z) and from the front (to the right, high).</summary>
    public List<(float y, float z)> FinAt = new();
    public List<(bool right, bool high)> FlapAt = new();
    public TowerLook Tower = new();
    /// <summary>What is followed stands at Massey's.</summary>
    public bool Test;
    public List<string> Sky = new();
    public readonly GlobeData Globe = new();
    public Side One => Ship.There ? Ship : Boost;
}

/// <summary>What is on the screens. Nothing here asks the game: it draws a RoomData, and tells what was pressed.</summary>
internal static partial class Pages
{
    /// <summary>What was pressed: "cam 0 s:pad", "turn 1 1", "free", "poll go", "launch", "abort", "follow S42|B32", "tile 2", "order ship land on", "call boost go", "warp +".</summary>
    public static string Pressed = "";
    public static int Tile;                       // which picture the camera buttons change
    private static int _page;

    public static string Clock(double t)
    {
        if (double.IsNaN(t)) return "T-  --:--:--";
        long s = (long)(t < 0 ? Math.Ceiling(-t) : Math.Floor(t));
        return s >= 360000 ? $"T{(t < 0 ? "-" : "+")} {s / 86400} d {s / 3600 % 24} h" : $"T{(t < 0 ? "-" : "+")} {s / 3600:00}:{s / 60 % 60:00}:{s % 60:00}";
    }
    public static string Dist(double m) => Math.Abs(m) < 10000 ? $"{m:#,0} m" : Math.Abs(m) < 1e6 ? $"{m / 1000:#,0.0} km" : $"{m / 1000:#,0} km";
    private static string Kmh(double v) => $"{v * 3.6:#,0}";
    private static string Alt(double m) => m < 10000 ? $"{m / 1000:0.0}" : $"{m / 1000:#,0}";

    public static void Draw(string id, RoomData d, Director dir, Func<int, ImTextureRef?> picture, Func<int, string> why, string duty)
    {
        _pane = id;
        if (TestTab.Length > 0) _view[id] = "ship";
        switch (id)
        {
            case "main": Main(d, dir, picture(0), why(0)); break;
            case "L1": Small(1, d, dir, picture(1), why(1)); break;
            case "L2": Small(2, d, dir, picture(2), why(2)); break;
            case "R1": if (_profile) Path(d); else Globe.Page(d, id, 780, 441, false, () => { if (!Button(630, 10, 138, 44, "PROFILE", 0, false, 22)) return false; _profile = true; return true; }); break;
            case "R2": Board(d); break;
            case "strip": Strip(d); break;
            default:
                string view = id[^1] == '0' ? "" : _view.GetValueOrDefault(id, "");
                if (view.Length > 0) { CraftPage(d, view == "ship" ? d.Ship : d.Boost, false, ""); break; }
                switch (id[^1])
                {
                    case '0': Cameras(d, dir); break;
                    case '1': if (duty.Length == 0 || duty == "FLIGHT") Flight(d); else Console(d, duty); break;
                    default: Numbers(d); break;
                }
                break;
        }
    }

    // ------------------------------------------------------------------ the wall
    private static void Strip(RoomData d)
    {
        Fill(0, 0, 3200, 128, Bg);
        Text(36, 14, 88, Clock(d.T), double.IsNaN(d.T) ? Grey : d.T < 0 ? Mind : White);
        Say(1600, 22, 1180, 72, d.Title, White, 0);
        float room = 3164 - 1600 - Math.Min(590, W(d.Title, 72) / 2) - 60;          // all that the title leaves
        if (d.Status == d.Where) Say(3164, 34, room, 54, d.Status, d.VerdictLevel == 3 ? No : Go, 1, 2);          // once is enough
        else { bool two = W(d.Status, 34) > room; Say(3164, two ? 16 : 10, room, two ? 38 : 48, d.Status, d.VerdictLevel == 3 ? No : Go, 1, 2); Say(3164, two ? 76 : 68, room, two ? 34 : 42, d.Where, Grey, 1); }
        Fill(0, 122, 3200, 6, d.VerdictLevel >= 0 ? Of(d.VerdictLevel) : Blue);
    }

    private static void Picture(int i, float w, float h, RoomData d, Director dir, ImTextureRef? tex, string why, float size)
    {
        Fill(0, 0, w, h, Bg);
        bool globe = dir.Now[i] is Globe.Id or Globe.MoonId;
        if (globe) Globe.Bare(d, w, h, dir.Now[i] == Globe.MoonId ? 'M' : 'E');
        else if (tex is { } t) Image(t, 0, 0, w, h, i == 0 ? 10 : 6, i == 0 ? 6 : 4);
        else
        {
            for (int k = 1; k < 8; k++) Fill(0, h * k / 8, w, 1.5f, Card);
            Say(w / 2, h / 2 - size, w - 40, size * 1.1f, why.Length > 0 ? why : "WAITING FOR THE PICTURE", Dim, 0, 2);
        }
        string name = (d.Cams.Find(c => c.Id == dir.Now[i]) ?? dir.Shown(i))?.Full ?? "NO CAMERA";
        float most = w * (i == 0 ? .7f : .64f), tw = Math.Min(W(name, size), most) + size * 1.9f;
        Fill(0, 0, tw, size * 1.7f, Veil);
        Disc(size * .75f, size * .86f, size * .22f, tex != null || globe ? No : Dim);
        Say(size * 1.3f, size * .3f, most, size, name, White);
    }

    /// <summary>The wall's right screen shows the old chart, height over distance, not the globe.</summary>
    internal static bool _profile;

    private static string _mainWas = "";
    private static void Main(RoomData d, Director dir, ImTextureRef? tex, string why)
    {
        if (dir.Now[0] != _mainWas) { _mainWas = dir.Now[0]; if (_mainWas == Globe.MoonId) Globe.World = 'M'; else if (_mainWas == Globe.Id) Globe.World = 'E'; }
        if (dir.Now[0] is Globe.Id or Globe.MoonId) { Globe.Page(d, "main", 1600, 900, true, () => Ends(dir)); return; }
        Picture(0, 1600, 900, d, dir, tex, why, 34);
        Ends(dir);
        // the band below, as in a broadcast: the booster at the left, the ship at the right, the clock between them
        Fill(0, 716, 1600, 184, Veil);
        Half(d.Boost, 24, d.Apart || !d.Ship.There); Half(d.Ship, 1000, true);
        Text(800, 748, 58, Clock(d.T), White, 0);
        Say(800, 826, 380, 32, d.Title, Grey, 0, 2);
    }

    private static bool Ends(Director dir)
    {
        bool hit = false;
        if (Button(1376, 14, 100, 62, "<", 0, false, 38)) { Pressed = "turn 0 -1"; hit = true; }
        if (Button(1486, 14, 100, 62, ">", 0, false, 38)) { Pressed = "turn 0 1"; hit = true; }
        if (Button(1220, 14, 146, 62, dir.Auto ? "AUTO ON" : "AUTO OFF", 0, dir.Auto, 28)) { Pressed = "free"; hit = true; }
        return hit;
    }

    /// <summary>numbers: before they part both move together, the ship's side has them.</summary>
    private static void Half(Side s, float x, bool numbers)
    {
        if (!s.There) return;
        Engines(s.Dots, x + 78, 808, 74);
        Text(x + 172, 730, 30, s.Name, Grey);
        if (numbers)
        {
            Text(x + 172, 764, 30, "SPEED", Dim); Text(x + 420, 756, 42, Kmh(s.Speed), White, 1); Text(x + 430, 766, 28, "km/h", Dim);
            Text(x + 172, 808, 30, "ALTITUDE", Dim); Text(x + 420, 800, 42, Alt(s.Alt), White, 1); Text(x + 430, 810, 28, "km", Dim);
        }
        if (!double.IsNaN(s.Prop)) { Text(x + 172, 855, 28, "PROP", Dim); Bar(x + 262, 866, 240, 14, s.Prop, s.Prop < .1 ? Mind : White); }
    }

    /// <summary>The engines from below: burning white, off dark, dead red.</summary>
    private static void Engines(List<EngineModes.Dot> dots, float x, float y, float r)
    {
        Ring(x, y, r, Rule, 3);
        if (dots.Count == 0) return;
        float cy = dots.Average(q => q.Y), cz = dots.Average(q => q.Z), far = .1f;
        foreach (EngineModes.Dot q in dots) far = Math.Max(far, MathF.Sqrt((q.Y - cy) * (q.Y - cy) + (q.Z - cz) * (q.Z - cz)) + (q.Ring == 4 ? 1.33f : .65f));          // to the far edge of the bells: none stands over the ring
        float k = (r - 5) / far;
        foreach (EngineModes.Dot q in dots) Disc(x + (q.Y - cy) * k, y - (q.Z - cz) * k, (q.Ring == 4 ? 1.22f : .56f) * k, q.State == 0 ? No : q.State == 2 ? White : q.Doubt ? Mind : Rule);
    }

    private static void Small(int i, RoomData d, Director dir, ImTextureRef? tex, string why)
    {
        Picture(i, 780, 441, d, dir, tex, why, 32);
        if (In(0, 0, 780, 441)) Frame(0, 0, 780, 441, Blue, 5);
        if (Button(568, 10, 96, 60, "<", 0, false, 36)) Pressed = $"turn {i} -1";
        else if (Button(674, 10, 96, 60, ">", 0, false, 36)) Pressed = $"turn {i} 1";
        else if (Hit(0, 74, 780, 367)) Pressed = $"swap {i}";
    }

    private static double Nice(double x)
    {
        double p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(x, 1e-9))));
        foreach (double m in new[] { 1, 2, 4, 8 }) if (m * p >= x) return m * p;          // four even steps
        return 10 * p;
    }

    /// <summary>How high, and how far from the pad.</summary>
    private static void Path(RoomData d)
    {
        Fill(0, 0, 780, 441, Bg);
        Text(20, 12, 32, "FLIGHT PATH", White);
        if (Button(630, 10, 138, 44, "GLOBE", 0, false, 22)) _profile = false;
        var all = new[] { d.Boost, d.Ship }.Where(s => s.There).ToList();
        double w = 10, h = 10;
        foreach (Side s in all) { w = Math.Max(w, s.Down / 1000); h = Math.Max(h, s.Alt / 1000); foreach (var (x, y) in s.Trail) { w = Math.Max(w, x); h = Math.Max(h, y); } }
        w = Nice(w * 1.05); h = Nice(h * 1.1);
        const float x0 = 92, y0 = 384, x1 = 756, y1 = 66;
        float X(double v) => (float)(x0 + (x1 - x0) * v / w);
        float Y(double v) => (float)(y0 - (y0 - y1) * v / h);
        for (int i = 0; i <= 4; i++)
        {
            Fill(x0, Y(h * i / 4) - 1, x1 - x0, 2, i == 0 ? Dim : Card);
            Text(x0 - 10, Y(h * i / 4) - 17, 27, $"{h * i / 4:0.#}", Dim, 1);
            if (i > 0) Text(X(w * i / 4), y0 + 8, 27, $"{w * i / 4:#,0.#}", Dim, i == 4 ? 1 : 0);
        }
        Text(x0, y0 + 8, 27, "km", Dim);
        foreach (Side s in all)
        {
            Col c = s.Booster ? Mind : Blue;
            if (!d.Apart && s.Booster && d.Ship.There) continue;
            for (int i = 1; i < s.Trail.Count; i++) Line(X(s.Trail[i - 1].down), Y(s.Trail[i - 1].alt), X(s.Trail[i].down), Y(s.Trail[i].alt), c, 5);
            float px = X(s.Down / 1000), py = Y(s.Alt / 1000);
            Disc(px, py, 10, c);
            bool left = px > 560;
            Text(px + (left ? -18 : 18), py - 38, 30, d.Apart ? s.Name : d.Title.Length > 14 ? s.Name : d.Title, White, left ? 1 : -1);
        }
    }

    /// <summary>Before a launch the GO / NO GO, line by line; in flight what has happened.</summary>
    private static void Board(RoomData d)
    {
        Fill(0, 0, 780, 441, Bg);
        if (d.Rows.Count > 0)
        {
            Text(20, 12, 32, "GO / NO GO", White);
            Text(760, 12, 32, d.Verdict, Of(d.VerdictLevel), 1);
            float h = Math.Min(42, 380f / d.Rows.Count);
            for (int i = 0; i < d.Rows.Count; i++)
            {
                PollRow r = d.Rows[i];
                float y = 60 + i * h;
                Fill(20, y + h * .26f, h * .48f, h * .48f, Of(r.Level));
                Text(58, y + 4, 29, r.Label, White);
                if (r.Level >= 0) Say(760, y + 4, 684 - W(r.Label, 29), 28, r.Value, r.Level <= 1 ? Grey : Of(r.Level), 1);
            }
            return;
        }
        if (Asked(d) is { Call: { } call } whose)
        {
            Text(20, 10, 30, $"{whose.Name}: GO / NO GO FOR THE CATCH", White);
            CallRows(call, 20, 52, 740, 318);
            float bw = (740f - (call.Buttons.Count - 1) * 12) / call.Buttons.Count;
            for (int i = 0; i < call.Buttons.Count; i++) if (Button(20 + i * (bw + 12), 376, bw, 56, call.Buttons[i].label, call.Buttons[i].style, false, 27)) Pressed = $"call {(whose.Booster ? "boost" : "ship")} {call.Buttons[i].key}";
            return;
        }
        Text(20, 12, 32, "WHAT HAS HAPPENED", White);
        if (d.Events.Count == 0) { Say(20, 74, 740, 29, d.Status.Length > 0 ? d.Status : "Nothing yet.", Grey, -1, 3); return; }
        int from = Math.Max(0, d.Events.Count - 9);
        for (int i = from; i < d.Events.Count; i++)
        {
            var (t, what, level) = d.Events[i];
            float y = 62 + (i - from) * 41;
            bool last = i == d.Events.Count - 1;
            Text(20, y, 29, Clock(t), last ? Blue : Dim);
            Say(268, y, 494, 30, what, level == 0 ? last ? White : Grey : Of(level));
        }
    }

    // ------------------------------------------------------------------ the desks
    private static void Head(string title, string right = "", Col? c = null)
    {
        Fill(0, 0, 960, 563, Bg);
        Fill(0, 0, 960, 52, Card);
        Text(20, 11, 28, title, White);
        Say(940, 13, Math.Min(520, 890 - W(title, 28)), 24, right, c ?? Grey, 1);
    }

    private static readonly string[] Tiles = { "MIDDLE", "UPPER LEFT", "LOWER LEFT" };

    private static int _tabs, _desk;                       // the first flight of the row, on the cameras' page and on the director's
    private static string _browse = "", _followed = "";                    // the flight whose cameras are looked at, "" the one that is followed
    private static readonly int[] _sheet = new int[3];      // the sheet of each column

    /// <summary>A row of flights; what does not fit comes with the arrows. Returns the one pressed.</summary>
    private static string Row(List<(string id, string name, string where, bool on)> l, float y, float h, float size, ref int first, Func<string, bool> lit, bool where)
    {
        string hit = "";
        first = Math.Clamp(first, 0, Math.Max(0, l.Count - 1));
        float x = 16, end = 944;
        float Wide(int i) => Math.Clamp(Math.Max(W(l[i].name, size) + 28, where ? W(l[i].where, 17) + 12 : 0), 110, 250);
        float all = 0;
        for (int i = 0; i < l.Count; i++) all += Wide(i) + 10;
        if (all - 10 <= end - x) first = 0;
        else
        {
            if (Button(836, y, 50, h, "<", first > 0 ? 0 : -1, false, size)) first--;
            end = 826;
        }
        int k = first;
        for (; k < l.Count; k++)
        {
            float w = Wide(k);
            if (x + w > end) break;
            if (Button(x, y, w, h, l[k].name, 0, lit(l[k].id), size)) hit = l[k].id;
            if (where) Say(x + 6, y + h + 5, w, 17, Short(l[k].where, w, 17), Grey);
            x += w + 10;
        }
        if (end < 900 && Button(894, y, 50, h, ">", k < l.Count ? 0 : -1, false, size)) first++;
        return hit;
    }

    /// <summary>All the cameras there are, for the three pictures of the wall: the site's, and those of any flight.</summary>
    private static void Cameras(RoomData d, Director dir)
    {
        Head("CAMERAS", "press a picture, then its camera");
        for (int i = 0; i < 3; i++)
        {
            float x = 16 + i * 236;
            if (Button(x, 60, 226, 40, Tiles[i], 0, Tile == i, 22)) Tile = i;
            Say(x + 6, 104, 222, 17, (d.Cams.Find(c => c.Id == dir.Now[i]) ?? dir.Shown(i))?.Full ?? "none", Grey);
        }
        if (Button(728, 60, 216, 40, dir.Auto ? "AUTO IS ON" : "AUTO IS OFF", 0, dir.Auto, 22)) Pressed = "free";
        Text(732, 104, 17, dir.Auto ? "change by themselves" : "stay as they are", Dim);
        // whose
        string on = d.Flights.Find(f => f.on).id ?? "";
        if (on != _followed || !d.Flights.Exists(f => f.id == _browse)) { _browse = _followed = on; _sheet[1] = _sheet[2] = 0; }          // another one is followed: its cameras
        if (d.Flights.Count > 0 && Row(d.Flights, 130, 36, 20, ref _tabs, id => id == _browse, false) is { Length: > 0 } hit) { _browse = hit; _sheet[1] = _sheet[2] = 0; }
        string[] two = _browse.Length > 0 ? _browse.Split('|') : new[] { "", "" };
        float cx = 16;
        for (int g = 0; g < 3; g++)
        {
            string craft = g == 1 ? two[1] : g == 2 ? two[0] : "", name = g == 0 ? "STARBASE" : g == 1 ? "BOOSTER " + craft : "SHIP " + craft;
            var of = d.Cams.Where(c => g == 0 ? c.Group == 'P' : craft.Length > 0 && c.Craft == craft).ToList();
            const int rows = 7;
            bool pair = of.Count > rows;
            int per = pair ? rows * 2 : rows, sheets = Math.Max(1, (of.Count + per - 1) / per);
            _sheet[g] = Math.Min(_sheet[g], sheets - 1);
            Say(cx + 4, 178, sheets > 1 ? 180 : 292, 20, name, Grey);
            if (sheets > 1 && Button(cx + 190, 174, 108, 28, $"MORE {_sheet[g] + 1}/{sheets}", 0, false, 17)) _sheet[g] = (_sheet[g] + 1) % sheets;
            if (of.Count == 0) Text(cx + 4, 212, 19, craft.Length == 0 && g > 0 ? "not in this flight" : "no camera", Dim);
            for (int i = _sheet[g] * per; i < Math.Min(of.Count, (_sheet[g] + 1) * per); i++)
            {
                int q = i - _sheet[g] * per;
                float w = pair ? 145 : 300, x = cx + (pair ? q % 2 * 153 : 0), y = 206 + (pair ? q / 2 : q) * 50;
                int at = Array.IndexOf(dir.Now, of[i].Id);
                if (Button(x, y, w, 43, pair ? of[i].Name.Replace("FORWARD", "FWD") : of[i].Name, 0, at == Tile, pair ? 17 : 21)) Pressed = $"cam {Tile} {of[i].Id}";
                if (at >= 0) Disc(x + w - 10, y + 9, 5, No);
            }
            cx += 316;
        }
    }

    private static void Verdict(RoomData d, float y)
    {
        // the buttons of the GO / NO GO itself, the start of the count, or its end
        if (d.Buttons.Count > 0)
        {
            float w = (928f - (d.Buttons.Count - 1) * 10) / d.Buttons.Count;
            for (int i = 0; i < d.Buttons.Count; i++) if (Button(16 + i * (w + 10), y, w, 66, d.Buttons[i].label, d.Buttons[i].style, false, d.Buttons.Count > 3 ? 20 : 26)) Pressed = "poll " + d.Buttons[i].key;
        }
        else if (d.Counting) { if (Button(16, y, 928, 66, "STOP THE COUNT", 2, false, 28)) Pressed = "abort"; }
        else if (d.CanLaunch) { if (Button(16, y, 928, 66, d.ToDepot ? "START THE CHECKS, THEN TO THE DEPOT" : "START THE CHECKS AND THE LAUNCH", 1, false, 28)) Pressed = "launch"; }
        else if (!NotYet(d, y)) Say(480, y + 18, 900, 24, d.Status, Grey, 0, 2);
    }

    /// <summary>The flight director's: which flight, each console's word, and the buttons.</summary>
    private static void Flight(RoomData d)
    {
        Head("", d.Verdict.Length > 0 ? d.Verdict : Clock(d.T), d.Verdict.Length > 0 ? Of(d.VerdictLevel) : White);
        Desks(d);
        Speed(d, 560);
        if (Row(d.Flights, 62, 44, 22, ref _desk, id => d.Flights.Exists(f => f.id == id && f.on), true) is { Length: > 0 } hit) Pressed = "follow " + hit;
        if (d.Flights.Count == 0) Text(20, 72, 22, "Nothing stands on a pad and nothing flies.", Grey);
        if (d.Rows.Count == 0 && Asked(d) is { Call: { } call } whose) CallRows(call, 16, 142, 928, 336);
        else if (d.Rows.Count > 0)
            for (int i = 0; i < d.Rows.Count; i++)
            {
                PollRow r = d.Rows[i];
                float y = 142 + i * 36;
                Fill(16, y, 928, 33, Card);
                Fill(16, y, 8, 33, Of(r.Level));
                Text(38, y + 5, 21, ControlPlan.Duty.FirstOrDefault(q => q.line == r.Label).seat ?? "", Dim);
                Text(190, y + 5, 22, r.Label, White);
                if (r.Level >= 0) Say(836, y + 5, 330, 21, r.Value, Grey, 1);
                Text(930, y + 5, 21, r.Level switch { 1 or 2 => "GO", 3 => "NO GO", 0 => "...", _ => "" }, Of(r.Level), 1);
            }
        else
        {
            Text(20, 142, 22, "WHAT HAS HAPPENED", Grey);
            int from = Math.Max(0, d.Events.Count - 8);
            for (int i = from; i < d.Events.Count; i++) { Text(20, 178 + (i - from) * 36, 24, Clock(d.Events[i].t), Dim); Text(230, 178 + (i - from) * 36, 24, d.Events[i].what, d.Events[i].level == 0 ? White : Of(d.Events[i].level)); }
            if (d.Events.Count == 0) Text(20, 178, 24, "Nothing yet.", Dim);
        }
        if (!Foot(d, 485)) { if (d.Stop is { } stop) Ask(16, 485, 928, 62, stop, "ship"); else Verdict(d, 485); }
    }

    private static void Value(float x, float y, string label, string value, Col? c = null) { Text(x, y, 20, label, Dim); Text(x, y + 22, 38, value, c ?? White); }

    /// <summary>One console's own system, large, and its word.</summary>
    private static void Console(RoomData d, string duty)
    {
        if (duty is "SHIP" or "BOOSTER") { CraftPage(d, duty == "SHIP" ? d.Ship : d.Boost, true, duty); return; }
        string line = ControlPlan.Duty.FirstOrDefault(q => q.seat == duty).line ?? "";
        PollRow row = d.Rows.Find(r => r.Label == line);
        bool asked = row.Label != null;
        Head(duty, asked ? row.Level switch { 1 or 2 => "GO", 3 => "NO GO", 0 => "CHECKING", _ => "WAITING" } : Clock(d.T), asked ? Of(row.Level) : White);
        Speed(d, 560);
        Say(20, 64, 920, 24, asked && row.Level >= 0 ? row.Value : line, asked && row.Level > 1 ? Of(row.Level) : Grey);
        Side s = duty is "S GIMBAL" or "FLAPS" ? d.Ship : d.Boost;
        switch (duty)
        {
            case "B GIMBAL" or "S GIMBAL":
            {
                var poll = s.Booster ? d.Dots : d.Dots2;
                Fill(16, 104, 400, 372, Card);
                if (!s.There) { Text(216, 276, 24, "not in this flight", Dim, 0); break; }
                Bay(s.Kind, s.Dots, 216, 290, 176, poll.Count > 0 ? poll : null);
                int ready = s.Dots.Count(q => q.State != 0);
                void Big(int i, string l, string v, Col? c = null) { float bx = 426 + i % 2 * 262, by = 104 + i / 2 * 126; Fill(bx, by, 256, 120, Card); Text(bx + 14, by + 12, 20, l, Dim); float z = Into(v, 40, 228); Text(bx + 14, by + 72 - z * .56f, z, v, c ?? White); }
                Big(0, "BURNING", s.Burns ? $"{s.Lit} of {s.Engines}" : "none"); Big(1, "THRUST", s.Burns ? $"{s.Thrust / 1e6:0.0} MN" : "0 MN");
                Big(2, "THROTTLE", s.Burns ? $"{s.Throttle * 100:0} %" : "0 %"); Big(3, "GOOD", s.Engines == 0 ? "none aboard" : $"{ready} of {s.Engines}", s.Engines == 0 ? Grey : ready < s.Engines ? Mind : Go);
                Big(4, "PROPELLANT", $"{s.LoxT + s.Ch4T:#,0} t"); Big(5, "SPEED", Kmh(s.Speed) + " km/h");
                break;
            }
            case "GRID FINS":
                Fill(16, 104, 300, 372, Card);
                if (d.Boost.There) { Area(16, 104, 300, 372); ControlArt.Draw("booster_top", 166, 290, 15.5f); Area(); for (int i = 0; i < Math.Min(d.FinAt.Count, d.Fins.Length); i++) { var (fy, fz) = d.FinAt[i]; float fr = Math.Max(MathF.Sqrt(fy * fy + fz * fz), .1f), px = 166 + fy / fr * 116, py = 290 - fz / fr * 116; Disc(px, py, 17, Veil); Text(px, py - 14, 24, $"{i + 1}", Math.Abs(d.Fins[i]) > .01 ? Blue : White, 0); } }
                Bars(d.Fins.Select(a => (a / Math.Max(d.FinMax, .01), $"{a * 180 / Math.PI:+0.0;-0.0;0.0} deg")).ToList(), "FIN", true); break;
            case "FLAPS":
                Fill(16, 104, 300, 372, Card);
                if (d.Ship.There) { Craft(d.Ship.Kind, 166, 290, 6.6f, 0, 0, null, "front"); for (int i = 0; i < Math.Min(d.FlapAt.Count, d.Flaps.Length); i++) { var (right, high) = d.FlapAt[i]; float px = 166 + (right ? 88 : -88), py = high ? 172 : 418; Disc(px, py, 17, Veil); Text(px, py - 14, 24, $"{i + 1}", White, 0); } }
                Bars(d.Flaps.Select((a, i) => i < d.FlapRange.Length && d.FlapRange[i].hi > d.FlapRange[i].lo ? ((a - d.FlapRange[i].lo) / (d.FlapRange[i].hi - d.FlapRange[i].lo), $"{a:0} deg") : (0, $"{a:0} deg")).ToList(), "FLAP", false); break;
            case "PROP":
                PropPage(d);
                break;
            case "TOWER":
                if (TowerPage(d)) return;
                break;
            default:
                Text(20, 112, 22, "IN THE AIR", Dim);
                if (d.Sky.Count == 0) Text(20, 144, 34, "The sky is clear.", Go);
                for (int i = 0; i < Math.Min(d.Sky.Count, 9); i++) Say(20, 144 + i * 36, 920, 26, d.Sky[i], White);
                break;
        }
        Foot(d, 485);
    }

    private static void Bars(List<(double k, string say)> all, string name, bool middle)
    {
        if (all.Count == 0) { Text(630, 270, 26, "There are none in this flight.", Dim, 0); return; }
        for (int i = 0; i < Math.Min(all.Count, 6); i++)
        {
            float y = 104 + i * 94;
            Fill(326, y, 618, 86, Card);
            Text(342, y + 10, 24, $"{name} {i + 1}", Grey); Text(930, y + 8, 28, all[i].say, White, 1);
            Fill(342, y + 50, 588, 20, Deep);
            if (middle) { float w = (float)(294 * Math.Clamp(all[i].k, -1, 1)); Fill(w < 0 ? 636 + w : 636, y + 50, Math.Abs(w), 20, Blue); Fill(634.5f, y + 45, 3, 30, White); }
            else Fill(342, y + 50, (float)(588 * Math.Clamp(all[i].k, 0, 1)), 20, Blue);
        }
    }
}
