using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.TouchPane;

namespace KittenJeb.Game.Rover;

/// <summary>
/// What is on the rover's glasses (user 01-01-2027: "la UI del rover muchisimo mejor mas detallado, no solo cuadraditos y simple"): instruments, the rover itself from above, from its side and
/// from behind (pictures made from its own model, tools/rover/uipics.py) with what it is doing drawn on them, the energy running from where it comes to where it goes, the land in relief, and
/// the panels beside the airlock's doors.
/// </summary>
internal static partial class RoverScreens
{
    private static readonly ImColor8 Ink = new(7, 10, 16, 255), Dim = new(104, 116, 132, 255), Line1 = new(42, 54, 70, 255), Lamp = new(255, 240, 200, 255), Ice = new(120, 200, 255, 255);

    internal static void Page(TouchPane p, string key, Facts f, Orders o)
    {
        f.Wall = Environment.TickCount64 / 1000.0; f.Blink = RoverLamps.Blink(f.Wall);
        p.Grad(0, 0, p.W, VH, new(13, 18, 27, 255), Ink, 14);
        if (key.Contains('_')) { Door(p, key, f, o); return; }
        p.GradX(0, 38, VW, 2, A(Blue, 0.9), A(Blue, 0.0), 16);
        p.Sign(key switch { "cam" => "eye", "power" => "bolt", "cabin" => "kitten", "science" => "drop", _ => "wheel" }, 24, 20, 10, Blue);
        p.Text(44, 10, 19, key switch { "cam" => "GROUND AHEAD", "power" => "POWER", "cabin" => "CABIN AND AIRLOCK", "science" => "SCIENCE", _ => "DRIVE" }, White);
        // on every page: its name, its lamps, its battery
        ImColor8 bc = f.Battery > 0.3 ? Green : f.Battery > 0.12 ? Amber : Red; float bx = VW - 62; p.RoundFrame(bx, 12, 42, 17, 4, bc, 1.6f); p.Fill(bx + 43, 17, 3, 7, bc); p.Round(bx + 3, 15, (float)(36 * Math.Clamp(f.Battery, 0.03, 1)), 11, 2, bc);
        p.Text(bx - 8, 11, 16, $"{f.Battery * 100:0} %", White, 1); float x = bx - 60;
        if (f.Hazard) { if (f.Blink) p.Sign("hazard", x, 20, 9, Amber); x -= 26; } if (f.Work) { p.Sign("work", x, 20, 9, Ice); x -= 26; } if (f.Beam > 0) { p.Sign(f.Beam > 1 ? "high" : "low", x, 20, 9, f.Beam > 1 ? Blue : Green); x -= 26; }
        p.Text(x + 4, 12, 15, f.Name, Grey, 1);
        switch (key) { case "cam": Ground(p, f); break; case "power": Power(p, f, o); break; case "cabin": Cabin(p, f, o); break; case "science": Science(p, f, o); break; default: Drive(p, f, o); break; }
    }

    private static string Km(double m) => m < 1000 ? $"{m:0} m" : m < 1e5 ? $"{m / 1000:0.0} km" : $"{m / 1000:0} km";
    private static string Kw(double w) => Math.Abs(w) < 999.5 ? $"{w:0} W" : $"{w / 1000:0.0} kW";

