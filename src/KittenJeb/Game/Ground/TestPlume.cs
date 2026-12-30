using System;
using System.Collections.Generic;

namespace KittenJeb.Game.GroundCrew;

/// <summary>
/// What is seen of the tests at Massey's, in its own metres (east, north, up from its origin): where vapour, fire and water come from and how strongly. KittenPlasma's
/// simulated steam does the rest (PadFx). No KSA in here: the bench counts the puffs and draws them.
/// </summary>
internal static class TestPlume
{
    /// <summary>One source of vapour: place, direction, speed (m/s), first radius (m), puffs a second, burning 0..1, life (s), scatter (m), height over the ground there (m), density,
    /// lift (m/s2, below 0 it sinks), spread (rad, over 1.5: all round).</summary>
    public readonly record struct Src(double X, double Y, double Z, double Dx, double Dy, double Dz, double Speed, double R, double Rate, double Heat, double Life, double Scatter, double Height, double Density, double Lift, double Spread);
    public readonly record struct Jet(double X, double Y, double Z, double Dx, double Dy, double Dz, double Speed, double Drop, double Half, double Ax, double Ay, double Az, int Kind);
    public readonly record struct Lamp(double X, double Y, double Z, double Strength);

    // the trench (tools/masseys/plan.py): 16 m wide under the stand, roofed to y = -103.4, up the ramp to the ground at -133.2, 8.6 m deep
    public const double MidX = -69.2, MouthY = -103.4, EndY = -133.2, Deep = 8.6, StandX = -69.0, StandY = -81.5;
    /// <summary>The way up the ramp.</summary>
    public static readonly double RampY = -Math.Cos(Math.Atan2(Deep, MouthY - EndY)), RampZ = Math.Sin(Math.Atan2(Deep, MouthY - EndY));
    private static double Floor(double y) => -Deep * Math.Clamp((y - EndY) / (MouthY - EndY), 0, 1);

    /// <summary>The fire of a static fire: k its strength now, size by its thrust (one engine 0.45, six 1), age since it was lit, wet 0..1 the soaked trench afterwards.</summary>
    public static void Fire(List<Src> to, List<Lamp> lamps, double k, double size, double age, double wet)
    {
        if (k > 0.02)
        {
            double q = k * (0.35 + 0.65 * size), v = 0.55 + 0.45 * k, first = age < 3 ? 1.5 : 1;
            // out of the covered trench and up the ramp: the burning river, and what it drags along
            foreach (int s in new[] { -1, 1 })
                to.Add(new(MidX + s * 3.4, MouthY - 3, Floor(MouthY - 3) + 3.4, 0, RampY, RampZ, 125 * v * (0.6 + 0.4 * size), 3.0 * (0.6 + 0.4 * size), 24 * q, 1, 2.0, 1.3, 3.4, 1, 0.8, 0.07));
            to.Add(new(MidX, EndY + 6, Floor(EndY + 6) + 3.6, 0, RampY, RampZ * 0.8, 112 * v * (0.6 + 0.4 * size), 4.2 * size, 15 * q, 1, 1.9, 2.6, 3.6, 1, 0.6, 0.10));
            to.Add(new(MidX, EndY + 9, Floor(EndY + 9) + 3, 0, RampY, RampZ + 0.05, 104 * v * (0.6 + 0.4 * size), 3.8 * size, 5 * q * first, 0.9, 24, 3.2, 3, 1, 1.5, 0.14));
            // the cloud: it rolls out over the ponds, and stands up over them
            to.Add(new(MidX, EndY - 6, 3.5, 0, -1, 0.24, 52 * v, 5.2 * size, 4.2 * q * first, 0.35, 31, 6, 3.5, 1, 1.9, 0.62));
            to.Add(new(MidX, EndY - 22, 7, 0, -0.45, 1, 26, 4.4 * size, 3.2 * q, 0.15, 24, 8, 7, 0.95, 3.4, 0.45));
            // steam of the deluge that comes up round the stand's legs
            to.Add(new(StandX, StandY, 1.2, 0, 0, 1, 17 * (0.5 + 0.5 * size), 1.9, 4 * q, 0.05, 9, 5.5, 1.2, 0.7, 1.3, 2.0));
            lamps.Add(new(MidX, MouthY - 8, 2.5, 3.0 * k * size)); lamps.Add(new(MidX, EndY - 14, 6, 2.4 * k * size)); lamps.Add(new(StandX, StandY, 2.2, 1.7 * k * size));
        }
        else if (wet > 0)
        {
            to.Add(new(MidX, MouthY - 14, Floor(MouthY - 14) + 2, 0, -0.3, 1, 3.5, 2.8, 2.4 * wet, 0, 14, 6, 2, 0.55, 2.2, 0.6));
            to.Add(new(StandX, StandY, 1, 0, 0, 1, 2.6, 2.0, 1.8 * wet, 0, 10, 5, 1, 0.45, 1.8, 0.7));
        }
    }

    /// <summary>The deluge, each jet at a nozzle that is there (tools/masseys/pad.py): the headers on both sides of the opening, the bar over the mouth, the deflector's holes.</summary>
    public static void Water(List<Jet> to)
    {
        for (int i = 0; i < 5; i++)
        {
            double y = -85.6 + i * 1.8;
            foreach (int s in new[] { -1, 1 }) to.Add(new(StandX + s * 5.65, y, -1.55, -s * 0.8, 0, -0.6, 13, 6.0, 0.05, 0, 1, 0, 0));
        }
        for (int i = 0; i < 6; i++) to.Add(new(MidX - 6.5 + i * 2.6, MouthY - 0.80, -1.80, 0, -0.93, -0.36, 16, 5.6, 0.05, 1, 0, 0, 0));
        // out of the deflector itself: a row half way down its curve (a circle of 7.6 m from the north wall)
        for (int i = 0; i < 5; i++) to.Add(new(StandX - 4.8 + i * 2.4, -78.2, -5.7, 0, -0.95, 0.30, 11, 2.7, 0.05, 1, 0, 0, 0));
    }

