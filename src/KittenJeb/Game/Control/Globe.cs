using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using KittenJeb.Util;
using static KittenJeb.Game.Control.Glassboard;
using Col = Brutal.ImGuiApi.ImColor8;

namespace KittenJeb.Game.Control;

/// <summary>A craft as the globe shows it. At: over the turning Earth, in km (x to 0 N 0 E, y to 90 E, z to the pole).</summary>
internal sealed class GlobeCraft
{
    public string Name = "", Kind = "ship", Where = "";
    /// <summary>The vehicle it is part of: a stack is one mark.</summary>
    public string Vehicle = "";
    public (double X, double Y, double Z) At;
    /// <summary>It goes round the Earth or stands on it (not at the Moon).</summary>
    public bool Here = true;
    public double Alt, Speed, T = double.NaN;
}

/// <summary>What the globe draws: every craft of ours that is out, and the way ahead of the one that is chosen, as the game itself computes it.</summary>
internal sealed class GlobeData
{
    public readonly List<GlobeCraft> All = new();
    public readonly List<(double t, (double X, double Y, double Z) at)> Path = new();
    public string PathOf = "";
    public double Now;
}

internal static class Globe
{
    public const string Id = "s:globe";
    internal const double R = 6378.14, Safe = R + 500, Dist = 30000, Side = 3250, Fov = 35, Mark = 28 * 28;
    /// <summary>The craft it turns to and whose orbit is drawn.</summary>
    public static string Pick = "";
    internal static double Rx, Ry, D = Dist;
    private static double _tx, _ty, _wall;
    private static bool _turned, _any;
    private static string _with = "", _drag = "";
    private static double _mx0, _my0, _tx0, _ty0;
    private static int _row;
    /// <summary>When somebody last looked at it (s): nothing is computed for a globe that nobody sees.</summary>
    public static double Wanted = double.NegativeInfinity;

    /// <summary>The bench has its own.</summary>
    internal static Func<double> Clock = () => Environment.TickCount64 / 1000.0;
    internal static void Forget() { Pick = _with = _drag = ""; _turned = _any = false; Rx = Ry = _tx = _ty = 0; D = Dist; _row = 0; }

    internal struct V { public double X, Y, Z; }
    /// <summary>From over the Earth into the picture's space: x to the right, y up, z towards the eye.</summary>
    internal static V Turn((double X, double Y, double Z) p, double side)
    {
        double x = p.X, y = p.Z, z = -p.Y, c = Math.Cos(Ry), s = Math.Sin(Ry);
        (x, z) = (x * c + z * s, -x * s + z * c);
        c = Math.Cos(Rx); s = Math.Sin(Rx);
        return new V { X = x + side, Y = y * c - z * s, Z = y * s + z * c };
    }
    /// <summary>The turn that brings a place to the middle.</summary>
    internal static (double rx, double ry) To((double X, double Y, double Z) p)
    {
        double x = p.X, y = p.Z, z = -p.Y, l = Math.Sqrt(x * x + y * y + z * z);
        return l < 1 ? (0, 0) : (Math.Asin(Math.Clamp(y / l, -1, 1)), -Math.Atan2(x, z));
    }
    internal static (double X, double Y, double Z) Up((double X, double Y, double Z) p)
    {
        double l = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
        return l >= Safe || l < 1 ? p : (p.X * Safe / l, p.Y * Safe / l, p.Z * Safe / l);
    }
    /// <summary>Whether the Earth stands before it.</summary>
    internal static bool Hidden(in V p, double side)
    {
        double dx = p.X, dy = p.Y, dz = p.Z - D, a = dx * dx + dy * dy + dz * dz, b = -dx * side + dz * D, c = side * side + D * D - R * R, q = b * b - a * c;
        if (q <= 0) return false;
        double t = (-b - Math.Sqrt(q)) / a;
        return t > 0 && t < 0.9999;
    }

