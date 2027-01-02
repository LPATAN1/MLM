using System;
using System.Collections.Generic;
using Brutal.Numerics;

namespace KittenJeb.Game.Rideshare;

/// <summary>
/// The column's one number: the time of its animation. From it comes how far it has turned, which satellites have left, what it still weighs, when the ship taps its thrusters. The same sums as
/// tools/rideshare/geo.py, which wrote the animation; the bench (RIDE=1) compares the two.
/// </summary>
internal static class RideClock
{
    public static RideGeo.Column Col(int kind) => RideGeo.Columns[RideGeo.Kinds[kind].col];
    public static int Count(int kind) => RideGeo.Faces * Col(kind).Levels;
    public static int SatOf(int kind, int face, int level) { int[] s = RideGeo.Kinds[kind].sats; return s[(level + face) % s.Length]; }
    public static double Dwell(int kind) => RideGeo.Lead + Col(kind).Step * Col(kind).Levels + RideGeo.Tail;
    public static double RowAt(int kind, int row) => row * (Dwell(kind) + RideGeo.Taps + RideGeo.Turn);
    public static double End(int kind) => RowAt(kind, RideGeo.Faces - 1) + Dwell(kind);
    /// <summary>The n-th to go: its face, its level (a row from the top down) and its second.</summary>
    public static (int face, int level, double at) Nth(int kind, int n)
    {
        var c = Col(kind); int row = n / c.Levels, i = n % c.Levels;
        return (row, c.Levels - 1 - i, RowAt(kind, row) + RideGeo.Lead + c.Step * i);
    }
    /// <summary>How many have left at that second.</summary>
    public static int Out(int kind, double t) { int n = 0, all = Count(kind); while (n < all && Nth(kind, n).at + RideGeo.Gone * 0.5 <= t) n++; return n; }

    public static double Soft(double x) { x = Math.Clamp(x, 0, 1); return x * x * x * (x * (6 * x - 15) + 10); }
    /// <summary>The column's turn about the ship's axis, degrees.</summary>
    public static double Angle(int kind, double t)
    {
        for (int r = 0; r < RideGeo.Faces - 1; r++)
        {
            double s = RowAt(kind, r) + Dwell(kind) + RideGeo.Taps;
            if (t < s + RideGeo.Turn) return -60.0 * (r + Soft((t - s) / RideGeo.Turn));
        }
        return -60.0 * (RideGeo.Faces - 1);
    }

    /// <summary>What the column and the satellites on it weigh: each one's kilos go in a second and a half, so that the ship's balance never jumps.</summary>
    public static double Kg(int kind, double t)
    {
        double kg = Col(kind).Kg;
        for (int n = 0, all = Count(kind); n < all; n++) { var (f, l, at) = Nth(kind, n); kg += RideGeo.Sats[SatOf(kind, f, l)].Kg * (1 - Math.Clamp((t - at) / 1.5, 0, 1)); }
        return kg;
    }
    public static double LoadKg(int kind) => Kg(kind, -1) - Col(kind).Kg;

    /// <summary>The ship backs off: two taps after each row, before the column turns.</summary>
    public const double TapS = 0.45;
    public static bool Tap(int kind, double t)
    {
        for (int r = 0; r < RideGeo.Faces; r++) if (TapAfter(t - RowAt(kind, r) - Dwell(kind))) return true;
        return false;
    }
    /// <summary>The two taps, by the seconds since the row was out. The last row's come when the animation is over: by the clock of the order.</summary>
    public static bool TapAfter(double s) => s >= 0.4 && s < 0.4 + TapS || s >= 2.0 && s < 2.0 + TapS;

