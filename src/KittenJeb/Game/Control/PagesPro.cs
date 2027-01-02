using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.Poll;
using KittenJeb.Util;
using static KittenJeb.Game.Control.Glassboard;
using Col = Brutal.ImGuiApi.ImColor8;

namespace KittenJeb.Game.Control;

/// <summary>The tower as its console shows it: all of it measured on the real one (ControlRoom.ReadTower).</summary>
internal sealed class TowerLook
{
    public bool There, ArmsMove, Filling;
    /// <summary>From the middle to each arm at the catch point (m); the carriage over the ground, its speed, how far it is turned round the tower (rad).</summary>
    public double Left = 11.5, Right = 11.5, Carriage, LiftV, Yaw;
    /// <summary>How far each arm's own movement has gone (0 open, about .5 shut).</summary>
    public double LeftClip = .3, RightClip = .3;
    public string ShipKind = "ship", HangsKind = "ship";
    /// <summary>What it can be asked, and what it said to that.</summary>
    public List<Order> Orders = new();
    /// <summary>The ship's arm and the mount's hold-downs: 0 on, 1 away. NaN: there is none.</summary>
    public double ShipArm = double.NaN, Clamps = double.NaN;
    /// <summary>What stands on the mount, by name.</summary>
    public string Booster = "", Ship = "";
    /// <summary>What hangs in the arms, and its base over the ground.</summary>
    public string Hangs = "", Job = "";
    public bool HangsBooster;
    public double HangsBase;
    public double Gap => Left + Right;
}

/// <summary>The telemetry and the tower (user 12-28: "este menu y el de los chopstics son un poco meh muy simples mejoralos lvl dios").</summary>
internal static partial class Pages
{
    private static readonly Col Deep = new(9, 13, 19, 255), Sky1 = new(16, 34, 58, 255), Land = new(38, 31, 24, 255), Steel = new(168, 178, 190, 255), SteelLo = new(92, 102, 114, 255), Tile1 = new(34, 38, 46, 255),
        Lox = new(92, 184, 255, 255), Ch4 = new(255, 150, 92, 255), Hot = new(255, 214, 150, 255), GlowB = new(78, 160, 255, 40), GlowA = new(250, 192, 64, 40);

    private const float TurnFrom = 135 * MathF.PI / 180, TurnAll = 270 * MathF.PI / 180;

    /// <summary>A size at which it goes into the width.</summary>
    internal static float Into(string s, float size, float w) { float has = W(s, size); return has <= w ? size : size * w / has; }

    /// <summary>A dial open at the foot: how much of it, what it reads.</summary>
    private static void Dial(float x, float y, float r, double f, string title, string value, string unit, Col c, Col glow)
    {
        f = double.IsFinite(f) ? Math.Clamp(f, 0, 1) : 0;
        Disc(x, y, r + 4, Deep);
        Arc(x, y, r - 9, r, TurnFrom, TurnFrom + TurnAll, Rule);
        for (int i = 0; i <= 9; i++) { float a = TurnFrom + TurnAll * i / 9; Line(x + (r - 18) * MathF.Cos(a), y + (r - 18) * MathF.Sin(a), x + (r - 12) * MathF.Cos(a), y + (r - 12) * MathF.Sin(a), i / 9.0 <= f && f > 0 ? c : Rule, 2); }
        if (f > 0)
        {
            float a = TurnFrom + TurnAll * (float)f;
            Arc(x, y, r - 14, r + 4, TurnFrom, a, glow); Arc(x, y, r - 9, r, TurnFrom, a, c);
            Disc(x + (r - 4.5f) * MathF.Cos(a), y + (r - 4.5f) * MathF.Sin(a), 6.5f, White);
        }
        float size = Into(value, 36, r * 1.42f);
        Text(x, y - size * .62f, size, value, White, 0); Text(x, y + 20, 20, unit, Grey, 0); Text(x, y + r - 14, 20, title, Dim, 0);
    }

    internal static float Tall(string kind) => kind switch { "booster" => 72, "hls" => 52, "cargo" => 52, "depot" => 57, _ => 51 };
    private static readonly Col Shade = new(70, 78, 90, 255);

    /// <summary>A craft as it really looks, from the side; its middle at x, y; its fire is as long as fire is (m).</summary>
    private static void Craft(string kind, float x, float y, float k, float turn, float fire = 0, Col? tint = null, string view = "side")
    {
        float h = Tall(kind) / 2, c = MathF.Cos(turn), s = MathF.Sin(turn);
        (float, float) At(float a, float up) => (x + (a * c + up * s) * k, y + (a * s - up * c) * k);
        if (fire > 0)
        {
            void Flame(float w0, float w1, float l0, float l1, Col q) { var (x0, y0) = At(-w0, -h - l0); var (x1, y1) = At(w0, -h - l0); var (x2, y2) = At(w1, -h - l1); var (x3, y3) = At(-w1, -h - l1); Quad(x0, y0, x1, y1, x2, y2, x3, y3, q); }
            for (int i = 0; i < 7; i++) { float f = i / 7f, g = (i + 1) / 7f; Flame(4.1f - 1.9f * f, 4.1f - 1.9f * g, fire * f, fire * g, new Col(255, 128, 48, (byte)(120 * (1 - f)))); Flame(3f - 2.2f * f, 3f - 2.2f * g, fire * .7f * f, fire * .7f * g, new Col(255, 206, 130, (byte)(200 * (1 - f)))); }
            Flame(2f, .3f, 0, fire * .3f, new Col(255, 250, 240, 235));
        }
        var (bx, by) = At(0, -h);
        if (!ControlArt.Draw(kind + "_" + view, bx, by, k, turn, tint)) Drawn(kind == "booster", x, y, k, turn, false);
    }

