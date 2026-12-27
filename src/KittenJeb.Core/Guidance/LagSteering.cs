using System;
using System.Collections.Generic;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Sideways steering of something heavy that answers late: a booster over the chopsticks leans ~2 s after it is told to. Judged by where it is now, it was always told to brake too late: it went 5 - 6 m
/// past the middle towards the tower on every catch, and on 12-27 came down on top of the arms. Here what was already ordered and has not happened yet is counted in: it steers from where it will be.
/// How late it answers and what pushes it without being told are both seen in flight, from what it does against what it was told.
/// </summary>
public sealed class LagSteering
{
    private const double Shortest = 0.9, Longest = 3.0, Apart = 0.25;
    private const int Lates = 9;
    private readonly record struct Order(double T, double Dt, Vec3 Ask, Vec3 Told);
    private readonly List<Order> _sent = new();
    private readonly double[] _wrong = new double[Lates];
    private double _last = double.NaN, _late = double.NaN, _spread;
    private double _anew = double.NegativeInfinity;
    private Vec3 _bias = Vec3.Zero, _mean = Vec3.Zero;

    /// <summary>The steady push nobody ordered (an engine out, the engines' middle off the centre of mass), m/s2.</summary>
    public Vec3 Bias => _bias;
    /// <summary>Seconds from an order to its effect, as seen.</summary>
    public double Late => _late;
    /// <summary>Where it will be once everything ordered has happened, from the target.</summary>
    public Vec3 Ahead { get; private set; }

    public void Reset() { _sent.Clear(); System.Array.Clear(_wrong); _anew = double.NegativeInfinity; _last = _late = double.NaN; _spread = 0; _bias = _mean = Ahead = Vec3.Zero; }

    /// <summary>An engine was lost or others lit: the push is another now, learn it quickly.</summary>
    public void Anew() { if (!double.IsNaN(_last)) _anew = _last + 5; }

    private int At(double t) { int i = _sent.Count - 1; while (i >= 0 && _sent[i].T > t) i--; return i; }

    /// <param name="off">from the target, across the vertical (m)</param>
    /// <param name="v">sideways speed (m/s)</param>
    /// <param name="lean">sideways acceleration the engines give it now by its lean</param>
    /// <param name="moving">sideways acceleration it has now, measured; not finite: not to be learnt from</param>
    /// <param name="guess">seconds from an order to its effect, until it has been seen</param>
    /// <param name="most">the most it may be asked for (m/s2)</param>
    /// <param name="fastest">the most speed towards the target (m/s)</param>
    /// <param name="brake">what it counts on to stop by the target (m/s2)</param>
    public Vec3 Step(double t, Vec3 off, Vec3 v, Vec3 lean, Vec3 moving, double guess, double most, double fastest, double brake)
    {
        double dt = double.IsNaN(_last) ? 0 : t - _last;
        if (dt < 0 || dt > 1) { Reset(); dt = 0; }
        _last = t;
        if (double.IsNaN(_late)) _late = guess;
        SeeHowLate(t, dt, lean, guess);
        int due = At(t - _late);
        if (dt > 0 && moving.IsFinite && due >= 0)
        {
            _bias += (moving - _sent[due].Told - _bias) * (dt / ((t < _anew ? 4 : 8) + dt));
            if (_bias.Length > 0.6) _bias = _bias.Normalized() * 0.6;
        }
        Vec3 vp = v + _bias * _late, rp = off + v * _late + _bias * (0.5 * _late * _late);
        for (int i = due + 1; i < _sent.Count; i++) { var o = _sent[i]; vp += o.Ask * o.Dt; rp += o.Ask * (o.Dt * (t - o.T)); }
        Ahead = rp;
        double kv = System.Math.Min(0.7, 1 / System.Math.Max(_late, 0.5)), slow = 2.4 / kv, dist = rp.Length;
        // slows down as it gets near (2.4 / kv seconds away at the end), from as fast as it can still stop
        double go = System.Math.Min(fastest, brake * (-slow + System.Math.Sqrt(slow * slow + 2 * dist / brake)));
        Vec3 want = dist > 1e-3 ? rp * (-go / dist) : Vec3.Zero;
        Vec3 ask = (want - vp) * kv;
        if (ask.Length > most) ask = ask.Normalized() * most;
        if (dt > 0) _sent.Add(new Order(t, dt, ask, ask - _bias));
        while (_sent.Count > 0 && _sent[0].T < t - Longest - 0.5) _sent.RemoveAt(0);
        return ask - _bias;
    }

    /// <summary>Of the orders of 0.5 to 3 s ago, the ones its lean looks most like.</summary>
    private void SeeHowLate(double t, double dt, Vec3 lean, double guess)
    {
        if (dt <= 0 || !lean.IsFinite || _sent.Count == 0 || _sent[0].T > t - Longest) { if (dt > 0) _late += (guess - _late) * (dt / (1 + dt)); return; }
        double keep = dt / (6 + dt);
        Vec3 told = _sent[^1].Told;
        _mean += (told - _mean) * keep;
        _spread += ((told - _mean).LengthSquared - _spread) * keep;
        int best = 0;
        for (int i = 0; i < Lates; i++)
        {
            _wrong[i] += ((lean - _sent[System.Math.Max(At(t - Shortest - i * Apart), 0)].Told).LengthSquared - _wrong[i]) * keep;
            if (_wrong[i] < _wrong[best]) best = i;
        }
        // hardly anything ordered lately: nothing to be seen by, stay with what is known
        if (_spread < 0.003) return;
        double at = Shortest + best * Apart;
        if (best > 0 && best < Lates - 1)
        {
            double a = _wrong[best - 1], b = _wrong[best], c = _wrong[best + 1], bend = a - 2 * b + c;
            if (bend > 1e-9) at += 0.5 * (a - c) / bend * Apart;
        }
        _late += (at - _late) * (dt / (1 + dt));
    }
}