    /// <summary>What it is doing at that second, for the screens.</summary>
    public static string Say(int kind, double t)
    {
        int all = Count(kind), o = Out(kind, t);
        for (int r = 0; r < RideGeo.Faces; r++)
        {
            double s = t - RowAt(kind, r);
            if (s < Dwell(kind)) return $"row {r + 1} of {RideGeo.Faces} goes out: {o} of {all}";
            if (r < RideGeo.Faces - 1 && s < Dwell(kind) + RideGeo.Taps) return $"thrusters: the ship backs off, {o} of {all} out";
            if (r < RideGeo.Faces - 1 && s < Dwell(kind) + RideGeo.Taps + RideGeo.Turn) return $"the column turns to row {r + 2}, {o} of {all} out";
        }
        return $"{o} of {all} out";
    }

    /// <summary>Panel i of a wing (side +1 or -1) in its satellite's frame, u: 0 folded, 1 open. Rows: where the panel's x, y, z and its hinge go (tools/rideshare/model.py: pose).</summary>
    public static double4x4 Panel(RideGeo.Sat s, int side, int i, double u)
    {
        double w = s.W, d = s.D, f = 0;
        for (int j = 0; j <= i; j++)
        {
            f = j % 2 == 0 ? Math.PI / 2 * u : Math.PI - Math.PI / 2 * u;
            if (j == i) break;
            w += s.L * Math.Sin(f); d += s.L * Math.Cos(f);
        }
        w += (RideGeo.Gap * i + RideGeo.Thick / 2 + 0.006) * (1 - u);
        double sn = Math.Sin(f), cs = Math.Cos(f), k = side > 0 ? 1 : -1;
        return new double4x4(k, 0, 0, 0, 0, k * sn, -cs, 0, 0, k * cs, sn, 0, 0, k * w, -d, 1);
    }

    /// <summary>A satellite's place on the column that has turned so far, in the column's own frame.</summary>
    public static (doubleQuat q, double3 p) Slot(int kind, int face, int level, double turned)
    {
        var c = Col(kind); double a = (60.0 * face + turned) * Math.PI / 180;
        return (doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), a), new double3(c.X0 + c.Pitch * level, c.A * Math.Sin(a), -c.A * Math.Cos(a)));
    }
}

/// <summary>
/// A satellite on its own way, for ever, from its state when it was let go: it coasts as the ship did, then its ion engine raises it to its orbit (each waits its turn, so they end evenly spread round
/// the ring), then it stays there. All of it a sum of the time: nothing is flown, any warp is the same, and a saved game keeps twelve numbers for each.
/// </summary>
internal sealed class RidePath
{
    public readonly double Mu, T0, T1, T2, A1, A2, E1;
    private readonly double3 _p, _q; private readonly double _m0, _n1, _n2, _k, _m1, _m2;
    public readonly double3 H;

    /// <summary>How long the raise takes: a real ion engine needs weeks, this one a day and a bit.</summary>
    public const double RaiseS = 1.2 * 86400, FirstS = 150;

    public RidePath(double mu, double t0, double3 r, double3 v, double sma, int nth, int all)
    {
        Mu = mu; T0 = t0; A2 = sma;
        double3 h = double3.Cross(r, v); H = double3.Normalize(h);
        double rl = r.Length();
        A1 = 1 / (2 / rl - v.LengthSquared() / mu);
        double3 ev = double3.Cross(v, h) / mu - r / rl;
        E1 = ev.Length();
        _p = E1 > 1e-9 ? ev / E1 : r / rl;
        if (E1 <= 1e-9) E1 = 0;
        _q = double3.Cross(H, _p);
        double nu = Math.Atan2(double3.Dot(r, _q), double3.Dot(r, _p)), ea = 2 * Math.Atan2(Math.Sqrt(1 - E1) * Math.Sin(nu / 2), Math.Sqrt(1 + E1) * Math.Cos(nu / 2));
        _m0 = ea - E1 * Math.Sin(ea);
        _n1 = Math.Sqrt(mu / (A1 * A1 * A1)); _n2 = Math.Sqrt(mu / (A2 * A2 * A2));
        // the lower orbit gains one whole turn on the higher one in this time: shared out among them
        double lap = Math.Abs(_n1 - _n2) > 1e-12 ? 2 * Math.PI / Math.Abs(_n1 - _n2) : 0;
        T1 = t0 + FirstS + Math.Min(lap, 6 * 86400) * nth / Math.Max(1, all);
        T2 = T1 + RaiseS;
        _k = (A2 - A1) / RaiseS;
        _m1 = _m0 + _n1 * (T1 - T0);
        _m2 = Raised(RaiseS);
    }
    private double Raised(double s) => Math.Abs(_k) < 1e-9 ? _m1 + _n1 * s : _m1 + 2 * Math.Sqrt(Mu) / _k * (1 / Math.Sqrt(A1) - 1 / Math.Sqrt(A1 + _k * s));