    /// <summary>A ship or a booster in plain lines, for a game without the pictures; its middle at x, y; k units to a metre; turned by so much to the right. detail: fins, flaps, tiles.</summary>
    private static void Drawn(bool booster, float x, float y, float k, float turn, bool fire, bool shade = true)
    {
        float c = MathF.Cos(turn), s = MathF.Sin(turn);
        (float, float) At(float a, float up) => (x + (a * c + up * s) * k, y + (a * s - up * c) * k);
        void Q(float a0, float u0, float a1, float u1, float a2, float u2, float a3, float u3, Col q) { var (x0, y0) = At(a0, u0); var (x1, y1) = At(a1, u1); var (x2, y2) = At(a2, u2); var (x3, y3) = At(a3, u3); Quad(x0, y0, x1, y1, x2, y2, x3, y3, q); }
        void Box(float a0, float u0, float a1, float u1, Col q) => Q(a0, u1, a1, u1, a1, u0, a0, u0, q);
        float h = booster ? 36 : 26;                               // half of its length
        if (fire)
        {
            Q(-3.4f, -h, 3.4f, -h, 1.4f, -h - 30, -1.4f, -h - 30, new Col(255, 140, 60, 70)); Q(-2.4f, -h, 2.4f, -h, .8f, -h - 19, -.8f, -h - 19, new Col(255, 200, 120, 150)); Q(-1.3f, -h, 1.3f, -h, .3f, -h - 10, -.3f, -h - 10, White);
        }
        Box(-3.6f, -h - 1.6f, 3.6f, -h, SteelLo);
        if (booster)
        {
            Box(-4.5f, -h, 4.5f, h, Steel); if (shade) { Box(1.6f, -h, 4.5f, h, new Col(120, 130, 143, 255)); Box(-4.5f, -h, -3.2f, h, new Col(206, 214, 222, 255)); }
            Box(-4.5f, h - 3.2f, 4.5f, h - 1.6f, SteelLo); Box(-4.5f, -2, 4.5f, -1.4f, SteelLo); Box(-4.5f, 12, 4.5f, 12.5f, SteelLo);
            Box(-8.6f, h - 9, -4.5f, h - 6.6f, SteelLo); Box(4.5f, h - 9, 8.6f, h - 6.6f, SteelLo); Box(-5.4f, -h, -4.5f, -h + 17, SteelLo); Box(4.5f, -h, 5.4f, -h + 17, SteelLo);
            return;
        }
        // the body, then the nose in slices: the leeward steel at the left, the tiles at the right
        const int n = 9; const float nose = 17;
        float R(float u) => u >= nose ? 0 : 4.5f * MathF.Sqrt(Math.Max(0, 1 - u * u / (nose * nose)));
        float top = h - nose;
        Box(-4.5f, -h, .6f, top, Steel); Box(.6f, -h, 4.5f, top, Tile1); if (shade) Box(-4.5f, -h, -3.2f, top, new Col(206, 214, 222, 255));
        for (int i = 0; i < n; i++)
        {
            float u0 = nose * i / n, u1 = nose * (i + 1) / n, r0 = R(u0), r1 = R(u1);
            Q(-r1, top + u1, r1 * .13f, top + u1, r0 * .13f, top + u0, -r0, top + u0, Steel); Q(r1 * .13f, top + u1, r1, top + u1, r0, top + u0, r0 * .13f, top + u0, Tile1);
        }
        Q(4.5f, -h + 13, 8.2f, -h + 6, 8.2f, -h, 4.5f, -h, SteelLo); Q(3.9f, top + 9.5f, 6.6f, top + 5, 6.6f, top + 1, 4.4f, top + 1, SteelLo);
        Box(-4.5f, -h + 14, 4.5f, -h + 14.5f, SteelLo);
    }

    /// <summary>A bar in pieces, as on a panel.</summary>
    private static void Cells(float x, float y, float w, float h, double f, Col c, int n = 20)
    {
        f = double.IsFinite(f) ? Math.Clamp(f, 0, 1) : 0;
        float step = w / n;
        for (int i = 0; i < n; i++)
        {
            float part = (float)Math.Clamp(f * n - i, 0, 1);
            Fill(x + i * step, y, step - 2.5f, h, Rule);
            if (part > 0) Fill(x + i * step, y, (step - 2.5f) * part, h, c);
        }
    }

