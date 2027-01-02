using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game.BigSats;

/// <summary>What each big satellite can see and how: pure sums, no game. All places in one frame (ECL), metres.</summary>
internal static class Scope
{
    internal enum Read { Map, Air, Heat, Radar }
    internal static readonly string[] ReadNames = { "map", "air", "heat", "radar map" };
    /// <summary>One instrument: what it reads, how well (1: roughly, 2: all there is), how many hours of clear sight it takes.</summary>
    internal sealed record Tool(Read What, int Grade, double Hours);
    /// <summary>Down: it looks at the ground of the world it goes round, else at other worlds. Closest: the least height of its picture, m (user 01-01-2027: "incluso si tengo un pequeno asentamiento, poder apuntar hacia alli y verlo con total detalle").</summary>
    internal sealed record Glass(bool Down, double Closest, Tool[] Tools);

    private static readonly Glass?[] Glasses =
    {
        new(false, 40, new Tool[] { new(Read.Map, 2, 5), new(Read.Air, 1, 4) }),
        new(false, 60, new Tool[] { new(Read.Heat, 2, 5), new(Read.Map, 1, 4) }),
        new(false, 60, new Tool[] { new(Read.Air, 2, 5) }),
        null,
        new(true, 120, new Tool[] { new(Read.Radar, 2, 8) }),
        new(true, 40, Array.Empty<Tool>()),
        null,
    };
    public static Glass? Of(int kind) => kind >= 0 && kind < Glasses.Length ? Glasses[kind] : null;

    // ------------------------------------------------------------------ what is in the way
    /// <summary>A ball stands between the eye and the place.</summary>
    public static bool Behind(double3 eye, double3 at, double3 ball, double r)
    {
        double3 d = at - eye, m = ball - eye; double far = d.Length();
        if (far < 1) return false;
        d /= far;
        double along = double3.Dot(m, d);
        return along > 0 && along < far && (m - d * along).Length() < r;
    }
    /// <summary>Degrees between the target and the Sun, as the eye sees them.</summary>
    public static double SunOff(double3 eye, double3 at, double3 sun) => Angle(at - eye, sun - eye);
    public static double Angle(double3 a, double3 b) => Math.Atan2(double3.Cross(a, b).Length(), double3.Dot(a, b)) * 180 / Math.PI;
    /// <summary>Nearer to the Sun than this the glass stays shut, degrees.</summary>
    public const double SunGuard = 15;
    /// <summary>The share of a world's face that is lit, seen from the eye.</summary>
    public static double Lit(double3 eye, double3 at, double3 sun) => (1 + Math.Cos(Angle(eye - at, sun - at) * Math.PI / 180)) / 2;

