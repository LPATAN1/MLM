using System;
using System.Collections.Generic;
using System.Globalization;

namespace KittenPlasma;

/// <summary>The marks of a hot staging on a booster's dome as a line of text, for whoever keeps them with the booster (KittenJeb's saved game): the dome's apex, then one group per
/// jet: kind, exit x y z, direction x y z (the engine cluster's own frame), dose, seed.</summary>
public static class ScorchText
{
    public readonly record struct Jet(int Kind, double X, double Y, double Z, double Dx, double Dy, double Dz, double Dose, float Seed);

    public static string Write(double apex, IEnumerable<Jet> jets)
    {
        var c = CultureInfo.InvariantCulture;
        var s = new List<string> { double.IsNaN(apex) ? "-" : apex.ToString("0.###", c) };
        foreach (Jet j in jets)
            if (j.Dose > 0) s.Add(string.Create(c, $"{j.Kind},{j.X:0.###},{j.Y:0.###},{j.Z:0.###},{j.Dx:0.#####},{j.Dy:0.#####},{j.Dz:0.#####},{j.Dose:0.###},{j.Seed:0.#####}"));
        return string.Join(";", s);
    }

    /// <summary>Null: not such a line.</summary>
    public static (double Apex, List<Jet> Jets)? Read(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        string[] g = text.Split(';');
        double apex = double.NaN;
        if (g[0] != "-" && (!double.TryParse(g[0], NumberStyles.Float, CultureInfo.InvariantCulture, out apex) || !double.IsFinite(apex))) return null;
        var l = new List<Jet>();
        for (int i = 1; i < g.Length; i++)
        {
            string[] f = g[i].Split(',');
            var v = new double[9];
            if (f.Length != 9) return null;
            for (int k = 0; k < 9; k++) if (!double.TryParse(f[k], NumberStyles.Float, CultureInfo.InvariantCulture, out v[k]) || !double.IsFinite(v[k])) return null;
            double n = Math.Sqrt(v[4] * v[4] + v[5] * v[5] + v[6] * v[6]);
            if (n < 0.5) return null;
            l.Add(new Jet(v[0] == 1 ? 1 : 0, v[1], v[2], v[3], v[4] / n, v[5] / n, v[6] / n, Math.Clamp(v[7], 0, 1), (float)v[8]));
        }
        return l.Count > 0 ? (apex, l) : null;
    }
}