    private static void Fact(float x, float y, float w, string label, string value, Col? c = null)
    {
        Fill(x, y, w, 60, Deep); Fill(x, y, w, 2, Rule);
        Text(x + 8, y + 7, Into(label, 19, w - 12), label, Dim);
        float size = Into(value, 28, w - 14);
        Text(x + 8, y + 43 - size * .55f, size, value, c ?? White);
    }

    internal static double SpeedPart(double ms) => Math.Sqrt(Math.Max(ms, 0) / 7800);
    internal static double HeightPart(double m) => Math.Log10(1 + Math.Max(m, 0) / 100) / Math.Log10(1 + 400000 / 100.0);

    /// <summary>All the numbers of both.</summary>
    private static void Numbers(RoomData d)
    {
        Head("TELEMETRY", Clock(d.T), double.IsNaN(d.T) ? Grey : d.T < 0 ? Mind : White);
        int k = 0;
        foreach (Side s in new[] { d.Ship, d.Boost }) Half2(d, s, 16 + k++ * 472);
    }

    private static void Half2(RoomData d, Side s, float x)
    {
        Col c = s.Booster ? Mind : Blue, glow = s.Booster ? GlowA : GlowB;
        Fill(x, 62, 456, 485, Card); Fill(x, 62, 456, 4, s.There ? c : Rule);
        string kind = s.Booster ? "BOOSTER" : "SHIP";
        Text(x + 16, 76, 22, kind, s.There ? c : Dim); Text(x + 16 + W(kind, 22) + 12, 70, 32, s.Name, White);
        if (!s.There) { Craft(s.Kind, x + 228, 296, 4.6f, 0, 0, Shade); Text(x + 228, 510, 24, "not in this flight", Grey, 0); return; }
        Area(x, 62, 456, 485);
        if (Button(x + 336, 72, 106, 34, "ORDERS", s.Call != null ? 1 : 0, false, 20)) _view[_pane] = s.Booster ? "boost" : "ship";
        string say = s.Call != null ? "GO / NO GO?" : s.Caught ? "in the arms" : s.Ground ? "on the ground" : s.Say;
        say = Short(say, x + 326 - (x + 16 + W(kind, 22) + 24 + W(s.Name, 32)) - 12, 20);
        float sx = x + 16 + W(kind, 22) + 24 + W(s.Name, 32), sw = Math.Min(W(say, 20) + 22, x + 326 - sx); if (sw > 40) { Fill(x + 326 - sw, 74, sw, 30, s.Call != null ? new Col(88, 62, 10, 255) : s.Ground ? CardHi : s.Burns ? new Col(60, 34, 12, 255) : new Col(18, 46, 82, 255)); Say(x + 326 - sw / 2, 78, sw - 12, 20, say, White, 0); }

        // how fast, how high, and how it stands in the air
        Dial(x + 84, 190, 66, SpeedPart(s.Speed), "SPEED", Kmh(s.Speed), "km/h", c, glow);
        bool near = s.Alt < 10000;
        Dial(x + 372, 190, 66, HeightPart(s.Alt), "HEIGHT", near ? $"{s.Alt:#,0}" : s.Alt < 1e6 ? $"{s.Alt / 1000:#,0.0}" : $"{s.Alt / 1000:#,0}", near ? "m" : "km", c, glow);
        Stands(s, x + 228, 186, 64);
        Text(x + 228, 255, 20, Nose(s), Grey, 0);

        // what matters now
        var facts = new (string l, string v, Col? c)[4];
        int ready = s.Dots.Count(q => q.State != 0);
        if (s.Ground) { facts[0] = ("STANDS AT", s.At.Length > 0 ? s.At : "the ground", null); facts[1] = ("PROPELLANT", $"{s.LoxT + s.Ch4T:#,0} t", null); facts[2] = ("ENGINES", s.Engines == 0 ? "none" : $"{ready} of {s.Engines}", s.Engines == 0 ? Grey : ready < s.Engines ? Mind : Go); facts[3] = ("TANKS", s.Filling ? "filling" : s.LoxT + s.Ch4T < 1 ? "empty" : "closed", s.Filling ? Blue : null); }
        else
        {
            facts[0] = ("UP / DOWN", $"{s.Vert:+#,0;-#,0;0} m/s", s.Vert < -1 ? Mind : null); facts[3] = ("FROM PAD", Dist(s.Down), null);
            if (s.Pe > 0) { facts[1] = ("HIGHEST", s.Ap > 1e9 ? "escapes" : Dist(s.Ap), null); facts[2] = ("LOWEST", Dist(s.Pe), null); }
            else if (s.Alt < 70000) { facts[1] = ("MACH", double.IsNaN(s.Mach) ? "none" : $"{s.Mach:0.00}", s.Mach is > .95 and < 1.05 ? Mind : null); facts[2] = ("AIR PUSH", $"{s.Q / 1000:0.0} kPa", s.Q > 30000 ? Mind : null); }
            else { facts[1] = ("TOP AT", s.Ap > 1e9 ? "escapes" : Dist(Math.Max(s.Ap, 0)), null); facts[2] = ("PATH", "falls back", Grey); }
        }
        for (int i = 0; i < 4; i++) Fact(x + 14 + i * 108, 284, 102, facts[i].l, facts[i].v, facts[i].c);

        // the engines from below, in the ring of their thrust
        float ex = x + 96, ey = 448;
        Arc(ex, ey, 78, 85, TurnFrom, TurnFrom + TurnAll, Rule);
        if (s.Burns) { float a = TurnFrom + TurnAll * (float)Math.Clamp(s.Throttle, 0, 1); Arc(ex, ey, 74, 89, TurnFrom, a, new Col(255, 170, 80, 50)); Arc(ex, ey, 78, 85, TurnFrom, a, Hot); }
        Bay(s.Kind, s.Dots, ex, ey, 73);
        float tx = x + 200;
        Text(tx, 354, 20, "THRUST", Dim); Text(tx, 374, 34, s.Burns ? $"{s.Thrust / 1e6:0.0} MN" : "engines off", s.Burns ? White : Grey);
        if (s.Burns) { Text(x + 442, 354, 20, $"{s.Throttle * 100:0} %", Hot, 1); Text(x + 442, 382, 22, $"{s.Lit} of {s.Engines}", s.Lit < s.Engines ? Grey : Go, 1); }
        Tank("OXYGEN", s.Lox, s.LoxT, tx, 418, Lox); Tank("METHANE", s.Ch4, s.Ch4T, tx, 460, Ch4);
        // the last minutes: how high (filled) and how fast (line)
        Fill(tx, 503, 242, 36, Deep);
        if (s.Past.Count > 2)
        {
            float hi = Math.Max(s.Past.Max(p => p.alt), 1), fast = Math.Max(s.Past.Max(p => p.speed), 1), step = 242f / (s.Past.Count - 1);
            for (int i = 1; i < s.Past.Count; i++)
            {
                float x0 = tx + (i - 1) * step, x1 = tx + i * step, a0 = 539 - 33 * Math.Max(s.Past[i - 1].alt, 0) / hi, a1 = 539 - 33 * Math.Max(s.Past[i].alt, 0) / hi;
                Quad(x0, a0, x1, a1, x1, 539, x0, 539, s.Booster ? new Col(96, 74, 26, 255) : new Col(26, 60, 104, 255));
                Line(x0, 538 - 32 * s.Past[i - 1].speed / fast, x1, 538 - 32 * s.Past[i].speed / fast, White, 2);
            }
        }
        else Text(tx + 121, 510, 20, "no flight yet", Dim, 0);
        Area();
    }