    // ------------------------------------------------------------------ DRIVE
    private static void Drive(TouchPane p, Facts f, Orders o)
    {
        // the speed: what it does, and what the ground ahead allows
        const float gx = 112, gy = 148, r = 84; const double A0 = 0.75 * Math.PI, Span = 1.5 * Math.PI, Top = 25; double v = Math.Abs(f.Speed) * 3.6, slow = f.Wings > 0.02 || f.Mast > 0.02 ? RoverDrive.SlowMs * 3.6 : 99, lim = Math.Min(Math.Min(f.Safe * 3.6, slow), RoverDrive.MaxMs * 3.6); double An(double k) => A0 + Span * Math.Clamp(k / Top, 0, 1);
        for (int i = 6; i > 0; i--) p.Dot(gx, gy, 62 + i * 6, A(Blue, 0.016)); p.Arc(gx, gy, r, A0, A0 + Span, new(28, 38, 52, 255), 13); p.Arc(gx, gy, r, An(lim), A0 + Span, new(74, 34, 30, 255), 13);
        const int N = 24; for (int i = 0; i < N; i++) { double a = v * i / N, b = v * (i + 1) / N; if (b > 0.02) p.Arc(gx, gy, r, An(a), An(b), Mix(new(40, 110, 220, 255), v > lim + 0.5 ? Red : new(90, 220, 255, 255), (double)i / N), 13); }
        for (int k = 0; k <= 25; k++) { double a = An(k); float c = (float)Math.Cos(a), s = (float)Math.Sin(a), q = k % 5 == 0 ? 13 : 7; p.Line(gx + c * (r - 11), gy + s * (r - 11), gx + c * (r - 11 - q), gy + s * (r - 11 - q), k % 5 == 0 ? White : Dim, k % 5 == 0 ? 2 : 1.2f); if (k % 5 == 0) p.Text(gx + c * (r - 35), gy + s * (r - 35) - 8, 14, $"{k}", Grey, 0); }
        { double a = An(lim); float c = (float)Math.Cos(a), s = (float)Math.Sin(a); p.Quad(new(gx + c * (r + 8) - s * 1.5f, gy + s * (r + 8) + c * 1.5f), new(gx + c * (r + 18) - s * 6, gy + s * (r + 18) + c * 6), new(gx + c * (r + 18) + s * 6, gy + s * (r + 18) - c * 6), new(gx + c * (r + 8) + s * 1.5f, gy + s * (r + 8) - c * 1.5f), Amber); }
        p.Text(gx, gy - 27, 44, $"{v:0}", White, 0); p.Text(gx, gy + 20, 15, "km/h", Grey, 0);
        for (int i = 0; i < 3; i++) { bool on = i == 0 ? f.Reverse : i == 1 ? v < 0.1 : v >= 0.1 && !f.Reverse; float q = gx - 30 + i * 30; if (on) p.Round(q - 11, gy + 44, 22, 21, 5, i == 0 ? Amber : i == 1 ? new(70, 84, 102, 255) : Blue); p.Text(q, gy + 46, 15, new[] { "R", "N", "D" }[i], on ? White : Dim, 0); }
        string say = f.Wait.Length > 0 ? char.ToUpperInvariant(f.Wait[0]) + f.Wait[1..] + " ..." : f.Wings > 0.02 ? "Slow: the wings are out" : f.Mast > 0.02 ? "Slow: the mast is up" : f.Safe < RoverDrive.MaxMs - 0.2 ? $"Rough ground: {f.Safe * 3.6:0} km/h" : "Clear ground ahead"; bool warn = f.Wait.Length > 0 || f.Safe < 2 || slow < 90;
        p.Dot(26, 246, 4, warn ? f.Blink || f.Wait.Length == 0 ? Amber : Rule : Green); p.TextFit(36, 237, 15, say, warn ? Amber : Grey, 190);

        // itself from above, with its wheels, its lamps and where they point
        const float cx = 322, cy = 142, k0 = 32.5f; p.Panel(236, 48, 172, 186); float M(double m) => (float)(m * k0);
        for (int i = 0; i < 6; i++) p.Line(244, 62 + i * 32, 400, 62 + i * 32, A(Line1, 0.35), 1); for (int i = 0; i < 5; i++) p.Line(258 + i * 32, 54, 258 + i * 32, 228, A(Line1, 0.35), 1);
        if (f.Beam > 0) for (int e = -1; e <= 1; e += 2) p.Cone(cx + M(0.45) * e, cy - M(2.35), -Math.PI / 2 + 0.07 * e, f.Beam > 1 ? 0.22 : 0.34, f.Beam > 1 ? 24 : 15, Lamp, f.Beam > 1 ? 0.75 : 0.5);
        if (f.Work) { for (int e = -1; e <= 1; e += 2) { p.Cone(cx + M(1.3) * e, cy, e > 0 ? 0 : Math.PI, 0.7, 34, Ice, 0.5); p.Cone(cx + M(0.5) * e, cy + M(2.1), Math.PI / 2, 0.5, 20, Ice, 0.5); } }
        if (!p.Image("rover_top", cx, cy, 5.2f * 260 / 300 * k0, 5.2f * k0)) p.Round(cx - M(1.3), cy - M(2.4), M(2.6), M(4.8), 10, new(150, 158, 168, 255));
        for (int i = 0; i < 6; i++)
        {
            var (y, z) = RoverGeo.Hubs[i]; double a = f.Steer[i], c = Math.Cos(a), s = Math.Sin(a), q = f.Load[i] / Math.Max(f.Share, 1); float x0 = cx - M(z), y0 = cy - M(y); float2 Q(double u, double w) => new(x0 - (float)(s * u + c * w), y0 - (float)(c * u - s * w)); ImColor8 col = q < 0.05 ? Red : q > 2.2 ? Amber : Green;
            p.Quad(Q(17, 7.5), Q(17, -7.5), Q(-17, -7.5), Q(-17, 7.5), new(30, 36, 46, 215)); double roll = f.Wall * f.Speed * 6 % 6; for (int t = -3; t < 3; t++) { double u = t * 6 + roll; if (u > -16 && u < 16) { float2 l = Q(u, 6.5), h = Q(u, -6.5); p.Line(l.X, l.Y, h.X, h.Y, new(112, 122, 136, 255), 1.3f); } }
            p.Path(new[] { Q(17, 7.5), Q(17, -7.5), Q(-17, -7.5), Q(-17, 7.5) }, col, 1.8f, true);
        }
        for (int i = 0; i < 6; i++) { var (y, z) = RoverGeo.Hubs[i]; double q = f.Load[i] / Math.Max(f.Share, 1); float x0 = cx - M(z) - 9, y0 = cy - M(y) + 9; p.Round(x0, y0, 18, 5, 2, new(10, 14, 20, 220)); p.Round(x0 + 1, y0 + 1, (float)(16 * Math.Clamp(q / 2.5, 0.06, 1)), 3, 1, q < 0.05 ? Red : q > 2.2 ? Amber : Green); }
        for (int e = -1; e <= 1; e += 2) { bool t = f.Blink && (f.Hazard || f.Turn == -e); if (t) { p.Dot(cx + M(1.95) * e, cy - M(2.1), 5, Amber); p.Dot(cx + M(1.95) * e, cy + M(2.3), 5, Amber); } if (f.Beam > 0 || f.Brake) p.Round(cx + M(1.6) * e - 9, cy + M(2.34), 18, f.Brake ? 5 : 3, 1, f.Brake ? new(255, 60, 48, 255) : new(190, 40, 34, 255)); if (f.Reverse) p.Dot(cx + M(1.2) * e, cy + M(2.42), 4, White); }

        // how it stands on the slope: from behind, and from its side
        Stand(p, 470, 100, -f.Roll, "rover_back", "SIDE"); Stand(p, 582, 100, f.Pitch, "rover_side", "NOSE");
        // the heading, as a ribbon
        p.Round(418, 162, 216, 30, 6, new(12, 18, 26, 255)); for (int d = -55; d <= 55; d++) { int h = ((int)Math.Round(f.Heading) + d + 720) % 360; float x = 526 + (float)((d - (f.Heading - Math.Round(f.Heading))) * 1.9); if (h % 15 != 0 || x < 424 || x > 628) continue; double fade = 1 - Math.Abs(x - 526) / 130; if (h % 45 == 0) p.Text(x, 168, 15, new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }[h / 45], A(h == 0 ? Red : White, fade), 0); else p.Line(x, 174, x, 182, A(Grey, fade), 1.3f); }
        p.Shape(new float2[] { new(520, 160), new(532, 160), new(526, 168) }, Blue); p.RoundFrame(418, 162, 216, 30, 6, Line1, 1.2f);
        void Row(float y, string a, string b) { p.Text(420, y, 15, a, Grey); p.Text(632, y - 1, 16, b, White, 1); }
        Row(198, "Heading", $"{f.Heading:000} deg"); Row(217, "Range", Km(f.RangeM)); Row(236, "Driven", Km(f.OdoM));