    public bool Firing(double t) => t >= T1 && t < T2 || t >= T0 + 62 && t < T0 + 92;          // soon after it is let go it tries its engine
    public bool Home(double t) => t >= T2;
    public double Sma(double t) => t <= T1 ? A1 : t >= T2 ? A2 : A1 + _k * (t - T1);

    public void State(double t, out double3 pos, out double3 vel)
    {
        double a, e, m;
        if (t <= T1) { a = A1; e = E1; m = _m0 + _n1 * (t - T0); }
        else if (t < T2) { double s = t - T1, x = s / RaiseS; a = A1 + _k * s; e = E1 * (1 - x) * (1 - x); m = Raised(s); }
        else { a = A2; e = 0; m = _m2 + _n2 * (t - T2); }
        m = Math.IEEERemainder(m, 2 * Math.PI);
        double ea = m;
        if (e > 0) for (int i = 0; i < 12; i++) { double d = (ea - e * Math.Sin(ea) - m) / (1 - e * Math.Cos(ea)); ea -= d; if (Math.Abs(d) < 1e-14) break; }
        double c = Math.Cos(ea), sn = Math.Sin(ea), b = Math.Sqrt(1 - e * e), n = Math.Sqrt(Mu / (a * a * a));
        pos = _p * (a * (c - e)) + _q * (a * b * sn);
        double ed = n / (1 - e * c);
        vel = _p * (-a * sn * ed) + _q * (a * b * c * ed);
    }

    /// <summary>Its axes in the inertial frame (rows: up its column, across, back from its face): as it left, then flying nose first with its engine behind, then looking at the Earth.</summary>
    public doubleQuat Attitude(double t, doubleQuat left, double3 pos)
    {
        double3 r = double3.Normalize(pos), v = double3.Cross(H, r);
        doubleQuat fly = From(r, H, -v), look = From(v, H, r);
        double s = t - T0;
        if (s < 80) return Turn(left, fly, RideClock.Soft((s - 35) / 40));
        return t < T2 ? fly : t < T2 + 240 ? Turn(fly, look, RideClock.Soft((t - T2) / 240)) : look;
    }
    private static doubleQuat From(double3 x, double3 y, double3 z) => doubleQuat.CreateFromRotationMatrix(new double4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
    /// <summary>From one attitude to another by the short way.</summary>
    internal static doubleQuat Turn(doubleQuat a, doubleQuat b, double x)
    {
        if (x <= 0) return a; if (x >= 1) return b;
        double d = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W, k = d < 0 ? -1 : 1; d = Math.Min(1, Math.Abs(d));
        double o = Math.Acos(d), s = Math.Sin(o), p = s < 1e-6 ? 1 - x : Math.Sin((1 - x) * o) / s, q = (s < 1e-6 ? x : Math.Sin(x * o) / s) * k;
        double4 r = new(a.X * p + b.X * q, a.Y * p + b.Y * q, a.Z * p + b.Z * q, a.W * p + b.W * q); double n = Math.Sqrt(r.X * r.X + r.Y * r.Y + r.Z * r.Z + r.W * r.W);
        return new doubleQuat(r.X / n, r.Y / n, r.Z / n, r.W / n);
    }
    /// <summary>How far its wings are open.</summary>
    public static double Wings(double sinceLeft, int nth) => RideClock.Soft((sinceLeft - 22 - 2 * (nth % 5)) / 24);
}
