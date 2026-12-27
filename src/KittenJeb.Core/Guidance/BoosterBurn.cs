using System;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// How many engines a Super Heavy burns on its way home, as the real one (user 12-27): it turns on 5 at low power, boosts back on 33 and finishes that burn on 3, so that
/// it does not go past; the landing burn lights 13, goes to the 5 healthiest as soon as those can stop it, and to 3 for the catch.
/// </summary>
public sealed class BoosterBurn
{
    /// <summary>The landing burn is on this many engines: 13, 5 or 3 (0 = not lit yet).</summary>
    public int Landing { get; private set; }
    /// <summary>The boostback is finishing on 3.</summary>
    public bool Trimming { get; private set; }
    /// <summary>The first seconds on 13 brake at least this hard (thrust, m/s2), so that 5 can do the rest; 0 = as planned.</summary>
    public double FirstBrake { get; private set; }

    private double _litAt = double.NaN;

    /// <summary>The 5 take over once the stop needs less than this share of what they can give.</summary>
    public double FiveReserve { get; set; } = 0.72;
    /// <summary>The boostback goes to 3 engines for the last of it (m/s).</summary>
    public double TrimDv { get; set; } = 45;

    /// <summary>Boostback, once it points along the burn: 33, then 3 for the last m/s.</summary>
    public int Boostback(double dvLeft, bool burning)
    {
        if (burning && dvLeft > 0 && dvLeft < TrimDv) Trimming = true;
        return Trimming ? 3 : 33;
    }

    /// <summary>What the descent is like now.</summary>
    /// <param name="Height">of the vehicle's bottom over the catch (m)</param>
    /// <param name="Gate">height where the last, slow descent begins (m)</param>
    /// <param name="Last">in that last descent already</param>
    /// <param name="Down">speed down (m/s)</param>
    /// <param name="Side">speed sideways (m/s)</param>
    /// <param name="ThreeOk">everything else that must be so for the last 3 (settled over the catch, low)</param>
    /// <param name="Each">thrust of one engine over the vehicle's mass (m/s2)</param>
    /// <param name="Good">engines that gimbal and work</param>
    public readonly record struct Descent(double Time, double Height, double Gate, bool Last, double Down, double Side, bool Walking, bool ThreeOk, double G, double Each, int Good);

    /// <summary>The landing burn: 13, 5 or 3.</summary>
    public int Step(in Descent d)
    {
        if (double.IsNaN(_litAt)) { _litAt = d.Time; Landing = 13; }
        FirstBrake = 0;
        double room = System.Math.Max(d.Last ? d.Height : d.Height - d.Gate, 1);
        double stop = d.G + d.Down * d.Down / (2 * room), five = d.Each * System.Math.Min(5, d.Good);
        if (Landing != 3 && d.ThreeOk && Landing == 5) Landing = 3;
        else if (Landing == 13)
        {
            if (d.Time - _litAt > 0.8 && !d.Walking && d.Side < 12 && five > 1.5 * d.G && stop < FiveReserve * five) Landing = 5;
            else if (!d.Last && !d.Walking && five > 1.5 * d.G) FirstBrake = 1.45 * stop;
        }
        // they cannot stop it after all (heavier, or engines lost since): the other eight again
        else if (Landing == 5 && !d.Last && stop > 1.02 * five) Landing = 13;
        return Landing;
    }

    public void Reset() { Landing = 0; Trimming = false; FirstBrake = 0; _litAt = double.NaN; }
}