    private static string Nose(Side s) => s.Ground ? "upright" : s.Pitch < -.5 ? $"nose {-s.Pitch:0} deg down" : $"nose {s.Pitch:0} deg up";

    /// <summary>How it stands in the air: the sky and the ground, and the craft with its fire, all inside the glass.</summary>
    private static void Stands(Side s, float x, float y, float r)
    {
        float tall = Tall(s.Kind), fire = s.Burns ? 9 + 7 * (float)Math.Clamp(s.Throttle, 0, 1) : 0, k = (r - 7) * 2 / MathF.Sqrt((tall + 18) * (tall + 18) + 144), tilt = (float)((90 - s.Pitch) * Math.PI / 180);
        Disc(x, y, r, Sky1);
        // the horizon at a third
        float low = .32f; Cap(x, y, r, low, Land); float cut = r * MathF.Sin(low), half = r * MathF.Cos(low); Line(x - half, y + cut, x + half, y + cut, SteelLo, 2);
        for (int i = 0; i < 12; i++) { float a = i * MathF.PI / 6, l = i % 3 == 0 ? 9 : 5; Line(x + (r - 2) * MathF.Cos(a), y + (r - 2) * MathF.Sin(a), x + (r - 2 - l) * MathF.Cos(a), y + (r - 2 - l) * MathF.Sin(a), Grey, 2); }
        // the craft and its fire, their middle in the middle
        Craft(s.Kind, x + MathF.Sin(tilt) * fire / 2 * k, y - MathF.Cos(tilt) * fire / 2 * k, k, tilt, fire);
        Ring(x, y, r, Rule, 3);
    }

    /// <summary>The part of a disc under a level line.</summary>
    private static void Cap(float x, float y, float r, float from, Col c)
    {
        const int n = 16;
        float span = MathF.PI - 2 * from, y0 = y + r * MathF.Sin(from);
        for (int i = 0; i < n; i++)
        {
            float a = from + span * i / n, b = from + span * (i + 1) / n, xa = x + r * MathF.Cos(a), xb = x + r * MathF.Cos(b);
            Quad(xb, y0, xa + .4f, y0, xa + .4f, y + r * MathF.Sin(a), xb, y + r * MathF.Sin(b), c);
        }
    }