    /// <summary>The chosen craft, and where it all turns to; once a frame, whichever screens show it.</summary>
    private static GlobeCraft? Step(RoomData d)
    {
        GlobeData g = d.Globe;
        string with = d.Ship.Name + "|" + d.Boost.Name;
        if (with != _with || !g.All.Exists(c => c.Name == Pick))
        {
            string to = d.Ship.Name.Length > 0 && g.All.Exists(c => c.Name == d.Ship.Name) ? d.Ship.Name : d.Boost.Name.Length > 0 && g.All.Exists(c => c.Name == d.Boost.Name) ? d.Boost.Name : g.All.FirstOrDefault()?.Name ?? "";
            if (to != Pick || with != _with) _turned = false;
            (Pick, _with) = (to, with);
        }
        GlobeCraft? me = g.All.Find(c => c.Name == Pick);
        double wall = Clock();
        Wanted = wall;
        double dt = Math.Clamp(wall - _wall, 0, 0.25);
        if (dt <= 0 && _any) return me;
        _wall = wall;
        if (!_turned && me is { Here: true }) (_tx, _ty) = To(me.At);
        else if (!_any) (_tx, _ty) = To(At(25.997, -97.157, R));          // Starbase
        // the whole of a high orbit must fit: from further away then
        double far = R;
        if (me is { Here: true })
        {
            far = Math.Max(far, Len(me.At));
            if (g.PathOf == Pick) foreach (var (_, at) in g.Path) far = Math.Max(far, Len(at));
        }
        double dist = Math.Max(Dist, far * 3.2);
        double k = _any ? 1 - Math.Pow(0.9, dt * 60) : 1;
        _any = true;
        _tx = Math.Clamp(_tx, -Math.PI / 2, Math.PI / 2);
        Rx += (_tx - Rx) * k;
        Ry += Math.IEEERemainder(_ty - Ry, Math.Tau) * k;
        D += (dist - D) * k;
        return me;
    }
    private static double Len((double X, double Y, double Z) p) => Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
    public static (double X, double Y, double Z) At(double lat, double lon, double r)
    {
        double a = lat * Math.PI / 180, o = lon * Math.PI / 180;
        return (r * Math.Cos(a) * Math.Cos(o), r * Math.Cos(a) * Math.Sin(o), r * Math.Sin(a));
    }

    /// <summary>Held and moved: it turns under the mouse.</summary>
    private static void Drag(string pane, float h, bool start)
    {
        if (start) { _drag = pane; (_mx0, _my0) = (MouseX, MouseY); (_tx0, _ty0) = (_tx, _ty); }
        if (_drag != pane) return;
        if (!Down) { _drag = ""; return; }
        double dx = MouseX - _mx0, dy = MouseY - _my0, k = 0.0025 * 907 / h;
        if (!_turned && dx * dx + dy * dy < 9) return;
        _turned = true;
        _tx = Math.Clamp(_tx0 + dy * k, -Math.PI / 2, Math.PI / 2);
        _ty = _ty0 + dx * k;
    }

    // ------------------------------------------------------------------ the picture
    private const int NU = 72, NV = 36, Maps = 5;
    private static readonly (float x, float y, bool ok)[] _p = new (float, float, bool)[(NU + 1) * (NV + 1)];
    private static readonly sbyte[] _lod = new sbyte[NU * NV];

