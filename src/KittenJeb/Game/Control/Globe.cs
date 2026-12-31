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
    /// <summary>What it goes round or stands on: E the Earth, M the Moon, - anything else.</summary>
    public char Body = 'E';
    /// <summary>Near the Earth still, and its way (with the burns that are planned) comes to the Moon.</summary>
    public bool ToMoon;
    public double Alt, Speed, T = double.NaN;
    public bool Has(char world) => Body == world || ToMoon && world == 'M';
}

/// <summary>The way ahead of a craft over the turning ground. Open: it does not come round again.</summary>
internal sealed class GlobeWay
{
    public string Of = "";
    public bool Open;
    public readonly List<(double t, (double X, double Y, double Z) at)> At = new();
}

/// <summary>The way from the Earth to the Moon, in km from the Earth's middle, in a space that does not turn (that of the ground as it lies now); the Moon where it will be when the craft arrives.</summary>
internal sealed class GlobeTrip
{
    public string Of = "";
    public (double X, double Y, double Z) Now, Moon;
    public double Arrive = double.NaN, Left;
    public readonly List<(double X, double Y, double Z)> Back = new(), Ahead = new();
}

/// <summary>What the globe draws: every craft of ours that is out, and the way ahead of the one that is chosen, as the game itself computes it.</summary>
internal sealed class GlobeData
{
    public readonly List<GlobeCraft> All = new();
    public readonly GlobeWay Way = new(), MoonWay = new();
    public readonly GlobeTrip Trip = new();
    /// <summary>What else there is on the Moon: the base, and vehicles that are not of the fleet.</summary>
    public readonly List<(string Name, (double X, double Y, double Z) At)> Dots = new();
    public double Now;
    public GlobeWay WayOf(char world) => world == 'M' ? MoonWay : Way;
    /// <summary>Something is at the Moon or goes there: only then does the Moon show by itself.</summary>
    public bool Lunar => Dots.Count > 0 || All.Exists(c => c.Has('M'));
}

internal static class Globe
{
    public const string Id = "s:globe", MoonId = "s:moon";
    internal const double R = 6378.14, Safe = R + 500, Dist = 30000, Side = 3250, Fov = 35, Mark = 28 * 28;
    /// <summary>One of the two: where it is turned to, and which craft it follows.</summary>
    internal sealed class Ball
    {
        public char World;
        public string Pick = "", With = "";
        public double Rx, Ry, D = Dist, Tx, Ty, Wall, Wanted = double.NegativeInfinity;
        public bool Turned, Any;
    }
    internal static Ball Earth = new() { World = 'E' }, Moon = new() { World = 'M' };
    /// <summary>The one that is being drawn.</summary>
    private static Ball B = Earth;
    /// <summary>Which of them the page shows, the other being in its corner.</summary>
    internal static char World = 'E';
    private static readonly HashSet<string> _going = new();
    private static string _followed = "";
    /// <summary>When somebody last looked at either (s): nothing is computed for a globe that nobody sees.</summary>
    public static double Wanted => Math.Max(Earth.Wanted, Moon.Wanted);
    internal static Ball Of(char world) => world == 'M' ? Moon : Earth;
    /// <summary>The craft the page turns to and whose orbit is drawn.</summary>
    public static string Pick { get => Of(World).Pick; set => Of(World).Pick = value; }
    internal static double Rx { get => B.Rx; set => B.Rx = value; }
    internal static double Ry { get => B.Ry; set => B.Ry = value; }
    internal static double D { get => B.D; set => B.D = value; }
    private static string _drag = "";
    private static double _mx0, _my0, _tx0, _ty0;
    private static int _row;

    /// <summary>The bench has its own.</summary>
    internal static Func<double> Clock = () => Environment.TickCount64 / 1000.0;
    internal static void Forget() { B = Earth = new() { World = 'E' }; Moon = new() { World = 'M' }; World = 'E'; _going.Clear(); _followed = _drag = ""; _row = 0; }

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