    /// <summary>
    /// The cold of a test: `x`, `y` the vehicle's axis, `seat` its lower edge, `tall` its height, `full` 0..1 of its tanks, `on` what is going on: load, hold, drain. `t` seconds in it.
    /// Its vents open by turns and blow sideways; what falls off the frosted hull runs down it and lies on the ground.
    /// </summary>
    public static void Cold(List<Src> to, double x, double y, double seat, double tall, double full, string on, double t, double side)
    {
        if (on == "load" || on == "hold")
        {
            double much = on == "load" ? 1 : 0.6;
            // relief vents: two high, two low, each some seconds long
            double[] high = { 0.93, 0.44, 0.86, 0.38 };
            for (int i = 0; i < 4; i++)
            {
                double period = 17 + 5 * i, open = (on == "load" ? 9 : 5) + i, now = (t + i * 6.3) % period;
                if (now > open || full < 0.02) continue;
                double e = Math.Min(1, Math.Min(now, open - now) / 1.2), a = side + (i % 2 == 0 ? 0 : Math.PI) + 0.25 * (i - 1.5), c = Math.Cos(a), s = Math.Sin(a), z = seat + tall * high[i];
                to.Add(new(x + c * 4.7, y + s * 4.7, z, c, s, -0.05, 27, 0.8, 11 * e * (0.5 + 0.5 * much), 0, 5.5, 0.12, z, 0.85, -0.9, 0.07));
            }
            // the veil: cold air pours down the frosted steel all round it (the place runs round the hull so fast that it closes)
            double wetted = Math.Min(full, 0.92);
            for (int i = 0; i < 4; i++)
            {
                double z = seat + Math.Max(3, tall * wetted * (0.16 + 0.27 * i)), a = t * 7.3 + i * 1.7;
                if (full > 0.03) to.Add(new(x + Math.Cos(a) * 4.9, y + Math.Sin(a) * 4.9, z, Math.Cos(a) * 0.3, Math.Sin(a) * 0.3, -1, 3.2, 2.3, 3.0 * Math.Min(1, full * 3), 0, 7.5, 0.9, z, 0.2, -0.9, 0.3));
            }
            // and lies on the ground round the stand, a white carpet that creeps away
            to.Add(new(x, y, 1.1, 0, 0, 1, 4.2, 2.4, 5.5 * Math.Min(1, 0.25 + full) * (0.5 + 0.5 * much), 0, 18, 5.0, 1.1, 0.5, -0.2, 2.0));
        }
        if (on == "drain" && full > 0.002)
        {
            // everything goes out through the vent line over the pond: a bank of white that rolls over the water
            double q = Math.Min(1, 0.3 + full * 2) * Math.Min(1, t / 6);
            to.Add(new(-90.6, -68.0, 1.6, -0.1, 1, 0.10, 40, 1.6, 12 * q, 0, 22, 0.3, 1.6, 0.95, 0.35, 0.12));
            to.Add(new(-88.5, -48.0, 1.2, 0, 1, 0.2, 5, 3.4, 3 * q, 0, 26, 7, 1.2, 0.7, 0.7, 2.0));
            to.Add(new(x, y, 1.0, 0, 0, 1, 2.4, 1.4, 1.6 * Math.Min(1, full * 3), 0, 14, 4.5, 1.0, 0.34, -0.15, 2.0));
        }
    }

    /// <summary>The farm at work: the vaporizers and coolers breathe while something is filled.</summary>
    public static void Farm(List<Src> to, double x, double y)
    {
        to.Add(new(99.4, 58.8, 8.5, 0, 0, 1, 2.4, 1.9, 2.0, 0, 15, 4.5, 8.5, 0.42, 0.5, 0.6));
        to.Add(new(10.5, 7.5, 4.4, 0, 0, 1, 4.5, 1.2, 2.2, 0, 9, 1.6, 4.4, 0.45, 0.3, 0.35));
        to.Add(new(x + 3, y + 13, 3.0, 0.4, 0.2, -0.2, 3.5, 0.6, 2.6, 0, 6, 0.6, 3.0, 0.45, -0.5, 0.6));
    }

    /// <summary>A leak: one hard white jet out of a weld, and what it leaves on the ground.</summary>
    public static void Leak(List<Src> to, double x, double y, double z, double a, double k)
    {
        double c = Math.Cos(a), s = Math.Sin(a);
        to.Add(new(x + c * 4.6, y + s * 4.6, z, c, s, -0.12, 46, 0.45, 22 * k, 0, 3.0, 0.05, z, 0.95, -0.9, 0.06));
        to.Add(new(x + c * 15, y + s * 15, z - 3, c, s, -0.6, 9, 1.8, 5 * k, 0, 8, 2.2, z - 3, 0.7, -0.9, 0.5));
        to.Add(new(x + c * 18, y + s * 18, 1.2, c, s, 0.1, 6, 2.4, 2.4 * k, 0, 15, 5, 1.2, 0.55, -0.1, 2.0));
    }
}