    private static void Tank(string name, double f, double t, float x, float y, Col c)
    {
        Text(x, y, 20, name, Dim); Text(x + 160, y, 20, $"{f * 100:0} %", f < .03 ? Grey : White, 1); Text(x + 242, y, 20, $"{t:#,0} t", Grey, 1);
        Cells(x, y + 24, 244, 11, f, c, 24);
    }

    /// <summary>The engines from below, in the real skirt, each where it is and as big as it is: burning ones shine, what is broken is ringed in red, what is doubted in amber. r: the hull's edge.</summary>
    private static void Bay(string kind, List<EngineModes.Dot> dots, float x, float y, float r, List<PollDot>? poll = null)
    {
        bool boost = kind == "booster";
        int whole = boost ? 33 : kind is "ship" ? 6 : 6;
        float cy = 0, cz = 0;                    // docked to another, it is off that one's axis
        if (dots.Count >= whole) { cy = dots.Average(q => q.Y); cz = dots.Average(q => q.Z); }
        float hull = 4.6f;                       // m, to the far edge of the outermost bell, fire and ring with it
        foreach (EngineModes.Dot q in dots) hull = Math.Max(hull, MathF.Sqrt((q.Y - cy) * (q.Y - cy) + (q.Z - cz) * (q.Z - cz)) + (q.Ring == 4 ? 1.33f : .65f) * (q.State == 2 ? 1.12f : 1) + .05f);
        float k = (r - 2) / Math.Min(hull, 6);
        if (!ControlArt.Draw(kind + "_bay", x, y, k)) Disc(x, y, r, Deep);
        Ring(x, y, r - .5f, SteelLo, 2);
        bool few = dots.Count == 0 && (poll == null || poll.Count == 0);
        if (few) { Fill(x - r * .62f, y - 16, r * 1.24f, 32, Veil); Text(x, y - 12, Math.Min(21, r * .2f), "NO ENGINES", White, 0); return; }
        foreach (EngineModes.Dot q in dots)
        {
            bool vac = q.Ring == 4; float px = x + (q.Y - cy) * k, py = y - (q.Z - cz) * k, b = (vac ? 1.33f : .65f) * k;
            int level = q.State == 0 ? 3 : q.Doubt ? 2 : 0;
            if (poll != null) { float best = .5f; foreach (PollDot o in poll) { float far = MathF.Sqrt((o.Y - q.Y) * (o.Y - q.Y) + (o.Z - q.Z) * (o.Z - q.Z)); if (far < best) { best = far; level = o.Level; } } }
            Disc(px, py, b, new Col(20, 22, 26, 255));
            ControlArt.Draw(vac ? "bell_vac" : "bell_sl", px, py, k, 0, level == 3 ? new Col(255, 120, 110, 255) : null);
            if (q.State == 2) { Disc(px, py, b * 1.12f, new Col(255, 150, 60, 80)); Disc(px, py, b * .9f, new Col(255, 176, 92, 210)); Disc(px, py, b * .62f, Hot); Disc(px, py, b * .36f, White); }
            else Ring(px, py, b - .6f, level switch { 3 => No, 2 => Mind, 4 => Of(4), 1 => Go, _ => SteelLo }, Math.Max(1.2f, b * (poll != null || level > 1 ? .17f : .07f)));
        }
    }

    /// <summary>The loading: each craft with its two tanks at the height they have in it, as full as they are.</summary>
    private static void PropPage(RoomData d)
    {
        int n = 0;
        foreach (Side q in new[] { d.Boost, d.Ship })
        {
            float x = 16 + n++ * 472;
            Col c = q.Booster ? Mind : Blue;
            Fill(x, 100, 456, 376, Card); Fill(x, 100, 456, 4, q.There ? c : Rule);
            string kind = q.Booster ? "BOOSTER" : "SHIP"; Text(x + 16, 114, 22, kind, q.There ? c : Dim); Text(x + 16 + W(kind, 22) + 12, 108, 32, q.Name, White);
            if (!q.There) { Text(x + 228, 280, 26, "not in this flight", Grey, 0); continue; }
            // methane above, oxygen below, in a hull cut open
            float hx = x + 34, top = 160, w = 112, h = 296, m = top + h * (q.Booster ? .40f : .44f);
            Craft(q.Kind, x + 410, 448 - Tall(q.Kind) / 2 * 3.85f, 3.85f, 0); Fill(hx - 6, top, w + 12, h, SteelLo); Fill(hx, top + 4, w, h - 8, Deep);
            void Level(float y0, float y1, double f, Col lq) { float l = (float)((y1 - y0) * Math.Clamp(f, 0, 1)); Fill(hx, y1 - l, w, l, lq); if (l > 3) { Fill(hx, y1 - l, w, 3, White); Fill(hx, y1 - l, 14, l, new Col(255, 255, 255, 36)); } for (int i = 1; i < 4; i++) Fill(hx + w - 16, y0 + (y1 - y0) * i / 4, 16, 2, SteelLo); }
            Level(top + 4, m - 3, q.Ch4, Ch4); Level(m + 3, top + h - 4, q.Lox, Lox); Fill(hx - 6, m - 3, w + 12, 6, Steel);
            void Say(string name, double f, double t, float y, Col lq) { Fill(x + 172, y + 4, 5, 84, lq); Text(x + 190, y, 21, name, Grey); Text(x + 190, y + 22, 48, $"{f * 100:0.0} %", White); Text(x + 190, y + 72, 22, $"{t:#,0.0} t", Grey); }
            Say("METHANE", q.Ch4, q.Ch4T, 170, Ch4); Say("OXYGEN", q.Lox, q.LoxT, 290, Lox);
            Fill(x + 172, 408, 190, 48, q.Filling ? new Col(18, 46, 82, 255) : Deep); Text(x + 267, 420, 22, q.Filling ? "being filled" : q.LoxT + q.Ch4T < 1 ? "empty" : q.Burns ? "burning" : "closed", q.Filling ? White : Grey, 0);
        }
        if (d.Buttons.Count == 0 && !d.Counting && !d.CanLaunch && !(Asked(d) == null && NotYet(d, 486))) { Fill(16, 486, 928, 60, Card); Say(480, 502, 900, 24, d.Status.Length > 0 ? d.Status : "Nothing is being loaded.", Grey, 0, 2); }
    }