    /// <summary>The page goes by itself to the Moon for the ship the room follows when that is where it is or goes, for a craft that has just set out for it, and with the chosen one from one to the other;
    /// a hand on the button is never fought.</summary>
    private static void Which(RoomData d)
    {
        GlobeData g = d.Globe;
        string with = d.Ship.Name + "|" + d.Boost.Name;
        if (with != _followed)
        {
            _followed = with;
            Goto(g.All.Find(c => c.Name == d.Ship.Name) is { } s && s.Has('M') ? 'M' : 'E');
        }
        GlobeCraft? me = g.All.Find(c => c.Name == Pick);
        foreach (GlobeCraft c in g.All)
        {
            if (!c.ToMoon) { _going.Remove(c.Name); continue; }
            if (_going.Add(c.Name) && World == 'E' && (me == null || me == c || double.IsNaN(me.T))) { Goto('M'); Moon.Pick = c.Name; Moon.Turned = false; }
        }
        me = g.All.Find(c => c.Name == Pick);
        if (World == 'M' && me is { Body: 'E', ToMoon: false }) { Goto('E'); Earth.Pick = me.Name; Moon.Pick = ""; }
        if (World == 'E' && me is { Body: 'M' }) { Goto('M'); Moon.Pick = me.Name; Earth.Pick = ""; }
        static void Goto(char w) { World = w; _drag = ""; }
    }

    /// <summary>The craft a ball follows, and where it turns to; once a frame, whichever screens show it.</summary>
    private static GlobeCraft? Step(RoomData d, char world)
    {
        B = Of(world);
        GlobeData g = d.Globe;
        string with = d.Ship.Name + "|" + d.Boost.Name;
        GlobeCraft? me = g.All.Find(c => c.Name == B.Pick);
        if (with != B.With || me == null || !me.Has(world) && me.Body != '-')
        {
            GlobeCraft? to = g.All.Find(c => c.Name == d.Ship.Name && c.Has(world)) ?? g.All.Find(c => c.Name == d.Boost.Name && c.Has(world))
                ?? (world == 'M' ? g.All.Find(c => c.ToMoon) ?? g.All.Find(c => c.Body == 'M' && c.Alt >= 500) : null) ?? g.All.Find(c => c.Has(world));
            if ((to?.Name ?? "") != B.Pick || with != B.With) B.Turned = false;
            (B.Pick, B.With, me) = (to?.Name ?? "", with, to);
        }
        double wall = Clock();
        B.Wanted = wall;
        double dt = Math.Clamp(wall - B.Wall, 0, 0.25);
        if (dt <= 0 && B.Any) return me;
        B.Wall = wall;
        bool here = me?.Body == world;
        if (!B.Turned && here)
        {
            (B.Tx, B.Ty) = To(me!.At);
            // one far out would stand right before the ball: that is seen from the side
            double u = Math.Clamp((Len(me.At) / R - 2) / 2, 0, 1);
            B.Ty -= 70 * Math.PI / 180 * u * u * (3 - 2 * u); B.Tx *= 1 - .6 * u;
        }
        else if (!B.Any) (B.Tx, B.Ty) = world == 'E' ? To(At(25.997, -97.157, R)) : g.Dots.Count > 0 ? To(g.Dots[0].At) : (0, 0);          // Starbase; the side of the Moon that we see
        // the whole of a high orbit must fit: from further away then
        double far = R;
        if (here)
        {
            far = Math.Max(far, Len(me!.At));
            GlobeWay way = g.WayOf(world);
            if (way.Of == B.Pick && !way.Open) foreach (var (_, at) in way.At) far = Math.Max(far, Len(at));
        }
        double dist = Math.Max(Dist, far * 3.2);
        double k = B.Any ? 1 - Math.Pow(0.9, dt * 60) : 1;
        B.Any = true;
        B.Tx = Math.Clamp(B.Tx, -Math.PI / 2, Math.PI / 2);
        Rx += (B.Tx - Rx) * k;
        Ry += Math.IEEERemainder(B.Ty - Ry, Math.Tau) * k;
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
        if (start) { _drag = pane; (_mx0, _my0) = (MouseX, MouseY); (_tx0, _ty0) = (B.Tx, B.Ty); }
        if (_drag != pane) return;
        if (!Down) { _drag = ""; return; }
        double dx = MouseX - _mx0, dy = MouseY - _my0, k = 0.0025 * 907 / h;
        if (!B.Turned && dx * dx + dy * dy < 9) return;
        B.Turned = true;
        B.Tx = Math.Clamp(_tx0 + dy * k, -Math.PI / 2, Math.PI / 2);
        B.Ty = _ty0 + dx * k;
    }