    /// <summary>Of the last dt seconds, the share with a clear sight: the satellite goes round "ball" (its place now, its speed), the target stands still meanwhile.</summary>
    public static double ClearShare(double3 pos, double3 vel, double3 at, double3 ball, double r, double dt)
    {
        double3 arm = pos - ball, n = double3.Cross(arm, vel); double a = arm.Length(), h = n.Length();
        if (h < 1 || a < 1) return Behind(pos, at, ball, r) ? 0 : 1;
        n /= h;
        double w = h / (a * a); int steps = Math.Clamp((int)Math.Ceiling(w * dt / .1), 1, 64), clear = 0;
        if (w * dt > 40) dt = 40 / w;          // many rounds: as in the last ones
        for (int i = 0; i < steps; i++) if (!Behind(ball + Turn(arm, n, -w * dt * (i + .5) / steps), at, ball, r)) clear++;
        return (double)clear / steps;
    }
    /// <summary>Seconds until the ball comes in between, or is out of the way again, whichever is not so now; infinite: not in this round.</summary>
    public static double Change(double3 pos, double3 vel, double3 at, double3 ball, double r)
    {
        double3 arm = pos - ball, n = double3.Cross(arm, vel); double a = arm.Length(), h = n.Length();
        if (h < 1 || a < 1) return double.PositiveInfinity;
        n /= h; double w = h / (a * a); const int Steps = 240; bool now = Behind(pos, at, ball, r);
        bool Same(double by) => Behind(ball + Turn(arm, n, by), at, ball, r) == now;
        for (int i = 1; i <= Steps; i++)
        {
            double hi = 2 * Math.PI * i / Steps, lo = 2 * Math.PI * (i - 1) / Steps;
            if (Same(hi)) continue;
            for (int k = 0; k < 16; k++) { double m = (lo + hi) / 2; if (Same(m)) lo = m; else hi = m; }
            return hi / w;
        }
        return double.PositiveInfinity;
    }
    /// <summary>Seconds until a world stands SunGuard degrees clear of the Sun again, off(s) being the angle so much later; infinite: not in three years.</summary>
    public static double SunClear(Func<double, double> off)
    {
        const double Day = 86400;
        for (int d = 1; d <= 1100; d++)
        {
            if (off(d * Day) < SunGuard) continue;
            double lo = (d - 1) * Day, hi = d * Day;
            for (int k = 0; k < 8; k++) { double m = (lo + hi) / 2; if (off(m) < SunGuard) lo = m; else hi = m; }
            return hi;
        }
        return double.PositiveInfinity;
    }
    /// <summary>Of the last dt seconds, those it was already looking at its world. turn: seconds of turning left, NaN until it is known how far it has to go. Over x10 KSA turns nobody: a reading
    /// started during the turn stood still for ever, however long time ran (user 01-01-2027: "lo de read its air no funciona"). So the turn is a time, and it passes at any speed.</summary>
    public static double Looking(ref double turn, double err, double rate, double dt)
    {
        if (!(err > 2)) { if (double.IsFinite(err)) turn = 0; return dt; }
        if (double.IsNaN(turn)) turn = err / rate + 5;
        double left = turn; turn = Math.Max(0, turn - dt);
        return Math.Max(0, dt - left);
    }
    /// <summary>How fast time may run with so many seconds of a reading to go.</summary>
    public static double ReadSpeed(double left) => left > 600 ? 1200 : 120;
    /// <summary>How fast time may run with so many seconds to go: it arrives in well under a minute and never past it.</summary>
    public static double SkipSpeed(double left) => left > 300 ? 100 : left > 30 ? 10 : 1;

    /// <summary>A vector turned about an axis (unit) by an angle, radians.</summary>
    public static double3 Turn(double3 v, double3 axis, double by) => v * Math.Cos(by) + double3.Cross(axis, v) * Math.Sin(by) + axis * (double3.Dot(axis, v) * (1 - Math.Cos(by)));

    // ------------------------------------------------------------------ the picture
    /// <summary>Half the angle the pictures are taken with. A real telescope of a planet has a ten-thousandth of that; KSA gives a world its ground and its textures by how near the camera is, so ours stands on
    /// the line of sight at the distance where the same part of the world fills a small angle: the same picture, with all its detail.</summary>
    public const double Half = 4, HalfDown = 12;
    /// <summary>Another world: "tall" metres of it from the top of the picture to its foot, the middle moved by x, y (shares of its radius) from the middle of the disc.</summary>
    public static (double3 pos, double3 fwd, double3 up, double fov) Lens(double3 eye, double3 centre, double r, double tall, double x, double y, double3 north)
    {
        double3 f = (centre - eye).Normalized(), right = double3.Cross(f, north);
        right = right.Length() < 1e-3 ? double3.Cross(f, Math.Abs(f.X) < .9 ? double3.UnitX : double3.UnitY).Normalized() : right.Normalized();
        double3 up = double3.Cross(right, f); double off = Math.Sqrt(x * x + y * y);
        if (off > .98) { x *= .98 / off; y *= .98 / off; off = .98; }
        double3 at = centre + (right * x + up * y) * r - f * (r * Math.Sqrt(1 - off * off));
        double back = Back(tall, Half, (at - eye).Length());
        return (at - f * back, f, up, 2 * Math.Atan(tall / 2 / back) * 180 / Math.PI);
    }
    /// <summary>The picture's right and up, and the way it looks, of a world taken whole.</summary>
    private static (double3 right, double3 up, double3 f) Axes(double3 eye, double3 centre, double3 north)
    {
        double3 f = (centre - eye).Normalized(), right = double3.Cross(f, north);
        right = right.Length() < 1e-3 ? double3.Cross(f, Math.Abs(f.X) < .9 ? double3.UnitX : double3.UnitY).Normalized() : right.Normalized();
        return (right, double3.Cross(right, f), f);
    }
    /// <summary>The way from a world's middle to what is seen at x, y of its disc.</summary>
    public static double3 OnDisc(double3 eye, double3 centre, double3 north, double x, double y)
    {
        var (right, up, f) = Axes(eye, centre, north); double off = Math.Sqrt(x * x + y * y);
        if (off > .98) { x *= .98 / off; y *= .98 / off; off = .98; }
        return right * x + up * y - f * Math.Sqrt(1 - off * off);
    }
    /// <summary>And back: where on the disc a place is.</summary>
    public static (double x, double y) DiscOf(double3 eye, double3 centre, double3 north, double3 dir) { var (right, up, _) = Axes(eye, centre, north); return (double3.Dot(dir, right), double3.Dot(dir, up)); }

