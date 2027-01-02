using System;
using System.Collections.Generic;

namespace KittenJeb.Game.Payload;

/// <summary>
/// The room of the Starship V3 Cargo's bay (V3CargoGeo, measured on the part itself) against the points of a payload, all in the nose part's frame: x up the ship, the doors' side -z.
/// Pure sums: no game.
/// </summary>
internal sealed class PayloadRoom
{
    public const double MaxKg = 110_000;
    /// <summary>Room left between a payload and the walls, the deck and the doors' edges: under it is told, though it fits.</summary>
    public const double Snug = 0.10;
    private const double Corner = 0.42;

    [Flags] public enum Fault { None = 0, Walls = 1, Deck = 2, Roof = 4, Wide = 8, Low = 16, High = 32 }

    /// <summary>How far past each limit, m (minus: room left).</summary>
    public double Wall = double.NegativeInfinity, Deck = double.NegativeInfinity, Roof = double.NegativeInfinity, Wide = double.NegativeInfinity, Low = double.NegativeInfinity, High = double.NegativeInfinity;
    public double X0 = double.PositiveInfinity, X1 = double.NegativeInfinity, Y0 = double.PositiveInfinity, Y1 = double.NegativeInfinity, Z0 = double.PositiveInfinity, Z1 = double.NegativeInfinity;
    public int Points;

    /// <summary>Its outline for the pictures: at N heights from the deck to the roof, from where to where it reaches across (Front: y, as seen through the doors; Side: z), NaN: nothing.</summary>
    public const int N = 52;
    public readonly double[,] Front = Blank(), Side = Blank();
    private double[,]? _f, _s;
    private static double[,] Blank() { var t = new double[N, 2]; for (int i = 0; i < N; i++) t[i, 0] = t[i, 1] = double.NaN; return t; }
    internal static double HeightOf(int i) => V3CargoGeo.Deck + (V3CargoGeo.Roof - V3CargoGeo.Deck) * (i + 0.5) / N;
    private static void Grow(double[,] t, int i, double lo, double hi) { if (!(t[i, 0] <= lo)) t[i, 0] = lo; if (!(t[i, 1] >= hi)) t[i, 1] = hi; }

    /// <summary>The points that come now are one part's: between two of its heights with points it is solid.</summary>
    public void Begin() { _f = Blank(); _s = Blank(); }
    public void End()
    {
        foreach (var (part, all) in new[] { (_f, Front), (_s, Side) })
        {
            if (part == null) continue;
            int last = -1;
            for (int i = 0; i < N; i++)
            {
                if (double.IsNaN(part[i, 0])) continue;
                for (int k = last + 1; last >= 0 && k < i; k++) { double f = (k - last) / (double)(i - last); Grow(all, k, part[last, 0] + (part[i, 0] - part[last, 0]) * f, part[last, 1] + (part[i, 1] - part[last, 1]) * f); }
                Grow(all, i, part[i, 0], part[i, 1]);
                last = i;
            }
        }
        _f = _s = null;
    }

    public double Height => Points == 0 ? 0 : X1 - X0;
    public double Width => Points == 0 ? 0 : Y1 - Y0;
    public double Depth => Points == 0 ? 0 : Z1 - Z0;

    private static double At(double x, int k)
    {
        var t = V3CargoGeo.Room;
        if (x <= t[0][0]) return t[0][k];
        for (int i = 1; i < t.Length; i++)
            if (x <= t[i][0]) return t[i - 1][k] + (t[i][k] - t[i - 1][k]) * (x - t[i - 1][0]) / (t[i][0] - t[i - 1][0]);
        return t[^1][k];
    }

    /// <summary>The bay's radius at a height.</summary>
    public static double Radius(double x) => At(x, 1);

    /// <summary>Half the width of the way out at a height: the door frame's, round at its corners.</summary>
    public static double Half(double x)
    {
        double h = At(x, 2), d = Math.Max(Corner - (x - V3CargoGeo.DoorLow), Corner - (V3CargoGeo.DoorTop - x));
        if (d <= 0) return h;
        d = Math.Min(d, Corner);
        return h - (Corner - Math.Sqrt(Corner * Corner - d * d));
    }

    /// <summary>A point of the payload, m; what it alone does wrong.</summary>
    public Fault Add(double x, double y, double z)
    {
        Points++;
        X0 = Math.Min(X0, x); X1 = Math.Max(X1, x); Y0 = Math.Min(Y0, y); Y1 = Math.Max(Y1, y); Z0 = Math.Min(Z0, z); Z1 = Math.Max(Z1, z);
        int at = (int)Math.Floor((x - V3CargoGeo.Deck) / (V3CargoGeo.Roof - V3CargoGeo.Deck) * N);
        at = Math.Clamp(at, 0, N - 1);
        Grow(_f ?? Front, at, y, y); Grow(_s ?? Side, at, z, z);
        double wall = Math.Sqrt(y * y + z * z) - Radius(x), deck = V3CargoGeo.Deck - x, roof = x - V3CargoGeo.Roof, wide = Math.Abs(y) - Half(x), low = V3CargoGeo.DoorLow - x, high = x - V3CargoGeo.DoorTop;
        Wall = Math.Max(Wall, wall); Deck = Math.Max(Deck, deck); Roof = Math.Max(Roof, roof); Wide = Math.Max(Wide, wide); Low = Math.Max(Low, low); High = Math.Max(High, high);
        return Of(wall, deck, roof, wide, low, high);
    }

    private const double Tol = 0.001;
    private static Fault Of(double wall, double deck, double roof, double wide, double low, double high) =>
        (wall > Tol ? Fault.Walls : 0) | (deck > Tol ? Fault.Deck : 0) | (roof > Tol ? Fault.Roof : 0) | (wide > Tol ? Fault.Wide : 0) | (low > Tol ? Fault.Low : 0) | (high > Tol ? Fault.High : 0);

    public Fault Faults => Points == 0 ? Fault.None : Of(Wall, Deck, Roof, Wide, Low, High);
    /// <summary>It is inside the bay with the doors shut.</summary>
    public bool Inside => (Faults & (Fault.Walls | Fault.Deck | Fault.Roof)) == 0;
    /// <summary>It goes straight out through the doors.</summary>
    public bool Leaves => (Faults & (Fault.Wide | Fault.Low | Fault.High)) == 0;
    public bool Fits => Faults == Fault.None;
    /// <summary>The least room it has left, m.</summary>
    public double Left => Points == 0 ? 0 : -Math.Max(Math.Max(Math.Max(Wall, Deck), Math.Max(Roof, Wide)), Math.Max(Low, High));

    /// <summary>What is wrong with its size, in words, the worst first.</summary>
    public List<string> Say()
    {
        var l = new List<(double by, string s)>();
        void On(double by, string s) { if (by > Tol) l.Add((by, s)); }
        string M(double m) => m < 0.995 ? $"{Math.Max(1, m * 100):0} cm" : $"{m:0.0} m";
        On(Wall, $"It goes {M(Wall)} into the bay's walls or doors."); On(Deck, $"It goes {M(Deck)} into the deck."); On(Roof, $"It goes {M(Roof)} into the roof.");
        On(Wide, $"It is {M(Wide)} too wide on one side to leave through the doors."); if (Deck <= Tol) On(Low, $"It hangs {M(Low)} under the doors' edge."); if (Roof <= Tol) On(High, $"It is {M(High)} too tall for the doors.");
        l.Sort((a, b) => b.by.CompareTo(a.by));
        return l.ConvertAll(x => x.s);
    }
}