    // ------------------------------------------------------------------ the tower
    /// <summary>Where the two arms hinge: as far apart as what they shut on, so that shut they run side by side; and how far off that is (m, ArmsLogic.Pivot).</summary>
    private const float Hinge = 5.05f, Off = 20.7f, ArmLong = 34;
    internal static double ArmTurn(double half) => Math.Atan2(half - Hinge, Off);

    /// <summary>True: its foot is drawn. The launch is one of its buttons, and hides none of the others (until 384 it took the whole foot as long as a stack stood there: REFUEL, the crew and the static fire were never to be seen; user 12-29).</summary>
    private static bool TowerPage(RoomData d)
    {
        TowerLook t = d.Tower;
        if (!t.There) { Fill(16, 100, 928, 376, Card); Text(480, 260, 30, "No tower stands there.", Grey, 0); return false; }
        bool wide = t.Gap > 24, shut = t.Gap < 11.5;
        Col arm = t.Hangs.Length > 0 ? Blue : wide ? Go : Mind;
        Aside(t, arm, 16, 100, 296, 376);
        Above(t, arm, 324, 100, 620, 236);
        string on = t.Hangs.Length > 0 ? "holding " + t.Hangs : t.ArmsMove ? "moving" : wide ? "wide open" : shut ? "shut" : "half open";
        void Chip(int i, string label, string value, Col lamp)
        {
            float x = 324 + i % 3 * 209, y = 346 + i / 3 * 68, w = 202;
            Fill(x, y, w, 62, Card); Fill(x, y, 5, 62, lamp); Text(x + 16, y + 7, 19, label, Dim); float size = Into(value, 25, w - 26); Text(x + 16, y + 44 - size * .55f, size, value, White);
        }
        Chip(0, "CHOPSTICKS", on, arm);
        Chip(1, "CARRIAGE", $"{t.Carriage:0.0} m{(t.LiftV > .02 ? ", up" : t.LiftV < -.02 ? ", down" : "")}", Math.Abs(t.LiftV) > .02 ? Mind : Go);
        Chip(2, "SHIP'S ARM", double.IsNaN(t.ShipArm) ? "none" : t.ShipArm < .03 ? "at the ship" : t.ShipArm > .97 ? "away" : "moving", double.IsNaN(t.ShipArm) ? Dim : t.ShipArm < .03 ? Blue : t.ShipArm > .97 ? Go : Mind);
        Chip(3, "HOLD-DOWNS", double.IsNaN(t.Clamps) ? "none" : t.Clamps < .05 ? "holding" : t.Clamps > .95 ? "open" : "moving", double.IsNaN(t.Clamps) ? Dim : t.Clamps < .05 ? Blue : t.Clamps > .95 ? Go : Mind);
        Chip(4, "TANK FARM", t.Filling ? "filling" : "closed", t.Filling ? Blue : Go);
        Chip(5, "THE CRANE", t.Job.StartsWith("holding", StringComparison.Ordinal) ? "holds it" : t.Job.Length > 0 ? t.Job : "at rest", t.Job.Length > 0 ? Mind : Go);
        if (d.Buttons.Count > 0 || d.Counting || Asked(d) != null) return false;
        bool stack = d.CanLaunch || d.NoLaunch.Length > 0;
        var orders = t.Orders.Where(o => !stack || o.Style >= 0 || !o.Key.StartsWith("arms", StringComparison.Ordinal)).ToList();          // with a stack there the arms have nothing to do: room for the rest
        if (orders.Count == 0 && !stack) { Fill(16, 486, 928, 60, Card); Say(480, 502, 900, 24, d.Status.Length > 0 ? d.Status : $"{d.Pad}: nothing is asked of the tower.", Grey, 0, 2); return true; }
        int n = orders.Count + (stack ? 1 : 0);
        float bw = (928f - (n - 1) * 10) / n;
        for (int i = 0; i < orders.Count; i++) Ask(16 + i * (bw + 10), 486, bw, 62, orders[i], "tower");
        if (!stack) return true;
        float lx = 16 + orders.Count * (bw + 10);
        if (Button(lx, 486, bw, 62, "", d.CanLaunch ? 1 : -1, false, 20)) Pressed = "launch";
        string but = d.CanLaunch ? d.ToDepot ? "checks, then the depot" : "the checks first" : d.NoLaunch.Split(':')[0]; bool two = W(but, 15) > bw - 10;
        float ls = Into("LAUNCH", two ? 19 : 21, bw - 16); Text(lx + bw / 2, 486 + 62 * (two ? .21f : .32f) - ls * .56f, ls, "LAUNCH", d.CanLaunch ? White : Dim, 0);
        Say(lx + bw / 2, 486 + 62 * (two ? .67f : .73f) - 19 * .56f, bw - 10, 19, but, d.CanLaunch ? Grey : Dim, 0, two ? 2 : 1);
        return true;
    }

