using System;
using System.Collections.Generic;

namespace KittenJeb.Core.Physics;

/// <summary>
/// Which engines of a Super Heavy burn when only a few do, and how hard each one: the healthiest, the centre ones first, standing so that together they push through
/// the middle. With one out, another takes its place and the others give a little less or more, so that the push stays in the middle (user 12-27).
/// </summary>
public static class EngineChoice
{
    /// <summary>One engine: its place across the hull (m), its ring (0 centre, 1 inner, 2 outer: those do not gimbal), how good it is (0 = out, 1 = new).</summary>
    public readonly record struct Engine(double Y, double Z, int Ring, double Health);

    /// <summary>The least a Raptor is trimmed to, of the common throttle.</summary>
    public const double LeastPower = 0.4;

    /// <summary>The best n of the engines that gimbal (their numbers in the list); fewer when there are not enough good ones.</summary>
    public static int[] Pick(IReadOnlyList<Engine> all, int n)
    {
        var can = new List<int>();
        for (int i = 0; i < all.Count; i++) if (all[i].Ring < 2 && all[i].Health > 0) can.Add(i);
        if (can.Count <= n) return can.ToArray();
        var now = new int[n];
        int[] best = Array.Empty<int>();
        double least = double.PositiveInfinity;
        void Try(int from, int at)
        {
            if (at == n)
            {
                double c = Cost(all, now);
                if (c < least - 1e-9) { least = c; best = (int[])now.Clone(); }
                return;
            }
            for (int i = from; i <= can.Count - (n - at); i++) { now[at] = can[i]; Try(i + 1, at + 1); }
        }
        Try(0, 0);
        return best;
    }

    private static double Cost(IReadOnlyList<Engine> all, int[] set)
    {
        double[] p = Powers(all, set);
        var (y, z) = Middle(all, set, p);
        double c = 4 * System.Math.Sqrt(y * y + z * z);
        for (int i = 0; i < set.Length; i++) c += 0.3 * all[set[i]].Ring + (1 - all[set[i]].Health) + (1 - p[i]);
        return c;
    }

    /// <summary>How hard each of them burns (the strongest 1), the nearest to all the same that pushes through the middle.</summary>
    public static double[] Powers(IReadOnlyList<Engine> all, int[] set)
    {
        var w = new double[set.Length];
        System.Array.Fill(w, 1);
        var (ey, ez) = Middle(all, set, w);
        if (ey * ey + ez * ez < 0.2 * 0.2) return w;                   // near enough to the middle as they are (half a degree of gimbal; the centre 3 stand 0.13 m off)
        double yy = 0, yz = 0, zz = 0, sy = 0, sz = 0;
        foreach (int i in set) { var e = all[i]; yy += e.Y * e.Y; yz += e.Y * e.Z; zz += e.Z * e.Z; sy += e.Y; sz += e.Z; }
        double det = yy * zz - yz * yz, ly = 0, lz = 0;
        if (System.Math.Abs(det) > 1e-6) { ly = (sy * zz - sz * yz) / det; lz = (sz * yy - sy * yz) / det; }
        double top = 1e-9;
        for (int k = 0; k < set.Length; k++) { w[k] = 1 - all[set[k]].Y * ly - all[set[k]].Z * lz; top = System.Math.Max(top, w[k]); }
        for (int k = 0; k < set.Length; k++) w[k] = System.Math.Clamp(w[k] / top, LeastPower, 1);          // what is left over is the gimbals' work
        return w;
    }

    /// <summary>Where the push of these engines acts, across the hull (m): 0, 0 = through the middle.</summary>
    public static (double Y, double Z) Middle(IReadOnlyList<Engine> all, int[] set, double[] power)
    {
        double y = 0, z = 0, s = 0;
        for (int k = 0; k < set.Length; k++) { y += power[k] * all[set[k]].Y; z += power[k] * all[set[k]].Z; s += power[k]; }
        return s > 0 ? (y / s, z / s) : (0, 0);
    }
}
