using System;
using KSA;

namespace KittenJeb.Game.Rover;

/// <summary>
/// The air of the rover's airlock (user 01-01-2027: "poder entrar y dentro pues tienes tu atmosfera... para poder ver presion dentro y fuera"). The cabin is kept at 56.5 kPa with a third of it
/// oxygen, what NASA means to use where one goes out every day: no hours of breathing oxygen before. A pump takes the lock's air back into the cabin, the last of it is let out; each door only
/// opens with the same pressure on both its sides.
/// </summary>
internal static class RoverLock
{
    public const double CabinKPa = 56.5, O2 = 0.34, Litres = 2100, PumpS = 7, FillS = 5, Even = 0.6;

    internal sealed class Store
    {
        /// <summary>The pressures, kPa; what the lock is asked for when no door says otherwise: with air (true) or empty.</summary>
        public double Lock = CabinKPa, Out; public bool Full = true;
        public double Door, Hatch; public bool Moving; public int Flow;                      // Flow: +1 air coming in, -1 going out
        public bool HatchSafe => Math.Abs(Lock - CabinKPa) < Even;
        public bool DoorSafe => Math.Abs(Lock - Out) < Even;
        public double Cycles;
    }

    /// <summary>What the lock should hold: the door outside asks for it empty, the hatch for it full; else as it was left.</summary>
    internal static double Want(Store a, bool door, bool hatch) => door || a.Door > 0 ? a.Out : hatch || a.Hatch > 0 ? CabinKPa : a.Full ? CabinKPa : a.Out;

    internal static void Step(Store a, double outside, bool doorAsked, double doorT, bool hatchAsked, double hatchT, double dt)
    {
        a.Out = Math.Clamp(outside, 0, CabinKPa * 2); a.Door = doorT; a.Hatch = hatchT;
        if (doorT > 0) { a.Lock = a.Out; a.Moving = false; a.Flow = 0; return; }              // open to the outside
        if (hatchT > 0 && !doorAsked) { a.Lock = CabinKPa; a.Moving = false; a.Flow = 0; return; }
        double want = hatchT > 0 ? CabinKPa : Want(a, doorAsked, hatchAsked), span = Math.Max(1, Math.Abs(CabinKPa - a.Out)), d = want - a.Lock;
        if (Math.Abs(d) < 0.02) { a.Lock = want; a.Moving = false; a.Flow = 0; return; }
        // quickly at first, slower and slower as little is left
        double rate = d > 0 ? span / FillS * (0.35 + 1.3 * Math.Min(1, d / span)) : span / PumpS * (0.22 + 1.7 * Math.Min(1, -d / span));
        double was = a.Lock; a.Lock = Math.Abs(d) <= rate * dt ? want : a.Lock + Math.Sign(d) * rate * dt; a.Moving = Math.Abs(a.Lock - want) >= Even * 0.5; a.Flow = a.Moving ? Math.Sign(d) : 0;
        if (was > a.Out + Even && a.Lock <= a.Out + Even && d < 0) a.Cycles++;
    }

    /// <summary>The air outside, kPa: nothing on the Moon, about 0.7 on Mars.</summary>
    public static double Outside(Vehicle v)
    {
        try { double p = v.PhysicsEnvironment.AtmosphericPressure / 1000.0; return double.IsFinite(p) && p > 0 ? p : 0; } catch { return 0; }
    }

    public static string Kpa(double p) => p < 0.0005 ? "0 kPa" : p < 9.95 ? FormattableString.Invariant($"{p:0.00} kPa") : FormattableString.Invariant($"{p:0.0} kPa");
}