    /// <summary>In the place of the launch's button while the stack cannot go: REFUEL when that is what it lacks, else what it is. False: neither.</summary>
    private static bool NotYet(RoomData d, float y)
    {
        if (d.NoLaunch.Length == 0) return false;
        if (d.Tower.Orders.Find(o => o is { Key: "refuel", Style: >= 0 }) is { } fill) { Ask(16, y, 928, 62, fill with { Note = $"the tanks are empty, {fill.Note}" }, "tower"); return true; }
        Fill(16, y, 928, 62, Card); string s = "No launch yet: " + d.NoLaunch; float z = Into(s, 24, 900); Text(480, y + 31 - z * .56f, z, s, Grey, 0);
        return true;
    }

    /// <summary>From the side: the tower, the carriage at its height, what stands on the mount and what hangs. All about the mount's middle, on the ground.</summary>
    private static void Aside(TowerLook t, Col arm, float x, float y, float w, float h)
    {
        Fill(x, y, w, h, Card);
        const float k = 2.32f; float g = y + h - 14, mid = x + 152, tx = mid - Off * k;
        float Y(double m) => g - (float)m * k;
        for (int m = 0; m <= 150; m += 25) { Fill(x + 8, Y(m) - .75f, w - 58, 1.5f, m == 0 ? SteelLo : Rule); Text(x + w - 8, Math.Max(Y(m) - 12, y + 2), 20, Math.Abs(Y(m) - Y(t.Carriage) + 20) < 24 ? "" : $"{m}", Dim, 1); }
        Area(x, y, w, h);
        bool real = ControlArt.Draw("tower_side", mid, g, k, 0, new Col(196, 204, 216, 255));
        if (!real) { Fill(tx - 14, Y(146), 28, 146 * k, SteelLo); Fill(tx - 9, Y(144), 18, 142 * k, Deep); }
        if (!ControlArt.Draw("mount_side", mid, g, k, 0, new Col(170, 178, 190, 255))) Fill(mid - 21, Y(14.2), 42, 14 * k, SteelLo);
        if (t.Booster.Length > 0) Craft("booster", mid, Y(14.2 + 36), k, 0);
        if (t.Ship.Length > 0) Craft(t.ShipKind, mid, Y((t.Booster.Length > 0 ? 81.3 : 14.2) + Tall(t.ShipKind) / 2), k, 0);
        // the ship's arm: out to its skirt when it is on, turned away it is seen end on
        if (!double.IsNaN(t.ShipArm))
        {
            float a = (float)Math.Clamp(1 - t.ShipArm, 0, 1);
            if (!ControlArt.Lay("qd_side", k, (ax, up) => (tx + 6 * k + (ax + Off - 6) * k * Math.Max(a, .12f), Y(up)), a > .97f ? new Col(120, 184, 255, 255) : null)) Fill(tx + 14, Y(88), (4 + 6.2f * a) * k, 2.4f * k, a > .97f ? Blue : SteelLo);
        }
        // what hangs, then the arms before it
        float turn = MathF.Cos((float)t.Yaw), at = tx + Off * k * turn, cz = Y(t.Carriage);
        if (t.Hangs.Length > 0) Craft(t.HangsKind, at, Y(t.HangsBase + Tall(t.HangsKind) / 2), k, 0);
        if (!ControlArt.Lay("arms_side", k, (ax, up) => (tx + (ax + Off) * k * (ax > -Off + 4 ? turn : 1), cz - up * k), Lit(arm)))
        {
            float end = tx + 14 + (ArmLong - 6) * k * turn; Fill(tx - 19, cz - 12, 38, 16, arm); Quad(tx + 14, cz - 10, end, cz - 1, end, cz + 3, tx + 14, cz + 4, arm);
        }
        float lx = mid + 20 * k;
        Fill(lx, cz - 34, 82, 28, Veil); Text(lx + 6, cz - 33, 22, $"{t.Carriage:0.0} m", White);
        if (Math.Abs(t.LiftV) > .02) { float s = t.LiftV > 0 ? -1 : 1; Tri(x + 16, cz, x + 30, cz, x + 23, cz + 13 * s, White); }
        Area();
        Fill(x + w - 150, y + 26, 100, 26, Veil); Text(x + w - 56, y + 28, 20, "SIDE VIEW", Grey, 1);
    }

