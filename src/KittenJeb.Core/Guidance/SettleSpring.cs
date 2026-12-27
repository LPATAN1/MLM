using System;

namespace KittenJeb.Core.Guidance;

/// <summary>What is left of a movement that dies out by itself, without swinging past: from any place and speed to rest at zero (critically damped, exact for any step).
/// A caught ship comes to its seat with one of these for its height, its place between the arms and its lean (user 12-27: "no coge bien la ship y la mueve").</summary>
public struct SettleSpring
{
    /// <summary>What is left, and how fast it changes.</summary>
    public double X, V;
    /// <summary>1/s: 95 % of the way in about 4.7 / Rate seconds.</summary>
    public double Rate;

    public SettleSpring(double x, double v, double rate) { X = x; V = v; Rate = rate; }

    /// <summary>One step. How much it moved.</summary>
    public double Step(double dt)
    {
        if (!(dt > 0)) return 0;
        double was = X, b = V + Rate * X, e = System.Math.Exp(-Rate * dt);
        X = (was + b * dt) * e;
        V = (V - Rate * b * dt) * e;
        return X - was;
    }

    /// <summary>A push that dies out where it takes it (nothing to come back to).</summary>
    public static double Coast(ref double v, double rate, double dt) { double was = v; v *= System.Math.Exp(-rate * dt); return (was - v) / rate; }

    public readonly bool Still => System.Math.Abs(X) < 1e-3 && System.Math.Abs(V) < 1e-3;
}