    /// <summary>A picture less tall than this is of a place on the ground, not of a world.</summary>
    public static double PlaceTall(double r) => Math.Min(r * .12, 200e3);
    /// <summary>The lowest a place may stand for the eye and still be pictured, degrees: the Moon rocks by 7 deg, and a base at its pole would be lost half of every month.</summary>
    public const double Lowest = -8;
    /// <summary>How far in, from a picture "top" tall (0) to one of 3 km or less (1).</summary>
    private static double In(double tall, double top) => top <= 3000 ? 1 : Math.Clamp(Math.Log(top / Math.Max(1, tall)) / Math.Log(top / 3000), 0, 1);
    /// <summary>A place on another world. From so far it may be seen almost from the side, behind every hill: the nearer the picture, the more from above it is taken, 38 deg at least, and the more its own
    /// "up" is the picture's. more: degrees higher still (a hill stands in the way).</summary>
    public static (double3 pos, double3 fwd, double3 up, double fov) Spot(double3 eye, double3 ground, double3 centre, double tall, double top, double3 north, double more = 0)
    {
        double3 v = (ground - centre).Normalized(), d = eye - ground; double far = d.Length(); d /= far;
        double high = 90 - Angle(v, d), near = In(tall, top), want = Math.Min(89, Math.Max(high, 2 + 36 * near) + more);
        double3 side = double3.Cross(d, v); side = side.Length() < 1e-6 ? double3.Cross(Math.Abs(v.Z) < .9 ? double3.UnitZ : double3.UnitX, v).Normalized() : side.Normalized();
        if (want > high) d = Turn(d, side, (want - high) * Math.PI / 180);
        double back = Back(tall, Half, far); double3 f = -d;
        double3 right = double3.Cross(f, north); right = right.Length() < 1e-3 ? double3.Cross(f, Math.Abs(f.X) < .9 ? double3.UnitX : double3.UnitY).Normalized() : right.Normalized();
        double3 up = double3.Cross(right, f), own = v - f * double3.Dot(v, f);
        if (own.Length() > 1e-3) { own = own.Normalized(); double by = Math.Atan2(double3.Dot(double3.Cross(up, own), f), double3.Dot(up, own)); if (by < -2.3) by += 2 * Math.PI; up = Turn(up, f, by * near * Math.Clamp((85 - want) / 20, 0, 1)); }
        return (ground + d * back, f, up, 2 * Math.Atan(tall / 2 / back) * 180 / Math.PI);
    }
    /// <summary>A wide picture is taken from the satellite itself, and there the camera stood in its middle: its inside and its panels were all there was to see (user 01-01-2027: "se ven por dentro o les tapa algun panel").
    /// This much in front of it, m: more than any of them reaches when open, and more than it goes in a frame or two (130 m each at 60 a second).</summary>
    public const double Front = 2000;
    private static double Back(double tall, double half, double far) => Math.Min(tall / 2 / Math.Tan(half * Math.PI / 180), Math.Max(far * .5, far - Front));
    /// <summary>A place on the ground below: on the line from it to the satellite, never as far as the satellite.</summary>
    public static (double3 pos, double3 fwd, double3 up, double fov) Down(double3 eye, double3 ground, double tall, double3 along)
    {
        double3 d = eye - ground; double far = d.Length(); d /= far;
        double back = Back(tall, HalfDown, far);
        double3 f = -d, right = double3.Cross(f, along); right = right.Length() < 1e-6 ? double3.Cross(f, double3.UnitX).Normalized() : right.Normalized();
        return (ground + d * back, f, double3.Cross(right, f), 2 * Math.Atan(tall / 2 / back) * 180 / Math.PI);
    }
    /// <summary>How high the satellite stands over a place's horizon, degrees.</summary>
    public static double Height(double3 eye, double3 ground, double3 centre) => 90 - Angle(ground - centre, eye - ground);

