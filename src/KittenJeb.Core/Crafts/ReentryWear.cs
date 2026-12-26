using System;

namespace KittenJeb.Core.Crafts;

using Math = System.Math;

/// <summary>
/// How worn by its re-entries a ship is, 0 (new) to 1: it grows with the heat it takes, each re-entry leaves less than the one before. From orbit a
/// ship takes some 43 MJ/m2 at the nose (S43, 12-25): 0.5 after the first, 0.75 after the second.
/// </summary>
public static class ReentryWear
{
    /// <summary>Heat flux where the air stops against the nose, W/m2 (Sutton-Graves, a nose of 9 m as KittenPlasma has it).</summary>
    public static double Flux(double density, double speed) => 1.7415e-4 * Math.Sqrt(Math.Max(density, 0) / 9.0) * speed * speed * speed;

    /// <summary>Under this it leaves no mark: a climb to orbit.</summary>
    public const double Least = 10e3;
    private const double Whole = 62e6;

    public static double After(double wear, double flux, double seconds)
    {
        if (!(flux > Least) || !double.IsFinite(flux) || !(seconds > 0)) return wear;
        return 1 - (1 - Math.Clamp(wear, 0, 1)) * Math.Exp(-flux * Math.Min(seconds, 60) / Whole);
    }

    /// <summary>For a ship from before this was counted: by its landings.</summary>
    public static double FromLandings(int landings) => 1 - Math.Pow(0.5, Math.Max(landings, 0));

    /// <summary>The ship's own marks, 0..127: S42 and S43 far apart, no two of 128 ships in a row the same.</summary>
    public static int Marks(string name)
    {
        int digits = 0, n = 0;
        foreach (char c in name) if (char.IsAsciiDigit(c) && digits < 7) { n = n * 10 + (c - '0'); digits++; }
        if (digits == 0) foreach (char c in name) n = (n * 31 + c) & 0xFFFFFF;
        return (n * 77 + 19) & 127;
    }

    /// <summary>What KittenIce draws from: wear 0..127, the marks above it. A ship just touched shows it.</summary>
    public static int Code(double wear, int marks) => Math.Clamp((int)Math.Round(wear * 127), wear > 0.004 ? 1 : 0, 127) | marks << 7;
}