    /// <summary>The steel in a lamp's colour.</summary>
    private static Col Lit(Col c) { uint q = c.RGBA.AsUint(); byte P(int at) => (byte)(110 + ((q >> at) & 255) * .57f); return new Col(P(0), P(8), P(16), 255); }

    /// <summary>From above: the real arms, each as far round as it is, on the carriage, turned with it; how far apart they are where they catch.</summary>
    private static void Above(TowerLook t, Col arm, float x, float y, float w, float h)
    {
        Fill(x, y, w, h, Card);
        const float k = 4.8f; float yaw = (float)t.Yaw, c = MathF.Cos(yaw), s = MathF.Sin(yaw), tx = x + 138, ty = y + h / 2 + 6 + 30 * s, mx = tx + Off * k;
        (float, float) At(float ahead, float left) => (tx + (ahead * c - left * s) * k, ty - (left * c + ahead * s) * k);
        Area(x, y, w, h);
        if (!ControlArt.Draw("mount_top", mx, ty, k, 0, new Col(92, 100, 112, 255))) Ring(mx, ty, 8.6f * k, Rule, 7);
        if (!ControlArt.Draw("tower_top", mx, ty, k, 0, new Col(150, 158, 170, 255))) Fill(tx - 6 * k, ty - 6 * k, 12 * k, 12 * k, SteelLo);
        void Round(string kind, float px, float py, float turn, bool dim) { if (!ControlArt.Draw(kind + "_top", px, py, k, turn, dim ? new Col(120, 126, 136, 255) : null)) { Disc(px, py, 4.5f * k, dim ? SteelLo : Steel); Disc(px, py, 3.7f * k, Deep); } }
        if (t.Ship.Length > 0 || t.Booster.Length > 0) Round(t.Ship.Length > 0 ? t.ShipKind : "booster", mx, ty, 0, t.Hangs.Length > 0);
        if (t.Hangs.Length > 0) { var (hx, hy) = At(Off, 0); Round(t.HangsKind, hx, hy, -yaw, false); }
        ControlArt.Lay("carriage_top", k, (ax, l) => At(ax + Off, l), Lit(arm));
        // both arms turn about the tower's own axis: 112.7 degrees over the whole of their movement; in the picture they stand at .5
        foreach (int side in new[] { 1, -1 })
        {
            float a = side * ArmAt(side > 0 ? t.LeftClip : t.RightClip), ca = MathF.Cos(a), sa = MathF.Sin(a);
            if (!ControlArt.Lay(side > 0 ? "armL_top" : "armR_top", k, (ax, l) => { float q = ax + Off; return At(q * ca - l * sa, q * sa + l * ca); }, Lit(arm)))
            {
                float b = side * (float)ArmTurn(side > 0 ? t.Left : t.Right); var (x0, y0) = At(3, side * Hinge); var (x1, y1) = At(3 + ArmLong * MathF.Cos(b), side * Hinge + ArmLong * MathF.Sin(b)); Line(x0, y0, x1, y1, arm, 8);
            }
        }
        // how far apart where they catch
        { var (gx, gy) = At(Off, (float)t.Left); var (hx, hy) = At(Off, -(float)t.Right); Line(gx, gy, hx, hy, White, 2); Disc(gx, gy, 4, White); Disc(hx, hy, 4, White); }
        Area();
        float ry = y + h / 2;
        Fill(x + w - 196, y + 34, 188, h - 42, Veil);
        Text(x + w - 14, ry - 34, 44, $"{t.Gap:0.0} m", White, 1); Text(x + w - 14, ry + 14, 20, "between the arms", Grey, 1);
        if (Math.Abs(t.Yaw) > .003) Text(x + w - 14, ry + 42, 20, $"turned {Math.Abs(t.Yaw) * 180 / Math.PI:0.0} deg", Mind, 1);
        Text(x + 10, y + 8, 20, "FROM ABOVE", Grey);
        string who = t.Hangs.Length > 0 ? t.Hangs + " in the arms" : t.Ship.Length > 0 && t.Booster.Length > 0 ? $"{t.Ship} on {t.Booster}" : t.Ship.Length > 0 ? t.Ship + " on the mount" : t.Booster.Length > 0 ? t.Booster + " on the mount" : "the mount is free";
        Text(x + w - 14, y + 8, 20, who, White, 1);
    }

    /// <summary>How far out an arm is turned from where the picture has it (rad), by its movement.</summary>
    internal static float ArmAt(double clip) => (float)((.5 - clip) * 50.7 / .45 * Math.PI / 180);
}