    // ------------------------------------------------------------------ how it turns
    /// <summary>The turn of its wheels, rad/s: its eye "look" to "want", then its side to "wantSide" (its wings to the Sun); never over "most".</summary>
    public static double3 Wheels(double3 look, double3 side, double3 want, double3 wantSide, double most)
    {
        double3 ax = double3.Cross(look, want); double s = ax.Length(), ang = Math.Atan2(s, double3.Dot(look, want));
        ax = s > 1e-9 ? ax / s : ang > 1 ? side : double3.Zero;          // right behind it: over its side
        double3 w = ax * Math.Min(ang * .4, most);
        double3 ws = wantSide - look * double3.Dot(wantSide, look);
        if (ws.Length() > 1e-3) w += look * Math.Clamp(Math.Atan2(double3.Dot(double3.Cross(side, ws), look), double3.Dot(side, ws)) * .4, -most, most);
        return w;
    }

    // ------------------------------------------------------------------ what is learnt
    /// <summary>What a world's reading is worth, in the points the research lives on: a laboratory makes 1000 of them a day.</summary>
    public static double Worth(string body, Read what, int grade)
    {
        double k = body switch { "Mars" => 3000, "Luna" => 2200, "Titan" or "Europa" => 2600, "Venus" or "Mercury" => 2200, "Earth" => 1500, "Io" or "Ganymede" or "Callisto" or "Triton" or "Enceladus" or "Pluto" => 2000, "Jupiter" or "Saturn" or "Uranus" or "Neptune" => 1800, _ => 900 };
        return Math.Round(k * (what is Read.Air ? 1.2 : 1) * (grade >= 2 ? 1 : .5));
    }
    /// <summary>A world with no air shows it at once: said so.</summary>
    public static string Pressure(double pa) => pa <= 0 ? "none" : pa >= 1e5 * .995 ? FormattableString.Invariant($"{pa / 1e5:0.##} bar") : pa >= 100 ? FormattableString.Invariant($"{pa / 100:0.#} mbar") : FormattableString.Invariant($"{pa:0.###} Pa");
    /// <summary>To so many figures: what the rougher instrument can tell.</summary>
    public static double Rough(double x, int figures) { if (x == 0 || !double.IsFinite(x)) return x; double k = Math.Pow(10, figures - 1 - Math.Floor(Math.Log10(Math.Abs(x)))); return Math.Round(x * k) / k; }
    /// <summary>A rock's temperature under the noon Sun and through the whole day, K, so many astronomical units from it.</summary>
    public static (double noon, double mean) Bare(double au) => (390 / Math.Sqrt(au), 276 / Math.Sqrt(au));
    /// <summary>Of the gases, those the instrument can tell from its noise, the most first.</summary>
    public static List<(string gas, double share)> Gases(IEnumerable<(string gas, double share)> all, int grade) => all.Where(g => g.share >= (grade >= 2 ? 1e-6 : .01)).OrderByDescending(g => g.share).ToList();
}
