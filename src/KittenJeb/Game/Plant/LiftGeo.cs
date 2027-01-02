using System;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// The payload lift's measures (user 12-31: "un ascensor que se puede conectar a la grua, baja una rampa ... y una mini grua en el propio ascensor"), one place for the game, its bench and
/// the model (tools/v3cargo/lift/model.py reads this file). In the ship: o out of the hull through the doors, x up from the nose part's origin (V3CargoGeo). In the lift: f to the ship, l left, u up from its underside.
/// </summary>
internal static class LiftGeo
{
    /// <summary>Its front face when it is at the ship, half its length, its middle; the doors' leaves reach 6.54 m out while they swing.</summary>
    public const double Front = 6.75, HalfL = 5.30, Mid = 12.05, HalfW = 3.90;
    /// <summary>The rails' top (the floor), over its underside and in the ship; how high it is.</summary>
    public const double FloorU = 0.70, FloorX = -4.30, High = 11.60;
    /// <summary>The cargo nose part's origin over a ship's lower edge: the tank's origin (PlantOps.Edge) and the nose's over it in the saved V3 Cargo ship. LIFT=1 compares them.</summary>
    public const double NoseH = 37.580;
    /// <summary>The payload's way: its axis in the lift, m out of the ship's. The mast's face is so far behind the payload's axis.</summary>
    public const double Way = 11.00, Mast = 4.75, MastTop = 9.90;
    /// <summary>The gangway: its inner edge out and in; how far it sinks under the floor before it goes in.</summary>
    public const double GangIn = 4.65, GangGo = 2.14, GangLen = 2.08, GangSink = 0.30;
    /// <summary>The ramp over the sill down to the deck: its hinge, how long, how far down its end goes.</summary>
    public const double RampO = 4.62, RampX = -3.98, RampLen = 2.97, RampDown = 0.33, RampHalf = 0.75, RampRoom = 0.06, RampGo = 5.20, RampSink = 0.18;
    /// <summary>The two bumpers against the hull under the doors.</summary>
    public const double BumpY = 2.10, BumpX = -5.15, BumpO = 3.862, Hull = 4.3965;
    /// <summary>The sill and the lintel as they are on the part.</summary>
    public const double Sill = -4.115, Lintel = 5.70, RaiseMost = 0.18;
    /// <summary>The boom over a payload: its middle over the payload's top, the highest it may be; how short the boom and the arms are when they are in.</summary>
    public const double BoomOver = 0.80, BoomMost = 5.30, BoomIn = 0.50, ArmIn = 0.30, PadThick = 0.18;
}

/// <summary>Where the mini crane holds a payload, in the ship's frame when it stands on the adapter: lowest and highest point, two heights and what the pads touch there (o), the slings' four ends.</summary>
internal sealed class LiftHold
{
    public double Low = -3.7, Top = 1;
    /// <summary>For each arm: x, y, o of its pad.</summary>
    public (double x, double y, double o)[] Pads = Array.Empty<(double, double, double)>();
    /// <summary>x, y, o of the slings' ends.</summary>
    public (double x, double y, double o)[] Slings = Array.Empty<(double, double, double)>();

    /// <summary>How high it is carried over its place, 18 cm at most: a tall one as far from the lintel as from the adapter it comes off, one that hangs low over the sill too.</summary>
    public double Raise => Math.Clamp((LiftGeo.Lintel - Top - Math.Min(0, Low - LiftGeo.Sill)) / 2, 0, Sides);
    /// <summary>As high as its sides let it be: the bay and its way in get narrower to the nose. No higher than the room it then has beside it.</summary>
    public double Sides = LiftGeo.RaiseMost;
    public bool Boom => Slings.Length > 0 && Top + LiftGeo.BoomOver <= LiftGeo.BoomMost;
    public double BoomX => Top + LiftGeo.BoomOver;
    /// <summary>The ramp goes in under it.</summary>
    public bool Ramp => Low > LiftGeo.RampX + LiftGeo.RampRoom;

    private static double SidesOf(ReadOnlySpan<float> t, double lo, double hi)
    {
        // the farthest out in every 2 cm of height; the bay is convex, so the corners of the triangles tell it all
        const double Step = 0.02;
        int n = Math.Clamp((int)Math.Ceiling((hi - lo) / Step), 1, 2000);
        var wide = new double[n]; var far = new double[n];
        Array.Fill(wide, -1);
        for (int i = 0; i + 2 < t.Length; i += 3)
        {
            int k = Math.Clamp((int)((t[i] - lo) / (hi - lo + 1e-9) * n), 0, n - 1);
            wide[k] = Math.Max(wide[k], Math.Abs(t[i + 1])); far[k] = Math.Max(far[k], Math.Sqrt((double)t[i + 1] * t[i + 1] + (double)t[i + 2] * t[i + 2]));
        }
        double best = 0, room = 0;
        for (double up = 0; up <= LiftGeo.RaiseMost + 1e-9; up += 0.005)
        {
            double left = double.MaxValue;
            for (int k = 0; k < n; k++)
                if (wide[k] >= 0) { double x = Math.Min(hi, lo + (hi - lo) * (k + 1) / n) + up; left = Math.Min(left, Math.Min(Payload.PayloadRoom.Half(x) - wide[k], Payload.PayloadRoom.Radius(x) - far[k])); }
            if (Math.Min(up, left) > room + 1e-9) { room = Math.Min(up, left); best = up; }
        }
        return best;
    }

