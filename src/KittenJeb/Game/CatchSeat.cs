using System;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// How a caught ship comes to its seat: down onto the landing rails with its pins, to the middle between the arms, and upright about its pins, each dying out by itself from the
/// speed it was caught with. It was stopped dead as it came, leaning and off the middle, and the arms shut on it and pushed (user 12-27, S61: "no coge bien la ship y la mueve").
/// Positions from the planet's centre, in the frame the physics uses; the ship's body frame is its assembly's.
/// </summary>
internal sealed class CatchSeat
{
    /// <summary>Its pins (from its centre of mass), its nose and the way across the arms, in its body frame.</summary>
    public double3 Pins, Nose, Across;
    /// <summary>How far from the planet's centre its pins sit on the rails; how far across it is from the middle now (m).</summary>
    public double SeatRadius, Off;
    public bool Begun { get; private set; }
    public bool Done { get; private set; }

    private SettleSpring _up, _side, _lean;
    private double3 _a, _o, _t;
    private double _out;
    private const double OutRate = 1.6;

    /// <summary>After a load: from where it hangs now, at the speed it has, the rest of the way.</summary>
    public void Again() { if (Begun && !Done) { Off = _side.X; Begun = false; } }

    /// <summary>It was moved by somebody else meanwhile: it stays where it is.</summary>
    public void Leave() { if (Begun) Done = true; }

    /// <summary>As it was caught: its place, attitude, and its speeds against the ground.</summary>
    public void Begin(double3 com, doubleQuat rot, double3 v, double3 w)
    {
        Begun = true;
        double3 r = Pins.Transform(rot), p = com + r, up = p.Normalized(), nose = Nose.Transform(rot).Normalized(), a = Across.Transform(rot);
        a -= up * double3.Dot(a, up);
        double3 turn = double3.Cross(nose, up);
        double s = turn.Length(), lean = Math.Atan2(s, double3.Dot(nose, up)), high = p.Length() - SeatRadius;
        // not a catch it was made for: held as it is
        if (!(a.Length() > 0.5) || !double.IsFinite(high) || Math.Abs(high) > 3 || !(Math.Abs(Off) < 3) || !(lean < 12 * Math.PI / 180)) { Done = true; return; }
        _a = a.Normalized();
        _o = double3.Cross(_a, up).Normalized();
        _t = s > 1e-6 ? turn * (1 / s) : _o;
        double3 vp = v + double3.Cross(w, r);
        _up = new SettleSpring(high, Math.Clamp(double3.Dot(vp, up), -6, 2), 2.6);
        _side = new SettleSpring(Off, Math.Clamp(double3.Dot(vp, _a), -1.5, 1.5), 1.4);
        _lean = new SettleSpring(lean, Math.Clamp(-double3.Dot(w, _t), -0.1, 0.1), 1.1);
        _out = Math.Clamp(double3.Dot(vp, _o), -1.5, 1.5);
    }

    /// <summary>One step on: its place and attitude, and the speeds it has against the ground.</summary>
    public void Step(double dt, ref double3 com, ref doubleQuat rot, out double3 v, out double3 w)
    {
        v = w = double3.Zero;
        if (!Begun || Done || !(dt > 0)) return;
        double3 p = com + Pins.Transform(rot), up = p.Normalized();
        p += up * _up.Step(dt) + _a * _side.Step(dt) + _o * SettleSpring.Coast(ref _out, OutRate, dt);
        double turn = -_lean.Step(dt);
        rot = rot.Concatenate(new doubleQuat(_t.X * Math.Sin(turn / 2), _t.Y * Math.Sin(turn / 2), _t.Z * Math.Sin(turn / 2), Math.Cos(turn / 2))).Normalized();
        double3 r = Pins.Transform(rot);
        com = p - r;
        w = _t * -_lean.V;
        v = up * _up.V + _a * _side.V + _o * _out - double3.Cross(w, r);
        if (_up.Still && _side.Still && _lean.Still && Math.Abs(_out) < 1e-3) { Done = true; v = w = double3.Zero; }
    }
}