    // ------------------------------------------------------------------ the picture
    private const int MU = 72, MV = 36, Maps = 5;
    private static readonly (float x, float y)[] _p = new (float, float)[(MU + 1) * (MV + 1)];
    private static readonly sbyte[] _lod = new sbyte[MU * MV];

    /// <summary>A ball with its map: put says where a point of its ground comes in the picture. A small one of a quarter of the pieces.</summary>
    private static void Sphere(char world, Func<(double, double, double), (float x, float y)> put, bool small)
    {
        int NU = small ? MU / 2 : MU, NV = small ? MV / 2 : MV;
        string name = world == 'M' ? "globe_moon_" : "globe_earth_";
        var white = new Col(255, 255, 255, 255);
        for (int j = 0; j <= NV; j++)
            for (int i = 0; i <= NU; i++) _p[j * (NU + 1) + i] = put(At(90 - 180.0 * j / NV, -180 + 360.0 * i / NU, R));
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
                    if (!asked) { asked = true; for (int m2 = l; m2 < Maps && map == null; m2++) map = ControlArt.Tex(name + m2); }          // one that did not load: the next smaller
                    if (map is not { } m) continue;
                    var a = _p[j * (NU + 1) + i]; var b = _p[j * (NU + 1) + i + 1]; var c = _p[(j + 1) * (NU + 1) + i + 1]; var e = _p[(j + 1) * (NU + 1) + i];
                    Patch(m, a.x, a.y, b.x, b.y, c.x, c.y, e.x, e.y, (float)i / NU, (float)j / NV, (float)(i + 1) / NU, (float)(j + 1) / NV, white);
                }
        }
        static float Far((float x, float y) a, (float x, float y) b) => MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));
    }

    private static void Glow(float x, float y, float q, byte bright)
    {
        if (ControlArt.Tex("globe_glow") is { } glow) Patch(glow, x - q, y - q, x + q, y - q, x + q, y + q, x - q, y + q, 0, 0, 1, 1, new Col(bright, bright, bright, 255));
    }

    private static void Icon(GlobeCraft c, float x, float y, float q)
    {
        string n = c.Kind switch { "booster" => "globe_booster", "ship" => "globe_ship", _ => "globe_hls" };
        int l = 0;
        for (float has = 256; l < 3 && has / 2 >= 2 * q * Glassboard.Px; has /= 2) l++;
        if (ControlArt.Tex($"{n}_{l}") is { } t) Patch(t, x - q, y - q, x + q, y - q, x + q, y + q, x - q, y + q, 0, 0, 1, 1, new Col(255, 255, 255, 255));
        else { Ring(x, y, q * .72f, new Col(255, 255, 255, 140), 2); Disc(x, y, q * .3f, new Col(255, 255, 255, 255)); }
    }

    /// <summary>The ball, the way ahead and the marks, in a box; side: how far right of the middle it stands (km), as beside the numbers on the page.</summary>
    internal static void Draw(RoomData d, GlobeCraft? me, float x0, float y0, float w, float h, double side, bool small = false)
    {
        char world = B.World;
        double K = h / 2 / Math.Tan(Fov / 2 * Math.PI / 180), cx = x0 + w / 2, cy = y0 + h / 2;
        side *= D / Dist;
        (float x, float y) Px2(in V p) { double z = Math.Max(D - p.Z, 1); return ((float)(cx + p.X * K / z), (float)(cy - p.Y * K / z)); }
        bool here = me?.Body == world;
        Area(x0, y0, w, h);
        Fill(x0, y0, w, h, new Col(0, 0, 0, 255));
        Cropped = true;
        // the glow behind it: a square of 30,000 km, 5,000 behind, half as bright as it is
        Glow((float)cx, (float)cy, (float)(15000 * K / (D + 5000)), (byte)(world == 'M' ? 70 : 128));
        Sphere(world, p => Px2(Turn(p, side)), small);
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
        GlobeWay way = d.Globe.WayOf(world);
        if (here && me!.Alt >= 500 && way.Of == me.Name && way.At.Count > 1)
        {
            var l = way.At;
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
        // what else there is up there: a dot in a ring
        if (world == 'M')
            foreach (var (n, at) in d.Globe.Dots)
            {
                V p = Turn(at, side);
                if (Hidden(p, side)) continue;
                var (x, y) = Px2(p);
                float q = h / 130;
                Disc(x, y, q, new Col(255, 255, 255, 230)); Ring(x, y, q * 2.1f, new Col(255, 255, 255, 120), Math.Max(1, h / 600));
                if (!small && h > 600 && n.Length > 0) Text(x + q * 3.2f, y - 13, 22, n, Soft);
            }
        // the marks: a stack has one; the chosen craft's last, over the others. On the Moon those that stand there too
        var seen = new HashSet<string>();
        if (here) seen.Add(me!.Vehicle);
        foreach (GlobeCraft c in d.Globe.All) if (c.Body == world && (c.Alt >= 500 || world == 'M') && seen.Add(c.Vehicle)) MarkOf(c);
        if (here) MarkOf(me!);
        Cropped = false;
        Area();

        void MarkOf(GlobeCraft c)
        {
            V p = Turn(Up(c.At), side);
            if (p.Z > D * .97 || Hidden(p, side)) return;
            var (x, y) = Px2(p);
            Icon(c, x, y, (float)(Mark / 2 * K / (Dist - Safe) * (D > Dist * 1.02 ? .85 : (Dist - Safe) / (D - p.Z)) * (h < 600 ? 1.7 : 1)));          // from further away it keeps its size; on the small screens it is larger, to be seen from the desks
        }
    }

    /// <summary>The way to the Moon, whole: the Earth, the Moon where it will be on arrival, the craft between them. Seen from 40 degrees over the plane it flies in; the distances true to each other, the two balls larger than
    /// they would be. x1: how much at the left is for the numbers.</summary>
    internal static void Way(RoomData d, GlobeCraft me, float x0, float y0, float w, float h, float x1, bool small = false)
    {
        GlobeTrip t = d.Globe.Trip;
        Area(x0, y0, w, h);
        Fill(x0, y0, w, h, new Col(0, 0, 0, 255));
        if (t.Of != me.Name || !(Len(t.Moon) > 1)) { Area(); return; }
        Cropped = true;
        // across: to the Moon; away: in the plane of the flight, square to it, from us
        double far = Len(t.Moon);
        var u = Times(t.Moon, 1 / far);
        var n = (X: 0.0, Y: 0.0, Z: 0.0);
        foreach (var p in t.Ahead.Concat(t.Back)) { var c = Cross(p, u); if (c.Z < 0) c = Times(c, -1); if (Len(c) > Len(n)) n = c; }
        if (Len(n) < 1) n = Cross(u, Math.Abs(u.Y) < .9 ? (0, 1, 0) : (1, 0, 0));
        n = Times(n, 1 / Len(n));
        var v = Cross(n, u);
        double se = Math.Sin(40 * Math.PI / 180), ce = Math.Cos(40 * Math.PI / 180);
        (double a, double b) Flat((double X, double Y, double Z) p) => (Dot(p, u), Dot(p, v) * se + Dot(p, n) * ce);
        float re = h * .085f, rm = h * .045f, left = x0 + x1 + re * 1.7f, right = x0 + w - rm * 3.2f;
        double lo = 0, hi = far, up = 1, down = 1;
        foreach (var p in t.Ahead.Concat(t.Back)) { var (a, b) = Flat(p); lo = Math.Min(lo, a); hi = Math.Max(hi, a); up = Math.Max(up, b); down = Math.Max(down, -b); }
        double k = Math.Min((right - left) / (hi - lo), h * .74 / (up + down));
        double ox = left - lo * k + ((right - left) - (hi - lo) * k) / 2, oy = y0 + h * (small ? .5 : .47) + (up - down) / 2 * k;
        (float x, float y) At2((double X, double Y, double Z) p) { var (a, b) = Flat(p); return ((float)(ox + a * k), (float)(oy - b * k)); }
        var e = At2((0, 0, 0)); var m = At2(t.Moon);
        float thin = Math.Max(1, h / 700);
        Glow(e.x, e.y, re * 2.2f, 110); Glow(m.x, m.y, rm * 2.2f, 60);          // under the lines: it is not clear at its edge
        // the Moon's own way round the Earth, a little of it on both sides
        {
            var was = m;
            foreach (int s in new[] { -1, 1 })
            {
                was = m;
                for (int i = 1; i <= 24; i++)
                {
                    double q = s * i * .02; var at = At2((X: far * (Math.Cos(q) * u.X + Math.Sin(q) * v.X), Y: far * (Math.Cos(q) * u.Y + Math.Sin(q) * v.Y), Z: far * (Math.Cos(q) * u.Z + Math.Sin(q) * v.Z)));
                    Line(was.x, was.y, at.x, at.y, new Col(255, 255, 255, (byte)(70 * (1 - i / 25.0))), thin); was = at;
                }
            }
        }
        void Go(List<(double X, double Y, double Z)> l, byte alpha, float wide) { for (int i = 1; i < l.Count; i++) { var a = At2(l[i - 1]); var b = At2(l[i]); Line(a.x, a.y, b.x, b.y, new Col(255, 255, 255, alpha), wide); } }
        Go(t.Back, 80, h / 520); Go(t.Ahead, 255, h / 520);
        // the balls over the lines, as they are seen from there; the Moon keeps the same side towards the Earth
        Round('E', e, re, u, v, n);
        Round('M', m, rm, (-1, 0, 0), (0, -1, 0), (0, 0, 1));
        void Round(char world, (float x, float y) at, float r, (double, double, double) ax, (double, double, double) av, (double, double, double) an)
        {
            Sphere(world, p => { var (x, y) = (Dot(p, ax), Dot(p, av) * se + Dot(p, an) * ce); return ((float)(at.x + x * r / R), (float)(at.y - y * r / R)); }, true);
        }
        // never inside a ball: from its edge
        var here = At2(t.Now);
        float dx = here.x - e.x, dy = here.y - e.y, l0 = MathF.Sqrt(dx * dx + dy * dy), least = re * 1.12f;
        if (l0 < least) here = l0 < 1 ? (e.x - least, e.y) : (e.x + dx * least / l0, e.y + dy * least / l0);
        Icon(me, here.x, here.y, h * (small ? .1f : h < 600 ? .062f : .036f));
        if (!small)
        {
            float ts = h > 600 ? 24 : 22;
            Text(e.x, e.y + re + ts * .5f, ts, "EARTH", Faint, 0); Text(m.x, m.y + rm + ts * .5f, ts, "MOON", Faint, 0);
        }
        Cropped = false;
        Area();
    }
    private static (double X, double Y, double Z) Times((double X, double Y, double Z) a, double k) => (a.X * k, a.Y * k, a.Z * k);
    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>A ball or, for one that is still on its way, the way there.</summary>
    private static GlobeCraft? One(RoomData d, char world, float x, float y, float w, float h, float left, bool small = false)
    {
        GlobeCraft? me = Step(d, world);
        if (world == 'M' && me is { Body: 'E', ToMoon: true }) Way(d, me, x, y, w, h, left, small);
        else Draw(d, me, x, y, w, h, left > 0 ? Side : 0, small);
        return me;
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
        Which(d);
        float x = big ? 48 : 18, cw = big ? 420 : 272, y;
        GlobeCraft? me = One(d, World, 0, 0, w, h, x + cw);
        bool taken = own() | Other(d, w, h, big);
        B = Of(World);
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
            if (Button(x + i % 2 * (bw + gap), y + i / 2 * (bh + gap), bw, bh, Say(c.Name), 0, c.Name == Pick, size)) { if (c.Body == 'M' || c.ToMoon) World = 'M'; else if (c.Body == 'E') World = 'E'; Pick = c.Name; Of(World).Turned = false; taken = true; }
        }
        if (more && Button(x + (room - 1) % 2 * (bw + gap), y + (room - 1) / 2 * (bh + gap), bw, bh, "MORE", 0, false, size)) { _row++; taken = true; }
        if (all.Count == 0) Text(x, y + 8, size, "NO VEHICLES", Faint);
        else if (me == null) Text(x, y + Math.Max(1, (Math.Min(all.Count, room) + 1) / 2) * (bh + gap) + (big ? 24 : 12), size, World == 'M' ? "NONE AT THE MOON" : "NONE NEAR THE EARTH", Faint);
        y += Math.Max(1, (Math.Min(all.Count, room) + 1) / 2) * (bh + gap) + (big ? 14 : 2);
        if (me != null)
        {
            float rh = big ? 66 : 48, ts = big ? 26 : 23;
            string at = me.Body != '-' ? me.Alt < 2e6 ? $"{Math.Floor(me.Alt / 1000):#,0} KM" : $"{me.Alt / 1000:#,0} KM" : "-";
            var t = new List<(string l, string v)> { (big ? "MISSION TIME" : "TIME", Mission(me.T)), ("SPEED", $"{Math.Floor(me.Speed * 3.6):#,0} KM/H"), ("ALTITUDE", at) };
            bool trip = World == 'M' && me is { Body: 'E', ToMoon: true } && d.Globe.Trip.Of == me.Name;
            if (trip)
            {
                double left = d.Globe.Trip.Arrive - d.Globe.Now;
                if (!big) t.RemoveAt(2);
                t.Add(("TO THE MOON", $"{d.Globe.Trip.Left:#,0} KM"));
                if (!double.IsNaN(left)) t.Add((big ? "ARRIVES IN" : "ARRIVES", Dur.Of(Math.Max(0, left), true)));
                if (!big && t.Count > 3) t.RemoveAt(0);
            }
            for (int i = 0; i < t.Count; i++)
            {
                Text(x, y + rh / 2 - ts * .56f, ts, t[i].l, Faint);
                Text(x + cw, y + rh / 2 - ts * .56f, ts, t[i].v, Soft, 1);
                y += rh;
                if (i + 1 < t.Count) Fill(x, y - 1, cw, big ? 1.5f : 1.5f, Hair);
            }
            if ((me.Body == '-' || big && !trip) && me.Where.Length > 0) { string at2 = me.Where.ToUpperInvariant(); float z = Pages.Into(at2, ts, cw); Text(x, y + 10, z, at2, Faint); }
        }
        // held, it turns; the way to the Moon stands still
        if (!(World == 'M' && me is { Body: 'E', ToMoon: true })) Drag(pane, h, !taken && Hit(x + cw + 10, big ? 90 : 60, w - x - cw - 10, h - (big ? 90 : 60)));
    }

    /// <summary>In the lower right corner the other of the two: a small picture of it when something of ours is there, else only the button. Pressed, they change places.</summary>
    private static bool Other(RoomData d, float w, float h, bool big)
    {
        char other = World == 'E' ? 'M' : 'E';
        string name = other == 'M' ? "MOON" : "EARTH";
        int n = d.Globe.All.Where(c => c.Has(other)).Select(c => c.Vehicle).Distinct().Count();
        bool picture = other == 'M' ? d.Globe.Lunar : n > 0;
        float bw = big ? 256 : 136, bh = big ? 48 : 40, ph = picture ? big ? 178 : 96 : 0, x = w - bw - (big ? 28 : 12), y = h - bh - ph - (big ? 28 : 12);
        if (picture)
        {
            One(d, other, x, y, bw, ph, 0, true);
            Frame(x, y, bw, ph, Hair, big ? 2 : 1.5f);
        }
        bool pressed = Button(x, y + ph, bw, bh, n > 0 && big ? $"{name}, {n}" : name, 0, false, big ? 25 : 23) || picture && Hit(x, y, bw, ph);
        if (pressed) { World = other; _drag = ""; }
        return pressed;
    }

    /// <summary>Only the ball, in the middle: one of the wall's small pictures.</summary>
    public static void Bare(RoomData d, float w, float h, char world = 'E') => One(d, world, 0, 0, w, h, 0);
}