    /// <summary>Of a payload's triangles (x, y, o in turn): the pads where its back is flat enough for a pair, the slings at the highest points round its middle.</summary>
    public static LiftHold Of(ReadOnlySpan<float> t)
    {
        var h = new LiftHold();
        if (t.Length < 9) return h;
        double lo = double.MaxValue, hi = double.MinValue;
        for (int i = 0; i < t.Length; i += 3) { if (t[i] < lo) lo = t[i]; if (t[i] > hi) hi = t[i]; }
        h.Low = lo; h.Top = hi; h.Sides = SidesOf(t, lo, hi);
        // how far out its back is, on a raster of heights by three pairs of lanes
        const int N = 40;
        double[] lanes = { -0.45, 0.45, -0.25, 0.25, -0.12, 0.12 };
        var back = new double[N, 6];
        for (int i = 0; i < N; i++) for (int k = 0; k < 6; k++) back[i, k] = double.NaN;
        double X(int i) => lo + (hi - lo) * (i + 0.5) / N;
        var sling = new (double x, double y, double o)[4];
        for (int k = 0; k < 4; k++) sling[k].x = double.NegativeInfinity;
        for (int i = 0; i + 8 < t.Length; i += 9)
        {
            double ax = t[i], ay = t[i + 1], ao = t[i + 2], bx = t[i + 3], by = t[i + 4], bo = t[i + 5], cx = t[i + 6], cy = t[i + 7], co = t[i + 8];
            void Top_(double x, double y, double o)
            {
                double r = Math.Sqrt(y * y + o * o);
                if (r is < 0.12 or > 2.2) return;
                int q = (y > 0 ? 1 : 0) + (o > 0 ? 2 : 0);
                double score = x + 0.12 * Math.Min(r, 0.9), had = double.IsNegativeInfinity(sling[q].x) ? double.NegativeInfinity : sling[q].x + 0.12 * Math.Min(Math.Sqrt(sling[q].y * sling[q].y + sling[q].o * sling[q].o), 0.9);
                if (score > had) sling[q] = (x, y, o);
            }
            Top_(ax, ay, ao); Top_(bx, by, bo); Top_(cx, cy, co);
            double y0 = Math.Min(ay, Math.Min(by, cy)), y1 = Math.Max(ay, Math.Max(by, cy));
            if (y0 > 0.45 || y1 < -0.45) continue;
            double d = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (Math.Abs(d) < 1e-10) continue;
            double x0 = Math.Min(ax, Math.Min(bx, cx)), x1 = Math.Max(ax, Math.Max(bx, cx));
            int i0 = Math.Max(0, (int)Math.Ceiling((x0 - lo) / (hi - lo) * N - 0.5)), i1 = Math.Min(N - 1, (int)Math.Floor((x1 - lo) / (hi - lo) * N - 0.5));
            for (int n = i0; n <= i1; n++)
                for (int k = 0; k < 6; k++)
                {
                    double px = X(n) - ax, py = lanes[k] - ay, u = (px * (cy - ay) - (cx - ax) * py) / d, v = ((bx - ax) * py - px * (by - ay)) / d;
                    if (u < -1e-6 || v < -1e-6 || u + v > 1 + 1e-6) continue;
                    double o = ao + u * (bo - ao) + v * (co - ao);
                    if (!(back[n, k] >= o)) back[n, k] = o;
                }
        }
        // the pair of lanes and the two heights that hold it best: level backs, far apart
        double best = double.NegativeInfinity;
        double Level(int i, int k) => Math.Abs(back[i, k] - back[i, k + 1]);
        double Reach(int i) => X(i) > LiftGeo.FloorX + 0.75 && X(i) < LiftGeo.FloorX + LiftGeo.MastTop - 0.9 ? 0 : 99;
        for (int k = 0; k < 6; k += 2)
            for (int i = 0; i < N; i++)
            {
                if (double.IsNaN(back[i, k]) || double.IsNaN(back[i, k + 1])) continue;
                for (int j = i; j < N; j++)
                {
                    if (double.IsNaN(back[j, k]) || double.IsNaN(back[j, k + 1]) || X(j) - X(i) < 0.65 && j != i) continue;
                    double far = Math.Min(X(j) - X(i), 0.6 * (hi - lo)), s = far - 6 * (Level(i, k) + Level(j, k)) - 0.4 * k - Reach(i) - Reach(j) + 0.15 * (back[i, k] + back[j, k]) - 0.25 * Math.Abs(back[i, k] - back[j, k]);
                    if (s <= best) continue;
                    best = s;
                    var l = new System.Collections.Generic.List<(double, double, double)> { (X(i), lanes[k], back[i, k]), (X(i), lanes[k + 1], back[i, k + 1]) };
                    if (j != i) { l.Add((X(j), lanes[k], back[j, k])); l.Add((X(j), lanes[k + 1], back[j, k + 1])); }
                    h.Pads = l.ToArray();
                }
            }
        int got = 0;
        foreach (var q in sling) if (q.x > hi - 0.45 * (hi - lo) - 0.3) got++;
        if (got >= 3) h.Slings = Array.FindAll(sling, q => q.x > hi - 0.45 * (hi - lo) - 0.3);
        return h;
    }
}