    /// <summary>The Earth, the way ahead and the marks, in a box; side: how far right of the middle it stands (km), as beside the numbers on the page.</summary>
    internal static void Draw(RoomData d, GlobeCraft? me, float x0, float y0, float w, float h, double side)
    {
        double K = h / 2 / Math.Tan(Fov / 2 * Math.PI / 180), cx = x0 + w / 2, cy = y0 + h / 2;
        side *= D / Dist;
        (float x, float y) Px2(in V p) { double z = Math.Max(D - p.Z, 1); return ((float)(cx + p.X * K / z), (float)(cy - p.Y * K / z)); }
        Area(x0, y0, w, h);
        Fill(x0, y0, w, h, new Col(0, 0, 0, 255));
        Cropped = true;
        var white = new Col(255, 255, 255, 255);
        // the glow behind it: a square of 30,000 km, 5,000 behind, half as bright as it is
        if (ControlArt.Tex("globe_glow") is { } glow)
        {
            float q = (float)(15000 * K / (D + 5000));
            Patch(glow, (float)cx - q, (float)cy - q, (float)cx + q, (float)cy - q, (float)cx + q, (float)cy + q, (float)cx - q, (float)cy + q, 0, 0, 1, 1, new Col(128, 128, 128, 255));
        }
        for (int j = 0; j <= NV; j++)
            for (int i = 0; i <= NU; i++)
            {
                V p = Turn(At(90 - 180.0 * j / NV, -180 + 360.0 * i / NU, R), side);
                var (px, py) = Px2(p);
                _p[j * (NU + 1) + i] = (px, py, true);
            }
        // each piece from the map that has about a dot of it to a dot of the screen, or the far edge would crawl
        for (int j = 0; j < NV; j++)
            for (int i = 0; i < NU; i++)
            {
                var a = _p[j * (NU + 1) + i]; var b = _p[j * (NU + 1) + i + 1]; var c = _p[(j + 1) * (NU + 1) + i + 1]; var e = _p[(j + 1) * (NU + 1) + i];
                float area = (c.x - a.x) * (e.y - b.y) - (c.y - a.y) * (e.x - b.x);
                if (area <= 0) { _lod[j * NU + i] = -1; continue; }          // its back
                float across = Math.Max(Far(a, b), Far(e, c)), down = Math.Max(Far(a, e), Far(b, c));
                double lat = Math.Cos((90 - 180.0 * (j + .5) / NV) * Math.PI / 180), tx = 4096.0 / NU / Math.Max(across * Glassboard.Px, .01), ty = 2048.0 / NV / Math.Max(down * Glassboard.Px, .01);
                double need = lat < .3 ? Math.Max(Math.Min(tx, ty * 4), ty) : Math.Max(tx, ty);
                _lod[j * NU + i] = (sbyte)Math.Clamp((int)Math.Floor(Math.Log2(need) + .4), 0, Maps - 1);
            }
        for (int l = 0; l < Maps; l++)
        {
            ImTextureRef? map = null; bool asked = false;
            for (int j = 0; j < NV; j++)
                for (int i = 0; i < NU; i++)
                {
                    if (_lod[j * NU + i] != l) continue;
                    if (!asked) { asked = true; for (int m2 = l; m2 < Maps && map == null; m2++) map = ControlArt.Tex("globe_earth_" + m2); }          // one that did not load: the next smaller
                    if (map is not { } m) continue;
                    var a = _p[j * (NU + 1) + i]; var b = _p[j * (NU + 1) + i + 1]; var c = _p[(j + 1) * (NU + 1) + i + 1]; var e = _p[(j + 1) * (NU + 1) + i];
                    Patch(m, a.x, a.y, b.x, b.y, c.x, c.y, e.x, e.y, (float)i / NU, (float)j / NV, (float)(i + 1) / NU, (float)(j + 1) / NV, white);
                }
        }
        // its edge, soft
        {
            double dd = Math.Sqrt(side * side + D * D), nx = -side / dd, nz = D / dd, back = R * R / dd, rr = R * Math.Sqrt(1 - R * R / dd / dd);
            (float x, float y) was = default;
            const int n = 120;
            for (int i = 0; i <= n; i++)
            {
                double t = i * Math.Tau / n, u = rr * Math.Cos(t), v = rr * Math.Sin(t);
                var at = Px2(new V { X = side + nx * back + u * nz, Y = v, Z = nz * back - u * nx });
                if (i > 0) Line(was.x, was.y, at.x, at.y, new Col(0, 0, 0, 120), 1.5f / Math.Max(Glassboard.Px, .01f));
                was = at;
            }
        }
        // where it will go: the first half white, then it fades
        if (me is { Here: true, Alt: >= 500 } && d.Globe.PathOf == me.Name && d.Globe.Path.Count > 1)
        {
            var l = d.Globe.Path;
            int from = 0;
            while (from < l.Count && l[from].t <= d.Globe.Now) from++;
            V was = Turn(Up(me.At), side);
            bool hid = Hidden(was, side);
            for (int i = from; i < l.Count; i++)
            {
                V p = Turn(Up(l[i].at), side);
                bool h2 = Hidden(p, side);
                double k = (double)(i - from) / Math.Max(1, l.Count - from);
                if (!(hid && h2) && p.Z < D * .97 && was.Z < D * .97)
                {
                    V a = was, b = p;
                    if (hid != h2)          // as far as the Earth's edge
                    {
                        V lo = hid ? p : was, hi = hid ? was : p;
                        for (int s = 0; s < 7; s++) { V m = new() { X = (lo.X + hi.X) / 2, Y = (lo.Y + hi.Y) / 2, Z = (lo.Z + hi.Z) / 2 }; if (Hidden(m, side)) hi = m; else lo = m; }
                        if (hid) a = lo; else b = lo;
                    }
                    var (ax, ay) = Px2(a); var (bx, by) = Px2(b);
                    byte alpha = (byte)(255 * (k <= .5 ? 1 : Math.Max(0, 2 - 2 * k)));
                    if (alpha > 2) Line(ax, ay, bx, by, new Col(255, 255, 255, alpha), h / 520);
                }
                (was, hid) = (p, h2);
            }
        }
        // the marks: a stack has one; the chosen craft's last, over the others
        var seen = new HashSet<string>();
        if (me is { Here: true }) seen.Add(me.Vehicle);
        foreach (GlobeCraft c in d.Globe.All) if (c.Here && c.Alt >= 500 && seen.Add(c.Vehicle)) MarkOf(c);
        if (me is { Here: true }) MarkOf(me);
        Cropped = false;
        Area();

        void MarkOf(GlobeCraft c)
        {
            V p = Turn(Up(c.At), side);
            if (p.Z > D * .97 || Hidden(p, side)) return;
            var (x, y) = Px2(p);
            float q = (float)(Mark / 2 * K / (Dist - Safe) * (D > Dist * 1.02 ? .85 : (Dist - Safe) / (D - p.Z)) * (h < 600 ? 1.7 : 1));          // from further away it keeps its size; on the small screens it is larger, to be seen from the desks
            string n = c.Kind switch { "booster" => "globe_booster", "ship" => "globe_ship", _ => "globe_hls" };
            int l = 0;
            for (float has = 256; l < 3 && has / 2 >= 2 * q * Glassboard.Px; has /= 2) l++;
            if (ControlArt.Tex($"{n}_{l}") is { } t) Patch(t, x - q, y - q, x + q, y - q, x + q, y + q, x - q, y + q, 0, 0, 1, 1, new Col(255, 255, 255, 255));
            else { Ring(x, y, q * .72f, new Col(255, 255, 255, 140), 2); Disc(x, y, q * .3f, new Col(255, 255, 255, 255)); }
        }
        static float Far((float x, float y, bool) a, (float x, float y, bool) b) => MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));
    }

    // ------------------------------------------------------------------ the screens
    private static readonly Col Soft = new(240, 240, 250, 204), Faint = new(240, 240, 250, 153), Hair = new(255, 255, 255, 64);

    /// <summary>"SHIP 42", "BOOSTER 32"; the others by their own name.</summary>
    internal static string Say(string n) => n.Length > 1 && int.TryParse(n.AsSpan(1), out int k) ? n[0] == 'S' ? $"SHIP {k}" : n[0] == 'B' ? $"BOOSTER {k}" : n : n.ToUpperInvariant();

    internal static string Mission(double t)
    {
        if (double.IsNaN(t) || t < 0) return "-";
        long s = (long)t;
        return $"T+ {s / 86400}D {s / 3600 % 24:00}:{s / 60 % 60:00}";
    }

    /// <summary>The page itself: the numbers and the crafts at the left, the globe beside them. Fills w by h; keep: a part at the upper right that has buttons of its own.</summary>
    public static void Page(RoomData d, string pane, float w, float h, bool big, Func<bool> own)
    {
        GlobeCraft? me = Step(d);
        Draw(d, me, 0, 0, w, h, Side);
        bool taken = own();
        float x = big ? 48 : 18, cw = big ? 420 : 272, y;
        if (big) { Text(x, 40, 24, "ON-ORBIT", Soft); Text(x, 72, 46, "VEHICLE TRACKER", new Col(240, 240, 250, 255)); y = 152; }
        else { Text(x, 12, 28, "VEHICLE TRACKER", new Col(240, 240, 250, 255)); y = 54; }
        // which one to follow, two in a row; what does not fit comes with the arrow
        var all = d.Globe.All;
        int rows = big ? 5 : 3, room = rows * 2;
        float gap = big ? 14 : 8, bw = (cw - gap) / 2, bh = big ? 52 : 44, size = big ? 25 : 23;
        bool more = all.Count > room;
        int per = more ? room - 1 : room;
        if (_row * per >= Math.Max(1, all.Count)) _row = 0;
        int n = Math.Min(per, all.Count - _row * per);
        for (int i = 0; i < n; i++)
        {
            GlobeCraft c = all[_row * per + i];
            if (Button(x + i % 2 * (bw + gap), y + i / 2 * (bh + gap), bw, bh, Say(c.Name), 0, c.Name == Pick, size)) { Pick = c.Name; _turned = false; taken = true; }
        }
        if (more && Button(x + (room - 1) % 2 * (bw + gap), y + (room - 1) / 2 * (bh + gap), bw, bh, "MORE", 0, false, size)) { _row++; taken = true; }
        if (all.Count == 0) Text(x, y + 8, size, "NO VEHICLES", Faint);
        y += Math.Max(1, (Math.Min(all.Count, room) + 1) / 2) * (bh + gap) + (big ? 14 : 2);
        if (me != null)
        {
            float rh = big ? 66 : 48, ts = big ? 26 : 23;
            string at = me.Here ? me.Alt < 2e6 ? $"{Math.Floor(me.Alt / 1000):#,0} KM" : $"{me.Alt / 1000:#,0} KM" : "-";
            (string l, string v)[] t = { (big ? "MISSION TIME" : "TIME", Mission(me.T)), ("SPEED", $"{Math.Floor(me.Speed * 3.6):#,0} KM/H"), ("ALTITUDE", at) };
            for (int i = 0; i < t.Length; i++)
            {
                Text(x, y + rh / 2 - ts * .56f, ts, t[i].l, Faint);
                Text(x + cw, y + rh / 2 - ts * .56f, ts, t[i].v, Soft, 1);
                y += rh;
                if (i + 1 < t.Length) Fill(x, y - 1, cw, big ? 1.5f : 1.5f, Hair);
            }
            if (!me.Here || big && me.Where.Length > 0) { string at2 = me.Where.ToUpperInvariant(); float z = Pages.Into(at2, ts, cw); Text(x, y + 10, z, at2, Faint); }
        }
        Drag(pane, h, !taken && Hit(x + cw + 10, big ? 90 : 60, w - x - cw - 10, h - (big ? 90 : 60)));
    }

    /// <summary>Only the globe, in the middle: one of the wall's small pictures.</summary>
    public static void Bare(RoomData d, float w, float h) => Draw(d, Step(d), 0, 0, w, h, 0);
}