        // what it can be told
        p.Text(16, 264, 14, "WHEELS", Dim); p.Text(176, 264, 14, "HEAD LAMPS", Dim); p.Text(404, 264, 14, "OTHER LAMPS", Dim);
        int w = p.Pick(16, 282, 150, 42, f.Crab ? 1 : 0, "CAR", "CRAB"); if (w >= 0) o.Do("crab"); int beam = p.Pick(176, 282, 218, 42, f.Beam, "OFF", "LOW", "HIGH"); if (beam >= 0) o.Do("beam:" + beam);
        if (p.Key(404, 282, 110, 42, "WORK", true, f.Work, "work", Ice)) o.Do("work"); if (p.Key(522, 282, 110, 42, "HAZARD", true, f.Hazard, "hazard", Amber)) o.Do("hazard");
        if (p.Key(16, 334, 150, 42, f.Mast > 0 && f.Mast < 1 ? "MAST ..." : f.MastOut ? "MAST DOWN" : "MAST UP", true, f.MastOut, "mast")) o.Do("mast");
        if (p.Key(176, 334, 104, 42, "GET UP", f.Seated, false, "walk")) o.Do("up");
        if (Math.Abs(f.Roll) > 0.9 || Math.Abs(f.Pitch) > 0.9) { if (p.Key(290, 334, 104, 42, "STAND UP", true, true, "", Red)) o.Do("right"); } else if (p.Key(290, 334, 104, 42, "STOP", f.Busy, f.Busy, "stop", Red)) o.Do("stop");
        p.Text(404, 338, 14, "W S go   A D steer   Q E spin", Dim); p.Text(404, 358, 14, FormattableString.Invariant($"{Math.Abs(f.Lat):0.000} {(f.Lat < 0 ? "S" : "N")}   {Math.Abs(f.Lon):0.000} {(f.Lon < 0 ? "W" : "E")}"), Grey);
    }

    private static void Stand(TouchPane p, float x, float y, double a, string pic, string name)
    {
        ImColor8 c = Math.Abs(a) > 0.44 ? Red : Math.Abs(a) > 0.3 ? Amber : Green; const float r = 50; float s = (float)Math.Sin(a), q = (float)Math.Cos(a);
        p.Dot(x, y, r, new(14, 21, 31, 255)); // the ground under it
        { Span<float2> g = stackalloc float2[20]; for (int i = 0; i < 20; i++) { double t = a + 0.33 + i * (Math.PI - 0.66) / 19; g[i] = new(x + (r - 1) * (float)Math.Cos(t), y + (r - 1) * (float)Math.Sin(t)); } p.Shape(g, new(58, 52, 50, 255)); p.Line(g[0].X, g[0].Y, g[19].X, g[19].Y, new(150, 132, 118, 255), 1.6f); }
        p.Image(pic, x + s * 9.5f, y - q * 9.5f, 76, 76 * 220 / 300f, a, 1, 2);
        p.Arc(x, y, r + 3, 0, 2 * Math.PI, Line1, 2); foreach (double d in new[] { -25.0, -17, 17, 25 }) { double t = d / 57.3; foreach (double z in new[] { 0, Math.PI }) p.Arc(x, y, r + 3, z + t - 0.02, z + t + 0.02, Math.Abs(d) > 20 ? Red : Amber, 6); }
        p.Arc(x, y, r + 3, Math.Min(0, a), Math.Max(0, a), c, 4); p.Arc(x, y, r + 3, Math.PI + Math.Min(0, a), Math.PI + Math.Max(0, a), c, 4);
        p.Round(x - 21, y + 34, 42, 20, 6, new(10, 14, 20, 235)); p.Text(x, y + 35, 15, $"{Math.Abs(a) * 57.3:0} deg", c, 0);
    }

    // ------------------------------------------------------------------ POWER: where it comes from, where it goes
    private static void Flow(TouchPane p, Facts f, double w, ImColor8 c, params float2[] path)
    {
        p.Path(path, new(34, 44, 58, 255), 5); if (Math.Abs(w) < 3) return;
        p.Path(path, A(c, 0.45), 3); float all = 0; for (int i = 1; i < path.Length; i++) all += Len(path[i] - path[i - 1]);
        double sp = 26 + 20 * Math.Log10(1 + Math.Abs(w) / 60); for (double at = f.Wall * sp % 20; at < all; at += 20) { float q = (float)(w > 0 ? at : all - at); for (int i = 1; i < path.Length; i++) { float l = Len(path[i] - path[i - 1]); if (q > l) { q -= l; continue; } float2 z = path[i - 1] + (path[i] - path[i - 1]) * (q / l); p.Dot(z.X, z.Y, 3.6f, A(c, 0.35)); p.Dot(z.X, z.Y, 2.1f, White); break; } }
    }
    private static float Len(float2 a) => (float)Math.Sqrt(a.X * a.X + a.Y * a.Y);

    private static void Power(TouchPane p, Facts f, Orders o)
    {
        ImColor8 bc = f.Battery > 0.3 ? Green : f.Battery > 0.12 ? Amber : Red; double net = f.SunW + f.BaseW - f.UseW - Math.Max(0, f.CellsW);
        Flow(p, f, f.SunW, Amber, new(184, 76), new(216, 76), new(216, 128), new(252, 128)); Flow(p, f, f.BaseW, Ice, new(184, 140), new(252, 140)); Flow(p, f, f.CellsW > 5 ? -Math.Abs(f.CellsW) : f.CellsW < -5 ? Math.Abs(f.CellsW) : 0, Blue, new(184, 204), new(216, 204), new(216, 152), new(252, 152));
        double rest = Math.Max(0, f.UseW - f.MotorW - f.LifeW - f.LampW); Flow(p, f, f.MotorW, Green, new(364, 128), new(400, 128), new(400, 68), new(440, 68)); Flow(p, f, f.LifeW, Green, new(364, 136), new(418, 136), new(418, 114), new(440, 114)); Flow(p, f, f.LampW, Green, new(364, 146), new(418, 146), new(418, 160), new(440, 160)); Flow(p, f, rest, Green, new(364, 154), new(400, 154), new(400, 206), new(440, 206));
        void Node(float x, float y, float w, string sign, string name, string val, string sub, ImColor8 c, bool on) { p.Panel(x, y, w, 44, on ? A(c, 0.55) : null); p.Dot(x + 22, y + 22, 14, on ? A(c, 0.20) : new(24, 32, 44, 255)); p.Sign(sign, x + 22, y + 22, 9, on ? c : Dim); p.Text(x + 42, y + 5, 14, name, Grey); p.Text(x + 42, y + 22, 16, val, on ? White : Dim); if (sub.Length > 0) p.Text(x + w - 9, y + 24, 14, sub, Dim, 1); }
        Node(16, 54, 168, "sun", f.WingsOut ? "Sun on the wings" : "Sun on its sides", f.SunUp ? Kw(f.SunW) : "night", f.SunUp ? $"{f.El * 57.3:0} deg" : "", Amber, f.SunUp && f.SunW > 3); Node(16, 118, 168, "plug", "Base's grid", f.BaseW > 1 ? Kw(f.BaseW) : "not near", "", Ice, f.BaseW > 1);
        Node(16, 182, 168, "cell", "Fuel cells", $"{f.Cells * 100:0} %", f.CellsW > 5 ? "filling" : f.CellsW < -5 ? "giving" : $"{f.Cells * 600:0} kWh", Blue, Math.Abs(f.CellsW) > 5 || f.Cells > 0.02); p.Round(58, 219, (float)(112 * f.Cells), 3, 1, Blue);
        Node(440, 46, 192, "wheel", "Motors", Kw(f.MotorW), "", Green, f.MotorW > 3); Node(440, 92, 192, "air", "Life support", Kw(f.LifeW), "", Green, f.LifeW > 3); Node(440, 138, 192, "bulb", "Lamps", Kw(f.LampW), "", Green, f.LampW > 3); Node(440, 184, 192, "eye", "Computers, heaters", Kw(rest), "", Green, rest > 3);
        // the battery itself, with what is in it
        const float bx = 252, by = 62, bw = 112, bh = 148; p.Round(bx + 34, by - 8, 44, 10, 4, new(70, 84, 102, 255)); p.Round(bx, by, bw, bh, 12, new(18, 26, 37, 255)); float top = by + 6 + (float)((bh - 12) * (1 - Math.Clamp(f.Battery, 0, 1)));
        { Span<float2> s = stackalloc float2[20]; for (int i = 0; i < 16; i++) { float x = bx + 6 + (bw - 12) * i / 15f; s[i] = new(x, Math.Min(by + bh - 8, top + 2.2f * (float)Math.Sin(f.Wall * 2.2 + i * 0.7))); } s[16] = new(bx + bw - 6, by + bh - 12); s[17] = new(bx + bw - 12, by + bh - 6); s[18] = new(bx + 12, by + bh - 6); s[19] = new(bx + 6, by + bh - 12); p.Shape(s, Mix(bc, new(10, 20, 26, 255), 0.55)); for (int i = 1; i < 16; i++) p.Line(s[i - 1].X, s[i - 1].Y, s[i].X, s[i].Y, bc, 2); }
        for (int i = 1; i < 4; i++) p.Line(bx + 6, by + bh * i / 4, bx + 18, by + bh * i / 4, A(White, 0.35), 1.2f); p.RoundFrame(bx, by, bw, bh, 12, bc, 2);
        p.Text(bx + bw / 2, by + 40, 34, $"{f.Battery * 100:0}", White, 0); p.Text(bx + bw / 2, by + 78, 15, $"{f.Battery * 100:0} of 100 kWh", White, 0); p.Text(bx + bw / 2, by + 102, 15, net >= 0 ? $"+{Kw(net)}" : Kw(net), net >= 0 ? Green : Amber, 0);

        // its last two hours
        p.Panel(16, 236, 400, 84); p.Text(26, 240, 14, "Battery, last 2 h", Grey); for (int i = 1; i < 4; i++) p.Line(24, 256 + i * 15, 408, 256 + i * 15, A(Line1, 0.6), 1);
        if (f.Chart.Count > 1) { float X(int i) => 24 + i * 384 / 119f; float Y(int i) => 315 - f.Chart[i] * 56; for (int i = 1; i < f.Chart.Count; i++) { p.Quad(new(X(i - 1), Y(i - 1)), new(X(i), Y(i)), new(X(i), 316), new(X(i - 1), 316), A(Green, 0.16)); p.Line(X(i - 1), Y(i - 1), X(i), Y(i), Green, 2); } int n = f.Chart.Count - 1; p.Dot(X(n), Y(n), 4, White); }
        p.Panel(426, 236, 206, 84); p.Text(436, 242, 15, "Range", Grey); p.Text(622, 241, 17, Km(f.RangeM), White, 1); p.Text(436, 266, 15, "In use", Grey); p.Text(622, 265, 17, Kw(f.UseW), White, 1); p.TextFit(436, 293, 14, f.BaseW > 1 ? "Plugged into the base" : f.CellsW > 5 ? "Full: the rest splits water" : f.CellsW < -5 ? "Living on the fuel cells" : net >= 0 ? "Charging" : "Using the battery", net >= 0 || f.BaseW > 1 ? Green : Amber, 188);
        if (p.Key(16, 332, 196, 44, f.Wings > 0 && f.Wings < 1 ? "WINGS ..." : f.WingsOut ? "FOLD THE WINGS" : "OPEN THE WINGS", true, f.WingsOut, "wing", Amber)) o.Do("wings"); if (p.Key(220, 332, 196, 44, "TURN TO THE SUN", f.SunUp && !f.Busy, false, "sun")) o.Do("sun"); if (p.Key(424, 332, 208, 44, "CABIN LIGHTS", true, f.Lights, "bulb", Lamp)) o.Do("lights");
    }

    // ------------------------------------------------------------------ CABIN: the rover cut open, and who is where
    private const float CutK = 76f, CutX = 211, CutY = 176;                                // page units a metre; the picture's middle (y 0, x 1.66 m)
    private static float2 Cut(double y, double x) => new(CutX - (float)y * CutK, CutY - (float)(x - 1.66) * CutK);
    internal static float2 SeatSpot(string key) { var (y, x, l) = key switch { "drive" => (1.42, 2.15, 1), "navigate" => (1.42, 2.15, -1), "table" => (0.62, 2.15, 1), "bench" => (0.62, 2.15, -1), "bedL1" => (-0.65, 1.72, 1), "bedR1" => (-0.65, 1.72, -1), "bedL2" => (-0.65, 2.52, 1), _ => (-0.65, 2.52, -1) }; float2 a = Cut(y, x); return new(a.X + l * (key.StartsWith("bed", StringComparison.Ordinal) ? 20 : 15), a.Y); }

    private static void Cabin(TouchPane p, Facts f, Orders o)
    {
        p.Panel(10, 46, 404, 272); float w = 5.1f * CutK;
        if (!p.Image("rover_cut", CutX, CutY, w, w * 840 / 1240, 0, 1, 5)) p.Round(20, 70, 380, 160, 12, new(40, 48, 60, 255));
        // the air: the cabin's always, the lock's as much as it has
        float2 a0 = Cut(RoverGeo.Bulk, 3.02), a1 = Cut(-1.95, 1.24); double full = Math.Clamp(f.Lock / RoverLock.CabinKPa, 0, 1);
        p.Fill(a0.X + 2, a0.Y + 2, a1.X - a0.X - 4, a1.Y - a0.Y - 2, full > 0.95 ? A(Ice, 0.13) : A(Mix(Red, Ice, full), 0.22)); if (f.LockMoving) for (int i = 0; i < 9; i++) { double t = (f.Wall * 0.7 + i * 0.37) % 1; float y = a1.Y - 4 - (float)((f.Flow > 0 ? t : 1 - t) * (a1.Y - a0.Y - 10)); p.Dot(a0.X + 8 + i * 5.5f % 46, y, 2.2f, A(White, 0.7 * Math.Sin(t * Math.PI))); }
        ImColor8 hc = f.Hatch > 0 ? Green : f.HatchSafe ? White : Red, dc = f.Door > 0 ? Amber : f.DoorSafe ? White : Red; p.Line(a0.X, f.Hatch > 0.5 ? a0.Y + 2 : a0.Y + 34, a0.X, f.Hatch > 0.5 ? a0.Y + 36 : a1.Y, hc, 3.5f); p.Line(a1.X, f.Door > 0.5 ? a0.Y + 2 : a0.Y + 40, a1.X, f.Door > 0.5 ? a0.Y + 42 : a1.Y, dc, 3.5f);
        // who is where: touch a kitten, then a place
        string over = "";
        foreach (var (key, who) in f.Seats)
        {
            float2 s = SeatSpot(key); int wi = f.Walking.FindIndex(q => q.key == key); bool walks = wi >= 0, here = p.In(s.X - 15, s.Y - 15, 30, 30), me = _moving == key;
            if (walks || who.Length == 0) { p.Arc(s.X, s.Y, 11, 0, 2 * Math.PI, _moving != null ? f.Blink ? Green : A(Green, 0.5) : A(White, 0.45), 1.6f); if (here) p.Dot(s.X, s.Y, 9, A(Green, 0.4)); }
            if (who.Length > 0) { float2 k = walks ? Cut(f.Walking[wi].y, 2.0) : s; if (walks) k = new(k.X - (float)f.Walking[wi].z * 30, k.Y); here |= p.In(k.X - 14, k.Y - 14, 28, 28); p.Dot(k.X, k.Y, 14, me ? A(Amber, 0.9) : here ? A(White, 0.5) : new(10, 16, 24, 190)); p.Sign("kitten", k.X, k.Y, 10, me ? White : new(255, 170, 84, 255)); if (walks) p.Sign("walk", k.X, k.Y + 24, 8, White); }
            if (!here) continue;
            over = $"{RoverCrew.NameOf(key)}: {(who.Length > 0 ? who : "free")}{(walks ? ", on its feet" : "")}"; if (!p.Click) continue;
            if (_moving == null) { if (who.Length > 0) _moving = key; } else { if (_moving != key) o.Move(_moving, key); _moving = null; }
        }
        foreach (var (who, y, z) in f.Afoot)                                       // walked in and standing: shown, not moved from here
        {
            float2 k = Cut(y, 2.0); k = new(k.X - (float)z * 30, k.Y); bool here = p.In(k.X - 14, k.Y - 14, 28, 28); p.Dot(k.X, k.Y, 14, here ? A(White, 0.5) : new(10, 16, 24, 190)); p.Sign("kitten", k.X, k.Y, 10, new(255, 170, 84, 255)); p.Sign("walk", k.X, k.Y + 24, 8, White); if (here) over = $"{who}: on its feet";
        }
        string mover = _moving is string m ? f.Seats.FirstOrDefault(s => s.key == m).who ?? "" : ""; p.Round(16, 294, 392, 20, 5, new(10, 14, 20, 200)); p.TextFit(22, 296, 14, mover.Length > 0 ? $"{mover}: touch where it goes" : over.Length > 0 ? over : "Touch a kitten, then a place: it walks there", mover.Length > 0 ? Amber : over.Length > 0 ? White : Grey, 380);

        // pressures
        p.Panel(422, 46, 212, 92); void Press(float x, string name, double kpa, bool safe) { double k = Math.Clamp(kpa / RoverLock.CabinKPa, 0, 1); p.Arc(x, 97, 25, 0.75 * Math.PI, 2.25 * Math.PI, new(30, 40, 54, 255), 6); p.Arc(x, 97, 25, 0.75 * Math.PI, 0.75 * Math.PI + 1.5 * Math.PI * k, k > 0.8 ? Green : k > 0.35 ? Amber : Red, 6); p.Text(x, 87, 16, kpa < 9.95 && kpa > 0.005 ? FormattableString.Invariant($"{kpa:0.0}") : $"{kpa:0}", White, 0); p.Text(x, 118, 14, name, Grey, 0); }
        Press(458, "Cabin", RoverLock.CabinKPa, true); Press(528, "Lock", f.Lock, true); Press(598, "Outside", f.Out, true); p.Text(528, 49, 14, $"Pressure, kPa   oxygen {RoverLock.O2 * 100:0} %", Dim, 0);
        // what there is to breathe, drink and eat
        float y0 = 146; void Row(string sign, string a, string b, double s) { ImColor8 c = s < 86400 ? Red : s < 4 * 86400 ? Amber : Green; p.Sign(sign, 434, y0 + 9, 8, c); p.Text(450, y0, 15, a, Grey); p.Text(632, y0, 15, b, White, 1); y0 += 22; }
        string For(double s) => f.Kittens == 0 ? "" : "  " + Dur.Of(s); Row("air", "Air", $"{f.AirKg:0} kg{For(f.AirS)}", f.AirS); Row("drop", "Water", $"{f.WaterKg:0} kg{For(f.WaterS)}", f.WaterS); Row("food", "Food", $"{f.Meals}{For(f.FoodS)}", f.FoodS); y0 += 4;
        foreach (var (name, on, running, pw) in f.Systems)
        {
            bool ov = p.In(422, y0, 212, 30); p.Round(422, y0, 212, 30, 7, ov ? CardHi : new(18, 26, 37, 255)); p.TextFit(432, y0 + 7, 14, (name[..1] + name[1..].ToLowerInvariant()).Replace("Co2", "CO2").Replace("co2", "CO2"), White, 112); p.Text(588, y0 + 7, 14, running ? Kw(pw) : on ? "no power" : "off", running ? Grey : on ? Red : Dim, 1);
            p.Round(596, y0 + 8, 30, 14, 7, on ? new(36, 120, 76, 255) : new(50, 60, 74, 255)); p.Dot(on ? 618 : 604, y0 + 15, 6, White); if (ov && p.Click) o.Do("sys:" + name); y0 += 34;
        }
        if (!f.LifeOn) p.TextFit(432, y0 - 1, 14, "Life support is off in the rules", Dim, 196);

        bool pick = mover.Length > 0;
        if (p.Key(10, 326, 130, 40, f.HatchOut && f.Hatch < 1 ? "HATCH ..." : f.HatchOut ? "SHUT HATCH" : "OPEN HATCH", true, f.HatchOut, "door", Green)) o.Do("hatch");
        if (p.Key(146, 326, 130, 40, f.DoorOut && f.Door < 1 ? "DOOR ..." : f.DoorOut ? "SHUT DOOR" : "OPEN DOOR", !f.Busy, f.DoorOut, "door", Amber)) o.Do("door");
        if (p.Key(282, 326, 132, 40, pick ? "SEND OUT" : "GO OUT", !f.Busy && f.Seats.Any(s => s.who.Length > 0), false, "out")) { o.Do("out:" + (pick ? _moving! : f.Seats.First(s => s.who.Length > 0).key)); _moving = null; }
        if (p.Key(422, 326, 103, 40, "GET UP", f.Seated, false, "walk")) o.Do("up"); if (p.Key(531, 326, 103, 40, "LIGHTS", true, f.Lights, "bulb", Lamp)) o.Do("lights");
        p.TextFit(16, 375, 14, f.LockMoving ? f.Flow > 0 ? $"The airlock is filling: {RoverLock.Kpa(f.Lock)}" : $"The airlock is emptying: {RoverLock.Kpa(f.Lock)}" : f.Door > 0 ? "The airlock is open to the outside" : "Each door opens only with the same pressure on both its sides", f.LockMoving || f.Door > 0 ? Amber : Dim, 620);
    }

    // ------------------------------------------------------------------ the panels beside the doors
    private static void Door(TouchPane p, string key, Facts f, Orders o)
    {
        bool slim = p.W < 250, inner = key.StartsWith("hatch", StringComparison.Ordinal), lockSide = key.EndsWith("_lock", StringComparison.Ordinal); float w = p.W, m = 10; double here = key == "hatch_cab" ? RoverLock.CabinKPa : key == "door_out" ? f.Out : f.Lock;
        bool open = inner ? f.HatchOut : f.DoorOut, moving = f.LockMoving || (inner ? f.Hatch : f.Door) is > 0 and < 1 || open && (inner ? f.Hatch : f.Door) <= 0, safe = inner ? f.HatchSafe : f.DoorSafe; ImColor8 st = moving ? Amber : open || safe ? Green : Red; if (moving && !f.Blink) st = A(Amber, 0.45);
        // a lamp one sees from across the room: green, it opens now
        p.Round(m, 8, w - 2 * m, 34, 8, A(st, 0.28)); p.RoundFrame(m, 8, w - 2 * m, 34, 8, st, 2.5f); string say = moving ? f.LockMoving ? f.Flow > 0 ? "FILLING" : "EMPTYING" : open ? "OPENING" : "CLOSING" : open ? "OPEN" : safe ? "SAFE TO OPEN" : slim ? "HOLD" : "PRESSURE DIFFERS"; float sz = 20; while (sz > 13 && p.TextW(sz, say) > w - 34) sz--; p.Text(w / 2, 25 - sz * 0.58f, sz, say, White, 0);
        if (slim)
        {
            void Val(float y, string a, double v, bool me) { p.Round(m, y, w - 2 * m, 52, 8, me ? new(24, 40, 60, 255) : new(15, 21, 30, 255)); p.Text(m + 9, y + 4, 15, a, me ? White : Grey); double k = Math.Clamp(v / RoverLock.CabinKPa, 0, 1); p.Text(w - m - 9, y + 20, 22, v > 0.005 ? FormattableString.Invariant($"{v:0.0}") : "0", White, 1); p.Text(m + 9, y + 26, 14, "kPa", Dim); p.Round(m + 9, y + 45, (w - 2 * m - 18) * (float)Math.Max(k, 0.01), 4, 2, k > 0.8 ? Green : k > 0.35 ? Amber : Red); }
            Val(50, "CABIN", RoverLock.CabinKPa, key == "hatch_cab"); Val(108, "AIRLOCK", f.Lock, lockSide); Val(166, "OUTSIDE", f.Out, key == "door_out");
        }
        else
        {
            // three rooms in a row, each as full as its air, and the doors between them
            float cw = (w - 2 * m) / 3; for (int i = 0; i < 3; i++)
            {
                double v = i == 0 ? RoverLock.CabinKPa : i == 1 ? f.Lock : f.Out, k = Math.Clamp(v / RoverLock.CabinKPa, 0, 1); float x = m + i * cw + 3, h = 112, y = 74; p.Text(x + cw / 2 - 3, 50, 16, new[] { "CABIN", "LOCK", "OUTSIDE" }[i], i == 1 && lockSide ? White : Grey, 0);
                p.Round(x, y, cw - 6, h, 7, new(14, 20, 29, 255)); float hh = (float)(h * k); if (hh > 6) { p.Grad(x + 2, y + h - hh + 2, cw - 10, hh - 4, A(k > 0.8 ? Green : Amber, 0.55), A(k > 0.8 ? Green : Amber, 0.18), 8); p.Line(x + 3, y + h - hh + 2, x + cw - 9, y + h - hh + 2, k > 0.8 ? Green : Amber, 2); }
                for (int t = 1; t < 5; t++) p.Line(x + 2, y + h * t / 5, x + 9, y + h * t / 5, A(White, 0.3), 1); p.RoundFrame(x, y, cw - 6, h, 7, i == 1 && lockSide ? Blue : Line1, 1.6f);
                p.Text(x + cw / 2 - 3, y + h / 2 - 17, 26, v > 0.005 ? FormattableString.Invariant($"{v:0.0}") : "0", White, 0); p.Text(x + cw / 2 - 3, y + h / 2 + 14, 14, "kPa", Grey, 0);
                if (i == 1 && f.LockMoving) for (int q = 0; q < 4; q++) { double t = (f.Wall * 0.9 + q * 0.25) % 1; float yy = y + h - 8 - (float)((f.Flow > 0 ? t : 1 - t) * (h - 16)); p.Dot(x + 12 + q * (cw - 30) / 3, yy, 3, A(White, 0.8 * Math.Sin(t * Math.PI))); }
            }
            p.Line(m + cw, 92, m + cw, 168, f.Hatch > 0 ? Green : White, f.Hatch > 0.5 ? 1.5f : 5); p.Line(m + 2 * cw, 92, m + 2 * cw, 168, f.Door > 0 ? Amber : White, f.Door > 0.5 ? 1.5f : 5);
            p.Text(w / 2, 194, 15, f.LockMoving ? $"{RoverLock.Kpa(f.Lock)}" : f.Mars ? "Outside: thin carbon dioxide" : f.Out < 0.001 ? "Outside: vacuum" : $"Outside: {RoverLock.Kpa(f.Out)}", f.LockMoving ? Amber : Grey, 0);
        }
        // the buttons, big: they are for a glove
        float by = slim ? 226 : 218; bool no = f.Busy && !inner;
        if (p.Key(m, by, w - 2 * m, slim ? 76 : 70, inner ? open ? slim ? "SHUT" : "SHUT THE HATCH" : slim ? "OPEN" : "OPEN THE HATCH" : open ? slim ? "SHUT" : "SHUT THE DOOR" : slim ? "OPEN" : "OPEN THE DOOR", !no, open, slim ? "" : "door", inner ? Green : Amber, 24)) o.Do(inner ? "hatch" : "door");
        if (slim) { if (p.Key(m, by + 84, w - 2 * m, 76, f.LockFull ? "EMPTY" : "FILL", f.Door <= 0 && f.Hatch <= 0 && !f.DoorOut && !f.HatchOut, false, "", null, 22)) o.Do("air"); }
        else
        {
            float h2 = (w - 2 * m - 8) / 2; if (p.Key(m, by + 78, h2, 62, f.LockFull ? "EMPTY" : "FILL", f.Door <= 0 && f.Hatch <= 0 && !f.DoorOut && !f.HatchOut, false, "air", null, 20)) o.Do("air");
            if (p.Key(m + h2 + 8, by + 78, h2, 62, inner ? "DOOR" : "HATCH", inner ? !f.Busy : true, inner ? f.DoorOut : f.HatchOut, "door", inner ? Amber : Green, 20)) o.Do(inner ? "door" : "hatch");
            p.Text(w / 2, 374, 15, no ? "Stop the rover first" : open && moving && f.LockMoving ? "It opens by itself when even" : "", Amber, 0);
        }
    }

    // ------------------------------------------------------------------ SCIENCE
    private static ImColor8 StoneOf(string type) { int h = 17; foreach (char c in type) h = h * 31 + c; h &= 0xffff; return Mix(Mix(new(150, 146, 140, 255), new(176, 120, 84, 255), h % 97 / 97.0), new(96, 104, 120, 255), h / 97 % 89 / 130.0); }
    private static void Stone(TouchPane p, float x, float y, float r, int seed, ImColor8 c)
    {
        Span<float2> s = stackalloc float2[9]; for (int i = 0; i < 9; i++) { double a = i * 2 * Math.PI / 9, q = r * (0.78 + 0.22 * Math.Sin(seed * 12.9 + i * 78.2)); s[i] = new(x + (float)(q * Math.Cos(a)), y + (float)(q * 0.84 * Math.Sin(a))); } p.Shape(s, Mix(c, Ink, 0.25));
        for (int i = 0; i < 9; i++) { float2 a = s[i], b = s[(i + 1) % 9]; p.Quad(a, b, new(x + (b.X - x) * 0.35f - r * 0.12f, y + (b.Y - y) * 0.35f - r * 0.15f), new(x + (a.X - x) * 0.35f - r * 0.12f, y + (a.Y - y) * 0.35f - r * 0.15f), Mix(c, i is > 4 and < 8 ? White : Ink, i is > 4 and < 8 ? 0.28 : 0.10 + 0.06 * (i % 3))); }
    }

    private static void Science(TouchPane p, Facts f, Orders o)
    {
        p.Panel(12, 48, 250, 270); p.Text(22, 52, 15, $"Samples aboard: {f.Samples.Count}", White); int n = 0, most = f.Samples.Count > 6 ? 5 : 6;
        foreach (var (no, type, kg, worth, looked) in f.Samples.OrderBy(s => s.looked).Take(most))
        {
            float y = 78 + n++ * 39; bool now = f.Looking == no; p.Round(18, y, 238, 35, 7, now ? new(22, 46, 74, 255) : new(20, 28, 39, 255)); if (now) p.Round(18, y + 31, (float)(238 * Math.Clamp(f.Looked, 0.02, 1)), 4, 2, Blue);
            Stone(p, 40, y + 17, 13, no, StoneOf(type)); p.TextFit(62, y + 3, 15, type, White, 188); p.Text(62, y + 19, 14, $"no. {no}   {kg * 1000:0} g", Dim); p.Text(248, y + 18, 15, looked ? "done" : now ? $"{f.Looked * 100:0} %" : $"+{worth:0.0}", looked ? Green : now ? Blue : Grey, 1);
        }
        if (n == 0) { Stone(p, 137, 150, 34, 3, new(90, 92, 98, 255)); p.Text(137, 206, 15, "None yet: pick stones up outside", Grey, 0); p.Text(137, 226, 15, "with the tongs and bring them in", Grey, 0); } else if (f.Samples.Count > 6) p.Text(137, 78 + n * 39 + 8, 15, $"and {f.Samples.Count - 5} more", Grey, 0);

        // through the microscope: a thin slice of the stone between crossed filters, turning
        const float mx = 352, my = 138, mr = 76; p.Dot(mx, my, mr + 9, new(34, 42, 54, 255)); p.Dot(mx, my, mr + 5, new(8, 10, 14, 255)); var cur = f.Samples.FirstOrDefault(s => s.no == f.Looking);
        if (f.Looking >= 0 && cur.type != null)
        {
            double turn = f.Wall * 0.12; ImColor8 b = StoneOf(cur.type);
            for (int i = 0; i < 46; i++)
            {
                double q = Math.Sqrt((i + 0.5) / 46) * (mr - 9), a = i * 2.39996 + cur.no; float x = mx + (float)(q * Math.Cos(a + turn)), y = my + (float)(q * Math.Sin(a + turn)); int hue = (i * 7 + cur.no * 3) % 6; ImColor8 c = hue switch { 0 => new(232, 232, 226, 255), 1 => new(70, 74, 84, 255), 2 => new(222, 160, 70, 255), 3 => new(110, 150, 214, 255), 4 => new(196, 92, 126, 255), _ => b };
                Span<float2> s = stackalloc float2[6]; for (int k = 0; k < 6; k++) { double t = k * Math.PI / 3 + i + turn, l = 16 * (0.8 + 0.3 * Math.Sin(i * 3.1 + k * 2.3)); l = Math.Min(l, mr - q); s[k] = new(x + (float)(l * Math.Cos(t)), y + (float)(l * Math.Sin(t))); } p.Shape(s, Mix(c, Ink, 0.15 + 0.45 * Math.Pow(Math.Sin(turn * 2 + i), 2)));
            }
            p.Line(mx - mr + 6, my, mx + mr - 6, my, A(White, 0.25), 1); p.Line(mx, my - mr + 6, mx, my + mr - 6, A(White, 0.25), 1); p.Arc(mx, my, mr + 7, -Math.PI / 2, -Math.PI / 2 + 2 * Math.PI * Math.Clamp(f.Looked, 0, 1), Blue, 4); p.TextFit(276, 228, 15, cur.type, White, 156);
        }
        else { p.Sign("eye", mx, my - 8, 22, Dim); p.Text(mx, my + 20, 15, "Microscope", Dim, 0); p.Text(mx, 228, 15, f.AtBench ? "Somebody is at the bench" : "Nobody at the bench", f.AtBench ? Green : Grey, 0); }
        bool any = f.Samples.Any(s => !s.looked); if (p.Key(272, 252, 160, 48, f.Looking >= 0 ? "STOP" : "LOOK AT THEM", f.Looking >= 0 || any && f.AtBench, f.Looking >= 0, "eye")) o.Do("look");

        p.Panel(442, 48, 194, 176); p.Text(452, 52, 15, "In its lockers", White); for (int i = 0; i < f.Stowed.Count && i < 5; i++) { bool e = f.Stowed[i].what == "empty"; p.Dot(456, 86 + i * 29, 3.5f, e ? Rule : Green); p.TextFit(466, 73 + i * 29, 14, f.Stowed[i].where, Dim, 164); p.TextFit(466, 87 + i * 29, 14, f.Stowed[i].what, e ? Dim : White, 164); }
        // what its radar has listened to under the ground
        p.Panel(442, 232, 194, 86); p.Text(452, 236, 15, "Ground radar", White); for (int i = 0; i < 44; i++) { double t = Math.Abs(f.Speed) > 0.3 ? f.Wall * 1.5 : 0, d = i + Math.Floor(t); for (int k = 0; k < 3; k++) { double y = 262 + k * 9 + 3.5 * Math.Sin(d * 0.21 + k * 1.7) + 2 * Math.Sin(d * 0.53 + k); p.Fill(452 + i * 4, (float)y, 4.2f, 2.4f, A(k == 0 ? Sand : k == 1 ? Amber : Ice, Math.Abs(f.Speed) > 0.3 ? 0.9 : 0.35)); } }
        p.Text(452, 297, 15, $"{f.Cells150} places", Grey); p.Text(626, 297, 15, $"{f.GroundPts:0.0} points", White, 1);
        p.TextFit(16, 334, 15, f.AtBench || !any ? "A third of a sample's science here, and all of it once it gets to Earth." : "Somebody has to sit at the bench: go there yourself, or CABIN, a kitten, the bench.", f.AtBench || !any ? Grey : Amber, 616);
        p.TextFit(16, 358, 15, "Experiments go in the side lockers and on the airlock's floor.", Dim, 616);
    }

    // ------------------------------------------------------------------ GROUND: the land ahead in relief
    private static void Ground(TouchPane p, Facts f)
    {
        const float x0 = 12, y0 = 48, w = 482, h = 340; p.Round(x0 - 2, y0 - 2, w + 4, h + 4, 8, Line1); p.Fill(x0, y0, w, h, new(16, 20, 27, 255)); float cw = w / (GroundMap.NX - 1), ch = h / (GroundMap.NY - 1); double?[,] g = GroundMap.H; double lo = double.MaxValue, hi = double.MinValue;
        foreach (double? q in g) if (q is double z) { lo = Math.Min(lo, z); hi = Math.Max(hi, z); }
        double span = Math.Max(1.5, hi - lo); ImColor8 deep = f.Mars ? new(70, 34, 26, 255) : new(52, 54, 62, 255), mid = f.Mars ? new(168, 92, 58, 255) : new(128, 128, 134, 255), high = f.Mars ? new(232, 176, 128, 255) : new(214, 212, 208, 255);
        float GX(double i) => x0 + (float)i * cw; float GY(double j) => y0 + h - (float)j * ch;
        for (int j = 0; j < GroundMap.NY - 1; j++) for (int i = 0; i < GroundMap.NX - 1; i++)
        {
            if (g[i, j] is not double a || g[i + 1, j] is not double b || g[i, j + 1] is not double c || g[i + 1, j + 1] is not double d) continue;
            double sx = (b + d - a - c) / 2 / GroundMap.Cell, sy = (c + d - a - b) / 2 / GroundMap.Cell, sl = Math.Sqrt(sx * sx + sy * sy), lit = Math.Clamp(0.78 + (sx * 0.9 - sy * 0.6) * 1.7, 0.25, 1.35), k = ((a + b + c + d) / 4 - lo) / span;
            ImColor8 col = k < 0.5 ? Mix(deep, mid, k * 2) : Mix(mid, high, k * 2 - 1); if (sl > 0.45) col = Mix(col, Red, 0.62); else if (sl > 0.27) col = Mix(col, Amber, 0.45); col = lit < 1 ? Mix(new(8, 9, 14, 255), col, lit) : Mix(col, White, lit - 1);
            p.Fill(GX(i), GY(j + 1), cw + 0.7f, ch + 0.7f, col);
        }
        // lines of equal height
        double every = span > 40 ? 5 : span > 16 ? 2 : span > 6 ? 1 : 0.5; for (int j = 0; j < GroundMap.NY - 1; j++) for (int i = 0; i < GroundMap.NX - 1; i++)
        {
            if (g[i, j] is not double a || g[i + 1, j] is not double b || g[i, j + 1] is not double c || g[i + 1, j + 1] is not double d) continue;
            double mn = Math.Min(Math.Min(a, b), Math.Min(c, d)), mx = Math.Max(Math.Max(a, b), Math.Max(c, d)); int drawn = 0;
            for (double v = Math.Ceiling(mn / every) * every; v < mx && drawn < 3; v += every, drawn++)
            {
                float2 e0 = default, e1 = default; int n = 0; void E(double q0, double q1, double ax, double ay, double bx, double by) { if (q0 < v == q1 < v || n > 1) return; double t = (v - q0) / (q1 - q0); var e = new float2(GX(i + ax + (bx - ax) * t), GY(j + ay + (by - ay) * t)); if (n++ == 0) e0 = e; else e1 = e; }
                E(a, b, 0, 0, 1, 0); E(b, d, 1, 0, 1, 1); E(c, d, 0, 1, 1, 1); E(a, c, 0, 0, 0, 1); if (n == 2) p.Line(e0.X, e0.Y, e1.X, e1.Y, A(Ink, Math.Abs(v / every % 5) < 0.01 ? 0.7 : 0.35), 1);
            }
        }
        float X(double side) => x0 + w / 2 - (float)(side / GroundMap.Cell) * cw; float Y(double ahead) => y0 + h - (float)((ahead + GroundMap.Behind) / GroundMap.Cell) * ch; bool In(float x, float y) => x > x0 + 3 && x < x0 + w - 3 && y > y0 + 3 && y < y0 + h - 3;
        // rings of distance, and where its wheels go as they are turned now
        foreach (int d in new[] { 25, 50, 75 }) { float2 was = default; bool ok = false; for (int i = -20; i <= 20; i++) { double a = i * 0.055; var q = new float2(X(d * Math.Sin(a)), Y(d * Math.Cos(a))); bool now = In(q.X, q.Y); if (ok && now) p.Line(was.X, was.Y, q.X, q.Y, A(White, 0.40), 1.2f); was = q; ok = now; } p.Round(X(0) + 4, Y(d) - 9, 36, 18, 5, new(8, 12, 18, 190)); p.Text(X(0) + 22, Y(d) - 8, 14, $"{d} m", White, 0); }
        if (!f.Crab) foreach (double e in new[] { 1.58, -1.58 }) { double a = 0, s = 0, y = 1.7; float2 was = new(X(e), Y(y)); for (int i = 0; i < 26; i++) { y += Math.Cos(a) * 1.3; s += Math.Sin(a) * 1.3; a += f.Curve * 1.3; var q = new float2(X(s + e * Math.Cos(a)), Y(y - e * Math.Sin(a))); if (!In(q.X, q.Y) || Math.Abs(a) > 1.5) break; p.Line(was.X, was.Y, q.X, q.Y, A(Ice, 0.95 - i * 0.03), 2.2f); was = q; } }
        if (f.Beam > 0) p.Cone(X(0), Y(2), -Math.PI / 2, 0.3, f.Beam > 1 ? 120 : 60, Lamp, 0.22);
        p.Image("rover_top", X(0), Y(0), 34 * 260 / 300f, 34, 0, 1, 1); p.Arc(X(0), Y(0), 21, 0, 2 * Math.PI, White, 1.5f);
        foreach (var (name, a, s) in GroundMap.Marks) if (In(X(s), Y(a))) { p.Dot(X(s), Y(a), 8, A(Blue, 0.35)); p.Dot(X(s), Y(a), 4.5f, Blue); float tw = Math.Min(110, p.TextW(14, name)) + 10; p.Round(X(s) + 10, Y(a) - 9, tw, 18, 5, new(8, 12, 18, 200)); p.TextFit(X(s) + 15, Y(a) - 8, 14, name, White, 110); }
        // beside it
        p.Panel(504, 48, 132, 74); p.Text(514, 52, 14, "Heading", Grey); p.Text(514, 69, 22, $"{f.Heading:000} deg", White); p.Text(514, 99, 14, $"{new[] { "North", "North-east", "East", "South-east", "South", "South-west", "West", "North-west" }[(int)Math.Round(f.Heading / 45) % 8]}", Grey);
        p.Panel(504, 130, 132, 58); p.Text(514, 134, 14, "Safe speed", Grey); p.Text(514, 152, 22, $"{f.Safe * 3.6:0} km/h", f.Safe < 2 ? Amber : White);
        p.Panel(504, 196, 132, 84); void K(float y, ImColor8 c, string s) { p.Round(514, y + 2, 13, 13, 3, c); p.Text(534, y, 14, s, White); } K(202, mid, "easy"); K(222, Mix(mid, Amber, 0.55), "15 deg, slow"); K(242, Mix(mid, Red, 0.7), "over 24 deg"); p.Text(514, 260, 14, FormattableString.Invariant($"lines: {every:0.#} m"), Dim);
        p.Panel(504, 288, 132, 100); p.Text(514, 292, 14, "Near by", Grey); int m = 0; foreach (var (name, a, s) in GroundMap.Marks.OrderBy(q => q.ahead * q.ahead + q.side * q.side).Take(4)) { float y = 311 + 18 * m++; double b = Math.Atan2(-s, a); p.Line(519 - 5 * (float)Math.Sin(b), y + 9 + 5 * (float)Math.Cos(b), 519 + 5 * (float)Math.Sin(b), y + 9 - 5 * (float)Math.Cos(b), Blue, 2); p.Dot(519 + 5 * (float)Math.Sin(b), y + 9 - 5 * (float)Math.Cos(b), 2.4f, Blue); p.TextFit(529, y, 14, $"{Km(Math.Sqrt(a * a + s * s))} {name}", White, 104); } if (m == 0) p.Text(514, 312, 14, "nothing", Dim);
    }
}
